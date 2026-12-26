using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;

namespace ClipboardPal.Core.ViewModels;

public sealed partial class MainViewModel
{
    private Task<bool>? _activeMembershipChange;

    /// <summary>Keeps membership lookups independent of history size and leaves display order with history.</summary>
    /// <param name="list">Collection definition whose member IDs are captured for search</param>
    private sealed class CollectionScope(ClipList list)
    {
        private readonly HashSet<Guid> _members = new(list.ItemIds);
        internal ClipList List { get; } = list;

        /// <summary>Checks only the stable identifier, including after a trash restoration.</summary>
        /// <param name="id">Stable ID of a candidate clip</param>
        /// <returns>Whether the ID belongs to this collection</returns>
        internal bool Contains(Guid id) => _members.Contains(id);
    }

    public ClipList? ActiveCollection => _searchInputs.Collection?.List;
    public bool HasActiveCollection => ActiveCollection is not null;
    public string HistoryTabHint => ActiveCollection is { } list
        ? $"{list.Name}\n{_l10n["clipList.leave"]}" : _l10n["tab.history"];
    public string DeleteTooltip => _l10n[IsQueueSpace ? "tip.queue.remove" :
        HasActiveCollection ? "clipList.remove" : IsTrashSpace || _settings.SkipTrash ? "tip.delete" : "tip.trash.move"];

    private enum CollectionSearch
    {
        Reset,
        Restore,
        Inherit
    }

    /// <summary>Opens the collection with a fresh query and filters, as requested from the library.</summary>
    /// <param name="list">Library definition to open in History</param>
    /// <returns>Whether the collection was accepted and its search scope was applied</returns>
    public bool OpenCollection(ClipList list) => OpenCollection(list, restoreSearch: false);

    /// <summary>Opens a collection and optionally resumes its previous workspace search.</summary>
    /// <param name="list">Library definition to open in History</param>
    /// <param name="restoreSearch">Whether to restore this collection's saved workspace inputs</param>
    /// <returns>Whether the collection was accepted and its search scope was applied</returns>
    public bool OpenCollection(ClipList list, bool restoreSearch) =>
        list.Kind == ClipListKind.Collection && list.Id != Guid.Empty &&
        SwitchCollection(list, restoreSearch ? CollectionSearch.Restore : CollectionSearch.Reset);

    /// <summary>Switches explicitly to all history and restores its own search inputs.</summary>
    public void OpenHistoryWorkspace() => SwitchCollection(null, CollectionSearch.Restore);

    /// <summary>Returns to all history while retaining any search text and filters entered in the collection.</summary>
    public void LeaveCollection()
    {
        if (HasActiveCollection)
        {
            SwitchCollection(null, CollectionSearch.Inherit);
        }
    }

    /// <summary>Moves between history scopes without keeping superseded result snapshots.</summary>
    /// <param name="list">Collection to activate or null for all history</param>
    /// <param name="search">Policy for obtaining the incoming query and filters</param>
    /// <returns>Whether the history scope was applied</returns>
    private bool SwitchCollection(ClipList? list, CollectionSearch search)
    {
        if (_searchStopped || _searchSuspended)
        {
            return false;
        }
        var outgoing = Space == PanelSpace.History ? _searchInputs :
            _searchBySpace.GetValueOrDefault(PanelSpace.History, SpaceSearchInputs.Empty);
        var previousId = outgoing.Collection?.List.Id;
        var restored = SearchForWorkspace(
            space: PanelSpace.History,
            previous: previousId,
            next: list?.Id,
            outgoing: outgoing);
        var inputs = (search switch
        {
            CollectionSearch.Restore => restored,
            CollectionSearch.Inherit => outgoing,
            _ => SpaceSearchInputs.Empty
        }) with
        {
            Collection = list is null ? null : new CollectionScope(list)
        };
        if (Space == PanelSpace.History)
        {
            if (previousId != list?.Id)
            {
                CancelOutgoingSearch();
            }
            ApplySearchInputs(inputs);
        }
        else
        {
            _searchBySpace[PanelSpace.History] = inputs;
            Space = PanelSpace.History;
        }
        return true;
    }

    /// <summary>Applies confirmed edits to the live or remembered history filter without reopening a dismissed panel.</summary>
    /// <param name="lists">Latest committed list definitions, including any updated collection membership</param>
    public void RefreshCollections(IReadOnlyList<ClipList> lists)
    {
        ForgetRemovedWorkspaces(PanelSpace.History, lists);
        var current = Space == PanelSpace.History ? _searchInputs : _searchBySpace.GetValueOrDefault(PanelSpace.History);
        if (_searchStopped || current.Collection is not { List: var old })
        {
            return;
        }

        var replacement = lists.FirstOrDefault(list => list.Id == old.Id && list.Kind == ClipListKind.Collection);
        if (replacement is not null && old.Name == replacement.Name && old.ItemIds.SequenceEqual(replacement.ItemIds))
        {
            return;
        }

        var updated = current with { Collection = replacement is null ? null : new CollectionScope(replacement) };
        if (Space == PanelSpace.History)
        {
            if (replacement is null)
            {
                CancelOutgoingSearch();
            }
            ApplySearchInputs(updated);
        }
        else
        {
            _searchBySpace[PanelSpace.History] = updated;
        }
    }

