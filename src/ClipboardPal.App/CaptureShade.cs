using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace ClipboardPal;

/// <summary>Shades the desktop outside a crop without tinting its preview or any annotations.</summary>
internal sealed class CaptureShade : Control
{
    private static readonly IBrush Dim = new ImmutableSolidColorBrush(0x70081524);
    private static readonly IBrush Idle = new ImmutableSolidColorBrush(0x45081524);
    private Rect _crop;

    /// <summary>Invalidate only the shade when the selection moves. The viewport owns its size.</summary>
    internal void SetCrop(Rect crop)
    {
        if (_crop != crop)
        {
            _crop = crop;
            InvalidateVisual();
        }
    }

    /// <summary>Four non-overlapping strips avoid allocating a combined geometry on each pointer move.</summary>
    public override void Render(DrawingContext context)
    {
        var viewport = new Rect(Bounds.Size);
        var cut = viewport.Intersect(_crop);
        if (cut.Width <= 0 || cut.Height <= 0)
        {
            context.FillRectangle(Idle, viewport);
            return;
        }
        context.FillRectangle(Dim, new Rect(0, 0, viewport.Width, cut.Y));
        context.FillRectangle(Dim, new Rect(0, cut.Bottom, viewport.Width, viewport.Height - cut.Bottom));
        context.FillRectangle(Dim, new Rect(0, cut.Y, cut.X, cut.Height));
        context.FillRectangle(Dim, new Rect(cut.Right, cut.Y, viewport.Width - cut.Right, cut.Height));
    }
}
