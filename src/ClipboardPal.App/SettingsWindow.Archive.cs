using System.Security.Cryptography;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using ClipboardPal.Core.Services;
using ClipboardPal.Platform;
using SkiaSharp;

namespace ClipboardPal;

internal partial class SettingsWindow
{
    private static readonly TimeSpan HistoryTransferBudget = TimeSpan.FromMinutes(10);
    private CancellationTokenSource? _historyTransfer;
    internal HistoryTransferLifetime Transfers { get; init; } = new();
    internal Func<CancellationToken, Task<bool>>? FlushHistoryForArchive { get; set; }
    internal Func<bool, CancellationToken, Task<HistoryTransferPaths?>>? ChooseTransferPaths { get; set; }

    /// <summary>Pairs the portable file with its source profile or a new destination directory.</summary>
    /// <param name="Profile">Active profile directory for export, or a new profile directory for restoration</param>
    /// <param name="File">Archive path to create during export or read during restoration</param>
    internal sealed record HistoryTransferPaths(string Profile, string File);

    /// <summary>Requests a local parent directory, avoiding overwrite prompts and replacement of existing files.</summary>
    /// <param name="restore">Whether to open an archive and choose a parent for a restored profile</param>
    /// <param name="token">Cancellation token checked before accepting native picker results</param>
    /// <returns>Archive and profile paths, or null if the user dismisses a picker</returns>
    private async Task<HistoryTransferPaths?> ChooseHistoryTransferAsync(bool restore, CancellationToken token)
    {
        if (!StorageProvider.CanPickFolder || (restore && !StorageProvider.CanOpen))
        {
            throw new NotSupportedException();
        }

        string? input = null;
        if (restore)
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = _vm.Loc["archive.open"],
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("ClipboardPal") { Patterns = ["*.clipboardpal"] }]
            });
            using var file = files.FirstOrDefault();
            token.ThrowIfCancellationRequested();
            if (file is null)
            {
                return null;
            }
            input = file.TryGetLocalPath() ?? throw new NotSupportedException();
        }

        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = _vm.Loc[restore ? "archive.parent" : "archive.folder"],
            AllowMultiple = false
        });
        using var folder = folders.FirstOrDefault();
        token.ThrowIfCancellationRequested();
        if (folder is null)
        {
            return null;
        }
        var parent = folder.TryGetLocalPath() ?? throw new NotSupportedException();
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", System.Globalization.CultureInfo.InvariantCulture);
        return input is null
            ? new(AppDataPaths.Root, Path.Combine(parent, $"ClipboardPal-{stamp}.clipboardpal"))
            : new(Path.Combine(parent, $"ClipboardPal-{stamp}"), input);
    }

    /// <summary>Runs a single explicit transfer. The active profile is never replaced during restoration.</summary>
    /// <param name="sender">Archive command that determines whether to restore, export or export with a password</param>
    /// <param name="e">Routed click event</param>
    private async void HistoryArchive_Click(object? sender, RoutedEventArgs e)
    {
        if (_storageClosed || _historyTransfer is not null)
        {
            return;
        }

        var restore = ReferenceEquals(sender, ArchiveRestore);
        var protect = ReferenceEquals(sender, ArchiveExportProtected);
        using var request = new CancellationTokenSource();
        _historyTransfer = request;
        ArchiveRestore.IsEnabled = ArchiveExport.IsEnabled = ArchiveExportProtected.IsEnabled = false;
        ArchiveStatus.IsVisible = false;
        try
        {
            var paths = await (ChooseTransferPaths ?? ChooseHistoryTransferAsync)(restore, request.Token);
            request.Token.ThrowIfCancellationRequested();
            if (paths is null)
            {
                return;
            }

            request.CancelAfter(HistoryTransferBudget);
            ArchiveCancel.IsVisible = true;
            if (restore)
            {
                protect = await HistoryArchive.IsPasswordProtectedAsync(paths.File, request.Token);
            }
            string? password = null;
            if (protect)
            {
                if (!PasswordProtection.IsSupported)
                {
                    SetArchiveStatus(_vm.Loc["archive.protectionUnavailable"]);
                    return;
                }
                // Allow the user to enter a password without consuming the transfer budget.
                request.CancelAfter(Timeout.InfiniteTimeSpan);
                password = await PasswordPromptWindow.RequestAsync(
                    owner: this,
                    loc: _vm.Loc,
                    confirm: !restore,
                    cancellationToken: request.Token);
                request.Token.ThrowIfCancellationRequested();
                if (password is null)
                {
                    SetArchiveStatus(_vm.Loc["archive.cancelled"]);
                    return;
                }
                request.CancelAfter(HistoryTransferBudget);
            }

            SetArchiveStatus(_vm.Loc[restore ? "archive.restoring" : "archive.exporting"]);
            if (!restore && (FlushHistoryForArchive is null || !await FlushHistoryForArchive(request.Token)))
            {
                request.Token.ThrowIfCancellationRequested();
                SetArchiveStatus(_vm.Loc["archive.flushFailed"]);
                return;
            }

            var result = await Transfers.RunAsync(request, token => (restore, password) switch
            {
                (true, null) => HistoryArchive.RestoreAsync(
                    archivePath: paths.File,
                    newProfileRoot: paths.Profile,
                    cancellationToken: token,
                    validateImage: VerifyImagePixels),
                (true, { } secret) => HistoryArchive.RestoreProtectedAsync(
                    archivePath: paths.File,
                    newProfileRoot: paths.Profile,
                    password: secret,
                    cancellationToken: token,
                    validateImage: VerifyImagePixels),
                (false, null) => HistoryArchive.ExportAsync(
                    profileRoot: paths.Profile,
                    archivePath: paths.File,
                    cancellationToken: token,
                    validateImage: VerifyImagePixels),
                (false, { } secret) => HistoryArchive.ExportProtectedAsync(
                    profileRoot: paths.Profile,
                    archivePath: paths.File,
                    password: secret,
                    cancellationToken: token,
                    validateImage: VerifyImagePixels)
            });
            // The archive has already been published if cancellation races the final rename.
            var name = Path.GetFileName(restore ? paths.Profile : paths.File);
            var status = string.Format(
                format: _vm.Loc[restore ? "archive.restored" : "archive.exported"],
                arg0: name,
                arg1: result.ClipCount,
                arg2: result.ImageCount);
            if (result.OmittedMembershipCount > 0)
            {
                status += " · " + string.Format(_vm.Loc["archive.omittedMemberships"], result.OmittedMembershipCount);
            }
            SetArchiveStatus(status);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            SetArchiveStatus(_vm.Loc["archive.cancelled"]);
        }
        catch (CryptographicException) when (restore)
        {
            SetArchiveStatus(_vm.Loc["archive.authenticationFailed"]);
        }
        catch (Exception error) when (restore && protect && error is InvalidDataException or EndOfStreamException)
        {
            SetArchiveStatus(_vm.Loc["archive.protectedInvalid"]);
        }
        catch (Exception)
        {
            // Profile paths, JSON details and native picker errors do not belong in diagnostics.
            SetArchiveStatus(_vm.Loc[restore ? "archive.restoreFailed" : "archive.exportFailed"]);
        }
        finally
        {
            _historyTransfer = null;
            if (!_storageClosed)
            {
                ArchiveRestore.IsEnabled = ArchiveExport.IsEnabled = ArchiveExportProtected.IsEnabled = true;
                ArchiveCancel.IsVisible = false;
            }
        }
    }

    /// <summary>Allows the archive writer to discard its private staging area before re-enabling commands.</summary>
    /// <param name="sender">Control that cancels the archive operation</param>
    /// <param name="e">Routed click event</param>
    private void CancelHistoryArchive_Click(object? sender, RoutedEventArgs e) => _historyTransfer?.Cancel();

    /// <summary>Requires the same complete PNG decode as a capture export, without retaining any decoded pictures.</summary>
    /// <param name="image">Stream containing the PNG image to decode and validate</param>
    /// <param name="token">Cancellation token checked around decoding</param>
    internal static void VerifyImagePixels(Stream image, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var source = new SKManagedStream(image, false);
        using var codec = SKCodec.Create(source, out var result);
        if (result != SKCodecResult.Success || codec is null || codec.EncodedFormat != SKEncodedImageFormat.Png ||
            codec.Info.Width <= 0 || codec.Info.Height <= 0 ||
            (long)codec.Info.Width * codec.Info.Height > 64L * 1024 * 1024)
        {
            throw new InvalidDataException("A history picture cannot be decoded within the archive limits.");
        }

        // Core has already checked chunk lengths, CRCs and the pixel limit. A valid checksum alone
        // cannot tell whether the compressed image stream actually contains every required scanline.
        using var decoded = CaptureExport.DecodePng(codec, SKAlphaType.Premul);
        token.ThrowIfCancellationRequested();
    }

    /// <summary>Reports only the generated name and totals to the window that started the operation.</summary>
    /// <param name="message">Localized status message for the current archive operation</param>
    private void SetArchiveStatus(string message)
    {
        if (!_storageClosed)
        {
            ArchiveStatus.Text = message;
            ArchiveStatus.IsVisible = true;
        }
    }
}

