using System.Buffers.Binary;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using ClipboardPal.Core.Services;
using SkiaSharp;

namespace ClipboardPal.Platform;

/// <summary>Owns the decoded pixels of a finished screenshot and its bounded display preview.</summary>
/// <remarks>The session serializes crop and disposal and detaches the borrowed preview before disposing.</remarks>
internal sealed class OcrRegionImage : IDisposable
{
    private const int MaxEncodedBytes = 128 * 1024 * 1024;
    private const int MaxSourcePixels = 24 * 1024 * 1024;
    private const int MaxSourceSide = 8192;
    private const int MaxPreviewSide = 2048;
    private const int PngSignatureAndIhdrLength = 8 + 12 + 13;
    private readonly SKBitmap _pixels;
    private bool _disposed;

    /// <summary>Takes ownership of the source pixels and the independent display bitmap.</summary>
    private OcrRegionImage(SKBitmap pixels, PixelSize pixelSize, Bitmap preview)
    {
        _pixels = pixels;
        PixelSize = pixelSize;
        Preview = preview;
    }

    /// <summary>Gets the original PNG dimensions, which define the crop coordinate space.</summary>
    internal PixelSize PixelSize { get; }

    /// <summary>Gets the borrowed display bitmap, valid until the image is disposed.</summary>
    internal Bitmap Preview { get; }

    /// <summary>Reads a still PNG from the start of a seekable stream and leaves the stream open.</summary>
    internal static OcrRegionImage Open(Stream input, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(input);
        token.ThrowIfCancellationRequested();
        if (!input.CanRead || !input.CanSeek)
        {
            throw new ArgumentException("The screenshot stream must be readable and seekable.", nameof(input));
        }

        var pixelSize = ValidatePng(input, token);
        var pixels = DecodePng(input, pixelSize, token);
        Bitmap? preview = null;
        try
        {
            preview = CreatePreview(pixels, pixelSize, token);
            token.ThrowIfCancellationRequested();
            return new OcrRegionImage(pixels, pixelSize, preview);
        }
        catch
        {
            preview?.Dispose();
            pixels.Dispose();
            throw;
        }
    }

    /// <summary>Encodes exactly the selected source pixels as PNG in memory.</summary>
    internal byte[] Crop(PixelRect bounds, CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        token.ThrowIfCancellationRequested();
        if (bounds.X < 0 || bounds.Y < 0 || bounds.Width <= 0 || bounds.Height <= 0 ||
            (long)bounds.X + bounds.Width > PixelSize.Width || (long)bounds.Y + bounds.Height > PixelSize.Height)
        {
            throw new ArgumentOutOfRangeException(nameof(bounds), "The OCR region must fit inside the screenshot.");
        }

        // The subset holds a reference to the original pixel storage and encodes only its own rows and columns.
        using var subset = new SKBitmap();
        if (!_pixels.ExtractSubset(subset, new SKRectI(bounds.X, bounds.Y, bounds.Right, bounds.Bottom)))
        {
            throw new InvalidDataException("The OCR region could not be extracted.");
        }

        token.ThrowIfCancellationRequested();
        using var encoded = subset.Encode(SKEncodedImageFormat.Png, 100)
            ?? throw new InvalidDataException("The OCR region could not be encoded as PNG.");
        token.ThrowIfCancellationRequested();
        var png = encoded.ToArray();
        token.ThrowIfCancellationRequested();
        return png;
    }

