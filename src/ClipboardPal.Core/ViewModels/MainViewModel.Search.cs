using System.Collections;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ClipboardPal.Core.ViewModels;

public sealed partial class MainViewModel
{
    private const int SearchSnapshotBatchSize = 512;
    private const int SearchSnapshotBatchesPerTurn = 4;
    // Cover the UI's 1,000-row limit without retaining buffers from larger configured pages.
    private const int MaxReusablePageCapacity = 1024;
    private static readonly TimeSpan SearchDelay = TimeSpan.FromMilliseconds(25);
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan RegexSearchBudget = TimeSpan.FromSeconds(1);
    internal TimeProvider RegexClock { get; init; } = TimeProvider.System;
    private readonly HashSet<ClipItem> _syncKeep = new(ReferenceEqualityComparer.Instance as IEqualityComparer<ClipItem>);
    private readonly Dictionary<PanelSpace, SpaceSearchInputs> _searchBySpace = [];
    private readonly Dictionary<(PanelSpace Space, Guid? ListId), SpaceSearchInputs> _workspaceSearches = [];
    private SpaceSearchInputs _searchInputs = SpaceSearchInputs.Empty;
    private CancellationTokenSource? _pendingSearch;
    private TaskCompletionSource? _searchCompletion;
    private List<List<SearchEntry>>? _searchSnapshot;
    private List<ClipItem>? _unfilteredPageBuffer;
    private HashSet<Guid>? _hiddenResultIds;
    private Guid? _pendingUndoSelectionId;
    private long _searchScheduledAt;
    private bool _searchScheduledImmediately;
    private bool _searchSuspended;
    private bool _searchStopped;
    private bool _syncingResults;
    private (bool PreserveDebounce, bool ClearOldResults, bool Immediate)? _deferredSearch;

    [ObservableProperty]
    private bool _searchHasError;

    [ObservableProperty]
    private bool _isSearching;

    public SearchHighlights? Highlights { get; private set; }

    /// <summary>The query. A single update from empty to multiple meaningful characters starts without the typing debounce.</summary>
    public string SearchText
    {
        get => _searchInputs.Text;
        set
        {
            var text = value ?? string.Empty;
            if (text == _searchInputs.Text)
            {
                return;
            }
            var immediate = string.IsNullOrEmpty(_searchInputs.Text) && text.Length > 1 && !string.IsNullOrWhiteSpace(text);
            ApplySearchInputs(_searchInputs with { Text = text, RegexOverride = null, CaseSensitiveOverride = null },
                immediate: immediate);
        }
    }

    public string? SearchSource
    {
        get => _searchInputs.Source;
        set => ApplySearchInputs(_searchInputs with { Source = value });
    }

    public ClipItemType? SearchType
    {
        get => _searchInputs.Type;
        set => ApplySearchInputs(_searchInputs with { Type = value });
    }

    public bool SearchPinnedOnly
    {
        get => _searchInputs.PinnedOnly;
        set => ApplySearchInputs(_searchInputs with { PinnedOnly = value });
    }

    public bool SearchTodayOnly
    {
        get => _searchInputs.TodayOnly;
        set => ApplySearchInputs(_searchInputs with { TodayOnly = value });
    }

    public bool UseRegex
    {
        get => _searchInputs.RegexOverride ?? _settings.SearchUseRegex;
        set
        {
            if (_settings.SearchUseRegex == value)
            {
                ResetSavedSearchMatchingMode(regex: true);
            }
            else
            {
                _settings.SearchUseRegex = value;
                if (_startupCaptures is not null && !ResetSavedSearchMatchingMode(regex: true))
                {
                    OnPropertyChanged();
                    RequestSearch();
                }
            }
        }
    }

    /// <summary>Starts a new panel session, clearing queries and applying the preference for retained filters.</summary>
    /// <param name="rememberCardPosition">Whether to retain filter controls across panel sessions</param>
    public void PrepareSearchForPanelOpen(bool rememberCardPosition)
    {
        var history = _searchBySpace.GetValueOrDefault(PanelSpace.History);
        if (rememberCardPosition)
        {
            foreach (var space in _searchBySpace.Keys.ToArray())
            {
                _searchBySpace[space] = WithoutSearchText(_searchBySpace[space]);
            }
            foreach (var key in _workspaceSearches.Keys.ToArray())
            {
                _workspaceSearches[key] = WithoutSearchText(_workspaceSearches[key]);
            }
        }
        else
        {
            _searchBySpace.Clear();
            _workspaceSearches.Clear();
            if (Space != PanelSpace.History && history.Collection is not null)
            {
                _searchBySpace[PanelSpace.History] = SpaceSearchInputs.Empty with { Collection = history.Collection };
            }
        }

        _searchSuspended = false;
        _hiddenResultIds = null;
        InvalidateQueueItems();
        _searchSnapshot = null;
        var inputs = rememberCardPosition ? WithoutSearchText(_searchInputs) :
            SpaceSearchInputs.Empty with { Collection = _searchInputs.Collection };
        ApplySearchInputs(inputs, refresh: true);
    }

    /// <summary>Clears the query and its saved matching modes while keeping remembered filter controls.</summary>
    /// <param name="inputs">Workspace inputs whose text and matching overrides should be cleared</param>
    /// <returns>Inputs with the existing filter controls and collection scope preserved</returns>
    private static SpaceSearchInputs WithoutSearchText(SpaceSearchInputs inputs) =>
        inputs with { Text = string.Empty, RegexOverride = null, CaseSensitiveOverride = null };

