using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using ClipboardPal.Platform;

namespace ClipboardPal.Tests;

public sealed class FeedbackMacPasteboardTests
{
    /// <summary>
    /// Writes synthetic PNG bytes to a uniquely named native pasteboard and verifies the revision and eager byte readback
    /// </summary>
    [MacFact]
    [SupportedOSPlatform("macos")]
    public void EagerImageCanBeReadFromTheNativePasteboardWithoutTheSenderBitmap()
    {
        var png = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAACklEQVR42mMAAQAABQABoIJXOQAAAABJRU5ErkJggg==");
        var appKit = NativeLibrary.Load("/System/Library/Frameworks/AppKit.framework/AppKit");
        var pool = Send(ObjcClass("NSAutoreleasePool"), Selector("new"));
        var board = Send(ObjcClass("NSPasteboard"), Selector("pasteboardWithUniqueName"));
        try
        {
            Assert.NotEqual(0, board);
            var before = Send(board, Selector("changeCount"));
            var revision = MacPasteboard.ReplaceData(board, png, "public.png");
            Assert.NotEqual((long)before, revision);
            Assert.Equal(revision, (long)Send(board, Selector("changeCount")));

            var type = SendUtf8(ObjcClass("NSString"), Selector("stringWithUTF8String:"), "public.png");
            var data = Send(board, Selector("dataForType:"), type);
            var size = Send(data, Selector("length"));
            Assert.Equal(png.Length, (int)size);
            var contents = new byte[png.Length];
            Marshal.Copy(Send(data, Selector("bytes")), contents, 0, contents.Length);
            Assert.Equal(png, contents);
        }
        finally
        {
            Send(board, Selector("releaseGlobally"));
            Send(pool, Selector("drain"));
            NativeLibrary.Free(appKit);
        }
    }

    private sealed class MacFactAttribute : FactAttribute
    {
        /// <summary>
        /// Skips the AppKit pasteboard fixture outside macOS
        /// </summary>
        public MacFactAttribute()
        {
            if (!OperatingSystem.IsMacOS())
            {
                Skip = "Requires the macOS pasteboard server.";
            }
        }
    }

    private const string Objc = "/usr/lib/libobjc.dylib";

    /// <summary>
    /// Resolves an Objective-C class for native pasteboard fixture setup
    /// </summary>
    /// <param name="name">Objective-C runtime class name</param>
    [DllImport(Objc, EntryPoint = "objc_getClass")]
    private static extern nint ObjcClass(string name);

    /// <summary>
    /// Registers the selector used by a native fixture message
    /// </summary>
    /// <param name="name">Objective-C method name including argument colons</param>
    [DllImport(Objc, EntryPoint = "sel_registerName")]
    private static extern nint Selector(string name);

    /// <summary>
    /// Sends a zero-argument message and returns the raw native word
    /// </summary>
    /// <param name="receiver">Native Objective-C object or class</param>
    /// <param name="selector">Registered method selector</param>
    [DllImport(Objc, EntryPoint = "objc_msgSend")]
    private static extern nint Send(nint receiver, nint selector);

    /// <summary>
    /// Sends a message with one native object or pointer argument
    /// </summary>
    /// <param name="receiver">Native Objective-C receiver</param>
    /// <param name="selector">Registered method selector</param>
    /// <param name="argument">Raw native argument</param>
    [DllImport(Objc, EntryPoint = "objc_msgSend")]
    private static extern nint Send(nint receiver, nint selector, nint argument);

    /// <summary>
    /// Sends a message with one UTF-8 C string argument
    /// </summary>
    /// <param name="receiver">Native Objective-C receiver</param>
    /// <param name="selector">Registered method selector</param>
    /// <param name="argument">Managed string marshaled as null-terminated UTF-8</param>
    [DllImport(Objc, EntryPoint = "objc_msgSend")]
    private static extern nint SendUtf8(nint receiver, nint selector, [MarshalAs(UnmanagedType.LPUTF8Str)] string argument);
}
