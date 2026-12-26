using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using ClipboardPal.Core.Models;

namespace ClipboardPal.Core.ViewModels;

/// <summary>Identifies the destructive bulk actions available outside the full profile clear in Settings.</summary>
public enum PanelClearScope { Unpinned, Trash }

public sealed partial class MainViewModel
{
    /// <summary>Runs a reversible action directly or offers a single-use confirmation for a permanent removal.</summary>
    /// <param name="fromTray">Tray clearing always targets unpinned history, independent of the last panel tab.</param>
    /// <param name="showConfirmation">Receives aggregate counts and a one-shot commit to invoke on the dispatcher.</param>
    /// <returns>False when the profile or the requested space does not allow this command.</returns>
    public bool RequestPanelClear(bool fromTray,
        Action<PanelClearScope, HistoryClearPreview, Func<Task<HistoryClearOutcome>>> showConfirmation)
    {
        if (!HistoryLoaded.IsCompletedSuccessfully || !CanStartHistoryClear ||
            !fromTray && (HasActiveCollection || IsNamedQueueSpace))
        {
            return false;
        }
        if (!fromTray && IsQueueSpace)
        {
            ClearUnpinned();
            return true;
        }

        var scope = !fromTray && IsTrashSpace ? PanelClearScope.Trash : PanelClearScope.Unpinned;
        if (scope == PanelClearScope.Unpinned && !_settings.SkipTrash)
        {
            ClearHistoryUnpinned();
            return true;
        }

        var selection = scope == PanelClearScope.Trash
            ? new HistoryClearSelection([], TrashItems, [])
            : new HistoryClearSelection(UnpinnedCards(), [], []);
        if (selection.Preview.Total > 0)
        {
            var used = false;
            showConfirmation(scope, selection.Preview, Commit);

            /// <summary>Never reuse consent after a refusal, or reinterpret a request in a different panel space.</summary>
            async Task<HistoryClearOutcome> Commit()
            {
                if (used)
                {
                    return HistoryClearOutcome.Stale;
                }
                used = true;
                if (!CanStartHistoryClear || !fromTray && (HasActiveCollection || IsNamedQueueSpace))
                {
                    return HistoryClearOutcome.Blocked;
                }
                var trash = scope == PanelClearScope.Trash;
                var targets = trash ? TrashItems.ToArray() : UnpinnedCards();
                if (trash
                    ? !IsTrashSpace || !selection.Matches([], targets, [])
                    : !_settings.SkipTrash || !fromTray && !IsHistorySpace || !selection.Matches(targets, [], []))
                {
                    return HistoryClearOutcome.Stale;
                }

                // A confirmed removal belongs to the profile even when the preview loses focus or closes.
                // Bound the wait for the local writer just like the immediate queue commit.
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                try
                {
                    return await StartHistoryClear(deadline.Token, targets.ToHashSet()).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested)
                {
                    return HistoryClearOutcome.Failed;
                }
            }
        }
        return true;
    }

    /// <summary>A panel filter is a view. History clearing always affects every unpinned, available card.</summary>
    private ClipItem[] UnpinnedCards() => Items.Where(static item => !item.IsPinned).ToArray();

    private long _mainQueueRevision;
    private PendingTrashMove? _pendingTrashMove;

    /// <summary>A posted paste consumes its own slot even if a concurrent tray move already unstaged the card.</summary>
    private void ConsumePendingQueueSlot(ClipItem item)
    {
        if (_pendingTrashMove is { } pending && item.IsInTrash &&
            pending.Cards.TryGetValue(item.Id, out var previous) && previous.Queued)
        {
            pending.Cards[item.Id] = previous with { Queued = false, StagedAt = null, Rank = null };
        }
    }

    /// <summary>Executes only a live trash action. Other transient messages never take the editor's undo shortcut.</summary>
    public bool TryUndoHistoryMove()
    {
        if (_pendingTrashMove is null || _searchStopped)
        {
            return false;
        }
        ToastAction();
        return true;
    }

    /// <summary>Retain only placement and staging metadata for the lifetime of the Undo action.</summary>
    private readonly record struct FormerPlacement(bool Pinned, bool Selected, bool Queued, DateTime? StagedAt, long? Rank);

