using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Services;

namespace ClipboardPal.Tests;

[Collection("History profile")]
public sealed class OcrRegionReviewCoreTests
{
    private static readonly byte[] Screenshot = [1, 2, 3];
    private static readonly byte[] Region = [4, 5];

    /// <summary>Both entry points recognize only requested crops and archive exactly one confirmed edit.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BothReviewEntriesOfferPrivateRegionRecognition(bool startsWithRegions)
    {
        const string original = "  synthetic original  ";
        const string recognized = "  synthetic region \n";
        const string edited = "  synthetic correction \n";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var scenario = new FeedbackCaptureTests.CaptureScenario(captureHistory: true, autoPlainText: true);
        var inputs = new List<byte[]>();
        var writes = new List<string>();
        var regionStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var regionResult = new TaskCompletionSource<OcrResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var writeStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writeReceipt = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var paths = new List<string>();
        OcrReviewDraft? shown = null;
        scenario.Recognize = _ =>
        {
            var path = Assert.IsType<string>(scenario.OcrPath);
            paths.Add(path);
            inputs.Add(File.ReadAllBytes(path));
            if (!startsWithRegions && inputs.Count == 1)
            {
                return Task.FromResult(OcrResult.Success(original, "test"));
            }
            regionStarted.TrySetResult();
            return regionResult.Task;
        };
        scenario.Clipboard.TextWrite = text =>
        {
            writes.Add(text);
            writeStarted.TrySetResult();
            return writeReceipt.Task;
        };

        var result = await (startsWithRegions
            ? scenario.Capture.ReviewRegionsAsync(Screenshot, Review, cancellationToken: timeout.Token)
            : scenario.Capture.ReviewAndSaveTextAsync(Screenshot, Review, cancellationToken: timeout.Token));

        Assert.Equal(edited, result);
        Assert.Equal(edited, Assert.Single(writes));
        Assert.Equal(edited, Assert.Single(scenario.Items).Text);
        Assert.Equal(FeedbackKind.Success, Assert.Single(scenario.Feedback).Kind);
        Assert.Equal(startsWithRegions ? 2 : 3, inputs.Count);
        Assert.Equal(Region, inputs[^1]);
        Assert.Equal(Region, inputs[^2]);
        Assert.Equal(startsWithRegions ? Region : Screenshot, inputs[0]);
        Assert.All(paths, path => Assert.False(File.Exists(path)));
        var closed = Assert.IsType<OcrReviewDraft>(shown);
        Assert.False(closed.CanRecognizeRegions);
        await Assert.ThrowsAsync<InvalidOperationException>(() => closed.RecognizeRegionAsync(Region, default));

        /// <summary>Exercises the shared recognition and clipboard slot while the review is open.</summary>
        async Task Review(OcrReviewDraft draft, Func<string, CancellationToken, Task<bool>> publish, CancellationToken token)
        {
            shown = draft;
            Assert.Equal(startsWithRegions, draft.StartsWithRegions);
            Assert.Equal(startsWithRegions ? string.Empty : original, draft.OriginalText);
            Assert.Equal(startsWithRegions ? 0 : 1, scenario.OcrCalls);
            using var preview = draft.OpenImage();
            Assert.False(preview.CanWrite);
            Assert.Equal(Screenshot[0], preview.ReadByte());
            Assert.True(draft.CanRecognizeRegions);
            var recognition = draft.RecognizeRegionAsync(Region, token);
            try
            {
                await regionStarted.Task.WaitAsync(token);
                Assert.False(await publish(edited, token));
                await Assert.ThrowsAsync<InvalidOperationException>(() => draft.RecognizeRegionAsync(Region, token));
            }
            finally
            {
                regionResult.TrySetResult(OcrResult.Success(recognized, "test"));
            }
            Assert.Equal(recognized, (await recognition).Text);
            Assert.Equal(recognized, (await draft.RecognizeRegionAsync(Region, token)).Text);
            Assert.Empty(writes);
            Assert.Empty(scenario.Items);
            Assert.Empty(scenario.Feedback);

            var copy = publish(edited, token);
            try
            {
                await writeStarted.Task.WaitAsync(token);
                await Assert.ThrowsAsync<InvalidOperationException>(() => draft.RecognizeRegionAsync(Region, token));
                Assert.False(await publish(edited, token));
                Assert.Empty(scenario.Items);
            }
            finally
            {
                writeReceipt.TrySetResult();
            }
            Assert.True(await copy);
            Assert.False(await publish(edited, token));
            await Assert.ThrowsAsync<InvalidOperationException>(() => draft.RecognizeRegionAsync(Region, token));
        }
    }

