using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.VisualTree;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;

namespace ClipboardPal;

public partial class MainWindow
{
    private enum PanelCommand
    {
        Find, Paste, PasteText, Copy, ToggleQueue, TogglePin, OpenPalette, Compare, Templates, Layout,
        QueueFront, QueueUp, QueueDown, SavedSearches, Collections, NamedQueues, DefaultQueue, PasteFields,
        SendClip, ReceiveClip
    }

    /// <summary>Defines a panel command and the gesture shown in its menu and palette entries.</summary>
    private sealed record PanelShortcut(PanelCommand Command, Key Key, KeyModifiers Modifiers, string CaptionKey);

    private static readonly PanelShortcut[] PanelShortcuts =
    [
        new(PanelCommand.Find, Key.F, KeyModifiers.Control, "panel.command.find"),
        new(PanelCommand.Paste, Key.Enter, KeyModifiers.None, "hint.paste"),
        new(PanelCommand.PasteText, Key.Enter, KeyModifiers.Shift, "panel.command.pasteText"),
        new(PanelCommand.PasteFields, Key.None, KeyModifiers.None, "field.start"),
        new(PanelCommand.Copy, Key.Enter, KeyModifiers.Control, "panel.command.copy"),
        new(PanelCommand.ToggleQueue, Key.J, KeyModifiers.Control, "tip.queue.add"),
        new(PanelCommand.TogglePin, Key.P, KeyModifiers.Control, "tip.pin"),
        new(PanelCommand.OpenPalette, Key.K, KeyModifiers.Control, "panel.command.palette"),
        new(PanelCommand.Compare, Key.D, KeyModifiers.Control, "panel.command.compare"),
        new(PanelCommand.Templates, Key.T, KeyModifiers.Control, "templates.title"),
        new(PanelCommand.Layout, Key.L, KeyModifiers.Control, "panel.command.layout"),
        new(PanelCommand.QueueFront, Key.Home, KeyModifiers.Alt, "panel.command.front"),
        new(PanelCommand.QueueUp, Key.Up, KeyModifiers.Alt, "panel.command.up"),
        new(PanelCommand.QueueDown, Key.Down, KeyModifiers.Alt, "panel.command.down"),
        new(PanelCommand.SavedSearches, Key.None, KeyModifiers.None, "savedSearch.title"),
        new(PanelCommand.Collections, Key.None, KeyModifiers.None, "clipList.title"),
        new(PanelCommand.NamedQueues, Key.None, KeyModifiers.None, "clipList.queue.title"),
        new(PanelCommand.DefaultQueue, Key.None, KeyModifiers.None, "namedQueue.leave"),
        new(PanelCommand.SendClip, Key.None, KeyModifiers.None, "exchange.send"),
        new(PanelCommand.ReceiveClip, Key.None, KeyModifiers.None, "exchange.receive")
    ];

    private bool _editingSearch;
    private readonly HashSet<Key> _heldPanelShortcuts = [];
    private bool PanelCommandsOwnInput =>
        _panelMenu?.IsOpen == true || CommandPalette.IsVisible || LibraryWindow is not null || FieldSurface.IsVisible;

    /// <summary>Identifies each physical Enter key, including events already processed by an input method.</summary>
    private static PhysicalKey PhysicalEnter(KeyEventArgs e) => e.Key switch
    {
        Key.Enter => e.PhysicalKey == PhysicalKey.NumPadEnter ? PhysicalKey.NumPadEnter : PhysicalKey.Enter,
        Key.ImeProcessed when e.PhysicalKey is PhysicalKey.Enter or PhysicalKey.NumPadEnter => e.PhysicalKey,
        _ => PhysicalKey.None
    };

    /// <summary>Reports whether the focused editor has an active composition displayed by Avalonia.</summary>
    private static bool IsTextComposing(TextBox? editor) =>
        editor?.GetVisualDescendants().OfType<TextPresenter>().Any(presenter =>
            !string.IsNullOrEmpty(presenter.PreeditText)) == true;

