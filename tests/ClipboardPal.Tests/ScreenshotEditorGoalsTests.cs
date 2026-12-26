using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Input;
using ClipboardPal.Platform;
using SkiaSharp;

namespace ClipboardPal.Tests;

public sealed partial class ScreenshotEditorTests
{
    /// <summary>Changes context during a press without committing a partial stroke or losing existing marks.</summary>
    [Fact]
    public Task SwitchingGoalsCancelsUnfinishedInkAndPreservesTheCrop() =>
        InEditor((window, editor) =>
        {
            SelectRegion(window);
            Assert.Contains("active", editor.GetControl<Button>("ScreenshotGoal").Classes);
            Assert.True(editor.GetControl<Button>("CopyButton").IsEffectivelyVisible);
            Assert.True(editor.GetControl<Button>("SaveButton").IsEffectivelyVisible);
            Click(window, editor, "MarkupGoal");
            Click(window, editor, "RedactButton");
            Drag(window, new Point(50, 55), new Point(85, 85));
            Click(window, editor, "PencilButton");
            window.MouseDown(new Point(120, 110), MouseButton.Left);
            window.MouseMove(new Point(170, 120), RawInputModifiers.LeftMouseButton);
            window.KeyPress(
                key: Key.D3,
                modifiers: RawInputModifiers.Alt,
                physicalKey: PhysicalKey.Digit3,
                keySymbol: null);
            window.MouseUp(new Point(174, 123), MouseButton.Left);
            Assert.Contains("active", editor.GetControl<Button>("TextGoal").Classes);
            Assert.True(editor.GetControl<Button>("ReviewRegionsButton").IsEffectivelyVisible);
            Assert.False(editor.GetControl<Button>("CopyButton").IsEffectivelyVisible);
            Assert.False(editor.GetControl<Button>("NumberButton").IsEffectivelyVisible);
            Assert.Single(editor.GetControl<Panel>("AnnotationLayer").Children);
            Assert.Equal(Selection, editor.GetControl<Rectangle>("Marquee").Bounds);
            Click(window, editor, "RecordingGoal");
            Assert.True(editor.GetControl<Button>("RecordButton").IsEffectivelyVisible);
            Click(window, editor, "MarkupGoal");
            Assert.True(editor.GetControl<RadioButton>("PencilButton").IsChecked);
            using var png = ExportDesktop(editor);
            Assert.Equal(SKColors.Black, AtSelection(png, 60, 65));
            Assert.Equal(Background, AtSelection(png, 125, 111));
        });

    /// <summary>Moves the visible topmost object and round-trips movement and deletion through undo and redo.</summary>
    [Fact]
    public Task ExistingMarksCanMoveAndDeleteWithoutExportingTheirEditorOutline() =>
        InEditor((window, editor) =>
        {
            SelectRegion(window);
            Click(window, editor, "MarkupGoal");
            Click(window, editor, "RedactButton");
            Drag(window, new Point(80, 65), new Point(120, 95));
            Click(window, editor, "RectangleButton");
            Drag(window, new Point(65, 50), new Point(155, 110));
            Click(window, editor, "EditMarkButton");
            // The rectangle was drawn last. Its transparent interior must let the selection reach the mask.
            Drag(window, new Point(100, 80), new Point(165, 105));
            var marks = editor.GetControl<Panel>("AnnotationLayer").Children;
            var mask = Assert.IsType<ScreenshotAnnotation>(marks[0]);
            Assert.Equal(new Vector(65, 25), mask.Offset);
            Assert.True(editor.GetControl<Rectangle>("SelectedMarkOutline").IsVisible);
            using (var moved = ExportDesktop(editor))
            {
                Assert.Equal(SKColors.Black, AtSelection(moved, 165, 105));
                Assert.Equal(Background, AtSelection(moved, 100, 80));
                Assert.Equal(Background, AtSelection(moved, 178, 87));
            }
            Click(window, editor, "UndoButton");
            Assert.Equal(default, mask.Offset);
            Click(window, editor, "RedoButton");
            Assert.Equal(new Vector(65, 25), mask.Offset);
            Click(window, editor, "DeleteMarkButton");
            Assert.Single(marks);
            Click(window, editor, "UndoButton");
            Assert.Same(mask, marks[0]);
            using var restored = ExportDesktop(editor);
            Assert.Equal(SKColors.Black, AtSelection(restored, 165, 105));
            Click(window, editor, "RedoButton");
            Assert.Single(marks);
        });

    /// <summary>Clamps a fractional mask to the crop edge and restores an interrupted object move on Escape.</summary>
    [Fact]
    public Task MovedMaskStillCoversTheLastFractionalPixelAndEscapeRestoresItsPosition() =>
        InEditor((window, editor) =>
        {
            SelectRegion(window);
            Click(window, editor, "MarkupGoal");
            Click(window, editor, "RedactButton");
            Drag(window, new Point(160.25, 100.25), new Point(199.75, 135.75));
            Click(window, editor, "EditMarkButton");
            Drag(window, new Point(179, 120), new Point(396, 120));
            var layer = editor.GetControl<Panel>("AnnotationLayer");
            var mask = Assert.IsType<ScreenshotAnnotation>(Assert.Single(layer.Children));
            Assert.Equal(Selection.Right, mask.MarkBounds.Right);
            var committed = mask.Offset;
            window.MouseDown(new Point(281, 120), MouseButton.Left);
            window.MouseMove(new Point(260, 120), RawInputModifiers.LeftMouseButton);
            Assert.NotEqual(committed, mask.Offset);
            window.KeyPress(
                key: Key.Escape,
                modifiers: RawInputModifiers.None,
                physicalKey: PhysicalKey.Escape,
                keySymbol: null);
            window.KeyRelease(
                key: Key.Escape,
                modifiers: RawInputModifiers.None,
                physicalKey: PhysicalKey.Escape,
                keySymbol: null);
            window.MouseUp(new Point(260, 120), MouseButton.Left);
            Assert.Equal(committed, mask.Offset);
            Assert.Equal(Selection, editor.GetControl<Rectangle>("Marquee").Bounds);
            editor.Focus();
            window.KeyPress(
                key: Key.Left,
                modifiers: RawInputModifiers.None,
                physicalKey: PhysicalKey.ArrowLeft,
                keySymbol: null);
            Assert.Equal(committed - new Vector(1, 0), mask.Offset);
            window.KeyPress(
                key: Key.Right,
                modifiers: RawInputModifiers.None,
                physicalKey: PhysicalKey.ArrowRight,
                keySymbol: null);
            Assert.Equal(committed, mask.Offset);
            using var source = new SKBitmap(561, 401);
            source.Erase(Background);
            using var input = source.Encode(SKEncodedImageFormat.Png, 100);
            window.UpdateLayout();
            using var output = SKBitmap.Decode(CaptureRenderer.BuildAnnotatedPngPreCropped(
                png: input.ToArray(),
                annotations: layer,
                viewport: editor.Bounds.Size,
                selection: Selection));
            Assert.Equal(SKColors.Black, output.GetPixel(output.Width - 1, 201));
            Assert.Equal(Background, output.GetPixel(output.Width - 1, 110));
        });
}
