using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using ClipboardPal.Core.Abstractions;

namespace ClipboardPal.Platform;

/// <summary>Owns the AX identity of the focused window and control captured before showing the panel.</summary>
[SupportedOSPlatform("macos")]
internal sealed class MacPasteTarget : IPasteTarget, IPasteWindowSource
{
    private const string AppServices = "/System/Library/Frameworks/ApplicationServices.framework/ApplicationServices";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const string CoreGraphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    private const string ObjCLib = "/usr/lib/libobjc.dylib";
    private const uint Utf8 = 0x08000100;
    private const ushort ANSI_V = 0x09;
    private const ulong Command = 1UL << 20;
    private const ulong KeyModifiers = Command | (1UL << 17) | (1UL << 18) | (1UL << 19);
    private const int HidSystemState = 1;
    private const nuint ActivateIgnoringOtherApps = 1 << 1;

    private static readonly nint FocusedWindow = CFStringCreateWithCString(0, "AXFocusedWindow", Utf8);
    private static readonly nint FocusedElement = CFStringCreateWithCString(0, "AXFocusedUIElement", Utf8);
    private static readonly nint WorkspaceClass = objc_getClass("NSWorkspace");
    private static readonly nint WorkspaceSelector = sel_registerName("sharedWorkspace");
    private static readonly nint FrontmostSelector = sel_registerName("frontmostApplication");
    private static readonly nint PidSelector = sel_registerName("processIdentifier");

    private nint _application;
    private nint _window;
    private nint _element;

    /// <summary>
    /// Starts a target identity with its PID before accessibility fields are captured
    /// </summary>
    /// <param name="processId">The foreground application's process ID</param>
    private MacPasteTarget(int processId) => ProcessId = processId;

    public int ProcessId { get; }
    public bool CanPaste => _window != 0 && _element != 0;
    public bool IsRunning => RunningApplication() != 0;
    public static bool AccessibilityGranted => AXIsProcessTrusted() && CGPreflightPostEventAccess();

    /// <summary>
    /// Captures the foreground app and its AX window and element, bounded by the AX messaging timeout
    /// </summary>
    /// <returns>The captured target, or null when no external foreground app can be retained</returns>
    public static MacPasteTarget? Capture()
    {
        var pid = GetFrontmostProcessId();
        if (pid <= 0 || pid == Environment.ProcessId)
            return null;

        var target = new MacPasteTarget(pid);
        if (!AXIsProcessTrusted())
            return target;

        target._application = AXUIElementCreateApplication(pid);
        if (target._application != 0)
        {
            // Accessibility calls run synchronously across processes. A hung app must not freeze the panel.
            AXUIElementSetMessagingTimeout(target._application, 0.06f);
            target._window = CopyAttribute(target._application, FocusedWindow);
            target._element = CopyAttribute(target._application, FocusedElement);
        }

        if (GetFrontmostProcessId() == pid)
            return target;

        target.Dispose();
        return null;
    }

    /// <inheritdoc />
    IPasteWindowIdentity? IPasteWindowSource.CaptureWindowIdentity() =>
        _window != 0 && CFGetTypeID(_window) == AXUIElementGetTypeID() ? new WindowIdentity(ProcessId, _window) : null;

    /// <summary>Owns an AX window reference for comparing newly captured targets across panel sessions.</summary>
    private sealed class WindowIdentity : IPasteWindowIdentity
    {
        private readonly int _processId;
        private nint _window;

        /// <summary>Retains the focused AX window independently of its original paste target.</summary>
        public WindowIdentity(int processId, nint window)
        {
            _processId = processId;
            _window = CFRetain(window);
        }

        /// <inheritdoc />
        public bool Matches(IPasteTarget? target) =>
            _window != 0 && target is MacPasteTarget mac && mac.ProcessId == _processId && mac._window != 0 &&
            CFEqual(_window, mac._window);

        /// <summary>Releases the reference owned by this window identity.</summary>
        public void Dispose() => Release(ref _window);
    }

