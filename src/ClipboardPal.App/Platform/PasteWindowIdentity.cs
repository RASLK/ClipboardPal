using ClipboardPal.Core.Abstractions;

namespace ClipboardPal.Platform;

/// <summary>Owns the destination window identity independently of the original paste target.</summary>
/// <remarks>The session owner serializes matching and disposal.</remarks>
internal interface IPasteWindowIdentity : IDisposable
{
    /// <summary>Checks whether a freshly captured target belongs to the saved window.</summary>
    /// <remarks>The caller keeps the candidate target alive throughout this check.</remarks>
    bool Matches(IPasteTarget? target);
}

/// <summary>Allows a paste target to supply its own window identity.</summary>
internal interface IPasteWindowSource
{
    /// <summary>Returns a caller-owned window identity, or null when the window is unavailable.</summary>
    IPasteWindowIdentity? CaptureWindowIdentity();
}

/// <summary>Extracts a window identity from a paste target captured before opening the panel.</summary>
internal static class PasteWindowIdentity
{
    /// <summary>Captures the destination window for use after the original target is disposed.</summary>
    /// <returns>A caller-owned identity, or null for a target without a known window.</returns>
    internal static IPasteWindowIdentity? Capture(IPasteTarget? target) => target switch
    {
        IPasteWindowSource source => source.CaptureWindowIdentity(),
        WindowsPasteTarget { Window: not 0, ProcessId: not 0 } windows =>
            new WindowsWindowIdentity(windows.Window, windows.ProcessId),
        X11PasteTarget { Window: not 0 } x11 when x11.Window != x11.PanelWindow => new X11WindowIdentity(x11.Window),
        _ => null
    };

    /// <summary>Stores the foreground Win32 window handle and its captured owner.</summary>
    /// <param name="window">The captured window handle.</param>
    /// <param name="processId">The captured owner process ID.</param>
    private sealed class WindowsWindowIdentity(nint window, uint processId) : IPasteWindowIdentity
    {
        private nint _window = window;

        /// <inheritdoc />
        public bool Matches(IPasteTarget? target) =>
            _window != 0 && target is WindowsPasteTarget windows && windows.Matches(_window, processId);

        /// <summary>Invalidates the saved window handle.</summary>
        public void Dispose() => _window = 0;
    }

    /// <summary>Stores the active top-level X11 window ID within the current X session.</summary>
    /// <remarks>The target snapshot has no server or window generation to detect ID reuse.</remarks>
    /// <param name="window">The captured top-level window ID.</param>
    private sealed class X11WindowIdentity(nuint window) : IPasteWindowIdentity
    {
        private nuint _window = window;

        /// <inheritdoc />
        public bool Matches(IPasteTarget? target) =>
            _window != 0 && target is X11PasteTarget x11 && x11.Window == _window && x11.Window != x11.PanelWindow;

        /// <summary>Invalidates the saved window ID.</summary>
        public void Dispose() => _window = 0;
    }
}
