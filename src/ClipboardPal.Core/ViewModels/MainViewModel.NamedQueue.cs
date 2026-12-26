using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;

namespace ClipboardPal.Core.ViewModels;

public sealed partial class MainViewModel
{
    private IReadOnlyList<ClipItem>? _namedQueueItems;
    private bool _namedQueueStale;

    // Unlike a filter, the chosen destination for queue operations survives clearing
    // the query and hiding the panel. A new process starts with the original queue.
    public ClipList? NamedQueue { get; private set; }
    public Guid? NamedQueueId => NamedQueue?.Id;
    public bool IsNamedQueueSpace => IsQueueSpace && NamedQueue is not null;
    public bool ShowQueueToggle => !IsTrashSpace && !IsNamedQueueSpace;
    public bool NamedQueueNeedsReload => IsNamedQueueSpace && _namedQueueStale;
    public bool NamedQueueBusy => IsNamedQueueSpace && _activeMembershipChange is { IsCompleted: false };
    public string QueueTitle => IsNamedQueueSpace ? NamedQueue!.Name : _l10n["tab.queue"];
    public string QueueTabHint => IsNamedQueueSpace ? $"{QueueTitle}\n{_l10n["namedQueue.leave"]}" : _l10n["tip.queue.tab"];

    /// <summary>Projects once for the current queue revision, including across search snapshot batches.</summary>
    /// <returns>The main queue or the current named queue projected in membership order with configured source exclusions</returns>
    private IReadOnlyList<ClipItem> QueueItems()
    {
        if (NamedQueue is not { } list)
        {
            return _queue.Items;
        }
        if (_namedQueueItems is null)
        {
            var items = NamedQueueOrder.Project(list, Items);
            _namedQueueItems = _settings.HideExcludedAppHistory
                ? items.Where(item => !_settings.IsAppExcluded(item.SourceApp)).ToArray()
                : items;
        }
        return _namedQueueItems;
    }

    /// <summary>Releases references to removed cards and updates the header without eagerly rebuilding a hidden list.</summary>
    private void InvalidateQueueItems()
    {
        _namedQueueItems = null;
        if (NamedQueue is not null && IsQueueSpace && !_searchSuspended)
        {
            OnPropertyChanged(nameof(QueueCount));
            OnPropertyChanged(nameof(HasQueueItems));
            OnPropertyChanged(nameof(SpaceCount));
        }
    }

    /// <summary>Opens the selected definition with its own search inputs and preserves the other panel spaces.</summary>
    /// <param name="list">Named queue definition selected from the library</param>
    /// <returns>Whether the definition was accepted and the named queue opened</returns>
    public bool OpenNamedQueue(ClipList list)
    {
        if (_searchStopped || _searchSuspended || list.Kind != ClipListKind.Queue || list.Id == Guid.Empty)
        {
            return false;
        }
        SetQueue(list, resetQuery: true);
        return true;
    }

    /// <summary>Returns to the original queue without clearing its stored positions.</summary>
    public void LeaveNamedQueue()
    {
        if (NamedQueue is not null && !_searchStopped)
        {
            SetQueue(null, resetQuery: true);
        }
    }

    /// <summary>Switches explicitly to the original queue, including when a named queue is remembered in another tab.</summary>
    public void OpenMainQueueWorkspace()
    {
        if (!_searchStopped && !_searchSuspended)
        {
            LeaveNamedQueue();
            Space = PanelSpace.Queue;
        }
    }

    /// <summary>Reconciles committed library edits, including deletion and recovery from a conflicting save.</summary>
    /// <param name="lists">Latest committed definitions to reconcile with the selected queue</param>
    public void RefreshNamedQueue(IReadOnlyList<ClipList> lists)
    {
        ForgetRemovedWorkspaces(PanelSpace.Queue, lists);
        if (NamedQueue is not { } current || _searchStopped)
        {
            return;
        }
        var latest = lists.FirstOrDefault(list => list.Id == current.Id && list.Kind == ClipListKind.Queue);
        if (!_namedQueueStale && latest is not null && latest.Name == current.Name &&
            latest.ItemIds.SequenceEqual(current.ItemIds))
        {
            return;
        }
        SetQueue(latest, resetQuery: latest is null);
        if (latest is null)
        {
            _workspaceSearches.Remove((PanelSpace.Queue, current.Id));
        }
    }

    /// <summary>Keeps an outdated editor snapshot from silently re-enabling a previously consumed entry.</summary>
    public void RequireQueueReview()
    {
        if (NamedQueue is not null && !_searchStopped)
        {
            InvalidateFieldContext();
            _namedQueueStale = true;
            OnPropertyChanged(nameof(NamedQueueNeedsReload));
        }
    }

    /// <summary>Changes list identity independently of PanelSpace, cancelling any superseded search.</summary>
    /// <param name="next">Named definition to activate or null for the main queue</param>
    /// <param name="resetQuery">Whether to load the destination workspace's saved query and filters</param>
    private void SetQueue(ClipList? next, bool resetQuery)
    {
        InvalidateFieldContext();
        var previousId = NamedQueueId;
        var outgoing = IsQueueSpace ? _searchInputs :
            _searchBySpace.GetValueOrDefault(PanelSpace.Queue, SpaceSearchInputs.Empty);
        var inputs = resetQuery ? SearchForWorkspace(
            space: PanelSpace.Queue,
            previous: previousId,
            next: next?.Id,
            outgoing: outgoing) : outgoing;
        NamedQueue = next;
        _namedQueueItems = null;
        _namedQueueStale = false;
        if (IsQueueSpace)
        {
            CancelOutgoingSearch();
            ApplySearchInputs(
                inputs: inputs,
                refresh: true,
                clearOldResults: true,
                immediate: true);
        }
        else if (resetQuery)
        {
            _searchBySpace[PanelSpace.Queue] = inputs;
            if (next is not null)
            {
                Space = PanelSpace.Queue;
            }
        }
        OnPropertyChanged(nameof(NamedQueue));
        if (previousId != NamedQueueId)
        {
            OnPropertyChanged(nameof(NamedQueueId));
        }
        NotifyQueueContext();
    }

