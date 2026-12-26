using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace ClipboardPal.Platform;

/// <summary>
/// The OS's own "has the clipboard changed" counter.
///
/// Reading clipboard contents is not free: it marshals the data across process boundaries, and on
/// macOS it asks the owning application to materialise a promised representation — which for a
/// large screenshot means the source app re-encodes megabytes of PNG. Doing that twice a second
/// forever, only to hash the result and find it unchanged, is most of what this app used to cost
/// while idle. Both platforms expose a monotonically increasing counter that answers the same
/// question for the price of one syscall, so content is now read only when it has actually moved.
/// </summary>
internal static class ClipboardRevision
{
    /// <summary>Value meaning "not known yet", so the first tick always reads.</summary>
    public const long Unknown = -1;

    public static bool IsSupported => OperatingSystem.IsMacOS() || OperatingSystem.IsWindows();

    /// <summary>
    /// Checks a captured revision when the platform supplied one
    /// </summary>
    /// <param name="expected">The revision before the read, or Unknown</param>
    /// <returns>True when no revision check is available or the revision still matches</returns>
    public static bool IsCurrent(long expected) => expected == Unknown || Current() == expected;

    /// <summary>Current counter, or <see cref="Unknown"/> when it cannot be read — callers then
    /// fall back to reading the clipboard as before.</summary>
    public static long Current()
    {
        try
        {
            if (OperatingSystem.IsMacOS())
                return MacPasteboard.ChangeCount();
            if (OperatingSystem.IsWindows())
                return WindowsClipboard.SequenceNumber();
        }
        catch
        {
            // Fall through: an unavailable counter must not stop the watcher working.
        }

        return Unknown;
    }
}

[SupportedOSPlatform("macos")]
internal static class MacPasteboard
{
    private const string ObjCLib = "/usr/lib/libobjc.dylib";

    /// <summary>
    /// Looks up an Objective-C class used to build or publish pasteboard items
    /// </summary>
    /// <param name="name">The Objective-C runtime class name</param>
    /// <returns>The class handle, or zero when absent</returns>
    [DllImport(ObjCLib)]
    private static extern nint objc_getClass(string name);

    /// <summary>
    /// Resolves an Objective-C method name to a runtime selector
    /// </summary>
    /// <param name="name">The method name including argument colons</param>
    /// <returns>The selector handle</returns>
    [DllImport(ObjCLib)]
    private static extern nint sel_registerName(string name);

    /// <summary>
    /// Sends a zero-argument message returning a pointer-sized value
    /// </summary>
    /// <param name="receiver">The receiving object or class</param>
    /// <param name="selector">The selector to invoke</param>
    /// <returns>The native return value</returns>
    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static extern nint SendPtr(nint receiver, nint selector);

    /// <summary>
    /// Sends a one-argument message returning an object pointer
    /// </summary>
    /// <param name="receiver">The receiving object or class</param>
    /// <param name="selector">The selector to invoke</param>
    /// <param name="value">The native object argument</param>
    /// <returns>The returned object handle</returns>
    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static extern nint SendPtr(nint receiver, nint selector, nint value);

    /// <summary>
    /// Creates NSData from a managed byte buffer via the native factory
    /// </summary>
    /// <param name="receiver">The NSData class</param>
    /// <param name="selector">The dataWithBytes:length: selector</param>
    /// <param name="bytes">The buffer to copy</param>
    /// <param name="length">The byte count passed to NSData</param>
    /// <returns>The returned NSData handle</returns>
    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static extern nint SendData(nint receiver, nint selector, byte[] bytes, nuint length);

    /// <summary>
    /// Creates an NSString from marshaled UTF-8 bytes
    /// </summary>
    /// <param name="receiver">The NSString class</param>
    /// <param name="selector">The stringWithUTF8String: selector</param>
    /// <param name="value">The managed string to marshal</param>
    /// <returns>The returned NSString handle</returns>
    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static extern nint SendUtf8(nint receiver, nint selector, [MarshalAs(UnmanagedType.LPUTF8Str)] string value);

    /// <summary>
    /// Sends a one-object message whose result is a native BOOL
    /// </summary>
    /// <param name="receiver">The receiving object</param>
    /// <param name="selector">The selector to invoke</param>
    /// <param name="value">The native object argument</param>
    /// <returns>The native Boolean result</returns>
    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static extern byte SendBool(nint receiver, nint selector, nint value);

    /// <summary>
    /// Sets an item's representation using the native two-object BOOL signature
    /// </summary>
    /// <param name="receiver">The pasteboard item</param>
    /// <param name="selector">The setData:forType: selector</param>
    /// <param name="first">The NSData representation</param>
    /// <param name="second">The NSString type identifier</param>
    /// <returns>The native Boolean result</returns>
    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static extern byte SendBool(nint receiver, nint selector, nint first, nint second);

    /// <summary>
    /// Sends a zero-argument message for native cleanup
    /// </summary>
    /// <param name="receiver">The object or pool to clean up</param>
    /// <param name="selector">The release or drain selector</param>
    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static extern void SendVoid(nint receiver, nint selector);

