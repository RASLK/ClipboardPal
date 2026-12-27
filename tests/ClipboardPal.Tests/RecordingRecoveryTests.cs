using ClipboardPal.Core.Models;
using ClipboardPal.Platform;

namespace ClipboardPal.Tests;

public sealed class RecordingRecoveryTests
{
    /// <summary>Keeps the completed bytes across cancelled pickers and allows a one-time destination.</summary>
    [Fact]
    public async Task CancelledFirstFolderAndFilePickerAllowAnotherSaveAs()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var directory = Directory.CreateTempSubdirectory("recording-recovery-");
        try
        {
            var file = Path.Combine(directory.FullName, "recording.gif");
            var settings = new AppSettings();
            byte[] data = [1, 3, 5, 7];
            var destinations = new List<string?>();
            var problems = new List<RecordingSaveProblem>();
            string scratch;
            await using (var recording = CaptureDestination.OpenRecording())
            {
                scratch = recording.Name;
                await recording.WriteAsync(data, timeout.Token);

                /// <summary>Simulates dismissed folder and file pickers before a selected file is saved.</summary>
                async Task<bool> SaveAsync(Stream source, string? folder, CancellationToken token)
                {
                    destinations.Add(folder);
                    if (folder is not null)
                    {
                        return await CaptureDestination.SaveToPreferredFolderAsync(settings, folder, "gif", source,
                            () => Task.FromResult<string?>(null), token);
                    }
                    if (destinations.Count == 2)
                    {
                        return false;
                    }
                    await CaptureDestination.WriteLocalAsync(file, source, overwrite: true, token);
                    return true;
                }

                var saved = await ScreenshotOverlayWindow.SaveRecordingWithRecoveryAsync(recording, string.Empty,
                    SaveAsync, (problem, _) =>
                    {
                        problems.Add(problem);
                        return Task.FromResult(problems.Count <= 2 ? RecordingSaveAction.SaveAs : RecordingSaveAction.Discard);
                    }, timeout.Token);
                Assert.True(saved);
            }
            Assert.False(File.Exists(scratch));
            Assert.Equal([string.Empty, null, null], destinations);
            Assert.Equal([RecordingSaveProblem.DestinationCancelled, RecordingSaveProblem.DestinationCancelled], problems);
            Assert.Equal(string.Empty, settings.ScreenshotFolder);
            Assert.Equal(file, Assert.Single(Directory.GetFiles(directory.FullName)));
            Assert.Equal(data, await File.ReadAllBytesAsync(file, timeout.Token));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>Rewinds the same stream after a failed writer has already consumed bytes.</summary>
    [Fact]
    public async Task RetryingAfterPartialReadCopiesTheWholeRecording()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        byte[] data = [31, 37, 41, 43];
        await using var recording = CaptureDestination.OpenRecording();
        await recording.WriteAsync(data, timeout.Token);
        using var output = new MemoryStream();
        var attempts = new List<(Stream Source, string? Destination)>();
        var problems = new List<RecordingSaveProblem>();
        int firstByte = -1;

        /// <summary>Consumes part of the recording before simulating a failed destination write.</summary>
        async Task<bool> SaveAsync(Stream source, string? folder, CancellationToken token)
        {
            attempts.Add((source, folder));
            if (attempts.Count == 1)
            {
                firstByte = source.ReadByte();
                throw new IOException();
            }
            await source.CopyToAsync(output, token);
            return true;
        }

        var saved = await ScreenshotOverlayWindow.SaveRecordingWithRecoveryAsync(recording, "preferred", SaveAsync,
            (problem, _) =>
            {
                problems.Add(problem);
                return Task.FromResult(problems.Count == 1 ? RecordingSaveAction.Retry : RecordingSaveAction.Discard);
            }, timeout.Token);

        Assert.True(saved);
        Assert.Equal(data[0], firstByte);
        Assert.Equal([RecordingSaveProblem.WriteFailed], problems);
        Assert.Equal(2, attempts.Count);
        Assert.All(attempts, attempt =>
        {
            Assert.Same(recording, attempt.Source);
            Assert.Equal("preferred", attempt.Destination);
        });
        Assert.Equal(data, output.ToArray());
    }

    /// <summary>Session cancellation wins even when an outstanding destination reports failure during cleanup.</summary>
    [Fact]
    public async Task CancellingTheSessionDuringWriteNeverOffersAnotherSave()
    {
        using var cancellation = new CancellationTokenSource();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var recording = CaptureDestination.OpenRecording();
        recording.WriteByte(11);
        var writing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var prompted = false;

        /// <summary>Simulates a writer that reports a filesystem error as the session closes.</summary>
        async Task<bool> SaveAsync(Stream source, string? folder, CancellationToken token)
        {
            writing.SetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw new IOException();
            }
            return true;
        }

        var saving = ScreenshotOverlayWindow.SaveRecordingWithRecoveryAsync(recording, "preferred", SaveAsync,
            (_, _) =>
            {
                prompted = true;
                return Task.FromResult(RecordingSaveAction.Discard);
            }, cancellation.Token);
        try
        {
            await writing.Task.WaitAsync(timeout.Token);
        }
        finally
        {
            cancellation.Cancel();
        }
        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => saving.WaitAsync(timeout.Token));
        Assert.Equal(cancellation.Token, exception.CancellationToken);
        Assert.False(prompted);
    }
}
