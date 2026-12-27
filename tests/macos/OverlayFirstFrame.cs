#:project ../../src/ClipboardPal.App/ClipboardPal.App.csproj
#:property AssemblyName=ClipboardPal.Tests
#:property PublishAot=false

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Embedding;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using ClipboardPal;
using ClipboardPal.Platform;

[assembly: SupportedOSPlatform("macos")]

/// <summary>Checks an embedded AppKit surface without ordering a window, taking focus or reading the screen.</summary>
internal static class OverlayFirstFrame
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const uint ReadOnlyLock = 1;

    /// <summary>Runs on the macOS main thread, independently of the headless test dispatcher.</summary>
    public static void Main()
    {
        AppBuilder.Configure<Application>()
            .UsePlatformDetect()
            .With(new MacOSPlatformOptions
            {
                DisableAvaloniaAppDelegate = true,
                DisableNativeMenus = true,
                DisableSetProcessName = true,
                ShowInDock = false
            })
            // The software backend publishes a bitmap through CALayer.contents, even without a GPU.
            .With(new AvaloniaNativePlatformOptions { RenderingMode = [AvaloniaNativeRenderingMode.Software] })
            .SetupWithoutStarting();
        Application.Current!.Styles.Add(new FluentTheme());

        var shade = new CaptureShade();
        using var panel = new MacOverlayPanel(shade, new Rect(0, 0, 480, 320), interactive: true);
        var root = (EmbeddableControlRoot)TopLevel.GetTopLevel(shade)!;
        var view = root.TryGetPlatformHandle()!.Handle;
        var window = Read(view, "window");
        if (window == 0 || IsPresented(window))
        {
            throw new InvalidOperationException("Expected a hidden native panel.");
        }

        // Reproduce a turn of the AppKit loop between preparing the host and finishing a slow capture.
        var library = NativeLibrary.Load(CoreFoundation);
        try
        {
            var mode = Marshal.ReadIntPtr(NativeLibrary.GetExport(library, "kCFRunLoopDefaultMode"));
            WaitForShade(mode, window, view, expectedAlpha: 0x45);
            shade.SetCrop(new Rect(100, 100, 120, 80));
            WaitForShade(mode, window, view, expectedAlpha: 0x70);
        }
        finally
        {
            NativeLibrary.Free(library);
        }

        if (shade.Bounds.Size != new Size(480, 320))
        {
            throw new InvalidOperationException("The shade does not cover the panel.");
        }
        Console.WriteLine("PASS hidden macOS selection frame and crop redraw");
    }

    /// <summary>Waits for the initial shade or the darker exterior of a crop on the same hidden panel.</summary>
    private static void WaitForShade(nint mode, nint window, nint view, byte expectedAlpha)
    {
        var timeout = Stopwatch.StartNew();
        do
        {
            Dispatcher.UIThread.RunJobs();
            CFRunLoopRunInMode(mode, 0.01, 0);
            if (IsPresented(window))
            {
                throw new InvalidOperationException("The panel was shown before the capture finished.");
            }
            var surface = Read(Read(view, "layer"), "contents");
            if (surface != 0 && ReadCornerAlpha(surface) == expectedAlpha)
            {
                return;
            }
        }
        while (timeout.Elapsed < TimeSpan.FromSeconds(3));
        throw new InvalidOperationException($"Missing native selection frame with exterior alpha {expectedAlpha}.");
    }

    /// <summary>Reads one BGRA pixel from the fixture's own software layer, outside the synthetic crop.</summary>
    private static byte ReadCornerAlpha(nint surface)
    {
        if (!IsKindOfClass(surface, sel_registerName("isKindOfClass:"), objc_getClass("IOSurface")) ||
            Read(surface, "bytesPerElement") != 4 || Read(surface, "allocationSize") < 4 ||
            SyncSurface(surface, sel_registerName("lockWithOptions:seed:"), ReadOnlyLock, 0) != 0)
        {
            throw new InvalidOperationException("Expected a readable four-byte IOSurface.");
        }
        try
        {
            var address = Read(surface, "baseAddress");
            return address != 0 ? Marshal.ReadByte(address, 3) : throw new InvalidOperationException("Missing pixel data.");
        }
        finally
        {
            SyncSurface(surface, sel_registerName("unlockWithOptions:seed:"), ReadOnlyLock, 0);
        }
    }

    /// <summary>Detects a panel that could interfere with the foreground application.</summary>
    private static bool IsPresented(nint window) =>
        ReadBool(window, sel_registerName("isVisible")) || ReadBool(window, sel_registerName("isKeyWindow"));

    /// <summary>Reads a pointer-sized property of the fixture's own native view or window.</summary>
    private static nint Read(nint target, string property) => objc_msgSend(target, sel_registerName(property));

    /// <summary>Interns the selector used to read a native property.</summary>
    [DllImport(ObjC)]
    private static extern nint sel_registerName(string name);

    /// <summary>Sends a no-argument message to a native object.</summary>
    [DllImport(ObjC)]
    private static extern nint objc_msgSend(nint target, nint selector);

    /// <summary>Reads an AppKit BOOL using its one-byte return type.</summary>
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool ReadBool(nint target, nint selector);

    /// <summary>Resolves the IOSurface class from the loaded graphics framework.</summary>
    [DllImport(ObjC)]
    private static extern nint objc_getClass(string name);

    /// <summary>Checks the contents type before sending surface-specific messages.</summary>
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool IsKindOfClass(nint target, nint selector, nint type);

    /// <summary>Locks or unlocks the synthetic surface for a CPU read.</summary>
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern int SyncSurface(nint surface, nint selector, uint options, nint seed);

    /// <summary>Services native render callbacks without launching an application event loop.</summary>
    [DllImport(CoreFoundation)]
    private static extern int CFRunLoopRunInMode(nint mode, double seconds, byte returnAfterSourceHandled);
}
