using System.Buffers.Binary;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using ClipboardPal.Platform;
using SkiaSharp;

namespace ClipboardPal.Tests;

[Collection("Feedback rendering")]
public sealed class BurstPreviewTests
{
    private static readonly CaptureArea Area = new(new PixelRect(0, 0, 1800, 1100), 1, true, default, 1,
        new Size(1800, 1100), new Rect(30.5, 20.5, 240, 120));

    /// <summary>Checks both orientations, 5K input, subpixel short sides and small unscaled crops.</summary>
    [Theory]
    [InlineData(800, 400, 160, 160, 80)]
    [InlineData(900, 1800, 1400, 700, 1400)]
    [InlineData(80, 40, 160, 80, 40)]
    [InlineData(1, 512, 160, 1, 160)]
    [InlineData(5120, 2880, 160, 160, 90)]
    public async Task CapsTheLongestSideWithoutUpscaling(int width, int height, int cap,
        int expectedWidth, int expectedHeight)
    {
        var session = HeadlessTestHost.For<FeedbackRenderTests.RenderApplication>();
        byte[] source = MakePng(width, height);

        await session.Dispatch<bool>(async () =>
        {
            using var preview = await Task.Run(() => BurstPreview.Create(source, null, Area, cap, default));
            Assert.Equal(new PixelSize(expectedWidth, expectedHeight), preview.PixelSize);
            return true;
        }, default);
    }

    /// <summary>Checks crop-relative alignment and verifies that covered source colors cannot affect the preview.</summary>
    [Fact]
    public async Task CompositesOpaqueRedactionsBeforeScalingAnOffsetRetinaCrop()
    {
        var session = HeadlessTestHost.For<FeedbackRenderTests.RenderApplication>();
        using var recorder = new SKPictureRecorder();
        var canvas = recorder.BeginRecording(new SKRect(0, 0, 1800, 1100));
        using var paint = new SKPaint { Color = SKColors.Black };
        canvas.DrawRect(new SKRect(93, 50, 188, 109), paint);
        using var marks = recorder.EndRecording();
        byte[] original = MakePng(480, 240);
        byte[] changedUnderRedaction = MakePng(480, 240, true);

        await session.Dispatch<bool>(async () =>
        {
            using var preview = await Task.Run(() => BurstPreview.Create(original, marks, Area, 160, default));
            using var changedPreview = await Task.Run(() => BurstPreview.Create(changedUnderRedaction, marks, Area, 160, default));
            using var pixels = ReadPixels(preview);
            using var changedPixels = ReadPixels(changedPreview);

            Assert.Equal(new PixelSize(160, 80), preview.PixelSize);
            Assert.Equal(SKColors.Black, pixels.GetPixel(50, 30));
            Assert.Equal(SKColors.Red, pixels.GetPixel(33, 30));
            Assert.Equal(SKColors.Red, pixels.GetPixel(112, 30));
            Assert.Equal(SKColors.Red, pixels.GetPixel(50, 10));
            Assert.True(pixels.GetPixelSpan().SequenceEqual(changedPixels.GetPixelSpan()));
            return true;
        }, default);
    }

    /// <summary>A fractional viewport on a 2x display must not expose the last covered column or row.</summary>
    [Theory]
    [InlineData(0.4, 0.45)]
    [InlineData(0.5, 0.5)]
    public async Task FractionalRetinaBoundaryKeepsAllMarkedPixelsInPreviewStillAndAnimation(double edge, double offset)
    {
        var session = HeadlessTestHost.For<FeedbackRenderTests.RenderApplication>();
        var area = Area with { Selection = new Rect(30 + edge, 20 + edge, 120, 80), Viewport = new Size(150 + offset, 100 + offset) };
        var png = MakePng(240, 160);
        using var recorder = new SKPictureRecorder();
        using var black = new SKPaint { Color = SKColors.Black };
        var canvas = recorder.BeginRecording(new SKRect(0, 0, (float)area.Viewport.Width, (float)area.Viewport.Height));
        canvas.DrawRect(100, 60, 50 + (float)edge, 40 + (float)edge, black);
        using var marks = recorder.EndRecording();
        using var still = SKBitmap.Decode(await area.AnnotateBurstAsync(png, marks, default));
        Assert.Equal(SKColors.Black, still.GetPixel(239, 159));
        Assert.Equal(SKColors.Red, still.GetPixel(0, 0));
        await session.Dispatch<bool>(async () =>
        {
            using var preview = await Task.Run(() => BurstPreview.Create(png, marks, area, 1400, default));
            using var pixels = ReadPixels(preview);
            Assert.Equal(SKColors.Black, pixels.GetPixel(239, 159));
            return true;
        }, default);

        using var output = new MemoryStream();
        BurstFrame[] frames = [new(png, TimeSpan.Zero), new(png, TimeSpan.FromMilliseconds(350))];
        await BurstExport.WriteAsync(output, frames, 0, 1,
            (bytes, _) => CaptureRenderer.BuildAnnotatedPngPreCropped(bytes, marks, area.Viewport, area.Selection),
            100, "GIF", null, default);
        using var codec = SKCodec.Create(new MemoryStream(output.ToArray()));
        Assert.Equal(2, codec.FrameCount);
        for (var index = 0; index < 2; index++)
        {
            using var frame = new SKBitmap(codec.Info.WithColorType(SKColorType.Rgba8888).WithAlphaType(SKAlphaType.Opaque));
            Assert.Equal(SKCodecResult.Success,
                codec.GetPixels(frame.Info, frame.GetPixels(), frame.RowBytes, new SKCodecOptions(index)));
            Assert.Equal(SKColors.Black, frame.GetPixel(239, 159));
        }
    }

