using System.Buffers.Binary;
using Avalonia;
using Avalonia.Headless;
using ClipboardPal.Platform;
using SkiaSharp;

namespace ClipboardPal.Tests;

[Collection("Feedback rendering")]
public sealed class OcrRegionImageTests
{
    /// <summary>Crops twice from the same decoded source, keeping each selected edge and opaque mask pixel.</summary>
    [Fact]
    public async Task CropsExactSourcePixelsAfterInputCloses()
    {
        var session = HeadlessTestHost.For<FeedbackRenderTests.RenderApplication>();
        using var source = new SKBitmap(4, 3);
        source.Erase(SKColors.Red);
        source.SetPixel(2, 1, SKColors.Blue);
        source.SetPixel(3, 1, SKColors.Black);
        source.SetPixel(2, 2, SKColors.Black);
        source.SetPixel(3, 2, SKColors.Lime);
        var png = Encode(source);

        await session.Dispatch<bool>(async () =>
        {
            using var input = new MemoryStream(png, writable: false);
            using var image = await Task.Run(() => OcrRegionImage.Open(input, default));
            Assert.True(input.CanRead);
            input.Dispose();

            Assert.Equal(new PixelSize(4, 3), image.PixelSize);
            Assert.Equal(image.PixelSize, image.Preview.PixelSize);
            using var first = await Task.Run(() => DecodeCrop(image, new PixelRect(0, 0, 1, 1)));
            Assert.Equal((1, 1), (first.Width, first.Height));
            Assert.Equal(SKColors.Red, first.GetPixel(0, 0));

            using var second = await Task.Run(() => DecodeCrop(image, new PixelRect(2, 1, 2, 2)));
            Assert.Equal((2, 2), (second.Width, second.Height));
            Assert.Equal(new[] { SKColors.Blue, SKColors.Black, SKColors.Black, SKColors.Lime }, second.Pixels);
            return true;
        }, default);
    }

    /// <summary>Preserves straight RGBA channel values for a translucent pixel in the lossless crop.</summary>
    [Fact]
    public async Task PreservesTranslucentSourcePixels()
    {
        var session = HeadlessTestHost.For<FeedbackRenderTests.RenderApplication>();
        var sourceInfo = new SKImageInfo(2, 1, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        using var source = new SKBitmap(sourceInfo);
        byte[] selected = [124, 201, 145, 7];
        source.GetPixelSpan().Clear();
        selected.AsSpan().CopyTo(source.GetPixelSpan()[4..]);
        using var input = new MemoryStream(Encode(source), writable: false);

        await session.Dispatch<bool>(async () =>
        {
            using var image = await Task.Run(() => OcrRegionImage.Open(input, default));
            var png = await Task.Run(() => image.Crop(new PixelRect(1, 0, 1, 1), default));
            using var codec = Assert.IsType<SKCodec>(SKCodec.Create(new MemoryStream(png, writable: false)));
            var info = sourceInfo.WithSize(new SKSizeI(1, 1));
            using var pixels = new SKBitmap(info);
            Assert.Equal(SKCodecResult.Success, codec.GetPixels(info, pixels.GetPixels(), pixels.RowBytes, SKCodecOptions.Default));
            Assert.Equal(selected, pixels.GetPixelSpan().ToArray());
            return true;
        }, default);
    }

    /// <summary>Caps the longest preview edge while keeping crop coordinates at the original resolution.</summary>
    [Theory]
    [InlineData(5120, 2880, 2048, 1152)]
    [InlineData(1, 8192, 1, 2048)]
    [InlineData(80, 40, 80, 40)]
    public async Task CapsPreviewWithoutRescalingCrop(int width, int height, int previewWidth, int previewHeight)
    {
        var session = HeadlessTestHost.For<FeedbackRenderTests.RenderApplication>();
        using var source = new SKBitmap(width, height);
        source.Erase(SKColors.Red);
        source.SetPixel(width - 1, height - 1, SKColors.Black);
        using var input = new MemoryStream(Encode(source), writable: false);

        await session.Dispatch<bool>(async () =>
        {
            using var image = await Task.Run(() => OcrRegionImage.Open(input, default));
            Assert.Equal(new PixelSize(width, height), image.PixelSize);
            Assert.Equal(new PixelSize(previewWidth, previewHeight), image.Preview.PixelSize);
            using var crop = await Task.Run(() => DecodeCrop(image, new PixelRect(width - 1, height - 1, 1, 1)));
            Assert.Equal((1, 1), (crop.Width, crop.Height));
            Assert.Equal(SKColors.Black, crop.GetPixel(0, 0));
            return true;
        }, default);
    }

    /// <summary>Rejects empty, out-of-bounds and overflowing regions without clipping or wrapping.</summary>
    [Fact]
    public async Task RejectsInvalidCropBounds()
    {
        var session = HeadlessTestHost.For<FeedbackRenderTests.RenderApplication>();
        using var source = new SKBitmap(4, 3);
        source.Erase(SKColors.White);
        using var input = new MemoryStream(Encode(source), writable: false);
        PixelRect[] invalidBounds =
        [
            new(-1, 0, 1, 1), new(0, -1, 1, 1), new(0, 0, 0, 1), new(0, 0, 1, -1),
            new(3, 2, 2, 1), new(3, 2, 1, 2), new(1, 0, int.MaxValue, 1), new(0, 1, 1, int.MaxValue)
        ];

        await session.Dispatch<bool>(async () =>
        {
            using var image = await Task.Run(() => OcrRegionImage.Open(input, default));
            foreach (var bounds in invalidBounds)
            {
                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Task.Run(() => image.Crop(bounds, default)));
            }
            return true;
        }, default);
    }