    /// <summary>Tracks the original trash transition without retaining clipboard data, images or card references.</summary>
    private sealed class PendingTrashMove
    {
        internal readonly Dictionary<Guid, FormerPlacement> Cards;
        internal readonly Guid? Next;
        internal readonly Guid? Previous;
        internal long QueueRevision;

        /// <summary>Capture the order of the adjacent cards for an individual removal before the panel changes.</summary>
        internal PendingTrashMove(IReadOnlyList<ClipItem> items, IReadOnlyList<ClipItem> removed, int singleIndex = -1)
        {
            Cards = new(removed.Count);
            foreach (var item in removed)
            {
                Cards.Add(item.Id, new FormerPlacement(item.IsPinned, item.IsSelected, item.IsQueued,
                    item.QueuedAt, item.QueuePosition));
            }
            if (singleIndex >= 0)
            {
                Previous = singleIndex > 0 ? items[singleIndex - 1].Id : null;
                Next = singleIndex + 1 < items.Count ? items[singleIndex + 1].Id : null;
            }
        }
    }

    /// <summary>Publishes a replacement source once while preserving subscriptions held by comparison windows.</summary>
    private sealed class HistoryCollection : ObservableCollection<ClipItem>
    {
        /// <summary>Preserves the stable collection object and publishes the completed source in one notification.</summary>
        internal void ReplaceContents(IReadOnlyList<ClipItem> replacement)
        {
            CheckReentrancy();
            Items.Clear();
            foreach (var item in replacement)
            {
                Items.Add(item);
            }
            OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
            OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }
    }

    /// <summary>Clears unpinned history regardless of the visible tab. The tray always uses this scope.</summary>
    public void ClearHistoryUnpinned()
    {
        var targets = UnpinnedCards();
        if (targets.Length == 0)
        {
            return;
        }

        // Revoke native receipts before removing a single card, including a member of a named queue.
        InterruptFieldForClear();
        var move = _settings.SkipTrash ? null : new PendingTrashMove(Items, targets);
        var survivors = Items.Where(static item => item.IsPinned).ToArray();
        _queue.RemoveMany(targets.ToHashSet());
        var now = DateTime.Now;
        foreach (var item in targets)
        {
            ClearRemovedSelection(item);
            if (move is null)
            {
                RetireCard(item);
            }
            else
            {
                item.IsInTrash = true;
                item.TrashedAt = now;
            }
        }
        if (move is not null)
        {
            // Equal trash timestamps preserve the original display order on a later load.
            _trash.ReplaceContents([.. targets, .. TrashItems]);
        }
        // History publishes the refresh for all spaces, including an open trash tab during a tray action.
        _history.ReplaceContents(survivors);
        if (move is not null)
        {
            OfferHistoryUndo(move);
        }
        ScheduleSave();
    }

    /// <summary>Removes the entire visible trash store while retaining unavailable image records in the profile.</summary>
    private void EmptyTrash()
    {
        if (TrashItems.Count == 0)
        {
            return;
        }
        DismissHistoryUndo();
        foreach (var item in TrashItems)
        {
            ClearRemovedSelection(item);
            RetireCard(item);
        }
        TrashItems.Clear();
        ScheduleSave();
        RefreshFilter();
    }

    /// <summary>Disarms stale restores and releases file ownership after permanent removal.</summary>
    private void RetireCard(ClipItem item)
    {
        item.PropertyChanged -= OnClipChanged;
        item.IsInTrash = false;
        item.TrashedAt = null;
        RetireHistoryImage(item);
    }

    /// <summary>Prevents an outgoing selection from competing with a new one when the card returns.</summary>
    private void ClearRemovedSelection(ClipItem item)
    {
        if (item.IsSelected)
        {
            item.IsSelected = false;
            OnPropertyChanged(nameof(SelectedClip));
        }
        if (ReferenceEquals(_quickModeItem, item))
        {
            QuickModeReset();
        }
    }

    /// <summary>Offers the most recent move for a short interval. Permanent deletes never install an action.</summary>
    private void OfferHistoryUndo(PendingTrashMove move)
    {
        move.QueueRevision = _mainQueueRevision;
        ShowToast(string.Format(_l10n["toast.cleared"], move.Cards.Count), _l10n["toast.undo"], null,
            TimeSpan.FromSeconds(6));
        _pendingTrashMove = move;
    }

