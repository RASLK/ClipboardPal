using System.Text.Json;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using CommunityToolkit.Mvvm.Input;

namespace ClipboardPal.Core.ViewModels;

public sealed partial class MainViewModel
{
    private enum SaveOutcome { Failed, CleanupPending, Saved }

    private const int AutomaticSaveAttempts = 3;
    private readonly HashSet<string> _retiredImages = [];
    private readonly object _disposeLock = new();
    private HistoryLoadStatus _historyLoadStatus;
    private bool _saveFailed;
    private bool _restoreFailed;
    private long _historyRevision;
    private long _savedHistoryRevision;
    private long _historyWriteSequence;
    private Task? _historySaveLoop;
    private Task<SaveOutcome>? _activeWrite;
    private Task<HistoryClearOutcome>? _activeClear;
    private bool _clearingSelection;
    // Constructed on the dispatcher, never mutated after publication. Native paste callbacks can read its membership.
    private volatile HashSet<ClipItem>? _clearingItems;
    private Dictionary<ClipItem, (ClipItem Item, bool Archive)>? _recaptures;
    private bool _trimAfterClear;

    /// <summary>Invalidates previous storage measurements in any settings window open when the clear commits.</summary>
    public event Action? HistoryCleared;

    /// <summary>Blocks delivery of approved victims during the storage write, even if a platform is waiting for focus.</summary>
    public bool IsPendingHistoryRemoval(ClipItem item) => _clearingItems?.Contains(item) == true;

    private Task<bool>? _activeRestore;
    private Task? _disposeTask;

    public string? HistoryError => _restoreFailed ? _l10n["history.error.restore"] : _historyLoadStatus switch
    {
        HistoryLoadStatus.Unavailable => _l10n["history.error.load"],
        HistoryLoadStatus.Recovered => _l10n["history.error.recovered"],
        _ => _saveFailed ? _l10n["history.error.save"] : null
    };

    public bool CanRetryHistorySave => _historyLoadStatus == HistoryLoadStatus.Ready && _saveFailed;
    public bool CanRestoreHistory { get; private set; }

    /// <summary>Exposes the count from the loaded history without querying image paths again.</summary>
    public int? UnavailableImageCountAtLoad => _store.UnavailableImageCountAtLoad;

    /// <summary>Loads history and exposes the primary or recovery status to the panel.</summary>
    private async Task<IReadOnlyList<ClipItem>> LoadHistoryAsync(CancellationToken cancellationToken)
    {
        var result = await Task.Run(() => _store.LoadWithStatusAsync(cancellationToken), cancellationToken)
            .ConfigureAwait(true);
        _historyLoadStatus = result.Status;
        CanRestoreHistory = result.CanRestore;
        OnPropertyChanged(nameof(HistoryError));
        OnPropertyChanged(nameof(CanRestoreHistory));
        return result.Items;
    }

    /// <summary>Starts automatic writes once the primary history is safe to update.</summary>
    private void StartHistoryPersistence()
    {
        if (_historyLoadStatus == HistoryLoadStatus.Ready)
            _historySaveLoop = DebounceSaveLoopAsync(_cts.Token);
    }

    /// <summary>Queues an image path for cleanup after a successful history write.</summary>
    private void RetireHistoryImage(ClipItem item)
    {
        if (item.Type == ClipItemType.Image && item.ImagePath is { } path)
            _retiredImages.Add(path);
    }

    /// <summary>Marks the in-memory history revision as pending persistence.</summary>
    private void ScheduleSave() => Interlocked.Increment(ref _historyRevision);

    private bool HasUnsavedHistory => Interlocked.Read(ref _historyRevision) != Interlocked.Read(ref _savedHistoryRevision);

