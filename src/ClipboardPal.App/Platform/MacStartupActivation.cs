using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;

namespace ClipboardPal.Platform;

internal static class MacStartupActivation
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    private const string AppKit = "/System/Library/Frameworks/AppKit.framework/AppKit";
    internal static readonly Version AuditedAvaloniaVersion = new(11, 3, 18, 0);

    /// <summary>
    /// Detaches the audited Avalonia delegate's two launch observers so startup keeps the foreground app
    /// </summary>
    [SupportedOSPlatform("macos")]
    internal static void PreserveForegroundDuringLaunch()
    {
        if (typeof(MacOSPlatformOptions).Assembly.GetName().Version != AuditedAvaloniaVersion)
            return;

        var application = Send0(objc_getClass("NSApplication"), Sel("sharedApplication"));
        var launchObserver = Send0(application, Sel("delegate"));
        if (launchObserver == 0 || object_getClass(launchObserver) != objc_getClass("AvnAppDelegate"))
            return;

        // Avalonia 11.3.18 activates Dock in willFinishLaunching when its desired policy differs,
        // and activates itself in didFinishLaunching. AppKit observes these notifications on
        // behalf of the delegate. Keep the delegate and AvnApplication keyboard dispatch in place.
        if (!NativeLibrary.TryLoad(AppKit, out var appKit))
            return;

        try
        {
            if (!NativeLibrary.TryGetExport(appKit, "NSApplicationWillFinishLaunchingNotification", out var willLaunch) ||
                !NativeLibrary.TryGetExport(appKit, "NSApplicationDidFinishLaunchingNotification", out var didLaunch))
                return;

            var center = Send0(objc_getClass("NSNotificationCenter"), Sel("defaultCenter"));
            var remove = Sel("removeObserver:name:object:");
            RemoveObserver(center, remove, launchObserver, Marshal.ReadIntPtr(willLaunch), 0);
            RemoveObserver(center, remove, launchObserver, Marshal.ReadIntPtr(didLaunch), 0);
        }
        finally
        {
            NativeLibrary.Free(appKit);
        }
    }

    /// <summary>
    /// Converts an AppKit method name to an Objective-C selector
    /// </summary>
    /// <param name="selector">The selector name</param>
    /// <returns>The selector handle</returns>
    private static nint Sel(string selector) => sel_registerName(selector);

    /// <summary>
    /// Looks up the runtime class needed to identify or configure the launch delegate
    /// </summary>
    /// <param name="name">The Objective-C class name</param>
    /// <returns>The class handle if registered</returns>
    [DllImport(ObjC)]
    private static extern nint objc_getClass(string name);
    /// <summary>
    /// Reads the delegate instance's concrete Objective-C class
    /// </summary>
    /// <param name="instance">The native delegate object</param>
    /// <returns>The object's runtime class</returns>
    [DllImport(ObjC)]
    private static extern nint object_getClass(nint instance);
    /// <summary>
    /// Interns the selector name for AppKit message dispatch
    /// </summary>
    /// <param name="name">The Objective-C method name</param>
    /// <returns>The selector handle</returns>
    [DllImport(ObjC)]
    private static extern nint sel_registerName(string name);
    /// <summary>
    /// Reads an object via a zero-argument Objective-C message
    /// </summary>
    /// <param name="target">The receiving object or class</param>
    /// <param name="selector">The method selector</param>
    /// <returns>The native object handle</returns>
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern nint Send0(nint target, nint selector);
    /// <summary>
    /// Removes one named notification subscription from the launch delegate
    /// </summary>
    /// <param name="center">The default notification center</param>
    /// <param name="selector">The removeObserver:name:object: selector</param>
    /// <param name="observer">The Avalonia application delegate</param>
    /// <param name="name">The launch notification name</param>
    /// <param name="sender">The sender filter, zero for any sender</param>
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void RemoveObserver(nint center, nint selector, nint observer, nint name, nint sender);
}
