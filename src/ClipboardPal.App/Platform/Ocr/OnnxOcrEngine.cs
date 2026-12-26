using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.ML.OnnxRuntime;
using RapidOcrNet;
using SkiaSharp;

namespace ClipboardPal.Platform.Ocr;

/// <summary>
/// PP-OCRv5 running on ONNX Runtime — the engine that makes OCR work everywhere, including
/// Linux, where the OS offers nothing. Models ship as loose files next to the executable (see
/// ClipboardPal.App.csproj) and are read straight from there — no embedding, no AppData copy.
/// The recognition model covers Cyrillic and Latin alphabets with one set of weights.
/// </summary>
public sealed class OnnxOcrEngine : IOcrEngine
{
    private const string ModelFolder = "OcrModels";
    private static readonly string[] ModelFiles = ["det.onnx", "cls.onnx", "rec.onnx", "keys.txt"];

    internal const string WorkerArgument = "--onnx-worker";

    public string Name => "PP-OCRv5 (built-in)";

    public bool IsSupported => SupportsRuntime(OperatingSystem.IsMacOS(), RuntimeInformation.ProcessArchitecture,
        OperatingSystem.IsMacOSVersionAtLeast(14));

    // The Mach-O load commands in Microsoft.ML.OnnxRuntime 1.27.0 require macOS 14.
    // Keep Vision available independently on Intel and older Apple Silicon machines.
    /// <summary>
    /// Checks whether the bundled native ONNX runtime supports the given process platform
    /// </summary>
    /// <param name="macOS">Whether the process runs on macOS</param>
    /// <param name="architecture">The architecture of the running process</param>
    /// <param name="macOS14OrLater">Whether the native library meets its minimum macOS deployment target</param>
    /// <returns>Whether a bundled engine is available for this process</returns>
    internal static bool SupportsRuntime(bool macOS, Architecture architecture, bool macOS14OrLater) =>
        macOS ? macOS14OrLater && architecture == Architecture.Arm64
            : architecture is Architecture.Arm64 or Architecture.X64;

    /// <summary>
    /// "Next to the binary" is not one place: a single-file publish runs from an extraction
    /// directory, a macOS .app keeps payload in Contents/Resources, and a plain build has it in
    /// the output folder. Shipped builds used to look in exactly one of those and silently report
    /// the engine as unavailable when the models were somewhere else — which is how Windows ended
    /// up with no working engine at all.
    /// </summary>
    /// <returns>Candidate model roots in lookup order, including application bundle resources</returns>
    private static IEnumerable<string> CandidateDirectories()
    {
        yield return Path.Combine(AppContext.BaseDirectory, ModelFolder);

        if (Path.GetDirectoryName(Environment.ProcessPath) is { Length: > 0 } exeDir)
        {
            yield return Path.Combine(exeDir, ModelFolder);

            // macOS bundle layout: Contents/MacOS/ClipboardPal → Contents/Resources/OcrModels
            if (Path.GetDirectoryName(exeDir) is { Length: > 0 } contents)
            {
                yield return Path.Combine(contents, "Resources", ModelFolder);
            }
        }
    }

    /// <summary>
    /// Finds the first candidate directory containing every required model file
    /// </summary>
    /// <returns>The directory with the complete model set, or null if none exists</returns>
    private static string? FindModelDirectory() =>
        CandidateDirectories().FirstOrDefault(static dir =>
            ModelFiles.All(file => File.Exists(Path.Combine(dir, file))));

    /// <summary>
    /// Passes an absolute image path to an isolated recognition worker
    /// </summary>
    /// <param name="imagePath">The image path supplied by the caller</param>
    /// <param name="cancellationToken">Cancellation for starting and waiting on the worker</param>
    /// <returns>The result reported by the worker</returns>
    public Task<OcrEngineResult> RecognizeAsync(string imagePath, CancellationToken cancellationToken) =>
        RunWorkerAsync(Path.GetFullPath(imagePath), cancellationToken);

    /// <summary>
    /// Checks whether the child can initialize its models using the empty-path probe request
    /// </summary>
    /// <param name="cancellationToken">Cancellation for the readiness check</param>
    /// <returns>Null when models load, otherwise the worker's error</returns>
    public async Task<string?> ProbeAsync(CancellationToken cancellationToken)
    {
        var result = await RunWorkerAsync(string.Empty, cancellationToken).ConfigureAwait(false);
        return result.Outcome == OcrEngineOutcome.NoText ? null : result.Error ?? OcrErrorKeys.Failed;
    }

