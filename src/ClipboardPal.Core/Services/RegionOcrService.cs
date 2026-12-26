using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.ViewModels;

namespace ClipboardPal.Core.Services;

/// <summary>
/// The user-facing outcome of recognizing a crop from a saved image
/// </summary>
/// <param name="Text">Recognized text when the region contains any</param>
/// <param name="Error">The failure message when recognition cannot complete</param>
public sealed record RegionOcrOutcome(string? Text, string? Error)
{
    /// <summary>Only a known failure can offer a one-click retry with the previous crop.</summary>
    public bool CanRetrySameRegion { get; internal init; } = Error is not null;

    /// <summary>
    /// Represents a completed recognition attempt without an execution error
    /// </summary>
    /// <param name="text">The recognized text, or null for a region that contained no text</param>
    /// <returns>The completed outcome with no error</returns>
    public static RegionOcrOutcome Done(string? text) => new(text, null);
    /// <summary>
    /// Represents a recognition failure that can be shown to the user
    /// </summary>
    /// <param name="error">The failure message selected for the OCR operation</param>
    /// <returns>The failed outcome with no text to copy</returns>
    public static RegionOcrOutcome Failed(string error) => new(null, error);
}

/// <summary>
/// Reads text out of a part of an image the app already has. The recognized text goes to the
/// clipboard and into history as its own entry, while the picture's card remembers that it was
/// recognized so the badge can light up.
/// </summary>
public sealed class RegionOcrService
{
    private readonly IOcrService _ocr;
    private readonly IClipboardWatcher _clipboard;
    private readonly HistoryStore _store;
    private readonly MainViewModel _main;
    private readonly IUiDispatcher _dispatcher;
    private readonly ILocalizationService _l10n;
    private readonly IFeedbackOverlay _feedback;
    internal TimeProvider ClipboardClock { get; init; } = TimeProvider.System;

    /// <summary>
    /// Connects crop recognition to the existing card, clipboard, and user feedback
    /// </summary>
    /// <param name="ocr">The recognizer for the selected image region</param>
    /// <param name="clipboard">The platform clipboard writer for recognized text</param>
    /// <param name="store">The retained profile history store, with clip additions handled through <paramref name="main"/></param>
    /// <param name="main">The clipboard panel model that accepts the recognized text as a clip</param>
    /// <param name="dispatcher">The dispatcher for updating cards and history on the UI thread</param>
    /// <param name="l10n">The localized strings for recognition feedback</param>
    /// <param name="feedback">The screen overlay that reports pending and final outcomes</param>
    public RegionOcrService(
        IOcrService ocr,
        IClipboardWatcher clipboard,
        HistoryStore store,
        MainViewModel main,
        IUiDispatcher dispatcher,
        ILocalizationService l10n,
        IFeedbackOverlay feedback)
    {
        _ocr = ocr;
        _clipboard = clipboard;
        _store = store;
        _main = main;
        _dispatcher = dispatcher;
        _l10n = l10n;
        _feedback = feedback;
    }

    /// <summary>
    /// Recognizes the crop, updates the source card, and publishes successful text to the clipboard and history
    /// </summary>
    /// <param name="item">The card whose picture was cropped, updated with the result.</param>
    /// <param name="croppedPng">The selected region, already cut out of the source image.</param>
    /// <param name="anchor">Where on screen to flash the result. The panel is normally closed by
    /// the time recognition ends, so the card's own badge is not something the user is looking at.</param>
    /// <param name="cancellationToken">Cancellation for the explicit OCR request and its clipboard publication</param>
    /// <returns>The recognized text, a completed empty result, or a failure message</returns>
    public async Task<RegionOcrOutcome> RecognizeAsync(
        ClipItem item,
        byte[] croppedPng,
        ScreenPoint? anchor = null,
        CancellationToken cancellationToken = default)
    {
        if (croppedPng.Length == 0)
        {
            var empty = _l10n["ocr.error.failed"];
            await _dispatcher.InvokeAsync(() =>
            {
                item.OcrStatus = OcrStatus.Failed;
                item.OcrError = empty;
            });
            _feedback.Flash(FeedbackKind.Failure, anchor, empty);
            return RegionOcrOutcome.Failed(empty);
        }

        try
        {
            await _dispatcher.InvokeAsync(() => item.BeginOcr()).ConfigureAwait(false);
            OcrResult result;
            using (_feedback.ShowWhileWaiting(anchor, _l10n["screenshot.working.ocr"]))
            {
                result = await _ocr.RecognizePngAsync(croppedPng, cancellationToken).ConfigureAwait(false);
            }
            cancellationToken.ThrowIfCancellationRequested();
            var text = result.Outcome == OcrOutcome.Success ? result.Text?.Trim() : null;

            if (string.IsNullOrWhiteSpace(text))
            {
                var failed = result.Outcome is OcrOutcome.EngineUnavailable or OcrOutcome.Failed;
                var error = failed
                    ? (string.IsNullOrWhiteSpace(result.Error) ? _l10n["ocr.error.failed"] : result.Error)
                    : _l10n["ocr.error.noText"];
                await _dispatcher.InvokeAsync(() =>
                {
                    item.OcrStatus = failed ? OcrStatus.Failed : OcrStatus.NoText;
                    item.OcrError = failed ? error : null;
                    item.OcrConfidence = null;
                });
                // A cross where the user was looking, instead of a toast inside a panel that has
                // already closed itself and will only surface the message on the next open.
                _feedback.Flash(FeedbackKind.Failure, anchor, error);
                return failed
                    ? RegionOcrOutcome.Failed(error)
                    : RegionOcrOutcome.Done(null);
            }

            if (!await CaptureClipboardWrite.ConfirmAsync(ct => _clipboard.SetTextAsync(text, ct),
                    cancellationToken, ClipboardClock).ConfigureAwait(false))
            {
                var unconfirmed = _l10n["shot.copy.unconfirmed"];
                await _dispatcher.InvokeAsync(() =>
                {
                    item.OcrStatus = OcrStatus.Failed;
                    item.OcrError = unconfirmed;
                });
                _feedback.Flash(FeedbackKind.Failure, anchor, unconfirmed);
                // A late platform write could still complete. A new request must explicitly select a region.
                return RegionOcrOutcome.Failed(unconfirmed) with { CanRetrySameRegion = false };
            }
            _feedback.Flash(FeedbackKind.Success, anchor);

            await _dispatcher.InvokeAsync(() =>
            {
                item.FullImageOcrText ??= item.OcrText;
                item.OcrText = text;
                item.OcrError = null;
                item.OcrConfidence = result.Confidence;
                item.OcrStatus = OcrStatus.Done;

                // Added here rather than left to the clipboard watcher, which is muted for a
                // moment after the app writes to the clipboard itself.
                _main.AddCaptured(new ClipItem
                {
                    Type = ClipItemType.Text,
                    Text = text,
                    Hash = HistoryStore.Sha256Text(text),
                    SourceApp = "ClipboardPal"
                });
            });

            return RegionOcrOutcome.Done(text);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await _dispatcher.InvokeAsync(() => item.OcrStatus = OcrStatus.None);
            throw;
        }
        catch (Exception)
        {
            var message = _l10n["ocr.error.failed"];
            await _dispatcher.InvokeAsync(() =>
            {
                item.OcrStatus = OcrStatus.Failed;
                item.OcrError = message;
            });
            _feedback.Flash(FeedbackKind.Failure, anchor, message);
            return RegionOcrOutcome.Failed(message);
        }
    }
}
