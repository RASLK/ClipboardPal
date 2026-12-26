using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia.Input;

namespace ClipboardPal.Platform;

internal static class X11ClipboardPublication
{
    private static readonly DataFormat<byte[]> PngFormat = DataFormat.CreateBytesPlatformFormat("image/png");

    /// <summary>
    /// Publishes existing PNG bytes and verifies that Avalonia still owns their transfer
    /// </summary>
    /// <param name="png">The encoded PNG payload</param>
    /// <param name="setData">The callback that publishes the transfer</param>
    /// <param name="getOwnedData">The reader for Avalonia's in-process clipboard data</param>
    /// <returns>The transfer that owns the X11 selection</returns>
    internal static async Task<IAsyncDataTransfer> PublishPngAsync(byte[] png,
        Func<IAsyncDataTransfer, Task> setData, Func<Task<IAsyncDataTransfer?>> getOwnedData)
    {
        // Avalonia 11.3 supplies the same X11 image/png target for a bitmap, but encodes the
        // bitmap in SelectionRequest. Serving the existing bytes keeps that work off the UI thread.
        var transfer = new DataTransfer();
        transfer.Add(DataTransferItem.Create(PngFormat, png));
        await PublishAsync(transfer, setData, getOwnedData).ConfigureAwait(true);
        return transfer;
    }

    /// <summary>
    /// Publishes text and can return after ownership is confirmed while the clipboard manager persists the selection separately
    /// </summary>
    /// <param name="text">The text to publish</param>
    /// <param name="setData">The callback that starts the clipboard write</param>
    /// <param name="getOwnedData">The reader for Avalonia's in-process clipboard data</param>
    /// <param name="cancellationToken">Cancellation checked before changing the clipboard</param>
    internal static async Task<IAsyncDataTransfer> PublishTextAsync(string text,
        Func<IAsyncDataTransfer, Task> setData, Func<Task<IAsyncDataTransfer?>> getOwnedData,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var transfer = new DataTransfer();
        transfer.Add(DataTransferItem.Create(DataFormat.Text, text));
        await PublishAsync(transfer, setData, getOwnedData).ConfigureAwait(true);
        return transfer;
    }

    /// <summary>Verifies the requested X11 selection independently of optional manager persistence.</summary>
    private static async Task PublishAsync(IAsyncDataTransfer transfer, Func<IAsyncDataTransfer, Task> setData,
        Func<Task<IAsyncDataTransfer?>> getOwnedData)
    {
        var save = setData(transfer);
        if (save.IsCompleted)
        {
            await save.ConfigureAwait(true);
        }
        else
        {
            // Avalonia takes ownership before waiting for the optional SAVE_TARGETS reply.
            _ = ObserveManagerSaveAsync(save);
        }
        // A completed task without a clipboard manager still needs a selection ownership check.
        if (!ReferenceEquals(await getOwnedData().ConfigureAwait(true), transfer))
        {
            throw new InvalidOperationException("The X11 clipboard did not accept the selection.");
        }
    }

    /// <summary>
    /// Observes clipboard manager persistence failures after an accepted write
    /// </summary>
    /// <param name="save">The save task started by the clipboard backend</param>
    private static async Task ObserveManagerSaveAsync(Task save)
    {
        try
        {
            await save.ConfigureAwait(false);
        }
        catch (Exception)
        {
            // A later failure to persist the selection does not invalidate its publication.
        }
    }
}

/// <summary>Uses the X server's selection owner and its local client PID, independent of input focus.</summary>
[SupportedOSPlatform("linux")]
internal sealed class X11ClipboardSource : IDisposable
{
    private const string Xlib = "libX11.so.6";
    private const string Xfixes = "libXfixes.so.3";
    private const string Xres = "libXRes.so.1";
    private const nuint SelectionEvents = 7; // SetSelectionOwner, SelectionWindowDestroy, SelectionClientClose
    private const uint LocalClientPid = 1 << 1;

