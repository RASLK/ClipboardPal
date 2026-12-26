using Avalonia.Threading;
using ClipboardPal.Platform;

namespace ClipboardPal;

public partial class App
{
    /// <summary>Returns deferred pointer input only to the same panel session and running desktop.</summary>
    /// <param name="dispatch">Panel action to run if the original session still owns the input</param>
    private void PostPanelInput(Action dispatch)
    {
        var panel = _mainWindow;
        var generation = panel?.PanelGeneration;
        Dispatcher.UIThread.Post(() =>
        {
            if (!_shutdownStarted && ReferenceEquals(panel, _mainWindow) && generation == panel?.PanelGeneration)
            {
                dispatch();
            }
        });
    }

    /// <summary>Checks the absolute launch deadline on the UI thread and records the result of waiting for dispatch.</summary>
    /// <param name="request">Desktop command and its absolute dispatch deadline</param>
    /// <param name="token">Cancellation token for the launch request</param>
    /// <returns>Desktop reply with the command outcome and any reported desktop state</returns>
    private async Task<ActivationReply> DispatchLaunchAsync(ActivationRequest request, CancellationToken token)
    {
        var started = _diagnostics.Timestamp();
        var reason = DiagnosticReason.Failed;
        try
        {
            var reply = await Dispatcher.UIThread.InvokeAsync(() => request.Deliver(HandleLaunch, token),
                DispatcherPriority.Background, token);
            reason = reply.Result switch
            {
                ActivationResult.Accepted => DiagnosticReason.Completed,
                ActivationResult.Busy => DiagnosticReason.Busy,
                ActivationResult.Stopping => DiagnosticReason.Stopping,
                ActivationResult.Unconfirmed when Environment.TickCount64 >= request.Deadline => DiagnosticReason.TimedOut,
                ActivationResult.Unconfirmed when token.IsCancellationRequested => DiagnosticReason.Cancelled,
                _ => DiagnosticReason.Rejected
            };
            return reply;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            reason = Environment.TickCount64 >= request.Deadline ? DiagnosticReason.TimedOut : DiagnosticReason.Cancelled;
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogQuitProblem("DesktopCommand", ex);
            return default;
        }
        finally
        {
            _diagnostics.RecordOperation(DiagnosticStage.DesktopDispatch, reason, started);
        }
    }

    /// <summary>Waits within the given shutdown budget and records what stopped the wait.</summary>
    /// <param name="operation">In-flight shutdown operation to observe</param>
    /// <param name="budget">Maximum time to wait for the operation</param>
    /// <param name="stage">Diagnostic category for the shutdown step</param>
    /// <param name="label">Fixed operation name used in the quit log</param>
    private async Task AwaitShutdownStepAsync(Task operation, TimeSpan budget, DiagnosticStage stage, string label)
    {
        var started = _diagnostics.Timestamp();
        var reason = DiagnosticReason.Completed;
        try
        {
            await operation.WaitAsync(budget);
        }
        catch (Exception ex)
        {
            reason = ex is TimeoutException ? DiagnosticReason.TimedOut : DiagnosticReason.Failed;
            LogQuitProblem(label, ex);
        }
        finally
        {
            _diagnostics.RecordOperation(stage, reason, started);
        }
    }
}
