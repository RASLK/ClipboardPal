using ClipboardPal.Platform;

namespace ClipboardPal;

internal partial class ScreenshotOverlayWindow
{
    private bool _retryableSavePending;
    private CancellationTokenSource? _stillExportCancellation;

    /// <summary>The native host can distinguish denied screen access from other acquisition failures.</summary>
    internal Func<string> CaptureErrorKey { get; init; } = static () => "screenshot.error.capture";

    /// <summary>Releases the global Escape binding while another window or OCR owns keyboard input.</summary>
    internal event Action<bool>? RecognitionVisibilityChanged;

    /// <summary>Keeps a captured still private until its export or text action finishes.</summary>
    /// <param name="action">Retryable file or whole-selection text command</param>
    private async Task TryStillExportAsync(ConfirmAction action)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
        _retryableSavePending = true;
        _stillExportCancellation = cancellation;
        (CaptureArea Area, byte[] Pixels)? pending = null;
        IsRecognizingText = action is ConfirmAction.Text or ConfirmAction.ReviewText;
        var status = IsRecognizingText ? "shot.retry.text" : "shot.editor.save.cancelled";
        try
        {
            if (IsRecognizingText)
            {
                RecognitionVisibilityChanged?.Invoke(true);
            }
            var disposition = await CaptureSelectionAsync(
                action: action,
                recognizeText: false,
                prepareRecording: false,
                token: cancellation.Token,
                retain: (area, pixels) => pending = (area, pixels));
            if (disposition == CaptureDisposition.ClipboardUnconfirmed)
            {
                status = "shot.copy.unconfirmed";
            }
            else if (disposition == CaptureDisposition.Completed && !_finished)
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
            status = pending is null && _frozen is null ? CaptureErrorKey()
                : IsRecognizingText ? "shot.retry.text" : "screenshot.error.file";
        }
        finally
        {
            if (!_finished && !_shutdown.IsCancellationRequested && pending is { } crop)
            {
                try
                {
                    await DisplayFrameAsync(FreezeNow, crop.Pixels, _l10n["shot.still"], retainedCrop: crop.Area);
                }
                catch (CaptureDisplayChangedException)
                {
                    AbortChangedDisplay();
                }
                catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
                {
                    // Shutdown still joins the pending decoder before tearing down the host.
                }
                catch (Exception)
                {
                    // A preview failure must never turn a retry into a fresh desktop read.
                    _frozen = crop.Pixels;
                    MarkSource(FreezeNow, _l10n["shot.still"], crop.Area);
                    status = "shot.retry.preview";
                }
            }
            var wasRecognizing = IsRecognizingText;
            IsRecognizingText = false;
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
                if (wasRecognizing)
                {
                    RecognitionVisibilityChanged?.Invoke(false);
                }
                GoalStatus.Text = _l10n[status];
                GoalStatus.IsVisible = true;
            }
        }
    }
}
