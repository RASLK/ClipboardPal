using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using SkiaSharp;

namespace ClipboardPal.Tests;

public sealed partial class CaptureWorkflowTests
{
    /// <summary>Waits for the hidden editor to show the retained frame after a failed attempt.</summary>
    private static async Task WaitForRetryAsync(Window window, ScreenshotOverlayWindow editor, Frames source,
        CancellationToken token)
    {
        while ((!window.IsVisible || editor.IsRecognizingText || source.Count == 0) && !source.Finished.IsCompleted)
        {
            await Task.Delay(10, token);
        }
        Assert.False(source.Finished.IsCompleted);
        Assert.True(window.IsVisible);
        window.UpdateLayout();
    }

    /// <summary>A disconnected destination must not replace the first live crop with a later desktop.</summary>
    /// <param name="refresh">Explicitly return to live mode instead of saving the same crop</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task LiveExportKeepsPixelsUntilExplicitRefresh(bool refresh) =>
        InEditorAsync(ScreenshotTiming.Live, async (window, editor, source, scenario, settings, token) =>
        {
            Select(window);
            source.Color = SKColors.Green;
            Click(window, editor, "SaveButton");
            await WaitForRetryAsync(window, editor, source, token);
            Assert.Equal(2, source.Count);
            Assert.True(editor.GetControl<Image>("FrozenFrame").IsVisible);
            Assert.False(editor.GetControl<Button>("PrecisionButton").IsEnabled);
            Assert.Empty(scenario.Feedback);
            source.Color = SKColors.Blue;
            Directory.CreateDirectory(settings.ScreenshotFolder);
            if (refresh)
            {
                Click(window, editor, "LiveFrame");
                window.UpdateLayout();
            }
            Click(window, editor, "SaveButton");
            await source.Finished.WaitAsync(token);
            using var png = SKBitmap.Decode(Assert.Single(Directory.GetFiles(settings.ScreenshotFolder)));
            Assert.Equal(new SKSizeI(120, 80), png.Info.Size);
            Assert.Equal(refresh ? SKColors.Blue : SKColors.Green, png.GetPixel(10, 10));
            Assert.Equal(refresh ? 3 : 2, source.Count);
            Assert.Null(editor.GetControl<Image>("FrozenFrame").Source);
        }, missingDestination: true);

    /// <summary>A failed recognition keeps the same pixels available to the next explicit command.</summary>
    [Fact]
    public Task FailedRecognitionRetainsTheOriginalLiveSelection() =>
        InEditorAsync(ScreenshotTiming.Live, async (window, editor, source, scenario, _, token) =>
        {
            var images = new List<byte[]>();
            var visibility = new List<bool>();
            editor.RecognitionVisibilityChanged += visibility.Add;
            scenario.Clipboard.ImageWrite = bytes => { images.Add(bytes); return Task.CompletedTask; };
            source.Color = SKColors.Green;
            Select(window);
            Click(window, editor, "TextGoal");
            window.UpdateLayout();
            Click(window, editor, "CopyTextButton");
            await WaitForRetryAsync(window, editor, source, token);
            Assert.Equal(1, scenario.OcrCalls);
            Assert.Empty(images);
            Assert.Equal([true, false], visibility);
            Assert.True(editor.GetControl<Button>("ReviewRegionsButton").IsEffectivelyVisible);
            source.Color = SKColors.Blue;
            await editor.HandleEscapeAsync();
            await source.Finished.WaitAsync(token);
            using var png = SKBitmap.Decode(Assert.Single(images));
            Assert.Equal(SKColors.Green, png.GetPixel(10, 10));
            Assert.Equal(2, source.Count);
        });

    /// <summary>A late native write is neither an OCR failure nor proof that the clipboard stayed unchanged.</summary>
    [Fact]
    public Task RecognitionRetryNeverClaimsAnUnconfirmedCopyFailed()
    {
        var clock = new OcrReviewTests.ConfirmationClock();
        return InEditorAsync(ScreenshotTiming.Frozen, async (window, editor, source, scenario, _, token) =>
        {
            var native = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var writes = 0;
            scenario.Recognize = _ => Task.FromResult(OcrResult.Success("synthetic", "fixture"));
            scenario.Clipboard.TextWrite = _ => { writes++; started.TrySetResult(); return native.Task; };
            Select(window);
            Click(window, editor, "TextGoal");
            window.UpdateLayout();
            Click(window, editor, "CopyTextButton");
            try
            {
                await started.Task.WaitAsync(token);
                clock.Expire();
                await WaitForRetryAsync(window, editor, source, token);
                Assert.Equal(new LocalizationService()["shot.copy.unconfirmed"], editor.GetControl<TextBlock>("GoalStatus").Text);
                Assert.Empty(scenario.Items);
            }
            finally
            {
                native.TrySetResult();
            }
            Click(window, editor, "CancelButton");
            await source.Finished.WaitAsync(token);
            Assert.Equal(1, writes);
            Assert.Single(scenario.Feedback);
        }, clipboardClock: clock);
    }

    /// <summary>A failed acquisition must not offer OCR on a nonexistent live crop.</summary>
    [Fact]
    public Task RecognitionRetryExplainsMissingCaptureBeforeRunningOcr() =>
        InEditorAsync(ScreenshotTiming.Live, async (window, editor, source, scenario, _, token) =>
        {
            source.Missing = true;
            Select(window);
            Click(window, editor, "TextGoal");
            window.UpdateLayout();
            Click(window, editor, "CopyTextButton");
            await WaitForRetryAsync(window, editor, source, token);
            Assert.Equal(0, scenario.OcrCalls);
            Assert.Equal(new LocalizationService()["screenshot.error.capture"], editor.GetControl<TextBlock>("GoalStatus").Text);
            Assert.Null(editor.GetControl<Image>("FrozenFrame").Source);
            Click(window, editor, "CancelButton");
        });

