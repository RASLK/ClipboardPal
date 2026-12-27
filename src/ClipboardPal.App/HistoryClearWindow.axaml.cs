using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using ClipboardPal.Core.Services;
using ClipboardPal.Core.ViewModels;

namespace ClipboardPal;

/// <summary>Shows aggregate history counts and asks for explicit confirmation before clearing history.</summary>
internal partial class HistoryClearWindow : Window
{
    private readonly LocView? _panelLabels;
    private Func<Task<HistoryClearOutcome>>? _commit;
    private bool _closed;

    /// <summary>Displays the counts and consequences captured for this confirmation.</summary>
    internal HistoryClearWindow(HistoryClearPreview preview, LocView loc)
    {
        InitializeComponent();
        Title = Heading.Text = loc["history.purge.title"];
        Consequence.Text = loc["history.purge.consequence"];
        TotalLabel.Text = loc["history.purge.total"];
        ActiveLabel.Text = loc["history.purge.active"];
        TrashLabel.Text = loc["history.purge.trash"];
        UnavailableLabel.Text = loc["history.purge.unavailable"];
        PinnedLabel.Text = loc["history.purge.pinned"];
        QueuedLabel.Text = loc["history.purge.queued"];
        Retained.Text = loc["history.purge.retained"];

        var culture = CultureInfo.CurrentCulture;
        TotalValue.Text = preview.Total.ToString("N0", culture);
        ActiveValue.Text = preview.Active.ToString("N0", culture);
        TrashValue.Text = preview.Trash.ToString("N0", culture);
        UnavailableValue.Text = preview.Unavailable.ToString("N0", culture);
        PinnedValue.Text = preview.Pinned.ToString("N0", culture);
        QueuedValue.Text = preview.Queued.ToString("N0", culture);

        CancelLabel.Text = loc["dialog.cancel"];
        ConfirmLabel.Text = loc["history.purge.confirm"];
        AutomationProperties.SetName(CancelButton, CancelLabel.Text);
        AutomationProperties.SetName(ConfirmButton, ConfirmLabel.Text);
    }

    /// <summary>Shows only the counts and consequences of the selected panel or tray operation.</summary>
    internal HistoryClearWindow(PanelClearScope scope, HistoryClearPreview preview, LocView loc, Func<Task<HistoryClearOutcome>> commit)
        : this(preview, loc)
    {
        var prefix = scope switch
        {
            PanelClearScope.Unpinned => "history.panelClear.unpinned.",
            PanelClearScope.Trash => "history.panelClear.trash.",
            _ => throw new ArgumentOutOfRangeException(nameof(scope))
        };
        Title = Heading.Text = loc[prefix + "title"];
        Consequence.Text = loc[prefix + "consequence"];
        Retained.Text = loc["history.panelClear.retained"];
        FullHistoryCounts.IsVisible = false;
        DetailedCounts.IsVisible = preview.Queued > 0;
        Height = preview.Queued > 0 ? 424 : 388;
        ConfirmLabel.Text = loc[prefix + "confirm"];
        AutomationProperties.SetName(ConfirmButton, ConfirmLabel.Text);
        _panelLabels = loc;
        _commit = commit;
    }

    /// <summary>Starts keyboard navigation on the safe action.</summary>
    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        CancelButton.Focus(NavigationMethod.Tab);
    }

    /// <summary>Settings owns its writer. A panel confirmation stays open until the approved snapshot commits.</summary>
    private async void Confirm_Click(object? sender, RoutedEventArgs e)
    {
        if (_panelLabels is null)
        {
            Close(true);
            return;
        }
        if (_commit is not { } commit)
        {
            return;
        }

        _commit = null;
        ConfirmButton.IsEnabled = false;
        CancelLabel.Text = _panelLabels["dialog.close"];
        AutomationProperties.SetName(CancelButton, CancelLabel.Text);
        CancelButton.Focus(NavigationMethod.Tab);
        ClearStatus.Text = _panelLabels["history.purge.busy"];
        ClearStatus.IsVisible = true;
        var outcome = await commit();
        if (_closed)
        {
            return;
        }
        if (outcome == HistoryClearOutcome.Saved)
        {
            Close(true);
            return;
        }
        ClearStatus.Text = _panelLabels[outcome switch
        {
            HistoryClearOutcome.Stale => "history.panelClear.stale",
            HistoryClearOutcome.Blocked => "history.purge.blocked",
            HistoryClearOutcome.CleanupPending => "history.purge.pending",
            _ => "history.purge.failed"
        }];
    }

    /// <summary>Dismisses the preview from the Cancel button or Escape.</summary>
    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(false);

    /// <summary>Discards permission to clear if the preview was closed for any reason.</summary>
    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _commit = null;
        base.OnClosed(e);
    }
}
