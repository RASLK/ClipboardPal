using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia.Controls;

namespace ClipboardPal.Platform;

/// <summary>
/// Makes a window ignore the mouse, so a purely decorative overlay cannot swallow a click meant
/// for the app underneath it.
/// macOS uses the native panel's ignoresMouseEvents setting.
/// </summary>
internal static class ClickThrough
{
    /// <summary>
    /// Best-effort marks a realized Windows overlay as transparent to mouse input
    /// </summary>
    /// <param name="window">The Avalonia overlay whose native handle is updated</param>
    public static void Apply(Window window)
    {
        if (!OperatingSystem.IsWindows())
            return;

        try
        {
            if (window.TryGetPlatformHandle() is not { Handle: var hwnd } || hwnd == 0)
                return;

            WindowsClickThrough.Apply(hwnd);
        }
        catch
        {
            // Best-effort: a clickable flash is a cosmetic problem, a crash is not.
        }
    }
}

[SupportedOSPlatform("windows")]
file static class WindowsClickThrough
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_LAYERED = 0x00080000;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WS_EX_TOOLWINDOW = 0x00000080;

    /// <summary>
    /// Reads a pointer-sized window attribute from User32
    /// </summary>
    /// <param name="hWnd">The native overlay window</param>
    /// <param name="nIndex">The attribute index</param>
    /// <returns>The current attribute value</returns>
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(nint hWnd, int nIndex);

    /// <summary>
    /// Writes a pointer-sized window attribute through User32
    /// </summary>
    /// <param name="hWnd">The native overlay window</param>
    /// <param name="nIndex">The attribute index</param>
    /// <param name="dwNewLong">The replacement value</param>
    /// <returns>The previous attribute value</returns>
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong);

    /// <summary>
    /// Adds click-through and no-activation styles while preserving the original style bits
    /// </summary>
    /// <param name="hwnd">The native overlay window</param>
    public static void Apply(nint hwnd)
    {
        var style = GetWindowLongPtr(hwnd, GWL_EXSTYLE);
        SetWindowLongPtr(hwnd, GWL_EXSTYLE,
            style | WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
    }
}
