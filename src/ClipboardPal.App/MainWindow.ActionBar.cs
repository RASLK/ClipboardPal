using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using ClipboardPal.Core.Models;

namespace ClipboardPal;

internal partial class MainWindow
{
    // Commands share one target across the palette, the options menu and the action bar.
    // The generation also invalidates a gesture that outlives a hide/show on the same item.
    private readonly record struct PanelCommandTarget(ClipItem? Item, (PanelSpace Space, Guid? ListId) Scope,
        long Generation, long Marks);

    private PanelCommandTarget _barTarget;
    private long _markRevision;

    /// <summary>Identifies the interaction that armed a card header button.</summary>
    internal int CardSelectionSession => _searchSession;

    /// <summary>Captures the selection and workspace together before a menu or button takes focus.</summary>
    private PanelCommandTarget CurrentCommandTarget() =>
        new(_viewModel.SelectedOrFirst(), CurrentPaletteScope(), PanelGeneration, _markRevision);

    /// <summary>Observes the visible result list, including a replacement that keeps the same index.</summary>
    private void InitializeActionBar()
    {
        _l10n.LanguageChanged += RefreshActionBar;
        _viewModel.FilteredItems.CollectionChanged += ActionResultsChanged;
    }

    /// <summary>Releases both long-lived publishers and any observed selection when the window closes.</summary>
    private void DisposeActionBar()
    {
        _l10n.LanguageChanged -= RefreshActionBar;
        _viewModel.FilteredItems.CollectionChanged -= ActionResultsChanged;
        ClearActionTarget();
    }

    /// <summary>A previously armed action cannot follow a recycled card, tab switch or changed queue label.</summary>
    private void ClearActionTarget()
    {
        if (_barTarget.Item is { } item)
        {
            item.PropertyChanged -= ActionItemChanged;
        }
        _barTarget = default;
        RevokeActionGestures();
    }

    /// <summary>A label or scope can change while the same item remains selected.</summary>
    private void RevokeActionGestures()
    {
        PaletteShortcutHint.RevokeGesture();
        ActionInspect.RevokeGesture();
        ActionCopy.RevokeGesture();
        ActionQueue.RevokeGesture();
        ActionPaste.RevokeGesture();
        ActionPasteCompact.RevokeGesture();
        ActionPasteHeader.RevokeGesture();
    }

    /// <summary>Shows one primary command in the footer, or by search when there is no room for a footer.</summary>
    private void ArrangeActionBar(double width)
    {
        var showFullStrip = HintBar.IsVisible && width >= 760;
        ActionStrip.IsVisible = showFullStrip;
        ActionPasteCompact.IsVisible = HintBar.IsVisible && !showFullStrip;
        ActionPasteHeader.IsVisible = !HintBar.IsVisible;
        QuickHint.IsVisible = CloseHint.IsVisible = width >= (showFullStrip ? 1180 : 680);
        NavigationHint.IsVisible = width >= (showFullStrip ? 1020 : 460);
        PaletteShortcutHint.IsVisible = width >= 460 && !string.IsNullOrEmpty(PaletteShortcutLabel.Text);
        ActionStrip.Classes.Set("extended", width >= 960);
        RefreshActionBar();
    }

