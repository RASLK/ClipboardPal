using Avalonia;

namespace ClipboardPal.Platform;

/// <summary>Maps the loupe to source pixels and places it without covering the current target.</summary>
internal static class CaptureLoupe
{
    internal const int Radius = 6;
    internal const int Cell = 8;
    internal const int Extent = (Radius * 2 + 1) * Cell;
    internal const int MaxPixels = 16 * 1024 * 1024;
    private const int CursorClearance = 22;

    /// <summary>Accepts one bounded full-resolution image after checking its encoded dimensions.</summary>
    internal static bool Supports(PixelSize pixels) =>
        pixels is { Width: > 0 and <= 8192, Height: > 0 and <= 8192 } &&
        (long)pixels.Width * pixels.Height <= MaxPixels;

    /// <summary>Finds the source pixel under a pointer in the same stretched viewport used for the crop.</summary>
    internal static PixelPoint? PixelAt(Point point, Size viewport, PixelSize pixels)
    {
        if (!(point.X >= 0 && point.Y >= 0 && point.X < viewport.Width && point.Y < viewport.Height) ||
            !Supports(pixels))
        {
            return null;
        }

        return new PixelPoint(Math.Min(pixels.Width - 1, (int)Math.Floor(point.X * pixels.Width / viewport.Width)),
            Math.Min(pixels.Height - 1, (int)Math.Floor(point.Y * pixels.Height / viewport.Height)));
    }

    /// <summary>Tracks the first or last included crop pixel using the exporter's edge rounding.</summary>
    internal static PixelPoint CropCorner(Rect region, Size viewport, PixelSize pixels, bool resize)
    {
        var scaleX = pixels.Width / viewport.Width;
        var scaleY = pixels.Height / viewport.Height;
        var x = resize ? Math.Round(region.Right * scaleX) - 1 : Math.Round(region.Left * scaleX);
        var y = resize ? Math.Round(region.Bottom * scaleY) - 1 : Math.Round(region.Top * scaleY);
        return new PixelPoint((int)Math.Clamp(x, 0, pixels.Width - 1), (int)Math.Clamp(y, 0, pixels.Height - 1));
    }

    /// <summary>Clips the source neighborhood at monitor edges while preserving the center cell.</summary>
    internal static (PixelRect Source, Rect Destination) Sample(PixelPoint center, PixelSize pixels)
    {
        var origin = new PixelPoint(center.X - Radius, center.Y - Radius);
        var requested = new PixelRect(origin, new PixelSize(Radius * 2 + 1, Radius * 2 + 1));
        var source = requested.Intersect(new PixelRect(pixels));
        var destination = new Rect((source.X - origin.X) * Cell, (source.Y - origin.Y) * Cell,
            source.Width * Cell, source.Height * Cell);
        return (source, destination);
    }

    /// <summary>Finds room around the aim or at an edge without covering the pointer, crop or controls.</summary>
    internal static Rect? Place(Point aim, Point? pointer, Size viewport, double safeTop, ReadOnlySpan<Rect> obstacles)
    {
        const int frame = Extent + 4;
        const int inset = 4;
        var top = safeTop + inset;
        var right = viewport.Width - frame - inset;
        var bottom = viewport.Height - frame - inset;
        if (right < inset || bottom < top)
        {
            return null;
        }

        var nearLeft = aim.X - CursorClearance - frame - inset;
        var nearTop = aim.Y - CursorClearance - frame - inset;
        var nearRight = aim.X + CursorClearance + inset;
        var nearBottom = aim.Y + CursorClearance + inset;
        ReadOnlySpan<Point> spots = stackalloc Point[]
        {
            new(nearRight, nearBottom), new(nearLeft, nearBottom), new(nearRight, nearTop), new(nearLeft, nearTop),
            new(inset, top), new(right, top), new(inset, bottom), new(right, bottom)
        };
        var target = PointerBounds(aim);
        var cursor = pointer is { } location ? PointerBounds(location) : default;
        foreach (var spot in spots)
        {
            var candidate = new Rect(Math.Clamp(spot.X, inset, right), Math.Clamp(spot.Y, top, bottom), frame, frame);
            if (!candidate.Intersects(target) && !candidate.Intersects(cursor) && !Overlaps(candidate, obstacles))
            {
                return candidate;
            }
        }

        return null;
    }

    /// <summary>Reserves enough room for the visible cursor and the active crop handle.</summary>
    private static Rect PointerBounds(Point point) =>
        new(point.X - CursorClearance, point.Y - CursorClearance, CursorClearance * 2, CursorClearance * 2);

    /// <summary>Checks measured editor controls and the selected region.</summary>
    internal static bool Overlaps(Rect candidate, ReadOnlySpan<Rect> obstacles)
    {
        foreach (var obstacle in obstacles)
        {
            if (obstacle is { Width: > 0, Height: > 0 } && candidate.Intersects(obstacle))
            {
                return true;
            }
        }

        return false;
    }
}
