using ClipboardPal.Core.Abstractions;

namespace ClipboardPal.Core.Services;

/// <summary>Gives file-based engines a private, request-scoped copy of a selected region.</summary>
internal static class OcrImage
{
    /// <summary>
    /// Bridges in-memory screenshots to file-based OCR with best-effort cleanup after recognition
    /// </summary>
    /// <param name="ocr">The recognizer that accepts the temporary image path</param>
    /// <param name="png">The PNG bytes to make available to the backend for this request</param>
    /// <param name="cancellationToken">Cancellation for writing the temporary image and recognizing it</param>
    /// <returns>The backend's recognition result if the request completes without cancellation</returns>
    public static async Task<OcrResult> RecognizePngAsync(
        this IOcrService ocr, byte[] png, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var directory = Directory.CreateTempSubdirectory("clipboardpal-ocr-");
        var path = Path.Combine(directory.FullName, "region.png");
        try
        {
            await File.WriteAllBytesAsync(path, png, cancellationToken).ConfigureAwait(false);
            var result = await ocr.RecognizeAsync(path, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return result;
        }
        finally
        {
            try
            {
                File.Delete(path);
                directory.Delete();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Cleanup failure cannot change the recognition result.
            }
        }
    }
}
