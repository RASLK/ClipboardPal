using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;

namespace ClipboardPal.Platform;

/// <summary>
/// Clipboard watcher: Win32 listener + polling backup on Windows; polling elsewhere.
/// Avalonia clipboard access runs on its UI thread. Bitmap encoding runs on a worker.
/// </summary>
public sealed class AvaloniaClipboardWatcher : IClipboardWatcher
{
    private readonly HistoryStore _store;
    private readonly AppSettings _settings;
    private readonly IForegroundAppService _foreground;
    private readonly IUiDispatcher _dispatcher;
    private readonly CancellationTokenSource _cts = new();
    private readonly CancellationToken _lifetime;
    private readonly MacClipboardFocus? _macFocus;
    private readonly ClipboardWriteGate _writeGate = new();
    private readonly ClipboardResumeBoundary _resumeBoundary = new();

    private DateTime _suppressUntil = DateTime.MinValue;
    private string? _lastHash;
    private long _lastRevision = ClipboardRevision.Unknown;
    private object? _windowsListener;
    private int _captureBusy;
    private int _windowsCapturePending;
    private int _resumeFingerprintPending;
    private int _disposed;
    private X11ClipboardSource? _x11Source;
    private bool _x11SourceChecked;
    private IAsyncDataTransfer? _publishedImage;

    /// <summary>
    /// The bitmap currently promised to the OS clipboard. See <see cref="SetImageAsync"/>.
    /// </summary>
    private Bitmap? _clipboardBitmap;

    public event Action<ClipItem>? ItemCaptured;

    /// <summary>
    /// Subscribes to privacy resumes, starts the applicable native observers, and begins clipboard polling
    /// </summary>
    /// <param name="store">The profile store for archived image paths</param>
    /// <param name="settings">The live capture and privacy settings</param>
    /// <param name="foreground">The foreground-app lookup used for display attribution</param>
    /// <param name="dispatcher">The application dispatcher abstraction supplied by the caller</param>
    public AvaloniaClipboardWatcher(
        HistoryStore store,
        AppSettings settings,
        IForegroundAppService foreground,
        IUiDispatcher dispatcher)
    {
        _store = store;
        _settings = settings;
        _foreground = foreground;
        _dispatcher = dispatcher;
        _lifetime = _cts.Token;
        _settings.Privacy.Resumed += OnPrivacyResumed;
        if (OperatingSystem.IsMacOS())
            _macFocus = new MacClipboardFocus();

        if (OperatingSystem.IsWindows())
        {
            var listener = new WindowsClipboardListener(OnOsClipboardChanged);
            listener.Start();
            _windowsListener = listener;
        }

        // Polling as primary on Unix and reliable backup on Windows.
        _ = PollLoopAsync(_cts.Token);
    }

    /// <summary>
    /// Delays capture until a transient clipboard operation has had time to finish
    /// </summary>
    /// <param name="duration">The suppression interval measured from this call</param>
    public void SuppressFor(TimeSpan duration) =>
        _suppressUntil = DateTime.UtcNow + duration;

    /// <summary>
    /// Replaces clipboard text and updates capture bookkeeping to avoid reimporting the app's own write
    /// </summary>
    /// <param name="text">The plain text to publish</param>
    /// <param name="cancellationToken">Cancellation while waiting to publish</param>
    /// <returns>The macOS write revision, or Unknown on other backends</returns>
    public async Task<long> SetTextAsync(string text, CancellationToken cancellationToken = default)
    {
        if (OperatingSystem.IsMacOS())
        {
            return await SetMacTextAsync(text, cancellationToken).ConfigureAwait(false);
        }

        var hash = HistoryStore.Sha256Text(text);
        await WriteAvaloniaClipboardAsync(async clipboard =>
        {
            if (OperatingSystem.IsLinux())
            {
                await X11ClipboardPublication.PublishTextAsync(text, clipboard.SetDataAsync,
                    clipboard.TryGetInProcessDataAsync, cancellationToken).ConfigureAwait(true);
            }
            else
            {
                await clipboard.SetTextAsync(text).ConfigureAwait(true);
            }
            _publishedImage = null;
            _lastHash = hash;
        }, cancellationToken).ConfigureAwait(false);
        return ClipboardRevision.Unknown;
    }

