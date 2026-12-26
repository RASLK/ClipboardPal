using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace ClipboardPal.Platform;

/// <summary>Renders a small nearest-neighbor view of an existing capture at its original resolution.</summary>
internal sealed class CaptureLoupeView : Control
{
    private static readonly Pen OuterAim = new(Brushes.Black, 3);
    private static readonly Pen InnerAim = new(Brushes.White, 1);
    private Bitmap? _bitmap;
    private PixelPoint _center;

    /// <summary>Keeps independent pixel cells visible without changing interpolation on the editor background.</summary>
    public CaptureLoupeView()
    {
        Width = Height = CaptureLoupe.Extent;
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.None);
    }

    /// <summary>Updates the borrowed bitmap and schedules a redraw only when its visible pixels change.</summary>
    internal void Present(Bitmap? bitmap, PixelPoint center = default)
    {
        if (!ReferenceEquals(bitmap, _bitmap) || center != _center)
        {
            _bitmap = bitmap;
            _center = center;
            InvalidateVisual();
        }
    }

    /// <summary>Draws the clipped image neighborhood and outlines the exact center pixel.</summary>
    public override void Render(DrawingContext context)
    {
        if (_bitmap is not { } bitmap)
        {
            return;
        }

        var (source, destination) = CaptureLoupe.Sample(_center, bitmap.PixelSize);
        var unit = bitmap.Size;
        var scaleX = unit.Width / bitmap.PixelSize.Width;
        var scaleY = unit.Height / bitmap.PixelSize.Height;
        context.DrawImage(bitmap, new Rect(source.X * scaleX, source.Y * scaleY,
            source.Width * scaleX, source.Height * scaleY), destination);

        const int offset = CaptureLoupe.Radius * CaptureLoupe.Cell;
        var aim = new Rect(offset, offset, CaptureLoupe.Cell, CaptureLoupe.Cell);
        context.DrawRectangle(null, OuterAim, aim);
        context.DrawRectangle(null, InnerAim, aim);
    }
}
