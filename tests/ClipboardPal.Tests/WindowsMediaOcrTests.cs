using System.Runtime.Versioning;
using ClipboardPal.Platform.Ocr;
using SkiaSharp;

namespace ClipboardPal.Tests;

public sealed class WindowsMediaOcrTests
{
    /// <summary>
    /// Writes a temporary blank PNG and checks native WinRT decoding reaches recognition or the missing-language-pack result
    /// </summary>
    [WindowsOcrFact]
    [SupportedOSPlatform("windows")]
    public async Task BlankPngDecodesThroughTheWinRtAsyncBridge()
    {
        var imagePath = Path.Combine(Path.GetTempPath(), $"clipboardpal-ocr-test-{Guid.NewGuid():N}.png");
        try
        {
            using (var bitmap = new SKBitmap(128, 128, SKColorType.Rgba8888, SKAlphaType.Opaque))
            using (var file = File.Create(imagePath))
            {
                bitmap.Erase(SKColors.White);
                using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
                png.SaveTo(file);
            }

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            var result = await new WindowsMediaOcrEngine().RecognizeAsync(imagePath, timeout.Token);

            // Language lookup runs after decoding, so this also exercises AsTask on systems without an OCR pack.
            Assert.True(result == OcrEngineResult.NoText() || result == OcrEngineResult.Unavailable(OcrErrorKeys.NoLanguagePack),
                $"Unexpected Windows OCR outcome {result.Outcome}: {result.Error}");
        }
        finally
        {
            File.Delete(imagePath);
        }
    }

    private sealed class WindowsOcrFactAttribute : FactAttribute
    {
        /// <summary>
        /// Skips the native WinRT OCR fixture on systems older than Windows 10 and other platforms
        /// </summary>
        public WindowsOcrFactAttribute()
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(10))
            {
                Skip = "Requires Windows 10 or later and its WinRT OCR API.";
            }
        }
    }
}
