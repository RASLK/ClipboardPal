using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.ViewModels;

namespace ClipboardPal.Core.Services;

/// <summary>Separates an empty recognition from a clipboard attempt whose outcome may still be unknown.</summary>
public readonly record struct TextCaptureResult(string? CopiedText, bool ClipboardAttempted);

/// <summary>
/// Saves the result of the hotkey screenshot overlay: the annotated crop as an image clip, and
/// (optionally) its OCR text as a separate clip. Mirrors <see cref="RegionOcrService"/>'s
/// clipboard/history wiring, but there is no existing <see cref="ClipItem"/> card to update here —
/// the picture itself is the thing being created.
/// </summary>
public sealed class ScreenshotCaptureService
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
    /// Connects the screenshot overlay's capture result to clipboard, history, and OCR services
    /// </summary>
    /// <param name="ocr">The recognizer used when a screenshot should produce text</param>
    /// <param name="clipboard">The system clipboard writer for images and recognized text</param>
    /// <param name="store">The profile history store that allocates paths for captured images</param>
    /// <param name="main">The clipboard panel model that accepts captured clips and shows history errors</param>
    /// <param name="dispatcher">The UI dispatcher for history updates and notifications</param>
    /// <param name="l10n">The localization provider for status and error feedback</param>
    /// <param name="feedback">The screen overlay for capture and recognition results</param>
    public ScreenshotCaptureService(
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

    /// <summary>Publishes the image, then archives it without delaying the copy confirmation.</summary>
    /// <param name="png">The final PNG crop including any annotations</param>
    /// <param name="anchor">The screen point for feedback, or null to use the pointer</param>
    /// <param name="cancellationToken">Cancellation for the clipboard write before archival begins</param>
    /// <param name="recognizeTextForHistory">Whether to archive recognized text in addition to the image clip</param>
    public async Task SaveImageAsync(
        byte[] png, ScreenPoint? anchor = null, CancellationToken cancellationToken = default,
        bool recognizeTextForHistory = false)
    {
        if (!await WriteClipboardAsync(token => _clipboard.SetImageAsync(png, token), anchor, cancellationToken)
                .ConfigureAwait(false))
        {
            return;
        }
        _feedback.Flash(FeedbackKind.Success, anchor);

        var image = new ClipItem
        {
            Type = ClipItemType.Image,
            ImagePath = _store.NewImagePath(),
            SourceApp = "ClipboardPal"
        };
        try
        {
            // Once published, keep the history entry even if the initiating command is cancelled.
            await _main.HistoryLoaded.ConfigureAwait(false);
            await File.WriteAllBytesAsync(image.ImagePath, png).ConfigureAwait(false);
            image.Hash = HistoryStore.Sha256Hex(png);
            await _dispatcher.InvokeAsync(() => _main.AddCaptured(image, archiveRecognizedText: recognizeTextForHistory))
                .ConfigureAwait(false);
        }
        catch (Exception)
        {
            HistoryStore.DeleteImage(image);
            _dispatcher.Post(() => _main.ShowToast(
                _l10n["screenshot.error.history"], null, null, TimeSpan.FromSeconds(5)));
        }
    }

    /// <summary>Recognizes text in the PNG and, if any was found, puts it on the clipboard and
    /// adds it to history.</summary>
    /// <param name="png">The final PNG crop whose text should be recognized</param>
    /// <param name="anchor">The screen point for feedback, or null to use the pointer</param>
    /// <param name="flashOnSuccess">Whether to show a success overlay after writing the text to the clipboard</param>
    /// <param name="cancellationToken">Cancellation for recognition and the clipboard write</param>
    /// <returns>The copied text, or null when no text was available or the clipboard write failed</returns>
    public async Task<string?> RecognizeAndSaveTextAsync(
        byte[] png, ScreenPoint? anchor = null, bool flashOnSuccess = true, CancellationToken cancellationToken = default) =>
        (await CaptureTextAsync(png, anchor, flashOnSuccess, cancellationToken).ConfigureAwait(false)).CopiedText;

    /// <summary>Reports whether recognition reached the clipboard so the editor can explain a missing receipt.</summary>
    public async Task<TextCaptureResult> CaptureTextAsync(
        byte[] png, ScreenPoint? anchor = null, bool flashOnSuccess = true, CancellationToken cancellationToken = default)
    {
        var result = await RecognizeAsync(png, anchor, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var text = GetText(result)?.Trim();
        if (text is null)
        {
            var message = result.Outcome is OcrOutcome.EngineUnavailable or OcrOutcome.Failed
                ? (string.IsNullOrWhiteSpace(result.Error) ? _l10n["ocr.error.failed"] : result.Error)
                : _l10n["ocr.error.noText"];
            _feedback.Flash(FeedbackKind.Failure, anchor, message);
            return new(null, ClipboardAttempted: false);
        }

        var copied = await PublishTextAsync(text, anchor, flashOnSuccess, cancellationToken).ConfigureAwait(false);
        return new(copied, ClipboardAttempted: true);
    }

    /// <summary>Keeps recognition private until the review explicitly confirms the text to publish.</summary>
    /// <param name="png">The same selected image used for recognition and the review preview</param>
    /// <param name="review">The presenter on the calling context. It awaits its copy attempts before closing.</param>
    /// <param name="anchor">The screen point for feedback, or null to use the pointer</param>
    /// <param name="cancellationToken">The lifetime of the capture and its review</param>
    /// <returns>The exact confirmed text if copied, or null if declined or unavailable</returns>
    public async Task<string?> ReviewAndSaveTextAsync(byte[] png,
        Func<OcrReviewDraft, Func<string, CancellationToken, Task<bool>>, CancellationToken, Task> review,
        ScreenPoint? anchor = null, CancellationToken cancellationToken = default)
    {
        var result = await RecognizeAsync(png, anchor, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (GetText(result) is not { } originalText)
        {
            var message = result.Outcome switch
            {
                OcrOutcome.EngineUnavailable => "shot.ocr.review.unavailable",
                OcrOutcome.Failed => "shot.ocr.review.failed",
                _ => "shot.ocr.review.empty"
            };
            _feedback.Flash(FeedbackKind.Failure, anchor, _l10n[message]);
            return null;
        }

        return await ReviewAsync(png, originalText, startsWithRegions: false, review, anchor, cancellationToken);
    }

    /// <summary>Opens a private review of selected regions without recognizing the entire screenshot first.</summary>
    /// <param name="png">The selected screenshot used for the preview and region crops</param>
    /// <param name="review">The presenter on the calling context. It awaits its copy attempts before closing.</param>
    /// <param name="anchor">The screen point for feedback, or null to use the pointer</param>
    /// <param name="cancellationToken">The lifetime of the capture and its review</param>
    /// <returns>The exact confirmed text if copied, or null if declined or unavailable</returns>
    public Task<string?> ReviewRegionsAsync(byte[] png,
        Func<OcrReviewDraft, Func<string, CancellationToken, Task<bool>>, CancellationToken, Task> review,
        ScreenPoint? anchor = null, CancellationToken cancellationToken = default) =>
        ReviewAsync(png, string.Empty, startsWithRegions: true, review, anchor, cancellationToken);

    /// <summary>Runs a review, settles its pending work, and archives only its confirmed clipboard receipt.</summary>
    private async Task<string?> ReviewAsync(byte[] png, string originalText, bool startsWithRegions,
        Func<OcrReviewDraft, Func<string, CancellationToken, Task<bool>>, CancellationToken, Task> review,
        ScreenPoint? anchor, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var presentation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var lifetime = presentation.Token;
        var draft = new OcrReviewDraft(png, originalText, startsWithRegions, _ocr, ConfirmReviewedTextAsync, lifetime);
        try
        {
            await review(draft, draft.TryCopyAsync, lifetime);
        }
        finally
        {
            var cleanup = draft.CloseAsync();
            try
            {
                presentation.Cancel();
            }
            finally
            {
                await cleanup.ConfigureAwait(false);
                // A confirmed clipboard receipt survives cancellation of the window or capture.
                if (draft.CopiedText is { } copiedText)
                {
                    _feedback.Flash(FeedbackKind.Success, anchor);
                    await SaveTextInHistoryAsync(copiedText, reviewed: true).ConfigureAwait(false);
                }
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        return draft.CopiedText;
    }

    /// <summary>Submits the exact reviewed text using the shared clipboard confirmation deadline.</summary>
    private Task<bool> ConfirmReviewedTextAsync(string text, CancellationToken token) =>
        CaptureClipboardWrite.ConfirmAsync(ct => _clipboard.SetTextAsync(text, ct), token, ClipboardClock);

    /// <summary>Copies and archives only the final text, honoring cancellation until the clipboard write starts.</summary>
    private async Task<string?> PublishTextAsync(string text, ScreenPoint? anchor, bool flashOnSuccess,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!await WriteClipboardAsync(token => _clipboard.SetTextAsync(text, token), anchor, cancellationToken)
            .ConfigureAwait(false))
        {
            return null;
        }
        if (flashOnSuccess)
        {
            _feedback.Flash(FeedbackKind.Success, anchor);
        }
        // A successful clipboard write has already committed. Archive that same value.
        await SaveTextInHistoryAsync(text).ConfigureAwait(false);
        return text;
    }

    /// <summary>
    /// Translates a clipboard write failure into feedback while allowing cancellation to reach the caller
    /// </summary>
    /// <param name="write">The deferred clipboard operation</param>
    /// <param name="anchor">The screen point for failure feedback, or null to use the pointer</param>
    /// <param name="cancellationToken">The lifetime of the capture requesting the write.</param>
    /// <returns>True when the write completes successfully</returns>
    private async Task<bool> WriteClipboardAsync(Func<CancellationToken, Task<long>> write, ScreenPoint? anchor,
        CancellationToken cancellationToken)
    {
        try
        {
            if (!await CaptureClipboardWrite.ConfirmAsync(write, cancellationToken, ClipboardClock).ConfigureAwait(false))
            {
                _feedback.Flash(FeedbackKind.Failure, anchor, _l10n["shot.copy.unconfirmed"]);
                return false;
            }
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            _feedback.Flash(FeedbackKind.Failure, anchor, _l10n["screenshot.error.clipboard"]);
            return false;
        }
    }

    /// <summary>
    /// Extracts the original text only from a successful recognition that contains non-whitespace characters
    /// </summary>
    /// <param name="result">The recognizer's outcome and possible text</param>
    /// <returns>The unchanged recognized text, or null if there is nothing to copy</returns>
    private static string? GetText(OcrResult result) =>
        result.Outcome == OcrOutcome.Success && !string.IsNullOrWhiteSpace(result.Text)
            ? result.Text
            : null;

    /// <summary>
    /// Waits for history initialization and adds a text capture with its normal deduplication hash
    /// </summary>
    /// <param name="text">The recognized text already published to the clipboard</param>
    /// <param name="reviewed">Whether the user confirmed the exact characters in the OCR editor</param>
    private async Task SaveTextInHistoryAsync(string text, bool reviewed = false)
    {
        try
        {
            await ArchiveConfirmedTextAsync(text, reviewed).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Publication is irreversible. A failed archive must never ask the editor to submit the text again.
            _feedback.Flash(FeedbackKind.Failure, caption: _l10n["screenshot.error.history"]);
        }
    }

    /// <summary>Archives the confirmed clipboard value through the appropriate history path.</summary>
    private async Task ArchiveConfirmedTextAsync(string text, bool reviewed)
    {
        await _main.HistoryLoaded.ConfigureAwait(false);
        var item = new ClipItem
        {
            Type = ClipItemType.Text,
            Text = text,
            Hash = HistoryStore.Sha256Text(text),
            SourceApp = "ClipboardPal"
        };
        await _dispatcher.InvokeAsync(() =>
        {
            if (reviewed)
            {
                _main.AddConfirmedText(item);
            }
            else
            {
                _main.AddCaptured(item);
            }
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// Runs file-based OCR for the PNG and converts unexpected failures to a localized result
    /// </summary>
    /// <param name="png">The screenshot crop to recognize</param>
    /// <param name="anchor">The screen point for recognition progress</param>
    /// <param name="cancellationToken">Cancellation that propagates to the overlay's caller</param>
    /// <returns>The backend result or a localized failure for an unexpected recognition error</returns>
    private async Task<OcrResult> RecognizeAsync(byte[] png, ScreenPoint? anchor, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var waiting = _feedback.ShowWhileWaiting(anchor, _l10n["screenshot.working.ocr"]);
        try
        {
            return await _ocr.RecognizePngAsync(png, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return OcrResult.Failed(_l10n["ocr.error.failed"]);
        }
    }
}
