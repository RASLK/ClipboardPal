using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using ClipboardPal.Core.Models;
using ClipboardPal.Platform;

namespace ClipboardPal.Tests;

public sealed class MacClipboardSourceTests
{
    private static readonly MacClipboardApp Private = new("Private app", "com.example.private", "PrivateExec");
    private static readonly MacClipboardApp Ordinary = new("Ordinary app", "com.example.ordinary", "OrdinaryExec");

    /// <summary>
    /// Checks that focus changes do not relabel an existing revision and that the next revision is eligible for the new source
    /// </summary>
    [Fact]
    public void FocusSwitchDoesNotRelabelCurrentClipboardRevisionButAllowsNextCopy()
    {
        var settings = new AppSettings { ExcludedApps = "PrivateExec" };
        var unmarked = new MacClipboardMetadata(false);
        var oldFocus = new MacClipboardFocusSnapshot(ProcessId: 12, Generation: 1, BoundaryRevision: 4);
        const long privateCopy = 5;
        Assert.False(unmarked.AllowsArchive(settings, oldFocus, privateCopy, Private));

        var newFocus = new MacClipboardFocusSnapshot(ProcessId: 13, Generation: 2, BoundaryRevision: privateCopy);
        Assert.False(unmarked.AllowsArchive(settings, newFocus, privateCopy, Ordinary));
        Assert.True(unmarked.AllowsArchive(settings, newFocus, revision: 6, Ordinary));
    }

    /// <summary>
    /// Checks that a declared app can reject capture without making excluded or unverified foreground context eligible
    /// </summary>
    [Fact]
    public void DeclaredSourceCanBlockButCannotOverrideAnExcludedOrUnverifiedForeground()
    {
        var settings = new AppSettings { ExcludedApps = "PrivateExec" };
        var focus = new MacClipboardFocusSnapshot(ProcessId: 13, Generation: 2, BoundaryRevision: 5);
        var declaredOrdinary = new MacClipboardMetadata(false, MacDeclaredClipboardSource.Resolved, Ordinary);
        var declaredPrivate = new MacClipboardMetadata(false, MacDeclaredClipboardSource.Resolved, Private);

        Assert.False(declaredOrdinary.AllowsArchive(settings, focus, revision: 6, Private));
        Assert.False(declaredOrdinary.AllowsArchive(settings, focus with { ProcessId = 0 }, revision: 6, Ordinary));
        Assert.False(declaredPrivate.AllowsArchive(settings, focus, revision: 6, Ordinary));
        Assert.True(declaredOrdinary.AllowsArchive(settings, focus, revision: 6, Ordinary));
    }

    /// <summary>
    /// Checks that unknown sources are filtered when exclusions are active and that concealed contents are always blocked
    /// </summary>
    [Fact]
    public void ExplicitUnknownAndConcealedSourcesHaveDistinctPrivacyRules()
    {
        var restricted = new AppSettings { ExcludedApps = "PrivateExec" };
        var unrestricted = new AppSettings();
        var focus = new MacClipboardFocusSnapshot(ProcessId: 13, Generation: 2, BoundaryRevision: 5);
        var explicitlyUnknown = new MacClipboardMetadata(false, MacDeclaredClipboardSource.Unknown);
        var concealed = new MacClipboardMetadata(true);

        Assert.False(explicitlyUnknown.AllowsArchive(restricted, focus, revision: 6, Ordinary));
        Assert.True(explicitlyUnknown.AllowsArchive(unrestricted, focus, revision: 6, Ordinary));
        Assert.Null(explicitlyUnknown.DisplayName(Ordinary));
        Assert.False(concealed.AllowsArchive(restricted, focus, revision: 6, Ordinary));
        Assert.False(concealed.AllowsArchive(unrestricted, focus, revision: 6, Ordinary));
        Assert.False(concealed.AllowsArchive(unrestricted, default, revision: 6, foreground: null));
    }

    /// <summary>
    /// Uses a uniquely named native pasteboard to distinguish absent, empty, declared, and concealed source markers
    /// </summary>
    [MacFact]
    [SupportedOSPlatform("macos")]
    public void PrivateNativePasteboardDistinguishesMissingEmptyDeclaredAndConcealedMarkers()
    {
        var appKit = NativeLibrary.Load("/System/Library/Frameworks/AppKit.framework/AppKit");
        var pool = Send(ObjcClass("NSAutoreleasePool"), Selector("new"));
        var board = Send(ObjcClass("NSPasteboard"), Selector("pasteboardWithUniqueName"));
        try
        {
            Assert.NotEqual(0, board);
            MacPasteboard.ReplaceData(board, Encoding.UTF8.GetBytes("synthetic"), "public.utf8-plain-text");
            Assert.Equal(MacDeclaredClipboardSource.Absent, MacClipboardMetadataReader.Read(board).SourceKind);

            MacPasteboard.ReplaceData(board, [], "org.nspasteboard.source");
            Assert.Equal(MacDeclaredClipboardSource.Unknown, MacClipboardMetadataReader.Read(board).SourceKind);

            MacPasteboard.ReplaceData(board, Encoding.UTF8.GetBytes("com.apple.finder"), "org.nspasteboard.source");
            var declared = MacClipboardMetadataReader.Read(board);
            Assert.Equal(MacDeclaredClipboardSource.Resolved, declared.SourceKind);
            Assert.Equal("com.apple.finder", declared.DeclaredApp?.BundleId);

            MacPasteboard.ReplaceData(board, [], "org.nspasteboard.ConcealedType");
            Assert.True(MacClipboardMetadataReader.Read(board).IsConcealed);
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
        /// Skips the private pasteboard fixture on platforms without AppKit
        /// </summary>
        public MacFactAttribute()
        {
            if (!OperatingSystem.IsMacOS())
                Skip = "Requires the macOS pasteboard server.";
        }
    }

    private const string ObjC = "/usr/lib/libobjc.dylib";

    /// <summary>
    /// Resolves native classes used to create the private pasteboard
    /// </summary>
    /// <param name="name">Objective-C runtime class name</param>
    [DllImport(ObjC, EntryPoint = "objc_getClass")]
    private static extern nint ObjcClass(string name);

    /// <summary>
    /// Registers the selector for a native pasteboard or pool operation
    /// </summary>
    /// <param name="name">Objective-C method name</param>
    [DllImport(ObjC, EntryPoint = "sel_registerName")]
    private static extern nint Selector(string name);

    /// <summary>
    /// Invokes a native zero-argument message and returns the raw native word
    /// </summary>
    /// <param name="receiver">Native Objective-C object or class</param>
    /// <param name="selector">Registered method selector</param>
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern nint Send(nint receiver, nint selector);
}
