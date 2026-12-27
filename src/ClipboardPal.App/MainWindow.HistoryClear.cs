using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.ViewModels;

namespace ClipboardPal;

internal partial class MainWindow
{
    private HistoryClearWindow? _panelClearConfirmation;

    /// <summary>Routes both clear commands through the model once and prevents overlapping confirmations.</summary>
    internal void RequestPanelClear(bool fromTray)
    {
        if (_clipActionsStopped || _panelClearConfirmation is not null)
        {
            return;
        }

        if (!_viewModel.RequestPanelClear(fromTray, ShowPanelClearConfirmation))
        {
            ReportClearUnavailable();
        }
    }

    /// <summary>A tray invocation must report refusal without forcing the panel to reopen.</summary>
    private void ReportClearUnavailable()
    {
        if (IsPanelOnScreen)
        {
            _viewModel.ShowToast(_l10n["history.purge.blocked"], null, null, TimeSpan.FromSeconds(4));
        }
        else
        {
            _feedback.Flash(FeedbackKind.Failure, caption: _l10n["history.purge.blocked"]);
        }
    }

    /// <summary>Shows one independent preview so closing it cannot bring a hidden panel forward.</summary>
    private void ShowPanelClearConfirmation(PanelClearScope scope, HistoryClearPreview preview, Func<Task<HistoryClearOutcome>> commit)
    {
        var dialog = new HistoryClearWindow(scope, preview, _viewModel.Loc, commit)
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ShowInTaskbar = true,
            Topmost = IsPanelOnScreen && Topmost
        };
        var desktop = Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;
        _panelClearConfirmation = dialog;
        Closed += OwnerClosed;
        dialog.Activated += DialogActivated;
        dialog.Deactivated += DialogDeactivated;
        dialog.Closed += DialogClosed;
        if (desktop is not null)
        {
            desktop.ShutdownRequested += ShutdownRequested;
        }
        try
        {
            dialog.Show();
        }
        catch (Exception error) when (error is InvalidOperationException or PlatformNotSupportedException or System.ComponentModel.Win32Exception)
        {
            // Show can fail after opening a native window. Close it and revoke the action before allowing a retry.
            ReleaseDialog();
            dialog.Close();
            ReportClearUnavailable();
        }

        /// <summary>Dismisses an independent preview when the panel itself is destroyed.</summary>
        void OwnerClosed(object? sender, EventArgs e) => ClosePanelClearConfirmation();

        /// <summary>Revokes consent before the desktop begins asynchronous shutdown.</summary>
        void ShutdownRequested(object? sender, ShutdownRequestedEventArgs e) => ClosePanelClearConfirmation();

        /// <summary>Keeps the active preview in front of a visible always-on-top panel.</summary>
        void DialogActivated(object? sender, EventArgs e) => dialog.Topmost = IsPanelOnScreen && Topmost;

        /// <summary>Lets other applications cover the preview as soon as the user switches away.</summary>
        void DialogDeactivated(object? sender, EventArgs e) => dialog.Topmost = false;

        /// <summary>Frees the preview slot and subscriptions before accepting another request.</summary>
        void DialogClosed(object? sender, EventArgs e) => ReleaseDialog();

        /// <summary>Releases both publisher and window handlers when the preview ends.</summary>
        void ReleaseDialog()
        {
            if (desktop is not null)
            {
                desktop.ShutdownRequested -= ShutdownRequested;
            }
            Closed -= OwnerClosed;
            dialog.Activated -= DialogActivated;
            dialog.Deactivated -= DialogDeactivated;
            dialog.Closed -= DialogClosed;
            _panelClearConfirmation = null;
        }
    }

    /// <summary>Closes an outstanding preview without applying its deletion.</summary>
    private void ClosePanelClearConfirmation() => _panelClearConfirmation?.Close();
}