    /// <summary>Releases both native bitmaps after the last crop and display use have finished.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Preview.Dispose();
        _pixels.Dispose();
    }

    /// <summary>Checks dimensions, PNG chunk structure and checksums before invoking the native codec.</summary>
    private static PixelSize ValidatePng(Stream input, CancellationToken token)
    {
        var length = input.Length;
        if (length is < PngSignatureAndIhdrLength or > MaxEncodedBytes)
        {
            throw new InvalidDataException("The screenshot is outside the supported PNG stream bounds.");
        }

        try
        {
            input.Position = 0;
            Span<byte> header = stackalloc byte[24];
            input.ReadExactly(header);
            ReadOnlySpan<byte> signatureAndHeader = [137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 13, 73, 72, 68, 82];
            if (!header.StartsWith(signatureAndHeader))
            {
                throw new InvalidDataException("The screenshot is not a PNG.");
            }

            var width = BinaryPrimitives.ReadUInt32BigEndian(header[16..]);
            var height = BinaryPrimitives.ReadUInt32BigEndian(header[20..]);
            if (width is 0 or > MaxSourceSide || height is 0 or > MaxSourceSide || (ulong)width * height > MaxSourcePixels)
            {
                throw new InvalidDataException("The screenshot exceeds the supported PNG pixel bounds.");
            }

            // This shared validator checks the complete still-PNG framing without inflating the image data.
            input.Position = 0;
            HistoryArchive.ValidateComparisonPngAsync(input, (int)length, token).GetAwaiter().GetResult();
            return new PixelSize((int)width, (int)height);
        }
        catch (EndOfStreamException ex)
        {
            throw new InvalidDataException("The screenshot is an incomplete PNG.", ex);
        }
        catch (NotSupportedException ex)
        {
            throw new InvalidDataException("The screenshot must be a still PNG with up to 8 bits per channel.", ex);
        }
    }

    /// <summary>Decodes once to straight BGRA8 in the encoded color space and accepts only complete output.</summary>
    private static SKBitmap DecodePng(Stream input, PixelSize pixelSize, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        input.Position = 0;
        using var source = new SKManagedStream(input, disposeManagedStream: false);
        using var codec = SKCodec.Create(source, out var status);
        if (status != SKCodecResult.Success || codec is null || codec.EncodedFormat != SKEncodedImageFormat.Png)
        {
            throw new InvalidDataException("The screenshot is not a readable PNG.");
        }

        var sourceInfo = codec.Info;
        using var sourceColorSpace = sourceInfo.ColorSpace;
        if (sourceInfo.Width != pixelSize.Width || sourceInfo.Height != pixelSize.Height)
        {
            throw new InvalidDataException("The screenshot PNG dimensions changed before decoding.");
        }

        var alpha = sourceInfo.AlphaType == SKAlphaType.Opaque ? SKAlphaType.Opaque : SKAlphaType.Unpremul;
        var info = new SKImageInfo(pixelSize.Width, pixelSize.Height, SKColorType.Bgra8888, alpha, sourceColorSpace);
        var pixels = new SKBitmap();
        try
        {
            token.ThrowIfCancellationRequested();
            if (!pixels.TryAllocPixels(info) ||
                codec.GetPixels(info, pixels.GetPixels(), pixels.RowBytes, SKCodecOptions.Default) != SKCodecResult.Success)
            {
                throw new InvalidDataException("The screenshot has unreadable or incomplete PNG pixels.");
            }

            token.ThrowIfCancellationRequested();
            return pixels;
        }
        catch
        {
            pixels.Dispose();
            throw;
        }
    }

    /// <summary>Creates a separate sRGB display copy using bicubic downsampling without upscaling.</summary>
    private static Bitmap CreatePreview(SKBitmap pixels, PixelSize size, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var scale = Math.Min(1d, (double)MaxPreviewSide / Math.Max(size.Width, size.Height));
        var previewSize = new PixelSize(Math.Max(1, (int)Math.Round(size.Width * scale)),
            Math.Max(1, (int)Math.Round(size.Height * scale)));
        using var colorSpace = SKColorSpace.CreateSrgb();
        var info = new SKImageInfo(previewSize.Width, previewSize.Height, SKColorType.Bgra8888, SKAlphaType.Premul, colorSpace);
        using var preview = new SKBitmap();
        if (!preview.TryAllocPixels(info) || !pixels.ScalePixels(preview, new SKSamplingOptions(SKCubicResampler.Mitchell)))
        {
            throw new InvalidDataException("The screenshot could not be scaled for display.");
        }

        token.ThrowIfCancellationRequested();
        // The Avalonia bitmap copies the temporary buffer and owns the resulting display pixels.
        return new Bitmap(PixelFormats.Bgra8888, AlphaFormat.Premul, preview.GetPixels(), previewSize,
            new Vector(96, 96), preview.RowBytes);
    }
}
