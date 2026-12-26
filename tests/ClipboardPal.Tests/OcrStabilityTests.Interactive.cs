using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Services;
using ClipboardPal.Platform;
using ClipboardPal.Platform.Ocr;
using SkiaSharp;

namespace ClipboardPal.Tests;

public sealed partial class OcrStabilityTests
{
    /// <summary>
    /// Exercises the production engine order on a generated screenshot. A stalled Vision compiler
    /// must not use its full fifteen-second share before the built-in model gets a chance.
    /// </summary>
    [BundledOcrFact]
    public Task InteractiveRecognitionReadsASyntheticScreenshotWithinTheCallersBudget() =>
        CheckScreenshotAsync(blockPreferred: false);

    /// <summary>Exercises the real isolated model even on a machine where Vision normally wins.</summary>
    [BundledOcrFact]
    public Task StalledPreferredEngineHandsTheScreenshotToTheRealBundledWorker() =>
        CheckScreenshotAsync(blockPreferred: true);

    /// <summary>Runs a generated PNG through the native chain or through a stalled first attempt and the shipped model.</summary>
    /// <param name="blockPreferred">Whether to hold the primary worker until the service cancels it</param>
    /// <returns>Completion after the workers and their shared input have been released</returns>
    private static async Task CheckScreenshotAsync(bool blockPreferred)
    {
        var folder = Directory.CreateTempSubdirectory("clipboardpal-interactive-ocr-");
        try
        {
            var image = Path.Combine(folder.FullName, "sample.png");
            using (var bitmap = new SKBitmap(820, 128))
            using (var canvas = new SKCanvas(bitmap))
            using (var font = new SKFont(SKTypeface.Default, 64))
            using (var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true })
            {
                canvas.Clear(SKColors.White);
                canvas.DrawText(
                    text: "SCREEN TEST 4826",
                    x: 40,
                    y: 86,
                    textAlign: SKTextAlign.Left,
                    font: font,
                    paint: paint);
                using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
                await File.WriteAllBytesAsync(image, png.ToArray());
            }
            var fallback = new OnnxOcrEngine();
            var blocked = new Engine(async token =>
            {
                await Task.Delay(Timeout.Infinite, token);
                return OcrEngineResult.NoText();
            });
            await using var service = blockPreferred
                ? InteractivePair(TimeProvider.System, blocked, fallback)
                : new PlatformOcrService(new LocalizationService());
            using var caller = new CancellationTokenSource(TimeSpan.FromSeconds(13));
            var result = await service.RecognizeAsync(image, caller.Token);
            Assert.Equal(OcrOutcome.Success, result.Outcome);
            if (blockPreferred)
            {
                Assert.Equal(fallback.Name, result.Engine);
            }
            Assert.Equal("SCREENTEST4826", string.Concat(result.Text!.Where(c => !char.IsWhiteSpace(c))));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>
    /// A blocked native worker releases its resources before the caller can start another interactive request.
    /// </summary>
    [Fact]
    public async Task EarlyFallbackWinsOnlyAfterThePreferredWorkerHasDrained()
    {
        var clock = new OcrClock();
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var drain = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var preferred = new Engine(async token =>
        {
            if (Interlocked.Increment(ref calls) > 1)
            {
                return OcrEngineResult.Success("next");
            }
            try
            {
                await Task.Delay(Timeout.Infinite, token);
                return OcrEngineResult.NoText();
            }
            finally
            {
                stopped.TrySetResult();
                await drain.Task.WaitAsync(TimeSpan.FromSeconds(5));
            }
        });
        var fallbackCalls = 0;
        var backup = new Engine(_ =>
        {
            Interlocked.Increment(ref fallbackCalls);
            return Task.FromResult(OcrEngineResult.Success("local", 0.9f));
        });
        await using var service = InteractivePair(clock, preferred, backup);
        var request = service.RecognizeAsync(Image);
        clock.Advance(TimeSpan.FromMilliseconds(1999));
        Assert.Equal(0, fallbackCalls);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var queued = service.RecognizeAsync(Image);
        Assert.False(request.IsCompleted);
        Assert.Equal(1, calls);
        drain.TrySetResult();
        var result = await request.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("local", result.Text);
        Assert.Equal(0.9f, result.Confidence);
        Assert.Equal("next", (await queued.WaitAsync(TimeSpan.FromSeconds(5))).Text);
        Assert.Equal(1, fallbackCalls);
        Assert.Equal(0, clock.ActiveTimers);
    }

    /// <summary>
    /// A blank or failed fallback cannot suppress a later multilingual result or run twice.
    /// </summary>
    /// <param name="empty">Whether the local model returns a blank instead of an unavailable status</param>
    /// <param name="readable">Whether the preferred worker ultimately returns text</param>
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task InconclusiveFallbackPreservesThePreferredAttempt(bool empty, bool readable)
    {
        var clock = new OcrClock();
        var finish = new TaskCompletionSource<OcrEngineResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var preferred = new Engine(token => finish.Task.WaitAsync(token));
        var backup = new Engine(_ =>
        {
            Interlocked.Increment(ref calls);
            started.TrySetResult();
            return Task.FromResult(empty ? OcrEngineResult.NoText() : OcrEngineResult.Unavailable("missing"));
        });
        await using var service = InteractivePair(clock, preferred, backup);
        var request = service.RecognizeAsync(Image);
        clock.Advance(TimeSpan.FromSeconds(2));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(request.IsCompleted);
        finish.TrySetResult(readable ? OcrEngineResult.Success("native") : OcrEngineResult.Failed("unavailable"));
        var result = await request.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(readable ? OcrOutcome.Success : empty ? OcrOutcome.NoText : OcrOutcome.Failed, result.Outcome);
        Assert.Equal(readable ? "native" : null, result.Text);
        Assert.Equal(1, calls);
        Assert.Equal(0, clock.ActiveTimers);
    }

    /// <summary>Checks that fallback cleanup cannot overwrite a valid native result after its original share.</summary>
    [Fact]
    public async Task SlowBackupCleanupDoesNotExpireAnOnTimeNativeResult()
    {
        var clock = new OcrClock();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var preferred = new Engine(async token =>
        {
            await started.Task.WaitAsync(token);
            return OcrEngineResult.Success("native");
        });
        var backup = new Engine(async token =>
        {
            started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, token);
                return OcrEngineResult.NoText();
            }
            finally
            {
                clock.Advance(TimeSpan.FromSeconds(14));
            }
        });
        await using var service = InteractivePair(clock, preferred, backup);
        var request = service.RecognizeAsync(Image);
        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal("native", (await request.WaitAsync(TimeSpan.FromSeconds(5))).Text);
        Assert.Equal(0, clock.ActiveTimers);
    }

    /// <summary>A completed blank survives a stalled fallback even when the shared deadline cancels the last worker.</summary>
    [Fact]
    public async Task CompletedBlankSurvivesAStalledEarlyFallback()
    {
        var clock = new OcrClock();
        var blank = new TaskCompletionSource<OcrEngineResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var preferred = new Engine(token => blank.Task.WaitAsync(token));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var backup = new Engine(async token =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, token);
            return OcrEngineResult.NoText();
        });
        await using var service = InteractivePair(clock, preferred, backup);
        var request = service.RecognizeAsync(Image);
        clock.Advance(TimeSpan.FromSeconds(2));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        blank.SetResult(OcrEngineResult.NoText());
        // The first worker has consumed its reply once it disarms its private timer.
        Assert.True(SpinWait.SpinUntil(() => clock.ActiveTimers == 1, TimeSpan.FromSeconds(5)));
        clock.Advance(TimeSpan.FromSeconds(28));
        Assert.Equal(OcrOutcome.NoText, (await request.WaitAsync(TimeSpan.FromSeconds(5))).Outcome);
        Assert.Equal(0, clock.ActiveTimers);
    }

    /// <summary>Both processes must receive cancellation before the interactive slot is released.</summary>
    /// <param name="shutdown">Whether to stop the service or cancel only the caller</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancellingOverlappingRecognitionStopsBothWorkers(bool shutdown)
    {
        var clock = new OcrClock();
        var both = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var active = 0;
        var engine = new Engine(async token =>
        {
            if (Interlocked.Increment(ref active) == 2)
            {
                both.TrySetResult();
            }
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
        await using var service = InteractivePair(clock, engine, engine);
        using var caller = new CancellationTokenSource();
        var request = service.RecognizeAsync(Image, caller.Token);
        clock.Advance(TimeSpan.FromSeconds(2));
        await both.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (shutdown)
        {
            await service.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        }
        else
        {
            caller.Cancel();
        }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(0, active);
        Assert.Equal(0, clock.ActiveTimers);
    }

    /// <summary>Indexing still uses a single worker, including when a native request exceeds the interactive head start.</summary>
    [Fact]
    public async Task IndexingDoesNotStartAnEarlyFallback()
    {
        var clock = new OcrClock();
        var finish = new TaskCompletionSource<OcrEngineResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = 0;
        var preferred = new Engine(token => finish.Task.WaitAsync(token));
        var backup = new Engine(_ =>
        {
            Interlocked.Increment(ref attempts);
            return Task.FromResult(OcrEngineResult.Success("backup"));
        });
        await using var service = InteractivePair(clock, preferred, backup);
        var request = service.RecognizeForIndexAsync(Image);
        Assert.Equal(2, clock.ActiveTimers);
        clock.Advance(TimeSpan.FromSeconds(8));
        finish.TrySetResult(OcrEngineResult.Success("preferred"));
        Assert.Equal("preferred", (await request.WaitAsync(TimeSpan.FromSeconds(5))).Text);
        Assert.Equal(0, attempts);
        Assert.Equal(0, clock.ActiveTimers);
    }

    /// <summary>Builds a two-worker interactive service with the production deadlines on a controlled clock.</summary>
    /// <param name="clock">Clock controlling admission, worker time and the overall budget</param>
    /// <param name="preferred">Worker admitted immediately</param>
    /// <param name="fallback">Worker allowed to overlap a slow preferred attempt</param>
    /// <returns>A service owned by the test and disposed after all workers drain</returns>
    private static PlatformOcrService InteractivePair(TimeProvider clock, IOcrEngine preferred, IOcrEngine fallback) =>
        new(
            l10n: new LocalizationService(),
            engines: [preferred, fallback],
            timeout: TimeSpan.FromSeconds(30),
            clock: clock,
            interactiveFallbackDelay: TimeSpan.FromSeconds(2));

    private sealed class BundledOcrFactAttribute : FactAttribute
    {
        /// <summary>Requires the same native runtimes as the application package.</summary>
        public BundledOcrFactAttribute()
        {
            if (!new OnnxOcrEngine().IsSupported)
            {
                Skip = "Requires a supported built-in OCR architecture.";
            }
        }
    }
}
