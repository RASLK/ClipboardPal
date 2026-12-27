using Avalonia.Controls;
using Avalonia.Interactivity;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Platform;

namespace ClipboardPal;

/// <summary>Offers a destination retry for a completed recording without displaying its contents.</summary>
internal partial class RecordingRecoveryWindow : Window
{
    private readonly TaskCompletionSource<RecordingSaveAction> _decision =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private RecordingSaveAction? _action;
    private readonly string _closeHint;

    /// <summary>Displays the save problem and the actions available in the original destination mode.</summary>
    internal RecordingRecoveryWindow(ILocalizationService text, RecordingSaveProblem problem, string? folder)
    {
        InitializeComponent();
        _closeHint = text["shot.record.recovery.close"];
        Title = text["shot.record.recovery.title"];
        ProblemLabel.Text = text[problem == RecordingSaveProblem.DestinationCancelled
            ? "shot.record.recovery.cancelled"
            : "shot.record.recovery.failed"];
        RetryButton.IsVisible = folder is not null;
        RetryButton.Content = text[string.IsNullOrWhiteSpace(folder)
            ? "settings.capture.folder.choose"
            : "shot.record.recovery.retry"];
        SaveAsButton.Content = text["shot.export.as"];
        DiscardButton.Content = text["shot.record.recovery.discard"];
    }

    /// <summary>Waits for a user decision and closes promptly on capture shutdown.</summary>
    internal async Task<RecordingSaveAction> RunAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            Show();
            return await _decision.Task.WaitAsync(token);
        }
        finally
        {
            if (IsVisible)
            {
                _action = RecordingSaveAction.Discard;
                Close();
            }
        }
    }

    /// <summary>Keeps the decision reachable from a fullscreen macOS Space and focuses a safe action.</summary>
    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (OperatingSystem.IsMacOS())
        {
            MacOverlayPanel.ConfigureHistoryWindow(this);
        }
        SaveAsButton.Focus();
    }

    /// <summary>A cancelled file picker followed by a window-close shortcut must not discard the only copy.</summary>
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_action is null && e.CloseReason is WindowCloseReason.WindowClosing or WindowCloseReason.Undefined)
        {
            e.Cancel = true;
            ProblemLabel.Text = _closeHint;
            SaveAsButton.Focus();
        }
    }

    /// <summary>Only releases the recording owner after the prompt has closed.</summary>
    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _decision.TrySetResult(_action ?? RecordingSaveAction.Discard);
    }

    /// <summary>Retries the original destination mode after the window closes.</summary>
    private void Retry_Click(object? sender, RoutedEventArgs e)
    {
        _action = RecordingSaveAction.Retry;
        Close();
    }

    /// <summary>Opens a one-time destination picker after the window closes.</summary>
    private void SaveAs_Click(object? sender, RoutedEventArgs e)
    {
        _action = RecordingSaveAction.SaveAs;
        Close();
    }

    /// <summary>Releases the unsaved recording.</summary>
    private void Discard_Click(object? sender, RoutedEventArgs e)
    {
        _action = RecordingSaveAction.Discard;
        Close();
    }
}
