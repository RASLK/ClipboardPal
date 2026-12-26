using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using ClipboardPal.Core.Abstractions;

namespace ClipboardPal.Platform;

[SupportedOSPlatform("windows")]
internal static class WindowsScreenCapture
{
    private const int SM_XVIRTUALSCREEN = 76;
    private const int SM_YVIRTUALSCREEN = 77;
    private const int SM_CXVIRTUALSCREEN = 78;
    private const int SM_CYVIRTUALSCREEN = 79;

    /// <summary>
    /// Reads a virtual-desktop dimension or origin in Win32 screen coordinates
    /// </summary>
    /// <param name="index">The virtual-screen metric to query</param>
    /// <returns>The requested coordinate or dimension</returns>
    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    /// <summary>
    /// Queries the cursor position from User32 in desktop coordinates
    /// </summary>
    /// <param name="point">Receives the cursor coordinates</param>
    /// <returns>True when User32 supplies a position</returns>
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out Point point);

    /// <summary>
    /// Exposes the current Windows cursor location in the screenshot coordinate system
    /// </summary>
    /// <returns>The desktop pixel point or null on failure</returns>
    internal static Avalonia.PixelPoint? PointerPosition() => GetCursorPos(out var point)
        ? new Avalonia.PixelPoint(point.X, point.Y)
        : null;

    /// <summary>
    /// Copies the entire virtual desktop to a PNG and records its native origin for region picking
    /// </summary>
    /// <returns>The image and its desktop bounds, or null when capture fails</returns>
    public static ScreenCaptureResult? Capture()
    {
        try
        {
            var left = GetSystemMetrics(SM_XVIRTUALSCREEN);
            var top = GetSystemMetrics(SM_YVIRTUALSCREEN);
            var width = GetSystemMetrics(SM_CXVIRTUALSCREEN);
            var height = GetSystemMetrics(SM_CYVIRTUALSCREEN);
            if (width <= 0 || height <= 0)
                return null;

            using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bitmap))
                g.CopyFromScreen(left, top, 0, 0, new Size(width, height), CopyPixelOperation.SourceCopy);

            using var ms = new MemoryStream();
            bitmap.Save(ms, ImageFormat.Png);
            return new ScreenCaptureResult(ms.ToArray(), bitmap.Width, bitmap.Height)
            {
                DesktopOrigin = new ScreenPoint(left, top)
            };
        }
        catch
        {
            return null;
        }
    }
}