    /// <summary>Closing or superseding a review cancels a late result and waits for the temporary crop cleanup.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClosingReviewDiscardsLateRegionResult(bool superseded)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var owner = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        await using var scenario = new FeedbackCaptureTests.CaptureScenario(captureHistory: true);
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var dismiss = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var engine = new TaskCompletionSource<OcrResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        OcrReviewDraft? shown = null;
        Task<OcrResult>? pending = null;
        Func<string, CancellationToken, Task<bool>>? savedPublish = null;
        scenario.Recognize = token =>
        {
            started.TrySetResult(token);
            return engine.Task;
        };
        var review = scenario.Capture.ReviewRegionsAsync(Screenshot, (draft, publish, token) =>
        {
            shown = draft;
            savedPublish = publish;
            pending = draft.RecognizeRegionAsync(Region, token);
            return dismiss.Task.WaitAsync(timeout.Token);
        }, cancellationToken: owner.Token);

        string path;
        try
        {
            var backendToken = await started.Task.WaitAsync(timeout.Token);
            using var cancellation = backendToken.Register(() => cancelled.TrySetResult());
            path = Assert.IsType<string>(scenario.OcrPath);
            Assert.True(File.Exists(path));
            if (superseded)
            {
                owner.Cancel();
            }
            dismiss.TrySetResult();
            await cancelled.Task.WaitAsync(timeout.Token);
            Assert.False(review.IsCompleted);
            Assert.True(File.Exists(path));
        }
        finally
        {
            dismiss.TrySetResult();
            engine.TrySetResult(OcrResult.Success("late synthetic result", "test"));
        }

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending!.WaitAsync(timeout.Token));
        if (superseded)
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => review.WaitAsync(timeout.Token));
        }
        else
        {
            Assert.Null(await review.WaitAsync(timeout.Token));
        }
        Assert.False(Assert.IsType<OcrReviewDraft>(shown).CanRecognizeRegions);
        Assert.NotNull(savedPublish);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => savedPublish("synthetic late edit", default));
        Assert.False(File.Exists(path));
        Assert.False(Directory.Exists(Path.GetDirectoryName(path)));
        Assert.False(scenario.Clipboard.LastWriteToken.CanBeCanceled);
        Assert.Empty(scenario.Items);
        Assert.Empty(scenario.Feedback);
    }

    /// <summary>A cancelled individual region releases the slot after cleanup and leaves the review usable.</summary>
    [Fact]
    public async Task CancellingRegionAllowsAnotherCropInTheSameReview()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var scenario = new FeedbackCaptureTests.CaptureScenario(captureHistory: true);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var engine = new TaskCompletionSource<OcrResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        scenario.Recognize = _ =>
        {
            if (scenario.OcrCalls == 1)
            {
                started.TrySetResult();
                return engine.Task;
            }
            return Task.FromResult(OcrResult.Success("next synthetic region", "test"));
        };

        Assert.Null(await scenario.Capture.ReviewRegionsAsync(Screenshot, async (draft, _, token) =>
        {
            using var region = CancellationTokenSource.CreateLinkedTokenSource(token);
            var pending = draft.RecognizeRegionAsync(Region, region.Token);
            string path;
            try
            {
                await started.Task.WaitAsync(token);
                path = Assert.IsType<string>(scenario.OcrPath);
                region.Cancel();
            }
            finally
            {
                engine.TrySetResult(OcrResult.Success("cancelled synthetic region", "test"));
            }
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(token));
            Assert.False(File.Exists(path));
            Assert.True(draft.CanRecognizeRegions);
            Assert.Equal("next synthetic region", (await draft.RecognizeRegionAsync(Region, token)).Text);
        }, cancellationToken: timeout.Token));
        Assert.Equal(2, scenario.OcrCalls);
        Assert.False(scenario.Clipboard.LastWriteToken.CanBeCanceled);
        Assert.Empty(scenario.Items);
        Assert.Empty(scenario.Feedback);
    }

    /// <summary>Returns a structured outcome without exposing raw backend failures to the editor.</summary>
    [Theory]
    [InlineData(OcrOutcome.Success, OcrOutcome.NoText)]
    [InlineData(OcrOutcome.NoText, OcrOutcome.NoText)]
    [InlineData(OcrOutcome.EngineUnavailable, OcrOutcome.EngineUnavailable)]
    [InlineData(OcrOutcome.Failed, OcrOutcome.Failed)]
    [InlineData(null, OcrOutcome.Failed)]
    public async Task UnusableRegionsReturnOnlyAnOutcome(OcrOutcome? backendOutcome, OcrOutcome expected)
    {
        await using var scenario = new FeedbackCaptureTests.CaptureScenario(captureHistory: true);
        var writeCount = 0;
        scenario.Clipboard.TextWrite = _ =>
        {
            writeCount++;
            return Task.CompletedTask;
        };
        scenario.Recognize = _ => backendOutcome is { } outcome
            ? Task.FromResult(new OcrResult(outcome, outcome == OcrOutcome.Success ? " " : "synthetic backend detail",
                "test", "synthetic backend error"))
            : Task.FromException<OcrResult>(new IOException("Synthetic engine failure."));

        Assert.Null(await scenario.Capture.ReviewRegionsAsync(Screenshot, async (draft, _, token) =>
        {
            var result = await draft.RecognizeRegionAsync(Region, token);
            Assert.Equal(expected, result.Outcome);
            Assert.Null(result.Text);
            Assert.Null(result.Error);
            Assert.Null(result.Engine);
        }));
        Assert.False(File.Exists(scenario.OcrPath));
        Assert.Equal(0, writeCount);
        Assert.Empty(scenario.Items);
        Assert.Empty(scenario.Feedback);
    }

    /// <summary>A cancelled copy request that never reached the writer leaves the review usable.</summary>
    [Fact]
    public async Task CopyCancellationBeforeSubmissionLeavesReviewUsable()
    {
        const string edited = "synthetic confirmed edit";
        await using var scenario = new FeedbackCaptureTests.CaptureScenario(captureHistory: true);
        var writes = new List<string>();
        scenario.Clipboard.TextWrite = text =>
        {
            writes.Add(text);
            return Task.CompletedTask;
        };

        var result = await scenario.Capture.ReviewRegionsAsync(Screenshot, async (draft, publish, token) =>
        {
            using var request = new CancellationTokenSource();
            request.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => publish("synthetic omitted edit", request.Token));
            Assert.Empty(writes);
            Assert.False(draft.CopyUnconfirmed);
            Assert.True(draft.CanRecognizeRegions);
            Assert.Equal(OcrOutcome.NoText, (await draft.RecognizeRegionAsync(Region, token)).Outcome);
            Assert.True(await publish(edited, token));
        });

        Assert.Equal(edited, result);
        Assert.Equal(edited, Assert.Single(writes));
        Assert.Equal(edited, Assert.Single(scenario.Items).Text);
    }

    /// <summary>Standalone drafts preserve the read-only preview and never invoke recognition.</summary>
    [Fact]
    public async Task StandaloneDraftHasNoRegionRecognizer()
    {
        var draft = new OcrReviewDraft(Screenshot, "standalone synthetic draft");
        Assert.False(draft.StartsWithRegions);
        Assert.False(draft.CanRecognizeRegions);
        await Assert.ThrowsAsync<InvalidOperationException>(() => draft.RecognizeRegionAsync(Region, default));
    }
}

