using Avalonia.Controls;
using Avalonia.Interactivity;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using SkiaSharp;

namespace ClipboardPal.Tests;

public sealed partial class CaptureWorkflowTests
{
    /// <summary>Checks retry, explicit discard and shutdown after a real encoded clip cannot be written.</summary>
    [Theory]
    [InlineData("retry")]
    [InlineData("discard")]
    [InlineData("shutdown")]
    public Task RecordingRecoveryKeepsCompletedFramesUntilTheDecision(string decision) =>
        InEditorAsync(ScreenshotTiming.Frozen, async (window, editor, source, scenario, settings, token) =>
        {
            var opened = new TaskCompletionSource<RecordingRecoveryWindow>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var observer = Window.WindowOpenedEvent.AddClassHandler<Window>((shown, _) =>
            {
                if (shown is RecordingRecoveryWindow recovery)
                {
                    opened.TrySetResult(recovery);
                }
            });
            Select(window);
            Click(window, editor, "RecordingGoal");
            source.ColorForRead = index => index == 2 ? SKColors.Green : SKColors.Blue;
            Click(window, editor, "RecordButton");
            while (source.Count < 4)
            {
                await Task.Delay(10, token);
            }
            Assert.True(editor.FinishRecording());

            var prompt = await opened.Task.WaitAsync(token);
            Assert.True(prompt.IsVisible);
            Assert.False(window.IsVisible);
            Assert.False(source.Finished.IsCompleted);
            Assert.False(editor.FinishRecording());
            Assert.Equal(new LocalizationService()["shot.record.recovery.failed"],
                prompt.GetControl<TextBlock>("ProblemLabel").Text);
            Assert.Empty(scenario.Feedback);

            prompt.Close();
            Assert.True(prompt.IsVisible);
            Assert.False(source.Finished.IsCompleted);
            Assert.Equal(new LocalizationService()["shot.record.recovery.close"],
                prompt.GetControl<TextBlock>("ProblemLabel").Text);
            var reads = source.Count;
            Directory.CreateDirectory(settings.ScreenshotFolder);
            if (decision == "shutdown")
            {
                await editor.StopAsync().WaitAsync(token);
            }
            else
            {
                var command = decision == "retry" ? "RetryButton" : "DiscardButton";
                prompt.GetControl<Button>(command).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await source.Finished.WaitAsync(token);
            }

            Assert.False(prompt.IsVisible);
            Assert.Equal(reads, source.Count);
            var files = Directory.GetFiles(settings.ScreenshotFolder);
            if (decision == "retry")
            {
                Assert.Equal(FeedbackKind.Success, Assert.Single(scenario.Feedback).Kind);
                using var codec = SKCodec.Create(Assert.Single(files));
                Assert.Equal(SKEncodedImageFormat.Webp, codec.EncodedFormat);
                Assert.Equal(new SKSizeI(120, 80), codec.Info.Size);
                Assert.True(codec.FrameCount >= 2);
                using var pixels = new SKBitmap(codec.Info);
                Assert.Equal(SKCodecResult.Success, codec.GetPixels(pixels.Info, pixels.GetPixels(), new SKCodecOptions(0)));
                Assert.Equal(SKColors.Green, pixels.GetPixel(10, 10));
            }
            else
            {
                Assert.Empty(files);
                Assert.Empty(scenario.Feedback);
            }
        }, missingDestination: true);
}
