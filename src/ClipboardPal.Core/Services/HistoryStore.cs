using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ClipboardPal.Core.Models;

namespace ClipboardPal.Core.Services;

/// <summary>Reviewed deletions quarantine the previous recovery copy. Only a full clear drops unavailable records.</summary>
internal enum HistoryWriteMode { Update, ClearSelection, ClearAll }

internal enum HistoryLoadStatus
{
    Ready,
    Unavailable,
    Recovered
}

/// <summary>Allowlisted stages of the current session's local history persistence.</summary>
public enum HistoryPersistenceStatus
{
    NotLoaded,
    Ready,
    RecoveryPreview,
    LoadFailed,
    Saved,
    CleaningUp,
    CleanupPending,
    WriteFailed
}

/// <summary>A history diagnostic reading that carries no profile details or clip information.</summary>
public readonly record struct HistoryPersistenceDiagnostics(HistoryPersistenceStatus Status, TimeSpan? LastSuccessfulSaveAge);

/// <summary>Persists clipboard history and keeps a copy of the last successfully saved snapshot.</summary>
public sealed class HistoryStore
{
    /// <summary>
    /// Keeps the primary file identity, retained JSON metadata, and prior image paths needed for the next save
    /// </summary>
    /// <param name="Hash">Hash of the primary content, or null if none existed</param>
    /// <param name="Format">Parsed format and retained metadata after detaching loaded items</param>
    /// <param name="ImagePaths">Paths of image items in the primary snapshot</param>
    private sealed record PrimaryBaseline(string? Hash, HistoryDocument Format, string[] ImagePaths);
    /// <summary>
    /// Binds a restore preview to the same primary and recovery content at confirmation time
    /// </summary>
    /// <param name="PrimaryHash">Hash of the damaged primary being previewed, or null when absent</param>
    /// <param name="Recovery">Identity and format of the recovery file shown during preview</param>
    private sealed record RestoreSnapshot(string? PrimaryHash, PrimaryBaseline Recovery);

    /// <summary>Pairs the last published storage state with a process-local monotonic save time.</summary>
    private sealed record PersistenceReading(HistoryPersistenceStatus Status, long? SavedAt);

