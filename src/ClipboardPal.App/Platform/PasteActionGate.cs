namespace ClipboardPal.Platform;

/// <summary>Tracks the latest explicit clip action on the UI thread.</summary>
internal sealed class PasteActionGate
{
    private CancellationTokenSource? _active;

    /// <summary>
    /// Cancels the previous clip action and registers a new cancellation source
    /// </summary>
    /// <returns>The source to complete after the new action finishes</returns>
    public CancellationTokenSource Begin()
    {
        Cancel();
        _active = new CancellationTokenSource();
        return _active;
    }

    /// <summary>
    /// Disposes a finished action without clearing a newer registration
    /// </summary>
    /// <param name="action">The source returned when the finishing action began</param>
    public void Complete(CancellationTokenSource action)
    {
        if (ReferenceEquals(_active, action))
            _active = null;

        action.Dispose();
    }

    /// <summary>
    /// Detaches and cancels the current action so its owner can complete and dispose it
    /// </summary>
    public void Cancel()
    {
        var active = _active;
        _active = null;
        active?.Cancel();
    }
}
