using ClipboardPal.Core.Models;

namespace ClipboardPal.Core.Abstractions;

public interface ISoundService
{
    /// <summary>
    /// Plays the selected audible cue for a clipboard action
    /// </summary>
    /// <param name="kind">The configured copy feedback tone</param>
    void PlayCopySound(CopySoundKind kind);
}

public interface ITrayFeedbackService
{
    /// <summary>
    /// Applies the user's visibility preference to the tray icon
    /// </summary>
    /// <param name="visible">Whether the app should show its tray icon</param>
    void SetVisible(bool visible);
    /// <summary>
    /// Signals a successful copy with a temporary animation on the tray icon
    /// </summary>
    void AnimateCopy();
}

/// <summary>Latest-release info from the distribution channel (GitHub Releases).</summary>
/// <param name="Current">The running app version</param>
/// <param name="Latest">The latest version reported by the release channel</param>
/// <param name="TagName">The tag identifying that release</param>
/// <param name="ReleaseUrl">The human-readable release page</param>
/// <param name="AssetName">The package filename, if a matching package was found</param>
/// <param name="AssetUrl">The package download URL, if a matching package was found</param>
public sealed record UpdateCheck(
    Version Current,
    Version Latest,
    string TagName,
    string ReleaseUrl,
    string? AssetName,
    string? AssetUrl)
{
    public bool UpdateAvailable => Latest > Current;

    /// <summary>False when there is no package for how the app is currently run (e.g. dotnet run).</summary>
    public bool CanAutoInstall => AssetUrl is not null;
}

public interface IUpdateService
{
    /// <summary>
    /// Checks the release channel for the current version's upgrade path and a compatible package
    /// </summary>
    /// <param name="cancellationToken">Cancellation for the release check</param>
    /// <returns>The installed and latest release versions with a package when one is available</returns>
    Task<UpdateCheck> CheckAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Downloads the release package and hands off to the platform installer; the app then quits
    /// itself and comes back already updated. Progress is percent of the download.
    /// </summary>
    /// <param name="update">The release check containing the compatible package to download</param>
    /// <param name="progress">Optional receiver for the download percentage</param>
    /// <param name="cancellationToken">Cancellation for the update download and preparation</param>
    Task InstallAsync(UpdateCheck update, IProgress<int>? progress = null, CancellationToken cancellationToken = default);

    /// <summary>Fallback for builds without a package: show the releases page in the browser.</summary>
    /// <param name="update">The release whose web page should open</param>
    void OpenReleasePage(UpdateCheck update);
}

/// <summary>How a recognition attempt ended. "No text" and "engine missing" look the same to the
/// user unless they are told apart, which is the whole point of reporting an outcome.</summary>
public enum OcrOutcome
{
    Success,
    NoText,
    EngineUnavailable,
    Failed
}

/// <summary>
/// A recognition result that lets the caller distinguish an empty image from a backend failure
/// </summary>
/// <param name="Outcome">The state of the recognition attempt</param>
/// <param name="Text">Recognized text for a successful attempt</param>
/// <param name="Engine">Which backend produced the answer, for the settings diagnostics.</param>
/// <param name="Error">Why it failed, in plain text; null unless the outcome is a failure.</param>
/// <param name="Confidence">0-1 average confidence when the engine reports one; null otherwise.</param>
public sealed record OcrResult(OcrOutcome Outcome, string? Text, string? Engine, string? Error, float? Confidence = null)
{
    /// <summary>
    /// Records a backend's recognized text together with the information used by the OCR badge
    /// </summary>
    /// <param name="text">The text reported by the recognizer</param>
    /// <param name="engine">The backend that recognized the image</param>
    /// <param name="confidence">Average confidence from zero to one when reported by the backend</param>
    /// <returns>A successful result with no error</returns>
    public static OcrResult Success(string text, string engine, float? confidence = null) =>
        new(OcrOutcome.Success, text, engine, null, confidence);

    /// <summary>
    /// Records that a backend processed the image and found no text
    /// </summary>
    /// <param name="engine">The backend that processed the image</param>
    /// <returns>An empty recognition result with the backend name and no error</returns>
    public static OcrResult NoText(string engine) =>
        new(OcrOutcome.NoText, null, engine, null);

    /// <summary>
    /// Records that recognition could not start because no usable backend was available
    /// </summary>
    /// <param name="error">The reason the backend was unavailable</param>
    /// <returns>An unavailable result with no recognized text or engine</returns>
    public static OcrResult Unavailable(string error) =>
        new(OcrOutcome.EngineUnavailable, null, null, error);

    /// <summary>
    /// Records an execution failure for the caller to distinguish from an empty recognition
    /// </summary>
    /// <param name="error">The reason recognition failed</param>
    /// <returns>A failed result with no recognized text or engine</returns>
    public static OcrResult Failed(string error) =>
        new(OcrOutcome.Failed, null, null, error);
}

/// <summary>
/// A recognition backend's readiness as shown in settings
/// </summary>
/// <param name="Name">The backend name shown in diagnostics</param>
/// <param name="Ready">False when this backend cannot run here — <paramref name="Detail"/> says why.</param>
/// <param name="Detail">Optional explanation of the backend's readiness</param>
public sealed record OcrEngineStatus(string Name, bool Ready, string? Detail);

public interface IOcrService
{
    /// <summary>
    /// Runs recognition for an explicit request against an image file
    /// </summary>
    /// <param name="imagePath">Path to the image to read</param>
    /// <param name="cancellationToken">Cancellation for the recognition attempt</param>
    /// <returns>Recognized text and its engine, or the outcome that prevented recognition</returns>
    Task<OcrResult> RecognizeAsync(string imagePath, CancellationToken cancellationToken = default);

