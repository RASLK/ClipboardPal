using System.Runtime.InteropServices;
using Avalonia;

namespace ClipboardPal.Platform;

internal static class X11ScreenCapture
{
    private const string LibX11 = "libX11.so.6";
    private static readonly NativeScreenCaptureWorker DisplayQuery = new(TimeSpan.FromMilliseconds(500));

    internal static bool HasDisplay
    {
        get
        {
            // Xwayland geometry does not describe the pixels returned by a Wayland screenshot tool.
            var sessionType = Environment.GetEnvironmentVariable("XDG_SESSION_TYPE");
            return !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")) &&
                   !string.Equals(sessionType, "wayland", StringComparison.OrdinalIgnoreCase) &&
                   (string.Equals(sessionType, "x11", StringComparison.OrdinalIgnoreCase) ||
                    string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")));
        }
    }

    /// <summary>
    /// Reads the pointer in root-window coordinates for screenshot placement
    /// </summary>
    /// <param name="cancellationToken">Cancellation for waiting on the native query</param>
    /// <returns>The pointer pixel point, or null when unavailable</returns>
    internal static ValueTask<PixelPoint?> PointerPositionAsync(CancellationToken cancellationToken) =>
        ReadDisplayAsync<PixelPoint>(display =>
    {
        var root = XDefaultRootWindow(display);
        return XQueryPointer(display, root, out _, out _, out var x, out var y, out _, out _, out _) != 0
            ? new PixelPoint(x, y)
            : null;
    }, cancellationToken);

    /// <summary>
    /// Reads dimensions from the X11 screen that owns the default root window
    /// </summary>
    /// <param name="cancellationToken">Cancellation for waiting on the native query</param>
    /// <returns>The root pixel size, or null without an X11 result</returns>
    internal static ValueTask<PixelSize?> RootSizeAsync(CancellationToken cancellationToken) =>
        ReadDisplayAsync<PixelSize>(display =>
    {
        var screen = XDefaultScreen(display);
        return new PixelSize(XDisplayWidth(display, screen), XDisplayHeight(display, screen));
    }, cancellationToken);

    /// <summary>
    /// Runs a display query through the bounded native worker only for an X11 session
    /// </summary>
    /// <typeparam name="T">The value returned by the native display query</typeparam>
    /// <param name="read">The query to run against an opened display</param>
    /// <param name="cancellationToken">Cancellation for the wait</param>
    /// <returns>The result or null when the worker or session cannot supply one</returns>
    private static ValueTask<T?> ReadDisplayAsync<T>(Func<nint, T?> read, CancellationToken cancellationToken)
        where T : struct => HasDisplay ? DisplayQuery.TryRunAsync(() => WithDisplay(read), cancellationToken) : default;

    /// <summary>
    /// Opens a temporary X11 connection for a query and closes it even when the query fails
    /// </summary>
    /// <typeparam name="T">The value returned by the native display query</typeparam>
    /// <param name="read">The query to run against the connection</param>
    /// <returns>The query result, or null when the X11 connection cannot be opened</returns>
    private static T? WithDisplay<T>(Func<nint, T?> read) where T : struct
    {
        try
        {
            var display = XOpenDisplay(0);
            if (display == 0)
                return null;
            try
            {
                return read(display);
            }
            finally
            {
                XCloseDisplay(display);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    /// <summary>
    /// Opens a connection to the server selected for this X11 session
    /// </summary>
    /// <param name="name">An optional display name pointer, zero for the environment default</param>
    /// <returns>The display connection, or zero on failure</returns>
    [DllImport(LibX11)] private static extern nint XOpenDisplay(nint name);
    /// <summary>
    /// Releases the temporary connection and its Xlib resources
    /// </summary>
    /// <param name="display">The display connection to close</param>
    [DllImport(LibX11)] private static extern int XCloseDisplay(nint display);
    /// <summary>
    /// Gets the root window for the connection's default screen
    /// </summary>
    /// <param name="display">The open display connection</param>
    /// <returns>The root window ID</returns>
    [DllImport(LibX11)] private static extern nuint XDefaultRootWindow(nint display);
    /// <summary>
    /// Finds the screen index used for root geometry
    /// </summary>
    /// <param name="display">The open display connection</param>
    /// <returns>The default screen index</returns>
    [DllImport(LibX11)] private static extern int XDefaultScreen(nint display);
    /// <summary>
    /// Reads the width of the selected X11 screen
    /// </summary>
    /// <param name="display">The open display connection</param>
    /// <param name="screen">The screen index</param>
    /// <returns>The screen width in pixels</returns>
    [DllImport(LibX11)] private static extern int XDisplayWidth(nint display, int screen);
    /// <summary>
    /// Reads the height of the selected X11 screen
    /// </summary>
    /// <param name="display">The open display connection</param>
    /// <param name="screen">The screen index</param>
    /// <returns>The screen height in pixels</returns>
    [DllImport(LibX11)] private static extern int XDisplayHeight(nint display, int screen);
    /// <summary>
    /// Queries the pointer relative to the root and a reference window
    /// </summary>
    /// <param name="display">The open display connection</param>
    /// <param name="window">The reference window</param>
    /// <param name="root">Receives the root window under the pointer</param>
    /// <param name="child">Receives the child under the pointer, if present</param>
    /// <param name="rootX">Receives the root-relative X coordinate</param>
    /// <param name="rootY">Receives the root-relative Y coordinate</param>
    /// <param name="windowX">Receives X relative to the reference window</param>
    /// <param name="windowY">Receives Y relative to the reference window</param>
    /// <param name="mask">Receives the pressed button and modifier mask</param>
    /// <returns>Nonzero when the pointer is on the reference window's screen</returns>
    [DllImport(LibX11)]
    private static extern int XQueryPointer(nint display, nuint window, out nuint root, out nuint child,
        out int rootX, out int rootY, out int windowX, out int windowY, out uint mask);
}
