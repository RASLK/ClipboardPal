using Avalonia.Threading;

namespace ClipboardPal.Platform;

/// <summary>Serializes Windows and X11 writes until the platform finishes, even if a caller stops waiting.</summary>
internal sealed class ClipboardWriteGate
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    // The dispatcher owns both values. A snapshot spanning even a completed write is stale.
    internal bool Writing { get; private set; }
    internal long Generation { get; private set; }

    /// <summary>Checks a captured generation immediately before the watcher may publish a snapshot.</summary>
    internal bool CanPublish(long generation) => !Writing && generation == Generation;

    /// <summary>Allows cancellation in the queue, while the actual write retains exclusive ownership once started.</summary>
    internal async Task RunAsync(Func<Task> write, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await Dispatcher.UIThread.InvokeAsync<Task>(async () =>
            {
                token.ThrowIfCancellationRequested();
                Writing = true;
                Generation++;
                try
                {
                    await write().ConfigureAwait(true);
                }
                finally
                {
                    Writing = false;
                }
            }, DispatcherPriority.Normal, token).GetTask().Unwrap().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }
}
