using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClipboardPal.Core.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    private readonly HistoryStore _store;
    private readonly AppSettings _settings;
    private readonly ClipQueueService _queue;
    private readonly ILinkPreviewService _linkPreview;
    private readonly IOcrService _ocr;
    private readonly ISoundService _sound;
    private readonly ITrayFeedbackService _tray;
    private readonly IUiDispatcher _dispatcher;
    private readonly ILocalizationService _l10n;
    private readonly CancellationTokenSource _cts = new();

    private string _imageTypeName = string.Empty;
    private bool _quickSelectActive;
    private ClipItem? _quickModeItem;
    private readonly List<ClipItem> _assignedSlots = [];
    private CancellationTokenSource? _toastCts;
    private Action? _toastAction;
    private readonly HashSet<ClipItem> _archiveRecognizedText = new();
    private List<(ClipItem Item, bool ArchiveText, bool ConfirmedText)>? _startupCaptures = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasToast))]
    private string? _toastMessage;

    [ObservableProperty]
    private string? _toastActionText;

    public bool HasToast => !string.IsNullOrEmpty(ToastMessage);

    private readonly HistoryCollection _history = new();
    private readonly HistoryCollection _trash = new();
    public ObservableCollection<ClipItem> Items => _history;
    private readonly SearchResultCollection _filteredItems = new();
    public ObservableCollection<ClipItem> FilteredItems => _filteredItems;
    public ObservableCollection<ClipItem> TrashItems => _trash;
    public LocView Loc { get; }
    internal Task HistoryLoaded { get; }

    /// <summary>Which of the three clip spaces the panel is showing.</summary>
    [ObservableProperty]
    private PanelSpace _space;

    public bool IsEmpty => !IsSearching && FilteredItems.Count == 0;

    public bool HasFilters => SearchType is not null || !string.IsNullOrEmpty(SearchSource) ||
                              SearchTodayOnly || SearchPinnedOnly || HasActiveCollection;

    public bool HasQuery => HasFilters || !string.IsNullOrWhiteSpace(SearchText);
    public string ResultCount => HasQuery ? $"{FilteredItems.Count} / {SpaceCount}" : SpaceCount.ToString();

    public string EmptyMessage => SearchHasError ? _l10n["search.error"]
        : HasQuery ? _l10n["search.noMatches"] : Space switch
    {
        PanelSpace.Trash => _l10n["empty.trash"],
        PanelSpace.Queue when IsNamedQueueSpace => _l10n["namedQueue.empty"],
        PanelSpace.Queue => _l10n["empty.queue"],
        _ when ObservationBlockKey is { } reason => _l10n[reason + ".help"],
        _ when _settings.Privacy.Until is { } until => string.Format(_l10n["observe.paused"], until.LocalDateTime),
        _ => _l10n[_settings.CaptureImages ? "observe.empty" : "observe.empty.text"]
    };

    /// <summary>Reports a persistent blocker before a temporary pause, just as the watcher checks the switches.</summary>
    public string? ObservationBlockKey => !_settings.ClipboardMonitoringEnabled ? "observe.off" :
        !_settings.PermissionClipboardRead ? "observe.blocked" : null;

    /// <summary>Updates the empty state when a session pause starts or expires.</summary>
    public void RefreshObservationMessage() => OnPropertyChanged(nameof(EmptyMessage));

    public bool ShowClipMenuButtons => _settings.ShowClipMenuButtons;

    public bool QuickSlotsEnabled => _settings.QuickSlotsEnabled;

    /// <summary>Compact chord label for the on-screen keyboard legend, e.g. "⌘⇧ 1…9".</summary>
    public string QuickSlotChord => $"{_settings.Hotkey.ModifiersGlyph()} 1…0";
    public int QueueCount => IsNamedQueueSpace ? QueueItems().Count : _queue.Items.Count;
    public bool HasQueueItems => QueueCount > 0;

    public bool IsHistorySpace => Space == PanelSpace.History;
    public bool IsQueueSpace => Space == PanelSpace.Queue;
    public bool IsTrashSpace => Space == PanelSpace.Trash;

    /// <summary>Item count of the space on screen, shown next to the tabs.</summary>
    public int SpaceCount => Space switch
    {
        PanelSpace.Trash => TrashItems.Count,
        PanelSpace.Queue => QueueCount,
        _ => Items.Count
    };

    public string SpaceCountTooltip => Space switch
    {
        PanelSpace.Trash => _l10n["tip.trash.count"],
        PanelSpace.Queue => _l10n["tip.queue"],
        _ => _l10n["tip.count"]
    };

    public string ClearTooltip => Space switch
    {
        PanelSpace.History when HasActiveCollection => _l10n["clipList.clearBlocked"],
        PanelSpace.Queue when IsNamedQueueSpace => _l10n["namedQueue.leave"],
        PanelSpace.Trash => _l10n["tip.clear.trash"],
        PanelSpace.Queue => _l10n["tip.clear.queue"],
        _ => _l10n["tip.clear.history"]
    };

    public event Action<ClipItem>? PasteRequested;

    /// <summary>Creates the panel model and starts loading history without blocking its caller.</summary>
    /// <param name="store">Store that loads and persists the profile's clip history</param>
    /// <param name="settings">Live application preferences observed by the panel</param>
    /// <param name="queue">Service that owns the main queue and stored slot order</param>
    /// <param name="linkPreview">Link metadata provider used during enrichment when enabled</param>
    /// <param name="ocr">Recognizer used for searchable image text</param>
    /// <param name="sound">Service that plays the configured copy feedback</param>
    /// <param name="tray">Service for tray visibility and copy feedback</param>
    /// <param name="dispatcher">Dispatcher that owns publication of background results</param>
    /// <param name="l10n">Provider for localized labels and search terms</param>
    public MainViewModel(
        HistoryStore store,
        AppSettings settings,
        ClipQueueService queue,
        ILinkPreviewService linkPreview,
        IOcrService ocr,
        ISoundService sound,
        ITrayFeedbackService tray,
        IUiDispatcher dispatcher,
        ILocalizationService l10n)
    {
        _store = store;
        _settings = settings;
        _queue = queue;
        _linkPreview = linkPreview;
        _ocr = ocr;
        _sound = sound;
        _tray = tray;
        _dispatcher = dispatcher;
        _l10n = l10n;
        Loc = new LocView(l10n);

        ClipItem.GlobalPreviewLength = settings.PreviewLength;
        _imageTypeName = l10n["type.image"];

        HistoryLoaded = InitializeAsync(_cts.Token);
    }

    /// <summary>
    /// History is loaded off the UI thread so a large/slow history file doesn't freeze the
    /// window on launch; the panel is usable (empty) immediately and populates moments later.
    /// </summary>
    /// <param name="cancellationToken">Lifetime token for loading history and starting maintenance</param>
    private async Task InitializeAsync(CancellationToken cancellationToken)
    {
        var loaded = await LoadHistoryAsync(cancellationToken).ConfigureAwait(true);

        _history.ReplaceContents(loaded
            .Where(static i => !i.IsInTrash)
            .OrderByDescending(static i => i.IsPinned)
            .ThenByDescending(static i => i.CreatedAt).ToArray());
        // A queue can open against the empty placeholder while the profile is loading.
        InvalidateQueueItems();
        OnPropertyChanged(nameof(Items));

        foreach (var t in loaded.Where(static i => i.IsInTrash).OrderByDescending(static i => i.TrashedAt))
            TrashItems.Add(t);

        foreach (var item in Items)
            Attach(item);

        // A queued flag on a trashed clip is stale — the queue only holds live items.
        foreach (var t in loaded.Where(static i => i.IsInTrash && i.IsQueued))
        {
            t.IsQueued = false;
            t.QueuedAt = null;
            t.QueuePosition = null;
        }
        _queue.Restore(ClipQueueService.InStoredOrder(loaded));

        Items.CollectionChanged += HistoryItemsChanged;
        TrashItems.CollectionChanged += TrashItemsChanged;
        _queue.Changed += QueueChanged;
        // Subscribed once the collections exist: card text is refreshed item by item.
        _l10n.LanguageChanged += LanguageChanged;
        _settings.PropertyChanged += OnSettingsChanged;
        _tray.SetVisible(_settings.ShowTrayIcon);

        if (_settings.RestoredTrashReviewUntilUtc == DateTime.MaxValue && _historyLoadStatus == HistoryLoadStatus.Ready)
        {
            _settings.RestoredTrashReviewUntilUtc = DateTime.UtcNow.AddDays(TrashRetentionDays);
        }
        ApplyRetention();
        RefreshFilter();
        // Items/TrashItems were built full, so their CollectionChanged never fired — without
        // this the header counter sat at 0 until the next copy.
        OnPropertyChanged(nameof(SpaceCount));
        OnPropertyChanged(nameof(QueueCount));
        OnPropertyChanged(nameof(HasQueueItems));
        StartHistoryPersistence();
        _ = RetentionLoopAsync(_cts.Token);
        // The watcher starts immediately. Replay its early captures only after installing
        // the loaded collections, including duplicate detection against the previous session.
        var pending = _startupCaptures!;
        _startupCaptures = null;
        foreach (var (item, archive, confirmed) in pending)
        {
            AddCapture(item, archive, confirmed);
        }
        _ = OcrBacklogAsync(_cts.Token);
    }

    /// <summary>Refreshes panel results and counts when the live history changes.</summary>
    /// <param name="sender">History collection that raised the event</param>
    /// <param name="e">Change to use when removing stale rows from a hidden result page</param>
    private void HistoryItemsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        InvalidateQueueItems();
        RemoveHiddenSearchResults(e);
        RefreshFilter();
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(SpaceCount));
    }

    /// <summary>Refreshes the header count and releases removed trash cards from the hidden page.</summary>
    /// <param name="sender">Trash collection that raised the event</param>
    /// <param name="e">Change to use when removing retired rows from a hidden result page</param>
    private void TrashItemsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        RemoveHiddenSearchResults(e);
        OnPropertyChanged(nameof(SpaceCount));
    }

    /// <summary>Persists staged membership and refreshes the queue space when it is active.</summary>
    private void QueueChanged()
    {
        _mainQueueRevision++;
        if (NamedQueue is null)
        {
            Interlocked.Increment(ref _fieldQueueRevision);
        }
        OnPropertyChanged(nameof(QueueCount));
        OnPropertyChanged(nameof(HasQueueItems));
        OnPropertyChanged(nameof(SpaceCount));
        ScheduleSave();
        if (Space == PanelSpace.Queue && !IsNamedQueueSpace)
        {
            RefreshFilter();
        }
    }

    /// <summary>Refreshes localized panel labels and the image name used by search.</summary>
    private void LanguageChanged()
    {
        RefreshHistoryUndo();
        OnPropertyChanged(nameof(HistoryError));
        _imageTypeName = _l10n["type.image"];
        OnPropertyChanged(nameof(QueueTitle));
        OnPropertyChanged(nameof(QueueTabHint));
        OnPropertyChanged(nameof(HistoryTabHint));
        OnPropertyChanged(nameof(DeleteTooltip));
        OnPropertyChanged(nameof(ObservationBlockKey));
        OnPropertyChanged(nameof(EmptyMessage));
        OnPropertyChanged(nameof(SpaceCountTooltip));
        OnPropertyChanged(nameof(ClearTooltip));
        foreach (var item in Items)
        {
            item.RefreshLocalizedText();
        }
        foreach (var item in TrashItems)
        {
            item.RefreshLocalizedText();
        }
        RefreshFilter();
    }

    /// <summary>Unsubscribes the closed panel from services, views and clips that can outlive it.</summary>
    private void DetachPanelEvents()
    {
        Items.CollectionChanged -= HistoryItemsChanged;
        TrashItems.CollectionChanged -= TrashItemsChanged;
        _queue.Changed -= QueueChanged;
        _l10n.LanguageChanged -= LanguageChanged;
        _settings.PropertyChanged -= OnSettingsChanged;
        Loc.Detach();
        foreach (var item in Items)
        {
            item.PropertyChanged -= OnClipChanged;
        }
        foreach (var item in TrashItems)
        {
            item.PropertyChanged -= OnClipChanged;
        }
    }

    /// <summary>Applies a changed setting to card display, retention, search or tray visibility.</summary>
    /// <param name="sender">Settings source that raised the event</param>
    /// <param name="e">Property name identifying which settings behavior to refresh</param>
    private void OnSettingsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AppSettings.ClipboardMonitoringEnabled):
            case nameof(AppSettings.PermissionClipboardRead):
                OnPropertyChanged(nameof(ObservationBlockKey));
                RefreshObservationMessage();
                break;
            case nameof(AppSettings.CaptureImages):
                RefreshObservationMessage();
                break;
            case nameof(AppSettings.PreviewLength):
                ClipItem.GlobalPreviewLength = _settings.PreviewLength;
                foreach (var item in FilteredItems)
                {
                    item.RefreshPreviewText();
                }
                break;
            case nameof(AppSettings.MaxHistoryItems):
                if (!_applyingReviewedRetention)
                {
                    TrimOverflow();
                    ScheduleSave();
                }
                break;
            case nameof(AppSettings.SearchUseRegex):
                if (!ResetSavedSearchMatchingMode(regex: true))
                {
                    OnPropertyChanged(nameof(UseRegex));
                    RefreshFilter();
                }
                break;
            case nameof(AppSettings.SearchCaseSensitive):
                if (!ResetSavedSearchMatchingMode(regex: false))
                {
                    RefreshFilter();
                }
                break;
            case nameof(AppSettings.PopupItemLimit):
            case nameof(AppSettings.HighlightSearchMatches):
            case nameof(AppSettings.SuggestSearchCorrections):
                RefreshFilter();
                break;
            case nameof(AppSettings.ShowClipMenuButtons):
                OnPropertyChanged(nameof(ShowClipMenuButtons));
                break;
            case nameof(AppSettings.QuickSlotsEnabled):
                OnPropertyChanged(nameof(QuickSlotsEnabled));
                break;
            case nameof(AppSettings.Hotkey):
                OnPropertyChanged(nameof(QuickSlotChord));
                break;
            case nameof(AppSettings.ShowTrayIcon):
                _tray.SetVisible(_settings.ShowTrayIcon);
                break;
            case nameof(AppSettings.HistoryRetention):
                if (!_applyingReviewedRetention)
                {
                    ApplyRetention();
                }
                break;
            case nameof(AppSettings.SkipTrash):
                OnPropertyChanged(nameof(DeleteTooltip));
                break;
            case nameof(AppSettings.PermissionAccessibility):
            case nameof(AppSettings.QueueRemoveAfterPaste):
                InvalidateFieldContext();
                break;
            case nameof(AppSettings.ExcludedApps):
            case nameof(AppSettings.HideExcludedAppHistory):
                InvalidateFieldContext();
                InvalidateQueueItems();
                ApplyHiddenSearchExclusions();
                RefreshFilter();
                break;
        }
    }

    /// <summary>Observes changes that affect persistence or search, including on restored clips.</summary>
    /// <param name="item">Clip whose searchable fields and persistence changes should be observed</param>
    private void Attach(ClipItem item)
    {
        // A restored item can revisit the trash more than once.
        item.PropertyChanged -= OnClipChanged;
        item.PropertyChanged += OnClipChanged;
    }

    /// <summary>Schedules persistence and invalidates search when searchable clip fields change.</summary>
    /// <param name="sender">Clip that raised the property change</param>
    /// <param name="e">Property name checked for persistence and search relevance</param>
    private void OnClipChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ClipItem.Title) or nameof(ClipItem.IsPinned) or nameof(ClipItem.OcrText) or nameof(ClipItem.FullImageOcrText))
        {
            ScheduleSave();
            // A cached snapshot can outlive a cleared query. A later search must also
            // see OCR that arrived while no text was in the search box.
            RefreshFilter();
        }
    }

    /// <summary>Refreshes tab state, labels and results for the newly selected clip space.</summary>
    /// <param name="oldValue">Space being left, whose search inputs should be saved</param>
    /// <param name="newValue">Space being entered, whose search inputs should be restored</param>
    partial void OnSpaceChanged(PanelSpace oldValue, PanelSpace newValue)
    {
        InvalidateFieldContext();
        ChangeSearchSpace(oldValue, newValue);
        OnPropertyChanged(nameof(EmptyMessage));
        OnPropertyChanged(nameof(IsHistorySpace));
        OnPropertyChanged(nameof(IsQueueSpace));
        OnPropertyChanged(nameof(IsTrashSpace));
        OnPropertyChanged(nameof(SpaceCountTooltip));
        NotifyQueueContext();
    }

    /// <summary>Notifies dependent header and empty-state bindings when query or result state changes.</summary>
    /// <param name="e">Change forwarded to the base model and checked for affected bindings</param>
    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(SearchSource) or nameof(SearchType) or nameof(SearchTodayOnly) or nameof(SearchPinnedOnly))
        {
            OnPropertyChanged(nameof(HasFilters));
        }
        if (e.PropertyName is nameof(SearchText) or nameof(HasFilters))
        {
            OnPropertyChanged(nameof(HasQuery));
        }
        if (e.PropertyName is nameof(HasQuery) or nameof(SearchHasError))
        {
            OnPropertyChanged(nameof(EmptyMessage));
        }
        if (e.PropertyName == nameof(IsSearching))
        {
            OnPropertyChanged(nameof(IsEmpty));
        }
        if (e.PropertyName is nameof(HasQuery) or nameof(IsEmpty) or nameof(SpaceCount))
        {
            OnPropertyChanged(nameof(ResultCount));
        }
    }

    /// <summary>Clears structured search filters while retaining the query and its collection scope.</summary>
    [RelayCommand]
    private void ResetFilters() =>
        ApplySearchInputs(SpaceSearchInputs.Empty with { Text = SearchText, Collection = _searchInputs.Collection });

    /// <summary>Shows or clears slot digits to reflect whether the quick-select modifiers are held.</summary>
    /// <param name="active">Whether the quick-select modifiers are currently active</param>
    public void SetQuickSelectActive(bool active)
    {
        if (_quickSelectActive == active)
        {
            return;
        }
        _quickSelectActive = active;
        if (active)
        {
            AssignSlots();
        }
        else
        {
            ClearSlots();
        }
    }

    /// <summary>Assigns digits to the first ten clips in the current result order.</summary>
    private void AssignSlots()
    {
        ClearSlots();
        foreach (var item in FilteredItems.Take(10))
        {
            _assignedSlots.Add(item);
            item.SlotNumber = _assignedSlots.Count;
        }
    }

    /// <summary>Removes old slot digits, including from clips that left the current results.</summary>
    private void ClearSlots()
    {
        foreach (var item in _assignedSlots)
            item.SlotNumber = 0;
        _assignedSlots.Clear();
    }

    /// <summary>Finds the displayed clip assigned to the requested quick-select digit.</summary>
    /// <param name="slot">Slot number to find, normally 1 through 10</param>
    /// <returns>The first displayed clip with the requested slot number, or null if absent</returns>
    public ClipItem? ItemFromSlot(int slot) =>
        FilteredItems.FirstOrDefault(i => i.SlotNumber == slot);

    /// <summary>The selected clip among the currently displayed results.</summary>
    public ClipItem? SelectedClip => FilteredItems.FirstOrDefault(static i => i.IsSelected);

    /// <summary>Returns the selected result or falls back to the first visible clip.</summary>
    /// <returns>The selected clip, the first visible clip if there is no selection, or null for an empty page</returns>
    public ClipItem? SelectedOrFirst() => SelectedClip ?? FilteredItems.FirstOrDefault();

    /// <summary>Applies selection to exactly one result, or clears it if the index is outside the result list.</summary>
    /// <param name="index">Zero-based result index, or an out-of-range value to clear selection</param>
    public void SelectIndex(int index)
    {
        _pendingUndoSelectionId = null;
        var changed = false;
        for (var i = 0; i < FilteredItems.Count; i++)
        {
            var selected = i == index;
            var item = FilteredItems[i];
            if (item.IsSelected == selected)
            {
                continue;
            }

            item.IsSelected = selected;
            changed = true;
        }

        if (changed)
        {
            OnPropertyChanged(nameof(SelectedClip));
        }
    }

    /// <summary>Empties the query from the search field's own clear button.</summary>
    [RelayCommand]
    private void ClearSearch() => SearchText = string.Empty;

    /// <summary>Selects one specific clip — the quick-slot path knows the item, not its row.</summary>
    /// <param name="item">Clip reference to select if it appears in the current page</param>
    public void SelectItem(ClipItem item)
    {
        var index = FilteredItems.IndexOf(item);
        if (index >= 0)
        {
            SelectIndex(index);
        }
    }

    /// <summary>Selects the latest entry at the front of the current list when opening the panel.</summary>
    public void SelectLast()
    {
        if (FilteredItems.Count == 0)
        {
            return;
        }
        SelectIndex(0);
    }

    /// <summary>Returns the selected card index or -1 when no result is selected.</summary>
    /// <returns>Zero-based index of the first selected card, or -1 if there is no selection</returns>
    public int SelectedIndex()
    {
        for (var i = 0; i < FilteredItems.Count; i++)
        {
            if (FilteredItems[i].IsSelected)
            {
                return i;
            }
        }
        return -1;
    }

    /// <summary>Arrow-key navigation across cards — the panel's only keyboard-driven way to pick
    /// an item beyond the first, before this existed.</summary>
    /// <param name="delta">Signed offset from the current selection, clamped to the result bounds</param>
    public void MoveSelection(int delta)
    {
        if (FilteredItems.Count == 0)
        {
            return;
        }
        var current = SelectedIndex();
        var next = current < 0 ? 0 : Math.Clamp(current + delta, 0, FilteredItems.Count - 1);
        SelectIndex(next);
    }

    /// <summary>Selects the first result for the Home key.</summary>
    public void SelectFirst()
    {
        if (FilteredItems.Count > 0)
        {
            SelectIndex(0);
        }
    }

    /// <summary>Selects the last result for the End key.</summary>
    public void SelectLastInFilter()
    {
        if (FilteredItems.Count > 0)
        {
            SelectIndex(FilteredItems.Count - 1);
        }
    }

    // ----- Quick mode -----

    /// <summary>Advances quick mode through the current results, wrapping at the end.</summary>
    public void QuickModeCycle()
    {
        if (IsSearching || FilteredItems.Count == 0)
        {
            QuickModeReset();
            return;
        }
        var index = _quickModeItem is null ? -1 : FilteredItems.IndexOf(_quickModeItem);
        var next = (index + 1) % FilteredItems.Count;
        _quickModeItem = FilteredItems[next];
        SelectIndex(next);
    }

    /// <summary>Returns the quick-mode target only while its result remains selected and current.</summary>
    /// <returns>The selected quick-mode clip while it remains displayed and search is idle, or null otherwise</returns>
    public ClipItem? QuickModeCurrent()
    {
        return !IsSearching && _quickModeItem is { IsSelected: true } item && FilteredItems.Contains(item)
            ? item : null;
    }

    /// <summary>Drops the quick-mode target at the end of the panel session.</summary>
    public void QuickModeReset() => _quickModeItem = null;

    // ----- Capture -----

    /// <summary>Applies capture settings, then updates a duplicate or archives a new clip and starts enrichment.</summary>
    /// <param name="item">New clipboard or screen capture to admit to history</param>
    /// <param name="archiveRecognizedText">Whether to archive recognized image text as a separate card</param>
    public void AddCaptured(ClipItem item, bool archiveRecognizedText = false) =>
        AddCapture(item, archiveRecognizedText, confirmedText: false);

    /// <summary>Archives the literal plain text explicitly approved in the editor, including code that resembles HTML.</summary>
    /// <param name="item">Text clip containing the literal content approved in the editor</param>
    internal void AddConfirmedText(ClipItem item) => AddCapture(item, archiveRecognizedText: false, confirmedText: true);

    /// <summary>Enforces monitoring, privacy, startup ordering and deduplication for every capture source.</summary>
    /// <param name="item">Captured clip to gate and normalize before admission</param>
    /// <param name="archiveRecognizedText">Whether to archive image OCR text as a separate clip</param>
    /// <param name="confirmedText">Whether explicit text approval bypasses automatic HTML conversion</param>
    private void AddCapture(ClipItem item, bool archiveRecognizedText, bool confirmedText)
    {
        if (!_settings.ClipboardMonitoringEnabled || _settings.Privacy.IsPaused)
        {
            if (item.Type == ClipItemType.Image)
            {
                HistoryStore.DeleteImage(item);
            }
            return;
        }

        if (_startupCaptures is { } pending)
        {
            pending.Add((item, archiveRecognizedText, confirmedText));
            return;
        }

        if (!confirmedText && _settings.AutoPlainText && item.Type == ClipItemType.Text &&
            PlainTextConverter.LooksLikeHtml(item.Text))
        {
            item.Text = PlainTextConverter.ToPlain(item.Text);
            item.Hash = HistoryStore.Sha256Text(item.Text ?? string.Empty);
        }

        AddAcceptedCapture(item, archiveRecognizedText);
        OnCapturedFeedback();
    }

    /// <summary>Admits a capture whose privacy and normalization decisions have already been made.</summary>
    /// <param name="item">Capture already accepted by privacy and normalization checks</param>
    /// <param name="archiveRecognizedText">Whether to archive recognized image text separately, including from an existing duplicate</param>
    /// <param name="delayed">Whether a held capture must be merged by timestamp without superseding newer use</param>
    private void AddAcceptedCapture(ClipItem item, bool archiveRecognizedText, bool delayed = false)
    {
        if (!_settings.SaveDuplicates)
        {
            var existing = Items.FirstOrDefault(i => i.Hash == item.Hash && i.Type == item.Type && !i.IsInTrash);
            if (existing is not null)
            {
                if (_clearingItems?.Contains(existing) == true)
                {
                    HoldRecapture(existing, item, archiveRecognizedText);
                    // Keep the live slot current. A later pin or paste must win if the clear is cancelled.
                    existing.CreatedAt = item.CreatedAt;
                    if (_settings.MoveRecentToTop)
                    {
                        MoveToTop(existing);
                    }
                    RefreshFilter();
                    return;
                }
                // A later capture or paste may have already advanced this card while storage was busy.
                if (!delayed || item.CreatedAt > existing.CreatedAt)
                {
                    existing.CreatedAt = delayed ? item.CreatedAt : DateTime.Now;
                    if (_settings.MoveRecentToTop)
                    {
                        MoveToTop(existing, delayed);
                    }
                }
                if (item.Type == ClipItemType.Image)
                {
                    HistoryStore.DeleteImage(item);
                }
                ScheduleSave();
                RefreshFilter();
                if (archiveRecognizedText)
                {
                    // OcrStatus is transient. Persisted text (including the empty sentinel)
                    // distinguishes a completed pass from a picture still awaiting indexing.
                    if (existing.OcrStatus == OcrStatus.Done ||
                        existing.OcrStatus == OcrStatus.None && existing.OcrText is not null)
                    {
                        AddRecognizedText(existing.FullImageOcrText ?? existing.OcrText);
                    }
                    else if (existing.OcrStatus != OcrStatus.NoText)
                    {
                        _archiveRecognizedText.Add(existing);
                        if (existing.OcrStatus is OcrStatus.Failed or OcrStatus.None)
                        {
                            existing.OcrStatus = OcrStatus.None;
                            _ = EnrichAsync(existing);
                        }
                    }
                }
                return;
            }
        }

        // The first insertion can synchronously populate a visible preview. Set the local
        // classification first, but keep metadata requests behind the existing opt-in.
        string? detectedUrl = null;
        if (item.Type == ClipItemType.Text)
        {
            try
            {
                detectedUrl = UrlDetector.FirstUrl(item.Text);
                if (detectedUrl is not null)
                {
                    item.LinkUrl = detectedUrl;
                }
            }
            catch (RegexMatchTimeoutException)
            {
                // Optional URL detection must not prevent admission of the original text.
            }
        }

        Attach(item);
        if (delayed)
        {
            Items.Insert(DelayedCaptureIndex(item), item);
        }
        else if (_settings.MoveRecentToTop)
        {
            Items.Insert(FirstUnpinnedIndex(), item);
        }
        else
        {
            Items.Add(item);
        }

        TrimOverflow();
        ScheduleSave();
        if (archiveRecognizedText)
        {
            _archiveRecognizedText.Add(item);
        }
        _ = EnrichAsync(item, detectedUrl);
    }

    /// <summary>Archives nonempty text recognized from a screenshot as a separate text clip.</summary>
    /// <param name="recognized">Recognized text to trim and archive if nonblank</param>
    private void AddRecognizedText(string? recognized)
    {
        if (string.IsNullOrWhiteSpace(recognized))
        {
            return;
        }

        var text = recognized.Trim();
        AddCaptured(new ClipItem
        {
            Type = ClipItemType.Text,
            Text = text,
            Hash = HistoryStore.Sha256Text(text),
            SourceApp = "ClipboardPal"
        });
    }

    /// <summary>Applies the configured sound and tray animation after a successful capture.</summary>
    private void OnCapturedFeedback()
    {
        if (_settings.PlaySoundOnCopy)
        {
            _sound.PlayCopySound(_settings.CopySound);
        }
        if (_settings.AnimateTrayOnCopy)
        {
            _tray.AnimateCopy();
        }
    }

    /// <summary>Finds optional link metadata and indexes image text for a captured clip.</summary>
    /// <param name="item">Accepted clip whose URL metadata or image text should be enriched</param>
    /// <param name="detectedUrl">URL found in the admitted text, never an address supplied only by metadata</param>
    private async Task EnrichAsync(ClipItem item, string? detectedUrl = null)
    {
        try
        {
            var cancellationToken = _cts.Token;
            if (detectedUrl is not null && _settings.FetchLinkPreview)
            {
                var preview = await _linkPreview.FetchAsync(detectedUrl, cancellationToken).ConfigureAwait(false);
                if (preview is not null)
                {
                    // Item is already bound to cards — mutate observable state on the UI thread only.
                    _dispatcher.Post(() =>
                    {
                        if (cancellationToken.IsCancellationRequested)
                        {
                            return;
                        }
                        item.LinkPreviewTitle = preview.Title;
                        item.LinkPreviewDescription = preview.Description;
                        if (string.IsNullOrWhiteSpace(item.Title))
                        {
                            item.Title = preview.Title;
                        }
                        ScheduleSave();
                        RefreshFilter();
                    });
                }
            }

            await RecognizeImageAsync(item, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
        catch
        {
            // Enrichment is best-effort.
        }
    }

    /// <summary>
    /// Every captured picture is recognized right away — search and paste-as-text then work on
    /// its contents without any setting to remember.
    /// </summary>
    /// <param name="item">Image card to claim for indexing if an image path exists and OCR has not started</param>
    /// <param name="cancellationToken">Cancellation token for recognition and its pending publication</param>
    private async Task RecognizeImageAsync(ClipItem item, CancellationToken cancellationToken)
    {
        // OcrStatus is already set when the clip arrives from region recognition — that pass
        // has run, and repeating it would only overwrite the result with the same work.
        if (item.Type != ClipItemType.Image || item.OcrStatus != OcrStatus.None || item.ImagePath is null)
        {
            return;
        }

        // Claim the card before yielding so a duplicate, restore or backlog pass cannot
        // enqueue the same picture again. Manual region OCR may take over later.
        var generation = item.BeginOcr();
        try
        {
            var result = await _ocr.RecognizeForIndexAsync(item.ImagePath, cancellationToken).ConfigureAwait(false);
            var recognized = result.Outcome == OcrOutcome.Success ? result.Text : null;

            _dispatcher.Post(() =>
            {
                var archiveText = _archiveRecognizedText.Remove(item);
                if (cancellationToken.IsCancellationRequested)
                {
                    if (item.OcrGeneration == generation)
                    {
                        item.OcrStatus = OcrStatus.None;
                    }
                    return;
                }
                if (item.OcrGeneration != generation)
                {
                    if (result.Outcome is OcrOutcome.Success or OcrOutcome.NoText)
                    {
                        item.FullImageOcrText = recognized ?? string.Empty;
                    }
                    if (archiveText && Items.Contains(item))
                    {
                        AddRecognizedText(recognized);
                    }
                    return;
                }
                if (!string.IsNullOrWhiteSpace(recognized))
                {
                    item.OcrText = recognized;
                    item.OcrError = null;
                    item.OcrStatus = OcrStatus.Done;
                    if (string.IsNullOrWhiteSpace(item.Title))
                    {
                        var line = recognized.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? recognized;
                        item.Title = line.Length > 48 ? line[..48] + "…" : line;
                    }
                    if (archiveText && Items.Contains(item))
                    {
                        AddRecognizedText(recognized);
                    }
                }
                else if (result.Outcome is OcrOutcome.Success or OcrOutcome.NoText)
                {
                    item.OcrStatus = OcrStatus.NoText;
                    // Empty string, not null: the difference marks "checked, nothing found" in the
                    // saved history, so the startup backlog pass does not re-read it every launch.
                    item.OcrText = string.Empty;
                }
                else
                {
                    item.OcrStatus = OcrStatus.Failed;
                    item.OcrError = result.Error;
                }
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _dispatcher.Post(() =>
            {
                _archiveRecognizedText.Remove(item);
                if (item.OcrGeneration == generation)
                {
                    item.OcrStatus = OcrStatus.None;
                }
            });
        }
        catch (Exception ex)
        {
            // A card must never stay stuck on "recognizing".
            _dispatcher.Post(() =>
            {
                _archiveRecognizedText.Remove(item);
                if (item.OcrGeneration != generation || item.OcrStatus != OcrStatus.Running)
                {
                    return;
                }
                item.OcrStatus = OcrStatus.Failed;
                item.OcrError = ex.Message;
            });
        }
    }

    /// <summary>
    /// Recognizes images that predate always-on OCR (their OcrText is still null) so search
    /// covers them too. Keep the next card's status and membership check on the UI thread.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token for the remaining backlog and active recognition</param>
    private async Task OcrBacklogAsync(CancellationToken cancellationToken)
    {
        var backlog = Items
            .Where(static i => i.Type == ClipItemType.Image &&
                               i.OcrStatus == OcrStatus.None &&
                               i.OcrText is null &&
                               i.ImagePath is not null)
            .ToList();

        foreach (var item in backlog)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            if (!item.IsInTrash && Items.Contains(item))
            {
                await RecognizeImageAsync(item, cancellationToken).ConfigureAwait(true);
            }
        }
    }

    /// <summary>Restores a trashed clip or requests paste of a live clip without reordering it first.</summary>
    /// <param name="item">Clip to activate from the panel, including restoring it if it is in trash</param>
    public void RequestPaste(ClipItem item)
    {
        // Activating a trashed clip from any path (click, Enter, quick slot) restores it —
        // pasting deleted content would betray the trash space's contract.
        if (item.IsInTrash)
        {
            Restore(item);
            return;
        }

        // The window marks the clip used after the clipboard accepts it. Moving it here
        // would start a fresh search and invalidate the selection before the write.
        PasteRequested?.Invoke(item);
    }

    /// <summary>Updates a successfully used clip and saves any resulting history changes.</summary>
    /// <param name="item">Clip whose timestamp should advance after delivery succeeded</param>
    public void MarkUsed(ClipItem item)
    {
        var previousDay = item.CreatedAt.Date;
        item.CreatedAt = DateTime.Now;
        if (_settings.MoveRecentToTop)
        {
            MoveToTop(item);
        }
        if (previousDay != item.CreatedAt.Date)
        {
            // Pasting can change date eligibility even when the item stays in place.
            // Invalidate a partially captured snapshot as well as a completed one.
            RefreshFilter();
        }
        ScheduleSave();
    }

    /// <summary>Returns the clip or recognized text with plain-text conversion for the matching actions.</summary>
    /// <param name="item">Clip providing its own text or recognized image text</param>
    /// <param name="action">Requested action that determines whether to convert the text to plain text</param>
    /// <returns>The original or converted text for the requested action, possibly null</returns>
    public string? TextForAction(ClipItem item, ClipAction action)
    {
        var raw = item.Text ?? item.OcrText;
        return action is ClipAction.CopyAsPlainText or ClipAction.PasteAsPlainText
            ? PlainTextConverter.ToPlain(raw)
            : raw;
    }

    /// <summary>Removes the clip from the queue or applies history deletion in the active space.</summary>
    /// <param name="item">Card from the active page, or null when no card was supplied</param>
    [RelayCommand]
    private void Delete(ClipItem? item)
    {
        if (item is null || HasActiveCollection || IsNamedQueueSpace)
        {
            return;
        }

        // In the queue space the bin only takes the clip out of the queue — the clip itself
        // lives in history and deleting it for real from here would be a nasty surprise.
        if (Space == PanelSpace.Queue)
        {
            _queue.Remove(item);
            return;
        }

        // A second click on an outgoing history card must never be treated as a trash deletion.
        var index = IsTrashSpace ? TrashItems.IndexOf(item) : Items.IndexOf(item);
        if (index < 0 || item.IsInTrash != IsTrashSpace)
        {
            return;
        }
        var undo = IsHistorySpace && !_settings.SkipTrash ? new PendingTrashMove(Items, [item], index) : null;
        DeleteCore(item);
        if (undo is not null)
        {
            OfferHistoryUndo(undo);
        }
        ScheduleSave();
        RefreshFilter();
    }

    /// <summary>Removes the clip from the queue and moves it to trash or retires it permanently.</summary>
    /// <param name="item">Card to remove from queue and either trash or retire according to its current state</param>
    private void DeleteCore(ClipItem item)
    {
        // Retention can permanently retire a named member while its clipboard write is pending.
        // Such a removal never sets IsInTrash and need not affect the main queue.
        if (NamedQueue?.ItemIds.Contains(item.Id) == true)
        {
            Interlocked.Increment(ref _fieldQueueRevision);
        }
        _queue.Remove(item);
        ClearRemovedSelection(item);
        if (item.IsInTrash)
        {
            if (TrashItems.Remove(item))
            {
                ForgetTrashMove(item);
                RetireCard(item);
            }
        }
        else if (_settings.SkipTrash)
        {
            Items.Remove(item);
            RetireCard(item);
        }
        else
        {
            Items.Remove(item);
            item.IsInTrash = true;
            item.TrashedAt = DateTime.Now;
            item.IsPinned = false;
            TrashItems.Insert(0, item);
        }
    }

    /// <summary>Returns a clip from trash to history and starts indexing if its image was never recognized.</summary>
    /// <param name="item">Trashed card to restore if it still belongs to the trash list</param>
    [RelayCommand]
    private void Restore(ClipItem? item)
    {
        if (item is null || !item.IsInTrash || !TrashItems.Remove(item))
        {
            return;
        }
        ForgetTrashMove(item);
        ClearRemovedSelection(item);
        item.IsInTrash = false;
        item.TrashedAt = null;
        Attach(item);
        Items.Insert(FirstUnpinnedIndex(), item);
        ScheduleSave();
        RefreshFilter();

        // The startup backlog only walks live history, so a picture that predates always-on
        // OCR and spent that time in the trash would never become searchable.
        if (item.Type == ClipItemType.Image && item.OcrText is null && item.ImagePath is not null)
        {
            _ = RecognizeImageAsync(item, _cts.Token);
        }
    }

    /// <summary>Updates the pinned state and reorders the live history accordingly.</summary>
    /// <param name="item">Live card whose pinned state should be toggled</param>
    [RelayCommand]
    private void TogglePin(ClipItem? item)
    {
        if (item is null || item.IsInTrash)
        {
            return;
        }
        item.IsPinned = !item.IsPinned;
        MoveToTop(item);
        ScheduleSave();
        RefreshFilter();
    }

    /// <summary>Starts title editing for the specified card.</summary>
    /// <param name="item">Card whose title editor should open, if supplied</param>
    [RelayCommand]
    private void Rename(ClipItem? item) => item?.BeginEdit();

    /// <summary>Stages or unstages a live clip for sequential paste.</summary>
    /// <param name="item">Live card to toggle in the main queue when no named queue is active</param>
    [RelayCommand]
    private void ToggleQueue(ClipItem? item)
    {
        if (item is null || item.IsInTrash || IsNamedQueueSpace)
        {
            return;
        }
        // The card toggle always stages into the default queue. Show that queue
        // on the next visit so an explicit addition is not hidden behind a named list.
        LeaveNamedQueue();
        _queue.Toggle(item, _store.UnavailableImagesForQueue);
    }

    /// <summary>Completes an already posted paste from the default queue, even after the tab changed.</summary>
    /// <param name="item">Clip delivered from the main queue whose membership should be consumed</param>
    public void ConsumeFromQueue(ClipItem item)
    {
        if (!_queue.Remove(item))
        {
            ConsumePendingQueueSlot(item);
        }
    }

    /// <summary>Switches the panel to the requested history, queue or trash space.</summary>
    /// <param name="space">Requested space, or the current space to leave its named scope</param>
    [RelayCommand]
    private void SetSpace(PanelSpace space)
    {
        if (Space == space && HasActiveCollection)
        {
            LeaveCollection();
        }
        else if (Space == space && IsNamedQueueSpace)
        {
            LeaveNamedQueue();
        }
        else
        {
            Space = space;
        }
    }

    /// <summary>Applies the clear command to the active space and retires files for permanently deleted clips.</summary>
    [RelayCommand]
    private void ClearUnpinned()
    {
        if (HasActiveCollection || IsNamedQueueSpace)
        {
            return;
        }

        if (Space == PanelSpace.Queue)
        {
            // An empty queue emits no Changed event. An explicit clear still cancels pending re-staging.
            if (_queue.Items.Count == 0)
            {
                _mainQueueRevision++;
            }
            _queue.Clear(_store.UnavailableImagesForQueue);
            return;
        }

        if (Space == PanelSpace.Trash)
        {
            EmptyTrash();
            return;
        }

        ClearHistoryUnpinned();
    }

    /// <summary>Shows a transient message with an optional action (e.g. "Cleared 5 — Undo"),
    /// replacing whatever toast is currently showing.</summary>
    /// <param name="message">Localized message to display</param>
    /// <param name="actionText">Optional label for the toast action</param>
    /// <param name="action">Optional callback for the toast action</param>
    /// <param name="duration">Time until the toast is dismissed automatically</param>
    public void ShowToast(string message, string? actionText, Action? action, TimeSpan duration)
    {
        CancelToastTimer();
        var cts = new CancellationTokenSource();
        _toastCts = cts;
        _pendingTrashMove = null;
        _toastAction = action;
        ToastMessage = message;
        ToastActionText = actionText;

        _ = DismissToastAfterAsync(duration, cts.Token);
    }

    /// <summary>Dismisses a toast only if its own timer is still active after the delay.</summary>
    /// <param name="duration">Time to keep this toast visible</param>
    /// <param name="cancellationToken">Token canceled when this toast is replaced or dismissed</param>
    private async Task DismissToastAfterAsync(TimeSpan duration, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(duration, cancellationToken).ConfigureAwait(true);
            cancellationToken.ThrowIfCancellationRequested();
            DismissToast();
        }
        catch (OperationCanceledException)
        {
            // Replaced by a newer toast, or dismissed early — nothing to do.
        }
    }

    /// <summary>Runs the current toast action after releasing the toast and its timer.</summary>
    [RelayCommand]
    private void ToastAction()
    {
        var move = _pendingTrashMove;
        var action = _toastAction;
        DismissToast();
        if (move is not null)
        {
            UndoHistoryMove(move);
            return;
        }
        action?.Invoke();
    }

    /// <summary>Clears the current toast and releases any clips captured by its action.</summary>
    [RelayCommand]
    private void DismissToast()
    {
        CancelToastTimer();
        _pendingTrashMove = null;
        _toastAction = null;
        ToastMessage = null;
        ToastActionText = null;
    }

    /// <summary>Cancels and disposes the timer for the superseded or dismissed toast.</summary>
    private void CancelToastTimer()
    {
        var timer = _toastCts;
        _toastCts = null;
        timer?.Cancel();
        timer?.Dispose();
    }

    private const int TrashRetentionDays = 30;

    /// <summary>Moves expired history entries and retires trash that has reached its own retention cutoff.</summary>
    private void ApplyRetention()
    {
        var changed = false;

        foreach (var item in HistoryRetentionHelper.Expired(Items, _settings.HistoryRetention, DateTime.Now).ToList())
        {
            DeleteCore(item);
            changed = true;
        }

        if (PurgeExpiredTrash() || changed)
        {
            ScheduleSave();
            RefreshFilter();
        }
    }

    /// <summary>Purges trash on its own schedule, honoring the review window for restored archives.</summary>
    private bool PurgeExpiredTrash()
    {
        var reviewingTrash = _settings.RestoredTrashReviewUntilUtc is { } reviewUntil && DateTime.UtcNow < reviewUntil;
        var trashCutoff = reviewingTrash ? DateTime.MinValue : DateTime.Now.AddDays(-TrashRetentionDays);
        var expired = TrashItems.Where(i => i.TrashedAt is { } t && t < trashCutoff).ToList();
        foreach (var item in expired)
        {
            DeleteCore(item);
        }
        return expired.Count > 0;
    }

    /// <summary>Schedules retention on the panel dispatcher until shutdown cancels the timer.</summary>
    /// <param name="cancellationToken">Lifetime token that ends the periodic retention loop</param>
    private async Task RetentionLoopAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
        {
            // The tick resumes on a thread-pool thread, but ApplyRetention edits Items/TrashItems
            // and reconciles FilteredItems, which the panel is bound to — UI thread only.
            _dispatcher.Post(ApplyRetention);
        }
    }

    /// <summary>Moves a live clip to the front of its pinned or unpinned section.</summary>
    /// <param name="item">Live card to reposition within its pinned or unpinned section</param>
    /// <param name="delayed">Whether to calculate placement using the held capture timestamp</param>
    private void MoveToTop(ClipItem item, bool delayed = false)
    {
        var oldIndex = Items.IndexOf(item);
        if (oldIndex < 0)
        {
            return;
        }
        var newIndex = delayed ? DelayedCaptureIndex(item) : item.IsPinned ? 0 : FirstUnpinnedIndex();
        if (oldIndex < newIndex)
        {
            newIndex--;
        }
        if (oldIndex != newIndex)
        {
            Items.Move(oldIndex, newIndex);
        }
    }

    /// <summary>Merge a held capture into the recent prefix or appended suffix without reordering other cards.</summary>
    /// <param name="item">Held capture whose timestamp and pinned state determine placement</param>
    /// <returns>Insertion index that preserves the surrounding cards' order</returns>
    private int DelayedCaptureIndex(ClipItem item)
    {
        if (!_settings.MoveRecentToTop)
        {
            var end = Items.Count;
            while (end > 0 && !Items[end - 1].IsPinned && Items[end - 1].CreatedAt > item.CreatedAt)
            {
                end--;
            }
            return end;
        }

        var index = item.IsPinned ? 0 : FirstUnpinnedIndex();
        while (index < Items.Count && Items[index].IsPinned == item.IsPinned &&
            (Items[index] == item || Items[index].CreatedAt > item.CreatedAt))
        {
            index++;
        }
        return index;
    }

    /// <summary>Returns the first insertion point after all currently pinned clips.</summary>
    /// <returns>Index of the first unpinned clip, or the item count when the pinned section reaches the end</returns>
    private int FirstUnpinnedIndex()
    {
        for (var i = 0; i < Items.Count; i++)
        {
            if (!Items[i].IsPinned)
            {
                return i;
            }
        }
        return Items.Count;
    }

    /// <summary>Evicts the oldest unpinned clips above the configured history limit, preserving pinned clips.</summary>
    private void TrimOverflow()
    {
        var overflow = Items.Count - Math.Max(0, _settings.MaxHistoryItems);
        if (overflow <= 0)
        {
            return;
        }

        // Until storage decides the clear, old pins must not evict the only post-confirmation copy.
        if (_clearingItems is not null || _trimAfterClear)
        {
            _trimAfterClear = true;
            return;
        }

        // The display order can diverge from recency. When dates tie, keep evicting from the tail.
        if (overflow == 1)
        {
            ClipItem? victim = null;
            for (var index = Items.Count - 1; index >= 0; index--)
            {
                var item = Items[index];
                if (!item.IsPinned && (victim is null || item.CreatedAt < victim.CreatedAt))
                {
                    victim = item;
                }
            }

            if (victim is null)
            {
                return;
            }

            DeleteCore(victim);
        }
        else
        {
            var victims = HistoryRetentionSelection.OldestUnpinned(Items, overflow).ToArray();

            if (victims.Length == 0)
            {
                return;
            }

            foreach (var victim in victims)
            {
                DeleteCore(victim);
            }
        }

        ScheduleSave();
        RefreshFilter();
    }
}
