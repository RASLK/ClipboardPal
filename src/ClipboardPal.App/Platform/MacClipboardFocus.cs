using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia.Threading;

namespace ClipboardPal.Platform;

/// <summary>
/// Identifies the foreground app and the boundary after which a clipboard write can be attributed to it
/// </summary>
/// <param name="ProcessId">The observed foreground PID, or zero when unverified</param>
/// <param name="Generation">The monotonic activation generation</param>
/// <param name="BoundaryRevision">The clipboard revision read for that activation</param>
internal readonly record struct MacClipboardFocusSnapshot(int ProcessId, long Generation, long BoundaryRevision);

/// <summary>Tracks the clipboard revision at each macOS foreground application transition.</summary>
[SupportedOSPlatform("macos")]
internal sealed class MacClipboardFocus : IDisposable
{
    private const string ObjC = "/usr/lib/libobjc.dylib";
    private const string AppKit = "/System/Library/Frameworks/AppKit.framework/AppKit";
    private const string ObserverClassName = "ClipboardPalMacClipboardFocusObserver";

    private static readonly ConcurrentDictionary<nint, MacClipboardFocus> Observers = new();
    private static readonly ActivationCallback Callback = ObserveActivation;
    private static readonly nint ActivationSelector = Sel("clipboardPalWorkspaceDidActivate:");
    private static readonly nint ObserverClass = CreateObserverClass();

    private readonly nint _center;
    private readonly nint _applicationKey;
    private nint _observer;
    private long _generation;
    private MacClipboardFocusSnapshot _snapshot = new(0, 0, ClipboardRevision.Unknown);

    /// <summary>
    /// Registers a workspace observer on the UI thread and samples the current foreground app
    /// </summary>
    internal MacClipboardFocus()
    {
        Dispatcher.UIThread.VerifyAccess();
        var (notificationName, applicationKey) = GetNotificationConstants();
        _applicationKey = applicationKey;
        var workspace = SendPtr(objc_getClass("NSWorkspace"), Sel("sharedWorkspace"));
        _center = SendPtr(workspace, Sel("notificationCenter"));
        if (_center == 0 || ObserverClass == 0 || notificationName == 0 || _applicationKey == 0)
            return;

        _observer = SendPtr(SendPtr(ObserverClass, Sel("alloc")), Sel("init"));
        if (_observer == 0)
            return;

        Observers[_observer] = this;
        AddObserver(_center, Sel("addObserver:selector:name:object:"), _observer, ActivationSelector, notificationName, 0);
        RecordActivation(MacPasteTarget.GetFrontmostProcessId(), Interlocked.Increment(ref _generation));
    }

    /// <summary>
    /// Checks that no activation invalidated the sampled foreground identity
    /// </summary>
    /// <returns>The latest snapshot with its PID cleared if attribution is unsafe</returns>
    internal MacClipboardFocusSnapshot Current()
    {
        Dispatcher.UIThread.VerifyAccess();
        var observed = _snapshot;
        return _observer != 0 && observed.ProcessId > 0 &&
               observed.BoundaryRevision != ClipboardRevision.Unknown &&
               observed.ProcessId == MacPasteTarget.GetFrontmostProcessId() &&
               observed.Generation == Interlocked.Read(ref _generation)
            ? observed
            : observed with { ProcessId = 0 };
    }

    /// <summary>
    /// Unregisters the workspace observer on the UI thread and releases its native object
    /// </summary>
    public void Dispose()
    {
        Dispatcher.UIThread.VerifyAccess();
        var observer = _observer;
        if (observer == 0)
            return;

        _observer = 0;
        Observers.TryRemove(observer, out _);
        SendVoidWithPtr(_center, Sel("removeObserver:"), observer);
        SendVoid(observer, Sel("release"));
    }

    /// <summary>
    /// Invalidates the old generation immediately and forwards the new PID to the UI thread
    /// </summary>
    /// <param name="observer">The AppKit observer instance</param>
    /// <param name="selector">The notification handler selector</param>
    /// <param name="notification">The workspace activation notification</param>
    private static void ObserveActivation(nint observer, nint selector, nint notification)
    {
        if (!Observers.TryGetValue(observer, out var owner))
            return;

        // Invalidate a sampled generation immediately, even when delivery must hop to the UI.
        var generation = Interlocked.Increment(ref owner._generation);
        var userInfo = SendPtr(notification, Sel("userInfo"));
        var application = SendPtrWithPtr(userInfo, Sel("objectForKey:"), owner._applicationKey);
        var pid = SendInt(application, Sel("processIdentifier"));
        if (Dispatcher.UIThread.CheckAccess())
        {
            owner.RecordActivation(pid, generation);
            return;
        }

        Dispatcher.UIThread.Post(() => owner.RecordActivation(pid, generation));
    }

    /// <summary>
    /// Captures the clipboard revision for the newest activation that reaches the UI thread
    /// </summary>
    /// <param name="pid">The newly foreground process ID</param>
    /// <param name="generation">The generation assigned when the activation arrived</param>
    private void RecordActivation(int pid, long generation)
    {
        if (_observer != 0 && generation > _snapshot.Generation)
            _snapshot = new MacClipboardFocusSnapshot(pid, generation, ClipboardRevision.Current());
    }

    /// <summary>
    /// Installs the managed notification callback on a dedicated Objective-C observer class
    /// </summary>
    /// <returns>The registered class, or zero when creation fails</returns>
    private static nint CreateObserverClass()
    {
        var observerClass = objc_allocateClassPair(objc_getClass("NSObject"), ObserverClassName, 0);
        if (observerClass == 0)
            return 0;

        if (!class_addMethod(observerClass, ActivationSelector, Marshal.GetFunctionPointerForDelegate(Callback), "v@:@"))
        {
            objc_disposeClassPair(observerClass);
            return 0;
        }

        objc_registerClassPair(observerClass);
        return observerClass;
    }

