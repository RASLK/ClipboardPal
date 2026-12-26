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
