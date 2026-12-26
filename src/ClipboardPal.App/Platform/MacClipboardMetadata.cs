using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using ClipboardPal.Core.Models;

namespace ClipboardPal.Platform;

internal enum MacDeclaredClipboardSource
{
    Absent,
    Unknown,
    Resolved
}

/// <summary>
/// Carries the name variants used to display a macOS application and match its exclusions
/// </summary>
/// <param name="Name">The localized or display name</param>
/// <param name="BundleId">The app bundle identifier</param>
/// <param name="ExecutableName">The executable's file name</param>
/// <param name="BundleName">The bundle's configured name</param>
internal sealed record MacClipboardApp(string? Name, string? BundleId, string? ExecutableName, string? BundleName = null)
{
    /// <summary>
    /// Tests all known names for a match in the user's clipboard exclusions
    /// </summary>
    /// <param name="settings">The settings holding the exclusions</param>
    /// <returns>True when any identity matches</returns>
    public bool IsExcluded(AppSettings settings) =>
        settings.IsAppExcluded(Name) || settings.IsAppExcluded(BundleId) ||
        settings.IsAppExcluded(ExecutableName) || settings.IsAppExcluded(BundleName);

    public string? DisplayName => Name ?? BundleName ?? ExecutableName ?? BundleId;
}

/// <summary>
/// Represents pasteboard privacy and source metadata without reading the clip payload
/// </summary>
/// <param name="IsConcealed">Whether concealment was declared</param>
/// <param name="SourceKind">The state of the source declaration</param>
/// <param name="DeclaredApp">The resolved source app, if known</param>
internal readonly record struct MacClipboardMetadata(
    bool IsConcealed, MacDeclaredClipboardSource SourceKind = MacDeclaredClipboardSource.Absent,
    MacClipboardApp? DeclaredApp = null)
{
    /// <summary>
    /// Blocks concealed data and, with exclusions active, requires a copy after a verified foreground transition
    /// </summary>
    /// <param name="settings">The user's privacy settings</param>
    /// <param name="focus">The observed foreground transition</param>
    /// <param name="revision">The revision being captured</param>
    /// <param name="foreground">The identity of the observed foreground app</param>
    /// <returns>True when the metadata permits saving the clip</returns>
    public bool AllowsArchive(AppSettings settings, MacClipboardFocusSnapshot focus,
        long revision, MacClipboardApp? foreground)
    {
        if (IsConcealed)
            return false;
        if (settings.ExcludedProcessNames().Count == 0)
            return true;

        // A self-declared source adds a reason to block. It cannot grant an exception
        // to the foreground or the revision observed at activation.
        return focus.ProcessId > 0 && focus.BoundaryRevision != ClipboardRevision.Unknown &&
               revision > focus.BoundaryRevision && foreground?.DisplayName is not null &&
               !foreground.IsExcluded(settings) && SourceKind != MacDeclaredClipboardSource.Unknown &&
               (SourceKind == MacDeclaredClipboardSource.Absent || DeclaredApp?.IsExcluded(settings) == false);
    }

    /// <summary>
    /// Chooses the history label from the declared identity or the foreground owner when no declaration exists
    /// </summary>
    /// <param name="foreground">The identity of the observed foreground app</param>
    /// <returns>The display name, or null when the source cannot be resolved</returns>
    public string? DisplayName(MacClipboardApp? foreground) => SourceKind switch
    {
        MacDeclaredClipboardSource.Absent => foreground?.DisplayName,
        MacDeclaredClipboardSource.Resolved => DeclaredApp?.DisplayName,
        _ => null
    };
}

[SupportedOSPlatform("macos")]
internal static class MacClipboardMetadataReader
{
    private const string ObjCLib = "/usr/lib/libobjc.dylib";
    private const string SourceType = "org.nspasteboard.source";
    private const string ConcealedType = "org.nspasteboard.ConcealedType";
    private const string RemoteType = "com.apple.is-remote-clipboard";

