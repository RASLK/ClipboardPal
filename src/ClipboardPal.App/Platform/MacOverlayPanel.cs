using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Embedding;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;

namespace ClipboardPal.Platform;

/// <summary>Hosts Avalonia content in an AppKit panel that leaves the active app in place.</summary>
[SupportedOSPlatform("macos")]
internal sealed class MacOverlayPanel : IDisposable
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    private const uint NonactivatingPanel = 1 << 7;
    private const uint Buffered = 2;
    private const uint CanJoinAllSpaces = 1 << 0;
    private const uint IgnoresCycle = 1 << 6;
    private const uint FullScreenAuxiliary = 1 << 8;
    private const nint StatusWindowLevel = 25;

    private readonly EmbeddableControlRoot _root;
    private nint _panel;
    private bool _rendering;
    private bool _visible;
    private bool _disposed;

    /// <summary>
    /// The same history NSWindow is reused across openings. It must be allowed to join
    /// the current Space even when another application is in fullscreen.
    /// </summary>
    /// <param name="window">The Avalonia history window backed by an NSWindow</param>
    internal static void ConfigureHistoryWindow(Window window)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (window.TryGetPlatformHandle() is { HandleDescriptor: "NSWindow", Handle: var handle } && handle != 0)
        {
            Send(handle, "setCollectionBehavior:", (nint)(CanJoinAllSpaces | FullScreenAuxiliary));
        }
    }

    /// <summary>
    /// Embeds Avalonia content in a transparent nonactivating AppKit panel on the UI thread
    /// </summary>
    /// <param name="content">The visual hosted by the panel</param>
    /// <param name="cocoaFrame">The initial frame in AppKit desktop points</param>
    /// <param name="interactive">Whether the panel receives mouse events</param>
    public MacOverlayPanel(Control content, Rect cocoaFrame, bool interactive)
    {
        Dispatcher.UIThread.VerifyAccess();
        _root = new EmbeddableControlRoot
        {
            Content = content,
            Background = Brushes.Transparent,
            TransparencyLevelHint = [WindowTransparencyLevel.Transparent]
        };
        try
        {
            var view = _root.TryGetPlatformHandle()?.Handle ?? 0;
            if (view == 0)
            {
                throw new InvalidOperationException("Avalonia did not supply an NSView for the overlay.");
            }

            // A borderless panel has no key window eligibility. Avoid taking keyboard focus from
            // a viewer that dismisses on resignKeyWindow even when its app remains active.
            _panel = InitPanel(Send(objc_getClass("NSPanel"), "alloc"), Sel("initWithContentRect:styleMask:backing:defer:"),
                new NativeRect(cocoaFrame), NonactivatingPanel, Buffered, 0);
            if (_panel == 0)
            {
                throw new InvalidOperationException("Could not create the AppKit overlay panel.");
            }

            SetBool("setReleasedWhenClosed:", false);
            // NSWindowAnimationBehaviorNone keeps panel transitions out of screen captures.
            Send(_panel, "setAnimationBehavior:", 2);
            SetBool("setOpaque:", false);
            SetBool("setHasShadow:", false);
            SetBool("setHidesOnDeactivate:", false);
            SetBool("setBecomesKeyOnlyIfNeeded:", true);
            SetBool("setIgnoresMouseEvents:", !interactive);
            SetBool("setAcceptsMouseMovedEvents:", interactive);
            Send(_panel, "setBackgroundColor:", Send(objc_getClass("NSColor"), "clearColor"));
            Send(_panel, "setCollectionBehavior:", (nint)(CanJoinAllSpaces | FullScreenAuxiliary | IgnoresCycle));
            Send(_panel, "setLevel:", StatusWindowLevel);
            SetFrame(_panel, Sel("setFrame:display:"), new NativeRect(cocoaFrame), 0);
            Send(_panel, "setContentView:", view);
            _root.Prepare();
            // Avalonia 11.3.18 can leave the NSView without a backing frame if the AppKit
            // loop runs between Prepare and StartRendering. Keep the panel off-screen
            // while the screenshot provider finishes reading the unobstructed display.
            StartRendering();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>
    /// Starts the first frame during preparation and resumes rendering only after a hide.
    /// </summary>
    private void StartRendering()
    {
        if (!_rendering)
        {
            _root.StartRendering();
            _rendering = true;
        }
    }

    /// <summary>
    /// Orders the native panel above windows without requesting activation.
    /// </summary>
    public void Show()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_visible)
        {
            return;
        }

        StartRendering();
        Send(_panel, "orderFrontRegardless");
        _visible = true;
    }

    /// <summary>
    /// Orders the native panel out and pauses rendering so it can be shown again
    /// </summary>
    public void Hide()
    {
        if (_visible)
        {
            Send(_panel, "orderOut:", 0);
            _visible = false;
        }
        // A cancelled initial capture can dispose a rendering panel that was never shown.
        if (_rendering)
        {
            _root.StopRendering();
            _rendering = false;
        }
    }

    /// <summary>
    /// Closes the Avalonia root, detaches its view, and releases the native panel
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Hide();
        try
        {
            CloseEmbeddedRoot();
        }
        finally
        {
            if (_panel != 0)
            {
                Send(_panel, "setContentView:", 0);
                Send(_panel, "close");
                Send(_panel, "release");
                _panel = 0;
            }
        }
    }

    /// <summary>
    /// Delivers Avalonia's missing close notification before disposing the embedded NSView
    /// </summary>
    private void CloseEmbeddedRoot()
    {
        var platform = _root.PlatformImpl;
        if (platform is null)
        {
            return;
        }

        // The native panel owns the window. Disposing an embedded NSView does not report a
        // window close to Avalonia. Deliver it explicitly to release the compositor target
        // and detach the root's app-wide input and theme subscriptions before releasing NSView.
        try
        {
            HandleAvaloniaClosed(_root);
        }
        finally
        {
            platform.Dispose();
        }
    }

    /// <summary>
    /// Calls Avalonia's internal close handler for a root owned by an AppKit host
    /// </summary>
    /// <param name="root">The embedded Avalonia top level being closed</param>
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "HandleClosed")]
    private static extern void HandleAvaloniaClosed(TopLevel root);

    /// <summary>Read the capture frame and camera clearance from the same display, both in AppKit points.</summary>
    public static (Rect Frame, double SafeTop, CaptureDisplay? Display) CaptureScreenAtPointer()
    {
        var (screen, frame) = ScreenAt(PointerInCocoa());
        var display = DescribeCaptureDisplay(screen, frame);
        if (!OperatingSystem.IsMacOSVersionAtLeast(12))
        {
            return (frame, 0, display);
        }

        var selector = Sel("safeAreaInsets");
        if (RuntimeInformation.ProcessArchitecture == Architecture.X64)
        {
            GetInsetsStret(out var insets, screen, selector);
            return (frame, insets.Top, display);
        }
        return (frame, GetInsets(screen, selector).Top, display);
    }

    /// <summary>Rechecks display identity at the overlay's center without following the mouse.</summary>
    internal static CaptureDisplay? CaptureDisplayAt(Point cocoaPoint)
    {
        return FindScreenAt(cocoaPoint) is { } display
            ? DescribeCaptureDisplay(display.Screen, display.Frame)
            : null;
    }

    /// <summary>Reads the display number and backing scale from the same NSScreen as the capture bounds.</summary>
    private static CaptureDisplay? DescribeCaptureDisplay(nint screen, Rect frame)
    {
        var key = SendText(objc_getClass("NSString"), Sel("stringWithUTF8String:"), "NSScreenNumber");
        var number = Send(Send(screen, "deviceDescription"), "objectForKey:", key);
        var id = Send(number, "unsignedIntValue");
        var scaling = SendDouble(screen, Sel("backingScaleFactor"));
        if (id == 0 || !double.IsFinite(scaling) || scaling <= 0)
        {
            return null;
        }
        var orientation = CGDisplayRotation((uint)id) switch
        {
            0 => ScreenOrientation.Landscape,
            90 => ScreenOrientation.Portrait,
            180 => ScreenOrientation.LandscapeFlipped,
            270 => ScreenOrientation.PortraitFlipped,
            _ => ScreenOrientation.None
        };
        return new CaptureDisplay("NSScreenNumber", id, ToCocoaFrame(frame), scaling, orientation);
    }

    /// <summary>
    /// Finds the screen containing a Cocoa point and falls back to the primary screen
    /// </summary>
    /// <param name="cocoaPoint">The position in AppKit desktop points</param>
    /// <returns>The selected screen frame in AppKit coordinates</returns>
    public static Rect ScreenFrameAt(Point cocoaPoint) => ScreenAt(cocoaPoint).Frame;

    /// <summary>Keep the borrowed NSScreen alongside its frame for synchronous queries on the UI thread.</summary>
    private static (nint Screen, Rect Frame) ScreenAt(Point cocoaPoint) =>
        FindScreenAt(cocoaPoint) ?? throw new InvalidOperationException("No screen is available for the overlay.");

    /// <summary>Finds the display under a Cocoa point without treating a disconnected display as available.</summary>
    private static (nint Screen, Rect Frame)? FindScreenAt(Point cocoaPoint)
    {
        var screens = Send(objc_getClass("NSScreen"), "screens");
        var count = Send(screens, "count");
        if (count == 0)
        {
            return null;
        }
        for (nint i = 0; i < count; ++i)
        {
            var screen = Send(screens, "objectAtIndex:", i);
            var frame = GetScreenFrame(screen);
            if (ScreenshotGeometry.ContainsMacPointer(frame, cocoaPoint))
            {
                return (screen, frame);
            }
        }
        var primary = Send(screens, "objectAtIndex:", 0);
        return (primary, GetScreenFrame(primary));
    }

    /// <summary>
    /// Reads the mouse location in AppKit's lower-left desktop coordinate system
    /// </summary>
    /// <returns>The pointer in desktop points</returns>
    public static Point PointerInCocoa()
    {
        var pointer = GetPoint(objc_getClass("NSEvent"), Sel("mouseLocation"));
        return new Point(pointer.X, pointer.Y);
    }

    /// <summary>Converts between AppKit and Quartz desktop point coordinates in either direction.</summary>
    /// <param name="quartzRect">The desktop rectangle to flip to the other Y-axis convention</param>
    public static Rect ToCocoaFrame(Rect quartzRect) => FlipDesktopY(quartzRect, PrimaryScreenFrame().Bottom);

    /// <summary>
    /// Flips a rectangle around the primary screen boundary for the AppKit and Quartz Y conventions
    /// </summary>
    /// <param name="frame">The rectangle in either desktop convention</param>
    /// <param name="primaryTop">The reference Y boundary from the primary screen</param>
    /// <returns>The equivalent rectangle in the other convention</returns>
    private static Rect FlipDesktopY(Rect frame, double primaryTop) =>
        new(frame.X, primaryTop - frame.Bottom, frame.Width, frame.Height);

    /// <summary>
    /// Reads the first AppKit screen frame as the reference for desktop coordinate conversion
    /// </summary>
    /// <returns>The primary screen frame in AppKit points</returns>
    private static Rect PrimaryScreenFrame()
    {
        var screens = Send(objc_getClass("NSScreen"), "screens");
        if (Send(screens, "count") == 0)
        {
            throw new InvalidOperationException("No screen is available for the overlay.");
        }
        return GetScreenFrame(Send(screens, "objectAtIndex:", 0));
    }

    /// <summary>
    /// Reads NSScreen's rectangle using the architecture-specific Objective-C structure return ABI
    /// </summary>
    /// <param name="screen">The NSScreen instance</param>
    /// <returns>The screen frame in desktop points</returns>
    private static Rect GetScreenFrame(nint screen)
    {
        if (RuntimeInformation.ProcessArchitecture == Architecture.X64)
        {
            GetRectStret(out var frame, screen, Sel("frame"));
            return frame.ToRect();
        }
        return GetRect(screen, Sel("frame")).ToRect();
    }

    /// <summary>
    /// Encodes a managed Boolean as the native one-byte argument for a panel setter
    /// </summary>
    /// <param name="method">The panel property selector</param>
    /// <param name="value">The Boolean value</param>
    private void SetBool(string method, bool value) =>
        SendBool(_panel, Sel(method), value ? (byte)1 : (byte)0);

    /// <summary>
    /// Converts an AppKit method name to a runtime selector
    /// </summary>
    /// <param name="selector">The selector name</param>
    /// <returns>The selector handle</returns>
    private static nint Sel(string selector) => sel_registerName(selector);
    /// <summary>
    /// Invokes an Objective-C message with no explicit arguments
    /// </summary>
    /// <param name="target">The receiving object or class</param>
    /// <param name="selector">The selector name</param>
    /// <returns>The pointer-sized return value when used by the caller</returns>
    private static nint Send(nint target, string selector) => Send0(target, Sel(selector));
    /// <summary>
    /// Invokes an Objective-C message with one pointer-sized argument
    /// </summary>
    /// <param name="target">The receiving object or class</param>
    /// <param name="selector">The selector name</param>
    /// <param name="value">The native value to send</param>
    /// <returns>The pointer-sized return value when used by the caller</returns>
    private static nint Send(nint target, string selector, nint value) => Send1(target, Sel(selector), value);

    /// <summary>
    /// Matches the native layout of an AppKit point returned by Objective-C
    /// </summary>
    /// <param name="X">The horizontal point coordinate</param>
    /// <param name="Y">The vertical point coordinate</param>
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct NativePoint(double X, double Y);

    /// <summary>AppKit returns NSEdgeInsets in top, left, bottom, right order on both supported Mac architectures.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct NativeInsets(double Top, double Left, double Bottom, double Right);

    /// <summary>
    /// Matches the native layout used for AppKit rectangles in messages
    /// </summary>
    /// <param name="X">The left edge</param>
    /// <param name="Y">The origin's vertical coordinate</param>
    /// <param name="Width">The rectangle width</param>
    /// <param name="Height">The rectangle height</param>
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct NativeRect(double X, double Y, double Width, double Height)
    {
        /// <summary>
        /// Packs an Avalonia rectangle for an AppKit call without converting its coordinates
        /// </summary>
        /// <param name="rect">The rectangle already expressed in AppKit points</param>
        public NativeRect(Rect rect) : this(rect.X, rect.Y, rect.Width, rect.Height) { }
        /// <summary>
        /// Copies the native rectangle fields into an Avalonia rectangle
        /// </summary>
        /// <returns>The same coordinates and dimensions as a managed rectangle</returns>
        public Rect ToRect() => new(X, Y, Width, Height);
    }

    /// <summary>
    /// Looks up AppKit classes used for panel creation and geometry
    /// </summary>
    /// <param name="name">The Objective-C runtime class name</param>
    /// <returns>The class handle if registered</returns>
    [DllImport(ObjC)]
    private static extern nint objc_getClass(string name);
    /// <summary>
    /// Interns the name of an AppKit message
    /// </summary>
    /// <param name="name">The Objective-C method name</param>
    /// <returns>The native selector handle</returns>
    [DllImport(ObjC)]
    private static extern nint sel_registerName(string name);
    /// <summary>
    /// Dispatches an Objective-C message with the no-argument pointer-sized signature
    /// </summary>
    /// <param name="target">The receiving object or class</param>
    /// <param name="selector">The selector to send</param>
    /// <returns>The raw return value when the selector supplies one</returns>
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern nint Send0(nint target, nint selector);
    /// <summary>
    /// Dispatches a message carrying one pointer-sized value
    /// </summary>
    /// <param name="target">The receiving object</param>
    /// <param name="selector">The selector to send</param>
    /// <param name="value">The native argument</param>
    /// <returns>The raw return value when the selector supplies one</returns>
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern nint Send1(nint target, nint selector, nint value);
    /// <summary>Dispatches a message carrying a UTF-8 string to Objective-C.</summary>
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern nint SendText(nint target, nint selector, [MarshalAs(UnmanagedType.LPUTF8Str)] string value);
    /// <summary>Reads a CGFloat through the floating-point return convention on 64-bit macOS.</summary>
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern double SendDouble(nint target, nint selector);
    /// <summary>Reads rotation separately from the frame, which is unchanged at 180 degrees.</summary>
    [DllImport("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")]
    private static extern double CGDisplayRotation(uint display);
    /// <summary>
    /// Dispatches a void panel setter using Objective-C's one-byte Boolean ABI
    /// </summary>
    /// <param name="target">The receiving panel</param>
    /// <param name="selector">The setter selector</param>
    /// <param name="value">The native Boolean value</param>
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void SendBool(nint target, nint selector, byte value);
    /// <summary>
    /// Reads the NSEvent pointer position using the native point return layout
    /// </summary>
    /// <param name="target">The NSEvent class</param>
    /// <param name="selector">The mouseLocation selector</param>
    /// <returns>The returned native point</returns>
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern NativePoint GetPoint(nint target, nint selector);
    /// <summary>
    /// Reads a rectangle from an Objective-C method on the direct-return path
    /// </summary>
    /// <param name="target">The receiving NSScreen</param>
    /// <param name="selector">The frame selector</param>
    /// <returns>The native screen rectangle</returns>
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern NativeRect GetRect(nint target, nint selector);
    /// <summary>
    /// Reads an NSScreen rectangle through the Intel structure-return entry point
    /// </summary>
    /// <param name="frame">Receives the rectangle via the hidden return buffer</param>
    /// <param name="target">The receiving NSScreen</param>
    /// <param name="selector">The frame selector</param>
    [DllImport(ObjC, EntryPoint = "objc_msgSend_stret")]
    private static extern void GetRectStret(out NativeRect frame, nint target, nint selector);

    /// <summary>Read NSScreen.safeAreaInsets using the Apple Silicon structure return convention.</summary>
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern NativeInsets GetInsets(nint target, nint selector);

    /// <summary>Read NSScreen.safeAreaInsets using the Intel structure return convention.</summary>
    [DllImport(ObjC, EntryPoint = "objc_msgSend_stret")]
    private static extern void GetInsetsStret(out NativeInsets insets, nint target, nint selector);
    /// <summary>
    /// Initializes an allocated NSPanel with its frame and drawing options
    /// </summary>
    /// <param name="target">The allocated NSPanel</param>
    /// <param name="selector">The native initializer selector</param>
    /// <param name="frame">The content rectangle in AppKit points</param>
    /// <param name="style">The style mask</param>
    /// <param name="backing">The backing store mode</param>
    /// <param name="defer">Whether to defer creation of the native window</param>
    /// <returns>The initialized panel handle</returns>
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern nint InitPanel(nint target, nint selector, NativeRect frame, nuint style, nuint backing, byte defer);
    /// <summary>
    /// Updates a native panel's frame with the ABI used for rectangle arguments
    /// </summary>
    /// <param name="target">The receiving NSPanel</param>
    /// <param name="selector">The setFrame:display: selector</param>
    /// <param name="frame">The frame in AppKit points</param>
    /// <param name="display">Whether to request immediate display</param>
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void SetFrame(nint target, nint selector, NativeRect frame, byte display);
}