    /// <summary>Keeps transient inputs separate from the current revision of a list's membership.</summary>
    /// <param name="space">Panel space whose workspace inputs are being switched</param>
    /// <param name="previous">Outgoing list ID or null for the default workspace</param>
    /// <param name="next">Incoming list ID or null for the default workspace</param>
    /// <param name="outgoing">Current inputs to remember for the outgoing workspace</param>
    /// <returns>The outgoing inputs when the identity is unchanged, otherwise the remembered inputs or empty defaults</returns>
    private SpaceSearchInputs SearchForWorkspace(PanelSpace space, Guid? previous, Guid? next, SpaceSearchInputs outgoing)
    {
        if (previous == next)
        {
            return outgoing;
        }
        _workspaceSearches[(space, previous)] = outgoing with { Collection = null };
        return _workspaceSearches.GetValueOrDefault((space, next), SpaceSearchInputs.Empty);
    }

    /// <summary>Releases saved input for lists that have been deleted from the library.</summary>
    /// <param name="space">Space whose remembered list inputs should be pruned</param>
    /// <param name="lists">Latest committed library definitions used to identify removed IDs</param>
    private void ForgetRemovedWorkspaces(PanelSpace space, IReadOnlyList<ClipList> lists)
    {
        foreach (var key in _workspaceSearches.Keys.ToArray())
        {
            if (key.Space == space && key.ListId is { } id && !lists.Any(list => list.Id == id))
            {
                _workspaceSearches.Remove(key);
            }
        }
    }

    /// <summary>Cancels publication and search waiters while the panel is hidden.</summary>
    public void SuspendSearchForPanelHide()
    {
        _searchSuspended = true;
        _deferredSearch = null;
        _hiddenResultIds = null;
        _namedQueueItems = null;
        InvalidatePendingSearch();
        _searchSnapshot = null;
        _unfilteredPageBuffer = null;
        FinishSearch(canceled: true);
    }

    /// <summary>Saves the outgoing inputs and switches the search to the incoming space in one request.</summary>
    /// <param name="previous">Space whose current inputs should be saved</param>
    /// <param name="current">Space whose inputs should be restored and searched</param>
    private void ChangeSearchSpace(PanelSpace previous, PanelSpace current)
    {
        _searchBySpace[previous] = _searchInputs;
        CancelOutgoingSearch();
        ApplySearchInputs(_searchBySpace.GetValueOrDefault(current, SpaceSearchInputs.Empty),
            refresh: true, clearOldResults: true);
    }

    /// <summary>Ends both the previous scan and its waiters before publishing a different list.</summary>
    private void CancelOutgoingSearch()
    {
        InvalidatePendingSearch();
        _searchCompletion?.TrySetCanceled();
        _searchCompletion = null;
        _searchSnapshot = null;
        QuickModeReset();
    }

    /// <summary>Applies all search inputs before updating results or notifying a binding.</summary>
    /// <param name="inputs">Query, filters, matching overrides and collection scope to apply together</param>
    /// <param name="refresh">Whether to request search even when the input values are unchanged</param>
    /// <param name="clearOldResults">Whether to clear the previous page when an asynchronous search starts</param>
    /// <param name="immediate">Whether to skip the typing debounce when starting the request</param>
    private void ApplySearchInputs(SpaceSearchInputs inputs, bool refresh = false, bool clearOldResults = false,
        bool immediate = false)
    {
        var previous = _searchInputs;
        if (!refresh && previous == inputs)
        {
            return;
        }

        _pendingUndoSelectionId = null;
        var collectionChanged = previous.Collection != inputs.Collection;
        if (collectionChanged)
        {
            // Membership is applied while building the snapshot. Never reuse one from another scope.
            _searchSnapshot = null;
        }
        _searchInputs = inputs;
        if (previous != inputs)
        {
            QuickModeReset();
        }
        RequestSearch(clearOldResults: clearOldResults || collectionChanged, immediate: immediate || collectionChanged);

        if (collectionChanged)
        {
            OnPropertyChanged(nameof(ActiveCollection));
            OnPropertyChanged(nameof(HasActiveCollection));
            OnPropertyChanged(nameof(HistoryTabHint));
            OnPropertyChanged(nameof(HasFilters));
            OnPropertyChanged(nameof(ClearTooltip));
            OnPropertyChanged(nameof(DeleteTooltip));
        }

        if (previous.Text != inputs.Text)
        {
            OnPropertyChanged(nameof(SearchText));
        }
        if (previous.Source != inputs.Source)
        {
            OnPropertyChanged(nameof(SearchSource));
        }
        if (previous.Type != inputs.Type)
        {
            OnPropertyChanged(nameof(SearchType));
        }
        if (previous.PinnedOnly != inputs.PinnedOnly)
        {
            OnPropertyChanged(nameof(SearchPinnedOnly));
        }
        if (previous.TodayOnly != inputs.TodayOnly)
        {
            OnPropertyChanged(nameof(SearchTodayOnly));
        }
        if (previous.RegexOverride != inputs.RegexOverride || previous.CaseSensitiveOverride != inputs.CaseSensitiveOverride)
        {
            OnPropertyChanged(nameof(UseRegex));
        }
    }

    /// <summary>Stores the filter controls and search field for a single panel space in memory.</summary>
    /// <param name="Text">Raw query text from the search field</param>
    /// <param name="Source">Source application to match by name ignoring case, or null for any source</param>
    /// <param name="Type">Selected clip type or null for any type</param>
    /// <param name="PinnedOnly">Whether to restrict the results to pinned clips</param>
    /// <param name="TodayOnly">Whether to restrict the results to the current local date</param>
    /// <param name="RegexOverride">Saved regular-expression mode or null to use the application setting</param>
    /// <param name="CaseSensitiveOverride">Saved case-sensitivity mode or null to use the application setting</param>
    /// <param name="Collection">Manual collection scope or null to leave history unrestricted by membership</param>
    private readonly record struct SpaceSearchInputs(string Text, string? Source, ClipItemType? Type, bool PinnedOnly,
        bool TodayOnly, bool? RegexOverride = null, bool? CaseSensitiveOverride = null, CollectionScope? Collection = null)
    {
        public static SpaceSearchInputs Empty { get; } = new(
            Text: string.Empty,
            Source: null,
            Type: null,
            PinnedOnly: false,
            TodayOnly: false);
    }

