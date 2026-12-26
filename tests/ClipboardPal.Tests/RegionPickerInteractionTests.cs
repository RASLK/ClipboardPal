using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media.Imaging;
using ClipboardPal.Core.Services;
using SkiaSharp;

namespace ClipboardPal.Tests;

[Collection("Feedback rendering")]
public sealed class RegionPickerInteractionTests
{
    /// <summary>
    /// Opens a headless region picker and checks that Escape dismisses it before any pointer gesture
    /// </summary>
    [Fact]
    public async Task EscapeCancelsBeforeTheFirstPointerGesture()
    {
        var session = HeadlessTestHost.For<FeedbackRenderTests.RenderApplication>();
        await session.Dispatch(() =>
        {
            using var fixture = new SKBitmap(100, 100);
            fixture.Erase(SKColors.White);
            using var encoded = fixture.Encode(SKEncodedImageFormat.Png, 100);
            using var stream = encoded.AsStream();
            using var bitmap = new Bitmap(stream);
            var picker = new RegionPickerWindow(bitmap, new LocalizationService());
            picker.Show();
            try
            {
                Assert.True(picker.FindControl<Canvas>("Surface")!.IsFocused);
                picker.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                Assert.False(picker.IsVisible);
                Assert.Null(picker.Result);
            }
            finally
            {
                if (picker.IsVisible)
                    picker.Close();
            }
        }, CancellationToken.None);
    }

    /// <summary>
    /// Checks the exact pixel dimensions and first and last colors when a crop reaches the source image edges
    /// </summary>
    [Fact]
    public void RegionCropUsesOriginalPixelsAndKeepsTheFinalRowAndColumn()
    {
        using var bitmap = new SKBitmap(110, 75);
        bitmap.Erase(SKColors.White);
        bitmap.SetPixel(20, 15, SKColors.Blue);
        bitmap.SetPixel(109, 74, SKColors.Red);
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        var png = MainWindow.CropToPng(encoded.ToArray(), new PixelRect(20, 15, 90, 60));
        using var cropped = SKBitmap.Decode(png);
        Assert.Equal((90, 60), (cropped.Width, cropped.Height));
        Assert.Equal(SKColors.Blue, cropped.GetPixel(0, 0));
        Assert.Equal(SKColors.Red, cropped.GetPixel(89, 59));
    }

    /// <summary>
    /// Drags outside both image edges, moves the clamped selection, and checks the resulting region stays inside the original bitmap
    /// </summary>
    /// <param name="useKeyboard">Whether to confirm by Enter instead of clicking the accept button</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SelectionCanBeMovedAfterDraggingBeyondBothImageEdges(bool useKeyboard)
    {
        var session = HeadlessTestHost.For<FeedbackRenderTests.RenderApplication>();
        await session.Dispatch(() =>
        {
            using var fixture = new SKBitmap(40, 160);
            fixture.Erase(SKColors.White);
            using var encoded = fixture.Encode(SKEncodedImageFormat.Png, 100);
            using var stream = encoded.AsStream();
            using var bitmap = new Bitmap(stream);
            var picker = new RegionPickerWindow(bitmap, new LocalizationService());
            picker.Show();
            try
            {
                picker.UpdateLayout();
                var surface = picker.FindControl<Canvas>("Surface")!;
                var preview = picker.FindControl<Image>("Preview")!;
                if (useKeyboard)
                    picker.FindControl<Button>("ZoomInButton")!.Focus();
                var previewBounds = preview.Bounds;
                var start = AtWindow(new Point(previewBounds.Left - 10, previewBounds.Center.Y - 50));
                var end = AtWindow(new Point(previewBounds.Right + 10, previewBounds.Center.Y + 50));

                picker.MouseDown(start, MouseButton.Left);
                picker.MouseMove(end, RawInputModifiers.LeftMouseButton);
                picker.MouseUp(end, MouseButton.Left);

                picker.UpdateLayout();
                var marquee = picker.FindControl<Rectangle>("Marquee")!;
                var center = AtWindow(marquee.Bounds.Center);
                var moved = center + new Vector(5, 5);
                picker.MouseDown(center, MouseButton.Left);
                picker.MouseMove(moved, RawInputModifiers.LeftMouseButton);
                picker.MouseUp(moved, MouseButton.Left);

                if (useKeyboard)
                    picker.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "\r");
                else
                {
                    var accept = picker.FindControl<Button>("AcceptButton")!;
                    accept.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                }
                Assert.NotNull(picker.Result);
                var selected = picker.Result.Value;
                Assert.Equal(0, selected.X);
                Assert.Equal(bitmap.PixelSize.Width, selected.Width);
                Assert.InRange(selected.Y, 1, bitmap.PixelSize.Height - 1);
                Assert.InRange(selected.Bottom, selected.Y + 4, bitmap.PixelSize.Height);

                // Translate image surface points to the coordinates expected by headless window input
                Point AtWindow(Point point) => surface.TranslatePoint(point, picker)!.Value;
            }
            finally
            {
                if (picker.IsVisible)
                    picker.Close();
            }
        }, CancellationToken.None);
    }
}