    private nint _display;
    private readonly nuint _clipboard;
    private readonly nuint _manager;
    private readonly int _selectionEvent;
    private readonly bool _identifyOwner;
    private long _generation;
    private ClipboardSource _cached = new(ClipboardRevision.Unknown);

    /// <summary>
    /// Owns an X11 connection subscribed to clipboard changes and optionally capable of checking the source PID
    /// </summary>
    /// <param name="display">The open X11 display</param>
    /// <param name="clipboard">The CLIPBOARD atom</param>
    /// <param name="manager">The CLIPBOARD_MANAGER atom when available</param>
    /// <param name="selectionEvent">The XFixes selection notification event type</param>
    /// <param name="identifyOwner">Whether owner identification is enabled</param>
    private X11ClipboardSource(nint display, nuint clipboard, nuint manager, int selectionEvent, bool identifyOwner)
    {
        _display = display;
        _clipboard = clipboard;
        _manager = manager;
        _selectionEvent = selectionEvent;
        _identifyOwner = identifyOwner;
    }

    /// <summary>
    /// Subscribes to selection changes on a local X display and enables PID lookup only when native X11 and XRes support it
    /// </summary>
    /// <returns>An owned selection observer, or null when XFixes or the local display is unavailable</returns>
    public static X11ClipboardSource? Open()
    {
        var displayName = Environment.GetEnvironmentVariable("DISPLAY");
        if (displayName is null ||
            (!displayName.StartsWith(':') && !displayName.StartsWith("unix:", StringComparison.Ordinal)))
            return null;

        var display = (nint)0;
        try
        {
            display = XOpenDisplay(0);
            if (display == 0 || XFixesQueryExtension(display, out var selectionEvent, out _) == 0 ||
                XFixesQueryVersion(display, out var fixesMajor, out _) == 0 || fixesMajor < 1)
                return null;

            var clipboard = XInternAtom(display, "CLIPBOARD", onlyIfExists: 0);
            // XWayland can report selection revisions, but its proxy does not identify a
            // native Wayland clipboard owner for the application exclusion rules.
            var identifyOwner = X11Paste.IsSession && SupportsOwnerProcess(display);
            var manager = identifyOwner ? XInternAtom(display, "CLIPBOARD_MANAGER", onlyIfExists: 0) : 0;
            XFixesSelectSelectionInput(display, XDefaultRootWindow(display), clipboard, SelectionEvents);
            var source = new X11ClipboardSource(display, clipboard, manager, selectionEvent, identifyOwner);
            display = 0;
            return source;
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
        finally
        {
            if (display != 0)
                XCloseDisplay(display);
        }
    }

    /// <summary>
    /// Checks for XRes 1.2 or newer before requesting local client identifiers
    /// </summary>
    /// <param name="display">The open X11 display</param>
    /// <returns>True when local client PID queries are supported</returns>
    private static bool SupportsOwnerProcess(nint display)
    {
        try
        {
            return XResQueryExtension(display, out _, out _) != 0 &&
                   XResQueryVersion(display, out var major, out var minor) != 0 &&
                   (major >= 2 || (major == 1 && minor >= 2));
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    /// <summary>
    /// Returns the owner for a stable selection generation and treats clipboard manager content as unverified
    /// </summary>
    /// <returns>The source and generation, or an unknown revision if ownership changes while reading</returns>
    public ClipboardSource Capture()
    {
        if (_display == 0)
            return new(ClipboardRevision.Unknown);

        ReadSelectionChanges();
        var generation = _generation;
        if (_cached.Revision == generation)
            return _cached;
        if (!_identifyOwner)
            return _cached = new ClipboardSource(generation);

        var owner = XGetSelectionOwner(_display, _clipboard);
        var pid = GetLocalPid(owner);
        var manager = XGetSelectionOwner(_display, _manager);
        if (pid != 0 && manager != 0 && (owner == manager || pid == GetLocalPid(manager)))
            pid = 0; // A clipboard manager may be serving content copied by another application.

        ReadSelectionChanges();
        if (generation != _generation)
            return new(ClipboardRevision.Unknown);

        _cached = new ClipboardSource(generation, (nint)owner, pid);
        return _cached;
    }

    /// <summary>Checks selection changes for one pending paste without resolving any process information.</summary>
    public long ReadGeneration()
    {
        if (_display == 0)
        {
            return ClipboardRevision.Unknown;
        }
        ReadSelectionChanges();
        return _generation;
    }

    /// <summary>
    /// Synchronizes with the X server and advances the revision for each queued selection event
    /// </summary>
    private void ReadSelectionChanges()
    {
        XSync(_display, discard: 0);
        while (XCheckTypedEvent(_display, _selectionEvent, out _) != 0)
            _generation++;
    }

    /// <summary>
    /// Uses XRes to resolve a local selection owner to a PID and frees the native result array
    /// </summary>
    /// <param name="owner">The selection owner window ID</param>
    /// <returns>The local PID, or zero when it cannot be verified</returns>
    private uint GetLocalPid(nuint owner)
    {
        if (owner == 0)
            return 0;

        var spec = new ClientIdSpec { Client = owner, Mask = LocalClientPid };
        var status = XResQueryClientIds(_display, 1, ref spec, out var count, out var ids);
        try
        {
            if (status != 0 || count != 1 || ids == 0)
                return 0;
            var pid = XResGetClientPid(ids);
            return pid > 0 ? (uint)pid : 0;
        }
        finally
        {
            if (ids != 0)
                XResClientIdsDestroy(count, ids);
        }
    }

    /// <summary>
    /// Closes the selection observer's display connection once
    /// </summary>
    public void Dispose()
    {
        var display = _display;
        _display = 0;
        if (display != 0)
            XCloseDisplay(display);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ClientIdSpec
    {
        public nuint Client;
        public uint Mask;
    }

    // XEvent is an Xlib union padded to 24 C longs (192 bytes on Linux x64 and arm64).
    [StructLayout(LayoutKind.Explicit, Size = 192)]
    private struct XEvent
    {
        [FieldOffset(0)] public int Type;
    }

    /// <summary>
    /// Opens the X11 connection used to observe clipboard selections
    /// </summary>
    /// <param name="name">An optional display name pointer, zero for the environment default</param>
    /// <returns>The connection handle or zero</returns>
    [DllImport(Xlib)] private static extern nint XOpenDisplay(nint name);
    /// <summary>
    /// Closes the display and releases the subscription associated with it
    /// </summary>
    /// <param name="display">The open display connection</param>
    [DllImport(Xlib)] private static extern int XCloseDisplay(nint display);
    /// <summary>
    /// Finds the root window on which selection events are subscribed
    /// </summary>
    /// <param name="display">The open display connection</param>
    /// <returns>The default root window ID</returns>
    [DllImport(Xlib)] private static extern nuint XDefaultRootWindow(nint display);
    /// <summary>
    /// Resolves or creates a named X11 selection atom
    /// </summary>
    /// <param name="display">The open display connection</param>
    /// <param name="name">The selection atom name</param>
    /// <param name="onlyIfExists">Nonzero to look up an existing atom only</param>
    /// <returns>The atom ID or zero</returns>
    [DllImport(Xlib, CharSet = CharSet.Ansi)] private static extern nuint XInternAtom(nint display, string name, int onlyIfExists);
    /// <summary>
    /// Reads the current owner window of an X11 selection
    /// </summary>
    /// <param name="display">The open display connection</param>
    /// <param name="selection">The CLIPBOARD or CLIPBOARD_MANAGER atom</param>
    /// <returns>The owner window ID or zero</returns>
    [DllImport(Xlib)] private static extern nuint XGetSelectionOwner(nint display, nuint selection);
    /// <summary>
    /// Flushes requests and waits for the server so selection events can be drained
    /// </summary>
    /// <param name="display">The open display connection</param>
    /// <param name="discard">Nonzero to discard pending events</param>
    [DllImport(Xlib)] private static extern int XSync(nint display, int discard);
    /// <summary>
    /// Removes one queued X11 event of the requested type
    /// </summary>
    /// <param name="display">The open display connection</param>
    /// <param name="type">The XFixes selection notification event type</param>
    /// <param name="selectionEvent">Receives the native event</param>
    /// <returns>Nonzero when a matching event was removed</returns>
    [DllImport(Xlib)] private static extern int XCheckTypedEvent(nint display, int type, out XEvent selectionEvent);

    /// <summary>
    /// Checks for XFixes and retrieves the extension's event base
    /// </summary>
    /// <param name="display">The open display connection</param>
    /// <param name="eventBase">Receives the extension event base</param>
    /// <param name="errorBase">Receives the extension error base</param>
    /// <returns>Nonzero when the extension is present</returns>
    [DllImport(Xfixes)] private static extern int XFixesQueryExtension(nint display, out int eventBase, out int errorBase);
    /// <summary>
    /// Reads XFixes version information before subscribing to selection changes
    /// </summary>
    /// <param name="display">The open display connection</param>
    /// <param name="major">Receives the major version</param>
    /// <param name="minor">Receives the minor version</param>
    /// <returns>Nonzero when the version query succeeds</returns>
    [DllImport(Xfixes)] private static extern int XFixesQueryVersion(nint display, out int major, out int minor);
    /// <summary>
    /// Subscribes a window on this connection to owner changes for a selection
    /// </summary>
    /// <param name="display">The open display connection</param>
    /// <param name="window">The root window subscribed to events</param>
    /// <param name="selection">The CLIPBOARD atom</param>
    /// <param name="events">The owner-change, destroy, and close event mask</param>
    [DllImport(Xfixes)] private static extern void XFixesSelectSelectionInput(nint display, nuint window, nuint selection, nuint events);

    /// <summary>
    /// Checks whether XRes is exposed by this X server
    /// </summary>
    /// <param name="display">The open display connection</param>
    /// <param name="eventBase">Receives the extension event base</param>
    /// <param name="errorBase">Receives the extension error base</param>
    /// <returns>Nonzero when XRes is present</returns>
    [DllImport(Xres)] private static extern int XResQueryExtension(nint display, out int eventBase, out int errorBase);
    /// <summary>
    /// Reads the XRes protocol version to check support for client ID queries
    /// </summary>
    /// <param name="display">The open display connection</param>
    /// <param name="major">Receives the major version</param>
    /// <param name="minor">Receives the minor version</param>
    /// <returns>Nonzero when the version query succeeds</returns>
    [DllImport(Xres)] private static extern int XResQueryVersion(nint display, out int major, out int minor);
    /// <summary>
    /// Requests the XRes identifiers associated with the selection owner's window
    /// </summary>
    /// <param name="display">The open display connection</param>
    /// <param name="specCount">The number of requested specifications</param>
    /// <param name="specs">The window and identifier type to query</param>
    /// <param name="count">Receives the number of returned identifiers</param>
    /// <param name="ids">Receives the allocated result array</param>
    /// <returns>The native status code, zero on success</returns>
    [DllImport(Xres)] private static extern int XResQueryClientIds(nint display, nint specCount,
        ref ClientIdSpec specs, out nint count, out nint ids);
    /// <summary>
    /// Extracts the local PID from an XRes result entry
    /// </summary>
    /// <param name="id">The native client ID entry</param>
    /// <returns>The PID, or a negative value when the entry supplies no local process</returns>
    [DllImport(Xres)] private static extern int XResGetClientPid(nint id);
    /// <summary>
    /// Frees an XRes result array after local PID extraction
    /// </summary>
    /// <param name="count">The number of returned identifiers</param>
    /// <param name="ids">The allocated result array</param>
    [DllImport(Xres)] private static extern void XResClientIdsDestroy(nint count, nint ids);
}