    /// <summary>Rejects invalid input even when the PNG signature and dimensions look valid.</summary>
    [Fact]
    public void RejectsWrongFormatTruncationAndChecksumMismatch()
    {
        using var source = new SKBitmap(2, 1);
        source.Erase(SKColors.White);
        var png = Encode(source);
        byte[] wrongFormat = [..png];
        wrongFormat[0] = 0;
        byte[] badCrc = [..png];
        badCrc[^1] ^= 1;

        foreach (var rejected in new[] { wrongFormat, png[..^12], badCrc })
        {
            using var input = new MemoryStream(rejected, writable: false);
            Assert.Throws<InvalidDataException>(() => OcrRegionImage.Open(input, default));
            Assert.True(input.CanRead);
        }
    }

    /// <summary>Enforces side and area limits using declarations that would otherwise reach the codec.</summary>
    [Theory]
    [InlineData(0, 1)]
    [InlineData(8193, 1)]
    [InlineData(8192, 3073)]
    [InlineData(-1, -1)]
    public void RejectsInvalidDimensionsBeforeReadingImageData(int width, int height)
    {
        using var source = new SKBitmap(2, 1);
        source.Erase(SKColors.White);
        var png = Encode(source);
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(16), width);
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(20), height);

        using var input = new MemoryStream(png, writable: false);
        var error = Assert.Throws<InvalidDataException>(() => OcrRegionImage.Open(input, default));
        Assert.Equal("The screenshot exceeds the supported PNG pixel bounds.", error.Message);
        Assert.Equal(24L, input.Position);
    }

    /// <summary>A cancelled open or crop yields no output and leaves image ownership with the caller.</summary>
    [Fact]
    public async Task CancellationAndDisposalKeepTheImageLifetimeLocal()
    {
        var session = HeadlessTestHost.For<FeedbackRenderTests.RenderApplication>();
        using var source = new SKBitmap(1, 1);
        source.Erase(SKColors.White);
        using var input = new MemoryStream(Encode(source), writable: false);
        var cancelled = new CancellationToken(canceled: true);
        Assert.Throws<OperationCanceledException>(() => OcrRegionImage.Open(input, cancelled));
        Assert.Equal(0L, input.Position);

        await session.Dispatch<bool>(async () =>
        {
            using var image = await Task.Run(() => OcrRegionImage.Open(input, default));
            var bounds = new PixelRect(image.PixelSize);
            await Assert.ThrowsAsync<OperationCanceledException>(() => Task.Run(() => image.Crop(bounds, cancelled)));
            using var crop = await Task.Run(() => DecodeCrop(image, bounds));
            Assert.Equal(SKColors.White, crop.GetPixel(0, 0));

            image.Dispose();
            Assert.Throws<ObjectDisposedException>(() => image.Crop(bounds, default));
            return true;
        }, default);
    }

    /// <summary>Encodes synthetic source pixels for an in-memory screenshot fixture.</summary>
    private static byte[] Encode(SKBitmap source)
    {
        using var png = Assert.IsType<SKData>(source.Encode(SKEncodedImageFormat.Png, 100));
        return png.ToArray();
    }

    /// <summary>Decodes a returned crop so the tests can inspect its source pixels.</summary>
    private static SKBitmap DecodeCrop(OcrRegionImage image, PixelRect bounds) =>
        Assert.IsType<SKBitmap>(SKBitmap.Decode(image.Crop(bounds, default)));
}