    private static readonly string SessionImagePrefix = $"{Guid.NewGuid():N}-";
    private static readonly SemaphoreSlim HistoryGate = new(1, 1);
    private static readonly Encoding HistoryUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: true);
    private static readonly Encoding[] HistoryByteOrderMarks =
    [
        new UTF32Encoding(bigEndian: false, byteOrderMark: true, throwOnInvalidCharacters: true),
        new UTF32Encoding(bigEndian: true, byteOrderMark: true, throwOnInvalidCharacters: true),
        new UnicodeEncoding(bigEndian: false, byteOrderMark: true, throwOnInvalidBytes: true),
        new UnicodeEncoding(bigEndian: true, byteOrderMark: true, throwOnInvalidBytes: true),
        HistoryUtf8
    ];
    private ClipItem[] _unavailableImages = [];
    private int _unavailableImageCountAtLoad = -1;
    private PrimaryBaseline? _baseline;
    private HistoryLoadStatus _loadStatus;
    private RestoreSnapshot? _restoreSnapshot;
    private PersistenceReading _persistence = new(HistoryPersistenceStatus.NotLoaded, null);

    public string RootDirectory => AppDataPaths.Root;
    public string ImagesDirectory => AppDataPaths.ImagesDirectory;

    /// <summary>Returns the unavailable history records whose queue markers still belong to the panel session.</summary>
    internal IReadOnlyList<ClipItem> UnavailableImagesForQueue => Volatile.Read(ref _unavailableImages);

    /// <summary>Image entries hidden when the current history was loaded, or null until a readable snapshot is available.</summary>
    public int? UnavailableImageCountAtLoad
    {
        get
        {
            var count = Volatile.Read(ref _unavailableImageCountAtLoad);
            return count < 0 ? null : count;
        }
    }

    /// <summary>Returns the current diagnostics without reading the profile or waiting for the history gate.</summary>
    public HistoryPersistenceDiagnostics GetPersistenceDiagnostics()
    {
        var reading = Volatile.Read(ref _persistence);
        return new HistoryPersistenceDiagnostics(reading.Status,
            reading.SavedAt is { } savedAt ? Stopwatch.GetElapsedTime(savedAt) : null);
    }

    /// <summary>Publishes a complete diagnostics reading while the caller owns the history gate.</summary>
    private void PublishPersistence(HistoryPersistenceStatus status, long? savedAt = null) =>
        Volatile.Write(ref _persistence, new PersistenceReading(status, savedAt ?? _persistence.SavedAt));

    /// <summary>
    /// Prepares the profile directories when accessible and lets loading report files that cannot be read
    /// </summary>
    public HistoryStore()
    {
        try { AppDataPaths.EnsureCreated(); }
        catch (Exception ex) when (IsReadFailure(ex))
        {
            // Loading reports an inaccessible primary without preventing the panel from opening.
        }
    }

    /// <summary>
    /// Returns items whose stored payloads are currently available, using the last good copy if needed
    /// </summary>
    /// <param name="cancellationToken">Cancellation token for the serialized load</param>
    public async Task<IReadOnlyList<ClipItem>> LoadAsync(CancellationToken cancellationToken = default) =>
        (await LoadWithStatusAsync(cancellationToken).ConfigureAwait(false)).Items;

    /// <summary>
    /// Loads history under the process gate, records its write baseline, and reports when explicit restore is possible
    /// </summary>
    /// <param name="cancellationToken">Cancellation token for waiting on the gate and reading history</param>
    internal async Task<(IReadOnlyList<ClipItem> Items, HistoryLoadStatus Status, bool CanRestore)> LoadWithStatusAsync(
        CancellationToken cancellationToken)
    {
        await HistoryGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Volatile.Write(ref _unavailableImageCountAtLoad, -1);
            Volatile.Write(ref _unavailableImages, []);
            _restoreSnapshot = null;
            byte[]? primary = null;
            try
            {
                if (_baseline?.Hash is null)
                    Directory.CreateDirectory(RootDirectory);
                primary = await ReadFileAsync(AppDataPaths.HistoryFile, cancellationToken).ConfigureAwait(false);
                if (primary is null && IsUnexpectedMissingPrimary())
                {
                    return await TryLoadCopyAsync(canRestore: true, primary, cancellationToken).ConfigureAwait(false);
                }
                var document = primary is null ? new HistoryDocument() : Parse(primary);
                var visible = VisibleItems(document);
                _baseline = CacheBaseline(primary is null ? null : Sha256Hex(primary), document);
                _loadStatus = HistoryLoadStatus.Ready;
                Volatile.Write(ref _unavailableImageCountAtLoad, _unavailableImages.Length);
                PublishPersistence(HistoryPersistenceStatus.Ready);
                return (visible, _loadStatus, false);
            }
            catch (Exception ex) when (IsReadFailure(ex))
            {
                return await TryLoadCopyAsync(canRestore: ex is JsonException, primary, cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        finally
        {
            HistoryGate.Release();
        }
    }

    /// <summary>
    /// Reads the last good copy as a preview without writing the primary and records a restore identity only when permitted
    /// </summary>
    /// <param name="canRestore">Whether this primary failure permits an explicit restore</param>
    /// <param name="primary">Original primary bytes used to pin confirmation to the preview</param>
    /// <param name="cancellationToken">Cancellation token for reading the recovery file</param>
    private async Task<(IReadOnlyList<ClipItem> Items, HistoryLoadStatus Status, bool CanRestore)> TryLoadCopyAsync(
        bool canRestore, byte[]? primary, CancellationToken cancellationToken)
    {
        _loadStatus = HistoryLoadStatus.Unavailable;
        try
        {
            var raw = await ReadFileAsync(AppDataPaths.HistoryRecoveryFile, cancellationToken).ConfigureAwait(false);
            if (raw is not null)
            {
                var copy = Parse(raw);
                var visible = VisibleItems(copy);
                _loadStatus = HistoryLoadStatus.Recovered;
                if (canRestore)
                {
                    _restoreSnapshot = new RestoreSnapshot(primary is null ? null : Sha256Hex(primary),
                        CacheBaseline(Sha256Hex(raw), copy));
                }
                Volatile.Write(ref _unavailableImageCountAtLoad, _unavailableImages.Length);
                PublishPersistence(HistoryPersistenceStatus.RecoveryPreview);
                return (visible, _loadStatus, canRestore);
            }
        }
        catch (Exception error) when (IsReadFailure(error))
        {
            // The original primary remains untouched even if the copy is unreadable.
        }
        PublishPersistence(HistoryPersistenceStatus.LoadFailed);
        return ([], _loadStatus, false);
    }

    /// <summary>
    /// Builds the displayed list while retaining unavailable image items for later saves
    /// </summary>
    /// <param name="document">Parsed history whose image references should be checked</param>
    private IReadOnlyList<ClipItem> VisibleItems(HistoryDocument document)
    {
        var visible = new List<ClipItem>(document.Items.Count);
        var unavailable = new List<ClipItem>();
        foreach (var item in document.Items)
        {
            if (item.Type == ClipItemType.Image && (item.ImagePath is null || !File.Exists(item.ImagePath)))
                unavailable.Add(item);
            else
                visible.Add(item);
        }
        if (unavailable.Any(ClipQueueService.IsStaged))
        {
            // A legacy or missing rank must be resolved while both visible and unavailable
            // cards are still in their original file order.
            ClipQueueService.EnsurePositions(ClipQueueService.InStoredOrder(document.Items).ToArray());
        }
        Volatile.Write(ref _unavailableImages, unavailable.ToArray());
        return visible;
    }

    /// <summary>
    /// Classifies file access failures and invalid JSON as history read failures without catching cancellation
    /// </summary>
    /// <param name="error">Exception raised while reading or parsing the profile</param>
    private static bool IsReadFailure(Exception error) =>
        error is IOException or UnauthorizedAccessException or JsonException;

    /// <summary>
    /// Captures image references and removes loaded items from the retained format state
    /// </summary>
    /// <param name="hash">Hash of the primary or recovery bytes, if present</param>
    /// <param name="document">Parsed document whose item list is released after extracting paths</param>
    private static PrimaryBaseline CacheBaseline(string? hash, HistoryDocument document)
    {
        var imagePaths = GetImagePaths(document.Items);
        document.Items.Clear();
        return new PrimaryBaseline(hash, document, imagePaths);
    }

    /// <summary>
    /// Verifies the cached primary or establishes a baseline under the caller's history gate
    /// </summary>
    /// <param name="cancellationToken">Cancellation token for verifying or reading the primary</param>
    private async Task<PrimaryBaseline> ReadBaselineForSaveAsync(CancellationToken cancellationToken)
    {
        if (_baseline is { } baseline)
        {
            await VerifyPrimaryAsync(baseline.Hash, cancellationToken).ConfigureAwait(false);
            return baseline;
        }

        // A caller that has never loaded a snapshot can establish its base under HistoryGate.
        var bytes = await ReadFileAsync(AppDataPaths.HistoryFile, cancellationToken).ConfigureAwait(false);
        if (bytes is null && IsUnexpectedMissingPrimary())
            throw new IOException("The primary history file is missing.");

        var document = bytes is null ? new HistoryDocument() : Parse(bytes);
        return _baseline = CacheBaseline(bytes is null ? null : Sha256Hex(bytes), document);
    }

    /// <summary>
    /// Rejects a save if the current primary differs or a recovery file makes an absent primary ambiguous
    /// </summary>
    /// <param name="expectedHash">Expected primary hash, or null for a fresh profile</param>
    /// <param name="cancellationToken">Cancellation token for reading the current primary</param>
    private static async Task VerifyPrimaryAsync(string? expectedHash, CancellationToken cancellationToken)
    {
        var actualHash = await HashFileAsync(AppDataPaths.HistoryFile, cancellationToken).ConfigureAwait(false);
        if (actualHash != expectedHash || (actualHash is null && HasRecoveryData()))
            throw new IOException("The primary history file changed after it was loaded or saved.");
    }

    /// <summary>
    /// Streams a file into a SHA-256 digest and treats a missing plain path as absent
    /// </summary>
    /// <param name="path">Path whose on-disk contents are compared</param>
    /// <param name="cancellationToken">Cancellation token for the hashing read</param>
    private static async Task<string?> HashFileAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                bufferSize: 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
            return Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
        }
        catch (FileNotFoundException) when (new FileInfo(path).LinkTarget is null)
        {
            return null;
        }
    }

    /// <summary>
    /// Distinguishes a new profile from one whose primary disappeared while its baseline, recovery copy, or older images remain
    /// </summary>
    private bool IsUnexpectedMissingPrimary()
    {
        if (_baseline?.Hash is not null || HasRecoveryData())
            return true;
        if (_baseline is not null)
            return false;

        try
        {
            // A legacy profile can lose history.json before a recovery copy was ever made.
            return Directory.EnumerateFiles(ImagesDirectory, "*.png").Any(file =>
                !Path.GetFileName(file).StartsWith(SessionImagePrefix, StringComparison.Ordinal));
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
    }

    /// <summary>
    /// Checks for recovery data without making an interrupted clear eligible for automatic restore.
    /// </summary>
    private static bool HasRecoveryData() =>
        ReadAttributes(AppDataPaths.HistoryRecoveryFile) is not null || ReadAttributes(AppDataPaths.PendingHistoryClearFile) is not null;

    /// <summary>Reads path attributes and distinguishes missing paths from access failures.</summary>
    private static FileAttributes? ReadAttributes(string path)
    {
        try
        {
            return File.GetAttributes(path);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    /// <summary>
    /// Parses UTF-8 history directly and strictly decodes legacy BOM encodings
    /// </summary>
    /// <param name="bytes">Raw history file bytes including any encoding preamble</param>
    internal static HistoryDocument Parse(byte[] bytes)
    {
        // Files written by ClipboardPal use UTF-8. Retain the BOM encodings accepted by the
        // previous reader, but treat invalid bytes as damage instead of replacing their content.
        var encoding = HistoryUtf8;
        ReadOnlyMemory<byte> content = bytes;
        foreach (var candidate in HistoryByteOrderMarks)
        {
            if (!content.Span.StartsWith(candidate.Preamble))
            {
                continue;
            }
            content = content[candidate.Preamble.Length..];
            encoding = candidate;
            break;
        }
        try
        {
            if (encoding != HistoryUtf8)
            {
                return HistoryDocument.Parse(encoding.GetString(content.Span));
            }

            // JSON can skip comments and leave extension values undecoded. Validate every byte
            // before parsing so damaged text cannot be loaded or subsequently rewritten.
            HistoryUtf8.GetCharCount(content.Span);
            return HistoryDocument.Parse(content);
        }
        catch (DecoderFallbackException error) { throw new JsonException("History text encoding is invalid.", error); }
    }

    /// <summary>
    /// Reads a history file and recognizes only benign absence; inaccessible files and dangling links still fail
    /// </summary>
    /// <param name="path">Primary or recovery history path</param>
    /// <param name="cancellationToken">Cancellation token for the file read</param>
    private static async Task<byte[]?> ReadFileAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            return await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        }
        catch (FileNotFoundException)
        {
            // File.Exists also returns false for access errors, which must block rewriting.
            // An existing link with a missing target is likewise not a new profile.
            if (new FileInfo(path).LinkTarget is not null)
                throw;
            return null;
        }
        catch (DirectoryNotFoundException) when (path == AppDataPaths.HistoryRecoveryFile &&
                                                 Directory.Exists(AppDataPaths.Root))
        {
            return null;
        }
    }

    /// <summary>
    /// Restores only a still-current preview and serializes the operation with active history loads and saves
    /// </summary>
    /// <param name="cancellationToken">Cancellation token for the restore attempt</param>
    internal async Task<bool> RestoreAsync(CancellationToken cancellationToken)
    {
        await HistoryGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_restoreSnapshot is not { } expected)
                return false;

            var recovery = await ReadFileAsync(AppDataPaths.HistoryRecoveryFile, cancellationToken).ConfigureAwait(false);
            if (recovery is null || Sha256Hex(recovery) != expected.Recovery.Hash)
                return false;
            return await RestoreCoreAsync(expected, recovery, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            HistoryGate.Release();
        }
    }

    /// <summary>
    /// Stages the recovery bytes, preserves the original, and refuses to replace a primary that changed during restore
    /// </summary>
    /// <param name="expected">Identities captured during the restore preview</param>
    /// <param name="recovery">Recovery file bytes already checked against the preview hash</param>
    /// <param name="cancellationToken">Cancellation token for reads and staging before commit</param>
    private async Task<bool> RestoreCoreAsync(RestoreSnapshot expected, byte[] recovery, CancellationToken cancellationToken)
    {
        var primary = AppDataPaths.HistoryFile;
        var original = await ReadFileAsync(primary, cancellationToken).ConfigureAwait(false);
        if ((original is null ? null : Sha256Hex(original)) != expected.PrimaryHash)
            return false;

        var temporary = primary + ".tmp";
        var preserved = Path.Combine(AppDataPaths.BackupsDirectory, $"history-damaged-{Guid.NewGuid():N}.json");
        var movedOriginal = false;
        var restored = false;
        try
        {
            File.Delete(temporary);
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                             bufferSize: 4096, useAsync: true))
            {
                await stream.WriteAsync(recovery, cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }
            cancellationToken.ThrowIfCancellationRequested();

            if (original is not null)
            {
                // Move the file that actually occupies the primary path, then verify its bytes.
                // Even a concurrent external edit cannot be overwritten without a preserved copy.
                File.Move(primary, preserved, overwrite: false);
                movedOriginal = true;
                var archived = await File.ReadAllBytesAsync(preserved, CancellationToken.None).ConfigureAwait(false);
                if (Sha256Hex(archived) != expected.PrimaryHash)
                    return false;
            }
            File.Move(temporary, primary, overwrite: false);
            restored = true;
            _baseline = expected.Recovery;
            _restoreSnapshot = null;
            _loadStatus = HistoryLoadStatus.Ready;
            PublishPersistence(HistoryPersistenceStatus.Ready);
            return true;
        }
        finally
        {
            if (movedOriginal && !restored)
            {
                try { File.Move(preserved, primary, overwrite: false); }
                catch (Exception error) when (IsReadFailure(error))
                {
                    // Someone else may have recreated the primary. Keep both versions available.
                }
            }
            TryDeleteFile(temporary);
        }
    }

    /// <summary>
    /// Saves the supplied snapshot and maintains the managed recovery copy
    /// </summary>
    /// <param name="items">Items to serialize as the current history snapshot</param>
    /// <param name="cancellationToken">Cancellation token for the serialized write</param>
    public Task SaveAsync(IEnumerable<ClipItem> items, CancellationToken cancellationToken = default) =>
        SaveAsync(items.Select(static clip => new ClipPersistenceSnapshot(clip)), [], HistoryWriteMode.Update, cancellationToken);

    /// <summary>
    /// Serializes saves across store instances and stages the snapshot away from the calling thread
    /// </summary>
    /// <param name="items">Items to enumerate once the history gate is held</param>
    /// <param name="retiredImages">Current-session image paths eligible for removal after commit</param>
    /// <param name="mode">The approved scope determines which records and recovery copies survive.</param>
    /// <param name="cancellationToken">Cancellation token for gate acquisition and staging</param>
    /// <param name="unavailableSnapshot">Unavailable cards captured together with the UI snapshot, when supplied</param>
    internal async Task<bool> SaveAsync(IEnumerable<ClipPersistenceSnapshot> items, string[] retiredImages, HistoryWriteMode mode,
        CancellationToken cancellationToken, ClipPersistenceSnapshot[]? unavailableSnapshot = null)
    {
        await HistoryGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => SaveCoreAsync(items, retiredImages, mode, cancellationToken, unavailableSnapshot), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception error) when (_loadStatus == HistoryLoadStatus.Ready && IsReadFailure(error))
        {
            PublishPersistence(HistoryPersistenceStatus.WriteFailed);
            throw;
        }
        finally
        {
            HistoryGate.Release();
        }
    }

    /// <summary>
    /// Verifies the base, stages and commits history files, then sweeps eligible images and reports incomplete cleanup
    /// </summary>
    /// <param name="items">Items in the new history snapshot</param>
    /// <param name="retiredImages">Explicitly retired image paths from the current process</param>
    /// <param name="mode">Choose ordinary replacement, reviewed deletion or full profile clearing.</param>
    /// <param name="cancellationToken">Cancellation token observed before the commit starts</param>
    /// <param name="unavailableSnapshot">Unavailable cards captured together with the UI snapshot, when supplied</param>
    private async Task<bool> SaveCoreAsync(IEnumerable<ClipPersistenceSnapshot> items, string[] retiredImages, HistoryWriteMode mode,
        CancellationToken cancellationToken, ClipPersistenceSnapshot[]? unavailableSnapshot)
    {
        if (_loadStatus != HistoryLoadStatus.Ready)
            throw new IOException("History was unavailable at startup.");

        var baseline = await ReadBaselineForSaveAsync(cancellationToken).ConfigureAwait(false);
        var clearRecovery = mode == HistoryWriteMode.ClearAll;
        IEnumerable<ClipPersistenceSnapshot> snapshot = items as ClipPersistenceSnapshot[] ?? items.ToArray();
        if (clearRecovery)
        {
            // A card hidden at startup may have regained its PNG since loading.
            retiredImages = [.. retiredImages, .. baseline.ImagePaths];
        }
        else
        {
            var unavailable = unavailableSnapshot ?? Volatile.Read(ref _unavailableImages)
                .Select(static clip => new ClipPersistenceSnapshot(clip)).ToArray();
            if (unavailable.Length > 0)
            {
                // A missing PNG hides its card for this session. Retain its metadata for later loads.
                var included = snapshot.Select(static item => item.Id).ToHashSet();
                var retained = unavailable.Where(item => included.Add(item.Id)).ToArray();
                snapshot = snapshot.Concat(retained);
            }
        }
        var primary = AppDataPaths.HistoryFile;
        var recovery = AppDataPaths.HistoryRecoveryFile;
        var primaryTemp = primary + ".tmp";
        var recoveryTemp = recovery + ".tmp";
        try
        {
            // A stale temporary file is disposable. CreateNew never follows a link or truncates another file.
            File.Delete(primaryTemp);
            await using (var stream = new FileStream(primaryTemp, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                             bufferSize: 4096, useAsync: true))
            {
                await baseline.Format.WriteAsync(stream, snapshot, cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }
            if (!clearRecovery)
            {
                Directory.CreateDirectory(AppDataPaths.BackupsDirectory);
                File.Delete(recoveryTemp);
                File.Copy(primaryTemp, recoveryTemp);
            }
            var writtenHash = await HashFileAsync(primaryTemp, cancellationToken).ConfigureAwait(false)
                              ?? throw new IOException("The staged history file is missing.");
            // Staging a large snapshot takes time. Recheck the base before replacing either file.
            await VerifyPrimaryAsync(baseline.Hash, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            if (mode != HistoryWriteMode.Update)
            {
                CommitHistoryClear(primaryTemp, primary, recovery, AppDataPaths.PendingHistoryClearFile, baseline.Hash is not null);
            }
            else
            {
                File.Move(primaryTemp, primary, overwrite: baseline.Hash is not null);
            }
            // Advance the baseline even when the recovery update can still fail
            var imagePaths = snapshot.Where(static item => item.Type == ClipItemType.Image)
                .Select(static item => item.ImagePath).OfType<string>().ToArray();
            _baseline = new PrimaryBaseline(writtenHash, baseline.Format, imagePaths);
            baseline.Format.DiscardRemovedItemFields(snapshot);
            if (mode == HistoryWriteMode.Update)
            {
                File.Move(recoveryTemp, recovery, overwrite: true);
            }
            else if (mode == HistoryWriteMode.ClearSelection)
            {
                if (!TryInstallReviewedRecovery(recoveryTemp, recovery))
                {
                    return false;
                }
            }
            else
            {
                Volatile.Write(ref _unavailableImages, []);
                Volatile.Write(ref _unavailableImageCountAtLoad, 0);
            }
            PublishPersistence(HistoryPersistenceStatus.CleaningUp, Stopwatch.GetTimestamp());
        }
        finally
        {
            TryDeleteFile(primaryTemp);
            if (!clearRecovery)
            {
                TryDeleteFile(recoveryTemp);
            }
        }
        // Only a committed clear or a successfully replaced last-good copy can retire an interrupted clear.
        var recoveryCleaned = TryDeleteFile(AppDataPaths.PendingHistoryClearFile);
        if (clearRecovery)
        {
            recoveryCleaned = TryDeleteFile(recoveryTemp) && recoveryCleaned;
        }
        var cleaned = CleanupOrphanImages(snapshot, retiredImages) && recoveryCleaned;
        PublishPersistence(cleaned ? HistoryPersistenceStatus.Saved : HistoryPersistenceStatus.CleanupPending);
        return cleaned;
    }

    /// <summary>Install the reviewed survivors without overwriting an unexpected entry after primary commit.</summary>
    internal bool TryInstallReviewedRecovery(string recoveryTemp, string recovery)
    {
        try
        {
            File.Move(recoveryTemp, recovery, overwrite: false);
            return true;
        }
        catch (Exception error) when (IsReadFailure(error))
        {
            // The primary is committed. A normal retry must install the new recovery copy before sweeping images.
            PublishPersistence(HistoryPersistenceStatus.CleanupPending);
            return false;
        }
    }

    /// <summary>Quarantines the old copy before committing the clear and rolls it back if the primary move fails.</summary>
    /// <remarks>The caller holds the history gate and has verified the primary before entering this operation.</remarks>
    internal static void CommitHistoryClear(string primaryTemp, string primary, string recovery, string stagingFile,
        bool overwritePrimary)
    {
        var attributes = ReadAttributes(recovery);
        if (attributes.HasValue)
        {
            if ((attributes.Value & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            {
                throw new IOException("The history recovery path is not a plain file.");
            }
            // The profile gate admits one writer. Never overwrite another outstanding copy.
            File.Move(recovery, stagingFile, overwrite: false);
        }

        try
        {
            File.Move(primaryTemp, primary, overwrite: overwritePrimary);
        }
        catch (Exception error) when (IsReadFailure(error))
        {
            if (attributes.HasValue)
            {
                try { File.Move(stagingFile, recovery, overwrite: false); }
                catch (Exception rollbackError) when (IsReadFailure(rollbackError))
                {
                    // Leave the copy outside the restore path when rollback cannot safely put it back.
                }
            }
            throw;
        }
    }

    /// <summary>
    /// Collects persisted paths from image items for startup checks and later retirement
    /// </summary>
    /// <param name="items">Snapshot containing image references</param>
    private static string[] GetImagePaths(List<ClipItem> items) => items
        .Where(static item => item.Type == ClipItemType.Image).Select(static item => item.ImagePath).OfType<string>().ToArray();

    /// <summary>
    /// Ensures the image directory exists and returns a new PNG path marked with the current process prefix
    /// </summary>
    public string NewImagePath()
    {
        Directory.CreateDirectory(ImagesDirectory);
        return Path.Combine(ImagesDirectory, $"{SessionImagePrefix}{Guid.NewGuid():N}.png");
    }

    /// <summary>
    /// Attempts to remove the backing file only when the clip stores an image path
    /// </summary>
    /// <param name="item">Clip whose image file has been retired</param>
    public static void DeleteImage(ClipItem item)
    {
        if (item.Type == ClipItemType.Image && item.ImagePath is not null)
            TryDeleteFile(item.ImagePath);
    }

    /// <summary>
    /// Attempts cleanup without replacing the original work error with a file access failure
    /// </summary>
    /// <param name="path">Temporary or retired path to remove</param>
    private static bool TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Formats the standard SHA-256 digest of raw content as uppercase hexadecimal
    /// </summary>
    /// <param name="data">Raw file or fixture bytes to identify</param>
    public static string Sha256Hex(ReadOnlySpan<byte> data) =>
        Convert.ToHexString(SHA256.HashData(data));

    /// <summary>
    /// Hashes the UTF-8 representation of a string for a stable identifier
    /// </summary>
    /// <param name="text">Text whose bytes determine the identifier</param>
    public static string Sha256Text(string text) =>
        Sha256Hex(Encoding.UTF8.GetBytes(text));

    /// <summary>
    /// Sweeps unreferenced images from earlier runs and only explicitly retired images from this process
    /// </summary>
    /// <param name="items">Saved history snapshot whose file names remain protected</param>
    /// <param name="retiredImages">Full paths of current-session images that are safe to remove</param>
    private bool CleanupOrphanImages(IEnumerable<ClipPersistenceSnapshot> items, string[] retiredImages)
    {
        var used = items.Where(static item => item.ImagePath is not null)
            .Select(static item => Path.GetFileName(item.ImagePath!))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var retired = retiredImages.ToHashSet(OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal);
        var complete = true;
        try
        {
            foreach (var file in Directory.EnumerateFiles(ImagesDirectory, "*.png"))
            {
                var name = Path.GetFileName(file);
                // Fresh captures can write their PNG before their card reaches the UI.
                if (!used.Contains(name) &&
                    (!name.StartsWith(SessionImagePrefix, StringComparison.Ordinal) || retired.Contains(file)))
                {
                    try { File.Delete(file); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        complete = false;
                    }
                }
            }
        }
        catch (DirectoryNotFoundException)
        {
            // There are no images left to remove.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            complete = false;
        }
        return complete;
    }
}
