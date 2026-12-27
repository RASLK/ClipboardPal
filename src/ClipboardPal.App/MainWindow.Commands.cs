using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;

namespace ClipboardPal;

internal partial class MainWindow
{
    private enum PanelCommand
    {
        Find, Paste, PasteText, Copy, ToggleQueue, TogglePin, OpenPalette, Compare, Templates, Layout,
        QueueFront, QueueUp, QueueDown, SavedSearches, Collections, NamedQueues, DefaultQueue, PasteFields,
        SendClip, ReceiveClip, Inspect
    }

    /// <summary>Defines a panel command and the gesture shown in its menu and palette entries.</summary>
    /// <param name="Command">Command dispatched by the shared panel handler</param>
    /// <param name="Key">Shortcut key, or <c>Key.None</c> for a command without a shortcut</param>
    /// <param name="Modifiers">Modifier chord used to match the shortcut</param>
    /// <param name="CaptionKey">Default localization key for the command caption</param>
    private sealed record PanelShortcut(PanelCommand Command, Key Key, KeyModifiers Modifiers, string CaptionKey);

    private static readonly PanelShortcut[] PanelShortcuts =
    [
        new(
            Command: PanelCommand.Find,
            Key: Key.F,
            Modifiers: KeyModifiers.Control,
            CaptionKey: "panel.command.find"),
        new(
            Command: PanelCommand.Paste,
            Key: Key.Enter,
            Modifiers: KeyModifiers.None,
            CaptionKey: "hint.paste"),
        new(
            Command: PanelCommand.PasteText,
            Key: Key.Enter,
            Modifiers: KeyModifiers.Shift,
            CaptionKey: "panel.command.pasteText"),
        new(
            Command: PanelCommand.PasteFields,
            Key: Key.None,
            Modifiers: KeyModifiers.None,
            CaptionKey: "field.start"),
        new(
            Command: PanelCommand.Copy,
            Key: Key.Enter,
            Modifiers: KeyModifiers.Control,
            CaptionKey: "panel.command.copy"),
        new(
            Command: PanelCommand.ToggleQueue,
            Key: Key.J,
            Modifiers: KeyModifiers.Control,
            CaptionKey: "tip.queue.add"),
        new(
            Command: PanelCommand.TogglePin,
            Key: Key.P,
            Modifiers: KeyModifiers.Control,
            CaptionKey: "tip.pin"),
        new(
            Command: PanelCommand.OpenPalette,
            Key: Key.K,
            Modifiers: KeyModifiers.Control,
            CaptionKey: "panel.command.palette"),
        new(
            Command: PanelCommand.Compare,
            Key: Key.D,
            Modifiers: KeyModifiers.Control,
            CaptionKey: "panel.command.compare"),
        new(
            Command: PanelCommand.Templates,
            Key: Key.T,
            Modifiers: KeyModifiers.Control,
            CaptionKey: "templates.title"),
        new(
            Command: PanelCommand.Layout,
            Key: Key.L,
            Modifiers: KeyModifiers.Control,
            CaptionKey: "panel.command.layout"),
        new(
            Command: PanelCommand.QueueFront,
            Key: Key.Home,
            Modifiers: KeyModifiers.Alt,
            CaptionKey: "panel.command.front"),
        new(
            Command: PanelCommand.QueueUp,
            Key: Key.Up,
            Modifiers: KeyModifiers.Alt,
            CaptionKey: "panel.command.up"),
        new(
            Command: PanelCommand.QueueDown,
            Key: Key.Down,
            Modifiers: KeyModifiers.Alt,
            CaptionKey: "panel.command.down"),
        new(
            Command: PanelCommand.SavedSearches,
            Key: Key.None,
            Modifiers: KeyModifiers.None,
            CaptionKey: "savedSearch.title"),
        new(
            Command: PanelCommand.Collections,
            Key: Key.None,
            Modifiers: KeyModifiers.None,
            CaptionKey: "clipList.title"),
        new(
            Command: PanelCommand.NamedQueues,
            Key: Key.None,
            Modifiers: KeyModifiers.None,
            CaptionKey: "clipList.queue.title"),
        new(
            Command: PanelCommand.DefaultQueue,
            Key: Key.None,
            Modifiers: KeyModifiers.None,
            CaptionKey: "namedQueue.leave"),
        new(
            Command: PanelCommand.SendClip,
            Key: Key.None,
            Modifiers: KeyModifiers.None,
            CaptionKey: "exchange.send"),
        new(
            Command: PanelCommand.ReceiveClip,
            Key: Key.None,
            Modifiers: KeyModifiers.None,
            CaptionKey: "exchange.receive")
    ];