    /// <summary>Removes membership only. A stale card, conflict or unavailable file can never fall through to history deletion.</summary>
    /// <param name="item">Visible clip whose membership should be removed</param>
    /// <param name="store">Store that persists the revision-checked membership change</param>
    /// <returns>Whether the removal was committed</returns>
    public Task<bool> RemoveCollectionMemberAsync(ClipItem item, IClipListStore store)
    {
        if (IsSearching || _searchStopped || _searchSuspended || _cts.IsCancellationRequested ||
            _activeMembershipChange is { IsCompleted: false } || !FilteredItems.Contains(item) ||
            _searchInputs.Collection is not { } current || !current.Contains(item.Id))
        {
            return Task.FromResult(false);
        }

        return TrackMembershipAsync(RemoveMemberAsync(
            scope: current,
            itemId: item.Id,
            store: store,
            cancellationToken: _cts.Token));
    }

    /// <summary>Keeps queue commands unavailable during any direct change to the shared list file.</summary>
    /// <param name="change">In-flight membership operation to expose through the busy state</param>
    /// <returns>The operation's success status</returns>
    private async Task<bool> TrackMembershipAsync(Task<bool> change)
    {
        _activeMembershipChange = change;
        OnPropertyChanged(nameof(NamedQueueBusy));
        try
        {
            return await change;
        }
        finally
        {
            if (ReferenceEquals(_activeMembershipChange, change))
            {
                _activeMembershipChange = null;
                OnPropertyChanged(nameof(NamedQueueBusy));
            }
        }
    }

    /// <summary>Commits against the displayed revision and never applies a late result to a newer library snapshot.</summary>
    /// <param name="scope">Collection revision captured when the removal was requested</param>
    /// <param name="itemId">ID to remove from that revision's membership</param>
    /// <param name="store">Store for the conditional membership save</param>
    /// <param name="cancellationToken">Cancellation token for the membership update</param>
    /// <returns>Whether the store confirmed the removal</returns>
    private async Task<bool> RemoveMemberAsync(CollectionScope scope, Guid itemId, IClipListStore store,
        CancellationToken cancellationToken)
    {
        using var request = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        request.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            var next = scope.List with { ItemIds = scope.List.ItemIds.Where(id => id != itemId).ToArray() };
            var result = await store.SaveAsync(scope.List, next, request.Token);
            if (result.Status != ClipListStatus.Success)
            {
                return false;
            }
            var current = Space == PanelSpace.History ? _searchInputs : _searchBySpace.GetValueOrDefault(PanelSpace.History);
            if (ReferenceEquals(current.Collection, scope))
            {
                RefreshCollections(result.Lists);
            }
            return true;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            return false;
        }
    }

    /// <summary>Guards newly added references so a sidecar cannot get ahead of the card's first persisted snapshot.</summary>
    /// <param name="store">Underlying store for the library editor</param>
    /// <param name="selected">Current card whose first persisted snapshot may be needed</param>
    /// <param name="pendingDispatch">Optional paste dispatch to await before the editor reads the library</param>
    /// <returns>A store wrapper that orders loads against pending changes and checks new references before saving</returns>
    public IClipListStore BindCollectionStore(IClipListStore store, ClipItem? selected, Task? pendingDispatch = null)
    {
        var pending = pendingDispatch is not null && _activeMembershipChange is { } change
            ? Task.WhenAll(pendingDispatch, change)
            : pendingDispatch ?? _activeMembershipChange;
        return new HistoryBoundStore(
            model: this,
            store: store,
            selected: selected,
            pendingChange: pending);
    }

    /// <summary>Defers any history flush until a user explicitly adds the selected card to a list.</summary>
    /// <param name="model">Model that owns live history and its persistence</param>
    /// <param name="store">Underlying library store</param>
    /// <param name="selected">Selected card that may be added by the editor</param>
    /// <param name="pendingChange">Optional pending work to finish before reading the library</param>
    private sealed class HistoryBoundStore(MainViewModel model, IClipListStore store, ClipItem? selected,
        Task? pendingChange) : IClipListStore
    {
        /// <inheritdoc />
        public async Task<ClipListResult> LoadAsync(CancellationToken cancellationToken = default)
        {
            // The editor can open immediately after a remove click. An earlier snapshot must never
            // reintroduce a removed member when that dialog closes.
            if (pendingChange is not null)
            {
                await pendingChange.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            return await store.LoadAsync(cancellationToken).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public Task<ClipListResult> DeleteAsync(ClipList expected, CancellationToken cancellationToken = default) =>
            store.DeleteAsync(expected, cancellationToken);

        /// <inheritdoc />
        public async Task<ClipListResult> SaveAsync(ClipList? expected, ClipList replacement,
            CancellationToken cancellationToken = default)
        {
            if (selected is not null && replacement.ItemIds.Contains(selected.Id) &&
                expected?.ItemIds.Contains(selected.Id) != true)
            {
                if (!await model.FlushForExportAsync(cancellationToken).ConfigureAwait(false))
                {
                    return new ClipListResult(ClipListStatus.Unavailable, []);
                }
                var present = false;
                await model.OnPersistenceUiAsync(() =>
                {
                    present = !model._cts.IsCancellationRequested && model.Items.Contains(selected) && !selected.IsInTrash;
                }).ConfigureAwait(false);
                if (!present)
                {
                    return new ClipListResult(ClipListStatus.Conflict, []);
                }
            }
            return await store.SaveAsync(expected, replacement, cancellationToken).ConfigureAwait(false);
        }
    }
}
