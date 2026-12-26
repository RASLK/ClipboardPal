using Avalonia.Media.Imaging;
using SkiaSharp;

namespace ClipboardPal.Platform;

/// <summary>Indicates which commands fit the native memory limits for an already captured region.</summary>
internal enum BurstFrameSupport { All, NoMp4, StillOnly, SliderOnly }

/// <summary>Creates bounded display bitmaps from the editor's existing cropped burst frames.</summary>
internal static class BurstPreview
{
    // Allow full 5K captures while bounding the native buffers used by composition and scaling.
    private const int MaxSourcePixels = 24 * 1024 * 1024;
    private const int MaxSourceSide = 8_192;

    /// <summary>Composites any marks before scaling and transfers ownership of the preview to the caller.</summary>
    /// <param name="png">Original PNG bytes of the captured region</param>
    /// <param name="marks">Optional editor marks recorded in viewport coordinates</param>
    /// <param name="area">Capture geometry including the original pixel grid</param>
    /// <param name="longestSide">Maximum preview dimension in pixels</param>
    /// <param name="token">Cancels work when the session closes</param>
    /// <returns>A display bitmap owned by the caller</returns>
    internal static Bitmap Create(byte[] png, SKPicture? marks, CaptureArea area, int longestSide, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(longestSide);
        token.ThrowIfCancellationRequested();
        if (GetSupport(png) == BurstFrameSupport.SliderOnly)
        {
            throw new InvalidDataException("The burst frame exceeds the preview pixel bounds.");
        }
        token.ThrowIfCancellationRequested();

        if (marks is not null)
        {
            // Use the very same crop geometry as still export, without sampling unredacted pixels during scaling.
            png = area.RenderBurstFrame(png, marks);
        }

        using var input = new MemoryStream(png, writable: false);
        var bitmap = ImagePreview.Decode(input, longestSide, token)
            ?? throw new InvalidDataException("Invalid burst frame PNG.");
        if (token.IsCancellationRequested)
        {
            bitmap.Dispose();
            token.ThrowIfCancellationRequested();
        }
        return bitmap;
    }

    /// <summary>Checks PNG metadata before either native pixel decode can allocate a source-sized buffer.</summary>
    /// <param name="png">Original PNG bytes of the captured region</param>
    /// <returns>The supported operations for the decoded image size</returns>
    internal static BurstFrameSupport GetSupport(byte[] png)
    {
        using var codec = CaptureExport.OpenPng(png);
        var info = codec.Info;
        if (info.Width is <= 0 or > MaxSourceSide || info.Height is <= 0 or > MaxSourceSide ||
            (long)info.Width * info.Height > MaxSourcePixels)
        {
            return BurstFrameSupport.SliderOnly;
        }
        if ((long)info.Width * info.Height > CaptureExport.MaxRecordingPixels)
        {
            return BurstFrameSupport.StillOnly;
        }
        return Mp4Encoder.FitsFrame(info.Size) ? BurstFrameSupport.All : BurstFrameSupport.NoMp4;
    }
}
