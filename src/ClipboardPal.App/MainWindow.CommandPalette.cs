using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;

namespace ClipboardPal;

/// <summary>Separates visual key hints from localized action titles while retaining a readable menu label.</summary>
/// <param name="Caption">Localized action name displayed in the row</param>
/// <param name="Gesture">Displayed shortcut, or an empty string when unavailable</param>
/// <param name="Icon">Theme glyph identifying the action</param>
internal sealed record PaletteEntry(string Caption, string Gesture, GlyphRole Icon)
{
    /// <summary>Supplies a single label for menu items and accessibility clients.</summary>
    /// <returns>Caption followed by the shortcut when one is displayed</returns>
    public override string ToString() => HasGesture ? $"{Caption}  ·  {Gesture}" : Caption;

    public bool HasGesture => Gesture.Length != 0;
}

public partial class MainWindow
{
    /// <summary>Binds a visible palette row to the command or workspace it represents.</summary>
    /// <param name="Label">Visible label and shortcut hint</param>
    /// <param name="Command">Shared panel command when the row dispatches one</param>
    /// <param name="Transformation">Draft operation when the row transforms selected text</param>
    /// <param name="Space">Destination for a built-in history, queue, or trash action</param>
    /// <param name="List">Named workspace definition available for confirmation</param>
    /// <param name="Source">Card and workspace snapshot for an action that depends on the selected card</param>
    private sealed record PaletteResult(PaletteEntry Label, PanelCommand? Command = null, TextAction? Transformation = null,
        PanelSpace? Space = null, ClipList? List = null, PaletteSource? Source = null);

    /// <summary>Identifies the card and the workspace which gave a row its meaning.</summary>
    /// <param name="Item">Card offered by the action, when one was available</param>
    /// <param name="Scope">Base space and optional named workspace identifier at the time the action was offered</param>
    private readonly record struct PaletteSource(ClipItem? Item, (PanelSpace Space, Guid? ListId) Scope);

    private PaletteResult[] _paletteResults = [];
    private ClipItem? _paletteItem;
    private (PanelSpace Space, Guid? ListId) _paletteScope;
    private CancellationTokenSource? _paletteLifetime;
    private bool _paletteRefreshPending;
    private bool _paletteNeedsSelection;
    private PaletteSource PaletteCard => new(_paletteItem, _paletteScope);

    /// <summary>Shows available panel actions in the same window that owns the captured paste target.</summary>
    private void ShowCommandPalette()
    {
        _searchSession++;
        _clipActions.Cancel();
        _viewModel.QuickModeReset();
        ResetCardPress();
        PaletteQuery.Text = string.Empty;
        var lifetime = new CancellationTokenSource();
        _paletteLifetime = lifetime;
        Closed += PalettePanel_Closed;
        _settings.PropertyChanged += PalettePrivacy_Changed;
        _l10n.LanguageChanged += SchedulePaletteRefresh;
        PaletteResults.SelectionChanged += PaletteResults_SelectionChanged;
        CommandPalette.IsVisible = true;
        RefreshCommandPalette();
        PaletteQuery.Focus();
        _ = LoadPaletteWorkspacesAsync(lifetime.Token);
    }

    /// <summary>Discards the palette session and optionally returns keyboard focus to the history query.</summary>
    /// <param name="restoreFocus">Whether to return focus to the history query after closing the palette</param>
    private void CloseCommandPalette(bool restoreFocus)
    {
        if (!CommandPalette.IsVisible)
        {
            return;
        }
        CommandPalette.IsVisible = false;
        Closed -= PalettePanel_Closed;
        _settings.PropertyChanged -= PalettePrivacy_Changed;
        _l10n.LanguageChanged -= SchedulePaletteRefresh;
        PaletteResults.SelectionChanged -= PaletteResults_SelectionChanged;
        _paletteLifetime?.Cancel();
        _paletteLifetime?.Dispose();
        _paletteLifetime = null;
        ClearPaletteContext();
        _searchSession++;
        _paletteNeedsSelection = false;
        _paletteResults = [];
        PaletteResults.ItemsSource = null;
        if (restoreFocus)
        {
            SearchBox.Focus();
        }
    }

    /// <summary>Releases palette workers and subscriptions when the panel is closed.</summary>
    /// <param name="sender">Panel window that closed</param>
    /// <param name="e">Window closure notification</param>
    private void PalettePanel_Closed(object? sender, EventArgs e) => CloseCommandPalette(restoreFocus: false);

