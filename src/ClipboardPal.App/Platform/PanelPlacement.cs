using Avalonia;
using ClipboardPal.Core.Models;

namespace ClipboardPal.Platform;

/// <summary>
/// Carries a native screen origin and an Avalonia window size
/// </summary>
/// <param name="Position">The top-left point in desktop coordinates</param>
/// <param name="Size">The window size in Avalonia units</param>
internal readonly record struct PanelPlacement(PixelPoint Position, Size Size)
{
    // On Windows and X11 screen coordinates are pixels and Avalonia window sizes are DIPs.
    // The macOS backend reports screen and window coordinates in desktop points.
    /// <summary>
    /// Fits the docked panel inside the working area and converts its size back to Avalonia units
    /// </summary>
    /// <param name="area">The desktop working area</param>
    /// <param name="scale">The screen-to-window scale</param>
    /// <param name="dock">The edge that anchors the panel</param>
    /// <param name="height">The requested horizontal panel height in Avalonia units</param>
    /// <returns>An anchored position and a size clipped to the working area</returns>
    public static PanelPlacement Calculate(PixelRect area, double scale, PanelDock dock, double height)
    {
        scale = double.IsFinite(scale) && scale > 0 ? scale : 1;
        var side = dock is PanelDock.Left or PanelDock.Right;
        var width = side ? Math.Clamp(area.Width / scale / 3, 320, 440) : area.Width / scale;
        var panelHeight = side ? area.Height / scale : Math.Clamp(double.IsFinite(height) ? height : 296, 200, 600);
        var w = Math.Min(area.Width, (int)Math.Round(width * scale));
        var h = Math.Min(area.Height, (int)Math.Round(panelHeight * scale));
        return new PanelPlacement(
            new PixelPoint(dock == PanelDock.Right ? area.Right - w : area.X,
                dock == PanelDock.Bottom ? area.Bottom - h : area.Y),
            new Size(w / scale, h / scale));
    }

    /// <summary>
    /// Checks whether a pointer inside the screen lies near both edges of the selected corner
    /// </summary>
    /// <param name="area">The screen bounds</param>
    /// <param name="point">The pointer in desktop coordinates</param>
    /// <param name="corner">The configured corner</param>
    /// <returns>True when the pointer lies in that corner's activation zone</returns>
    internal static bool IsHotCorner(PixelRect area, PixelPoint point, HotEdgeCorner corner)
    {
        const int zone = 10;
        if (point.X < area.X || point.X >= area.Right || point.Y < area.Y || point.Y >= area.Bottom)
            return false;
        var left = corner is HotEdgeCorner.TopLeft or HotEdgeCorner.BottomLeft;
        var top = corner is HotEdgeCorner.TopLeft or HotEdgeCorner.TopRight;
        return (left ? point.X - area.X : area.Right - 1 - point.X) <= zone &&
               (top ? point.Y - area.Y : area.Bottom - 1 - point.Y) <= zone;
    }
}