    /// <summary>
    /// Loads the exported AppKit NSString constants used by the workspace observer
    /// </summary>
    /// <returns>The activation notification name and application user-info key</returns>
    private static (nint Name, nint ApplicationKey) GetNotificationConstants()
    {
        if (!NativeLibrary.TryLoad(AppKit, out var library))
            return default;

        try
        {
            if (!NativeLibrary.TryGetExport(library, "NSWorkspaceDidActivateApplicationNotification", out var name) ||
                !NativeLibrary.TryGetExport(library, "NSWorkspaceApplicationKey", out var applicationKey))
                return default;

            return (Marshal.ReadIntPtr(name), Marshal.ReadIntPtr(applicationKey));
        }
        finally
        {
            NativeLibrary.Free(library);
        }
    }

    /// <summary>
    /// Resolves an Objective-C message name for the workspace observer
    /// </summary>
    /// <param name="name">The selector name</param>
    /// <returns>The native selector handle</returns>
    private static nint Sel(string name) => sel_registerName(name);

    /// <summary>
    /// Defines the native ABI for an Objective-C notification handler
    /// </summary>
    /// <param name="observer">The observer instance</param>
    /// <param name="selector">The dispatched selector</param>
    /// <param name="notification">The NSNotification argument</param>
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void ActivationCallback(nint observer, nint selector, nint notification);

    /// <summary>
    /// Looks up an Objective-C runtime class for observer setup
    /// </summary>
    /// <param name="name">The runtime class name</param>
    /// <returns>The class handle if registered</returns>
    [DllImport(ObjC)] private static extern nint objc_getClass(string name);
    /// <summary>
    /// Interns the selector name used in a native message send
    /// </summary>
    /// <param name="name">The Objective-C method name</param>
    /// <returns>The native selector handle</returns>
    [DllImport(ObjC)] private static extern nint sel_registerName(string name);
    /// <summary>
    /// Allocates an observer subclass before its native method is installed
    /// </summary>
    /// <param name="superclass">The parent class</param>
    /// <param name="name">The runtime name of the new class</param>
    /// <param name="extraBytes">Extra bytes to allocate after the class and metaclass objects</param>
    /// <returns>The allocated class or zero on failure</returns>
    [DllImport(ObjC)] private static extern nint objc_allocateClassPair(nint superclass, string name, nuint extraBytes);
    /// <summary>
    /// Publishes the prepared observer class to the Objective-C runtime
    /// </summary>
    /// <param name="cls">The allocated class with its selector installed</param>
    [DllImport(ObjC)] private static extern void objc_registerClassPair(nint cls);
    /// <summary>
    /// Discards the unregistered observer class when callback installation fails
    /// </summary>
    /// <param name="cls">The allocated class to free</param>
    [DllImport(ObjC)] private static extern void objc_disposeClassPair(nint cls);
    /// <summary>
    /// Associates the observer selector with a managed callback exposed as a native function pointer
    /// </summary>
    /// <param name="cls">The receiving class</param>
    /// <param name="selector">The selector implemented by the callback</param>
    /// <param name="implementation">The callback entry point</param>
    /// <param name="types">The Objective-C method type encoding</param>
    /// <returns>True when the method is installed</returns>
    [DllImport(ObjC)] [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool class_addMethod(nint cls, nint selector, nint implementation, string types);
    /// <summary>
    /// Reads an object returned by a zero-argument Objective-C message
    /// </summary>
    /// <param name="receiver">The receiver</param>
    /// <param name="selector">The selector to invoke</param>
    /// <returns>The native object handle</returns>
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint SendPtr(nint receiver, nint selector);
    /// <summary>
    /// Looks up an object through a one-object Objective-C message
    /// </summary>
    /// <param name="receiver">The receiver</param>
    /// <param name="selector">The selector to invoke</param>
    /// <param name="argument">The native object argument</param>
    /// <returns>The native object handle</returns>
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint SendPtrWithPtr(nint receiver, nint selector, nint argument);
    /// <summary>
    /// Reads a process identifier using the native int return type
    /// </summary>
    /// <param name="receiver">The NSRunningApplication instance</param>
    /// <param name="selector">The processIdentifier selector</param>
    /// <returns>The PID</returns>
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern int SendInt(nint receiver, nint selector);
    /// <summary>
    /// Sends a parameterless cleanup message to an Objective-C object
    /// </summary>
    /// <param name="receiver">The native object</param>
    /// <param name="selector">The release selector</param>
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void SendVoid(nint receiver, nint selector);
    /// <summary>
    /// Sends a native void message with one object argument
    /// </summary>
    /// <param name="receiver">The notification center</param>
    /// <param name="selector">The removeObserver: selector</param>
    /// <param name="argument">The observer being removed</param>
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void SendVoidWithPtr(nint receiver, nint selector, nint argument);
    /// <summary>
    /// Registers an observer for a named notification through NSNotificationCenter
    /// </summary>
    /// <param name="center">The workspace notification center</param>
    /// <param name="selector">The registration selector</param>
    /// <param name="observer">The observer receiving callbacks</param>
    /// <param name="handler">The selector to invoke on notification</param>
    /// <param name="notification">The notification name</param>
    /// <param name="sender">The sender filter, zero for any sender</param>
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void AddObserver(nint center, nint selector, nint observer, nint handler, nint notification, nint sender);
}
