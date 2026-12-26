using System.Runtime.InteropServices;
using Avalonia.Input.Platform;
using ClipboardPal.Core.Abstractions;

namespace ClipboardPal.Platform;

/// <summary>
/// Stores the X11 window and input focus captured before panel activation, with owner identity added after the write
/// </summary>
/// <param name="Window">The active top-level window</param>
/// <param name="InputFocus">The window holding input focus</param>
/// <param name="PanelWindow">The history panel's window ID</param>
/// <param name="ClipboardOwner">The bound clipboard selection owner, or zero before binding</param>
internal sealed record X11PasteTarget(nuint Window, nuint InputFocus, nuint PanelWindow, nuint ClipboardOwner = 0) : IPasteTarget
{
    /// <summary>
    /// Completes target disposal; the snapshot contains only server IDs
    /// </summary>
    public void Dispose()
    {
    }
}

internal static class X11Paste
{
    public static bool IsSession => OperatingSystem.IsLinux() &&
        !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")) &&
        !string.Equals(Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"), "wayland", StringComparison.OrdinalIgnoreCase) &&
        string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));

    /// <summary>
    /// Ensures the clipboard atoms exist before Avalonia caches their IDs during startup
    /// </summary>
    public static void PrepareClipboard()
    {
        if (!OperatingSystem.IsLinux() || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")))
        {
            return;
        }

        // Avalonia 11.3.18 looks these up only once with only-if-exists. If we are the
        // first clipboard user, selection ownership and the advertised TARGETS must not
        // contain atom zero (X_SetSelectionOwner / X_GetAtomName: BadAtom).
        using var display = Display.Open(initializeThreads: true);
        display?.PrepareClipboardAtoms();
    }

    /// <summary>
    /// Captures the external active window and input-focus window before the panel activates
    /// </summary>
    /// <param name="panelWindow">The panel window to exclude from capture</param>
    /// <returns>The captured X11 target, or null when no suitable focus is observed</returns>
    public static X11PasteTarget? Capture(nuint panelWindow)
    {
        if (panelWindow == 0)
        {
            return null;
        }

        using var display = Display.Open();
        return display?.CaptureTarget(panelWindow);
    }

    /// <summary>
    /// Asks the window manager to reactivate the captured target while it is still eligible
    /// </summary>
    /// <param name="target">The target captured before opening the panel</param>
    public static void RestoreFocus(X11PasteTarget target)
    {
        using var display = Display.Open();
        display?.RequestFocus(target);
    }

    /// <summary>Restores an eligible X11 destination and validates the bound selection before prompting.</summary>
    internal static bool ConfirmManualPaste(X11PasteTarget target, bool restoreFocus)
    {
        using var display = Display.Open();
        return display is not null && ConfirmManualPaste(display, target, restoreFocus);
    }

    /// <summary>Rechecks ownership after the focus request, even if the window manager refused it.</summary>
    internal static bool ConfirmManualPaste(IPasteConnection display, X11PasteTarget target, bool restoreFocus)
    {
        if (target.ClipboardOwner == 0 || display.ClipboardOwner() != target.ClipboardOwner)
        {
            return false;
        }
        if (restoreFocus)
        {
            display.RequestFocus(target);
            return display.ClipboardOwner() == target.ClipboardOwner;
        }
        return true;
    }

    /// <summary>
    /// Binds the captured target to the selection owner confirmed by Avalonia's in-process transfer
    /// </summary>
    /// <param name="target">The target before clipboard publication</param>
    /// <param name="clipboard">The Avalonia clipboard used to verify ownership</param>
    /// <param name="selection">The exact transfer and generation required by field-by-field paste</param>
    /// <returns>The target with its confirmed owner, or the original target when unverifiable</returns>
    public static async ValueTask<X11PasteTarget> BindClipboardAsync(X11PasteTarget target, IClipboard? clipboard,
        X11FieldReceipt? selection = null)
    {
        using var display = Display.Open();
        if (display is null || clipboard is null)
        {
            return target;
        }

        var owner = display.ClipboardOwner();
        // The Avalonia check confirms the observed owner belongs to its in-process data transfer.
        var transfer = owner != 0 ? await clipboard.TryGetInProcessDataAsync() : null;
        return transfer is not null && (selection is null || selection.Matches(transfer)) && display.ClipboardOwner() == owner
            ? target with { ClipboardOwner = owner }
            : target;
    }

    /// <summary>
    /// Waits briefly for the window manager, then attempts paste only while the target and clipboard still match
    /// </summary>
    /// <param name="target">The target and its bound clipboard owner</param>
    /// <param name="isCurrent">A check that the caller still owns the request</param>
    /// <param name="cancellationToken">Cancellation for the activation wait</param>
    /// <returns>The posting result or manual fallback</returns>
    public static async Task<PasteResult> PasteAsync(
        X11PasteTarget target, Func<bool> isCurrent, CancellationToken cancellationToken)
    {
        if (target.ClipboardOwner == 0)
        {
            return PasteResult.ManualPaste;
        }

        using var display = Display.Open();
        return display is null ? PasteResult.Rejected :
            await DispatchAsync(display, target, isCurrent, cancellationToken);
    }

    /// <summary>Exposes the X11 observations needed during one focus handoff.</summary>
    internal interface IPasteConnection
    {
        /// <summary>Reads the current owner of the clipboard selection.</summary>
        nuint ClipboardOwner();
        /// <summary>Finds the key codes in the active keyboard map.</summary>
        bool TryGetPasteKeys(out byte control, out byte v);
        /// <summary>Requests activation while the captured destination remains eligible.</summary>
        bool RequestFocus(X11PasteTarget target);
        /// <summary>Posts only with stable ownership and focus, or returns null to continue waiting.</summary>
        PasteResult? TryPost(X11PasteTarget target, byte control, byte v);
    }

    /// <summary>
    /// Rechecks the bound selection on each manual fallback. Linux has no numeric clipboard
    /// revision, so a changed owner must invalidate both the keystroke and the paste hint.
    /// </summary>
    internal static async Task<PasteResult> DispatchAsync(IPasteConnection display, X11PasteTarget target,
        Func<bool> isCurrent, CancellationToken cancellationToken)
    {
        if (target.ClipboardOwner == 0 || !StillOwned())
        {
            return PasteResult.Rejected;
        }
        if (!display.TryGetPasteKeys(out var control, out var v) || !display.RequestFocus(target))
        {
            return StillOwned() ? PasteResult.ManualPaste : PasteResult.Rejected;
        }

        // The window manager can complete the activation after the client message returns.
        var started = Environment.TickCount64;
        while (Environment.TickCount64 - started < 250)
        {
            if (cancellationToken.IsCancellationRequested || !isCurrent())
            {
                return PasteResult.Rejected;
            }

            if (display.TryPost(target, control, v) is { } result)
            {
                return result == PasteResult.ManualPaste && !StillOwned() ? PasteResult.Rejected : result;
            }

            await Task.Delay(20, cancellationToken);
        }

        return StillOwned() ? PasteResult.ManualPaste : PasteResult.Rejected;

        // Never open a second display while the server is grabbed by this connection.
        bool StillOwned() => !cancellationToken.IsCancellationRequested && isCurrent() &&
            display.ClipboardOwner() == target.ClipboardOwner;
    }

    /// <summary>
    /// Verifies that the input focus is the active window or one of its descendants
    /// </summary>
    /// <param name="window">The active top-level window</param>
    /// <param name="focus">The input focus observed on the same connection</param>
    /// <param name="panelWindow">The panel window to exclude</param>
    /// <param name="root">The root of the screen that supplied the active window</param>
    /// <param name="readParent">Reads a parent on that screen, or returns null when unavailable</param>
    /// <returns>True when the window was reached through a verified chain</returns>
    internal static bool FocusBelongsToWindow(nuint window, nuint focus, nuint panelWindow, nuint root,
        Func<nuint, nuint?> readParent)
    {
        if (window <= 1 || window == root || window == panelWindow)
        {
            return false;
        }

        // Bound synchronous requests while other X clients are blocked by the server grab.
        const int maxQueries = 32;
        for (var depth = 0; depth < maxQueries && focus > 1 && focus != root && focus != panelWindow; depth++)
        {
            if (readParent(focus) is not { } parent || parent <= 1 || parent == focus)
            {
                return false;
            }
            if (focus == window)
            {
                return true;
            }

            focus = parent;
        }

        return false;
    }

    /// <summary>
    /// Owns a short-lived X connection and caches the atom IDs needed to check focus and clipboard ownership
    /// </summary>
    /// <param name="handle">The open Xlib display handle</param>
    private sealed class Display(nint handle) : IPasteConnection, IDisposable
    {
        private static readonly XReplyErrorHandler QueryTreeErrorHandler = IgnoreMissingQueryWindow;

        private readonly nuint _root = XDefaultRootWindow(handle);
        private readonly nuint _activeWindow = XInternAtom(handle, "_NET_ACTIVE_WINDOW", onlyIfExists: 1);
        private readonly nuint _clipboard = XInternAtom(handle, "CLIPBOARD", onlyIfExists: 1);
        private bool? _hasQueryTreeErrorHandler;

        /// <summary>
        /// Opens an X connection, optionally initializing Xlib's thread support before the connection is made
        /// </summary>
        /// <param name="initializeThreads">Whether to initialize Xlib thread handling</param>
        /// <returns>An owned connection, or null without a usable display and Xlib</returns>
        public static Display? Open(bool initializeThreads = false)
        {
            try
            {
                if (initializeThreads)
                {
                    XInitThreads();
                }

                var handle = XOpenDisplay(0);
                return handle != 0 ? new Display(handle) : null;
            }
            catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
            {
                return null;
            }
        }

        /// <summary>
        /// Creates the clipboard atoms that Avalonia later looks up in existing-only mode
        /// </summary>
        public void PrepareClipboardAtoms()
        {
            foreach (var name in new[] { "CLIPBOARD", "TARGETS", "MULTIPLE", "UTF8_STRING" })
                XInternAtom(handle, name, onlyIfExists: 0);
        }

        /// <summary>
        /// Reads the CLIPBOARD owner on this connection
        /// </summary>
        /// <returns>The owner XID, or zero when the atom or owner is absent</returns>
        public nuint ClipboardOwner() => _clipboard == 0 ? 0 : XGetSelectionOwner(handle, _clipboard);

        /// <summary>Rejects focus changes during capture without blocking unrelated X clients on every panel open.</summary>
        public X11PasteTarget? CaptureTarget(nuint panelWindow)
        {
            var window = ActiveWindow();
            var focus = FocusedWindow();
            // The final ancestry check runs under the existing server grab immediately before posting.
            return FocusBelongsToWindow(window, focus, panelWindow, _root, ReadParent) &&
                   window == ActiveWindow() && focus == FocusedWindow()
                ? new X11PasteTarget(window, focus, panelWindow)
                : null;
        }

        /// <summary>Reads the parent of a live window on this display's default screen.</summary>
        private nuint? ReadParent(nuint window)
        {
            if ((_hasQueryTreeErrorHandler ??= InstallQueryTreeErrorHandler()) != true)
            {
                return null;
            }

            nint children = 0;
            try
            {
                return XQueryTree(handle, window, out var root, out var parent, ref children, out _) != 0 && root == _root
                    ? parent
                    : null;
            }
            finally
            {
                if (children != 0)
                {
                    XFree(children);
                }
            }
        }

        /// <summary>Installs a synchronous error hook on this connection only.</summary>
        private bool InstallQueryTreeErrorHandler()
        {
            try
            {
                // Register a local extension without a server request or a process-wide Xlib error handler.
                var codes = XAddExtension(handle);
                if (codes == 0)
                {
                    return false;
                }

                XESetError(handle, Marshal.ReadInt32(codes), QueryTreeErrorHandler);
                return true;
            }
            catch (EntryPointNotFoundException)
            {
                return false;
            }
        }

        /// <summary>Converts QueryTree BadWindow into a failed reply and lets Xlib handle other errors normally.</summary>
        private static int IgnoreMissingQueryWindow(nint display, nint error, nint codes, out int replyStatus)
        {
            // X11 wire xError stores the error code at byte 1 and the request opcode at byte 10.
            const byte badWindow = 3;
            const byte queryTree = 15;
            replyStatus = 0;
            return Marshal.ReadByte(error, 1) == badWindow && Marshal.ReadByte(error, 10) == queryTree ? 1 : 0;
        }

        /// <summary>
        /// Reads the X11 input focus, which may be a child of the window manager's active window
        /// </summary>
        /// <returns>The current input-focus XID, including X11 sentinel values</returns>
        public nuint FocusedWindow()
        {
            XGetInputFocus(handle, out var window, out _);
            return window;
        }

        /// <summary>
        /// Reads and validates the root window's EWMH active-window property, releasing the result buffer
        /// </summary>
        /// <returns>The active top-level window XID, or zero when unavailable</returns>
        public nuint ActiveWindow()
        {
            if (_activeWindow == 0)
            {
                return 0;
            }

            const nuint windowAtom = 33; // XA_WINDOW
            var status = XGetWindowProperty(handle, _root, _activeWindow, 0, 1, 0, windowAtom,
                out var type, out var format, out var count, out _, out var data);
            try
            {
                return status == 0 && type == windowAtom && format == 32 && count == 1 && data != 0
                    ? (nuint)Marshal.ReadIntPtr(data)
                    : 0;
            }
            finally
            {
                if (data != 0)
                {
                    XFree(data);
                }
            }
        }

        /// <summary>
        /// Sends an activation request to the root window only while the panel owns activation
        /// </summary>
        /// <param name="target">The target whose window should be restored</param>
        /// <returns>True if the target is active or the request was sent</returns>
        public bool RequestFocus(X11PasteTarget target)
        {
            const nint substructureMask = (1 << 19) | (1 << 20);
            XGrabServer(handle);
            try
            {
                if (target.ClipboardOwner != 0 && ClipboardOwner() != target.ClipboardOwner)
                {
                    return false;
                }
                var active = ActiveWindow();
                if (active == target.Window)
                {
                    return true;
                }

                if (active != target.PanelWindow)
                {
                    return false;
                }

                // Send to the root, never to the captured XID, which might have been destroyed.
                var message = new XEvent
                {
                    ClientMessage = new XClientMessage
                    {
                        Type = 33, // ClientMessage
                        Window = target.Window,
                        MessageType = _activeWindow,
                        Format = 32,
                        Source = 1, // Normal application activation request.
                        Requestor = (nint)active,
                    }
                };
                return XSendEvent(handle, _root, 0, substructureMask, ref message) != 0;
            }
            finally
            {
                XUngrabServer(handle);
                XFlush(handle);
            }
        }

        /// <summary>
        /// Checks that the X server can synthesize the keyboard gesture with the current keymap
        /// </summary>
        /// <param name="control">Receives the left Control keycode</param>
        /// <param name="v">Receives the V keycode</param>
        /// <returns>True when both keycodes and XTest are available</returns>
        public bool TryGetPasteKeys(out byte control, out byte v)
        {
            control = XKeysymToKeycode(handle, 0xffe3); // XK_Control_L
            v = XKeysymToKeycode(handle, 'v');
            try
            {
                return control != 0 && v != 0 && XTestQueryExtension(handle, out _, out _, out _, out _) != 0;
            }
            catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
            {
                return false;
            }
        }

        /// <summary>
        /// Checks selection owner and the captured focus ancestry under one server grab before sending Ctrl-V
        /// </summary>
        /// <param name="target">The captured target and bound clipboard owner</param>
        /// <param name="control">The mapped Control keycode</param>
        /// <param name="v">The mapped V keycode</param>
        /// <returns>A posting or manual fallback result, or null while target focus may settle</returns>
        public PasteResult? TryPost(X11PasteTarget target, byte control, byte v)
        {
            // Check the focus and queue all key events on the same connection. No other X client
            // can change the focus between these requests.
            XGrabServer(handle);
            try
            {
                if (ClipboardOwner() != target.ClipboardOwner)
                {
                    return PasteResult.Rejected;
                }

                var active = ActiveWindow();
                if (active != target.Window)
                {
                    return active == target.PanelWindow || active == 0 ? null : PasteResult.ManualPaste;
                }

                var focus = FocusedWindow();
                if (focus != target.InputFocus)
                {
                    return null;
                }

                if (!FocusBelongsToWindow(active, focus, target.PanelWindow, _root, ReadParent))
                {
                    return PasteResult.ManualPaste;
                }

                // A foreign active grab can route XTest events elsewhere without changing input focus.
                const int grabModeAsync = 1;
                if (XGrabKeyboard(handle, focus, 0, grabModeAsync, grabModeAsync, 0) != 0)
                {
                    return PasteResult.ManualPaste;
                }

                XUngrabKeyboard(handle, 0);
                if (XTestFakeKeyEvent(handle, control, 1, 0) == 0)
                {
                    return PasteResult.ManualPaste;
                }

                try
                {
                    if (XTestFakeKeyEvent(handle, v, 1, 0) == 0)
                    {
                        return PasteResult.ManualPaste;
                    }

                    XTestFakeKeyEvent(handle, v, 0, 0);
                    return PasteResult.Posted;
                }
                finally
                {
                    XTestFakeKeyEvent(handle, control, 0, 0);
                }
            }
            finally
            {
                XUngrabServer(handle);
                XFlush(handle);
            }
        }

        /// <summary>
        /// Closes the Xlib connection after focus checking or dispatch
        /// </summary>
        public void Dispose() => XCloseDisplay(handle);
    }

    // Xlib's XEvent union has space for 24 C longs. The larger Linux ABI uses 192 bytes.
    [StructLayout(LayoutKind.Explicit, Size = 192)]
    private struct XEvent
    {
        [FieldOffset(0)] public XClientMessage ClientMessage;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XClientMessage
    {
        public int Type;
        public nuint Serial;
        public int SendEvent;
        public nint Display;
        public nuint Window;
        public nuint MessageType;
        public int Format;
        public nint Source;
        public nint Time;
        public nint Requestor;
        public nint Data3;
        public nint Data4;
    }

    private const string Xlib = "libX11.so.6";
    private const string Xtest = "libXtst.so.6";

    /// <summary>Handles an error received by Xlib while reading a synchronous reply.</summary>
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int XReplyErrorHandler(nint display, nint error, nint codes, out int replyStatus);

    /// <summary>Allocates a local extension record owned by an Xlib display.</summary>
    [DllImport(Xlib)] private static extern nint XAddExtension(nint display);
    /// <summary>Registers a synchronous reply error handler for a local Xlib extension.</summary>
    [DllImport(Xlib)] private static extern nint XESetError(nint display, int extension, XReplyErrorHandler handler);
    /// <summary>Reads the root, parent and Xlib-allocated child list of a window.</summary>
    [DllImport(Xlib)] private static extern int XQueryTree(nint display, nuint window, out nuint root,
        out nuint parent, ref nint children, out uint childCount);

    /// <summary>
    /// Opens the default display for X11 paste operations
    /// </summary>
    /// <param name="name">An optional display name pointer, zero for the environment default</param>
    /// <returns>The display connection or zero</returns>
    [DllImport(Xlib)] private static extern nint XOpenDisplay(nint name);
    /// <summary>
    /// Initializes Xlib support for use from multiple threads before opening a display
    /// </summary>
    /// <returns>Nonzero when Xlib thread initialization succeeds</returns>
    [DllImport(Xlib)] private static extern int XInitThreads();
    /// <summary>
    /// Closes the display and frees connection-local Xlib resources
    /// </summary>
    /// <param name="display">The open display connection</param>
    [DllImport(Xlib)] private static extern int XCloseDisplay(nint display);
    /// <summary>
    /// Finds the root window used for EWMH activation requests
    /// </summary>
    /// <param name="display">The open display connection</param>
    /// <returns>The default root window ID</returns>
    [DllImport(Xlib)] private static extern nuint XDefaultRootWindow(nint display);
    /// <summary>
    /// Resolves or creates an atom for clipboard or window manager operations
    /// </summary>
    /// <param name="display">The open display connection</param>
    /// <param name="name">The atom name</param>
    /// <param name="onlyIfExists">Nonzero for lookup without creation</param>
    /// <returns>The atom ID or zero</returns>
    [DllImport(Xlib, CharSet = CharSet.Ansi)] private static extern nuint XInternAtom(nint display, string name, int onlyIfExists);
    /// <summary>
    /// Reads the focus window reported by the X server
    /// </summary>
    /// <param name="display">The open display connection</param>
    /// <param name="focus">Receives the focused window ID</param>
    /// <param name="revertTo">Receives the focus reversion policy</param>
    [DllImport(Xlib)] private static extern int XGetInputFocus(nint display, out nuint focus, out int revertTo);
    /// <summary>
    /// Reads the owner window of the CLIPBOARD selection
    /// </summary>
    /// <param name="display">The open display connection</param>
    /// <param name="selection">The selection atom</param>
    /// <returns>The owner XID or zero</returns>
    [DllImport(Xlib)] private static extern nuint XGetSelectionOwner(nint display, nuint selection);
    /// <summary>
    /// Reads an X11 property into a buffer owned by the caller
    /// </summary>
    /// <param name="display">The open display connection</param>
    /// <param name="window">The window holding the property</param>
    /// <param name="property">The property atom</param>
    /// <param name="offset">The offset in 32-bit units</param>
    /// <param name="length">The maximum length in 32-bit units</param>
    /// <param name="delete">Nonzero to delete the property when read in full</param>
    /// <param name="requestedType">The requested property type atom</param>
    /// <param name="type">Receives the actual property type</param>
    /// <param name="format">Receives the actual format in bits</param>
    /// <param name="count">Receives the number of returned items</param>
    /// <param name="bytesAfter">Receives the unread byte count</param>
    /// <param name="data">Receives the allocated value buffer</param>
    /// <returns>The Xlib status, zero on success</returns>
    [DllImport(Xlib)] private static extern int XGetWindowProperty(nint display, nuint window, nuint property,
        nint offset, nint length, int delete, nuint requestedType, out nuint type, out int format,
        out nuint count, out nuint bytesAfter, out nint data);
    /// <summary>
    /// Sends a window manager client message to the root window
    /// </summary>
    /// <param name="display">The open display connection</param>
    /// <param name="window">The destination window ID</param>
    /// <param name="propagate">Whether the event may propagate</param>
    /// <param name="mask">The event mask selecting recipients</param>
    /// <param name="message">The native event to send</param>
    /// <returns>Nonzero when Xlib accepts the send</returns>
    [DllImport(Xlib)] private static extern int XSendEvent(nint display, nuint window, int propagate, nint mask, ref XEvent message);
    /// <summary>
    /// Frees a native property or window tree buffer allocated by Xlib
    /// </summary>
    /// <param name="data">The allocated buffer pointer</param>
    [DllImport(Xlib)] private static extern int XFree(nint data);
    /// <summary>
    /// Temporarily pauses request processing from other X clients while focus is checked
    /// </summary>
    /// <param name="display">The connection that acquires the server grab</param>
    [DllImport(Xlib)] private static extern int XGrabServer(nint display);
    /// <summary>
    /// Lets the server resume processing other X clients' requests
    /// </summary>
    /// <param name="display">The connection that holds the server grab</param>
    [DllImport(Xlib)] private static extern int XUngrabServer(nint display);
    /// <summary>
    /// Attempts a temporary keyboard grab to detect an existing active grab elsewhere
    /// </summary>
    /// <param name="display">The open display connection</param>
    /// <param name="window">The target input window</param>
    /// <param name="ownerEvents">Whether to preserve owner event routing</param>
    /// <param name="pointerMode">The pointer event processing mode</param>
    /// <param name="keyboardMode">The keyboard event processing mode</param>
    /// <param name="time">The server timestamp, zero for current time</param>
    /// <returns>The grab status, zero on success</returns>
    [DllImport(Xlib)] private static extern int XGrabKeyboard(nint display, nuint window, int ownerEvents, int pointerMode,
        int keyboardMode, nuint time);
    /// <summary>
    /// Releases the temporary keyboard grab before paste key injection
    /// </summary>
    /// <param name="display">The open display connection</param>
    /// <param name="time">The server timestamp, zero for current time</param>
    [DllImport(Xlib)] private static extern int XUngrabKeyboard(nint display, nuint time);
    /// <summary>
    /// Flushes pending requests at the end of a server grab
    /// </summary>
    /// <param name="display">The open display connection</param>
    [DllImport(Xlib)] private static extern int XFlush(nint display);
    /// <summary>
    /// Maps an X11 keysym to a keycode under the current keymap
    /// </summary>
    /// <param name="display">The open display connection</param>
    /// <param name="key">The key symbol</param>
    /// <returns>The server keycode, or zero if unmapped</returns>
    [DllImport(Xlib)] private static extern byte XKeysymToKeycode(nint display, nuint key);
    /// <summary>
    /// Checks for XTest support before keyboard injection
    /// </summary>
    /// <param name="display">The open display connection</param>
    /// <param name="eventBase">Receives the extension event base</param>
    /// <param name="errorBase">Receives the extension error base</param>
    /// <param name="major">Receives the major version</param>
    /// <param name="minor">Receives the minor version</param>
    /// <returns>Nonzero when XTest is available</returns>
    [DllImport(Xtest)] private static extern int XTestQueryExtension(nint display, out int eventBase, out int errorBase,
        out int major, out int minor);
    /// <summary>
    /// Queues one synthetic press or release through the XTest extension
    /// </summary>
    /// <param name="display">The open display connection</param>
    /// <param name="keycode">The server keycode</param>
    /// <param name="pressed">Nonzero for press, zero for release</param>
    /// <param name="delay">Delay in milliseconds, zero for no delay</param>
    /// <returns>Nonzero when XTest accepts the event</returns>
    [DllImport(Xtest)] private static extern int XTestFakeKeyEvent(nint display, uint keycode, int pressed, nuint delay);
}