    private bool _editingSearch;
    private readonly HashSet<Key> _heldPanelShortcuts = [];
    private bool PanelCommandsOwnInput =>
        _panelMenu?.IsOpen == true || CommandPalette.IsVisible || LibraryWindow is not null || FieldSurface.IsVisible;

    /// <summary>Identifies each physical Enter key, including events already processed by an input method.</summary>
    /// <param name="e">Event carrying the logical and physical key identities</param>
    /// <returns>Regular Enter, keypad Enter, or <c>PhysicalKey.None</c> for other input</returns>
    private static PhysicalKey PhysicalEnter(KeyEventArgs e) => e.Key switch
    {
        Key.Enter => e.PhysicalKey == PhysicalKey.NumPadEnter ? PhysicalKey.NumPadEnter : PhysicalKey.Enter,
        Key.ImeProcessed when e.PhysicalKey is PhysicalKey.Enter or PhysicalKey.NumPadEnter => e.PhysicalKey,
        _ => PhysicalKey.None
    };

    /// <summary>Reports whether the focused editor has an active composition displayed by Avalonia.</summary>
    /// <param name="editor">Focused text editor, if any</param>
    /// <returns>Whether any text presenter in the editor is displaying a preedit string</returns>
    private static bool IsTextComposing(TextBox? editor) =>
        editor?.GetVisualDescendants().OfType<TextPresenter>().Any(presenter =>
            !string.IsNullOrEmpty(presenter.PreeditText)) == true;

