using System.Text.Json;
using ClipboardPal.Platform.Ocr;
using Microsoft.ML.OnnxRuntime;
using RapidOcrNet;
using SkiaSharp;

internal static class ReuseWorker
{
    /// <summary>Processes generated images serially with one ONNX model set and releases it on stdin EOF.</summary>
    public static void Main()
    {
        var path = Console.ReadLine();
        if (path is null)
        {
            return;
        }

        // Match OnnxOcrEngine.RecognizeInWorker, with native session lifetime spanning requests.
        var modelDirectory = Path.Combine(AppContext.BaseDirectory, "OcrModels");
        var environmentOptions = new EnvironmentCreationOptions
        {
            logId = "ClipboardPal",
            logLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR
        };
        OrtEnv.CreateInstanceWithOptions(ref environmentOptions);
        using var sessionOptions = new SessionOptions
        {
            LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR,
            IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4)
        };
        using var ocr = new RapidOcr();
        ocr.InitModels(
            Path.Combine(modelDirectory, "det.onnx"),
            Path.Combine(modelDirectory, "cls.onnx"),
            Path.Combine(modelDirectory, "rec.onnx"),
            Path.Combine(modelDirectory, "keys.txt"),
            sessionOptions);

        do
        {
            Console.WriteLine(JsonSerializer.Serialize(Recognize(ocr, path)));
            path = Console.ReadLine();
        } while (path is not null);
    }

    /// <summary>Decodes a generated image and returns the same text and mean box confidence as the shipped worker.</summary>
    private static OcrEngineResult Recognize(RapidOcr ocr, string path)
    {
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
            ? (float?)blocks.Average(block => block.BoxScore)
            : null;
        return OcrEngineResult.Success(text, confidence);
    }
}