    /// <summary>Synchronizes tab labels, commands and ownership warnings on list or space changes.</summary>
    private void NotifyQueueContext()
    {
        OnPropertyChanged(nameof(IsNamedQueueSpace));
        OnPropertyChanged(nameof(ShowQueueToggle));
        OnPropertyChanged(nameof(QueueTitle));
        OnPropertyChanged(nameof(QueueTabHint));
        OnPropertyChanged(nameof(EmptyMessage));
        OnPropertyChanged(nameof(QueueCount));
        OnPropertyChanged(nameof(HasQueueItems));
        OnPropertyChanged(nameof(SpaceCount));
        OnPropertyChanged(nameof(ClearTooltip));
        OnPropertyChanged(nameof(DeleteTooltip));
        OnPropertyChanged(nameof(NamedQueueNeedsReload));
        OnPropertyChanged(nameof(NamedQueueBusy));
    }

    /// <summary>Moves only visible slots in the current revision. A superseded or hidden result cannot move.</summary>
    /// <param name="item">Visible clip to reposition</param>
    /// <param name="destinationIndex">Target index in the filtered result list</param>
    /// <param name="store">Store for the conditional queue update</param>
    /// <returns>Whether the reordered definition was saved</returns>
    public Task<bool> MoveNamedQueueAsync(ClipItem item, int destinationIndex, IClipListStore store)
    {
        var index = QueueResultIndex(item);
        if (!IsNamedQueueSpace || NamedQueue is not { } current || index < 0 ||
            NamedQueueOrder.Move(
                queue: current,
                visibleItems: FilteredItems,
                sourceIndex: index,
                destinationIndex: destinationIndex) is not { } next)
        {
            return Task.FromResult(false);
        }
        return SaveNamedQueueAsync(current, next, store);
    }

    /// <summary>Removes a visible membership without affecting history or the original queue.</summary>
    /// <param name="item">Visible clip whose membership should be removed</param>
    /// <param name="store">Store for the conditional queue update</param>
    /// <returns>Whether the removal was accepted and saved</returns>
    public Task<bool> RemoveNamedQueueMemberAsync(ClipItem item, IClipListStore store) =>
        IsNamedQueueSpace && NamedQueue is { } current && QueueResultIndex(item) >= 0
            ? ConsumeNamedQueueAsync(current, item, store)
            : Task.FromResult(false);

    /// <summary>
    /// Commits against the definition captured before dispatch. Posting may already have hidden
    /// the panel or changed the visible space. Never resolve a different queue from the UI here.
    /// </summary>
    /// <param name="original">Queue definition captured before the paste was dispatched</param>
    /// <param name="item">Clip whose ID should be removed from that definition</param>
    /// <param name="store">Store for the conditional queue update</param>
    /// <returns>Whether the removal from the captured queue was saved</returns>
    public Task<bool> ConsumeNamedQueueAsync(ClipList original, ClipItem item, IClipListStore store)
    {
        if (original.Kind != ClipListKind.Queue || !original.ItemIds.Contains(item.Id))
        {
            return Task.FromResult(false);
        }
        var next = original with { ItemIds = original.ItemIds.Where(id => id != item.Id).ToArray() };
        return SaveNamedQueueAsync(original, next, store);
    }

    /// <summary>Serializes direct changes with collection edits and the next library read.</summary>
    /// <param name="original">Expected queue revision before the edit</param>
    /// <param name="next">Replacement definition with the new member order</param>
    /// <param name="store">Store that writes the replacement if the revision still matches</param>
    /// <returns>Whether the edit was allowed and the store confirmed the save</returns>
    private Task<bool> SaveNamedQueueAsync(ClipList original, ClipList next, IClipListStore store)
    {
        if (_searchStopped || _cts.IsCancellationRequested ||
            (_namedQueueStale && ReferenceEquals(NamedQueue, original)))
        {
            return Task.FromResult(false);
        }
        return TrackMembershipAsync(PersistNamedQueueAsync(
            original: original,
            next: next,
            store: store,
            previous: _activeMembershipChange));
    }

    /// <summary>Preserves the newer disk revision on conflict. Never replay a paste to retry its queue write.</summary>
    /// <param name="original">Expected queue revision before the edit</param>
    /// <param name="next">Replacement definition to save</param>
    /// <param name="store">Store that compares and replaces the queue definition</param>
    /// <param name="previous">Optional membership operation to finish before writing</param>
    /// <returns>Whether the store confirmed the replacement</returns>
    private async Task<bool> PersistNamedQueueAsync(ClipList original, ClipList next, IClipListStore store,
        Task? previous)
    {
        var committed = false;
        // A posted paste still needs its membership write after a panel dismissal or
        // normal shutdown. DisposeHistoryAsync drains this bounded operation.
        using var request = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            if (previous is { IsCompleted: false })
            {
                await previous.WaitAsync(request.Token);
            }
            var result = await store.SaveAsync(original, next, request.Token);
            if (result.Status != ClipListStatus.Success)
            {
                return false;
            }
            committed = true;
            if (ReferenceEquals(NamedQueue, original) && !_searchStopped)
            {
                SetQueue(next, resetQuery: false);
            }
            return true;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            return false;
        }
        finally
        {
            if (!committed && ReferenceEquals(NamedQueue, original))
            {
                RequireQueueReview();
            }
        }
    }
}