    /// <summary>Gives the caret navigation keys when the user explicitly clicks into search.</summary>
    private void SearchBox_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(SearchBox).Properties.IsLeftButtonPressed)
            _editingSearch = true;
    }

    /// <summary>Matches a panel gesture, accepting either primary modifier as with the existing search shortcut.</summary>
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
    private PaletteEntry DescribeCommand(PanelShortcut shortcut, ClipItem? item)
    {
        var captionKey = shortcut.Command switch
        {
            PanelCommand.Paste when HasImagePair => "imageCompare.start",
            PanelCommand.Paste when _combined.Count > 0 => "tools.title",
            PanelCommand.Paste when item?.IsInTrash == true => "panel.command.restore",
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
            return true;
        if (command == PanelCommand.ToggleQueue && _viewModel.IsNamedQueueSpace)
            return false;
        if (command is PanelCommand.Paste or PanelCommand.PasteText &&
            (_viewModel.NamedQueueBusy || _viewModel.NamedQueueNeedsReload))
            return false;
        if (_viewModel.IsSearching)
            return false;
        if (command == PanelCommand.Compare)
            return CanCompareMarkedClips();
        if (command == PanelCommand.Templates)
            return !_viewModel.IsTrashSpace;
        if (_queueHandoff is not null && command is PanelCommand.QueueFront or PanelCommand.QueueUp or PanelCommand.QueueDown)
            return false;
        if (command == PanelCommand.QueueFront)
            return _viewModel.CanMoveQueueToFront(item);
        if (command == PanelCommand.QueueUp)
            return _viewModel.CanMoveQueueUp(item);
        if (command == PanelCommand.QueueDown)
            return _viewModel.CanMoveQueueDown(item);
        if (command == PanelCommand.Paste && _combined.Count > 0)
            return !_viewModel.IsTrashSpace;
        if (item is null || !_viewModel.FilteredItems.Contains(item))
            return false;
        return command == PanelCommand.Paste || (!item.IsInTrash && !_viewModel.IsTrashSpace);
    }

    /// <summary>Reorders the visible projection and keeps the selected clip in view when the write finishes.</summary>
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
    private string? TextForOneOffPaste(ClipItem item) => item.IsImage
        ? item.OcrText
        : _viewModel.TextForAction(item, ClipAction.PasteAsPlainText);

    /// <summary>Dispatches a command shared by panel keys, visible menu entries, and the command palette.</summary>
    private async Task ExecutePanelCommandAsync(PanelCommand command, ClipItem? item, long? enterReceipt = null,
        bool fromKeyboard = false)
    {
        if (!IsPanelOnScreen || PanelCommandsOwnInput || IsTextComposing(FocusManager?.GetFocusedElement() as TextBox) ||
            !CanExecutePanelCommand(command, item))
            return;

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
                    _selectionAfterSearch = item;
                else if (moved)
                    ScrollSelectedIntoView();
                break;
            case PanelCommand.Paste when _combined.Count > 0:
                OpenCombination();
                break;
            case PanelCommand.Paste when item is not null:
                if (enterReceipt.HasValue)
                    await ApplyClipActionAsync(item, ClipAction.Paste, enterReceipt: enterReceipt);
                else
                    _viewModel.RequestPaste(item);
                break;
            case PanelCommand.Copy when item is not null:
                await ApplyClipActionAsync(item, ClipAction.Copy, enterReceipt: enterReceipt);
                break;
            case PanelCommand.PasteText when item is not null:
                var text = TextForOneOffPaste(item);
                if (string.IsNullOrWhiteSpace(text))
                {
                    var message = item.IsImage ? "panel.command.noOcr" : "panel.command.noText";
                    _viewModel.ShowToast(_l10n[message], null, null, TimeSpan.FromSeconds(4));
                    return;
                }
                await ApplyClipActionAsync(item, ClipAction.PasteAsPlainText, fromKeyboardTrigger: fromKeyboard,
                    enterReceipt: enterReceipt, textOnly: text);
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
    private async Task ExecuteEnterCommandAsync(PanelCommand command, ClipItem? capturedItem = null)
    {
        _clipActions.Cancel();
        if (command != PanelCommand.Paste && _viewModel.IsSearching)
            return;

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
                        return;
                }
            }
            catch (OperationCanceledException) { return; }
            if (!IsPanelOnScreen || !IsActive || session != _searchSession || _viewModel.IsSearching)
                return;
        }

        await ExecutePanelCommandAsync(command, capturedItem ?? _viewModel.SelectedOrFirst(), receipt, fromKeyboard: true);
    }
}
