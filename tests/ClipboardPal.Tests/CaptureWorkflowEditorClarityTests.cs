using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Input;
using ClipboardPal.Core.Models;
using SkiaSharp;

namespace ClipboardPal.Tests;

public sealed partial class CaptureWorkflowTests
{
    /// <summary>Keeps the selected burst frame and toolbar reachable when recording hides still source commands.</summary>
    [Fact]
    public Task EditorClarityKeepsBurstReviewAndCopyAvailableAfterChoosingRecording() =>
        InEditorAsync(ScreenshotTiming.Frozen, async (window, editor, source, scenario, _, token) =>
        {
            var writes = new List<byte[]>();
            scenario.Clipboard.ImageWrite = bytes => { writes.Add(bytes); return Task.CompletedTask; };
            Select(window);
            source.Color = SKColors.Blue;
            Click(window, editor, "BurstButton");
            while (source.Count < 4)
            {
                await Task.Delay(10, token);
            }
            Assert.True(editor.FinishRecording());
            while (!window.IsVisible)
            {
                await Task.Delay(10, token);
            }
            window.UpdateLayout();

            var strip = editor.GetControl<Grid>("BurstStripLayer");
            var openStrip = editor.GetControl<Button>("OpenBurstStrip");
            var frozenFrame = editor.GetControl<Image>("FrozenFrame");
            var originalFrame = frozenFrame.Source;
            Assert.NotNull(originalFrame);
            var reads = source.Count;
            Click(window, editor, "OpenBurstStrip");
            Assert.True(strip.IsEffectivelyVisible);

            var recording = editor.GetControl<Button>("RecordingGoal");
            PressEditorGoalShortcut(window, Key.D4, PhysicalKey.Digit4);
            Assert.DoesNotContain("active", recording.Classes);
            await editor.HandleEscapeAsync();
            Assert.False(strip.IsEffectivelyVisible);
            Assert.Empty(writes);

            PressEditorGoalShortcut(window, Key.D4, PhysicalKey.Digit4);
            window.UpdateLayout();
            Assert.Contains("active", recording.Classes);
            Assert.True(recording.IsEffectivelyVisible);
            Assert.False(openStrip.IsEffectivelyVisible);

            var crop = editor.GetControl<Rectangle>("Marquee");
            var selection = crop.Bounds;
            var toolbar = editor.GetControl<Border>("Toolbar");
            var beforeDrag = toolbar.Bounds.Top;
            var grip = editor.GetControl<Border>("DragHandle");
            var center = grip.TranslatePoint(new Point(grip.Bounds.Width / 2, grip.Bounds.Height / 2), window)!.Value;
            var target = center + new Vector(0, 40);
            window.MouseDown(center, MouseButton.Left);
            window.MouseMove(target, RawInputModifiers.LeftMouseButton);
            window.MouseUp(target, MouseButton.Left);
            window.UpdateLayout();
            Assert.True(toolbar.Bounds.Top > beforeDrag);
            Assert.Equal(selection, crop.Bounds);

            PressEditorGoalShortcut(window, Key.D1, PhysicalKey.Digit1);
            Assert.True(openStrip.IsEffectivelyVisible);
            Assert.Same(originalFrame, frozenFrame.Source);
            PressEditorGoalShortcut(window, Key.D4, PhysicalKey.Digit4);
            Assert.Contains("active", recording.Classes);

            await editor.HandleEscapeAsync();
            await source.Finished.WaitAsync(token);
            Assert.Equal(reads, source.Count);
            using var png = SKBitmap.Decode(Assert.Single(writes));
            Assert.Equal(SKColors.Blue, png.GetPixel(10, 10));
        });

    /// <summary>Delivers an Alt plus digit shortcut through the window's focused control.</summary>
    /// <param name="window">Headless window receiving the shortcut</param>
    /// <param name="key">Logical digit that selects the goal</param>
    /// <param name="physicalKey">Physical key mapped to the same digit</param>
    private static void PressEditorGoalShortcut(Window window, Key key, PhysicalKey physicalKey)
    {
        window.KeyPress(key, RawInputModifiers.Alt, physicalKey, keySymbol: null);
        window.KeyRelease(key, RawInputModifiers.Alt, physicalKey, keySymbol: null);
    }
}
