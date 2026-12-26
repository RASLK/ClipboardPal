using Avalonia;
using Avalonia.Platform;

namespace ClipboardPal.Platform;

/// <summary>Identifies one display with the metrics under which a capture region is valid.</summary>
internal readonly record struct CaptureDisplay(string Kind, nint Id, Rect Bounds, double Scaling,
    ScreenOrientation Orientation = default);

/// <summary>Holds the last confirmed region for the lifetime of the app.</summary>
internal sealed class LastCaptureSelection
{
    private (CaptureDisplay Display, Size Viewport, Rect Region)? _last;

    /// <summary>Remembers geometry only, after the editor accepts an output action.</summary>
    internal void Remember(CaptureDisplay display, Size viewport, Rect region)
    {
        _last = Fits(region, viewport) ? (display, viewport, region) : null;
    }

    /// <summary>Drops an older crop when the latest capture cannot be tied to a known display.</summary>
    internal void Forget() => _last = null;

    /// <summary>Returns the original bounds only if their full coordinate space still matches.</summary>
    internal Rect? Find(CaptureDisplay display, Size viewport) =>
        _last is { } last && last.Display == display && last.Viewport == viewport && Fits(last.Region, viewport)
            ? last.Region : null;

    /// <summary>Checks that all edges lie within the viewport and that the region is usable.</summary>
    private static bool Fits(Rect region, Size viewport) =>
        region is { Left: >= 0, Top: >= 0, Width: >= 4, Height: >= 4 } &&
        region.Right <= viewport.Width && region.Bottom <= viewport.Height;
}

/// <summary>Moves or resizes an existing crop on the coordinate grid of the capture backend.</summary>
internal static class CaptureSelection
{
    /// <summary>Moves both edges or adjusts the right or bottom edge by one capture unit.</summary>
    internal static Rect Nudge(Rect region, Size viewport, Vector scaling, int x, int y, bool resize)
    {
        var (left, right) = StepAxis(region.Left, region.Right, viewport.Width, scaling.X, x, resize);
        var (top, bottom) = StepAxis(region.Top, region.Bottom, viewport.Height, scaling.Y, y, resize);
        return new Rect(new Point(left, top), new Point(right, bottom));
    }

    /// <summary>Clamps the changed axis and keeps the orthogonal edges untouched.</summary>
    private static (double Start, double End) StepAxis(double start, double end, double limit,
        double scaling, int direction, bool resize)
    {
        if (direction == 0)
        {
            return (start, end);
        }

        var first = Math.Round(start * scaling);
        var last = Math.Round(end * scaling);
        var edge = Math.Round(limit * scaling);
        var minimum = Math.Ceiling(4 * scaling);
        if (resize)
        {
            var resized = Math.Min(limit, Math.Min(edge, last + direction) / scaling);
            return resized - start < 4 || last + direction > edge ? (start, end) : (start, resized);
        }

        var width = Math.Clamp(last - first, Math.Min(edge, minimum), edge);
        var moved = Math.Clamp(first + direction, 0, edge - width);
        var newStart = moved / scaling;
        var newEnd = Math.Min(limit, (moved + width) / scaling);
        return moved == first || newEnd - newStart < 4 ? (start, end) : (newStart, newEnd);
    }
}