    // RapidOcr.Detect and model loading have no cancellation primitive. A short-lived child
    // owns the native sessions, so a wedged inference can be stopped without losing the tray.
    /// <summary>
    /// Runs the app's one-shot ONNX child with a deadline and decodes its result from stdout
    /// </summary>
    /// <param name="path">The absolute image path or an empty readiness probe</param>
    /// <param name="token">Cancellation for the child and its pipes</param>
    /// <returns>The child result or a worker failure</returns>
    private static async Task<OcrEngineResult> RunWorkerAsync(string path, CancellationToken token)
    {
        try
        {
            var executable = Environment.ProcessPath ?? throw new InvalidOperationException("Missing app host.");
            var start = new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(false),
                StandardOutputEncoding = Encoding.UTF8
            };
            // dotnet ClipboardPal.dll and other managed hosts need the assembly argument.
            // A published single-file app always relaunches its own executable.
            if (Assembly.GetEntryAssembly() != typeof(Program).Assembly)
            {
                start.FileName = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "ClipboardPal.exe" : "ClipboardPal");
            }
            else if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            {
                start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "ClipboardPal.dll"));
            }
            start.ArgumentList.Add(WorkerArgument);

            var run = await OcrProcess.RunAsync(
                startInfo: start,
                input: path,
                timeout: TimeSpan.FromSeconds(30),
                cancellationToken: token).ConfigureAwait(false);
            if (run.TimedOut)
            {
                return OcrEngineResult.Failed(OcrErrorKeys.Timeout);
            }
            if (run.ExitCode != 0)
            {
                return OcrEngineResult.Failed(OcrErrorKeys.Failed);
            }
            return JsonSerializer.Deserialize(run.StdOut, OcrWorkerJson.Default.OcrEngineResult)
                ?? OcrEngineResult.Failed(OcrErrorKeys.Failed);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return OcrEngineResult.Failed(OcrText.Describe(ex));
        }
    }

    /// <summary>
    /// Handles worker-mode stdin and writes one serialized recognition result to stdout
    /// </summary>
    internal static void RunWorker()
    {
        using var input = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
        var path = input.ReadToEnd();
        OcrEngineResult result;
        try
        {
            result = RecognizeInWorker(path);
        }
        catch (Exception ex)
        {
            result = OcrEngineResult.Failed(OcrText.Describe(ex));
        }
        using var output = Console.OpenStandardOutput();
        JsonSerializer.Serialize(output, result, OcrWorkerJson.Default.OcrEngineResult);
    }

    /// <summary>
    /// Loads the shipped PP-OCRv5 models for one probe or one image, then releases the native sessions
    /// </summary>
    /// <param name="path">The input path, or empty for a model-load probe</param>
    /// <returns>The recognition or probe outcome</returns>
    private static OcrEngineResult RecognizeInWorker(string path)
    {
        if (FindModelDirectory() is not { } modelDir)
        {
            return OcrEngineResult.Unavailable(OcrErrorKeys.ModelsMissing);
        }

        QuietenOnnxLogging();
        using var options = new SessionOptions
        {
            LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR,
            IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4)
        };
        using var ocr = new RapidOcr();
        ocr.InitModels(
            detPath: Path.Combine(modelDir, "det.onnx"),
            clsPath: Path.Combine(modelDir, "cls.onnx"),
            recPath: Path.Combine(modelDir, "rec.onnx"),
            keysPath: Path.Combine(modelDir, "keys.txt"),
            op: options);
        if (path.Length == 0)
        {
            return OcrEngineResult.NoText(); // Readiness probe only.
        }

        using var raw = SKBitmap.Decode(path);
        if (raw is null)
        {
            return OcrEngineResult.Failed("could not decode the image");
        }
        using var converted = raw.ColorType == SKColorType.Bgra8888 ? null : raw.Copy(SKColorType.Bgra8888);
        var detected = ocr.Detect(converted ?? raw, RapidOcrOptions.Default);
        var text = (detected.StrRes ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            return OcrEngineResult.NoText();
        }

        var confidence = detected.TextBlocks is { Length: > 0 } blocks
            ? (float?)blocks.Average(b => b.BoxScore)
            : null;
        return OcrEngineResult.Success(text, confidence);
    }

    /// <summary>
    /// ONNX Runtime otherwise prints a screenful of "unused initializer" warnings for these
    /// converted models on every load. The environment carries the level, so it has to be created
    /// before the first session — after that the call is a no-op.
    /// </summary>
    private static void QuietenOnnxLogging()
    {
        try
        {
            var options = new EnvironmentCreationOptions
            {
                logId = "ClipboardPal",
                logLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR
            };
            OrtEnv.CreateInstanceWithOptions(ref options);
        }
        catch
        {
            // Already created elsewhere — the session options below still apply.
        }
    }
}

[JsonSerializable(typeof(OcrEngineResult))]
internal partial class OcrWorkerJson : JsonSerializerContext;
