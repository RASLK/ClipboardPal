using ClipboardPal.Platform;

namespace ClipboardPal;

public partial class ScreenshotOverlayWindow
{
    private bool _retryableSavePending;
    private CancellationTokenSource? _stillExportCancellation;

    /// <summary>Keeps the active editor and its original frame until a still export is committed.</summary>
    /// <param name="action">Still export command selecting the default destination or a one-off file path</param>
    private async Task TryStillExportAsync(ConfirmAction action)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
        _retryableSavePending = true;
        _stillExportCancellation = cancellation;
        var status = "shot.editor.save.cancelled";
        try
        {
            if (await CaptureSelectionAsync(
                action: action,
                recognizeText: false,
                prepareRecording: false,
                token: cancellation.Token) && !_finished)
            {
                RememberConfirmedSelection();
                _finished = true;
                InteractionEnded?.Invoke();
            }
        }
        catch (OperationCanceledException)
        {
            // Escape or the picker cancelled the save. Shutdown closes the editor after the save unwinds.
        }
        catch (CaptureDisplayChangedException)
        {
            AbortChangedDisplay();
        }
        catch (UnmappedDesktopCaptureException)
        {
            status = "screenshot.error.desktopGeometry";
        }
        catch (Exception)
        {
            status = "screenshot.error.file";
        }
        finally
        {
            _retryableSavePending = false;
            _stillExportCancellation = null;
            if (_finished || _shutdown.IsCancellationRequested)
            {
                _completion.TrySetResult();
            }
            else
            {
                _feedbackSuspension ??= _feedback.SuspendForCapture();
                RestoreCaptureHost();
                GoalStatus.Text = _l10n[status];
                GoalStatus.IsVisible = true;
            }
        }
    }
}