public sealed partial class OcrReviewTests
{
    /// <summary>A timed-out or cancelled receipt blocks further operations and cannot archive a late write.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RegionReviewBlocksFurtherOperationsAfterUnconfirmedCopy(bool cancelReceiptWait)
    {
        var clock = new ConfirmationClock();
        await using var scenario = new FeedbackCaptureTests.CaptureScenario(captureHistory: true, clipboardClock: clock);
        var lateReceipt = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writes = 0;
        scenario.Clipboard.TextWrite = _ =>
        {
            writes++;
            return lateReceipt.Task;
        };

        try
        {
            Assert.Null(await scenario.Capture.ReviewRegionsAsync([1, 2, 3], async (draft, publish, token) =>
            {
                using var request = CancellationTokenSource.CreateLinkedTokenSource(token);
                var copy = publish("synthetic region edit", request.Token);
                Assert.Equal(1, writes);
                if (cancelReceiptWait)
                {
                    request.Cancel();
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => copy.WaitAsync(TimeSpan.FromSeconds(5)));
                }
                else
                {
                    clock.Expire();
                    Assert.False(await copy.WaitAsync(TimeSpan.FromSeconds(5)));
                }
                Assert.True(draft.CopyUnconfirmed);
                Assert.False(draft.CanRecognizeRegions);
                Assert.False(await publish("synthetic duplicate", token));
                await Assert.ThrowsAsync<InvalidOperationException>(() => draft.RecognizeRegionAsync([4, 5], token));
                Assert.False(lateReceipt.Task.IsCompleted);
                Assert.Empty(scenario.Items);
            }));
        }
        finally
        {
            lateReceipt.TrySetResult();
        }
        Assert.True(clock.Disposed);
        Assert.Equal(1, writes);
        Assert.Equal(0, scenario.OcrCalls);
        Assert.Empty(scenario.Items);
        Assert.Empty(scenario.Feedback);
    }
}
