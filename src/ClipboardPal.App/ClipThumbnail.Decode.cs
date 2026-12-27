using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace ClipboardPal;

internal static partial class ImagePreview
{
    // Two ordinary card decodes can overlap. A bulky PNG's full-resolution raster costs more
    // than half the 32 MiB retained cache, so allow only one such raster in flight.
    private const int LargePngPixels = 16 * 1024 * 1024 / 4;
    private static readonly SemaphoreSlim LargePngDecoder = new(1, 1);
    private static readonly SKSamplingOptions ThumbnailSampling = new(SKCubicResampler.Mitchell);

    /// <summary>Decodes a card thumbnail and stops a superseded large PNG at the next encoded read.</summary>
    internal static Bitmap? DecodeThumbnail(Stream stream, int longestSide, CancellationToken token) =>
        Decode(stream, longestSide, token, thumbnail: true);

    /// <summary>Streams pixels from the existing codec and serializes the full-size raster allocation.</summary>
    private static Bitmap DecodeLargePng(SKCodec codec, PixelSize target, CancellationToken token)
    {
        LargePngDecoder.Wait(token);
        try
        {
            using var result = ReadThumbnailPixels(codec, target, token);
            token.ThrowIfCancellationRequested();
            var format = result.ColorType == SKColorType.Bgra8888 ? PixelFormat.Bgra8888 : PixelFormat.Rgba8888;
            var size = new PixelSize(result.Width, result.Height);
            return new Bitmap(format, AlphaFormat.Premul, result.GetPixels(), size, new Vector(96, 96), result.RowBytes);
        }
        finally
        {
            LargePngDecoder.Release();
        }
    }

    /// <summary>Returns only the thumbnail raster so the full-size source is released before Avalonia copies its pixels.</summary>
    private static SKBitmap ReadThumbnailPixels(SKCodec codec, PixelSize target, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var thin = target.Width == 0 || target.Height == 0;
        var size = new SKImageInfo(Math.Max(1, target.Width), Math.Max(1, target.Height));
        // Avalonia's ordinary decode requests the native premultiplied format. For a thin
        // source its full-image fallback preserves the codec's original color information.
        var source = thin ? SKBitmap.Decode(codec) : SKBitmap.Decode(codec, new SKImageInfo(codec.Info.Width, codec.Info.Height));
        try
        {
            token.ThrowIfCancellationRequested();
            if (source is null)
            {
                throw new ArgumentException("Unable to load bitmap from provided data");
            }

            if (source.Width == size.Width && source.Height == size.Height)
            {
                var unscaled = source;
                source = null;
                return unscaled;
            }

            return (thin ? ScaleThinPng(source, size) : source.Resize(size, ThumbnailSampling))
                ?? throw new ArgumentException("Unable to resize bitmap from provided data");
        }
        finally
        {
            source?.Dispose();
        }
    }

    /// <summary>Uses the same BGRA image-scaling path Avalonia uses when the short side must be clamped to one pixel.</summary>
    private static SKBitmap ScaleThinPng(SKBitmap source, SKImageInfo size)
    {
        source.SetImmutable();
        using var image = SKImage.FromBitmap(source);
        var scaled = new SKBitmap(size.WithColorType(SKColorType.Bgra8888));
        try
        {
            using var pixels = scaled.PeekPixels();
            if (!image.ScalePixels(pixels, ThumbnailSampling))
            {
                throw new ArgumentException("Unable to scale the PNG thumbnail.");
            }
            return scaled;
        }
        catch
        {
            scaled.Dispose();
            throw;
        }
    }

    /// <summary>Lets native codec callbacks observe cancellation as EOF without throwing across their boundary.</summary>
    private sealed class ThumbnailInput(Stream input, CancellationToken token) : Stream
    {
        public override bool CanRead => input.CanRead;
        public override bool CanSeek => input.CanSeek;
        public override bool CanWrite => false;
        public override long Length => input.Length;
        public override long Position
        {
            get => input.Position;
            set => input.Position = value;
        }

        /// <summary>Returns EOF when the card no longer needs the source.</summary>
        public override int Read(byte[] buffer, int offset, int count) =>
            token.IsCancellationRequested ? 0 : input.Read(buffer, offset, count);

        /// <summary>Allows Skia to probe, rewind and skip encoded chunks.</summary>
        public override long Seek(long offset, SeekOrigin origin) => input.Seek(offset, origin);

        /// <summary>Provides the required stream member for a read-only source.</summary>
        public override void Flush() => throw new NotSupportedException();

        /// <summary>Rejects resizing the source file.</summary>
        public override void SetLength(long value) => throw new NotSupportedException();

        /// <summary>Rejects writing to the source file.</summary>
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
