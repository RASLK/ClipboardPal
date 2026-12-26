using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;

namespace ClipboardPal.Core.ViewModels;

public sealed partial class MainViewModel
{
    private Task<bool>? _activeMembershipChange;

    /// <summary>Keeps membership lookups independent of history size and leaves display order with history.</summary>
    private sealed class CollectionScope(ClipList list)
    {
        private readonly HashSet<Guid> _members = new(list.ItemIds);
        internal ClipList List { get; } = list;

        /// <summary>Checks only the stable identifier, including after a trash restoration.</summary>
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
    public bool OpenCollection(ClipList list) => OpenCollection(list, restoreSearch: false);

    /// <summary>Opens a collection and optionally resumes its previous workspace search.</summary>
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
    private bool SwitchCollection(ClipList? list, CollectionSearch search)
    {
        if (_searchStopped || _searchSuspended)
        {
            return false;
        }
        var outgoing = Space == PanelSpace.History ? _searchInputs :
            _searchBySpace.GetValueOrDefault(PanelSpace.History, SpaceSearchInputs.Empty);
        var previousId = outgoing.Collection?.List.Id;
        var restored = SearchForWorkspace(PanelSpace.History, previousId, list?.Id, outgoing);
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
    public Task<bool> RemoveCollectionMemberAsync(ClipItem item, IClipListStore store)
    {
        if (IsSearching || _searchStopped || _searchSuspended || _cts.IsCancellationRequested ||
            _activeMembershipChange is { IsCompleted: false } || !FilteredItems.Contains(item) ||
            _searchInputs.Collection is not { } current || !current.Contains(item.Id))
        {
            return Task.FromResult(false);
        }

        return TrackMembershipAsync(RemoveMemberAsync(current, item.Id, store, _cts.Token));
    }

    /// <summary>Keeps queue commands unavailable during any direct change to the shared list file.</summary>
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
    public IClipListStore BindCollectionStore(IClipListStore store, ClipItem? selected, Task? pendingDispatch = null)
    {
        var pending = pendingDispatch is not null && _activeMembershipChange is { } change
            ? Task.WhenAll(pendingDispatch, change)
            : pendingDispatch ?? _activeMembershipChange;
        return new HistoryBoundStore(this, store, selected, pending);
    }

    /// <summary>Defers any history flush until a user explicitly adds the selected card to a list.</summary>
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