    /// <summary>
    /// Reads the foreground application PID through NSWorkspace
    /// </summary>
    /// <returns>The current frontmost PID, or zero when unavailable</returns>
    public static int GetFrontmostProcessId()
    {
        var workspace = SendPtr(WorkspaceClass, WorkspaceSelector);
        var runningApplication = SendPtr(workspace, FrontmostSelector);
        return SendInt(runningApplication, PidSelector);
    }

    /// <summary>
    /// Yields activation to the captured app only while ClipboardPal owns the foreground
    /// </summary>
    public void ReturnFocus()
    {
        if (GetFrontmostProcessId() != Environment.ProcessId)
            return;

        var application = SendPtr(objc_getClass("NSApplication"), sel_registerName("sharedApplication"));
        var target = RunningApplication();
        if (target == 0)
            return;

        var yield = sel_registerName("yieldActivationToApplication:");
        if (SendBoolFromPtr(application, sel_registerName("respondsToSelector:"), yield) != 0)
            SendVoidFromPtr(application, yield, target);

        SendVoid(application, sel_registerName("deactivate"));

        var foreground = GetFrontmostProcessId();
        if (foreground == 0 || foreground == Environment.ProcessId)
            SendBoolFromULong(target, sel_registerName("activateWithOptions:"), ActivateIgnoringOtherApps);
    }

    /// <summary>
    /// Resolves the captured PID back to an NSRunningApplication
    /// </summary>
    /// <returns>The native running application handle, or zero when no longer available</returns>
    private nint RunningApplication() =>
        SendPtrFromInt(objc_getClass("NSRunningApplication"),
            sel_registerName("runningApplicationWithProcessIdentifier:"), ProcessId);

    /// <summary>
    /// Verifies the focused window before comparing the focused control within it
    /// </summary>
    /// <returns>Whether the captured focus matches, changed, or is unavailable</returns>
    public PasteFocus ReadFocus()
    {
        var windowFocus = CompareAttribute(_window, FocusedWindow);
        return windowFocus == PasteFocus.Matches
            ? CompareAttribute(_element, FocusedElement)
            : windowFocus;
    }

    /// <summary>
    /// Compares a captured accessibility attribute with its current native value and releases the temporary reference
    /// </summary>
    /// <param name="captured">The AX value captured before showing the panel</param>
    /// <param name="attribute">The AX attribute to query</param>
    /// <returns>The comparison result, or Unavailable when either value cannot be read</returns>
    private PasteFocus CompareAttribute(nint captured, nint attribute)
    {
        if (_application == 0 || captured == 0)
            return PasteFocus.Unavailable;

        var current = CopyAttribute(_application, attribute);
        if (current == 0)
            return PasteFocus.Unavailable;

        try
        {
            return CFEqual(current, captured) ? PasteFocus.Matches : PasteFocus.Changed;
        }
        finally
        {
            CFRelease(current);
        }
    }

    /// <summary>
    /// Checks Shift, Control, Option, and Command using the current HID modifier flags
    /// </summary>
    /// <returns>True when a relevant modifier is held</returns>
    public static bool ModifiersDown() =>
        (CGEventSourceFlagsState(HidSystemState) & KeyModifiers) != 0;

    /// <summary>
    /// Posts a process-bound Command-V key pair when event posting is permitted
    /// </summary>
    /// <returns>True when both events were posted to the captured PID</returns>
    public bool PostPaste()
    {
        if (!CGPreflightPostEventAccess())
            return false;

        var down = CGEventCreateKeyboardEvent(0, ANSI_V, true);
        var up = CGEventCreateKeyboardEvent(0, ANSI_V, false);
        try
        {
            if (down == 0 || up == 0)
                return false;

            CGEventSetFlags(down, Command);
            CGEventSetFlags(up, Command);
            // Bind the command to the verified process instead of pushing it into the system's
            // foreground event stream. A process switch during delivery cannot redirect it.
            CGEventPostToPid(ProcessId, down);
            CGEventPostToPid(ProcessId, up);
            return true;
        }
        finally
        {
            if (up != 0) CFRelease(up);
            if (down != 0) CFRelease(down);
        }
    }

    /// <summary>
    /// Releases the owned AX references for the target, window, and element
    /// </summary>
    public void Dispose()
    {
        Release(ref _element);
        Release(ref _window);
        Release(ref _application);
    }

