using System.Diagnostics;
using System.Runtime.InteropServices;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Services;
using ClipboardPal.Platform;
using ClipboardPal.Platform.Ocr;

namespace ClipboardPal.Tests;

public sealed partial class OcrStabilityTests
{
    private static readonly string Image = typeof(OcrStabilityTests).Assembly.Location;

    /// <summary>
    /// Checks the platform matrix against the native runtimes supplied by the bundled OCR package
    /// </summary>
    /// <param name="macOS">Whether the process runs on macOS</param>
    /// <param name="architecture">Process architecture reported by the runtime</param>
    /// <param name="macOS14OrLater">Whether the system satisfies the minimum version of the macOS binary</param>
    /// <param name="expected">Whether the built-in engine is expected to be supported</param>
    [Theory]
    [InlineData(true, Architecture.X64, true, false)]
    [InlineData(true, Architecture.Arm64, true, true)]
    [InlineData(true, Architecture.Arm64, false, false)]
    [InlineData(false, Architecture.X86, false, false)]
    [InlineData(false, Architecture.X64, false, true)]
    [InlineData(false, Architecture.Arm64, false, true)]
    public void BuiltInOcrOnlyRunsWhereTheNugetPackageShipsNativeBinaries(
        bool macOS, Architecture architecture, bool macOS14OrLater, bool expected) =>
        Assert.Equal(expected, OnnxOcrEngine.SupportsRuntime(macOS, architecture, macOS14OrLater));

