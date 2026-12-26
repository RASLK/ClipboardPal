using ClipboardPal.Core.Models;
using SkiaSharp;

namespace ClipboardPal.Platform;

/// <summary>Exports a captured PNG without changing its pixel dimensions.</summary>
internal static class CaptureExport
{
    internal const int MaxWebPDimension = 16_383;
    internal const int MaxRecordingPixels = 16 * 1024 * 1024;

    /// <summary>Returns the conventional filename extension without the leading dot.</summary>
    internal static string Extension(ScreenshotFormat format) => format switch
    {
        ScreenshotFormat.Png => "png",
        ScreenshotFormat.Jpeg => "jpg",
        ScreenshotFormat.WebP => "webp",
        _ => throw new ArgumentOutOfRangeException(nameof(format))
    };

    /// <summary>
    /// Preserves the original PNG or encodes its pixels as JPEG or WebP.
    /// JPEG composites transparency over white. WebP quality 100 uses lossless compression.
    /// </summary>
    internal static byte[] Encode(byte[] png, ScreenshotFormat format, int quality)
    {
        ValidateQuality(quality);
        _ = Extension(format);
        using var codec = OpenPng(png);
        if (format == ScreenshotFormat.Png)
        {
            return png;
        }

        if (format == ScreenshotFormat.WebP &&
            (codec.Info.Width > MaxWebPDimension || codec.Info.Height > MaxWebPDimension))
        {
            throw new InvalidDataException("The capture exceeds the WebP dimension limit.");
        }

        using var pixels = DecodePng(codec, format == ScreenshotFormat.Jpeg ? SKAlphaType.Premul : SKAlphaType.Unpremul);
        using var encoded = format == ScreenshotFormat.Jpeg
            ? EncodeJpeg(pixels, quality)
            : EncodeWebP(pixels, quality);
        return encoded.ToArray();
    }

    /// <summary>Rejects quality values outside the range shared by the two encoders.</summary>
    internal static void ValidateQuality(int quality)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(quality);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(quality, 100);
    }

    /// <summary>Opens a PNG decoder over the original buffer so callers can inspect dimensions before allocating pixels.</summary>
    internal static SKCodec OpenPng(byte[] png)
    {
        ArgumentNullException.ThrowIfNull(png);
        var codec = SKCodec.Create(new MemoryStream(png, writable: false));
        if (codec is null || codec.EncodedFormat != SKEncodedImageFormat.Png)
        {
            codec?.Dispose();
            throw new InvalidDataException("The capture is not a readable PNG image.");
        }

        return codec;
    }

    /// <summary>Decodes the entire image to sRGB and rejects incomplete or failed pixel reads.</summary>
    internal static SKBitmap DecodePng(SKCodec codec, SKAlphaType alphaType)
    {
        using var colorSpace = SKColorSpace.CreateSrgb();
        var source = codec.Info;
        var info = new SKImageInfo(source.Width, source.Height, SKColorType.Rgba8888,
            source.AlphaType == SKAlphaType.Opaque ? SKAlphaType.Opaque : alphaType, colorSpace);
        var pixels = new SKBitmap(info);
        if (codec.GetPixels(info, pixels.GetPixels(), pixels.RowBytes, SKCodecOptions.Default) != SKCodecResult.Success)
        {
            pixels.Dispose();
            throw new InvalidDataException("The capture has invalid or incomplete PNG pixels.");
        }

        return pixels;
    }

    /// <summary>Produces a single WebP bitstream while retaining the source alpha channel.</summary>
    internal static SKData EncodeWebP(SKBitmap pixels, int quality) =>
        pixels.Encode(SKEncodedImageFormat.Webp, quality)
            ?? throw new InvalidDataException("The capture could not be encoded as WebP.");

    /// <summary>Encodes sharp screenshot colors with full chroma resolution and an opaque white matte.</summary>
    private static SKData EncodeJpeg(SKBitmap pixels, int quality)
    {
        var options = new SKJpegEncoderOptions(quality,
            SKJpegEncoderDownsample.Downsample444, SKJpegEncoderAlphaOption.Ignore);
        using var flattened = pixels.AlphaType == SKAlphaType.Opaque
            ? null
            : new SKBitmap(pixels.Info.WithAlphaType(SKAlphaType.Opaque));
        if (flattened is not null)
        {
            using var canvas = new SKCanvas(flattened);
            canvas.Clear(SKColors.White);
            canvas.DrawBitmap(pixels, 0, 0);
        }

        using var pixmap = (flattened ?? pixels).PeekPixels();
        return pixmap.Encode(options) ?? throw new InvalidDataException("The capture could not be encoded as JPEG.");
    }
}