    /// <summary>
    /// Copies an AX attribute for a caller that owns its release
    /// </summary>
    /// <param name="element">The AX object to query</param>
    /// <param name="attribute">The native attribute key</param>
    /// <returns>An owned value on success, otherwise zero</returns>
    private static nint CopyAttribute(nint element, nint attribute) =>
        AXUIElementCopyAttributeValue(element, attribute, out var value) == 0 ? value : 0;

    /// <summary>
    /// Releases an owned Core Foundation reference once and clears its storage
    /// </summary>
    /// <param name="reference">The field holding the native reference</param>
    private static void Release(ref nint reference)
    {
        if (reference == 0)
            return;

        CFRelease(reference);
        reference = 0;
    }

    /// <summary>
    /// Looks up Objective-C classes for foreground and activation operations
    /// </summary>
    /// <param name="name">The runtime class name</param>
    /// <returns>The class handle if registered</returns>
    [DllImport(ObjCLib)] private static extern nint objc_getClass(string name);
    /// <summary>
    /// Resolves a method name for foreground and activation messages
    /// </summary>
    /// <param name="name">The Objective-C method name</param>
    /// <returns>The selector handle</returns>
    [DllImport(ObjCLib)] private static extern nint sel_registerName(string name);
    /// <summary>
    /// Reads an object through a native zero-argument message
    /// </summary>
    /// <param name="receiver">The receiving object or class</param>
    /// <param name="selector">The selector to invoke</param>
    /// <returns>The returned object handle</returns>
    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")] private static extern nint SendPtr(nint receiver, nint selector);
    /// <summary>
    /// Reads the PID from NSRunningApplication using its int return type
    /// </summary>
    /// <param name="receiver">The running application</param>
    /// <param name="selector">The processIdentifier selector</param>
    /// <returns>The process ID</returns>
    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")] private static extern int SendInt(nint receiver, nint selector);
    /// <summary>
    /// Sends a native no-argument void message
    /// </summary>
    /// <param name="receiver">The application receiving the message</param>
    /// <param name="selector">The deactivation selector</param>
    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")] private static extern void SendVoid(nint receiver, nint selector);
    /// <summary>
    /// Resolves an NSRunningApplication by sending its lookup selector with a PID
    /// </summary>
    /// <param name="receiver">The receiving class</param>
    /// <param name="selector">The lookup selector</param>
    /// <param name="arg">The process ID</param>
    /// <returns>The running application handle</returns>
    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")] private static extern nint SendPtrFromInt(nint receiver, nint selector, int arg);
    /// <summary>
    /// Tests whether AppKit can handle a selector using its native BOOL signature
    /// </summary>
    /// <param name="receiver">The application object</param>
    /// <param name="selector">The respondsToSelector: selector</param>
    /// <param name="arg">The selector being queried</param>
    /// <returns>The native Boolean result</returns>
    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")] private static extern byte SendBoolFromPtr(nint receiver, nint selector, nint arg);
    /// <summary>
    /// Sends activation options with the native unsigned argument size
    /// </summary>
    /// <param name="receiver">The target running application</param>
    /// <param name="selector">The activateWithOptions: selector</param>
    /// <param name="arg">The activation options mask</param>
    /// <returns>The native Boolean result</returns>
    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")] private static extern byte SendBoolFromULong(nint receiver, nint selector, nuint arg);
    /// <summary>
    /// Sends an activation-yield message with the destination object
    /// </summary>
    /// <param name="receiver">The active NSApplication</param>
    /// <param name="selector">The yieldActivationToApplication: selector</param>
    /// <param name="arg">The application to activate</param>
    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")] private static extern void SendVoidFromPtr(nint receiver, nint selector, nint arg);

