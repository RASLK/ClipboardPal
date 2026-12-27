using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using SkiaSharp;

namespace ClipboardPal.Tests;

public sealed partial class CaptureWorkflowTests
{
    /// <summary>Copies the selected PNG once through the platform shortcut while keeping the Escape OCR preference.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task CaptureClarityCopyUsesTheSelectedFrameAndKeepsEscapeOcr(bool escape) =>
        InEditorAsync(ScreenshotTiming.Frozen, async (window, editor, source, scenario, settings, token) =>
        {
            settings.ScreenshotEscSavesOcrText = true;
            source.Color = SKColors.Green;
            scenario.Recognize = _ => Task.FromResult(OcrResult.Success("synthetic caption", "test"));
            var writes = new List<byte[]>();
            scenario.Clipboard.ImageWrite = png => { writes.Add(png); return Task.CompletedTask; };
            Select(window);
            Click(window, editor, "TextGoal");

            if (escape)
            {
                window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            }
            else
            {
                PressCaptureCopy(window, closesEditor: true);
            }

            await source.Finished.WaitAsync(token);
            using var png = SKBitmap.Decode(Assert.Single(writes));
            Assert.Equal(new SKSizeI(120, 80), png.Info.Size);
            Assert.Equal(SKColors.Red, png.GetPixel(10, 10));
            Assert.Equal(1, source.Count);
            Assert.Equal("synthetic caption", Assert.Single(scenario.Items, item => item.Type == ClipItemType.Image).OcrText);
            Assert.Equal(escape ? 1 : 0, scenario.Items.Count(item => item.Type == ClipItemType.Text));
        }, captureHistory: true);

    /// <summary>Leaves crop gestures, modified shortcuts, and open options in control of their current action.</summary>
    [Fact]
    public Task CaptureClarityCopyDefersToActiveSelectionAndOptions() =>
        InEditorAsync(ScreenshotTiming.Live, async (window, editor, source, scenario, _, token) =>
        {
            Assert.Equal(OperatingSystem.IsMacOS() ? "Esc" : "Ctrl+C",
                editor.GetControl<TextBlock>("CopyShortcutLabel").Text);
            var writes = 0;
            scenario.Clipboard.ImageWrite = _ => { writes++; return Task.CompletedTask; };
            var from = new Point(30, 50);
            var to = new Point(150, 130);
            window.MouseDown(from, MouseButton.Left);
            window.MouseMove(to, RawInputModifiers.LeftMouseButton);
            var copy = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            window.KeyPress(Key.C, copy, PhysicalKey.C, null);
            Assert.True(window.IsVisible);
            window.MouseUp(to, MouseButton.Left);
            window.UpdateLayout();
            window.KeyPress(Key.C, copy, PhysicalKey.C, null);
            window.KeyRelease(Key.C, copy, PhysicalKey.C, null);
            Assert.Equal(0, writes);
            Assert.Equal(1, source.Count);
            PressCaptureCopy(window, closesEditor: false, extra: RawInputModifiers.Shift);
            Assert.True(window.IsVisible);

            foreach (var name in new[] { "PrecisionButton", "ExportOptions", "RecordingOptions" })
            {
                if (name == "RecordingOptions")
                {
                    Click(window, editor, "RecordingGoal");
                    window.UpdateLayout();
                }
                var button = editor.GetControl<Button>(name);
                button.Flyout!.ShowAt(button);
                Assert.True(button.Flyout.IsOpen);
                if (name == "PrecisionButton")
                {
                    var constraint = editor.GetControl<ComboBox>("ConstraintMode");
                    constraint.SelectedIndex = constraint.ItemCount - 1;
                    window.UpdateLayout();
                    var width = editor.GetControl<TextBox>("ConstraintWidth");
                    Assert.True(width.Focus());
                    width.SelectAll();
                }
                PressCaptureCopy(window, closesEditor: false);
                Assert.True(button.Flyout.IsOpen);
                Assert.True(window.IsVisible);
                Assert.Equal(0, writes);
                Assert.Equal(1, source.Count);
                await editor.HandleEscapeAsync();
                Assert.False(button.Flyout.IsOpen);
            }

            editor.Focus();
            Assert.Equal(0, writes);
            PressCaptureCopy(window, closesEditor: true);
            await source.Finished.WaitAsync(token);
            Assert.Equal(1, writes);
            Assert.Equal(2, source.Count);
        });

    /// <summary>Releases the copy chord only for actions that leave the editor open.</summary>
    /// <param name="window">Headless window receiving the key event</param>
    /// <param name="closesEditor">Whether the key press confirms the capture and ends the session</param>
    /// <param name="extra">Optional modifiers used to test a different chord</param>
    private static void PressCaptureCopy(Window window, bool closesEditor, RawInputModifiers extra = RawInputModifiers.None)
    {
        var modifiers = extra | (OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control);
        window.KeyPress(Key.C, modifiers, PhysicalKey.C, null);
        // Headless KeyRelease pumps the dispatcher before resolving the window, so even
        // a visible editor can finish confirmation and lose its platform handle mid-call.
        if (!closesEditor)
        {
            window.KeyRelease(Key.C, modifiers, PhysicalKey.C, null);
        }
    }
}
