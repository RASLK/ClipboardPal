using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;

namespace ClipboardPal.Platform.Ocr;

/// <summary>
/// Windows' own OCR (Windows.Media.Ocr), present since Windows 10 — reached through PowerShell
/// so no WinRT projection package is needed. Recognizes the languages installed in the system.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsMediaOcrEngine : IOcrEngine
{
    /// <summary>
    /// Stable marker written to stderr when no OCR-capable language pack is installed.
    /// Must stay in sync with the embedded PowerShell script.
    /// </summary>
    internal const string NoLanguagePackMarker = "CLIPBOARDPAL_OCR:NO_LANGUAGE_PACK";

    public string Name => "Windows OCR";

    public bool IsSupported => OperatingSystem.IsWindows();

    private const int TimeoutMs = 30_000;

    private const string Script = """
        $ErrorActionPreference = 'Stop'
        [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false
        $OutputEncoding = [Console]::OutputEncoding
        Add-Type -AssemblyName System.Runtime.WindowsRuntime | Out-Null
        $null = [Windows.Media.Ocr.OcrEngine,Windows.Foundation,ContentType=WindowsRuntime]
        $null = [Windows.Media.Ocr.OcrResult,Windows.Foundation,ContentType=WindowsRuntime]
        $null = [Windows.Graphics.Imaging.BitmapDecoder,Windows.Foundation,ContentType=WindowsRuntime]
        $null = [Windows.Graphics.Imaging.SoftwareBitmap,Windows.Foundation,ContentType=WindowsRuntime]
        $null = [Windows.Storage.StorageFile,Windows.Foundation,ContentType=WindowsRuntime]
        $null = [Windows.Storage.FileAccessMode,Windows.Storage,ContentType=WindowsRuntime]
        $null = [Windows.Storage.Streams.IRandomAccessStream,Windows.Storage.Streams,ContentType=WindowsRuntime]
        # Select AsTask<TResult>(IAsyncOperation<TResult>) before supplying the concrete WinRT result type.
        $asTask = [System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object {
          $_.Name -eq 'AsTask' -and $_.IsGenericMethodDefinition -and $_.GetParameters().Length -eq 1 -and
            $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1'
        } | Select-Object -First 1
        if ($null -eq $asTask) { throw 'AsTask(IAsyncOperation<TResult>) not found' }
        Function Await($WinRtTask, [Type]$ResultType) {
          $netTask = $asTask.MakeGenericMethod($ResultType).Invoke($null, @($WinRtTask))
          $netTask.GetAwaiter().GetResult()
        }
        $path = $env:CLIPBOARDPAL_OCR_PATH
        if (-not $path -or -not (Test-Path -LiteralPath $path)) {
          [Console]::Error.WriteLine('CLIPBOARDPAL_OCR:FILE_NOT_FOUND')
          exit 3
        }
        $file = Await ([Windows.Storage.StorageFile]::GetFileFromPathAsync($path)) ([Windows.Storage.StorageFile])
        $stream = Await ($file.OpenAsync([Windows.Storage.FileAccessMode]::Read)) ([Windows.Storage.Streams.IRandomAccessStream])
        $decoder = Await ([Windows.Graphics.Imaging.BitmapDecoder]::CreateAsync($stream)) ([Windows.Graphics.Imaging.BitmapDecoder])
        $bitmap = Await ($decoder.GetSoftwareBitmapAsync()) ([Windows.Graphics.Imaging.SoftwareBitmap])
        # RecognizeAsync only accepts Gray8 / Bgra8 — PNG decoders often yield Rgba8.
        $bgra = [Windows.Graphics.Imaging.BitmapPixelFormat]::Bgra8
        $premul = [Windows.Graphics.Imaging.BitmapAlphaMode]::Premultiplied
        if ($bitmap.BitmapPixelFormat -ne $bgra -or $bitmap.BitmapAlphaMode -ne $premul) {
          $bitmap = [Windows.Graphics.Imaging.SoftwareBitmap]::Convert($bitmap, $bgra, $premul)
        }
        $engine = [Windows.Media.Ocr.OcrEngine]::TryCreateFromUserProfileLanguages()
        if ($null -eq $engine) {
          foreach ($lang in [Windows.Media.Ocr.OcrEngine]::AvailableRecognizerLanguages) {
            $engine = [Windows.Media.Ocr.OcrEngine]::TryCreateFromLanguage($lang)
            if ($null -ne $engine) { break }
          }
        }
        if ($null -eq $engine) {
          $language = [Windows.Globalization.Language,Windows.Globalization,ContentType=WindowsRuntime]::new('en-US')
          $engine = [Windows.Media.Ocr.OcrEngine]::TryCreateFromLanguage($language)
        }
        if ($null -eq $engine) {
          [Console]::Error.WriteLine('CLIPBOARDPAL_OCR:NO_LANGUAGE_PACK')
          exit 2
        }
        $result = Await ($engine.RecognizeAsync($bitmap)) ([Windows.Media.Ocr.OcrResult])
        [Console]::Out.Write([string]$result.Text)
        """;

    /// <summary>
    /// Same engine lookup as <see cref="Script"/>, minus the image work: answers "could this
    /// backend recognize anything at all on this machine" for the settings diagnostics.
    /// </summary>
    private const string ProbeScript = """
        $ErrorActionPreference = 'Stop'
        [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false
        Add-Type -AssemblyName System.Runtime.WindowsRuntime | Out-Null
        $null = [Windows.Media.Ocr.OcrEngine,Windows.Foundation,ContentType=WindowsRuntime]
        $engine = [Windows.Media.Ocr.OcrEngine]::TryCreateFromUserProfileLanguages()
        if ($null -eq $engine) {
          foreach ($lang in [Windows.Media.Ocr.OcrEngine]::AvailableRecognizerLanguages) {
            $engine = [Windows.Media.Ocr.OcrEngine]::TryCreateFromLanguage($lang)
            if ($null -ne $engine) { break }
          }
        }
        if ($null -eq $engine) {
          [Console]::Error.WriteLine('CLIPBOARDPAL_OCR:NO_LANGUAGE_PACK')
          exit 2
        }
        [Console]::Out.Write('CLIPBOARDPAL_OCR:READY')
        """;

    /// <summary>
    /// Runs the Windows OCR recognition setup off the caller's thread
    /// </summary>
    /// <param name="imagePath">The path to the image to decode through WinRT</param>
    /// <param name="cancellationToken">Cancellation for setup and worker execution</param>
    /// <returns>The Windows OCR outcome</returns>
    public Task<OcrEngineResult> RecognizeAsync(string imagePath, CancellationToken cancellationToken) =>
        Task.Run(() => RecognizeCoreAsync(imagePath, cancellationToken), cancellationToken);

    /// <summary>
    /// Runs the WinRT recognition script and distinguishes missing support, empty text, and attempt failures
    /// </summary>
    /// <param name="imagePath">The path passed to the recognition script</param>
    /// <param name="cancellationToken">Cancellation for the PowerShell child</param>
    /// <returns>The recognized text or the reason this engine did not return text</returns>
    private async Task<OcrEngineResult> RecognizeCoreAsync(string imagePath, CancellationToken cancellationToken)
    {
        try
        {
            var powershell = ResolveWindowsPowerShell();
            if (powershell is null)
                return OcrEngineResult.Unavailable("Windows PowerShell not found");

            var run = await RunScriptAsync(powershell, Script, imagePath, TimeoutMs, cancellationToken).ConfigureAwait(false);

            // No OCR language pack: this is "engine missing", not "image has no text".
            // Unavailable is what lets PlatformOcrService move on to another engine.
            if (run.ExitCode == 2 || run.StdErr.Contains(NoLanguagePackMarker, StringComparison.Ordinal))
                return OcrEngineResult.Unavailable(OcrErrorKeys.NoLanguagePack);

            if (run.ExitCode == 3 || run.StdErr.Contains("CLIPBOARDPAL_OCR:FILE_NOT_FOUND", StringComparison.Ordinal))
                return OcrEngineResult.Failed($"Image file not found: {imagePath}");

            if (run.TimedOut)
                return OcrEngineResult.Failed($"timed out after {TimeoutMs / 1000}s");

            if (run.StdOut.Length > 0)
                return OcrEngineResult.Success(run.StdOut);

            if (run.ExitCode != 0 || run.StdErr.Length > 0)
                return OcrEngineResult.Failed(OcrText.FirstLine(run.StdErr.Length > 0 ? run.StdErr : $"exit code {run.ExitCode}"));

            return OcrEngineResult.NoText();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return OcrEngineResult.Failed(OcrText.Describe(ex));
        }
    }

    /// <summary>
    /// Runs the PowerShell readiness probe off the caller's thread
    /// </summary>
    /// <param name="cancellationToken">Cancellation for setup and the probe child</param>
    /// <returns>Null when the backend reports readiness, otherwise its error</returns>
    public Task<string?> ProbeAsync(CancellationToken cancellationToken) =>
        Task.Run(() => ProbeCoreAsync(cancellationToken), cancellationToken);

    /// <summary>
    /// Checks whether Windows OCR can construct an engine within the shorter settings budget
    /// </summary>
    /// <param name="cancellationToken">Cancellation for the readiness script</param>
    /// <returns>Null on a readiness marker, otherwise the unavailability or failure reason</returns>
    private async Task<string?> ProbeCoreAsync(CancellationToken cancellationToken)
    {
        try
        {
            var powershell = ResolveWindowsPowerShell();
            if (powershell is null)
                return "Windows PowerShell not found";

            // Short budget: this runs while a settings pane waits on it, and a healthy engine
            // answers in well under a second once PowerShell itself has started.
            var run = await RunScriptAsync(powershell, ProbeScript, imagePath: null, timeoutMs: 15_000, cancellationToken)
                .ConfigureAwait(false);

            if (run.ExitCode == 2 || run.StdErr.Contains(NoLanguagePackMarker, StringComparison.Ordinal))
                return OcrErrorKeys.NoLanguagePack;
            if (run.TimedOut)
                return "timed out";
            if (run.StdOut.Contains("CLIPBOARDPAL_OCR:READY", StringComparison.Ordinal))
                return null;

            return run.StdErr.Length > 0
                ? OcrText.FirstLine(run.StdErr)
                : $"exit code {run.ExitCode}";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return OcrText.Describe(ex);
        }
    }

    /// <summary>
    /// Runs a script as a real .ps1 file rather than piping it into <c>-Command -</c>. The pipe
    /// form makes PowerShell parse the text as interactive input, where a multi-line function or a
    /// comment can end the block early and leave the rest of the script unexecuted — a failure
    /// that produces no error, just empty output, and is the shape of "nothing was ever
    /// recognized on Windows".
    /// </summary>
    /// <param name="powershell">The Windows PowerShell executable</param>
    /// <param name="script">The embedded script text</param>
    /// <param name="imagePath">The input image path, or null for a readiness check</param>
    /// <param name="timeoutMs">The child process budget in milliseconds</param>
    /// <param name="cancellationToken">Cancellation for the child process and its streams</param>
    private static async Task<OcrProcessResult> RunScriptAsync(
        string powershell, string script, string? imagePath, int timeoutMs, CancellationToken cancellationToken)
    {
        var scriptPath = Path.Combine(
            Path.GetTempPath(), $"clipboardpal-ocr-{Guid.NewGuid():N}.ps1");

        try
        {
            // BOM: Windows PowerShell 5.1 reads a BOM-less file as ANSI, which mangles any
            // non-ASCII content and can break parsing outright.
            File.WriteAllText(scriptPath, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

            var psi = new ProcessStartInfo
            {
                FileName = powershell,
                Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{scriptPath}\"",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            if (imagePath is not null)
                psi.Environment["CLIPBOARDPAL_OCR_PATH"] = imagePath;

            return await OcrProcess.RunAsync(psi, input: null, TimeSpan.FromMilliseconds(timeoutMs), cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            try { File.Delete(scriptPath); } catch { /* ignore */ }
        }
    }

    /// <summary>
    /// Prefer the Windows PowerShell 5.1 host under System32 — it has the WinRT bridge
    /// (System.Runtime.WindowsRuntime) that pwsh / PowerShell 7 does not.
    /// </summary>
    private static string? ResolveWindowsPowerShell()
    {
        var system = Environment.GetFolderPath(Environment.SpecialFolder.System);
        var candidate = Path.Combine(system, "WindowsPowerShell", "v1.0", "powershell.exe");
        if (File.Exists(candidate))
            return candidate;

        // Fall back to PATH only if the usual install is missing.
        return "powershell.exe";
    }
}