    /// <summary>
    /// Resolves the Objective-C classes used to read pasteboard and bundle metadata
    /// </summary>
    /// <param name="name">The Objective-C runtime class name</param>
    /// <returns>The class handle, or zero when absent</returns>
    [DllImport(ObjCLib)] private static extern nint objc_getClass(string name);
    /// <summary>
    /// Interns a selector used to read AppKit metadata
    /// </summary>
    /// <param name="name">The Objective-C method name</param>
    /// <returns>The selector handle</returns>
    [DllImport(ObjCLib)] private static extern nint sel_registerName(string name);
    /// <summary>
    /// Reads an object property through a native no-argument message
    /// </summary>
    /// <param name="receiver">The receiving object or class</param>
    /// <param name="selector">The selector to invoke</param>
    /// <returns>The returned object handle</returns>
    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")] private static extern nint SendPtr(nint receiver, nint selector);
    /// <summary>
    /// Reads an object using one native object argument
    /// </summary>
    /// <param name="receiver">The receiving object or class</param>
    /// <param name="selector">The selector to invoke</param>
    /// <param name="value">The native argument</param>
    /// <returns>The returned object handle</returns>
    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")] private static extern nint SendPtr(nint receiver, nint selector, nint value);
    /// <summary>
    /// Looks up a running application through the process ID overload
    /// </summary>
    /// <param name="receiver">The NSRunningApplication class</param>
    /// <param name="selector">The lookup selector</param>
    /// <param name="value">The process ID</param>
    /// <returns>The running app handle, or zero if it no longer exists</returns>
    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")] private static extern nint SendPtr(nint receiver, nint selector, int value);
    /// <summary>
    /// Accesses an NSArray item using the native NSUInteger index
    /// </summary>
    /// <param name="receiver">The NSArray instance</param>
    /// <param name="selector">The objectAtIndex: selector</param>
    /// <param name="value">The zero-based item index</param>
    /// <returns>The item handle</returns>
    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")] private static extern nint SendPtr(nint receiver, nint selector, nuint value);
    /// <summary>
    /// Reads an Objective-C collection's count using a native unsigned return type
    /// </summary>
    /// <param name="receiver">The native collection</param>
    /// <param name="selector">The count selector</param>
    /// <returns>The item count</returns>
    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")] private static extern nuint SendCount(nint receiver, nint selector);
    /// <summary>
    /// Tests an Objective-C object with a native BOOL-returning method
    /// </summary>
    /// <param name="receiver">The receiving object</param>
    /// <param name="selector">The predicate selector</param>
    /// <param name="value">The native argument to test</param>
    /// <returns>The native Boolean result</returns>
    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")] private static extern byte SendBool(nint receiver, nint selector, nint value);
    /// <summary>
    /// Sends a zero-argument cleanup message to the autorelease pool
    /// </summary>
    /// <param name="receiver">The native pool</param>
    /// <param name="selector">The drain selector</param>
    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")] private static extern void SendVoid(nint receiver, nint selector);
    /// <summary>
    /// Creates an NSString through the UTF-8 native factory
    /// </summary>
    /// <param name="receiver">The NSString class</param>
    /// <param name="selector">The stringWithUTF8String: selector</param>
    /// <param name="value">The managed string to marshal</param>
    /// <returns>The returned NSString handle</returns>
    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static extern nint SendUtf8(nint receiver, nint selector, [MarshalAs(UnmanagedType.LPUTF8Str)] string value);

    private static readonly nint Pasteboard = objc_getClass("NSPasteboard");
    private static readonly nint General = sel_registerName("generalPasteboard");
    private static readonly nint PasteboardItems = sel_registerName("pasteboardItems");
    private static readonly nint Types = sel_registerName("types");
    private static readonly nint StringForType = sel_registerName("stringForType:");
    private static readonly nint ContainsObject = sel_registerName("containsObject:");
    private static readonly nint Count = sel_registerName("count");
    private static readonly nint ObjectAtIndex = sel_registerName("objectAtIndex:");
    private static readonly nint Workspace = objc_getClass("NSWorkspace");
    private static readonly nint SharedWorkspace = sel_registerName("sharedWorkspace");
    private static readonly nint Frontmost = sel_registerName("frontmostApplication");
    private static readonly nint RunningApplication = objc_getClass("NSRunningApplication");
    private static readonly nint ApplicationWithPid = sel_registerName("runningApplicationWithProcessIdentifier:");
    private static readonly nint LocalizedName = sel_registerName("localizedName");
    private static readonly nint BundleIdentifier = sel_registerName("bundleIdentifier");
    private static readonly nint ExecutableUrl = sel_registerName("executableURL");
    private static readonly nint UrlForBundle = sel_registerName("URLForApplicationWithBundleIdentifier:");
    private static readonly nint Bundle = objc_getClass("NSBundle");
    private static readonly nint BundleWithUrl = sel_registerName("bundleWithURL:");
    private static readonly nint InfoKey = sel_registerName("objectForInfoDictionaryKey:");
    private static readonly nint LastPathComponent = sel_registerName("lastPathComponent");
    private static readonly nint StringClass = objc_getClass("NSString");
    private static readonly nint StringFromUtf8 = sel_registerName("stringWithUTF8String:");
    private static readonly nint IsKindOfClass = sel_registerName("isKindOfClass:");
    private static readonly nint Utf8String = sel_registerName("UTF8String");
    private static readonly nint Pool = objc_getClass("NSAutoreleasePool");
    private static readonly nint New = sel_registerName("new");
    private static readonly nint Drain = sel_registerName("drain");