    /// <summary>Only an explicit second attempt can publish text after a transient recognition failure.</summary>
    [Fact]
    public Task RecognitionRetryReusesTheCropAfterAnEngineError() =>
        InEditorAsync(ScreenshotTiming.Live, async (window, editor, source, scenario, _, token) =>
        {
            var writes = new List<string>();
            scenario.Recognize = _ => scenario.OcrCalls == 1
                ? throw new IOException("Synthetic engine error")
                : Task.FromResult(OcrResult.Success("recovered", "fixture"));
            scenario.Clipboard.TextWrite = value => { writes.Add(value); return Task.CompletedTask; };
            Select(window);
            Click(window, editor, "TextGoal");
            window.UpdateLayout();
            Click(window, editor, "CopyTextButton");
            await WaitForRetryAsync(window, editor, source, token);
            Assert.Empty(writes);
            source.Missing = true;
            Click(window, editor, "CopyTextButton");
            await source.Finished.WaitAsync(token);
            Assert.Equal("recovered", Assert.Single(writes));
            Assert.Equal(2, scenario.OcrCalls);
            Assert.Equal(2, source.Count);
        });

    /// <summary>A rejected file write leaves the same frozen pixels, editable marks and a working Save command.</summary>
    [Fact]
    public Task StillExportRetryKeepsTheFrozenFrameAndCorrectedRedaction() =>
        InEditorAsync(ScreenshotTiming.Frozen, async (window, editor, source, scenario, settings, token) =>
        {
            var text = new LocalizationService();
            var status = editor.GetControl<TextBlock>("GoalStatus");
            var writes = 0;
            scenario.Clipboard.ImageWrite = _ => { writes++; return Task.CompletedTask; };
            Select(window);
            Click(window, editor, "MarkupGoal");
            window.UpdateLayout();
            Click(window, editor, "RedactButton");
            window.MouseDown(new Point(50, 65), MouseButton.Left);
            window.MouseMove(new Point(79, 91), RawInputModifiers.LeftMouseButton);
            window.MouseUp(new Point(79, 91), MouseButton.Left);

            Click(window, editor, "SaveButton");
            while (status.Text != text["screenshot.error.file"])
            {
                await Task.Delay(10, token);
            }
            Assert.True(window.IsVisible);
            Assert.False(source.Finished.IsCompleted);
            Assert.Equal(1, source.Count);
            Assert.Empty(scenario.Feedback);
            Assert.False(Directory.Exists(settings.ScreenshotFolder));

            window.UpdateLayout();
            Click(window, editor, "EditMarkButton");
            window.MouseDown(new Point(60, 75), MouseButton.Left);
            window.MouseMove(new Point(100, 85), RawInputModifiers.LeftMouseButton);
            window.MouseUp(new Point(100, 85), MouseButton.Left);
            Directory.CreateDirectory(settings.ScreenshotFolder);
            source.Color = SKColors.Green;
            window.UpdateLayout();
            Click(window, editor, "SaveButton");
            await source.Finished.WaitAsync(token);
            Assert.Equal(1, source.Count);
            Assert.Equal(0, writes);
            Assert.Equal(0, scenario.OcrCalls);
            Assert.Equal(FeedbackKind.Success, Assert.Single(scenario.Feedback).Kind);
            using var png = SKBitmap.Decode(Assert.Single(Directory.GetFiles(settings.ScreenshotFolder)));
            Assert.Equal(new SKSizeI(120, 80), png.Info.Size);
            Assert.Equal(SKColors.Red, png.GetPixel(30, 25));
            Assert.Equal(SKColors.Black, png.GetPixel(70, 35));
        }, missingDestination: true);

    /// <summary>Escape drops a pending live save while shutdown waits for the read without restoring the host.</summary>
    /// <param name="shutdown">Whether to cancel by shutting down the editor or use Escape and retry from the restored window</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task StillExportRetryJoinsCancelledLiveReads(bool shutdown) =>
        InEditorAsync(ScreenshotTiming.Live, async (window, editor, source, scenario, settings, token) =>
        {
            Select(window);
            source.Started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            source.Block = true;
            Click(window, editor, "SaveButton");
            await source.Started.Task.WaitAsync(token);
            Assert.False(window.IsVisible);
            if (shutdown)
            {
                await editor.StopAsync().WaitAsync(token);
                Assert.False(window.IsVisible);
            }
            else
            {
                await editor.HandleEscapeAsync();
                while (!window.IsVisible)
                {
                    await Task.Delay(10, token);
                }
                var text = new LocalizationService();
                Assert.Equal(text["shot.editor.save.cancelled"], editor.GetControl<TextBlock>("GoalStatus").Text);
                Assert.False(source.Finished.IsCompleted);
            }
            Assert.True(source.Aborted);
            Assert.Equal(1, source.Count);
            Assert.Empty(Directory.GetFiles(settings.ScreenshotFolder));
            Assert.Empty(scenario.Feedback);
            if (!shutdown)
            {
                source.Block = false;
                window.UpdateLayout();
                Click(window, editor, "SaveButton");
                await source.Finished.WaitAsync(token);
                Assert.Single(Directory.GetFiles(settings.ScreenshotFolder));
                Assert.Equal(2, source.Count);
            }
        });
}