    /// <summary>
    /// Publishes text for a paste that requires a receipt tied to this write
    /// </summary>
    /// <param name="text">The plain text to publish</param>
    /// <param name="cancellationToken">Cancellation while waiting to publish or confirm</param>
    /// <param name="selection">A per-dispatch X11 selection observer, when required</param>
    /// <returns>The confirmed numeric revision or Unknown for X11 and unconfirmed writes</returns>
    internal async Task<long> SetConfirmedTextAsync(string text, CancellationToken cancellationToken, X11FieldReceipt? selection)
    {
        if (selection is not null)
        {
            var textHash = HistoryStore.Sha256Text(text);
            await WriteAvaloniaClipboardAsync(async clipboard =>
            {
                await selection.PublishAsync(_writeGate, () => X11ClipboardPublication.PublishTextAsync(
                    text, clipboard.SetDataAsync, clipboard.TryGetInProcessDataAsync, cancellationToken));
                _publishedImage = null;
                _lastHash = textHash;
            }, cancellationToken).ConfigureAwait(false);
            return ClipboardRevision.Unknown;
        }
        if (!OperatingSystem.IsWindows())
        {
            return await SetTextAsync(text, cancellationToken).ConfigureAwait(false);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (text.Contains('\0'))
        {
            // CF_UNICODETEXT ends at the first null character.
            return ClipboardRevision.Unknown;
        }

        var hash = HistoryStore.Sha256Text(text);
        var revision = ClipboardRevision.Unknown;
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime);
        await _writeGate.RunAsync(async () =>
        {
            var before = ClipboardRevision.Current();
            if (before == ClipboardRevision.Unknown || GetClipboard() is not { } clipboard)
            {
                return;
            }

            var transfer = new DataTransfer();
            transfer.Add(DataTransferItem.Create(DataFormat.Text, text));
            operation.Token.ThrowIfCancellationRequested();
            try
            {
                var write = clipboard.SetDataAsync(transfer);
                var publishedImmediately = write.IsCompletedSuccessfully;
                await write.ConfigureAwait(true);
                _publishedImage = null;
                _lastHash = hash;

                // Finish any OLE retries under the gate. A control can start its own clipboard
                // write during a retry, so only a write and owner check on this UI turn can confirm.
                if (!publishedImmediately || operation.IsCancellationRequested)
                {
                    return;
                }

                var source = ReadSource(useX11Source: false);
                if (!source.IsVerified || source.Revision == before ||
                    source.OwnerProcessId != (uint)Environment.ProcessId)
                {
                    return;
                }

                // Avalonia checks the current OLE object before returning the original transfer.
                // This confirms our text without requesting clipboard contents from any owner.
                var ownership = clipboard.TryGetInProcessDataAsync();
                var checkedImmediately = ownership.IsCompletedSuccessfully;
                var currentTransfer = await ownership.ConfigureAwait(true);
                revision = WindowsTextReceipt.Confirm(before, source, ReadSource(useX11Source: false),
                    (uint)Environment.ProcessId, transfer, currentTransfer, checkedImmediately);
            }
            catch (ExternalException)
            {
                // A failed OLE write or ownership check cannot produce a receipt.
            }
        }, operation.Token).ConfigureAwait(false);
        operation.Token.ThrowIfCancellationRequested();
        return revision;
    }