    /// <summary>
    /// Blocks background indexing and checks that an interactive screenshot can still obtain its separate worker slot
    /// </summary>
    [Fact]
    public async Task ScreenshotCanFinishWhileBackgroundIndexingIsBlocked()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var engine = new Engine(async token =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                started.SetResult();
                await release.Task.WaitAsync(token);
            }
            return OcrEngineResult.Success("recognized");
        });
        await using var service = new PlatformOcrService(new LocalizationService(), [engine], TimeSpan.FromSeconds(5));
        var indexing = service.RecognizeForIndexAsync(Image);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        var second = service.RecognizeForIndexAsync(Image);
        try
        {
            var result = await service.RecognizeAsync(Image).WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal("recognized", result.Text);
            Assert.False(second.IsCompleted);
            Assert.Equal(2, calls);
        }
        finally
        {
            release.TrySetResult();
            await Task.WhenAll(indexing, second);
        }
    }

    /// <summary>
    /// Checks that shutdown cancels running recognition and queued work and leaves no active jobs
    /// </summary>
    [Fact]
    public async Task ShutdownCancelsActiveAndWaitingOperations()
    {
        var active = 0;
        var engine = new Engine(async token =>
        {
            Interlocked.Increment(ref active);
            try
            {
                await Task.Delay(Timeout.Infinite, token);
                return OcrEngineResult.NoText();
            }
            finally
            {
                Interlocked.Decrement(ref active);
            }
        });
        var service = new PlatformOcrService(new LocalizationService(), [engine], TimeSpan.FromSeconds(30));
        var manual = service.RecognizeAsync(Image);
        var queued = service.RecognizeAsync(Image);
        var auto = service.RecognizeForIndexAsync(Image);
        Assert.Equal(2, active);
        await service.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
        await service.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(0, active);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => manual);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => auto);
    }

    /// <summary>
    /// Keeps the first engine's no-text result when its optional fallback reports it is unavailable
    /// </summary>
    [Fact]
    public async Task BlankImageStaysNoTextWhenTheOptionalFallbackIsUnavailable()
    {
        var empty = new Engine(_ => Task.FromResult(OcrEngineResult.NoText()));
        var missing = new Engine(_ => Task.FromResult(OcrEngineResult.Unavailable("missing")));
        await using var service = new PlatformOcrService(new LocalizationService(), [empty, missing], TimeSpan.FromSeconds(1));
        Assert.Equal(OcrOutcome.NoText, (await service.RecognizeAsync(Image)).Outcome);
    }

    /// <summary>
    /// Lets recognition exceed its deadline and verifies a failure result and reuse of the released slot
    /// </summary>
    [Fact]
    public async Task TimeoutFreesTheSlotAndDoesNotMeanNoText()
    {
        var calls = 0;
        var engine = new Engine(async token =>
        {
            if (++calls == 1)
            {
                await Task.Delay(Timeout.Infinite, token);
            }
            return OcrEngineResult.Success("retry");
        });
        var clock = new OcrClock();
        await using var service = new PlatformOcrService(
            l10n: new LocalizationService(),
            engines: [engine],
            timeout: TimeSpan.FromMilliseconds(200),
            clock: clock);
        var request = service.RecognizeAsync(Image);
        Assert.False(request.IsCompleted);
        clock.Advance(TimeSpan.FromMilliseconds(200));
        var result = await request.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(OcrOutcome.Failed, result.Outcome);
        Assert.Contains("timed out", result.Error);
        Assert.Equal("retry", (await service.RecognizeAsync(Image)).Text);
    }

    /// <summary>
    /// Checks that a timed-out first backend falls back while cancellation by the caller stops the engine chain
    /// </summary>
    [Fact]
    public async Task StalledFirstEngineFallsBackButCancelledCallerDoesNot()
    {
        var first = new Engine(async token =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return OcrEngineResult.NoText();
        });
        var calls = 0;
        var second = new Engine(_ =>
        {
            calls++;
            return Task.FromResult(OcrEngineResult.Success("fallback"));
        });
        var clock = new OcrClock();
        await using var service = new PlatformOcrService(
            l10n: new LocalizationService(),
            engines: [first, second],
            timeout: TimeSpan.FromSeconds(1),
            clock: clock);
        var stalled = service.RecognizeAsync(Image);
        clock.Advance(TimeSpan.FromMilliseconds(499));
        Assert.False(stalled.IsCompleted);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal("fallback", (await stalled.WaitAsync(TimeSpan.FromSeconds(5))).Text);
        using var cancellation = new CancellationTokenSource();
        var request = service.RecognizeAsync(Image, cancellation.Token);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
        Assert.Equal(1, calls);
    }

    /// <summary>
    /// Starts a short-lived child whose descendant inherits the output pipe and verifies that the deadline still applies
    /// </summary>
    [UnixFact]
    public async Task DeadlineAlsoCoversPipesInheritedByAnotherProcess()
    {
        var start = new ProcessStartInfo("/bin/sh")
        {
            ArgumentList = { "-c", "sleep 3 & exit 0" },
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        var result = await OcrProcess.RunAsync(
            startInfo: start,
            input: null,
            timeout: TimeSpan.FromMilliseconds(250),
            cancellationToken: default)
            .WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(result.TimedOut);
    }

    /// <summary>
    /// Uses a caller-supplied recognition delegate to simulate engine outcomes and blocking work
    /// </summary>
    /// <param name="recognize">Function determining when and how recognition completes</param>
    private sealed class Engine(Func<CancellationToken, Task<OcrEngineResult>> recognize) : IOcrEngine
    {
        public string Name => "synthetic";
        public bool IsSupported => true;
        /// <summary>
        /// Reports the fixture engine as immediately ready
        /// </summary>
        /// <param name="cancellationToken">Cancellation token unused by the immediate reply</param>
        /// <returns>Null to indicate that the fixture has no startup error</returns>
        public Task<string?> ProbeAsync(CancellationToken cancellationToken) => Task.FromResult<string?>(null);
        /// <summary>
        /// Calls the scripted engine without opening the test image
        /// </summary>
        /// <param name="imagePath">Image path ignored by the scripted engine</param>
        /// <param name="cancellationToken">Token forwarded to the recognition delegate</param>
        /// <returns>The outcome chosen by the test delegate</returns>
        public Task<OcrEngineResult> RecognizeAsync(string imagePath, CancellationToken cancellationToken) =>
            recognize(cancellationToken);
    }

    private sealed class UnixFactAttribute : FactAttribute
    {
        /// <summary>
        /// Skips the subprocess fixture when POSIX pipes are unavailable on Windows
        /// </summary>
        public UnixFactAttribute()
        {
            if (OperatingSystem.IsWindows())
            {
                Skip = "Requires POSIX pipes.";
            }
        }
    }

    /// <summary>
    /// Blocks the native engine on a temporary FIFO and checks that canceling permits a second recognition
    /// </summary>
    [NativeOcrFact]
    public async Task CancellingABlockedNativeReadFreesTheEngineForTheNextImage()
    {
        var engine = new OnnxOcrEngine();
        Assert.Null(await engine.ProbeAsync(default));
        var directory = Directory.CreateTempSubdirectory("clipboardpal-ocr-");
        var pipe = Path.Combine(directory.FullName, "blocked.png");
        try
        {
            Assert.Equal(0, mkfifo(pipe, 0x180));
            using var cancel = new CancellationTokenSource();
            var read = engine.RecognizeAsync(pipe, cancel.Token);
            await Task.Delay(350);
            Assert.False(read.IsCompleted);
            cancel.Cancel();
            try
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    read.WaitAsync(TimeSpan.FromSeconds(2)));
            }
            finally
            {
                if (!read.IsCompleted)
                {
                    // Release the reader even when running this test against the old implementation.
                    using (File.OpenHandle(pipe, FileMode.Open, FileAccess.ReadWrite)) { }
                }
            }

            var image = Path.Combine(directory.FullName, "blank.png");
            using var bitmap = new SkiaSharp.SKBitmap(320, 100);
            bitmap.Erase(SkiaSharp.SKColors.White);
            using var png = bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            await File.WriteAllBytesAsync(image, png.ToArray());
            var result = await engine.RecognizeAsync(image, default).WaitAsync(TimeSpan.FromSeconds(15));
            Assert.Equal(OcrEngineOutcome.NoText, result.Outcome);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private sealed class NativeOcrFactAttribute : FactAttribute
    {
        /// <summary>
        /// Skips native recognition when a POSIX pipe or a supported built-in OCR architecture is unavailable
        /// </summary>
        public NativeOcrFactAttribute()
        {
            if (OperatingSystem.IsWindows() || !new OnnxOcrEngine().IsSupported)
            {
                Skip = "Requires POSIX pipes and a supported built-in OCR architecture.";
            }
        }
    }

    /// <summary>
    /// Creates a FIFO used to block the native worker on a test path
    /// </summary>
    /// <param name="path">Filesystem path for the named pipe</param>
    /// <param name="mode">POSIX permission bits for the pipe</param>
    /// <returns>Zero on success or minus one on a native error</returns>
    [DllImport("libc", SetLastError = true)]
    private static extern int mkfifo(string path, uint mode);
}