    /// <summary>
    /// Checks Accessibility trust without prompting the user
    /// </summary>
    /// <returns>True when Accessibility trusts the process</returns>
    [DllImport(AppServices)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool AXIsProcessTrusted();
    /// <summary>
    /// Acquires a native AX element representing the specified app
    /// </summary>
    /// <param name="pid">The destination process ID</param>
    /// <returns>An owned AX application reference</returns>
    [DllImport(AppServices)] private static extern nint AXUIElementCreateApplication(int pid);
    /// <summary>Gets the Core Foundation type ID of accessibility elements.</summary>
    [DllImport(AppServices)] private static extern nuint AXUIElementGetTypeID();
    /// <summary>
    /// Copies an attribute across the accessibility boundary
    /// </summary>
    /// <param name="element">The AX element</param>
    /// <param name="name">The native attribute name</param>
    /// <param name="value">Receives the owned attribute value on success</param>
    /// <returns>The AX error code, zero on success</returns>
    [DllImport(AppServices)] private static extern int AXUIElementCopyAttributeValue(nint element, nint name, out nint value);
    /// <summary>
    /// Sets the synchronous accessibility messaging timeout for the captured app
    /// </summary>
    /// <param name="element">The AX application element</param>
    /// <param name="timeout">The timeout in seconds</param>
    /// <returns>The AX error code</returns>
    [DllImport(AppServices)] private static extern int AXUIElementSetMessagingTimeout(nint element, float timeout);
    /// <summary>
    /// Creates a Core Foundation string used as an AX attribute identifier
    /// </summary>
    /// <param name="allocator">The allocator handle, zero for the default</param>
    /// <param name="text">The attribute name</param>
    /// <param name="encoding">The native encoding identifier</param>
    /// <returns>The owned CFString reference</returns>
    [DllImport(CoreFoundation)] private static extern nint CFStringCreateWithCString(nint allocator, string text, uint encoding);
    /// <summary>Gets the runtime type ID of a Core Foundation object.</summary>
    [DllImport(CoreFoundation)] private static extern nuint CFGetTypeID(nint reference);
    /// <summary>Retains a Core Foundation object for an additional owner.</summary>
    [DllImport(CoreFoundation)] private static extern nint CFRetain(nint reference);
    /// <summary>
    /// Compares Core Foundation values by native equality
    /// </summary>
    /// <param name="first">The first AX attribute value</param>
    /// <param name="second">The second AX attribute value</param>
    /// <returns>True when the values compare equal</returns>
    [DllImport(CoreFoundation)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool CFEqual(nint first, nint second);
    /// <summary>
    /// Releases a retained Core Foundation object
    /// </summary>
    /// <param name="reference">The owned object reference</param>
    [DllImport(CoreFoundation)] private static extern void CFRelease(nint reference);
    /// <summary>
    /// Allocates a synthetic Quartz key event for the paste gesture
    /// </summary>
    /// <param name="source">The source handle, zero to use the default</param>
    /// <param name="key">The virtual key code</param>
    /// <param name="down">Whether this is the key-down transition</param>
    /// <returns>The owned event handle or zero on failure</returns>
    [DllImport(CoreGraphics)] private static extern nint CGEventCreateKeyboardEvent(nint source, ushort key, [MarshalAs(UnmanagedType.I1)] bool down);
    /// <summary>
    /// Sets the modifier state carried by a synthetic Quartz event
    /// </summary>
    /// <param name="evt">The event to update</param>
    /// <param name="flags">The new native event flag mask</param>
    [DllImport(CoreGraphics)] private static extern void CGEventSetFlags(nint evt, ulong flags);
    /// <summary>
    /// Reads modifier flags from the specified Quartz event source state
    /// </summary>
    /// <param name="state">The state identifier, here the HID system state</param>
    /// <returns>The native flag mask</returns>
    [DllImport(CoreGraphics)] private static extern ulong CGEventSourceFlagsState(int state);
    /// <summary>
    /// Posts an event directly to one process rather than the system-wide event stream
    /// </summary>
    /// <param name="pid">The captured destination PID</param>
    /// <param name="evt">The event to deliver</param>
    [DllImport(CoreGraphics)] private static extern void CGEventPostToPid(int pid, nint evt);
    /// <summary>
    /// Checks Quartz permission to post synthetic events without prompting
    /// </summary>
    /// <returns>True when event posting is permitted</returns>
    [DllImport(CoreGraphics)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool CGPreflightPostEventAccess();
}