    // Selectors and the class handle never change; resolving them once keeps the poll tick down
    // to two objc_msgSend calls with no string marshalling.
    private static readonly nint PasteboardClass = objc_getClass("NSPasteboard");
    private static readonly nint GeneralPasteboardSel = sel_registerName("generalPasteboard");
    private static readonly nint ChangeCountSel = sel_registerName("changeCount");
    private static readonly nint ItemClass = objc_getClass("NSPasteboardItem");
    private static readonly nint NewSel = sel_registerName("new");
    private static readonly nint ReleaseSel = sel_registerName("release");
    private static readonly nint StringClass = objc_getClass("NSString");
    private static readonly nint StringWithUtf8Sel = sel_registerName("stringWithUTF8String:");
    private static readonly nint DataClass = objc_getClass("NSData");
    private static readonly nint DataWithBytesSel = sel_registerName("dataWithBytes:length:");
    private static readonly nint SetDataSel = sel_registerName("setData:forType:");
    private static readonly nint ArrayClass = objc_getClass("NSArray");
    private static readonly nint ArrayWithObjectSel = sel_registerName("arrayWithObject:");
    private static readonly nint ClearContentsSel = sel_registerName("clearContents");
    private static readonly nint WriteObjectsSel = sel_registerName("writeObjects:");
    private static readonly nint PoolClass = objc_getClass("NSAutoreleasePool");
    private static readonly nint DrainSel = sel_registerName("drain");

    /// <summary>
    /// Reads NSPasteboard's change counter without requesting clipboard contents
    /// </summary>
    /// <returns>The current change counter, or Unknown when the board is unavailable</returns>
    public static long ChangeCount()
    {
        if (PasteboardClass == 0)
            return ClipboardRevision.Unknown;

        var pasteboard = SendPtr(PasteboardClass, GeneralPasteboardSel);
        return pasteboard == 0 ? ClipboardRevision.Unknown : SendPtr(pasteboard, ChangeCountSel);
    }

    /// <summary>
    /// Replaces the general pasteboard with eager PNG data
    /// </summary>
    /// <param name="bytes">The encoded PNG payload</param>
    /// <returns>The revision created by the write</returns>
    public static long SetPng(byte[] bytes) =>
        ReplaceData(SendPtr(PasteboardClass, GeneralPasteboardSel), bytes, "public.png");

    /// <summary>
    /// Replaces the general pasteboard with a UTF-8 plain-text representation
    /// </summary>
    /// <param name="text">The text to encode and publish</param>
    /// <returns>The revision created by the write</returns>
    public static long SetText(string text) =>
        ReplaceData(SendPtr(PasteboardClass, GeneralPasteboardSel), Encoding.UTF8.GetBytes(text), "public.utf8-plain-text");

    /// <summary>
    /// Publishes an eager representation so the pasteboard can serve it without a callback into
    /// ClipboardPal. Returns the revision created by this write, never a later app's revision.
    /// </summary>
    /// <param name="pasteboard">The native pasteboard handle</param>
    /// <param name="bytes">The representation to copy into NSData</param>
    /// <param name="type">The native representation type identifier</param>
    internal static long ReplaceData(nint pasteboard, byte[] bytes, string type)
    {
        if (pasteboard == 0)
        {
            throw new InvalidOperationException("The macOS pasteboard is unavailable.");
        }

        var pool = SendPtr(PoolClass, NewSel);
        var item = SendPtr(ItemClass, NewSel);
        try
        {
            var data = SendData(DataClass, DataWithBytesSel, bytes, (nuint)bytes.Length);
            var format = SendUtf8(StringClass, StringWithUtf8Sel, type);
            if (item == 0 || data == 0 || format == 0 || SendBool(item, SetDataSel, data, format) == 0)
            {
                throw new InvalidOperationException("The macOS pasteboard representation could not be created.");
            }

            var items = SendPtr(ArrayClass, ArrayWithObjectSel, item);
            var revision = SendPtr(pasteboard, ClearContentsSel);
            if (SendPtr(pasteboard, ChangeCountSel) != revision ||
                SendBool(pasteboard, WriteObjectsSel, items) == 0 ||
                SendPtr(pasteboard, ChangeCountSel) != revision)
            {
                throw new InvalidOperationException("The macOS pasteboard write did not complete.");
            }

            return revision;
        }
        finally
        {
            SendVoid(item, ReleaseSel);
            SendVoid(pool, DrainSel);
        }
    }
}

[SupportedOSPlatform("windows")]
file static class WindowsClipboard
{
    /// <summary>
    /// Queries the Win32 clipboard sequence counter
    /// </summary>
    /// <returns>The sequence number, or zero when unavailable</returns>
    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();

    /// <summary>
    /// Normalizes the Win32 zero result to the common Unknown sentinel
    /// </summary>
    /// <returns>The current sequence number or Unknown</returns>
    public static long SequenceNumber()
    {
        var sequence = GetClipboardSequenceNumber();
        return sequence == 0 ? ClipboardRevision.Unknown : sequence;
    }
}
