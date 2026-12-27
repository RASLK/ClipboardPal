using ClipboardPal.Platform;

namespace ClipboardPal;

internal partial class MainWindow
{
    private long _panelGeneration;
    private bool _panelActivationPending;
    internal long PanelGeneration => Volatile.Read(ref _panelGeneration);
    internal AppDiagnostics? PanelDiagnostics { get; init; }
    internal TimeSpan ClipActionTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Revokes work posted by another visible panel or while the panel was hidden.</summary>
    private void AdvancePanelGeneration()
    {
        Interlocked.Increment(ref _panelGeneration);
        _regionLoad?.Cancel();
    }

    /// <summary>Withdraws both pointer and keyboard ownership before closing the current native presentation.</summary>
    /// <returns>Whether the panel was marked visible before input ownership was revoked</returns>
    private bool RevokePanelInput()
    {
        var wasShown = _panelShown;
        _panelShown = false;
        _panelActivationPending = false;
        AdvancePanelGeneration();
        RefreshPanelHotkeyOwnership();
        return wasShown;
    }

    /// <summary>Lets native quick slots suppress input only while the panel itself has focus.</summary>
    private void RefreshPanelHotkeyOwnership()
    {
        var ownsInput = IsPanelOnScreen && IsActive && !_panelActivationPending && !_clipActionsStopped && LibraryWindow is null;
        if (_hotkeys is { } hotkeys)
        {
            hotkeys.PanelVisible = ownsInput;
            if (ownsInput)
            {
                hotkeys.RecheckChord();
            }
        }
        if (!ownsInput)
        {
            _viewModel.SetQuickSelectActive(false);
        }
    }

    /// <summary>Keeps Avalonia's modal owner alive until a confirmed library write has drained at quit.</summary>
    /// <param name="library">Pending library operation to drain before hiding its owner</param>
    /// <param name="wasShown">Whether a visible panel is being hidden</param>
    /// <param name="started">Diagnostic timestamp captured when hiding began, if available</param>
    private async Task HideForShutdownAsync(Task library, bool wasShown, long? started)
    {
        try
        {
            await library;
        }
        finally
        {
            _panelMenu?.Hide();
            HidePanelWindow();
            if (wasShown)
            {
                PanelDiagnostics?.RecordOperation(DiagnosticStage.PanelHide, DiagnosticReason.Stopping, started);
            }
        }
    }
}
