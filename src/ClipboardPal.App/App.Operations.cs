using Avalonia.Threading;
using ClipboardPal.Platform;

namespace ClipboardPal;

public partial class App
{
    /// <summary>Returns deferred pointer input only to the same panel session and running desktop.</summary>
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