    /// <summary>Coalesces model changes from the same search publication or selection change.</summary>
    private void SchedulePaletteRefresh()
    {
        if (!CommandPalette.IsVisible || _paletteRefreshPending)
        {
            return;
        }
        _paletteRefreshPending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _paletteRefreshPending = false;
            RefreshCommandPalette();
        });
    }

    /// <summary>Filters available actions by their translated names or displayed keystrokes.</summary>
    /// <param name="keepSelection">Whether to preserve the existing selection when its source is still available</param>
    private void RefreshCommandPalette(bool keepSelection = true)
    {
        if (!CommandPalette.IsVisible)
        {
            return;
        }

        var selectedIndex = PaletteResults.SelectedIndex;
        var previous = keepSelection && selectedIndex >= 0 && selectedIndex < _paletteResults.Length
            ? _paletteResults[selectedIndex] : null;
        _paletteScope = CurrentPaletteScope();
        UpdatePaletteContext();
        var query = PaletteQuery.Text?.Trim() ?? string.Empty;
        var commands = PanelShortcuts
            .Where(shortcut => shortcut.Command != PanelCommand.OpenPalette &&
                CanExecutePanelCommand(shortcut.Command, _paletteItem) &&
                (shortcut.Command != PanelCommand.PasteText ||
                    _paletteItem is { } item && (item.IsImage ? item.HasOcr : !string.IsNullOrWhiteSpace(item.Text))))
            .Select(shortcut => new PaletteResult(DescribeCommand(shortcut, _paletteItem), Command: shortcut.Command,
                Source: CommandUsesPaletteCard(shortcut.Command) ? PaletteCard : null))
            .ToArray();
        var results = commands.Take(1).Concat(ContextPaletteResults()).Concat(commands.Skip(1)).Concat(SavedWorkspacePaletteResults())
            .Where(result => result.Label.ToString().Contains(query, StringComparison.CurrentCultureIgnoreCase))
            .ToArray();
        if (results.SequenceEqual(_paletteResults) && keepSelection)
        {
            return;
        }
        var next = previous is null ? -1 : Array.IndexOf(results, previous);
        // A refresh may put an identical command on a different card, with or without an intermediate empty result.
        // Only a new selection or query can arm that row.
        var requireSelection = keepSelection && (_paletteNeedsSelection || (previous?.Source is not null && next < 0));
        _paletteResults = results;
        PaletteResults.ItemsSource = results.Select(result => result.Label).ToArray();
        PaletteResults.SelectedIndex = results.Length == 0 || requireSelection ? -1 : Math.Max(next, 0);
        _paletteNeedsSelection = requireSelection;
        if (PaletteResults.SelectedIndex >= 0)
        {
            PaletteResults.ScrollIntoView(PaletteResults.SelectedIndex);
        }
        PaletteEmpty.IsVisible = results.Length == 0;
        UpdatePaletteRun();
    }

    /// <summary>Identifies commands whose confirmation depends on the selected card at the time the row was offered.</summary>
    /// <param name="command">Command offered by the palette row</param>
    /// <returns>Whether confirmation must use the card attached to the row</returns>
    private static bool CommandUsesPaletteCard(PanelCommand command) =>
        command is PanelCommand.Paste or PanelCommand.Copy or PanelCommand.PasteText or PanelCommand.ToggleQueue or
            PanelCommand.TogglePin or PanelCommand.SendClip or PanelCommand.QueueFront or PanelCommand.QueueUp or
            PanelCommand.QueueDown or PanelCommand.Templates;

    /// <summary>Rearms the palette when the user explicitly selects a replacement row.</summary>
    /// <param name="sender">Palette results list whose selection changed</param>
    /// <param name="e">Selection change notification</param>
    private void PaletteResults_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (PaletteResults.SelectedIndex >= 0)
        {
            _paletteNeedsSelection = false;
        }
        UpdatePaletteRun();
    }

    /// <summary>Enables confirmation only when an available row is selected.</summary>
    private void UpdatePaletteRun() => PaletteRun.IsEnabled = PaletteResults.SelectedIndex >= 0 && !_openingPaletteWorkspace;

    /// <summary>Lets the palette own navigation and confirmation while preserving its editor's other input.</summary>
    /// <param name="e">Key event received while the palette owns input</param>
    /// <param name="firstEnter">Whether this is the initial press of the physical Enter key</param>
    private async Task RouteCommandPaletteKeyAsync(KeyEventArgs e, bool firstEnter)
    {
        if (e.Key == Key.Escape || FindPanelShortcut(e)?.Command == PanelCommand.OpenPalette)
        {
            e.Handled = true;
            if (e.Key == Key.Escape || _heldPanelShortcuts.Add(e.Key))
            {
                CloseCommandPalette(restoreFocus: true);
            }
            return;
        }
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            if (!firstEnter || e.KeyModifiers != KeyModifiers.None)
            {
                return;
            }
            if (PaletteClose.IsFocused)
            {
                CloseCommandPalette(restoreFocus: true);
            }
            else
            {
                await ExecutePaletteSelectionAsync(fromEnter: true);
            }
            return;
        }
        if (e.KeyModifiers == KeyModifiers.None && e.Key is Key.Up or Key.Down && _paletteResults.Length > 0)
        {
            e.Handled = true;
            var step = e.Key == Key.Up ? -1 : 1;
            var index = Math.Clamp(PaletteResults.SelectedIndex + step, 0, _paletteResults.Length - 1);
            PaletteResults.SelectedIndex = index;
            PaletteResults.ScrollIntoView(index);
        }
    }

    /// <summary>Closes the palette before dispatch and binds the command to the card offered in the result.</summary>
    /// <param name="fromEnter">Whether a keyboard confirmation must use the Enter dispatch path</param>
    private async Task ExecutePaletteSelectionAsync(bool fromEnter)
    {
        var index = PaletteResults.SelectedIndex;
        if (!IsPanelOnScreen || IsTextComposing(FocusManager?.GetFocusedElement() as TextBox) ||
            index < 0 || index >= _paletteResults.Length)
        {
            return;
        }
        var result = _paletteResults[index];
        var item = result.Source is { } card ? card.Item : _paletteItem;
        if (_paletteScope != CurrentPaletteScope() ||
            (result.Source is not null && !ReferenceEquals(item, _viewModel.SelectedOrFirst())))
        {
            RefreshCommandPalette();
            return;
        }
        if (result.Command is not { } command)
        {
            await ExecuteContextPaletteResultAsync(result, item);
            return;
        }
        if (!CanExecutePanelCommand(command, item))
        {
            RefreshCommandPalette();
            return;
        }
        CloseCommandPalette(restoreFocus: true);
        if (fromEnter && command is PanelCommand.Paste or PanelCommand.Copy or PanelCommand.PasteText)
        {
            await ExecuteEnterCommandAsync(command, item);
        }
        else
        {
            await ExecutePanelCommandAsync(command, item);
        }
    }

    /// <summary>Refilters the action list before any subsequent key event can activate a result from the old query.</summary>
    /// <param name="sender">Palette query box whose property changed</param>
    /// <param name="e">Notification used to distinguish text edits from other property changes</param>
    private void PaletteQuery_PropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == TextBox.TextProperty)
        {
            RefreshCommandPalette(keepSelection: false);
        }
    }

    /// <summary>Fits complete 30 DIP command rows and their one DIP margins in the current dock.</summary>
    /// <param name="sender">Viewport whose layout size changed</param>
    /// <param name="e">New viewport dimensions used to fit whole command rows</param>
    private void PaletteViewport_SizeChanged(object? sender, SizeChangedEventArgs e)
    {
        const double rowHeight = 32;
        var height = e.NewSize.Height;
        PaletteResults.Height = height >= rowHeight ? Math.Floor(height / rowHeight) * rowHeight : height;
    }

    /// <summary>Activates the selected action from the palette's run button.</summary>
    /// <param name="sender">Palette run button raising the event</param>
    /// <param name="e">Routed click notification</param>
    private async void PaletteRun_Click(object? sender, RoutedEventArgs e) =>
        await ExecutePaletteSelectionAsync(fromEnter: false);

    /// <summary>Dismisses the palette without activating its selected action.</summary>
    /// <param name="sender">Palette close button raising the event</param>
    /// <param name="e">Routed click notification</param>
    private void PaletteClose_Click(object? sender, RoutedEventArgs e) => CloseCommandPalette(restoreFocus: true);

    /// <summary>Consumes the outside click so that it cannot trigger a card behind the palette.</summary>
    /// <param name="sender">Palette backdrop handling pointer input</param>
    /// <param name="e">Pointer event whose source distinguishes an outside click from a click inside the palette</param>
    private void PaletteBackdrop_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (ReferenceEquals(e.Source, CommandPalette))
        {
            e.Handled = true;
            CloseCommandPalette(restoreFocus: true);
        }
    }

    /// <summary>Activates the action the user double-clicks in the palette results.</summary>
    /// <param name="sender">Palette results list receiving the gesture</param>
    /// <param name="e">Double-tap event whose source must belong to the currently selected row</param>
    private async void PaletteResults_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Control source &&
            (source as ListBoxItem ?? source.FindAncestorOfType<ListBoxItem>()) is { Content: PaletteEntry label } &&
            ReferenceEquals(label, PaletteResults.SelectedItem))
        {
            await ExecutePaletteSelectionAsync(fromEnter: false);
        }
    }
}