    /// <summary>
    /// Publishes eager macOS text on the UI thread and records its native revision and hash
    /// </summary>
    /// <param name="text">The plain text to publish</param>
    /// <param name="cancellationToken">Cancellation for queued dispatch and before the write</param>
    /// <returns>The revision created by the native write</returns>
    [SupportedOSPlatform("macos")]
    private Task<long> SetMacTextAsync(string text, CancellationToken cancellationToken) =>
        Dispatcher.UIThread.InvokeAsync(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var revision = MacPasteboard.SetText(text);
            Volatile.Write(ref _lastRevision, revision);
            _lastHash = HistoryStore.Sha256Text(text);
            return revision;
        }, DispatcherPriority.Normal, cancellationToken).GetTask();

    /// <summary>
    /// Puts an image on the clipboard.
    /// macOS and X11 publish the existing PNG bytes. Windows serves its standard OLE bitmap formats.
    /// </summary>
    /// <param name="pngBytes">The encoded PNG payload to publish</param>
    /// <param name="cancellationToken">Cancellation for bitmap decoding and queued clipboard writes</param>
    /// <returns>The macOS write revision, or Unknown on other backends</returns>
    public async Task<long> SetImageAsync(byte[] pngBytes, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(pngBytes.Length);
        if (OperatingSystem.IsMacOS())
        {
            return await SetMacImageAsync(pngBytes, cancellationToken).ConfigureAwait(false);
        }

        if (OperatingSystem.IsLinux())
        {
            await WriteAvaloniaClipboardAsync(async clipboard =>
            {
                var transfer = await X11ClipboardPublication.PublishPngAsync(pngBytes, clipboard.SetDataAsync,
                    clipboard.TryGetInProcessDataAsync).ConfigureAwait(true);
                _publishedImage = transfer;
                _lastHash = null;
            }, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            var bitmap = await Task.Run(() =>
            {
                using var stream = new MemoryStream(pngBytes, writable: false);
                return new Bitmap(stream);
            }, cancellationToken).ConfigureAwait(false);

            var published = false;
            try
            {
                await WriteAvaloniaClipboardAsync(async clipboard =>
                {
                    var transfer = new DataTransfer();
                    transfer.Add(DataTransferItem.Create(DataFormat.Bitmap, bitmap));
                    await clipboard.SetDataAsync(transfer).ConfigureAwait(true);
                    published = true;
                    _publishedImage = transfer;
                    _lastHash = null;
                    var previous = _clipboardBitmap;
                    _clipboardBitmap = bitmap;
                    previous?.Dispose();
                }, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                if (!published)
                {
                    bitmap.Dispose();
                }
            }
        }
        return ClipboardRevision.Unknown;
    }

    /// <summary>
    /// Publishes PNG bytes through NSPasteboard on the UI thread and records the resulting revision
    /// </summary>
    /// <param name="pngBytes">The encoded PNG payload</param>
    /// <param name="cancellationToken">Cancellation for queued dispatch and before the write</param>
    /// <returns>The revision created by the native write</returns>
    [SupportedOSPlatform("macos")]
    private Task<long> SetMacImageAsync(byte[] pngBytes, CancellationToken cancellationToken) =>
        Dispatcher.UIThread.InvokeAsync(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var revision = MacPasteboard.SetPng(pngBytes);
            Volatile.Write(ref _lastRevision, revision);
            return revision;
        }, DispatcherPriority.Normal, cancellationToken).GetTask();

    /// <summary>
    /// Serializes Avalonia clipboard writes and invalidates reads that overlap the write generation
    /// </summary>
    /// <param name="write">The write to run on the clipboard's UI thread</param>
    /// <param name="cancellationToken">Cancellation while waiting or dispatching the write</param>
    private async Task WriteAvaloniaClipboardAsync(Func<IClipboard, Task> write, CancellationToken cancellationToken)
    {
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime);
        await _writeGate.RunAsync(() =>
        {
            var clipboard = GetClipboard() ?? throw new InvalidOperationException("The system clipboard is unavailable.");
            return write(clipboard);
        }, operation.Token).ConfigureAwait(false);
    }

    /// <summary>
    /// Schedules periodic capture only when privacy permits and the available revision check indicates work
    /// </summary>
    /// <param name="cancellationToken">Cancellation tied to the watcher lifetime</param>
    private async Task PollLoopAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
        while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
        {
            if (_settings.Privacy.CaptureGeneration is not { } generation)
            {
                continue;
            }

            // Ask the cheap question first. Without this every tick woke the UI thread, waited
            // 40ms, pulled the whole clipboard across and hashed it — twice a second, forever,
            // whether or not anything had been copied.
            if (ClipboardRevision.IsSupported && !_resumeBoundary.NeedsBaseline(generation))
            {
                var revision = ClipboardRevision.Current();
                if (revision != ClipboardRevision.Unknown)
                {
                    if (revision == Volatile.Read(ref _lastRevision))
                        continue;
                }
            }

            QueueCapture();
        }
    }

    /// <summary>
    /// Marks a native clipboard notification pending and requests capture unless privacy is paused
    /// </summary>
    private void OnOsClipboardChanged()
    {
        if (_settings.Privacy.IsPaused)
        {
            return;
        }
        Interlocked.Exchange(ref _windowsCapturePending, 1);
        QueueCapture();
    }

    /// <summary>
    /// Samples the resumed privacy generation on the clipboard's UI thread as soon as possible
    /// </summary>
    private void OnPrivacyResumed()
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            SnapshotResumeRevision();
        }
        else
        {
            Dispatcher.UIThread.Post(SnapshotResumeRevision, DispatcherPriority.Send);
        }
    }

    /// <summary>
    /// Seeds the resumed generation's protected revision or schedules a fingerprint read when no revision is available
    /// </summary>
    private void SnapshotResumeRevision()
    {
        if (_lifetime.IsCancellationRequested || !_settings.ClipboardMonitoringEnabled ||
            !_settings.PermissionClipboardRead || _settings.Privacy.CaptureGeneration is not { } generation ||
            !_resumeBoundary.NeedsBaseline(generation))
        {
            return;
        }

        var revision = ReadSource(OperatingSystem.IsLinux()).Revision;
        _resumeBoundary.AllowsRead(generation, revision);
        Volatile.Write(ref _lastRevision, revision);
        if (revision == ClipboardRevision.Unknown)
        {
            Interlocked.Exchange(ref _resumeFingerprintPending, 1);
            QueueCapture();
        }
    }

    /// <summary>
    /// Coalesces capture requests to one active UI task and reschedules native updates or baseline reads that arrive during it
    /// </summary>
    private void QueueCapture()
    {
        if (_lifetime.IsCancellationRequested || Interlocked.CompareExchange(ref _captureBusy, 1, 0) != 0)
            return;

        _ = Dispatcher.UIThread.InvokeAsync(async () =>
        {
            try
            {
                var windowsUpdate = Interlocked.Exchange(ref _windowsCapturePending, 0) != 0;
                var fingerprint = Interlocked.Exchange(ref _resumeFingerprintPending, 0) != 0;
                await CaptureOnUiAsync(windowsUpdate, settleSource: !fingerprint, _lifetime).ConfigureAwait(true);
            }
            finally
            {
                Interlocked.Exchange(ref _captureBusy, 0);
                if (Volatile.Read(ref _windowsCapturePending) != 0 || Volatile.Read(ref _resumeFingerprintPending) != 0)
                    QueueCapture();
            }
        });
    }

    /// <summary>
    /// Reads and publishes one eligible clipboard snapshot, rechecking privacy and the source after asynchronous work
    /// </summary>
    /// <param name="windowsUpdate">Whether a Win32 change notification forced the read</param>
    /// <param name="settleSource">Whether to give the owner a short settling interval</param>
    /// <param name="cancellationToken">Cancellation tied to the watcher lifetime</param>
    private async Task CaptureOnUiAsync(bool windowsUpdate, bool settleSource, CancellationToken cancellationToken)
    {
        try
        {
            // Give the source app a moment to finish writing the clipboard.
            if (settleSource)
            {
                await Task.Delay(40, cancellationToken).ConfigureAwait(true);
            }

            if (_settings.Privacy.CaptureGeneration is not { } privacyGeneration ||
                _writeGate.Writing || DateTime.UtcNow < _suppressUntil)
                return;

            if (!_settings.ClipboardMonitoringEnabled || !_settings.PermissionClipboardRead)
                return;

            var writeGeneration = _writeGate.Generation;
            var clipboard = GetClipboard();
            if (clipboard is null)
            {
                return;
            }

            var useX11Source = OperatingSystem.IsLinux() &&
                (privacyGeneration != 0 || _settings.ExcludedProcessNames().Count > 0);
            if (OperatingSystem.IsLinux() && !useX11Source && _x11SourceChecked)
            {
                _x11Source?.Dispose();
                _x11Source = null;
                _x11SourceChecked = false;
            }

            var source = ReadSource(useX11Source);
            if (!_resumeBoundary.AllowsRead(privacyGeneration, source.Revision))
            {
                Volatile.Write(ref _lastRevision, source.Revision);
                return;
            }

            // WM_CLIPBOARDUPDATE can precede a sequence change for delayed-rendering formats.
            if (!windowsUpdate && source.Revision != ClipboardRevision.Unknown &&
                source.Revision == Volatile.Read(ref _lastRevision))
                return;
            Volatile.Write(ref _lastRevision, source.Revision);

            if (_publishedImage is { } publishedImage)
            {
                // This checks the exact transfer still owned by our process and requests no data.
                // Reading the image back here can make a lazy clipboard render it on the UI thread.
                if (ReferenceEquals(await clipboard.TryGetInProcessDataAsync().ConfigureAwait(true), publishedImage))
                {
                    return;
                }
                if (_publishedImage == publishedImage)
                {
                    _publishedImage = null;
                }
            }

            var ownerName = source.GetOwnerProcessName();
            if (!OperatingSystem.IsMacOS() && !source.AllowsArchive(_settings, ownerName))
                return;

            var macFocus = ReadMacFocus();
            var macMetadata = default(MacClipboardMetadata);
            MacClipboardApp? macForeground = null;
            if (OperatingSystem.IsMacOS())
            {
                macMetadata = MacClipboardMetadataReader.Read();
                if (macMetadata.IsConcealed)
                {
                    return;
                }

                if (macFocus is { } focus)
                {
                    macForeground = MacClipboardMetadataReader.ReadForeground(focus.ProcessId);
                }
                if (!AllowsArchive() || !IsCaptureCurrent())
                    return;
            }

            string? text = null;
            for (var attempt = 0; attempt < 3 && text is null; attempt++)
            {
                if (attempt > 0)
                    await Task.Delay(50 * attempt, cancellationToken).ConfigureAwait(true);

                if (!IsCaptureCurrent())
                    return;

                text = await TryReadTextAsync(clipboard, cancellationToken).ConfigureAwait(true);
                if (!IsCaptureCurrent())
                {
                    return;
                }
            }

            if (!string.IsNullOrWhiteSpace(text))
            {
                var hash = HistoryStore.Sha256Text(text);
                if (_resumeBoundary.SkipsFingerprint(hash) || hash == _lastHash) return;
                var sourceApp = await GetCaptureDisplayNameAsync().ConfigureAwait(true);
                if (!IsCaptureCurrent() || !AllowsArchive())
                {
                    return;
                }
                Publish(new ClipItem
                {
                    Type = ClipItemType.Text,
                    Text = text,
                    Hash = hash,
                    SourceApp = sourceApp
                });
                return;
            }

            if (!_settings.CaptureImages)
                return;

            var png = await TryReadClipboardPngAsync(clipboard, cancellationToken).ConfigureAwait(true);
            if (png is not { Length: > 0 } || !IsCaptureCurrent())
                return;

            // Pure CPU work — hashing a multi-MB screenshot inline would stutter the UI thread.
            var imageHash = await Task.Run(() => HistoryStore.Sha256Hex(png), cancellationToken).ConfigureAwait(true);
            if (!IsCaptureCurrent() || _resumeBoundary.SkipsFingerprint(imageHash) || imageHash == _lastHash) return;
            var imageSourceApp = await GetCaptureDisplayNameAsync().ConfigureAwait(true);
            if (!IsCaptureCurrent() || !AllowsArchive())
            {
                return;
            }
            var path = _store.NewImagePath();
            var accepted = false;
            try
            {
                await File.WriteAllBytesAsync(path, png, cancellationToken).ConfigureAwait(true);
                cancellationToken.ThrowIfCancellationRequested();
                // Keep the image file only if the final privacy check permits publishing the history item
                if (!IsCaptureCurrent() || !AllowsArchive())
                    return;

                accepted = Publish(new ClipItem
                {
                    Type = ClipItemType.Image,
                    ImagePath = path,
                    Hash = imageHash,
                    SourceApp = imageSourceApp
                });
            }
            finally
            {
                if (!accepted)
                {
                    try { File.Delete(path); } catch { /* Best effort cleanup of an incomplete capture. */ }
                }
            }

            // Reject snapshots invalidated by cancellation, an overlapping write, privacy, revision, or macOS focus
            bool IsCaptureCurrent() => !cancellationToken.IsCancellationRequested &&
                _settings.Privacy.CaptureGeneration == privacyGeneration &&
                _writeGate.CanPublish(writeGeneration) && IsCurrent(source, useX11Source) &&
                (macFocus is null || _settings.ExcludedProcessNames().Count == 0 || ReadMacFocus() == macFocus);

            // Publish under the privacy generation and remember the hash only when accepted
            bool Publish(ClipItem item) => _settings.Privacy.TryPublish(privacyGeneration, () =>
            {
                ItemCaptured?.Invoke(item);
                _lastHash = item.Hash;
            });

            // Apply the current exclusions using stronger source metadata when macOS focus is available
            bool AllowsArchive()
            {
                if (macFocus is { } focus)
                    return macMetadata.AllowsArchive(_settings, focus, source.Revision, macForeground);
                return source.AllowsArchive(_settings, ownerName);
            }

            // Use foreground lookup only for display on platforms without a verified owner name
            async Task<string?> GetCaptureDisplayNameAsync()
            {
                if (macFocus is { } focus)
                    return macMetadata.DisplayName(ReadMacFocus() == focus ? macForeground : null);
                return ownerName ?? await _foreground.GetForegroundProcessNameAsync(cancellationToken).ConfigureAwait(true);
            }
        }
        catch
        {
            // Clipboard busy / unsupported format.
        }
    }

    /// <summary>
    /// Revalidates the full source snapshot when the backend can identify an owner or X11 generation
    /// </summary>
    /// <param name="source">The source captured before reading the payload</param>
    /// <param name="useX11Source">Whether reads use the X11 source observer</param>
    /// <returns>True when the comparable clipboard state still matches</returns>
    private bool IsCurrent(ClipboardSource source, bool useX11Source) =>
        source.IsVerified || (useX11Source && source.Revision != ClipboardRevision.Unknown)
            ? source == ReadSource(useX11Source)
            : ClipboardRevision.IsCurrent(source.Revision);

    /// <summary>
    /// Reads the platform revision and opens the optional X11 observer lazily
    /// </summary>
    /// <param name="useX11Source">Whether X11 source identification or revisions are required</param>
    /// <returns>The current clipboard source snapshot</returns>
    private ClipboardSource ReadSource(bool useX11Source)
    {
        if (OperatingSystem.IsWindows())
            return WindowsClipboardSource.Capture();
        if (!OperatingSystem.IsLinux() || !useX11Source)
            return new ClipboardSource(ClipboardRevision.Current());

        if (!_x11SourceChecked)
        {
            _x11SourceChecked = true;
            _x11Source = X11ClipboardSource.Open();
        }
        return _x11Source?.Capture() ?? new ClipboardSource(ClipboardRevision.Unknown);
    }

    /// <summary>
    /// Reads the macOS activation boundary when the watcher has a workspace observer
    /// </summary>
    /// <returns>The current macOS focus snapshot, or null on other backends</returns>
    private MacClipboardFocusSnapshot? ReadMacFocus() => OperatingSystem.IsMacOS() ? _macFocus?.Current() : null;

    /// <summary>
    /// Tries the Win32 Unicode path on a worker before falling back to Avalonia text
    /// </summary>
    /// <param name="clipboard">The clipboard used for the Avalonia fallback</param>
    /// <param name="cancellationToken">Cancellation for the native read dispatch and fallback</param>
    /// <returns>The available text, or null when the read fails</returns>
    private static async Task<string?> TryReadTextAsync(IClipboard clipboard, CancellationToken cancellationToken)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                // A delayed-rendering owner can block GetClipboardData until it responds.
                var winText = await Task.Run(WindowsClipboardText.TryGetUnicodeText, cancellationToken).ConfigureAwait(true);
                if (!string.IsNullOrWhiteSpace(winText))
                    return winText;
            }

            cancellationToken.ThrowIfCancellationRequested();
            return await clipboard.TryGetTextAsync().ConfigureAwait(true);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Obtains a clipboard bitmap on the UI thread and encodes it on a worker
    /// </summary>
    /// <param name="clipboard">The clipboard to read</param>
    /// <param name="cancellationToken">Cancellation for the encoding dispatch</param>
    /// <returns>The encoded bytes, or null when decoding or encoding fails</returns>
    private static async Task<byte[]?> TryReadClipboardPngAsync(IClipboard clipboard, CancellationToken cancellationToken)
    {
        try
        {
            using var bitmap = await clipboard.TryGetBitmapAsync().ConfigureAwait(true);
            if (bitmap is null)
                return null;

            return await Task.Run(() =>
            {
                using var stream = new MemoryStream();
                bitmap.Save(stream);
                return stream.ToArray();
            }, cancellationToken).ConfigureAwait(true);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Finds Avalonia's clipboard through the main desktop window or another open window
    /// </summary>
    /// <returns>The current platform clipboard, or null when no window exposes it</returns>
    private static IClipboard? GetClipboard()
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            return desktop.MainWindow?.Clipboard
                   ?? desktop.Windows.FirstOrDefault()?.Clipboard;
        return null;
    }

    /// <summary>
    /// Cancels polling and releases native listeners while leaving a promised clipboard bitmap available during process shutdown
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _settings.Privacy.Resumed -= OnPrivacyResumed;
        await _cts.CancelAsync().ConfigureAwait(false);
        if (OperatingSystem.IsMacOS() && _macFocus is not null)
            await Dispatcher.UIThread.InvokeAsync(_macFocus.Dispose);
        if (OperatingSystem.IsLinux() && _x11Source is not null)
            await Dispatcher.UIThread.InvokeAsync(_x11Source.Dispose);
        _cts.Dispose();
        (_windowsListener as IDisposable)?.Dispose();
        // _clipboardBitmap is deliberately left alone: the OS may still ask for its bytes while
        // the process shuts down, and the memory goes away with the process anyway.
    }
}

