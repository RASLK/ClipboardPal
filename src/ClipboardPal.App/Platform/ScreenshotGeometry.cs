using Avalonia;
using Avalonia.Controls;

namespace ClipboardPal.Platform;

internal static class ScreenshotGeometry
{
    /// <summary>Match NSMouseInRect on the unflipped Cocoa desktop, including only the left and upper edges.</summary>
    internal static bool ContainsMacPointer(Rect frame, Point point) =>
        point.X >= frame.Left && point.X < frame.Right &&
        point.Y > frame.Y && point.Y <= frame.Y + frame.Height;

    /// <summary>
    /// Builds a rectangle from a drag in any direction
    /// </summary>
    /// <param name="first">The drag start</param>
    /// <param name="second">The current or final pointer position</param>
    /// <returns>The rectangle with nonnegative dimensions</returns>
    public static Rect Normalize(Point first, Point second) => new(
        Math.Min(first.X, second.X), Math.Min(first.Y, second.Y),
        Math.Abs(first.X - second.X), Math.Abs(first.Y - second.Y));

    /// <summary>
    /// Rounds selection edges to pixel boundaries while preserving at least one pixel per dimension
    /// </summary>
    /// <param name="region">The selection in image coordinates</param>
    /// <returns>The pixel-aligned selection</returns>
    public static Rect RoundRegion(Rect region)
    {
        var left = Math.Round(region.X);
        var top = Math.Round(region.Y);
        return new Rect(left, top,
            Math.Max(1, Math.Round(region.Right) - left),
            Math.Max(1, Math.Round(region.Bottom) - top));
    }

    /// <summary>
    /// Shows and measures the toolbar before positioning it on the canvas
    /// </summary>
    /// <param name="toolbar">The toolbar control</param>
    /// <param name="selection">The current selection</param>
    /// <param name="viewport">The available viewport</param>
    /// <param name="reserved">An optional area occupied by another control</param>
    /// <param name="safeTop">Height of the display housing in local points</param>
    public static void ShowToolbar(Control toolbar, Rect selection, Size viewport, Rect reserved = default, double safeTop = 0)
    {
        toolbar.IsVisible = true;
        toolbar.MaxWidth = Math.Max(1, viewport.Width - 2 * ToolbarMargin);
        toolbar.Measure(Size.Infinity);
        const double gap = 10;
        var size = toolbar.DesiredSize;
        // Choose the side independently of toolbar height. Opening the ink row must not flip the tools across the crop.
        var spaceAbove = Math.Max(0, selection.Top - safeTop);
        var y = viewport.Height - selection.Bottom > spaceAbove ? selection.Bottom + gap : selection.Top - size.Height - gap;
        var preferred = new Point(selection.Center.X - size.Width / 2, y);
        var position = ConstrainToolbar(preferred, viewport, size, reserved, safeTop);
        Canvas.SetLeft(toolbar, position.X);
        Canvas.SetTop(toolbar, position.Y);
    }

    private const double ToolbarMargin = 4;

    /// <summary>Apply the same display and cancel button limits to initial placement, dragging and tool changes.</summary>
    internal static Point ConstrainToolbar(Point preferred, Size viewport, Size toolbar, Rect reserved, double safeTop)
    {
        var minY = safeTop > 0 ? safeTop + 12 : ToolbarMargin;
        var maxX = Math.Max(ToolbarMargin, viewport.Width - toolbar.Width - ToolbarMargin);
        var maxY = Math.Max(minY, viewport.Height - toolbar.Height - ToolbarMargin);
        var x = Math.Clamp(preferred.X, ToolbarMargin, maxX);
        var y = Math.Clamp(preferred.Y, minY, maxY);
        if (new Rect(new Point(x, y), toolbar).Intersects(reserved))
        {
            y = Math.Min(reserved.Bottom + ToolbarMargin, maxY);
        }
        return new Point(x, y);
    }
}