    /// <summary>Coalesces history edits and bounds automatic retries per revision.</summary>
    private async Task DebounceSaveLoopAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        long attemptedRevision = -1;
        var failedAttempts = 0;
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                var revision = Interlocked.Read(ref _historyRevision);
                if (revision != attemptedRevision)
                {
                    attemptedRevision = revision;
                    failedAttempts = 0;
                }
                if (HasUnsavedHistory && failedAttempts < AutomaticSaveAttempts &&
                    !await SaveLatestAsync(cancellationToken).ConfigureAwait(false))
                {
                    failedAttempts++;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Disposal owns the final flush after the debounce loop has stopped.
        }
    }

    /// <summary>Handles the retry action for saving pending history.</summary>
    [RelayCommand]
    private Task RetryHistoryAsync() => SaveNowAsync();

    /// <summary>Joins or starts the recovery operation once history initialization has completed.</summary>
    public async Task<bool> RestoreHistoryAsync()
    {
        await HistoryLoaded.ConfigureAwait(false);
        Task<bool> restore = Task.FromResult(false);
        await OnPersistenceUiAsync(() =>
        {
            if (!CanRestoreHistory || _cts.IsCancellationRequested)
                return;
            if (_activeRestore is not { IsCompleted: false })
                _activeRestore = RestoreHistoryCoreAsync(_cts.Token);
            restore = _activeRestore;
        }).ConfigureAwait(false);
        return await restore.ConfigureAwait(false);
    }

    /// <summary>Attempts recovery and enables persistence after a successful restore.</summary>
    private async Task<bool> RestoreHistoryCoreAsync(CancellationToken cancellationToken)
    {
        bool restored;
        try
        {
            restored = await Task.Run(() => _store.RestoreAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            restored = false;
        }

        await OnPersistenceUiAsync(() =>
        {
            _restoreFailed = !restored;
            if (restored)
            {
                _historyLoadStatus = HistoryLoadStatus.Ready;
                CanRestoreHistory = false;
                OnPropertyChanged(nameof(CanRestoreHistory));
                StartHistoryPersistence();
            }
            OnPropertyChanged(nameof(HistoryError));
        }).ConfigureAwait(false);
        return restored;
    }

    /// <summary>Saves the latest initialized history on explicit request.</summary>
    public async Task SaveNowAsync(CancellationToken cancellationToken = default)
    {
        await HistoryLoaded.WaitAsync(cancellationToken).ConfigureAwait(false);
        await SaveLatestAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Persists the latest readable snapshot before an export, even if post-write image cleanup is incomplete.</summary>
    public async Task<bool> FlushForExportAsync(CancellationToken cancellationToken)
    {
        await HistoryLoaded.WaitAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var outcome = await WriteLatestHistoryAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return outcome is SaveOutcome.Saved or SaveOutcome.CleanupPending;
    }

    /// <summary>Preserves the retry behavior of ordinary saves, including requests skipped during another operation.</summary>
    private async Task<bool> SaveLatestAsync(CancellationToken cancellationToken, bool duringShutdown = false)
    {
        var outcome = await WriteLatestHistoryAsync(cancellationToken, duringShutdown).ConfigureAwait(false);
        return outcome is null or SaveOutcome.Saved;
    }

    /// <summary>Submits a consistent UI snapshot to storage in the same dispatcher turn as its capture.</summary>
    private async Task<SaveOutcome?> WriteLatestHistoryAsync(CancellationToken cancellationToken, bool duringShutdown = false)
    {
        Task<SaveOutcome>? write = null;
        await OnPersistenceUiAsync(() =>
        {
            if (_historyLoadStatus != HistoryLoadStatus.Ready || _activeClear is { IsCompleted: false } ||
                (!duringShutdown && _cts.IsCancellationRequested))
                return;

            // Queue the write in the same UI turn as its snapshot, ahead of any later clear.
            var revision = Interlocked.Read(ref _historyRevision);
            var historyCount = Items.Count;
            var history = new ClipPersistenceSnapshot[historyCount + TrashItems.Count];
            CopyPersistenceSnapshots(Items, history.AsSpan(0, historyCount));
            CopyPersistenceSnapshots(TrashItems, history.AsSpan(historyCount));
            var hidden = _store.UnavailableImagesForQueue;
            ClipPersistenceSnapshot[] unavailable = hidden.Count == 0 ? [] : new ClipPersistenceSnapshot[hidden.Count];
            CopyPersistenceSnapshots(hidden, unavailable);
            write = _activeWrite = WriteHistoryAsync(history, [.. _retiredImages], revision,
                HistoryWriteMode.Update, cancellationToken, unavailable);
        }).ConfigureAwait(false);
        return write is null ? null : await write.ConfigureAwait(false);
    }

    /// <summary>Freezes a group of live cards into its assigned part of the save snapshot.</summary>
    private static void CopyPersistenceSnapshots(IReadOnlyList<ClipItem> items, Span<ClipPersistenceSnapshot> destination)
    {
        for (var index = 0; index < destination.Length; index++)
        {
            destination[index] = new ClipPersistenceSnapshot(items[index]);
        }
    }

    /// <summary>Obtains the complete scope only after history is ready and while no other clear owns the profile.</summary>
    internal async Task<HistoryClearSelection?> PreviewHistoryClearAsync(CancellationToken cancellationToken)
    {
        await HistoryLoaded.WaitAsync(cancellationToken).ConfigureAwait(false);
        HistoryClearSelection? selection = null;
        await OnPersistenceUiAsync(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (CanStartHistoryClear)
            {
                selection = new HistoryClearSelection(Items, TrashItems, _store.UnavailableImagesForQueue);
            }
        }).ConfigureAwait(false);
        return selection;
    }

    private bool CanStartHistoryClear => _historyLoadStatus == HistoryLoadStatus.Ready &&
        !_cts.IsCancellationRequested && _activeClear is not { IsCompleted: false };

    /// <summary>Checks and submits the approved selection in one UI turn. Stale consent never starts a write.</summary>
    internal async Task<HistoryClearOutcome> ClearReviewedHistoryAsync(HistoryClearSelection selection,
        CancellationToken cancellationToken)
    {
        Task<HistoryClearOutcome>? clear = null;
        var refusal = HistoryClearOutcome.Blocked;
        await OnPersistenceUiAsync(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!CanStartHistoryClear)
            {
                return;
            }
            if (!selection.Matches(Items, TrashItems, _store.UnavailableImagesForQueue))
            {
                refusal = HistoryClearOutcome.Stale;
                return;
            }
            clear = StartHistoryClear(cancellationToken);
        }).ConfigureAwait(false);
        return clear is null ? refusal : await clear.ConfigureAwait(false);
    }

    /// <summary>Joins or starts a confirmed clear of all currently loaded clip spaces.</summary>
    public async Task<bool> ClearAllHistoryAsync(CancellationToken cancellationToken = default)
    {
        await HistoryLoaded.WaitAsync(cancellationToken).ConfigureAwait(false);
        Task<HistoryClearOutcome>? clear = null;
        await OnPersistenceUiAsync(() =>
        {
            if (_historyLoadStatus != HistoryLoadStatus.Ready || _cts.IsCancellationRequested)
            {
                return;
            }
            if (_activeClear is { IsCompleted: false } pending)
            {
                // A scoped tray action cannot satisfy a caller requesting a full profile clear.
                clear = _clearingSelection ? null : pending;
                return;
            }
            clear = StartHistoryClear(cancellationToken);
        }).ConfigureAwait(false);
        return clear is not null && await clear.ConfigureAwait(false) == HistoryClearOutcome.Saved;
    }

    /// <summary>Revoke pending field receipts before snapshotting the confirmed cards.</summary>
    private Task<HistoryClearOutcome> StartHistoryClear(CancellationToken cancellationToken, HashSet<ClipItem>? selection = null)
    {
        InterruptFieldForClear();
        _clearingSelection = selection is not null;
        return _activeClear = CommitClearAsync(selection, cancellationToken);
    }

    /// <summary>Persist the reviewed survivors before removing any cards from the UI or queue.</summary>
    private async Task<HistoryClearOutcome> CommitClearAsync(HashSet<ClipItem>? selection, CancellationToken cancellationToken)
    {
        var removed = selection ?? Items.Concat(TrashItems).ToHashSet();
        _clearingItems = removed;
        var full = selection is null;
        var mode = full ? HistoryWriteMode.ClearAll : HistoryWriteMode.ClearSelection;
        var hidden = _store.UnavailableImagesForQueue;
        ClipPersistenceSnapshot[] survivors = full ? [] : Items.Concat(TrashItems)
            .Where(item => !removed.Contains(item)).Select(static item => new ClipPersistenceSnapshot(item)).ToArray();
        ClipPersistenceSnapshot[] unavailable = full ? [] : hidden.Select(static item => new ClipPersistenceSnapshot(item)).ToArray();
        // A cleanup retry needs paths to missing-image records only when they were also approved for removal.
        var retiredCards = full ? removed.Concat(hidden) : removed;
        string[] retired = [.. _retiredImages, .. retiredCards
            .Where(static item => item.Type == ClipItemType.Image && item.ImagePath is not null)
            .Select(static item => item.ImagePath!)];
        var revision = Interlocked.Read(ref _historyRevision);
        var outcome = SaveOutcome.Failed;
        try
        {
            outcome = await WriteHistoryAsync(survivors, retired, revision, mode, cancellationToken, unavailable).ConfigureAwait(false);
        }
        finally
        {
            // Complete captures on the same dispatcher even after cancellation or an unsuccessful write.
            await OnPersistenceUiAsync(() => FinishHistoryClear(removed, retired, outcome)).ConfigureAwait(false);
        }
        return outcome switch
        {
            SaveOutcome.Saved => HistoryClearOutcome.Saved,
            SaveOutcome.CleanupPending => HistoryClearOutcome.CleanupPending,
            _ => HistoryClearOutcome.Failed
        };
    }

    /// <summary>Retain the original cards on failure, then deduplicate new captures against the surviving history.</summary>
    private void FinishHistoryClear(HashSet<ClipItem> removed, string[] retired, SaveOutcome outcome)
    {
        if (outcome != SaveOutcome.Failed)
        {
            if (_pendingTrashMove is { } undo)
            {
                // A partial clear must leave unrelated trash moves available for undo.
                foreach (var item in removed)
                {
                    undo.Cards.Remove(item.Id);
                }
                if (undo.Cards.Count == 0)
                {
                    DismissHistoryUndo();
                }
                else
                {
                    RefreshHistoryUndo();
                }
            }
            RemoveClearedItems(_trash, removed);
            RemoveClearedItems(_history, removed);
            if (FilteredItems.Any(removed.Contains))
            {
                // A suspended or asynchronously filtered page may still hold some reviewed entries.
                SyncFiltered(FilteredItems.Where(item => !removed.Contains(item)).ToList());
            }
            foreach (var item in removed)
            {
                ClearRemovedSelection(item);
                item.PropertyChanged -= OnClipChanged;
                // A stale Restore command must never reinsert a permanently cleared card.
                item.IsInTrash = false;
                item.TrashedAt = null;
            }
            _queue.RemoveMany(removed);
            if (outcome == SaveOutcome.CleanupPending)
            {
                _retiredImages.UnionWith(retired);
                ScheduleSave();
            }
            else if (Items.Count == 0 && TrashItems.Count == 0 && _retiredImages.Count == 0)
            {
                // A new capture already deleted during the write may still own a PNG outside this snapshot.
                Interlocked.Exchange(ref _savedHistoryRevision, Interlocked.Read(ref _historyRevision));
            }
        }

        _clearingItems = null;
        var recaptures = _recaptures;
        _recaptures = null;
        if (recaptures is not null)
        {
            // Apply capacity once, after all duplicate timestamps and quick slots have been reconciled.
            _trimAfterClear = true;
            foreach (var (item, archive) in recaptures.Values)
            {
                AddAcceptedCapture(item, archive, delayed: true);
            }
        }
        if (_trimAfterClear)
        {
            _trimAfterClear = false;
            TrimOverflow();
        }
        if (outcome != SaveOutcome.Failed)
        {
            RefreshFilter();
            HistoryCleared?.Invoke();
        }
    }

    /// <summary>Hold only matching captures while their earlier occurrences still await a clear decision.</summary>
    private void HoldRecapture(ClipItem existing, ClipItem item, bool archive)
    {
        _recaptures ??= [];
        if (_recaptures.TryGetValue(existing, out var previous))
        {
            // Keep at most one independent capture per confirmed duplicate, including its own fresh PNG.
            archive |= previous.Archive;
            if (previous.Item.Type == ClipItemType.Image && previous.Item.ImagePath != item.ImagePath)
            {
                HistoryStore.DeleteImage(previous.Item);
            }
        }
        _recaptures[existing] = (item, archive);
    }

    /// <summary>Removes only clips in the persisted clear snapshot, preserving later captures.</summary>
    private static void RemoveClearedItems(HistoryCollection items, HashSet<ClipItem> removed)
    {
        var remaining = items.Where(item => !removed.Contains(item)).ToArray();
        if (remaining.Length != items.Count)
        {
            items.ReplaceContents(remaining);
        }
    }

    /// <summary>Writes a history snapshot and applies revision and cleanup results in dispatcher order.</summary>
    private async Task<SaveOutcome> WriteHistoryAsync(ClipPersistenceSnapshot[] snapshot, string[] retired, long revision,
        HistoryWriteMode mode, CancellationToken cancellationToken, ClipPersistenceSnapshot[]? unavailable = null)
    {
        var sequence = ++_historyWriteSequence;
        SaveOutcome outcome;
        try
        {
            var cleaned = await _store.SaveAsync(snapshot, retired, mode, cancellationToken, unavailable).ConfigureAwait(false);
            outcome = cleaned ? SaveOutcome.Saved : SaveOutcome.CleanupPending;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            outcome = SaveOutcome.Failed;
        }

        var saved = outcome == SaveOutcome.Saved;
        await OnPersistenceUiAsync(() =>
        {
            if (saved)
            {
                _retiredImages.ExceptWith(retired);
                var latest = Math.Max(Interlocked.Read(ref _savedHistoryRevision), revision);
                Interlocked.Exchange(ref _savedHistoryRevision, latest);
            }
            if (sequence == _historyWriteSequence && _saveFailed == saved)
            {
                _saveFailed = !saved;
                OnPropertyChanged(nameof(HistoryError));
                OnPropertyChanged(nameof(CanRetryHistorySave));
            }
        }).ConfigureAwait(false);
        return outcome;
    }

    /// <summary>Runs a persistence state change on the dispatcher or inline when already on it.</summary>
    private Task OnPersistenceUiAsync(Action action)
    {
        if (!_dispatcher.CheckAccess())
            return _dispatcher.InvokeAsync(action);
        action();
        return Task.CompletedTask;
    }

    /// <summary>Shares one shutdown and final persistence operation among disposal callers.</summary>
    public ValueTask DisposeAsync()
    {
        lock (_disposeLock)
            return new ValueTask(_disposeTask ??= DisposeHistoryAsync());
    }

    /// <summary>Stops searches and background saves, then flushes pending history before releasing subscriptions.</summary>
    private async Task DisposeHistoryAsync()
    {
        try
        {
            // The collections initially hold placeholders and may not be snapshotted before startup completes.
            await HistoryLoaded.ConfigureAwait(true);
            await OnPersistenceUiAsync(() =>
            {
                CancelPendingSearch();
                DismissToast();
            }).ConfigureAwait(true);
            await _cts.CancelAsync().ConfigureAwait(true);
            if (_activeRestore is { IsCompleted: false } restoring)
                await restoring.ConfigureAwait(true);
            if (_historySaveLoop is not null)
                await _historySaveLoop.ConfigureAwait(true);
            try
            {
                await Task.WhenAll(
                    _activeMembershipChange is { IsCompleted: false } membership ? membership : Task.CompletedTask,
                    _activeClear is { IsCompleted: false } clearing ? clearing : Task.CompletedTask,
                    _activeWrite is { IsCompleted: false } writing ? writing : Task.CompletedTask).ConfigureAwait(true);
            }
            catch (OperationCanceledException) { }
            if (HasUnsavedHistory)
                await SaveLatestAsync(CancellationToken.None, duringShutdown: true).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                await OnPersistenceUiAsync(DetachPanelEvents).ConfigureAwait(false);
            }
            finally
            {
                _cts.Dispose();
            }
        }
    }
}