    /// <summary>Background indexing may queue behind other pictures without blocking an explicit crop.</summary>
    /// <param name="imagePath">Path to the image whose text should enter the search index</param>
    /// <param name="cancellationToken">Cancellation for the indexing request</param>
    /// <returns>The recognition outcome for the indexed image</returns>
    Task<OcrResult> RecognizeForIndexAsync(string imagePath, CancellationToken cancellationToken = default) =>
        RecognizeAsync(imagePath, cancellationToken);

    /// <summary>
    /// Reports which backends are usable, without recognizing anything. Exists because a silent
    /// "nothing was recognized" is indistinguishable from "no engine could start" — which is
    /// exactly what a missing model directory looked like in shipped builds.
    /// </summary>
    /// <param name="cancellationToken">Cancellation for the backend checks</param>
    /// <returns>The configured backends' readiness and diagnostic details</returns>
    Task<IReadOnlyList<OcrEngineStatus>> ProbeAsync(CancellationToken cancellationToken = default);
}

/// <summary>Which way an action ended, for the on-screen flash.</summary>
public enum FeedbackKind
{
    Success,
    Failure,
    Pending
}

/// <summary>A point in screen pixels. Core has no Avalonia reference, hence the local type.</summary>
/// <param name="X">The horizontal coordinate in desktop pixels</param>
/// <param name="Y">The vertical coordinate in desktop pixels</param>
public readonly record struct ScreenPoint(int X, int Y);

/// <summary>
/// A brief animated check / cross drawn on top of everything, near where the user just acted.
/// This is how a background result reports itself: OS notifications are intrusive, and a toast
/// inside a panel that is already closing is a result nobody sees.
/// </summary>
public interface IFeedbackOverlay
{
    /// <summary>
    /// Shows a short-lived result near the user's action even when the main panel is closed
    /// </summary>
    /// <param name="kind">The state represented by the glyph</param>
    /// <param name="anchor">Where to draw it; null falls back to the pointer's current position.</param>
    /// <param name="caption">Short line under the glyph. Success usually needs none — the glyph
    /// says it — while a failure has to say what went wrong.</param>
    void Flash(FeedbackKind kind, ScreenPoint? anchor = null, string? caption = null);

    /// <summary>Shows a pending result if the operation takes long enough to need feedback.</summary>
    /// <param name="anchor">Screen position for the overlay, or null to use the pointer</param>
    /// <param name="caption">Pending status text for the current operation</param>
    /// <returns>A handle that cancels or closes the pending overlay when disposed</returns>
    IDisposable ShowWhileWaiting(ScreenPoint? anchor, string caption);

    /// <summary>Hides previous feedback and prevents it from appearing in a new screen capture.</summary>
    /// <returns>A handle that permits feedback again after the capture releases its suspension</returns>
    IDisposable SuspendForCapture();
}

public interface ILinkPreviewService
{
    /// <summary>
    /// Fetches display metadata for a link saved with a clipboard entry
    /// </summary>
    /// <param name="url">The absolute HTTP or HTTPS address to inspect</param>
    /// <param name="cancellationToken">Cancellation for fetching the page metadata</param>
    /// <returns>Best-effort page metadata, or null when no preview can be returned</returns>
    Task<LinkPreview?> FetchAsync(string url, CancellationToken cancellationToken = default);
}

/// <summary>
/// The metadata a clipboard card can display for a detected link
/// </summary>
/// <param name="Url">The address associated with the card</param>
/// <param name="Title">The optional page title or host fallback</param>
/// <param name="Description">The optional description extracted from page metadata</param>
public sealed record LinkPreview(string Url, string? Title, string? Description);

public interface IHotEdgeService : IAsyncDisposable
{
    event Action? EdgeTriggered;
}

public interface ILocalizationService
{
    string this[string key] { get; }
    /// <summary>
    /// Changes the language used for subsequent lookups and allows existing views to refresh
    /// </summary>
    /// <param name="language">The language preference to activate</param>
    void SetLanguage(UiLanguage language);
    event Action? LanguageChanged;
}

/// <summary>A screen capture and its dimensions in native pixels.</summary>
/// <param name="Png">The captured PNG bytes</param>
/// <param name="PixelWidth">The unscaled width of the PNG</param>
/// <param name="PixelHeight">The unscaled height of the PNG</param>
public sealed record ScreenCaptureResult(byte[] Png, int PixelWidth, int PixelHeight)
{
    /// <summary>Location of the captured bitmap on the desktop, when the backend provides it.</summary>
    public ScreenPoint? DesktopOrigin { get; init; }
}

public interface IScreenCaptureService
{
    /// <summary>
    /// Captures a full image from the platform backend, which may cover one display or the desktop
    /// </summary>
    /// <param name="cancellationToken">Cancellation for the screen capture</param>
    /// <returns>The captured PNG and native pixel size, or null if capture is unavailable</returns>
    Task<ScreenCaptureResult?> CaptureScreenAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Requests a rectangle in global desktop coordinates measured from the combined desktop origin
    /// and returns the full backend image for caller-side cropping when direct region capture is unavailable
    /// </summary>
    /// <param name="x">The left edge in global desktop points</param>
    /// <param name="y">The top edge in global desktop points</param>
    /// <param name="width">The selection width in desktop points</param>
    /// <param name="height">The selection height in desktop points</param>
    /// <param name="cancellationToken">Cancellation for the region capture</param>
    /// <returns>The captured PNG and native pixel size, or null if capture is unavailable</returns>
    Task<ScreenCaptureResult?> CaptureRegionAsync(double x, double y, double width, double height, CancellationToken cancellationToken = default);
}
