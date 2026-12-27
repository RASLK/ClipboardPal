using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.ViewModels;

namespace ClipboardPal;

internal partial class MainWindow
{
    private readonly List<ClipItem> _combined = [];
    private IDisposable? _pauseTimer;
    private int _searchSession;
    private bool _changingQuery;
    private bool _preparingRememberedSearch;
    private ClipItem? _selectionAfterSearch;
    internal Window? ToolsEditor { get; private set; }
    private bool _toolsOpen => ToolsEditor is not null;
    private volatile MenuFlyout? _panelMenu;

    /// <summary>
    /// Invalidates pending interaction when query inputs change and resets scrolling once the new result is ready
    /// </summary>
    /// <param name="sender">View model reporting a property change</param>
    /// <param name="e">Property name identifying the changed search or space state</param>
    private void PanelStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (IsPanelOnScreen && e.PropertyName == nameof(MainViewModel.ObservationBlockKey))
        {
            UpdatePauseState();
        }
        if (e.PropertyName is nameof(MainViewModel.SearchText) or nameof(MainViewModel.HasFilters) or
            nameof(MainViewModel.UseRegex) or nameof(MainViewModel.Space) or nameof(MainViewModel.ActiveCollection) ||
            e.PropertyName == nameof(MainViewModel.NamedQueueId) && _viewModel.IsQueueSpace)
        {
            _searchSession++;
            _viewModel.QuickModeReset();
            if (IsPanelOnScreen)
            {
                _clipActions.Cancel();
            }
            if (!_preparingRememberedSearch)
            {
                _selectionAfterSearch = null;
                _changingQuery = _viewModel.IsSearching;
                if (!_changingQuery)
                {
                    ResetSearchPosition();
                }
            }
        }
        if (e.PropertyName == nameof(MainViewModel.IsSearching) && !_viewModel.IsSearching &&
            IsPanelOnScreen && !_preparingRememberedSearch)
        {
            if (_changingQuery)
            {
                _changingQuery = false;
                ResetSearchPosition();
            }
            else
            {
                RestoreSelectionAfterSearch();
            }
        }
        if (e.PropertyName is nameof(MainViewModel.Space) or nameof(MainViewModel.ActiveCollection) ||
            e.PropertyName == nameof(MainViewModel.NamedQueue) && _viewModel.IsQueueSpace)
        {
            ClearCombination();
            ResetCardPress();
        }
        if (e.PropertyName is nameof(MainViewModel.IsSearching) or nameof(MainViewModel.Space) or
            nameof(MainViewModel.SelectedClip) or nameof(MainViewModel.ActiveCollection) or nameof(MainViewModel.IsEmpty) or
            nameof(MainViewModel.NamedQueue) or nameof(MainViewModel.NamedQueueBusy) or nameof(MainViewModel.NamedQueueNeedsReload))
        {
            SchedulePaletteRefresh();
            RefreshActionBar();
        }
        else if (e.PropertyName == nameof(MainViewModel.HasToast))
        {
            RefreshActionBar();
        }
    }

    /// <summary>Captures the selected card before clearing the previous panel session's search queries.</summary>
    private void PreparePanelSearch()
    {
        var rememberPosition = _settings.RememberCardPosition;
        var selected = rememberPosition ? _viewModel.SelectedIndex() : -1;
        _selectionAfterSearch = selected >= 0 ? _viewModel.FilteredItems[selected] : null;
        _preparingRememberedSearch = rememberPosition;
        if (rememberPosition)
        {
            _changingQuery = false;
        }
        try
        {
            _viewModel.PrepareSearchForPanelOpen(rememberPosition);
        }
        finally
        {
            _preparingRememberedSearch = false;
        }
    }

    /// <summary>Restores a remembered or moved card by identity once the new results are visible.</summary>
    private void RestoreSelectionAfterSearch()
    {
        if (_selectionAfterSearch is not { } item)
        {
            return;
        }
        _selectionAfterSearch = null;
        var position = _viewModel.FilteredItems.IndexOf(item);
        if (position < 0)
        {
            ResetSearchPosition();
            return;
        }

        _viewModel.SelectIndex(position);
        ScrollSelectedIntoView();
    }

    /// <summary>
    /// Returns the clip viewport to the start and selects its first result when configured
    /// </summary>
    private void ResetSearchPosition()
    {
        ClipsScroll.Offset = default;
        if (_settings.SelectLastOnOpen)
        {
            _viewModel.SelectFirst();
        }
    }

    /// <summary>
    /// Routes panel shortcuts to pause, space cycling, marking, text tools, and rename
    /// </summary>
    /// <param name="e">Pressed key and modifiers for shortcut matching</param>
    /// <returns>Whether a panel action consumed the shortcut, with search undo left to the text box when it owns editing</returns>
    private bool HandlePanelShortcut(KeyEventArgs e)
    {
        if (e.Key == Key.P && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift))
        {
            TogglePause();
            return true;
        }
        if (e.Key == Key.Tab && e.KeyModifiers is KeyModifiers.Control or (KeyModifiers.Control | KeyModifiers.Shift))
        {
            var step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1;
            _viewModel.Space = (PanelSpace)(((int)_viewModel.Space + step + 3) % 3);
            SearchBox.Focus();
            return true;
        }

        if (e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta)
        {
            switch (e.Key)
            {
                case Key.Z when !IsGlobalChord(e.Key, e.KeyModifiers):
                    // Search editing, including a cleared query, keeps its own undo stack.
                    if (SearchBox.IsFocused && (_editingSearch || SearchBox.CanUndo || !string.IsNullOrEmpty(SearchBox.Text)))
                    {
                        return false;
                    }
                    return _viewModel.TryUndoHistoryMove();
                case Key.Space when !_viewModel.IsSearching:
                    if (_viewModel.SelectedOrFirst() is { } item)
                    {
                        ToggleCombination(item);
                    }
                    return true;
                case Key.E:
                    ShowTextTools();
                    return true;
            }
        }

        if (e.Key == Key.F2 && e.KeyModifiers == KeyModifiers.None && !_viewModel.IsSearching &&
            _viewModel.SelectedOrFirst() is { } selected)
        {
            BeginRename(selected);
            return true;
        }
        return false;
    }

    /// <summary>
    /// Realizes and selects the target card before focusing its editor, and cancels editing when that editor cannot be found
    /// </summary>
    /// <param name="item">Clip whose title should become editable</param>
    private void BeginRename(ClipItem item)
    {
        _viewModel.SelectItem(item);
        ScrollSelectedIntoView();
        _viewModel.RenameCommand.Execute(item);
        // Wait for the virtualization pass before finding the editor for this exact clip
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsPanelOnScreen || !item.IsEditing)
            {
                return;
            }
            var index = _viewModel.FilteredItems.IndexOf(item);
            var editor = index < 0 ? null : ClipsList.ContainerFromIndex(index)?.GetVisualDescendants()
                .OfType<TextBox>().FirstOrDefault(box => box.IsVisible && ReferenceEquals(box.DataContext, item));
            if (editor is null)
            {
                item.CancelEdit();
                return;
            }
            editor.Focus();
            editor.SelectAll();
        }, DispatcherPriority.Loaded);
    }

    /// <summary>Returns to editing the corrected query without triggering a clipboard action.</summary>
    /// <param name="sender">Suggestion button whose tag carries the replacement query</param>
    /// <param name="e">Routed click notification</param>
    private void Correction_Click(object? sender, RoutedEventArgs e)
    {
        if (IsPanelOnScreen && sender is Button { Tag: SearchCorrection suggestion } &&
            _viewModel.AcceptCorrection(suggestion))
        {
            _editingSearch = true;
            SearchBox.Focus();
            SearchBox.CaretIndex = _viewModel.SearchText.Length;
        }
    }

    /// <summary>
    /// Builds the filter menu from the active history filters and current source names
    /// </summary>
    /// <param name="sender">Filter button raising the event</param>
    /// <param name="e">Routed click event</param>
    private void Filters_Click(object? sender, RoutedEventArgs e)
    {
        var menu = new MenuFlyout();
        AddChoice(
            menu: menu,
            title: _l10n["filters.any"],
            run: () => _viewModel.SearchType = null,
            selected: _viewModel.SearchType is null);
        AddChoice(
            menu: menu,
            title: _l10n["type.text"],
            run: () => _viewModel.SearchType = ClipItemType.Text,
            selected: _viewModel.SearchType == ClipItemType.Text);
        AddChoice(
            menu: menu,
            title: _l10n["type.image"],
            run: () => _viewModel.SearchType = ClipItemType.Image,
            selected: _viewModel.SearchType == ClipItemType.Image);
        menu.Items.Add(new Separator());
        AddChoice(
            menu: menu,
            title: _l10n["filters.pinned"],
            run: () => _viewModel.SearchPinnedOnly = !_viewModel.SearchPinnedOnly,
            selected: _viewModel.SearchPinnedOnly);
        AddChoice(
            menu: menu,
            title: _l10n["filters.today"],
            run: () => _viewModel.SearchTodayOnly = !_viewModel.SearchTodayOnly,
            selected: _viewModel.SearchTodayOnly);
        var sources = new MenuItem { Header = _l10n["filters.source"] };
        sources.Items.Add(Choice(_l10n["filters.any"], () => _viewModel.SearchSource = null, _viewModel.SearchSource is null));
        foreach (var source in _viewModel.GetSearchSources())
            sources.Items.Add(Choice(source, () => _viewModel.SearchSource = source, _viewModel.SearchSource == source));
        menu.Items.Add(sources);
        menu.Items.Add(new Separator());
        AddChoice(menu, _l10n["filters.reset"], () => _viewModel.ResetFiltersCommand.Execute(null));
        AddSavedSearchMenu(menu);
        ShowPanelMenu(menu, FilterButton);
    }

    /// <summary>
    /// Builds panel options for pause, unmarking, and the current clear action
    /// </summary>
    /// <param name="sender">Options button raising the event</param>
    /// <param name="e">Routed click event</param>
    private void Options_Click(object? sender, RoutedEventArgs e)
    {
        var menu = new MenuFlyout();
        var view = BuildPanelViewMenu(menu);
        view.Icon = MenuGlyph(GlyphRole.Panel);
        var library = new MenuItem { Header = _l10n["panel.menu.library"], Icon = MenuGlyph(GlyphRole.History) };
        var card = new MenuItem { Header = _l10n["panel.menu.card"], Icon = MenuGlyph(GlyphRole.Options) };
        MenuItem? palette = null;
        var directActions = new List<MenuItem>();
        var target = CurrentCommandTarget();
        var item = target.Item;
        // Keep the entire first level reachable in a default-height dock. The palette and keys use the same commands.
        foreach (var shortcut in PanelShortcuts)
        {
            if (shortcut.Command is PanelCommand.Layout or PanelCommand.SavedSearches or PanelCommand.DefaultQueue)
            {
                continue;
            }
            if (_viewModel.IsTrashSpace && shortcut.Command is not (PanelCommand.Paste or PanelCommand.Find or
                PanelCommand.OpenPalette or PanelCommand.Templates or PanelCommand.Collections or PanelCommand.NamedQueues or PanelCommand.ReceiveClip))
            {
                continue;
            }
            if (shortcut.Command == PanelCommand.ToggleQueue && _viewModel.IsNamedQueueSpace)
            {
                continue;
            }
            if (shortcut.Command is PanelCommand.PasteFields or PanelCommand.QueueFront or PanelCommand.QueueUp or PanelCommand.QueueDown &&
                !_viewModel.IsQueueSpace)
            {
                continue;
            }
            var label = DescribeCommand(shortcut, item);
            var choice = Choice(label.ToString(), async () =>
            {
                if (shortcut.Command == PanelCommand.PasteFields)
                {
                    // A delayed native echo from the popup must not dismiss the preview it just opened.
                    Volatile.Write(ref _suppressDismissUntil, Environment.TickCount64 + 600);
                }
                menu.Hide();
                if (CommandUsesSelection(shortcut.Command) && target != CurrentCommandTarget())
                {
                    return;
                }
                await ExecutePanelCommandAsync(shortcut.Command, item);
            });
            if (shortcut.Command == PanelCommand.PasteFields)
            {
                // A separate PopupRoot may own the activating Enter while its repeats reach the main window.
                choice.AddHandler(
                    routedEvent: KeyDownEvent,
                    handler: FieldMenu_KeyDown,
                    routes: RoutingStrategies.Tunnel,
                    handledEventsToo: true);
                choice.AddHandler(
                    routedEvent: KeyUpEvent,
                    handler: Window_KeyUp,
                    routes: RoutingStrategies.Tunnel,
                    handledEventsToo: true);
            }
            choice.Icon = MenuGlyph(label.Icon);
            choice.IsEnabled = CanExecutePanelCommand(shortcut.Command, item);
            switch (shortcut.Command)
            {
                case PanelCommand.Find:
                    view.Items.Add(new Separator());
                    view.Items.Add(choice);
                    break;
                case PanelCommand.Templates or PanelCommand.Collections or PanelCommand.NamedQueues or PanelCommand.SendClip or PanelCommand.ReceiveClip:
                    library.Items.Add(choice);
                    break;
                case PanelCommand.Paste or PanelCommand.Copy or PanelCommand.PasteFields:
                    directActions.Add(choice);
                    break;
                case PanelCommand.OpenPalette:
                    palette = choice;
                    break;
                default:
                    card.Items.Add(choice);
                    break;
            }
        }
        if (palette is not null)
        {
            menu.Items.Add(palette);
        }
        menu.Items.Add(view);
        menu.Items.Add(library);
        menu.Items.Add(new Separator());
        foreach (var action in directActions)
        {
            menu.Items.Add(action);
        }
        if (_combined.Count > 0)
        {
            card.Items.Add(Choice(_l10n["tools.unmark"], ClearCombination));
        }
        if (card.Items.Count > 0)
        {
            menu.Items.Add(card);
        }
        menu.Items.Add(new Separator());
        if (_viewModel.ObservationBlockKey is { } blocked)
        {
            AddChoice(menu, _l10n[blocked] + " · " + _l10n["tray.settings"], () =>
            {
                HidePanel();
                _openSettings();
            }, icon: GlyphRole.Privacy);
        }
        else if (_settings.Privacy.IsPaused)
        {
            AddChoice(
                menu: menu,
                title: _l10n["privacy.resume"],
                run: () => PauseFor(0),
                icon: GlyphRole.Privacy);
        }
        else
        {
            var pause = new MenuItem { Header = _l10n["privacy.pause"], Icon = MenuGlyph(GlyphRole.Privacy),
                IsEnabled = _settings.ClipboardMonitoringEnabled };
            foreach (var minutes in new[] { 5, 15, 30, 60 })
                pause.Items.Add(Choice(string.Format(_l10n["privacy.minutes"], minutes), () => PauseFor(minutes)));
            menu.Items.Add(pause);
        }
        if (_viewModel.IsNamedQueueSpace)
        {
            AddChoice(menu, _l10n["namedQueue.leave"], _viewModel.LeaveNamedQueue);
        }
        else if (_viewModel.HasActiveCollection)
        {
            AddChoice(menu, _l10n["clipList.leave"], _viewModel.LeaveCollection);
        }
        else
        {
            AddChoice(
                menu: menu,
                title: _viewModel.ClearTooltip,
                run: () =>
            {
                menu.Hide();
                RequestPanelClear(fromTray: false);
            },
                icon: GlyphRole.Delete);
        }
        ShowPanelMenu(menu, OptionsButton);
    }

    /// <summary>
    /// Opens one tracked popup and invalidates quick-mode state so the popup owns subsequent key input
    /// </summary>
    /// <param name="menu">Menu taking over panel interaction</param>
    /// <param name="anchor">Button used to place the popup</param>
    private void ShowPanelMenu(MenuFlyout menu, Button anchor)
    {
        _panelMenu?.Hide();
        _panelMenu = menu;
        _searchSession++;
        _clipActions.Cancel();
        _viewModel.QuickModeReset();
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(_panelMenu, menu))
            {
                _panelMenu = null;
            }
        };
        menu.ShowAt(anchor);
    }

    /// <summary>
    /// Appends a configured command or checked option to an existing menu
    /// </summary>
    /// <param name="menu">Menu receiving the new item</param>
    /// <param name="title">Text visible in the menu</param>
    /// <param name="run">Action invoked on click</param>
    /// <param name="selected">Checked state for a toggle, or null for a command</param>
    /// <param name="icon">Optional theme artwork for the top-level action.</param>
    private static void AddChoice(MenuFlyout menu, string title, Action run, bool? selected = null, GlyphRole? icon = null)
    {
        var choice = Choice(title, run, selected);
        if (icon is { } role)
        {
            choice.Icon = MenuGlyph(role);
        }
        menu.Items.Add(choice);
    }

    /// <summary>Keeps the active panel theme and a consistent hit area in the command menu.</summary>
    /// <param name="role">Artwork role for the command</param>
    /// <returns>Theme-aware glyph sized for a command menu row</returns>
    private static ThemeGlyph MenuGlyph(GlyphRole role) => new() { Role = role, Width = 16, Height = 16 };

    /// <summary>
    /// Builds a menu item with optional check state and a callback dedicated to the selected action
    /// </summary>
    /// <param name="title">Text visible in the menu</param>
    /// <param name="run">Action invoked on selection</param>
    /// <param name="selected">Checked state for a toggle, or null when no check mark is used</param>
    /// <returns>Menu item that invokes the supplied callback and shows a check box when a toggle state is supplied</returns>
    private static MenuItem Choice(string title, Action run, bool? selected = null)
    {
        var choice = new MenuItem { Header = title };
        if (selected.HasValue)
        {
            choice.ToggleType = MenuItemToggleType.CheckBox;
            choice.IsChecked = selected.Value;
        }
        choice.Click += (_, _) => run();
        return choice;
    }

    /// <summary>
    /// Toggles a 15-minute capture pause while monitoring is enabled and flashes the resulting status
    /// </summary>
    internal void TogglePause()
    {
        if (_viewModel.ObservationBlockKey is not null)
        {
            _openSettings();
            return;
        }
        PauseFor(_settings.Privacy.IsPaused ? 0 : 15);
        _feedback.Flash(ClipboardPal.Core.Abstractions.FeedbackKind.Success,
            caption: _settings.Privacy.IsPaused ? PauseIndicator.Text : _l10n["row.monitor"]);
    }

    /// <summary>
    /// Starts a temporary capture pause or resumes it, then refreshes the panel indicator
    /// </summary>
    /// <param name="minutes">Number of minutes to pause, or zero to resume</param>
    private void PauseFor(int minutes)
    {
        if (minutes > 0)
        {
            _settings.Privacy.Pause(TimeSpan.FromMinutes(minutes));
        }
        else
        {
            _settings.Privacy.Resume();
        }
        UpdatePauseState();
    }

    /// <summary>
    /// Refreshes the localized pause deadline and schedules the next update when the current pause expires
    /// </summary>
    private void UpdatePauseState()
    {
        _pauseTimer?.Dispose();
        _pauseTimer = null;
        _viewModel.RefreshObservationMessage();
        var blocked = _viewModel.ObservationBlockKey;
        var until = _settings.Privacy.Until;
        OptionsButton.Classes.Set("active", blocked is not null || until.HasValue);
        PauseIndicator.IsVisible = blocked is not null || until.HasValue;
        if (blocked is not null)
        {
            PauseIndicator.Text = _l10n[blocked];
        }
        else if (until.HasValue)
        {
            PauseIndicator.Text = string.Format(_l10n["privacy.until"], until.Value.LocalDateTime);
            var remaining = until.Value - DateTimeOffset.UtcNow;
            _pauseTimer = DispatcherTimer.RunOnce(UpdatePauseState,
                remaining > TimeSpan.Zero ? remaining : TimeSpan.FromSeconds(1));
        }
    }

    /// <summary>
    /// Marks or unmarks an text or image clip in selection order and invalidates any armed paste
    /// </summary>
    /// <param name="item">Clip whose mark state should change</param>
    private void ToggleCombination(ClipItem item)
    {
        if (!_combined.Contains(item) && (!CanUseMarkedItem(item) ||
            (!item.IsImage && string.IsNullOrEmpty(item.Text ?? item.OcrText))))
        {
            _viewModel.ShowToast(
                message: _l10n["tools.nothing"],
                actionText: null,
                action: null,
                duration: TimeSpan.FromSeconds(3));
            return;
        }
        _clipActions.Cancel();
        _viewModel.QuickModeReset();
        if (!_combined.Remove(item))
        {
            _combined.Add(item);
        }
        item.IsMarked = _combined.Contains(item);
        UpdateCombination();
    }

    /// <summary>
    /// Removes every clip from the current text combination and clears its visual marks
    /// </summary>
    private void ClearCombination()
    {
        foreach (var item in _combined)
            item.IsMarked = false;
        _combined.Clear();
        UpdateCombination();
    }

    /// <summary>Prunes marks after live history removes or replaces cards, independently of the visible search.</summary>
    /// <param name="sender">Live history collection reporting the change</param>
    /// <param name="e">Change notification identifying removed, replaced, or reset cards for mark cleanup</param>
    private void HistoryMarksChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_combined.Count == 0 || e.Action is NotifyCollectionChangedAction.Add or NotifyCollectionChangedAction.Move)
        {
            return;
        }

        if (_combined.RemoveAll(RemoveRetiredMark) > 0)
        {
            // An Enter already waiting on search or a native receipt belonged to the old selection.
            _searchSession++;
            if (_panelMenu?.Target == OptionsButton)
            {
                _panelMenu.Hide();
            }
            UpdateCombination();
            RefreshCommandPalette();
        }

        /// <summary>Clears the mark only if the card was affected and has left the live history.</summary>
        bool RemoveRetiredMark(ClipItem item)
        {
            if ((e.Action != NotifyCollectionChangedAction.Reset && e.OldItems?.Contains(item) != true) ||
                _viewModel.Items.Contains(item))
            {
                return false;
            }

            item.IsMarked = false;
            return true;
        }
    }

    /// <summary>
    /// Reflects the current number of marked clips in the panel controls
    /// </summary>
    private void UpdateCombination()
    {
        _markRevision++;
        RefreshActionBar();
        MarkedCount.IsVisible = _combined.Count != 0;
        MarkedCount.Text = _combined.Count.ToString();
        TextToolsButton.Classes.Set("active", _combined.Count != 0);
        UpdateCombinationCaption();
    }

    /// <summary>Keeps the visible tool, tooltip and accessible label in sync with the marked cards.</summary>
    private void UpdateCombinationCaption()
    {
        var images = HasImagePair;
        var caption = _l10n[images ? "imageCompare.start" : "tools.title"];
        CombinationGlyph.Role = images ? GlyphRole.ClipImage : GlyphRole.Text;
        AutomationProperties.SetName(TextToolsButton, caption);
        ToolTip.SetTip(TextToolsButton, _combined is [{ IsImage: true }] ? _l10n["imageCompare.needPair"] : caption);
    }

    /// <summary>
    /// Opens the tool associated with the marked cards
    /// </summary>
    /// <param name="sender">Text tools button raising the event</param>
    /// <param name="e">Routed click event</param>
    private void TextTools_Click(object? sender, RoutedEventArgs e) => OpenCombination();

    /// <summary>Routes image pairs to a visual comparison. Ctrl/Cmd+E still opens text tools for OCR.</summary>
    private void OpenCombination()
    {
        if (HasImagePair)
        {
            StartImageComparison();
        }
        else
        {
            ShowTextTools();
        }
    }

    /// <summary>Restricts marked operations to live clips allowed by the current privacy preferences.</summary>
    /// <param name="item">Marked clip to validate against live history</param>
    /// <returns>Whether the card is still live, outside the trash, and allowed under the current visibility settings</returns>
    private bool CanUseMarkedItem(ClipItem item) => !item.IsInTrash && _viewModel.Items.Contains(item) &&
        (!_settings.HideExcludedAppHistory || !_settings.IsAppExcluded(item.SourceApp));

    /// <summary>Requires both marked clips to still be present, in the same order, with actual text.</summary>
    /// <returns>Whether the current panel can compare exactly two marked live cards with nonblank text or OCR</returns>
    private bool CanCompareMarkedClips() =>
        !_viewModel.IsTrashSpace && _combined.Count == 2 &&
        _combined.All(item => CanUseMarkedItem(item) &&
            !string.IsNullOrWhiteSpace(item.Text ?? item.OcrText));

    /// <summary>Snapshots marked text before hiding the panel, which clears the selection.</summary>
    /// <param name="tool">Comparison or template command, or <c>null</c> for the text draft editor</param>
    /// <param name="selected">Selected card to supply initial text when opening templates</param>
    private void ShowTextTools(PanelCommand? tool = null, ClipItem? selected = null)
    {
        if (_toolsOpen || _viewModel.IsSearching || _viewModel.IsTrashSpace ||
            (tool == PanelCommand.Compare && !CanCompareMarkedClips()))
        {
            return;
        }
        if (tool != PanelCommand.Templates && _combined.Count > 0)
        {
            var missing = _combined.Any(item => !CanUseMarkedItem(item));
            if (missing || _combined.Any(item => string.IsNullOrEmpty(item.Text ?? item.OcrText)))
            {
                var message = missing ? "tools.nothing" :
                    _combined.All(item => item.IsImage) && !HasImagePair ? "imageCompare.needPair" : "imageCompare.mixed";
                _viewModel.ShowToast(
                    message: _l10n[message],
                    actionText: null,
                    action: null,
                    duration: TimeSpan.FromSeconds(4));
                return;
            }
        }
        var templateInput = selected is { IsInTrash: false } && _viewModel.FilteredItems.Contains(selected)
            ? selected.Text ?? selected.OcrText : null;
        var items = _combined.Count > 0
            ? _combined.ToArray()
            : _viewModel.SelectedOrFirst() is { } current ? [current] : Array.Empty<ClipItem>();
        var parts = items.Select(i => i.Text ?? i.OcrText).OfType<string>().ToArray();
        ShowToolsEditor(tool switch
        {
            PanelCommand.Compare => new TextComparisonWindow(parts[0], parts[1], _l10n),
            PanelCommand.Templates => new ClipTemplatesWindow(templateInput, _l10n, _clipboard),
            _ => new TextToolsWindow(parts, _l10n, _clipboard)
        });
    }

    /// <summary>Keeps one owned editor and closes its draft when the main window shuts down.</summary>
    /// <param name="editor">Tool window that owns the draft until it closes</param>
    private void ShowToolsEditor(Window editor)
    {
        ToolsEditor = editor;
        Closed += CloseEditor;
        editor.Closed += (_, _) =>
        {
            Closed -= CloseEditor;
            ToolsEditor = null;
        };
        HidePanel();
        editor.Show();
        editor.Activate();

        /// <summary>Closes this panel's current editor during shutdown.</summary>
        void CloseEditor(object? sender, EventArgs args) => editor.Close();
    }
}