    /// <summary>Gives the caret navigation keys when the user explicitly clicks into search.</summary>
    /// <param name="sender">Search control receiving pointer input</param>
    /// <param name="e">Pointer event used to detect a left-button press inside the search box</param>
    private void SearchBox_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(SearchBox).Properties.IsLeftButtonPressed)
        {
            _editingSearch = true;
        }
    }

    /// <summary>Selects the card shown by a live header control without dispatching a clip action.</summary>
    /// <param name="sender">Header button bound to the card to select</param>
    /// <param name="e">Input event owned by the header button</param>
    private void CardSelection_Click(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (!IsPanelOnScreen || !IsActive || _viewModel.IsSearching || PanelCommandsOwnInput ||
            sender is not CardSelectionButton { Tag: ClipItem { IsEditing: false } item } button ||
            !ReferenceEquals(button.DataContext, item) || !_viewModel.FilteredItems.Contains(item))
        {
            return;
        }

        ResetCardPress();
        PreviewClip_Click(button, e);
    }

    /// <summary>Matches a panel gesture, accepting either primary modifier as with the existing search shortcut.</summary>
    /// <param name="e">Key and modifiers supplied by the panel event</param>
    /// <returns>Matching shortcut after primary-modifier normalization, or <c>null</c> for an unmatched or reserved combination</returns>
    private PanelShortcut? FindPanelShortcut(KeyEventArgs e)
    {
        if (e.Key == Key.None || IsGlobalChord(e.Key, e.KeyModifiers))
        {
            return null;
        }
        var modifiers = e.KeyModifiers == KeyModifiers.Meta ? KeyModifiers.Control : e.KeyModifiers;
        return Array.Find(PanelShortcuts, shortcut => shortcut.Key == e.Key && shortcut.Modifiers == modifiers);
    }

    /// <summary>Reserves configured panel and capture shortcuts even when a native hook also forwards the key.</summary>
    /// <param name="key">Key to test against the configured hotkeys</param>
    /// <param name="modifiers">Exact set of modifiers pressed with the key</param>
    /// <returns>Whether the chord belongs to panel activation or an enabled capture hotkey</returns>
    private bool IsGlobalChord(Key key, KeyModifiers modifiers)
    {
        return Matches(_settings.Hotkey) || (_settings.ScreenshotHotkeyEnabled && Matches(_settings.ScreenshotHotkey));

        /// <summary>Matches only the exact chord. Unmodified typing is always handled by the focused control.</summary>
        bool Matches(HotkeySpec hotkey) =>
            hotkey.HasModifier && hotkey.Meta == modifiers.HasFlag(KeyModifiers.Meta) &&
            hotkey.Ctrl == modifiers.HasFlag(KeyModifiers.Control) && hotkey.Alt == modifiers.HasFlag(KeyModifiers.Alt) &&
            hotkey.Shift == modifiers.HasFlag(KeyModifiers.Shift) &&
            string.Equals(hotkey.KeyName, key.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Advertises an available local gesture, keeping the menu action when both modifiers are reserved.</summary>
    /// <param name="key">Shortcut key, if configured</param>
    /// <param name="modifiers">Modifier chord to format for the current platform</param>
    /// <param name="label">Display name or glyph for the key</param>
    /// <returns>Display hint for the available shortcut, or an empty string when none can be advertised</returns>
    private string FormatPanelGesture(Key key, KeyModifiers modifiers, string label)
    {
        if (key == Key.None)
        {
            return string.Empty;
        }
        if (modifiers == KeyModifiers.Control && OperatingSystem.IsMacOS() && !IsGlobalChord(key, KeyModifiers.Meta))
        {
            return $"⌘+{label}";
        }
        if (IsGlobalChord(key, modifiers))
        {
            return string.Empty;
        }
        return modifiers switch
        {
            KeyModifiers.Control => $"Ctrl+{label}",
            KeyModifiers.Shift => $"Shift+{label}",
            KeyModifiers.Alt => OperatingSystem.IsMacOS() ? $"⌥+{label}" : $"Alt+{label}",
            _ => label
        };
    }

    /// <summary>Formats the action name and shortcut in the active language, based on the selected clip.</summary>
    /// <param name="shortcut">Panel command, default caption, and shortcut definition</param>
    /// <param name="item">Current card whose state can affect the caption</param>
    /// <returns>Localized caption, available gesture, and icon for the command</returns>
    private PaletteEntry DescribeCommand(PanelShortcut shortcut, ClipItem? item)
    {
        var captionKey = shortcut.Command switch
        {
            PanelCommand.Paste => PasteCaption(item),
            PanelCommand.ToggleQueue when item?.IsQueued == true => "tip.queue.remove",
            PanelCommand.TogglePin when item?.IsPinned == true => "panel.command.unpin",
            _ => shortcut.CaptionKey
        };
        var icon = shortcut.Command switch
        {
            PanelCommand.Find => GlyphRole.Search,
            PanelCommand.SavedSearches => GlyphRole.Search,
            PanelCommand.Collections => GlyphRole.Queue,
            PanelCommand.Paste when HasImagePair => GlyphRole.ClipImage,
            PanelCommand.Paste => GlyphRole.Panel,
            PanelCommand.PasteText => GlyphRole.Text,
            PanelCommand.Copy => GlyphRole.Copy,
            PanelCommand.TogglePin => GlyphRole.Pin,
            PanelCommand.Compare => GlyphRole.View,
            PanelCommand.Templates => GlyphRole.Edit,
            PanelCommand.Layout => GlyphRole.Panel,
            PanelCommand.OpenPalette => GlyphRole.Options,
            PanelCommand.SendClip => GlyphRole.Save,
            PanelCommand.ReceiveClip => GlyphRole.History,
            _ => GlyphRole.Queue
        };
        var key = shortcut.Key switch
        {
            Key.Enter => "↵",
            Key.Up => "↑",
            Key.Down => "↓",
            _ => shortcut.Key.ToString()
        };
        var gesture = FormatPanelGesture(shortcut.Key, shortcut.Modifiers, key);
        return new PaletteEntry(_l10n[captionKey], gesture, icon);
    }

    /// <summary>Checks availability against the current results and existing semantics of the trash space.</summary>
    /// <param name="command">Command being considered for the current panel space</param>
    /// <param name="item">Card for a command that depends on the selection, if available</param>
    /// <returns>Whether the command is eligible under the current search, queue, and card state</returns>
    private bool CanExecutePanelCommand(PanelCommand command, ClipItem? item)
    {
        if (command == PanelCommand.PasteFields)
        {
            return _viewModel.IsQueueSpace && !_viewModel.IsSearching && !_viewModel.NamedQueueBusy &&
                !_viewModel.NamedQueueNeedsReload && _queueHandoff is null && !_fieldSending;
        }
        if (command == PanelCommand.SavedSearches)
        {
            return !_viewModel.HasActiveCollection && !_viewModel.IsNamedQueueSpace;
        }
        if (command == PanelCommand.DefaultQueue)
        {
            return _viewModel.IsNamedQueueSpace;
        }
        if (command == PanelCommand.SendClip)
        {
            return !_toolsOpen && PendingExchange.IsCompleted && item is not null &&
                ReferenceEquals(item, _viewModel.SelectedOrFirst()) && !_viewModel.IsPendingHistoryRemoval(item) &&
                ClipExchange.CanShare(ContextText(item));
        }
        if (command == PanelCommand.ReceiveClip)
        {
            return !_toolsOpen && PendingExchange.IsCompleted;
        }
        if (command is PanelCommand.Find or PanelCommand.OpenPalette or PanelCommand.Layout or
            PanelCommand.Collections or PanelCommand.NamedQueues)
        {
            return true;
        }
        if (command == PanelCommand.ToggleQueue && _viewModel.IsNamedQueueSpace)
        {
            return false;
        }
        if (command is PanelCommand.Paste or PanelCommand.PasteText &&
            (_viewModel.NamedQueueBusy || _viewModel.NamedQueueNeedsReload))
        {
            return false;
        }
        if (_viewModel.IsSearching)
        {
            return false;
        }
        if (command == PanelCommand.Inspect)
        {
            return !_toolsOpen && _combined.Count == 0 && item is not null && !item.IsInTrash &&
                !_viewModel.IsTrashSpace && ReferenceEquals(item, _viewModel.SelectedOrFirst());
        }
        if (command == PanelCommand.Compare)
        {
            return CanCompareMarkedClips();
        }
        if (command == PanelCommand.Templates)
        {
            return !_viewModel.IsTrashSpace;
        }
        if (_queueHandoff is not null && command is PanelCommand.QueueFront or PanelCommand.QueueUp or PanelCommand.QueueDown)
        {
            return false;
        }
        if (command == PanelCommand.QueueFront)
        {
            return _viewModel.CanMoveQueueToFront(item);
        }
        if (command == PanelCommand.QueueUp)
        {
            return _viewModel.CanMoveQueueUp(item);
        }
        if (command == PanelCommand.QueueDown)
        {
            return _viewModel.CanMoveQueueDown(item);
        }
        if (command == PanelCommand.Paste && _combined.Count > 0)
        {
            return !_viewModel.IsTrashSpace;
        }
        if (item is null || !_viewModel.FilteredItems.Contains(item))
        {
            return false;
        }
        return command == PanelCommand.Paste || (!item.IsInTrash && !_viewModel.IsTrashSpace);
    }

    /// <summary>Reorders the visible projection and keeps the selected clip in view when the write finishes.</summary>
    /// <param name="command">Move to the front, up, or down within the visible queue</param>
    /// <param name="item">Visible queue card to move and reselect after the write</param>
    private async Task MoveNamedQueueItemAsync(PanelCommand command, ClipItem item)
    {
        var index = _viewModel.FilteredItems.IndexOf(item);
        var destination = command switch
        {
            PanelCommand.QueueFront => 0,
            PanelCommand.QueueUp => index - 1,
            _ => index + 1
        };
        var queueId = _viewModel.NamedQueueId;
        var session = _searchSession;
        if (!await _viewModel.MoveNamedQueueAsync(item, destination, CollectionStore) ||
            !IsPanelOnScreen || !_viewModel.IsNamedQueueSpace || _viewModel.NamedQueueId != queueId ||
            _searchSession != session)
        {
            return;
        }
        if (_viewModel.IsSearching)
        {
            _changingQuery = false;
            _selectionAfterSearch = item;
        }
        else
        {
            _viewModel.SelectItem(item);
            ScrollSelectedIntoView();
        }
    }

    /// <summary>Uses the recognized text for an image and the existing plain-text conversion for a text clip.</summary>
    /// <param name="item">Card offered for the plain-text paste action</param>
    /// <returns>Recognized text for an image or the plain-text representation of a text card, when available</returns>
    private string? TextForOneOffPaste(ClipItem item) => item.IsImage
        ? item.OcrText
        : _viewModel.TextForAction(item, ClipAction.PasteAsPlainText);

    /// <summary>Dispatches a command shared by panel keys, visible menu entries, and the command palette.</summary>
    /// <param name="command">Shared panel command to dispatch</param>
    /// <param name="item">Card associated with the command, if any</param>
    /// <param name="enterReceipt">Native Enter receipt for a matching keyboard event, when available</param>
    /// <param name="fromKeyboard">Whether the command was triggered by a key press</param>
    private async Task ExecutePanelCommandAsync(PanelCommand command, ClipItem? item, long? enterReceipt = null,
        bool fromKeyboard = false)
    {
        if (!IsPanelOnScreen || PanelCommandsOwnInput || IsTextComposing(FocusManager?.GetFocusedElement() as TextBox) ||
            !CanExecutePanelCommand(command, item))
        {
            return;
        }

        switch (command)
        {
            case PanelCommand.Find:
                _editingSearch = true;
                SearchBox.Focus();
                SearchBox.SelectAll();
                break;
            case PanelCommand.OpenPalette:
                ShowCommandPalette();
                break;
            case PanelCommand.Layout:
                CyclePanelViewMode();
                break;
            case PanelCommand.Collections:
                await OpenClipCollectionsAsync();
                break;
            case PanelCommand.NamedQueues:
                await OpenNamedQueuesAsync();
                break;
            case PanelCommand.PasteFields:
                StartFieldPaste();
                break;
            case PanelCommand.DefaultQueue:
                _viewModel.OpenMainQueueWorkspace();
                break;
            case PanelCommand.SendClip:
                OpenClipExchange(item);
                break;
            case PanelCommand.ReceiveClip:
                OpenClipExchange(null);
                break;
            case PanelCommand.SavedSearches:
                await OpenSavedSearchesAsync();
                break;
            case PanelCommand.Inspect when item is not null:
                if (!CanUseMarkedItem(item))
                {
                    return;
                }
                if (item.IsImage)
                {
                    OpenImageViewer(item);
                }
                else
                {
                    ShowTextTools();
                }
                break;
            case PanelCommand.Compare:
                ShowTextTools(PanelCommand.Compare);
                break;
            case PanelCommand.Templates:
                ShowTextTools(PanelCommand.Templates, item);
                break;
            case PanelCommand.QueueFront:
            case PanelCommand.QueueUp:
            case PanelCommand.QueueDown:
                if (_viewModel.IsNamedQueueSpace && item is not null)
                {
                    await MoveNamedQueueItemAsync(command, item);
                    break;
                }
                var moved = command switch
                {
                    PanelCommand.QueueFront => _viewModel.MoveQueueToFront(item),
                    PanelCommand.QueueUp => _viewModel.MoveQueueUp(item),
                    _ => _viewModel.MoveQueueDown(item)
                };
                // A filtered queue publishes the new order after this key event.
                if (moved && _viewModel.IsSearching)
                {
                    _selectionAfterSearch = item;
                }
                else if (moved)
                {
                    ScrollSelectedIntoView();
                }
                break;
            case PanelCommand.Paste when _combined.Count > 0:
                OpenCombination();
                break;
            case PanelCommand.Paste when item is not null:
                if (enterReceipt.HasValue)
                {
                    await ApplyClipActionAsync(item, ClipAction.Paste, enterReceipt: enterReceipt);
                }
                else
                {
                    _viewModel.RequestPaste(item);
                }
                break;
            case PanelCommand.Copy when item is not null:
                await ApplyClipActionAsync(item, ClipAction.Copy, enterReceipt: enterReceipt);
                break;
            case PanelCommand.PasteText when item is not null:
                var text = TextForOneOffPaste(item);
                if (string.IsNullOrWhiteSpace(text))
                {
                    var message = item.IsImage ? "panel.command.noOcr" : "panel.command.noText";
                    _viewModel.ShowToast(
                        message: _l10n[message],
                        actionText: null,
                        action: null,
                        duration: TimeSpan.FromSeconds(4));
                    return;
                }
                await ApplyClipActionAsync(
                    item: item,
                    action: ClipAction.PasteAsPlainText,
                    fromKeyboardTrigger: fromKeyboard,
                    enterReceipt: enterReceipt,
                    textOnly: text);
                break;
            case PanelCommand.ToggleQueue when item is not null:
                var wasQueued = item.IsQueued;
                _viewModel.ToggleQueueCommand.Execute(item);
                if (wasQueued != item.IsQueued)
                {
                    AnimatePanelQueue(item);
                }
                break;
            case PanelCommand.TogglePin when item is not null:
                _viewModel.TogglePinCommand.Execute(item);
                break;
        }
    }

    /// <summary>Validates an Enter command against its panel session and, on X11, the matching native key event.</summary>
    /// <param name="command">Command bound to the Enter gesture</param>
    /// <param name="capturedItem">Card captured by the palette, or <c>null</c> to resolve the current selection after validation</param>
    /// <param name="actionTarget">An action bar selection to revalidate after waiting for a native receipt</param>
    private async Task ExecuteEnterCommandAsync(PanelCommand command, ClipItem? capturedItem = null,
        PanelCommandTarget? actionTarget = null)
    {
        _clipActions.Cancel();
        if (command != PanelCommand.Paste && _viewModel.IsSearching)
        {
            return;
        }

        long? receipt = null;
        var listener = Platform.X11Paste.IsSession ? _hotkeys as Platform.SharpHookHotkeyService : null;
        if (_viewModel.IsSearching || listener?.IsInstalled == true)
        {
            var session = _searchSession;
            var press = _localEnter;
            // The search and native hook both finish independently of Avalonia's routed key event.
            // A continually changing history or a stopped hook must not leave the command pending indefinitely.
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(1.5));
            try
            {
                await _viewModel.AwaitSearchAsync(deadline.Token);
                if (listener?.IsInstalled == true)
                {
                    receipt = await listener.GetEnterReceiptAsync(press, deadline.Token);
                    if (!receipt.HasValue)
                    {
                        return;
                    }
                }
            }
            catch (OperationCanceledException) { return; }
            if (!IsPanelOnScreen || !IsActive || session != _searchSession || _viewModel.IsSearching)
            {
                return;
            }
        }

        if (actionTarget is { } target && (target != _barTarget || target != CurrentCommandTarget() || _viewModel.HasToast))
        {
            return;
        }

        await ExecutePanelCommandAsync(
            command: command,
            item: capturedItem ?? _viewModel.SelectedOrFirst(),
            enterReceipt: receipt,
            fromKeyboard: true);
    }
}
