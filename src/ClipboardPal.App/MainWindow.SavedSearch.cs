using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using ClipboardPal.Core.Services;
using ClipboardPal.Platform;

namespace ClipboardPal;

internal partial class MainWindow
{
    private readonly HashSet<PhysicalKey> _libraryEnterKeys = [];
    private Task? _libraryClosed;
    internal Window? LibraryWindow { get; private set; }
    internal IClipListStore CollectionStore { get; init; } = new ClipListStore();

    /// <summary>Adds the collection library to the current filter menu.</summary>
    /// <param name="menu">Filter menu receiving library commands for the current workspace</param>
    private void AddSavedSearchMenu(MenuFlyout menu)
    {
        menu.Items.Add(new Separator());
        AddChoice(menu, _l10n["clipList.title"], async () =>
        {
            menu.Hide();
            await OpenClipCollectionsAsync();
        });
        AddChoice(menu, _l10n["clipList.queue.title"], async () =>
        {
            menu.Hide();
            await OpenNamedQueuesAsync();
        });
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
            AddChoice(menu, _l10n["savedSearch.title"], async () =>
            {
                menu.Hide();
                await OpenSavedSearchesAsync();
            });
        }
    }

    /// <summary>Shows saved rules only when their complete scope can be expressed in a rule.</summary>
    /// <param name="store">Optional store for saved search rules, with the dialog default used when omitted</param>
    internal Task OpenSavedSearchesAsync(ISavedSearchStore? store = null)
    {
        if (_viewModel.HasActiveCollection || _viewModel.IsNamedQueueSpace)
        {
            return Task.CompletedTask;
        }
        return ShowLibraryAsync<SavedSearchCriteria>(
            () => new SavedSearchWindow(_viewModel.CaptureSavedSearch(), _l10n, store),
            (_, chosen) =>
            {
                if (chosen is not null)
                {
                    _viewModel.ApplySavedSearch(chosen);
                }
            });
    }

    /// <summary>Opens the history collection editor for the selected card.</summary>
    internal Task OpenClipCollectionsAsync() => OpenListsAsync(ClipListKind.Collection);

    /// <summary>Opens the ordered queue editor for the selected card.</summary>
    internal Task OpenNamedQueuesAsync() => OpenListsAsync(ClipListKind.Queue);

    /// <summary>Reloads the ordered list after a persistence conflict without replaying the paste.</summary>
    /// <param name="sender">Queue review button raising the event</param>
    /// <param name="e">Routed click notification</param>
    private async void ReloadQueue_Click(object? sender, RoutedEventArgs e) => await OpenNamedQueuesAsync();

    /// <summary>Captures a stable card identity and reconciles every committed edit, including on dismissal.</summary>
    /// <param name="kind">Whether the editor manages manual collections or named queues</param>
    private Task OpenListsAsync(ClipListKind kind)
    {
        var selected = _viewModel.IsSearching || _viewModel.IsTrashSpace ? null : _viewModel.SelectedOrFirst();
        var current = kind == ClipListKind.Queue ? _viewModel.NamedQueue : _viewModel.ActiveCollection;
        return ShowLibraryAsync<ClipList>(
            () => new ClipCollectionsWindow(
                clipId: selected?.Id,
                activeCollectionId: current?.Id,
                localization: _l10n,
                store: _viewModel.BindCollectionStore(CollectionStore, selected, _queueHandoff?.Task),
                kind: kind),
            (editor, chosen) =>
            {
                if (editor is ClipCollectionsWindow { RequiresQueueReview: true })
                {
                    _viewModel.RequireQueueReview();
                }
                else if (chosen is { Kind: ClipListKind.Queue })
                {
                    _viewModel.OpenNamedQueue(chosen);
                }
                else if (chosen is not null)
                {
                    _viewModel.OpenCollection(chosen);
                }
                else if (editor is ClipCollectionsWindow { LoadedLists: { } latest })
                {
                    if (kind == ClipListKind.Queue)
                    {
                        _viewModel.RefreshNamedQueue(latest);
                    }
                    else
                    {
                        _viewModel.RefreshCollections(latest);
                    }
                }
            });
    }

    /// <summary>Shares focus ownership and shortcut suspension across the two panel library dialogs.</summary>
    /// <typeparam name="T">Reference type returned when the user confirms a library choice</typeparam>
    /// <param name="create">Factory for the library window to open when the panel has no current editor</param>
    /// <param name="apply">Callback receiving the closed editor and any result still valid for the visible panel</param>
    private async Task ShowLibraryAsync<T>(Func<Window> create, Action<Window, T?> apply) where T : class
    {
        if (_clipActionsStopped)
        {
            return;
        }
        if (LibraryWindow is { } existing)
        {
            existing.Activate();
            return;
        }
        if (!IsPanelOnScreen || !IsVisible)
        {
            return;
        }

        _searchSession++;
        _clipActions.Cancel();
        // The palette can open this dialog on key-down. Transfer held keys across both focus
        // boundaries so a repeat never activates either a collection or a paste command.
        _libraryEnterKeys.UnionWith(_heldEnterKeys);
        _heldEnterKeys.Clear();
        _heldPanelShortcuts.Clear();
        _viewModel.SetQuickSelectActive(false);
        _viewModel.QuickModeReset();
        ResetCardPress();
        var editor = create();
        editor.Topmost = Topmost;
        LibraryWindow = editor;
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _libraryClosed = closed.Task;
        // A focused button may close the dialog on key-down. Suppress the same physical
        // Enter in the panel until the release reaches either window, including modified Enter.
        // Avalonia 11.3 tunnels handlers on a target in reverse registration order. Register
        // after the dialog's own handlers to reject auto-repeat before it can arm an action.
        editor.AddHandler(
            routedEvent: KeyDownEvent,
            handler: Library_KeyDown,
            routes: RoutingStrategies.Tunnel,
            handledEventsToo: true);
        editor.AddHandler(
            routedEvent: KeyUpEvent,
            handler: Window_KeyUp,
            routes: RoutingStrategies.Tunnel,
            handledEventsToo: true);
        // Moving focus from the panel to its dialog preserves the original application.
        // Moving on to another application invalidates that target even if the dialog is later reactivated.
        editor.Deactivated += CollectionsDeactivated;
        editor.Closing += (_, closing) =>
        {
            // A busy editor can defer closing until a storage operation has actually settled.
            if (!closing.Cancel)
            {
                editor.Deactivated -= CollectionsDeactivated;
            }
        };
        try
        {
            if (_hotkeys is not null)
            {
                _hotkeys.PanelVisible = false;
            }
            var chosen = await editor.ShowDialog<T?>(this);
            if (!_clipActionsStopped)
            {
                apply(editor, IsPanelOnScreen && IsVisible ? chosen : null);
            }
        }
        finally
        {
            editor.RemoveHandler(KeyDownEvent, Library_KeyDown);
            editor.RemoveHandler(KeyUpEvent, Window_KeyUp);
            editor.Deactivated -= CollectionsDeactivated;
            _heldEnterKeys.UnionWith(_libraryEnterKeys);
            _libraryEnterKeys.Clear();
            LibraryWindow = null;
            _libraryClosed = null;
            closed.TrySetResult();
            if (!_clipActionsStopped && IsPanelOnScreen && IsVisible)
            {
                if (_hotkeys is SharpHookHotkeyService hook)
                {
                    _localEnter = hook.EnterPresses;
                }
                RefreshPanelHotkeyOwnership();
                SearchBox.Focus();
            }
        }
    }

    /// <summary>Shares the panel's physical key latch without dispatching a panel command from the dialog.</summary>
    /// <param name="sender">Library window receiving the key event</param>
    /// <param name="e">Key event checked against the dialog's physical Enter latch</param>
    private void Library_KeyDown(object? sender, KeyEventArgs e)
    {
        var enter = PhysicalEnter(e);
        if (enter != PhysicalKey.None && !_libraryEnterKeys.Add(enter))
        {
            e.Handled = true;
        }
    }

    /// <summary>Releases the old paste destination when the collection editor loses activation before closing.</summary>
    /// <param name="sender">Library window that lost activation</param>
    /// <param name="e">Window deactivation notification</param>
    private void CollectionsDeactivated(object? sender, EventArgs e)
    {
        _libraryEnterKeys.Clear();
        _clipActions.Cancel();
        DisposePasteTarget();
    }

    /// <summary>Dismisses the collection manager when its panel session ends.</summary>
    private void ClosePanelLibrary() => LibraryWindow?.Close();

    /// <summary>Dismisses the current library and waits for its cleanup without handing input back to the panel.</summary>
    private Task CloseLibraryForShutdownAsync()
    {
        var closed = _libraryClosed ?? Task.CompletedTask;
        if (LibraryWindow is not { } editor)
        {
            return closed;
        }

        // Avalonia activates the modal owner when the dialog closes. Its controls must stay disabled.
        IsEnabled = false;
        if (editor is ClipCollectionsWindow collections)
        {
            collections.CloseForShutdown();
        }
        else if (editor is SavedSearchWindow rules)
        {
            rules.CloseForShutdown();
        }
        else
        {
            editor.Close();
        }
        return closed;
    }
}