/// <summary>Tracks the staging task across settings windows. All state transitions run on the UI dispatcher.</summary>
internal sealed class HistoryTransferLifetime
{
    private bool _stopping;
    private CancellationTokenSource? _cancellation;
    private Task<HistoryArchiveSummary>? _pending;

    /// <summary>Registers the archive before yielding so that Quit can wait for cleanup even after window close.</summary>
    /// <param name="request">Cancellation source owned by the settings window that requested the transfer</param>
    /// <param name="transfer">Archive operation that receives the request cancellation token</param>
    /// <returns>Summary of the archive produced or the data restored by the operation</returns>
    internal async Task<HistoryArchiveSummary> RunAsync(CancellationTokenSource request,
        Func<CancellationToken, Task<HistoryArchiveSummary>> transfer)
    {
        request.Token.ThrowIfCancellationRequested();
        if (_stopping || _pending is not null)
        {
            throw new InvalidOperationException("The profile is busy or closing.");
        }
        _cancellation = request;
        try
        {
            _pending = transfer(request.Token);
            return await _pending;
        }
        finally
        {
            _pending = null;
            _cancellation = null;
        }
    }

    /// <summary>Prevents another picker or late flush from starting a transfer and joins the active writer.</summary>
    internal async Task StopAsync()
    {
        _stopping = true;
        var pending = _pending;
        _cancellation?.Cancel();
        if (pending is not null)
        {
            try
            {
                await pending;
            }
            catch (OperationCanceledException)
            {
                // The worker has left its finally block and released staging files.
            }
        }
    }
}
