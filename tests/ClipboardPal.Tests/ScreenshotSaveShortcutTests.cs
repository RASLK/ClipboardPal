using Avalonia;
using Avalonia.Headless;
using Avalonia.Input;
using ClipboardPal.Core.Models;
using SkiaSharp;

namespace ClipboardPal.Tests;

public sealed partial class CaptureWorkflowTests
{
    /// <summary>A save shortcut during the first drag waits for a complete selection before any read or publication.</summary>
    [Fact]
    public Task SaveShortcutRequiresACommittedSelection() =>
        InEditorAsync(ScreenshotTiming.Live, async (window, editor, source, scenario, settings, token) =>
        {
            var start = new Point(30, 50);
            var end = new Point(150, 130);
            var modifier = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            window.KeyPress(
                key: Key.S,
                modifiers: modifier,
                physicalKey: PhysicalKey.S,
                keySymbol: null);
            window.KeyRelease(
                key: Key.S,
                modifiers: modifier,
                physicalKey: PhysicalKey.S,
                keySymbol: null);
            Assert.True(window.IsVisible);
            Assert.False(source.Finished.IsCompleted);
            Assert.Equal(1, source.Count);
            Assert.Empty(Directory.GetFiles(settings.ScreenshotFolder));
            Assert.Empty(scenario.Feedback);

            window.MouseUp(end, MouseButton.Left);
            window.UpdateLayout();
            window.KeyPress(
                key: Key.S,
                modifiers: modifier,
                physicalKey: PhysicalKey.S,
                keySymbol: null);
            await source.Finished.WaitAsync(token);
            Assert.Equal(2, source.Count);
            using var png = SKBitmap.Decode(Assert.Single(Directory.GetFiles(settings.ScreenshotFolder)));
            Assert.Equal(new SKSizeI(120, 80), png.Info.Size);
        });
}
