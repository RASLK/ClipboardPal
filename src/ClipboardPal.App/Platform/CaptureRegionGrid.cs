using Avalonia;

namespace ClipboardPal.Platform;

/// <summary>Constrains the crop on the integer grid used for source pixels or native screen coordinates.</summary>
internal readonly record struct CaptureRegionGrid(Size Viewport, Vector Scale)
{
    internal PixelSize Extent => new((int)Math.Floor(Viewport.Width * Scale.X + 1e-8),
        (int)Math.Floor(Viewport.Height * Scale.Y + 1e-8));

    // The editor and its output commands require a four-point selection.
    internal PixelSize Minimum => new((int)Math.Ceiling(4 * Scale.X), (int)Math.Ceiling(4 * Scale.Y));

    /// <summary>Checks exact dimensions against the viewport and the editor's minimum usable size.</summary>
    internal bool Fits(PixelSize size) => size.Width >= Minimum.Width && size.Width <= Extent.Width &&
        size.Height >= Minimum.Height && size.Height <= Extent.Height;

    /// <summary>Uses the exporter's independent rounding of the two opposite edges.</summary>
    internal PixelSize Measure(Rect region)
    {
        var first = Snap(region.TopLeft);
        var last = Snap(region.BottomRight);
        return new PixelSize(last.X - first.X, last.Y - first.Y);
    }

    /// <summary>Places the exact size closest to an indicated top-left corner, shifting inward at an edge.</summary>
    internal Rect Place(Point start, PixelSize size)
    {
        var extent = Extent;
        var corner = Snap(start);
        return FromGrid(Math.Clamp(corner.X, 0, extent.Width - size.Width),
            Math.Clamp(corner.Y, 0, extent.Height - size.Height), size);
    }

    /// <summary>Fits the largest requested ratio entirely within the original rounded selection.</summary>
    internal Rect? Fit(Rect region, PixelSize ratio)
    {
        var size = Measure(region);
        var units = Math.Min(size.Width / (double)ratio.Width, size.Height / (double)ratio.Height);
        return RatioSize(ratio, units, size) is { } output ? Place(region.TopLeft, output) : null;
    }

    /// <summary>Draws the selected ratio in the drag direction, preserving the starting corner.</summary>
    internal Rect? DrawRatio(Point start, Point end, PixelSize ratio)
    {
        var anchor = Snap(start);
        var target = ToGrid(end);
        if (start == end)
        {
            return null;
        }

        return FromAnchor(new Point(anchor.X, anchor.Y), target, ratio,
            horizontal: true, vertical: true);
    }

    /// <summary>Resizes about the opposite corner or the midpoint of the opposite edge.</summary>
    internal Rect? ResizeRatio(Rect region, Vector delta, int horizontal, int vertical, PixelSize ratio)
    {
        var first = Snap(region.TopLeft);
        var last = Snap(region.BottomRight);
        var center = new Point((first.X + (double)last.X) / 2, (first.Y + (double)last.Y) / 2);
        var anchor = new Point(horizontal == 0 ? center.X : horizontal < 0 ? last.X : first.X,
            vertical == 0 ? center.Y : vertical < 0 ? last.Y : first.Y);
        var target = new Point((horizontal < 0 ? first.X : last.X) + delta.X * Scale.X,
            (vertical < 0 ? first.Y : last.Y) + delta.Y * Scale.Y);
        return FromAnchor(anchor, target, ratio, horizontal != 0, vertical != 0);
    }

    /// <summary>Moves by one grid unit, or resizes by one complete ratio step with the top-left anchored.</summary>
    internal Rect Nudge(Rect region, int x, int y, bool resize, PixelSize? ratio)
    {
        var start = Snap(region.TopLeft);
        var size = Measure(region);
        if (!resize)
        {
            return Place(new Point((start.X + x) / Scale.X, (start.Y + y) / Scale.Y), size);
        }
        if (ratio is not { } pair)
        {
            return region;
        }

        var next = new PixelSize(size.Width + (x + y) * pair.Width, size.Height + (x + y) * pair.Height);
        var extent = Extent;
        return Fits(next) && next.Width <= extent.Width - start.X && next.Height <= extent.Height - start.Y
            ? FromGrid(start.X, start.Y, next) : region;
    }

    /// <summary>Limits both axes together and keeps the selected anchor stationary at each edge.</summary>
    private Rect? FromAnchor(Point anchor, Point target, PixelSize ratio, bool horizontal, bool vertical)
    {
        var extent = Extent;
        var left = target.X < anchor.X;
        var up = target.Y < anchor.Y;
        var available = new PixelSize(
            (int)(horizontal ? left ? anchor.X : extent.Width - anchor.X : 2 * Math.Min(anchor.X, extent.Width - anchor.X)),
            (int)(vertical ? up ? anchor.Y : extent.Height - anchor.Y : 2 * Math.Min(anchor.Y, extent.Height - anchor.Y)));
        var wanted = Math.Max(horizontal ? Math.Abs(target.X - anchor.X) / ratio.Width : 0,
            vertical ? Math.Abs(target.Y - anchor.Y) / ratio.Height : 0);
        if (RatioSize(ratio, wanted, available) is not { } size)
        {
            return null;
        }

        var x = horizontal ? left ? anchor.X - size.Width : anchor.X : Math.Round(anchor.X - size.Width / 2d);
        var y = vertical ? up ? anchor.Y - size.Height : anchor.Y : Math.Round(anchor.Y - size.Height / 2d);
        return FromGrid(x, y, size);
    }

    /// <summary>Uses integer multiples so both rounded output dimensions have the requested exact ratio.</summary>
    private PixelSize? RatioSize(PixelSize ratio, double wanted, PixelSize available)
    {
        var min = Minimum;
        var first = Math.Max((min.Width + ratio.Width - 1) / ratio.Width, (min.Height + ratio.Height - 1) / ratio.Height);
        var last = Math.Min(available.Width / ratio.Width, available.Height / ratio.Height);
        if (last < first)
        {
            return null;
        }

        var count = (int)Math.Clamp(Math.Round(wanted), first, last);
        return new PixelSize(count * ratio.Width, count * ratio.Height);
    }

    /// <summary>Converts a pointer coordinate to the active integer grid before rounding.</summary>
    private Point ToGrid(Point point) => new(point.X * Scale.X, point.Y * Scale.Y);

    /// <summary>Rounds exactly as the crop renderer does without extending into a partial edge cell.</summary>
    private PixelPoint Snap(Point point)
    {
        var grid = ToGrid(point);
        var extent = Extent;
        return new PixelPoint((int)Math.Clamp(Math.Round(grid.X), 0, extent.Width),
            (int)Math.Clamp(Math.Round(grid.Y), 0, extent.Height));
    }

    /// <summary>Converts the integer crop back to the editor's logical coordinate system.</summary>
    private Rect FromGrid(double x, double y, PixelSize size) => new(x / Scale.X, y / Scale.Y,
        size.Width / Scale.X, size.Height / Scale.Y);
}