    /// <summary>Checks both resource limits using PNG headers without creating large pixel buffers.</summary>
    [Theory]
    [InlineData(8193, 1)]
    [InlineData(8192, 4096)]
    public void RejectsOversizedPngBeforeDecodingPixels(int width, int height)
    {
        byte[] png = MakePng(1, 1);
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(16), width);
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(20), height);
        BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(29), HeaderChecksum(png.AsSpan(12, 17)));

        var failure = Assert.Throws<InvalidDataException>(() => BurstPreview.Create(png, null, Area, 160, default));
        Assert.Equal("The burst frame exceeds the preview pixel bounds.", failure.Message);
    }

    /// <summary>Read the declared dimensions without allocating full 5K, 6K and 8K native buffers.</summary>
    [Theory]
    [InlineData(5120, 2880, "All")]
    [InlineData(4096, 4096, "All")]
    [InlineData(4095, 4097, "NoMp4")]
    [InlineData(6016, 3384, "StillOnly")]
    [InlineData(7680, 4320, "SliderOnly")]
    public void FramesBeyondTheRecordingBudgetKeepTheSupportedStillPath(int width, int height, string supported)
    {
        var png = MakePng(1, 1);
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(16), width);
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(20), height);
        BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(29), HeaderChecksum(png.AsSpan(12, 17)));
        Assert.Equal(supported, BurstPreview.GetSupport(png).ToString());
    }

    /// <summary>Rejects unreadable input and honors existing cancellation before opening a frame.</summary>
    [Fact]
    public void InvalidAndCancelledFramesNeverProduceABitmap()
    {
        Assert.Throws<InvalidDataException>(() => BurstPreview.Create([1, 2, 3], null, Area, 160, default));
        var token = new CancellationToken(canceled: true);
        var failure = Assert.Throws<OperationCanceledException>(() => BurstPreview.Create([1, 2, 3], null, Area, 160, token));
        Assert.Equal(token, failure.CancellationToken);
    }

    /// <summary>Encodes red test pixels with an optional color change exactly under the Retina mask.</summary>
    private static byte[] MakePng(int width, int height, bool changeCoveredPixels = false)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.Red);
        if (changeCoveredPixels)
        {
            using var canvas = new SKCanvas(bitmap);
            using var paint = new SKPaint { Color = SKColors.Lime };
            canvas.DrawRect(new SKRect(125, 59, 315, 177), paint);
        }
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }

    /// <summary>Reads the displayed preview as actual pixels through Avalonia's bitmap implementation.</summary>
    private static SKBitmap ReadPixels(Bitmap preview)
    {
        using var output = new MemoryStream();
        preview.Save(output);
        output.Position = 0;
        return SKBitmap.Decode(output) ?? throw new InvalidDataException("Could not read the preview pixels.");
    }

    /// <summary>Recalculates the PNG CRC32 after changing the synthetic header dimensions.</summary>
    private static uint HeaderChecksum(ReadOnlySpan<byte> chunk)
    {
        var crc = uint.MaxValue;
        foreach (var value in chunk)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc >> 1) ^ ((crc & 1) == 1 ? 0xedb88320u : 0);
            }
        }
        return ~crc;
    }
}