    /// <summary>Rebinds when an item disappears or a new fallback becomes the first result.</summary>
    private void ActionResultsChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        if (_panelShown && !_viewModel.IsSearching)
        {
            RefreshActionBar();
        }
    }

    /// <summary>Update reversible commands immediately, even when a shortcut changed the selected item in place.</summary>
    private void ActionItemChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(ClipItem.IsQueued) or nameof(ClipItem.IsInTrash) or
            nameof(ClipItem.IsEditing) or nameof(ClipItem.OcrText))
        {
            RefreshActionBar();
        }
    }

    /// <summary>Updates the shared command target for all panel layouts.</summary>
    private void RefreshActionBar()
    {
        if (!_panelShown || _viewModel.HasToast)
        {
            ClearActionTarget();
            ActionPasteCompact.IsEnabled = false;
            ActionPasteHeader.IsEnabled = false;
            return;
        }
        var target = CurrentCommandTarget();
        var item = target.Item;
        if (!ReferenceEquals(_barTarget.Item, item))
        {
            ClearActionTarget();
            if (item is not null)
            {
                item.PropertyChanged += ActionItemChanged;
            }
        }
        else
        {
            RevokeActionGestures();
        }
        _barTarget = target;

        var individual = !_viewModel.IsTrashSpace && _combined.Count == 0;
        ActionInspect.IsVisible = individual;
        ActionQueue.IsVisible = individual && _viewModel.ShowQueueToggle;
        ActionCopy.IsVisible = individual && ActionStrip.Classes.Contains("extended");
        ActionQueueLabel.Text = _l10n[item?.IsQueued == true ? "tip.queue.remove" : "tip.queue.add"];
        ActionQueueGlyph.Confirmation = item?.IsQueued == true ? 1 : 0;
        ActionInspectGlyph.Role = item?.IsImage == true ? GlyphRole.View : GlyphRole.Edit;
        ActionInspectLabel.Text = _l10n[item?.IsImage == true ? "tip.view" : "panel.action.draft"];
        ActionPasteLabel.Text = _l10n[PasteCaption(item)];
        ActionPasteHeaderLabel.Text = ActionPasteCompactLabel.Text = _l10n[PasteCaption(item, compact: true)];
        ActionCopyLabel.Text = _l10n["panel.action.copy"];
        ConfigureAction(ActionPaste, PanelCommand.Paste, ActionPasteLabel.Text);
        ConfigureAction(ActionPasteCompact, PanelCommand.Paste, ActionPasteCompactLabel.Text);
        ConfigureAction(ActionPasteHeader, PanelCommand.Paste, ActionPasteHeaderLabel.Text);
        ConfigureAction(ActionQueue, PanelCommand.ToggleQueue, ActionQueueLabel.Text);
        ConfigureAction(ActionCopy, PanelCommand.Copy, ActionCopyLabel.Text);
        ConfigureAction(ActionInspect, PanelCommand.Inspect, ActionInspectLabel.Text);
    }

    /// <summary>Routes button availability through the same rules as palette and keyboard commands.</summary>
    private void ConfigureAction(Button button, PanelCommand command, string? caption)
    {
        button.IsEnabled = _barTarget.Item?.IsEditing != true && CanExecutePanelCommand(command, _barTarget.Item);
        if (AutomationProperties.GetName(button) != caption)
        {
            AutomationProperties.SetName(button, caption ?? string.Empty);
            ToolTip.SetTip(button, caption);
        }
    }

    /// <summary>Opens the same command palette advertised by the keyboard hint.</summary>
    private async void PaletteHint_Click(object? sender, RoutedEventArgs args)
    {
        if (IsActive && !_viewModel.HasToast)
        {
            await ExecutePanelCommandAsync(PanelCommand.OpenPalette, null);
        }
    }

    /// <summary>Never retarget a held gesture to a new result or let an old toast expose the commands behind it.</summary>
    private async void ActionBar_Click(object? sender, RoutedEventArgs args)
    {
        args.Handled = true;
        if (sender is PanelActionButton button && CanInvokeAction(button))
        {
            await ExecutePanelCommandAsync(ActionCommand(button), _barTarget.Item);
        }
    }

    /// <summary>Both pointer and keyboard activations must still refer to the displayed action.</summary>
    private bool CanInvokeAction(PanelActionButton button) =>
        IsActive && !_viewModel.HasToast && HistorySurface.IsVisible &&
        button.IsEffectivelyVisible && button.IsEffectivelyEnabled && _barTarget == CurrentCommandTarget();

    /// <summary>Resolves the focused or clicked action without changing selection.</summary>
    private PanelCommand ActionCommand(PanelActionButton button) => button == ActionQueue ? PanelCommand.ToggleQueue :
        button == ActionCopy ? PanelCommand.Copy : button == ActionInspect ? PanelCommand.Inspect : PanelCommand.Paste;

    /// <summary>The primary action follows the same selection semantics as Enter.</summary>
    private string PasteCaption(ClipItem? item, bool compact = false) => HasImagePair
        ? compact ? "panel.action.compareCompact" : "imageCompare.start"
        : _combined.Count > 0 ? compact ? "panel.action.toolsCompact" : "tools.title"
        : item?.IsInTrash == true ? compact ? "panel.action.restoreCompact" : "panel.command.restore"
        : "hint.paste";
}

