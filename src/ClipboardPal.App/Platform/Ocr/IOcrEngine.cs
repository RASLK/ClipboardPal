using System.Reflection;

namespace ClipboardPal.Platform.Ocr;

/// <summary>How one backend's attempt ended, before the service decides what to do next.</summary>
public enum OcrEngineOutcome
{
    Success,
    /// <summary>Ran fine but found no readable text. Another model may still recognize it.</summary>
    NoText,
    /// <summary>Not usable on this machine — move on to the next engine.</summary>
    Unavailable,
    Failed
}

/// <summary>
/// Carries one backend outcome before the service decides whether to try another engine
/// </summary>
/// <param name="Outcome">The backend outcome category</param>
/// <param name="Text">The recognized text on success</param>
/// <param name="Error">The error token or message when recognition is unavailable or fails</param>
/// <param name="Confidence">0-1 average confidence when the engine exposes one; null when it
/// doesn't (not every engine reports a usable score).</param>
public sealed record OcrEngineResult(OcrEngineOutcome Outcome, string? Text, string? Error, float? Confidence = null)
{
    /// <summary>
    /// Carries readable text and any score reported by the backend
    /// </summary>
    /// <param name="text">The recognized text</param>
    /// <param name="confidence">The optional average confidence</param>
    /// <returns>A successful engine outcome</returns>
    public static OcrEngineResult Success(string text, float? confidence = null) =>
        new(OcrEngineOutcome.Success, text, null, confidence);
    /// <summary>
    /// Reports that the engine ran without finding text so the service can still try a fallback
    /// </summary>
    /// <returns>An empty recognition outcome</returns>
    public static OcrEngineResult NoText() => new(OcrEngineOutcome.NoText, null, null);
    /// <summary>
    /// Reports that the backend cannot run on the current system
    /// </summary>
    /// <param name="error">The reason or localization token</param>
    /// <returns>An unavailable-engine outcome</returns>
    public static OcrEngineResult Unavailable(string error) => new(OcrEngineOutcome.Unavailable, null, error);
    /// <summary>
    /// Reports that the current recognition attempt could not complete
    /// </summary>
    /// <param name="error">The error description or localization token</param>
    /// <returns>A failed engine outcome</returns>
    public static OcrEngineResult Failed(string error) => new(OcrEngineOutcome.Failed, null, error);
}

/// <summary>
/// One way of reading text off an image. Every engine either ships with the OS or inside this
/// application — none of them may ask the user to install or download anything.
/// </summary>
public interface IOcrEngine
{
    string Name { get; }

    /// <summary>Whether this engine can run on the current OS at all.</summary>
    bool IsSupported { get; }

    /// <summary>
    /// Attempts to read text from an image with this backend
    /// </summary>
    /// <param name="imagePath">The path to the input image</param>
    /// <param name="cancellationToken">Cancellation for the recognition attempt</param>
    /// <returns>An engine-specific result including text or the reason it could not be read</returns>
    Task<OcrEngineResult> RecognizeAsync(string imagePath, CancellationToken cancellationToken);

    /// <summary>Null when the engine is ready; otherwise why it is not. Must not recognize
    /// anything — this is the check the settings diagnostics runs.</summary>
    /// <param name="cancellationToken">Cancellation for the readiness probe</param>
    Task<string?> ProbeAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Stable error tokens that may travel from an engine up to the UI. When a token matches a
/// localization key, the service layer can swap it for a user-facing sentence.
/// </summary>
public static class OcrErrorKeys
{
    public const string NoLanguagePack = "ocr.error.noLanguagePack";
    public const string ModelsMissing = "ocr.error.modelsMissing";
    public const string Failed = "ocr.error.failed";
    public const string Timeout = "ocr.error.timeout";
    public const string Unavailable = "ocr.error.unavailable";
}

internal static class OcrText
{
    /// <summary>
    /// Caps diagnostic output to one short line before it reaches the UI
    /// </summary>
    /// <param name="text">The captured engine output</param>
    /// <returns>The first nonempty line, shortened if needed</returns>
    public static string FirstLine(string text)
    {
        var line = text.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? text;
        return line.Length <= 200 ? line : line[..200] + "…";
    }

    /// <summary>Unwraps to the exception that actually says something.</summary>
    /// <param name="ex">The exception to unwrap and describe</param>
    public static string Describe(Exception ex) =>
        ex is AggregateException or TargetInvocationException && ex.InnerException is { } inner
            ? Describe(inner)
            : $"{ex.GetType().Name}: {ex.Message}";
}