    /// <summary>A card that has left the trash can no longer be restored by this older action.</summary>
    private void ForgetTrashMove(ClipItem item)
    {
        if (_pendingTrashMove is not { } pending || !pending.Cards.Remove(item.Id))
        {
            return;
        }
        if (pending.Cards.Count == 0)
        {
            DismissToast();
        }
        else
        {
            RefreshHistoryUndo();
        }
    }

    /// <summary>Refreshes the count and language without extending the original deadline.</summary>
    private void RefreshHistoryUndo()
    {
        if (_pendingTrashMove is { } pending)
        {
            ToastMessage = string.Format(_l10n["toast.cleared"], pending.Cards.Count);
            ToastActionText = _l10n["toast.undo"];
        }
    }

    /// <summary>Releases only the deletion action, leaving unrelated messages intact.</summary>
    private void DismissHistoryUndo()
    {
        if (_pendingTrashMove is not null)
        {
            DismissToast();
        }
    }

    /// <summary>Restores only surviving cards, without evicting later copies or changing a subsequently edited queue.</summary>
    private void UndoHistoryMove(PendingTrashMove pending)
    {
        var free = Math.Max(0, Math.Max(0, _settings.MaxHistoryItems) - Items.Count);
        var current = _settings.SaveDuplicates ? null : Items.Where(static item => !string.IsNullOrEmpty(item.Hash))
            .Select(static item => (item.Type, item.Hash)).ToHashSet();
        var restored = new List<ClipItem>(Math.Min(pending.Cards.Count, free));
        var retained = new List<ClipItem>(TrashItems.Count);
        var requeued = new List<ClipItem>();
        ClipItem? selected = null;
        var queueChanged = false;
        foreach (var item in TrashItems)
        {
            if (!item.IsInTrash || !pending.Cards.TryGetValue(item.Id, out var previous) || restored.Count == free ||
                current?.Contains((item.Type, item.Hash)) == true)
            {
                retained.Add(item);
                continue;
            }

            item.IsInTrash = false;
            item.TrashedAt = null;
            item.IsSelected = false;
            if (previous.Selected)
            {
                selected = item;
            }
            if (previous.Pinned)
            {
                item.PropertyChanged -= OnClipChanged;
                item.IsPinned = true;
                Attach(item);
            }
            if (previous.Queued)
            {
                if (pending.QueueRevision == _mainQueueRevision)
                {
                    item.IsQueued = true;
                    item.QueuedAt = previous.StagedAt;
                    item.QueuePosition = previous.Rank;
                    requeued.Add(item);
                }
                else
                {
                    queueChanged = true;
                }
            }
            restored.Add(item);
        }
        if (restored.Count > 0)
        {
            var next = Items.ToList();
            next.InsertRange(RestorationIndex(next, pending, restored[0].IsPinned), restored);
            _trash.ReplaceContents(retained);
            _queue.Reinstate(requeued);
            _pendingUndoSelectionId = IsHistorySpace && !_searchSuspended && !_searchStopped && SelectedClip is null
                ? selected?.Id
                : null;
            _history.ReplaceContents(next);
            ScheduleSave();
        }
        if (restored.Count < pending.Cards.Count || queueChanged)
        {
            var message = restored.Count < pending.Cards.Count
                ? string.Format(_l10n["toast.undoPartial"], pending.Cards.Count - restored.Count)
                : _l10n["toast.queueEdited"];
            ShowToast(message, null, null, TimeSpan.FromSeconds(5));
        }
    }

    /// <summary>Uses the old neighbors for a single deletion and preserves the insertion side of newer copies.</summary>
    private int RestorationIndex(List<ClipItem> live, PendingTrashMove pending, bool pinned)
    {
        var boundary = FirstUnpinnedIndex();
        var start = pinned ? 0 : boundary;
        var end = pinned ? boundary : live.Count;
        if (pending.Next is { } next && live.FindIndex(item => item.Id == next) is var before && before >= 0)
        {
            return Math.Clamp(before, start, end);
        }
        if (pending.Previous is { } previous && live.FindIndex(item => item.Id == previous) is var after && after >= 0)
        {
            return Math.Clamp(after + 1, start, end);
        }
        return _settings.MoveRecentToTop ? end : start;
    }
}