/// <summary>Preserves the normal Avalonia button gesture while rejecting a release after its command changed.</summary>
internal class PanelActionButton : Button
{
    private bool _revoked;
    private bool _ownsSpace;
    protected override Type StyleKeyOverride => typeof(Button);

    /// <summary>Disarms a pending press without changing focus, layout or pointer capture.</summary>
    internal void RevokeGesture()
    {
        if (IsPressed)
        {
            _revoked = true;
        }
    }

    /// <summary>A fresh pointer gesture can use the current target.</summary>
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed)
        {
            _ownsSpace = false;
            _revoked = false;
        }
        base.OnPointerPressed(e);
    }

    /// <summary>Space activates on release. Auto-repeat must not rearm the button during the same press.</summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Space)
        {
            if (IsPressed)
            {
                e.Handled = true;
                return;
            }
            _ownsSpace = true;
            _revoked = false;
        }
        base.OnKeyDown(e);
    }

    /// <summary>Avalonia can click a newly focused button on a Space release received without its press.</summary>
    protected override void OnKeyUp(KeyEventArgs e)
    {
        if (e.Key == Key.Space)
        {
            if (!_ownsSpace)
            {
                e.Handled = true;
                return;
            }
            _ownsSpace = false;
        }
        base.OnKeyUp(e);
    }

    /// <summary>A return to the same button cannot redeem an old Space press.</summary>
    protected override void OnLostFocus(RoutedEventArgs e)
    {
        _ownsSpace = false;
        base.OnLostFocus(e);
    }

    /// <summary>Consume a revoked release before it can raise Click on a different target.</summary>
    protected override void OnClick()
    {
        if (!_revoked)
        {
            base.OnClick();
        }
        _revoked = false;
    }
}

/// <summary>Rejects a held card selection when the view changes or its container is recycled.</summary>
internal sealed class CardSelectionButton : PanelActionButton
{
    private int? _pressedInSession;
    private int? CurrentSession => (TopLevel.GetTopLevel(this) as MainWindow)?.CardSelectionSession;

    /// <summary>Records the interaction session when the primary pointer button arms selection.</summary>
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed)
        {
            _pressedInSession = CurrentSession;
        }
        base.OnPointerPressed(e);
    }

    /// <summary>Rejects a pointer release after panel interaction has changed.</summary>
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (_pressedInSession != CurrentSession)
        {
            RevokeGesture();
        }
        base.OnPointerReleased(e);
    }

    /// <summary>Records the interaction session only for the initial Space press.</summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Space && !IsPressed)
        {
            _pressedInSession = CurrentSession;
        }
        base.OnKeyDown(e);
    }

    /// <summary>Rejects a Space release after panel interaction has changed.</summary>
    protected override void OnKeyUp(KeyEventArgs e)
    {
        if (e.Key == Key.Space && _pressedInSession != CurrentSession)
        {
            RevokeGesture();
        }
        base.OnKeyUp(e);
    }

    /// <summary>Revokes a press if a recycled template changes its clip, even if it later comes back.</summary>
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property == DataContextProperty)
        {
            RevokeGesture();
        }
        base.OnPropertyChanged(change);
    }
}