    /// <summary>
    /// Reads the board's concealment flag and reconciles source declarations across its items
    /// </summary>
    /// <param name="board">An optional pasteboard handle, or null for the general clipboard</param>
    /// <returns>The privacy flag and the source resolution state</returns>
    public static MacClipboardMetadata Read(nint? board = null)
    {
        var pool = SendPtr(Pool, New);
        try
        {
            var pasteboard = board ?? SendPtr(Pasteboard, General);
            if (pasteboard == 0)
                return new(false, MacDeclaredClipboardSource.Unknown);

            var sourceType = MakeString(SourceType);
            var concealedType = MakeString(ConcealedType);
            var remoteType = MakeString(RemoteType);
            var boardTypes = SendPtr(pasteboard, Types);
            if (HasType(boardTypes, concealedType))
                return new(true);

            var items = SendPtr(pasteboard, PasteboardItems);
            var count = SendCount(items, Count);
            string? bundleId = null;
            var marked = false;
            var unknown = HasType(boardTypes, remoteType);
            for (nuint index = 0; index < count; index++)
            {
                var item = SendPtr(items, ObjectAtIndex, index);
                var types = SendPtr(item, Types);
                if (HasType(types, concealedType))
                    return new(true);

                unknown |= HasType(types, remoteType);
                if (HasType(types, sourceType))
                    TakeDeclaration(item);
            }

            // The classic pasteboard API can expose a board-level representation.
            if (!marked && HasType(boardTypes, sourceType))
                TakeDeclaration(pasteboard);

            if (unknown)
                return new(false, MacDeclaredClipboardSource.Unknown);
            if (!marked)
                return new(false);
            if (bundleId is null || FindApp(bundleId) is not { } identity)
                return new(false, MacDeclaredClipboardSource.Unknown);
            return new(false, MacDeclaredClipboardSource.Resolved, identity);

            // Treat missing or conflicting bundle declarations as an unknown source
            void TakeDeclaration(nint container)
            {
                marked = true;
                var text = ReadString(SendPtr(container, StringForType, sourceType));
                if (!IsBundleIdentifier(text) || (bundleId is not null && bundleId != text))
                    unknown = true;
                else
                    bundleId = text;
            }
        }
        finally
        {
            SendVoid(pool, Drain);
        }
    }

    /// <summary>
    /// Reads a running app's names by known PID, or uses the live foreground app for an unspecified PID
    /// </summary>
    /// <param name="expectedPid">The process ID to resolve, or zero to resolve the current foreground app</param>
    /// <returns>The app identity, or null when no application is available</returns>
    public static MacClipboardApp? ReadForeground(int expectedPid)
    {
        var pool = SendPtr(Pool, New);
        try
        {
            var app = expectedPid > 0
                ? SendPtr(RunningApplication, ApplicationWithPid, expectedPid)
                : SendPtr(SendPtr(Workspace, SharedWorkspace), Frontmost);
            if (app == 0)
                return null;

            return new MacClipboardApp(
                ReadString(SendPtr(app, LocalizedName)),
                ReadString(SendPtr(app, BundleIdentifier)),
                ReadString(SendPtr(SendPtr(app, ExecutableUrl), LastPathComponent)));
        }
        finally
        {
            SendVoid(pool, Drain);
        }
    }

    /// <summary>
    /// Resolves a declared bundle identifier through NSWorkspace and reads the bundle's names
    /// </summary>
    /// <param name="bundleId">The identifier declared on the pasteboard</param>
    /// <returns>The bundle identity, or null when the bundle cannot be opened</returns>
    private static MacClipboardApp? FindApp(string bundleId)
    {
        var workspace = SendPtr(Workspace, SharedWorkspace);
        var url = SendPtr(workspace, UrlForBundle, MakeString(bundleId));
        var bundle = SendPtr(Bundle, BundleWithUrl, url);
        if (bundle == 0)
            return null;

        return new MacClipboardApp(
            ReadString(SendPtr(bundle, InfoKey, MakeString("CFBundleDisplayName"))),
            bundleId,
            ReadString(SendPtr(bundle, InfoKey, MakeString("CFBundleExecutable"))),
            ReadString(SendPtr(bundle, InfoKey, MakeString("CFBundleName"))));
    }

    /// <summary>
    /// Checks basic syntax before passing an untrusted source identifier to NSWorkspace
    /// </summary>
    /// <param name="value">The source declaration text</param>
    /// <returns>True when the text has the expected length and characters</returns>
    private static bool IsBundleIdentifier(string? value) =>
        value is { Length: > 0 and <= 255 } && value.Contains('.') &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.');

    /// <summary>
    /// Creates an autoreleased NSString for a pasteboard type or bundle key
    /// </summary>
    /// <param name="value">The string to marshal as UTF-8</param>
    /// <returns>The native string handle</returns>
    private static nint MakeString(string value) => SendUtf8(StringClass, StringFromUtf8, value);

    /// <summary>
    /// Copies a native string to managed memory only when the object is an NSString
    /// </summary>
    /// <param name="value">The Objective-C value to inspect</param>
    /// <returns>The copied string, or null when it is unavailable</returns>
    private static string? ReadString(nint value) => SendBool(value, IsKindOfClass, StringClass) != 0
        ? Marshal.PtrToStringUTF8(SendPtr(value, Utf8String))
        : null;

    /// <summary>
    /// Tests whether a pasteboard type list contains a specific marker
    /// </summary>
    /// <param name="types">The native array of types</param>
    /// <param name="type">The native string identifier</param>
    /// <returns>True when the marker is present</returns>
    private static bool HasType(nint types, nint type) => SendBool(types, ContainsObject, type) != 0;
}