// Polling reads only the seen generation. All revision and fingerprint updates run on the UI thread.
internal sealed class ClipboardResumeBoundary
{
    private long _generation;
    private long _protectedRevision = ClipboardRevision.Unknown;
    private bool _requiresFingerprint;
    private string? _protectedFingerprint;

    /// <summary>
    /// Checks whether capture has sampled a baseline for this privacy generation
    /// </summary>
    /// <param name="generation">The current privacy generation</param>
    /// <returns>True when a fresh baseline is required</returns>
    public bool NeedsBaseline(long generation) => generation != Volatile.Read(ref _generation);

    /// <summary>
    /// Blocks reading the protected revision from a resumed capture generation and manages fallback when no revision is available
    /// </summary>
    /// <param name="generation">The current privacy generation</param>
    /// <param name="revision">The live clipboard revision or Unknown</param>
    /// <returns>True when the caller can read content, subject to the fingerprint check</returns>
    public bool AllowsRead(long generation, long revision)
    {
        if (NeedsBaseline(generation))
        {
            SetBaseline(revision);
            Volatile.Write(ref _generation, generation);
        }
        else if ((_requiresFingerprint || _protectedFingerprint is not null) && revision != ClipboardRevision.Unknown)
        {
            SetBaseline(revision);
        }

        if (_protectedRevision != ClipboardRevision.Unknown)
        {
            if (revision == ClipboardRevision.Unknown || revision == _protectedRevision)
            {
                return false;
            }
            _protectedRevision = ClipboardRevision.Unknown;
        }
        return true;
    }