    /// <summary>Returns a sorted list of unique source applications visible in the active space.</summary>
    /// <returns>Distinct nonblank source names from the current scope in case-insensitive ascending order</returns>
    public IReadOnlyList<string> GetSearchSources() =>
        [.. SearchItems().Where(IsVisibleInSearch).Select(item => item.SourceApp)
            .OfType<string>().Where(source => !string.IsNullOrWhiteSpace(source))
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)];

    /// <summary>Waits until the current search settles, with independent cancellation for the caller.</summary>
    /// <param name="cancellationToken">Cancellation token for this wait, independent of the search request</param>
    public Task AwaitSearchAsync(CancellationToken cancellationToken = default) =>
        (_searchCompletion?.Task ?? Task.CompletedTask).WaitAsync(cancellationToken);

    /// <summary>Invalidates the search snapshot and refreshes the current query without extending its debounce.</summary>
    public void RefreshFilter()
    {
        _searchSnapshot = null;
        RequestSearch(preserveDebounce: true);
    }

    /// <summary>Releases removed cards from the retained page without recomputing hidden search results.</summary>
    /// <param name="change">Source collection change that may have retired rows from the hidden page</param>
    private void RemoveHiddenSearchResults(NotifyCollectionChangedEventArgs change)
    {
        if (_searchSuspended && FilteredItems.Count > 0 && change.Action == NotifyCollectionChangedAction.Reset)
        {
            // Bulk actions keep the source collection alive. A hidden panel may only lose rows, never gain them.
            var live = SearchItems().ToHashSet();
            var retained = FilteredItems.Where(live.Contains).ToList();
            _hiddenResultIds = null;
            if (retained.Count < FilteredItems.Count)
            {
                var lostSelection = SelectedClip is { } current && !live.Contains(current);
                SyncFiltered(retained);
                NotifyHiddenSearchResultsChanged(lostSelection);
            }
            return;
        }
        if (!_searchSuspended || FilteredItems.Count == 0 ||
            change.Action is not (NotifyCollectionChangedAction.Remove or NotifyCollectionChangedAction.Replace) ||
            change.OldItems is not { } removed)
        {
            return;
        }

        // Eviction can accompany every capture at the history limit. Index only the retained page,
        // and store IDs so the index cannot itself keep removed cards alive.
        var resultIds = _hiddenResultIds ??= FilteredItems.Select(static item => item.Id).ToHashSet();
        var anyRemoved = false;
        var selectedRemoved = false;
        foreach (ClipItem item in removed)
        {
            var wasSelected = item.IsSelected;
            if (resultIds.Contains(item.Id) && FilteredItems.Remove(item))
            {
                anyRemoved = true;
                selectedRemoved |= wasSelected;
            }
        }
        if (anyRemoved)
        {
            NotifyHiddenSearchResultsChanged(selectedRemoved);
        }
    }

    /// <summary>Removes newly excluded cards from the retained page when exclusion settings change while hidden.</summary>
    private void ApplyHiddenSearchExclusions()
    {
        if (!_searchSuspended || !_settings.HideExcludedAppHistory)
        {
            return;
        }

        var retained = FilteredItems.Where(IsSearchSourceVisible).ToList();
        if (retained.Count != FilteredItems.Count)
        {
            var selectedRemoved = SelectedClip is { } selected && !IsSearchSourceVisible(selected);
            SyncFiltered(retained);
            NotifyHiddenSearchResultsChanged(selectedRemoved);
        }
    }

    /// <summary>Notifies bindings affected by removing cards from the hidden page.</summary>
    /// <param name="selectedRemoved">Whether the removal affected the currently selected clip</param>
    private void NotifyHiddenSearchResultsChanged(bool selectedRemoved)
    {
        if (selectedRemoved)
        {
            OnPropertyChanged(nameof(SelectedClip));
        }
        OnPropertyChanged(nameof(IsEmpty));
    }

    /// <summary>Chooses the item collection for the active history, queue or trash space.</summary>
    /// <returns>The active space's source list in display order before applying the query</returns>
    private IReadOnlyList<ClipItem> SearchItems() => Space switch
    {
        PanelSpace.Trash => TrashItems,
        PanelSpace.Queue => QueueItems(),
        _ => Items
    };

    /// <summary>Checks trash membership and excluded-application visibility before matching a clip.</summary>
    /// <param name="item">Clip from the active space's source list</param>
    /// <returns>Whether the clip passes the active trash, collection and source visibility checks</returns>
    private bool IsVisibleInSearch(ClipItem item) =>
        (Space == PanelSpace.Trash || !item.IsInTrash) &&
        (_searchInputs.Collection is not { } collection || collection.Contains(item.Id)) &&
        IsSearchSourceVisible(item);

    /// <summary>Checks whether the clip's source app is visible under the current exclusion settings.</summary>
    /// <param name="item">Clip whose source application is being checked</param>
    /// <returns>Whether source exclusions are disabled or the source passes the exclusion check</returns>
    private bool IsSearchSourceVisible(ClipItem item) =>
        !_settings.HideExcludedAppHistory || !_settings.IsAppExcluded(item.SourceApp);

    /// <summary>Starts the current search, skipping the typing delay for a full query pasted or composed into an empty field.</summary>
    /// <param name="preserveDebounce">Whether an active request's original debounce should be kept</param>
    /// <param name="clearOldResults">Whether to clear the displayed page before asynchronous results arrive</param>
    /// <param name="immediate">Whether a newly scheduled request should start without the typing delay</param>
    private void RequestSearch(bool preserveDebounce = false, bool clearOldResults = false, bool immediate = false)
    {
        if (_searchStopped || _searchSuspended)
        {
            return;
        }

        if (_syncingResults)
        {
            // Removing a focused card can commit its title and synchronously request another search.
            // Apply the newest criteria only after every view has processed the current notification.
            _searchCompletion ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var previous = _deferredSearch;
            _deferredSearch = (preserveDebounce && (previous?.PreserveDebounce ?? true),
                clearOldResults || previous?.ClearOldResults == true,
                preserveDebounce && previous.HasValue ? previous.Value.Immediate : immediate);
            return;
        }

        if (_pendingSearch is null || !preserveDebounce)
        {
            _searchScheduledAt = Stopwatch.GetTimestamp();
            _searchScheduledImmediately = immediate;
        }
        var delay = _searchScheduledImmediately ? TimeSpan.Zero : SearchDelay - Stopwatch.GetElapsedTime(_searchScheduledAt);
        InvalidatePendingSearch();
        var criteria = new SearchCriteria(
            Text: string.IsNullOrWhiteSpace(SearchText) ? null : SearchText,
            Source: string.IsNullOrWhiteSpace(SearchSource) ? null : SearchSource,
            Type: SearchType,
            PinnedOnly: SearchPinnedOnly,
            Today: SearchTodayOnly ? DateTime.Today : null,
            UseRegex: UseRegex,
            CaseSensitive: _searchInputs.CaseSensitiveOverride ?? _settings.SearchCaseSensitive,
            Highlight: _settings.HighlightSearchMatches,
            SuggestCorrections: _settings.SuggestSearchCorrections,
            Limit: _settings.PopupItemLimit,
            ImageTypeName: _imageTypeName);

        // Opening an unfiltered panel only needs its first page. With exclusions enabled a
        // large history may need a full scan even without search text.
        var items = SearchItems();
        var timing = SearchTimingObserver is { } observe ? new SearchTiming(observe) : null;
        if (!criteria.HasPredicates && ((!_settings.HideExcludedAppHistory && !HasActiveCollection) || items.Count <= 200))
        {
            timing?.BeginApply();
            if (!PublishUnfilteredPage(items, criteria.Limit))
            {
                return;
            }
            timing?.EndApply();
            FinishSearch();
            return;
        }

        var pending = new CancellationTokenSource();
        _pendingSearch = pending;
        _searchCompletion ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        IsSearching = true;
        SearchHasError = false;
        if (clearOldResults && ReferenceEquals(_pendingSearch, pending) &&
            !PublishSearchResults(
                matched: [],
                hasError: false,
                highlights: null,
                clearing: true))
        {
            return;
        }
        if (ReferenceEquals(_pendingSearch, pending))
        {
            _ = SearchAsync(
                criteria: criteria,
                pending: pending,
                delay: delay,
                currentSnapshot: _searchSnapshot,
                timing: timing);
        }
    }

    /// <summary>Publishes the visible prefix using a temporary buffer that can be reused by subsequent clears.</summary>
    /// <param name="items">Active space in display order</param>
    /// <param name="limit">Maximum number of visible clips to collect</param>
    /// <returns>Whether publication finished without a deferred search taking over</returns>
    private bool PublishUnfilteredPage(IReadOnlyList<ClipItem> items, int limit)
    {
        var page = _unfilteredPageBuffer ?? new List<ClipItem>();
        _unfilteredPageBuffer = null;
        try
        {
            // Scoped pages can be sparse. Reserve space up front only for unrestricted history.
            if (!_settings.HideExcludedAppHistory && !HasActiveCollection)
            {
                page.EnsureCapacity(Math.Clamp(limit, 0, items.Count));
            }
            for (var index = 0; index < items.Count && page.Count < limit; index++)
            {
                var item = items[index];
                if (IsVisibleInSearch(item))
                {
                    page.Add(item);
                }
            }
            return PublishSearchResults(page, false, null);
        }
        finally
        {
            // Publication copies the range payloads and may synchronously start a deferred search.
            // Release every clip reference before making this buffer available to another request.
            page.Clear();
            if (!_searchStopped && !_searchSuspended && page.Capacity <= MaxReusablePageCapacity)
            {
                _unfilteredPageBuffer ??= page;
            }
        }
    }

    /// <summary>Cancels and releases the superseded request while preserving completion for its replacement.</summary>
    private void InvalidatePendingSearch()
    {
        SetCorrection(null);
        SetHighlights(null);
        var pending = _pendingSearch;
        _pendingSearch = null;
        if (pending is not null)
        {
            pending.Cancel();
            pending.Dispose();
        }
    }

    /// <summary>Stops search on shutdown, releases the snapshot and cancels pending waiters.</summary>
    private void CancelPendingSearch()
    {
        _searchStopped = true;
        InvalidatePendingSearch();
        _searchSnapshot = null;
        _unfilteredPageBuffer = null;
        FinishSearch(canceled: true);
    }

    /// <summary>
    /// Builds the query and evaluates an immutable snapshot off the UI thread. A query edit can
    /// use the current snapshot passed by the UI and skip the dispatcher trip to retrieve it.
    /// </summary>
    /// <param name="criteria">Fixed matching criteria for this request</param>
    /// <param name="pending">Owner of this search generation and its cancellation source</param>
    /// <param name="delay">Remaining typing delay, with zero or a negative interval starting immediately</param>
    /// <param name="currentSnapshot">Reusable snapshot for the same scope or null to capture it</param>
    /// <param name="timing">Optional collector for timing stages of this request</param>
    private async Task SearchAsync(SearchCriteria criteria, CancellationTokenSource pending, TimeSpan delay,
        List<List<SearchEntry>>? currentSnapshot, SearchTiming? timing)
    {
        var cancellationToken = pending.Token;
        SearchResult result;
        try
        {
            timing?.BeginDelay(delay);
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            }
            timing?.EndDelay();
            var work = Task.Run(async () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                timing?.StartWorker();
                var pattern = new SearchPattern(criteria, cancellationToken, RegexClock);
                timing?.BeginCapture();
                var snapshot = currentSnapshot ??
                    await CaptureSearchSnapshotAsync(pending, cancellationToken, timing).ConfigureAwait(false);
                timing?.BeginMatch();
                var match = snapshot is null ? (SearchResult?)null : FindMatches(
                    snapshot: snapshot,
                    criteria: criteria,
                    predicate: pattern,
                    cancellationToken: cancellationToken);
                timing?.EndMatch();
                return match;
            });
            timing?.EndEnqueue();
            var completed = await work.ConfigureAwait(false);
            if (completed is null)
            {
                return;
            }
            result = completed.Value;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception)
        {
            result = new SearchResult([], true);
        }
        if (!cancellationToken.IsCancellationRequested)
        {
            timing?.QueueApply();
            _dispatcher.Post(() => CompleteSearch(pending, result, timing));
        }
    }

    /// <summary>Captures a cold search snapshot in bounded dispatcher turns.</summary>
    /// <param name="pending">Search generation whose ownership is checked on every dispatcher turn</param>
    /// <param name="cancellationToken">Cancellation token for the snapshot capture</param>
    /// <param name="timing">Optional collector for dispatcher wait, reading time and allocations</param>
    /// <returns>The completed snapshot in display order, or null if capture stops before completion</returns>
    private async Task<List<List<SearchEntry>>?> CaptureSearchSnapshotAsync(CancellationTokenSource pending,
        CancellationToken cancellationToken, SearchTiming? timing)
    {
        // The UI owns each card. Read a few batches per background-priority turn so a cold
        // snapshot of a large history yields to input and avoids a single large array allocation.
        var snapshot = new List<List<SearchEntry>>();
        var next = 0;
        List<List<SearchEntry>>? captured = null;
        while (captured is null && !cancellationToken.IsCancellationRequested)
        {
            var isCurrent = false;
            timing?.QueueCaptureTurn();
            await _dispatcher.InvokeBackgroundAsync(() =>
            {
                if (!ReferenceEquals(_pendingSearch, pending))
                {
                    return;
                }
                isCurrent = true;
                timing?.BeginCaptureTurn();
                var items = SearchItems();
                var limit = Math.Min(items.Count, next + SearchSnapshotBatchSize * SearchSnapshotBatchesPerTurn);
                // A collection or source exclusion can leave almost all of a batch invisible.
                // Collect indices within this UI turn, then allocate storage only for visible cards.
                Span<int> visible = stackalloc int[SearchSnapshotBatchSize];
                while (next < limit)
                {
                    var end = Math.Min(limit, next + SearchSnapshotBatchSize);
                    var count = 0;
                    for (; next < end; next++)
                    {
                        if (IsVisibleInSearch(items[next]))
                        {
                            visible[count++] = next;
                        }
                    }
                    if (count == 0)
                    {
                        continue;
                    }

                    var batch = new List<SearchEntry>(count);
                    foreach (var index in visible[..count])
                    {
                        var item = items[index];
                        batch.Add(new SearchEntry(
                            Item: item,
                            Type: item.Type,
                            CreatedAt: item.CreatedAt,
                            IsPinned: item.IsPinned,
                            Text: item.Text,
                            OcrText: item.OcrText,
                            FullImageOcrText: item.FullImageOcrText,
                            DisplayTitle: item.ResolveDisplayTitle(out var fromApp),
                            TitleFromApp: fromApp,
                            SourceApp: item.SourceApp,
                            LinkUrl: item.LinkUrl,
                            LinkPreviewTitle: item.LinkPreviewTitle,
                            StoredTitle: item.Title));
                    }
                    snapshot.Add(batch);
                }
                if (next == items.Count)
                {
                    captured = _searchSnapshot = snapshot;
                }
                timing?.EndCaptureTurn();
            }).ConfigureAwait(false);
            if (!isCurrent)
            {
                break;
            }
        }
        return captured;
    }

    /// <summary>Publishes the result of the current request and settles its waiters.</summary>
    /// <param name="pending">Search generation that must still own publication</param>
    /// <param name="result">Matches, error state and optional presentation evidence from the worker</param>
    /// <param name="timing">Optional collector for the publication phase</param>
    private void CompleteSearch(CancellationTokenSource pending, SearchResult result, SearchTiming? timing)
    {
        if (!ReferenceEquals(_pendingSearch, pending))
        {
            return;
        }

        var published = false;
        try
        {
            timing?.BeginApply();
            if (!PublishSearchResults(result.Items, result.HasError, result.Highlights))
            {
                return;
            }
            if (ReferenceEquals(_pendingSearch, pending))
            {
                SetCorrection(result.Correction);
            }
            timing?.EndApply();
            published = true;
        }
        finally
        {
            if (ReferenceEquals(_pendingSearch, pending))
            {
                _pendingSearch = null;
                pending.Dispose();
                FinishSearch(canceled: !published);
            }
        }
    }

    /// <summary>Clears busy state and settles the waiters for the current search generation.</summary>
    /// <param name="canceled">Whether pending waiters should finish in the canceled state</param>
    private void FinishSearch(bool canceled = false)
    {
        _pendingUndoSelectionId = null;
        var completion = _searchCompletion;
        _searchCompletion = null;
        IsSearching = false;
        if (canceled)
        {
            completion?.TrySetCanceled();
        }
        else
        {
            completion?.TrySetResult();
        }
    }

    /// <summary>Publishes a complete page before processing a nested request. Only the last request may settle waiters.</summary>
    /// <param name="matched">New page in display order</param>
    /// <param name="hasError">Whether the search reported an error</param>
    /// <param name="highlights">Optional display ranges from this generation</param>
    /// <param name="clearing">Whether to clear old results while the replacement request is still in flight</param>
    /// <returns>Whether publication finished without a deferred search taking over</returns>
    private bool PublishSearchResults(List<ClipItem> matched, bool hasError, SearchHighlights? highlights, bool clearing = false)
    {
        _syncingResults = true;
        try
        {
            SearchHasError = hasError;
            SyncFiltered(matched);
            if (clearing)
            {
                ClearSlots();
            }
            else
            {
                SetHighlights(highlights);
                if (_quickSelectActive)
                {
                    AssignSlots();
                }
                OnPropertyChanged(nameof(IsEmpty));
                if (_deferredSearch is null)
                {
                    ApplyUndoSelection();
                }
            }
        }
        finally
        {
            _syncingResults = false;
        }

        if (_deferredSearch is not { } next)
        {
            return true;
        }
        _deferredSearch = null;
        RequestSearch(next.PreserveDebounce, next.ClearOldResults, next.Immediate);
        return false;
    }

    /// <summary>Restores an undone selection once its card is visible in the current page.</summary>
    private void ApplyUndoSelection()
    {
        if (_pendingUndoSelectionId is not { } id)
        {
            return;
        }

        _pendingUndoSelectionId = null;
        if (SelectedClip is null && FilteredItems.FirstOrDefault(item => item.Id == id) is { } restored)
        {
            SelectItem(restored);
        }
    }

    /// <summary>Filters a stable snapshot in display order up to the configured result limit.</summary>
    /// <param name="snapshot">Captured clips in display order, grouped by snapshot batch</param>
    /// <param name="criteria">Fixed filters, result limit and presentation options</param>
    /// <param name="predicate">Prepared query and qualifier matcher</param>
    /// <param name="cancellationToken">Cancellation token checked during matching</param>
    /// <returns>The display page and optional highlight or correction data, or an empty error result after a regex timeout</returns>
    private static SearchResult FindMatches(List<List<SearchEntry>> snapshot, SearchCriteria criteria,
        SearchPattern predicate, CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var matches = new List<ClipItem>();
            // Remember eligibility in snapshot order so a miss never scans OCR qualifiers twice.
            var spelling = predicate.PrepareCorrection(criteria);
            var candidates = spelling is null ? null : new BitArray(snapshot.Sum(batch => batch.Count));
            var position = -1;
            foreach (var batch in snapshot)
            {
                foreach (ref readonly var entry in CollectionsMarshal.AsSpan(batch))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (matches.Count >= criteria.Limit)
                    {
                        return new SearchResult(matches, false, predicate.Highlights);
                    }
                    position++;
                    if (!criteria.Includes(entry) || !predicate.MatchesQualifiers(entry))
                    {
                        continue;
                    }
                    if (!predicate.MatchesText(entry))
                    {
                        candidates?.Set(position, true);
                    }
                    else
                    {
                        candidates = null;
                        matches.Add(entry.Item);
                        if (criteria.Highlight)
                        {
                            predicate.RecordHighlights(entry);
                        }
                    }
                }
            }
            var correction = candidates is not null && spelling is not null && criteria.Text is not null
                ? predicate.FindCorrection(
                    snapshot: snapshot,
                    query: criteria.Text,
                    spelling: spelling,
                    candidates: candidates)
                : null;
            return new SearchResult(
                Items: matches,
                HasError: false,
                Highlights: predicate.Highlights,
                Correction: correction);
        }
        catch (RegexMatchTimeoutException)
        {
            return new SearchResult([], true);
        }
    }

    /// <summary>
    /// Captures the query, filters and display limit at the moment a panel search starts
    /// </summary>
    /// <param name="Text">The search text, or null when only structured filters apply</param>
    /// <param name="Source">The selected source application, or null for any source</param>
    /// <param name="Type">The selected clip type, or null for any type</param>
    /// <param name="PinnedOnly">Whether to include only pinned clips</param>
    /// <param name="Today">The local calendar date to include, or null for any date</param>
    /// <param name="UseRegex">Whether the search text is interpreted as a regular expression</param>
    /// <param name="CaseSensitive">Whether the original text match distinguishes case</param>
    /// <param name="Highlight">Whether to collect presentation evidence for accepted results</param>
    /// <param name="SuggestCorrections">Whether an empty literal search may suggest one local spelling</param>
    /// <param name="Limit">The maximum number of results to publish</param>
    /// <param name="ImageTypeName">The localized image label available for matching</param>
    private sealed record SearchCriteria(string? Text, string? Source, ClipItemType? Type, bool PinnedOnly,
        DateTime? Today, bool UseRegex, bool CaseSensitive, bool Highlight, bool SuggestCorrections, int Limit, string ImageTypeName)
    {
        public bool HasPredicates => Text is not null || Source is not null || Type.HasValue || PinnedOnly || Today.HasValue;

        /// <summary>Keeps the scope of exact hits and local suggestions identical.</summary>
        /// <param name="entry">A clip's immutable snapshot entry</param>
        /// <returns>Whether the entry satisfies the selected type, pin, date and source controls</returns>
        public bool Includes(in SearchEntry entry) =>
            (!Type.HasValue || entry.Type == Type.Value) &&
            (!PinnedOnly || entry.IsPinned) &&
            (Today is null || entry.CreatedAt.Date == Today) &&
            (Source is null || string.Equals(entry.SourceApp, Source, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Holds the searchable fields of one clip so a worker can match them without reading live UI state
    /// </summary>
    /// <param name="Item">The original item to publish when this entry matches</param>
    /// <param name="Type">The captured clip type</param>
    /// <param name="CreatedAt">The timestamp used by the date filter</param>
    /// <param name="IsPinned">The pinned state at snapshot time</param>
    /// <param name="Text">The captured text, if available</param>
    /// <param name="OcrText">The clip's current OCR text</param>
    /// <param name="FullImageOcrText">Full-image OCR text retained after region recognition</param>
    /// <param name="DisplayTitle">The resolved title shown on the card</param>
    /// <param name="TitleFromApp">Whether the title represents the source application</param>
    /// <param name="SourceApp">The application associated with the capture</param>
    /// <param name="LinkUrl">The detected URL, if any</param>
    /// <param name="LinkPreviewTitle">The title returned by link enrichment, if available</param>
    /// <param name="StoredTitle">The title before display fallbacks, including automatically copied link titles</param>
    private readonly record struct SearchEntry(ClipItem Item, ClipItemType Type, DateTime CreatedAt, bool IsPinned,
        string? Text, string? OcrText, string? FullImageOcrText, string DisplayTitle, bool TitleFromApp, string? SourceApp,
        string? LinkUrl, string? LinkPreviewTitle, string? StoredTitle);

    /// <summary>
    /// Carries a completed background search back to the panel dispatcher
    /// </summary>
    /// <param name="Items">The matching clips in panel display order</param>
    /// <param name="HasError">Whether the panel must display a search error</param>
    /// <param name="Highlights">Display ranges collected for this exact search generation</param>
    /// <param name="Correction">An optional replacement for the one free word of a query with no results</param>
    private readonly record struct SearchResult(List<ClipItem> Items, bool HasError, SearchHighlights? Highlights = null,
        SearchCorrection? Correction = null);

    private sealed partial class SearchPattern
    {
        private readonly string? _text;
        private readonly SearchQualifiers? _qualifiers;
        private readonly string _imageTypeName;
        private readonly CancellationToken _cancellationToken;
        private readonly long _regexStart;
        private readonly TimeProvider _clock;
        private readonly Regex? _regex;
        private readonly (string Variant, StringComparison Comparison)[] _terms = [];

        /// <summary>Prepares case, keyboard-layout and regular-expression matching for the current query.</summary>
        /// <param name="criteria">Query and effective matching settings captured at the start of search</param>
        /// <param name="cancellationToken">Cancellation token for parsing and matching</param>
        /// <param name="clock">Clock used to enforce the aggregate regular-expression budget</param>
        public SearchPattern(SearchCriteria criteria, CancellationToken cancellationToken, TimeProvider clock)
        {
            _clock = clock;
            if (!criteria.UseRegex && criteria.Text is not null)
            {
                _qualifiers = new SearchQualifiers(criteria.Text, criteria.CaseSensitive, cancellationToken);
            }
            _text = _qualifiers is null ? criteria.Text : _qualifiers.Text;
            _imageTypeName = criteria.ImageTypeName;
            _cancellationToken = cancellationToken;
            if (_text is null)
            {
                return;
            }

            if (criteria.UseRegex)
            {
                // The original regex retains its metacharacters. Keyboard layout variants are
                // literal alternatives, so the regex toggle preserves cross-layout matches.
                var options = RegexOptions.CultureInvariant;
                if (!criteria.CaseSensitive)
                {
                    options |= RegexOptions.IgnoreCase;
                }
                var pattern = _text;
                foreach (var variant in LayoutText.SearchVariants(_text))
                {
                    if (!string.Equals(variant, _text, StringComparison.OrdinalIgnoreCase))
                    {
                        pattern += "|" + Regex.Escape(variant);
                    }
                }
                _regexStart = _clock.GetTimestamp();
                _regex = new Regex(pattern, options, RegexTimeout);
                return;
            }

            _terms = LiteralSearchTerms(_text, criteria.CaseSensitive);
        }

        /// <summary>Evaluates structured conditions once per entry for both matches and suggestions.</summary>
        /// <param name="entry">Snapshot entry checked against recognized query qualifiers</param>
        /// <returns>Whether every qualifier is satisfied, including when there are none</returns>
        public bool MatchesQualifiers(in SearchEntry entry) => _qualifiers is null || _qualifiers.Matches(entry);

        /// <summary>Matches a clip against its searchable text, metadata and localized image label.</summary>
        /// <param name="entry">Snapshot entry whose fields are searched</param>
        /// <returns>Whether a searchable field matches or no free-text condition remains</returns>
        public bool MatchesText(in SearchEntry entry) => _text is null ||
            FieldMatches(entry.Text, Evidence.Text) || FieldMatches(entry.OcrText, Evidence.Ocr) || FieldMatches(entry.FullImageOcrText) ||
            FieldMatches(entry.DisplayTitle, Evidence.Title) ||
            MatchesSeparateField(entry.SourceApp, entry.DisplayTitle) || FieldMatches(entry.LinkUrl, Evidence.Url) ||
            MatchesSeparateField(entry.LinkPreviewTitle, entry.DisplayTitle) ||
            (entry.Type == ClipItemType.Image && FieldMatches(_imageTypeName));

        /// <summary>Skips a repeated literal comparison when the same field already supplied the displayed title.</summary>
        /// <param name="value">The captured source application or link title</param>
        /// <param name="displayTitle">The display title already checked for this clip</param>
        private bool MatchesSeparateField(string? value, string displayTitle) =>
            // Regex tracks field order for its cumulative timeout and evidence.
            (_regex is not null || !ReferenceEquals(value, displayTitle)) && FieldMatches(value);

        /// <summary>Checks a nonempty field using the prepared query and enforces the regex search budget.</summary>
        /// <param name="value">A searchable field value that may be empty or absent</param>
        /// <param name="source">Identity of the field used to record regular-expression evidence</param>
        /// <returns>Whether the nonempty value contains a match for the prepared pattern</returns>
        private bool FieldMatches(string? value, Evidence source = Evidence.Hidden)
        {
            // Empty OCR values mark a completed pass without results. The pattern ^$ skips them.
            if (string.IsNullOrEmpty(value))
            {
                return false;
            }
            if (_regex is not null)
            {
                // A query can be slow across many individually affordable matches. Keep the
                // per-match timeout and check the whole-query budget before starting each match.
                _cancellationToken.ThrowIfCancellationRequested();
                if (_clock.GetElapsedTime(_regexStart) >= RegexSearchBudget)
                {
                    throw new RegexMatchTimeoutException();
                }
                // Reuse the first match as evidence for the UI. Re-running the expression
                // on a preview would change anchors and add another untrusted regex pass.
                var enumerator = _regex.EnumerateMatches(value.AsSpan());
                if (!enumerator.MoveNext())
                {
                    return false;
                }
                _regexField = source;
                _regexRange = new SearchHighlightRange(enumerator.Current.Index, enumerator.Current.Length);
                return true;
            }
            return MatchesLiteral(value, _terms);
        }
    }

    /// <summary>Reports adjacent additions or removals together so the virtualized view can keep surviving controls alive.</summary>
    private sealed class SearchResultCollection : ObservableCollection<ClipItem>
    {
        /// <summary>Publishes a contiguous run in display order without resetting retained controls.</summary>
        /// <param name="start">Zero-based insertion index and starting index of the source range</param>
        /// <param name="target">Full target page in display order</param>
        /// <param name="count">Number of contiguous clips to insert</param>
        public void InsertRange(int start, List<ClipItem> target, int count)
        {
            if (count == 1 || Items is not List<ClipItem> items)
            {
                for (var index = start; index < start + count; index++)
                {
                    Insert(index, target[index]);
                }
                return;
            }
            CheckReentrancy();
            var added = target.GetRange(start, count);
            items.InsertRange(start, added);
            OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
            OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, added, start));
        }

        /// <summary>Includes the original items in display order and the range's original starting index.</summary>
        /// <param name="start">Zero-based index of the first removed row</param>
        /// <param name="count">Number of contiguous rows to remove</param>
        public void RemoveRange(int start, int count)
        {
            if (count == 1 || Items is not List<ClipItem> items)
            {
                for (var index = start + count - 1; index >= start; index--)
                {
                    RemoveAt(index);
                }
                return;
            }
            CheckReentrancy();
            var removed = items.GetRange(start, count);
            items.RemoveRange(start, count);
            OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
            OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Remove, removed, start));
        }
    }

    /// <summary>Retains the controls of unchanged cards during incremental search and editing.</summary>
    /// <param name="target">The complete desired result page in display order</param>
    private void SyncFiltered(List<ClipItem> target)
    {
        _syncKeep.Clear();
        if (TrySyncOrderedPage(target))
        {
            return;
        }

        foreach (var item in target)
        {
            _syncKeep.Add(item);
        }
        // Walk backwards so each published range has valid indices after the preceding removals.
        for (var end = FilteredItems.Count; end > 0;)
        {
            var start = end;
            while (start > 0 && !_syncKeep.Contains(FilteredItems[start - 1]))
            {
                start--;
            }
            if (start < end)
            {
                _filteredItems.RemoveRange(start, end - start);
            }
            end = start - 1;
        }

        // Only new references remain in the set. Keep survivors in place unless their order changed.
        if (FilteredItems.Count == target.Count)
        {
            _syncKeep.Clear();
        }
        else
        {
            foreach (var retained in _filteredItems)
            {
                _syncKeep.Remove(retained);
            }
        }
        for (var i = 0; i < target.Count;)
        {
            var start = i;
            while (i < target.Count && _syncKeep.Remove(target[i]))
            {
                i++;
            }
            if (i > start)
            {
                _filteredItems.InsertRange(start, target, i - start);
            }
            else
            {
                if (!ReferenceEquals(FilteredItems[i], target[i]))
                {
                    FilteredItems.Move(FilteredItems.IndexOf(target[i]), i);
                }
                i++;
            }
        }
    }

    /// <summary>Applies an ordered expansion or reduction using the existing range notifications.</summary>
    /// <param name="target">The complete desired result page in display order</param>
    /// <returns>Whether one page was an ordered subset of the other and has been synchronized</returns>
    private bool TrySyncOrderedPage(List<ClipItem> target)
    {
        if (FilteredItems.Count <= target.Count)
        {
            if (!IsOrderedSubset(FilteredItems, target))
            {
                return false;
            }

            for (var index = 0; index < target.Count; index++)
            {
                var start = index;
                var retained = index < FilteredItems.Count ? FilteredItems[index] : null;
                while (index < target.Count && !ReferenceEquals(target[index], retained))
                {
                    index++;
                }
                if (index > start)
                {
                    _filteredItems.InsertRange(start, target, index - start);
                }
            }
            return true;
        }

        if (!IsOrderedSubset(target, FilteredItems))
        {
            return false;
        }

        var end = FilteredItems.Count;
        for (var index = target.Count - 1; index >= -1; index--)
        {
            var start = end;
            var retained = index >= 0 ? target[index] : null;
            while (start > 0 && !ReferenceEquals(FilteredItems[start - 1], retained))
            {
                start--;
            }
            if (start < end)
            {
                _filteredItems.RemoveRange(start, end - start);
            }
            end = start - 1;
        }
        return true;
    }

    /// <summary>Checks that the smaller page occurs in the larger page in the same reference order.</summary>
    /// <param name="subset">Page whose references must appear in order</param>
    /// <param name="page">Page that may include additional references</param>
    private static bool IsOrderedSubset(IReadOnlyList<ClipItem> subset, IReadOnlyList<ClipItem> page)
    {
        var matched = 0;
        for (var index = 0; index < page.Count && matched < subset.Count; index++)
        {
            if (ReferenceEquals(page[index], subset[matched]))
            {
                matched++;
            }
        }
        return matched == subset.Count;
    }
}
