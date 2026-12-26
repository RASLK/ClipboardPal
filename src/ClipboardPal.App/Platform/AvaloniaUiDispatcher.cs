using ClipboardPal.Core.Abstractions;

namespace ClipboardPal.Platform;

/// <summary>
/// Routes platform callbacks through the Avalonia UI thread
/// </summary>
/// <param name="dispatcher">The dispatcher that owns the application's UI</param>
public sealed class AvaloniaUiDispatcher(Avalonia.Threading.Dispatcher dispatcher) : IUiDispatcher
{
    /// <summary>
    /// Enqueues work at normal priority and returns before it runs
    /// </summary>
    /// <param name="action">The callback to run on the UI thread</param>
    public void Post(Action action) =>
        dispatcher.Post(action, Avalonia.Threading.DispatcherPriority.Normal);

    /// <summary>
    /// Runs work on the UI thread and exposes its completion to the caller
    /// </summary>
    /// <param name="action">The callback to run on the UI thread</param>
    public Task InvokeAsync(Action action) =>
        dispatcher.InvokeAsync(action).GetTask();

    /// <summary>
    /// Queues work behind normal-priority UI work and exposes its completion
    /// </summary>
    /// <param name="action">The callback to run at background priority</param>
    public Task InvokeBackgroundAsync(Action action) =>
        dispatcher.InvokeAsync(action, Avalonia.Threading.DispatcherPriority.Background).GetTask();

    /// <summary>
    /// Tests whether the current thread owns the UI dispatcher
    /// </summary>
    /// <returns>True when the caller can access the UI directly</returns>
    public bool CheckAccess() => dispatcher.CheckAccess();
}