    // On backends without a revision, the first usable payload supplies an in-memory hash only.
    /// <summary>
    /// Uses the first readable fingerprint when a resume baseline has no revision and ignores it until the payload changes
    /// </summary>
    /// <param name="fingerprint">The hash of the current text or image</param>
    /// <returns>True when the fingerprint matches the protected payload</returns>
    public bool SkipsFingerprint(string fingerprint)
    {
        if (_requiresFingerprint)
        {
            _requiresFingerprint = false;
            _protectedFingerprint = fingerprint;
        }
        if (_protectedFingerprint == fingerprint)
        {
            return true;
        }

        _protectedFingerprint = null;
        return false;
    }

    /// <summary>
    /// Sets a new protected revision and resets the stored fallback hash
    /// </summary>
    /// <param name="revision">The protected revision, or Unknown to require a fingerprint</param>
    private void SetBaseline(long revision)
    {
        _protectedRevision = revision;
        _requiresFingerprint = revision == ClipboardRevision.Unknown;
        _protectedFingerprint = null;
    }
}

[SupportedOSPlatform("windows")]
file static class WindowsClipboardText
{
    private const uint CF_UNICODETEXT = 13;

    /// <summary>
    /// Opens Win32 clipboard access for this thread before requesting Unicode data
    /// </summary>
    /// <param name="hWndNewOwner">An optional associated window handle, zero for the current task</param>
    /// <returns>True when the clipboard was opened</returns>
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool OpenClipboard(nint hWndNewOwner);

    /// <summary>
    /// Releases the Win32 clipboard after a successful open
    /// </summary>
    /// <returns>True when the clipboard was closed</returns>
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseClipboard();

    /// <summary>
    /// Checks whether Windows advertises the Unicode text format
    /// </summary>
    /// <param name="format">The native clipboard format identifier</param>
    /// <returns>True when the format is available</returns>
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool IsClipboardFormatAvailable(uint format);

    /// <summary>
    /// Gets the Win32 clipboard data handle for a requested format
    /// </summary>
    /// <param name="uFormat">The native clipboard format identifier</param>
    /// <returns>The borrowed clipboard data handle or zero</returns>
    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint GetClipboardData(uint uFormat);

    /// <summary>
    /// Locks clipboard-owned global memory long enough to copy its text
    /// </summary>
    /// <param name="hMem">The borrowed global memory handle</param>
    /// <returns>A pointer to the bytes or zero on failure</returns>
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GlobalLock(nint hMem);

    /// <summary>
    /// Decrements the lock count for the clipboard data block
    /// </summary>
    /// <param name="hMem">The borrowed global memory handle</param>
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalUnlock(nint hMem);

    /// <summary>
    /// Copies Unicode text into managed memory while the Win32 clipboard is open
    /// </summary>
    /// <returns>The text when it can be read, or null when busy or unavailable</returns>
    public static string? TryGetUnicodeText()
    {
        if (!IsClipboardFormatAvailable(CF_UNICODETEXT))
            return null;

        if (!OpenClipboard(0))
            return null;

        try
        {
            var handle = GetClipboardData(CF_UNICODETEXT);
            if (handle == 0)
                return null;

            var ptr = GlobalLock(handle);
            if (ptr == 0)
                return null;

            try
            {
                return Marshal.PtrToStringUni(ptr);
            }
            finally
            {
                GlobalUnlock(handle);
            }
        }
        finally
        {
            CloseClipboard();
        }
    }
}

