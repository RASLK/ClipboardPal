using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;

namespace ClipboardPal.Platform.Ocr;

/// <summary>
/// Text recognition through Apple's Vision framework, which ships with macOS 10.15+.
/// Reached via osascript's JavaScript bridge: that avoids hand-rolling Objective-C interop
/// while still using only what the OS already provides — nothing to install, nothing to download.
/// </summary>
[SupportedOSPlatform("macos")]
public sealed class AppleVisionOcrEngine : IOcrEngine
{
    public string Name => "Apple Vision";

    public bool IsSupported => OperatingSystem.IsMacOS();

    private const int TimeoutMs = 30_000;

    /// <summary>
    /// Reads the image path from the environment so no quoting or escaping of user paths is
    /// needed, joins the recognized lines top to bottom, and reports the average per-line
    /// confidence alongside the text as JSON. Language is auto-detected (macOS 13+) instead of
    /// a fixed list — a hardcoded set of languages meant text in any other script silently came
    /// back as "no text found" even though Vision could have read it.
    /// </summary>
    private const string Script = """
        ObjC.import('Vision');
        ObjC.import('Foundation');
        function run() {
          const path = $.NSProcessInfo.processInfo.environment.objectForKey('CLIPBOARDPAL_OCR_PATH').js;
          const url = $.NSURL.fileURLWithPath(path);
          const handler = $.VNImageRequestHandler.alloc.initWithURLOptions(url, $());
          const request = $.VNRecognizeTextRequest.alloc.init;
          request.recognitionLevel = 0;
          request.usesLanguageCorrection = true;
          if (request.respondsToSelector('setAutomaticallyDetectsLanguage:'))
            request.automaticallyDetectsLanguage = true;
          if (!handler.performRequestsError($([request]), $()))
            throw new Error('Vision could not process this image');
          const results = request.results;
          if (!results) return '';
          const lines = [];
          let total = 0;
          let count = 0;
          for (let i = 0; i < results.count; i++) {
            const candidates = results.objectAtIndex(i).topCandidates(1);
            if (candidates.count > 0) {
              const best = candidates.objectAtIndex(0);
              lines.push(ObjC.unwrap(best.string));
              total += best.confidence;
              count++;
            }
          }
          return JSON.stringify({ text: lines.join('\n'), confidence: count > 0 ? total / count : null });
        }
        """;

    /// <summary>Vision ships with macOS and needs no permission, so the only thing that can be
    /// missing is the scripting bridge this engine talks through.</summary>
    /// <param name="cancellationToken">Cancellation supplied by the caller; this file-presence check completes synchronously</param>
    public Task<string?> ProbeAsync(CancellationToken cancellationToken) =>
        Task.FromResult(File.Exists("/usr/bin/osascript") ? null : "osascript not found");

    /// <summary>
    /// Runs Vision in a bounded osascript child and maps its JSON or failure to an OCR outcome
    /// </summary>
    /// <param name="imagePath">The path passed to the child as an environment value</param>
    /// <param name="cancellationToken">Cancellation for the child process and its streams</param>
    /// <returns>Recognized text and confidence, no text, or an engine failure</returns>
    public async Task<OcrEngineResult> RecognizeAsync(string imagePath, CancellationToken cancellationToken)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "/usr/bin/osascript",
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8
            };
            psi.ArgumentList.Add("-l");
            psi.ArgumentList.Add("JavaScript");
            psi.ArgumentList.Add("-");
            psi.Environment["CLIPBOARDPAL_OCR_PATH"] = imagePath;

            var run = await OcrProcess.RunAsync(psi, Script, TimeSpan.FromMilliseconds(TimeoutMs), cancellationToken)
                .ConfigureAwait(false);
            if (run.TimedOut)
                return OcrEngineResult.Failed(OcrErrorKeys.Timeout);
            if (run.ExitCode != 0)
                return OcrEngineResult.Failed(OcrErrorKeys.Failed);

            var (text, confidence) = ParseOutput(run.StdOut);
            if (text.Length > 0)
                return OcrEngineResult.Success(text, confidence);

            return run.StdErr.Length == 0
                ? OcrEngineResult.NoText()
                : OcrEngineResult.Failed(OcrErrorKeys.Failed);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return OcrEngineResult.Failed(OcrText.Describe(ex));
        }
    }

    /// <summary>The script emits JSON ({"text","confidence"}) on a successful run, or an empty
    /// string when Vision found nothing at all — that empty case is not valid JSON, so it's
    /// handled before parsing rather than treated as a parse failure.</summary>
    /// <param name="raw">The trimmed output from the osascript worker</param>
    private static (string Text, float? Confidence) ParseOutput(string raw)
    {
        if (raw.Length == 0)
            return (string.Empty, null);

        using var doc = JsonDocument.Parse(raw);
        var text = doc.RootElement.GetProperty("text").GetString() ?? "";
        float? confidence = doc.RootElement.TryGetProperty("confidence", out var confEl) &&
                             confEl.ValueKind == JsonValueKind.Number
            ? (float)confEl.GetDouble()
            : null;
        return (text, confidence);
    }
}