[SupportedOSPlatform("windows")]
file sealed class WindowsClipboardListener : IDisposable
{
    private const int WM_CLIPBOARDUPDATE = 0x031D;

    /// <summary>
    /// Subscribes the hidden native window to WM_CLIPBOARDUPDATE
    /// </summary>
    /// <param name="hwnd">The listener window handle</param>
    /// <returns>True when the window was registered</returns>
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool AddClipboardFormatListener(nint hwnd);

    /// <summary>
    /// Unsubscribes the listener window from clipboard notifications
    /// </summary>
    /// <param name="hwnd">The listener window handle</param>
    /// <returns>True when the registration was removed</returns>
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RemoveClipboardFormatListener(nint hwnd);

    /// <summary>
    /// Registers the native window class and its callback before the listener creates a window
    /// </summary>
    /// <param name="lpWndClass">The window class description</param>
    /// <returns>The class atom or zero on failure</returns>
    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassW(ref WNDCLASS lpWndClass);

    /// <summary>
    /// Creates the hidden native listener window using the registered Win32 class
    /// </summary>
    /// <param name="dwExStyle">The extended window style</param>
    /// <param name="lpClassName">The registered class name</param>
    /// <param name="lpWindowName">The window title</param>
    /// <param name="dwStyle">The standard window style</param>
    /// <param name="x">The initial X coordinate</param>
    /// <param name="y">The initial Y coordinate</param>
    /// <param name="nWidth">The initial width</param>
    /// <param name="nHeight">The initial height</param>
    /// <param name="hWndParent">The parent or owner window handle</param>
    /// <param name="hMenu">The menu handle</param>
    /// <param name="hInstance">The owning module handle</param>
    /// <param name="lpParam">The optional creation data pointer</param>
    /// <returns>The new window handle or zero on failure</returns>
    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowExW(
        uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle,
        int x, int y, int nWidth, int nHeight, nint hWndParent, nint hMenu, nint hInstance, nint lpParam);

    /// <summary>
    /// Lets User32 handle the default behavior of messages sent to the listener
    /// </summary>
    /// <param name="hWnd">The window receiving the message</param>
    /// <param name="msg">The native message ID</param>
    /// <param name="wParam">The message's first parameter</param>
    /// <param name="lParam">The message's second parameter</param>
    /// <returns>The result of default message processing</returns>
    [DllImport("user32.dll")]
    private static extern nint DefWindowProcW(nint hWnd, uint msg, nint wParam, nint lParam);

    /// <summary>
    /// Requests destruction of the native listener window
    /// </summary>
    /// <param name="hWnd">The native window handle</param>
    /// <returns>True when destruction succeeds</returns>
    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(nint hWnd);

    /// <summary>
    /// Resolves the loaded module handle needed when registering the listener window class
    /// </summary>
    /// <param name="lpModuleName">The optional module name, null for the process executable</param>
    /// <returns>The borrowed module handle or zero</returns>
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandleW(string? lpModuleName);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASS
    {
        public uint style;
        public nint lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public nint hInstance;
        public nint hIcon;
        public nint hCursor;
        public nint hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
    }

    /// <summary>
    /// Represents the Win32 callback kept alive while the listener's window class uses it
    /// </summary>
    /// <param name="hWnd">The message destination window</param>
    /// <param name="msg">The native message ID</param>
    /// <param name="wParam">The message's first parameter</param>
    /// <param name="lParam">The message's second parameter</param>
    /// <returns>The window procedure's message result</returns>
    private delegate nint WndProc(nint hWnd, uint msg, nint wParam, nint lParam);

    private readonly Action _onChanged;
    private readonly WndProc _proc;
    private nint _hwnd;
    private Thread? _thread;
    private volatile bool _running;

    /// <summary>
    /// Stores the change callback and roots the native window procedure delegate
    /// </summary>
    /// <param name="onChanged">The callback invoked by WM_CLIPBOARDUPDATE</param>
    public WindowsClipboardListener(Action onChanged)
    {
        _onChanged = onChanged;
        _proc = Callback;
    }

    /// <summary>
    /// Starts a dedicated background STA thread for the hidden listener
    /// </summary>
    public void Start()
    {
        _running = true;
        _thread = new Thread(MessageLoop)
        {
            IsBackground = true,
            Name = "ClipboardPal.ClipboardListener"
        };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    /// <summary>
    /// Registers and creates the hidden window on its owning thread, then dispatches its native messages
    /// </summary>
    private void MessageLoop()
    {
        var className = "ClipboardPalClipboardListener";
        var wndClass = new WNDCLASS
        {
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc),
            hInstance = GetModuleHandleW(null),
            lpszClassName = className
        };
        RegisterClassW(ref wndClass);
        _hwnd = CreateWindowExW(0, className, string.Empty, 0, 0, 0, 0, 0, 0, 0, wndClass.hInstance, 0);
        AddClipboardFormatListener(_hwnd);

        while (_running)
        {
            if (!GetMessage(out var msg, 0, 0, 0))
                break;
            TranslateMessage(ref msg);
            DispatchMessage(ref msg);
        }
    }

    /// <summary>
    /// Forwards clipboard updates to the watcher before running default Win32 message processing
    /// </summary>
    /// <param name="hWnd">The window receiving the message</param>
    /// <param name="msg">The native message ID</param>
    /// <param name="wParam">The message's first parameter</param>
    /// <param name="lParam">The message's second parameter</param>
    /// <returns>The default message result</returns>
    private nint Callback(nint hWnd, uint msg, nint wParam, nint lParam)
    {
        if (msg == WM_CLIPBOARDUPDATE)
            _onChanged();
        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public nint hwnd;
        public uint message;
        public nint wParam;
        public nint lParam;
        public uint time;
        public int ptX;
        public int ptY;
    }

    /// <summary>
    /// Waits for the next eligible message on the listener thread
    /// </summary>
    /// <param name="lpMsg">Receives the retrieved message</param>
    /// <param name="hWnd">An optional filter window, zero for the thread's queue</param>
    /// <param name="wMsgFilterMin">The first message ID to accept</param>
    /// <param name="wMsgFilterMax">The last message ID to accept</param>
    /// <returns>False for WM_QUIT</returns>
    [DllImport("user32.dll")]
    private static extern bool GetMessage(out MSG lpMsg, nint hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    /// <summary>
    /// Translates virtual-key messages before dispatching the original message
    /// </summary>
    /// <param name="lpMsg">The message retrieved by GetMessage</param>
    /// <returns>True when User32 translates the message</returns>
    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref MSG lpMsg);

    /// <summary>
    /// Dispatches the message to the native window procedure
    /// </summary>
    /// <param name="lpMsg">The message retrieved by GetMessage</param>
    /// <returns>The result returned by the window procedure</returns>
    [DllImport("user32.dll")]
    private static extern nint DispatchMessage(ref MSG lpMsg);

    /// <summary>
    /// Requests listener shutdown and attempts to unregister and destroy its native window
    /// </summary>
    public void Dispose()
    {
        _running = false;
        if (_hwnd != 0)
        {
            RemoveClipboardFormatListener(_hwnd);
            DestroyWindow(_hwnd);
            _hwnd = 0;
        }
    }
}
