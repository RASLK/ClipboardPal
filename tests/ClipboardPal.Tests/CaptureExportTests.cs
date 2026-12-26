using System.Buffers.Binary;
using ClipboardPal.Core.Models;
using ClipboardPal.Platform;
using SkiaSharp;

namespace ClipboardPal.Tests;

/// <summary>Exercises the exported file bytes with the same native image decoder used by the app.</summary>
public sealed class CaptureExportTests
{
    /// <summary>Checks file types, native pixel dimensions and each format's treatment of transparency.</summary>
    [Theory]
    [InlineData(ScreenshotFormat.Png, "png", SKEncodedImageFormat.Png)]
    [InlineData(ScreenshotFormat.Jpeg, "jpg", SKEncodedImageFormat.Jpeg)]
    [InlineData(ScreenshotFormat.WebP, "webp", SKEncodedImageFormat.Webp)]
    public void StillExportKeepsDimensionsAndUsesExpectedAlpha(
        ScreenshotFormat format,
        string extension,
        SKEncodedImageFormat encodedFormat)
    {
        var foreground = new SKColor(20, 70, 180);
        var png = CreatePng(SKColors.Transparent, foreground);

        var exported = CaptureExport.Encode(png, format, 100);

        Assert.Equal(extension, CaptureExport.Extension(format));
        using var codec = OpenImage(exported);
        Assert.Equal(encodedFormat, codec.EncodedFormat);
        Assert.Equal(new SKSizeI(37, 25), codec.Info.Size);
        using var pixels = DecodeFrame(codec, 0);
        if (format == ScreenshotFormat.Png)
        {
            Assert.Equal(png, exported);
        }

        if (format == ScreenshotFormat.Jpeg)
        {
            AssertColorNear(SKColors.White, pixels.GetPixel(2, 12), 3);
            AssertColorNear(foreground, pixels.GetPixel(35, 12), 3);
        }
        else
        {
            Assert.Equal(0, pixels.GetPixel(2, 12).Alpha);
            Assert.Equal(foreground, pixels.GetPixel(35, 12));
        }
    }

    /// <summary>Checks ordered frame durations, infinite looping and transparent replacement in both WebP compression modes.</summary>
    [Theory]
    [InlineData(85, 8)]
    [InlineData(100, 0)]
    public void AnimationStreamsIndependentFramesWithExactDurations(int quality, int colorTolerance)
    {
        using var output = new MemoryStream();
        using var writer = new AnimatedWebP(output, quality);
        var translucent = new SKColor(20, 180, 90, 130);
        byte[] translucentPng = CreatePng(SKColors.Transparent, translucent);
        writer.AddFrame(CreatePng(SKColors.Red), 37);
        long firstFrameEnd = output.Position;
        Assert.True(firstFrameEnd > 44);
        writer.AddFrame(translucentPng, 271);
        Assert.True(output.Position > firstFrameEnd);
        writer.AddFrame(CreatePng(SKColors.Blue), 84);
        long end = output.Position;
        writer.Complete();
        writer.Complete();
        Assert.Equal(end, output.Position);
        Assert.Equal(end, output.Length);

        byte[] bytes = output.ToArray();
        Assert.Equal((uint)(bytes.Length - 8), BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4, 4)));
        Assert.Equal(0x12, bytes[20]); // Animation and alpha, including when alpha appears after the first frame.
        using var codec = OpenImage(bytes);
        Assert.Equal(SKEncodedImageFormat.Webp, codec.EncodedFormat);
        Assert.Equal(new SKSizeI(37, 25), codec.Info.Size);
        Assert.Equal(3, codec.FrameCount);
        Assert.Equal(-1, codec.RepetitionCount);
        Assert.Equal([37, 271, 84], codec.FrameInfo.Select(frame => frame.Duration));
        Assert.All(codec.FrameInfo, frame => Assert.Equal(-1, frame.RequiredFrame));

        using var first = DecodeFrame(codec, 0);
        using var second = DecodeFrame(codec, 1);
        using var third = DecodeFrame(codec, 2);
        using var source = OpenImage(translucentPng);
        using var sourcePixels = DecodeFrame(source, 0);
        AssertColorNear(SKColors.Red, first.GetPixel(2, 12), colorTolerance);
        Assert.Equal(0, second.GetPixel(2, 12).Alpha);
        AssertColorNear(sourcePixels.GetPixel(35, 12), second.GetPixel(35, 12), colorTolerance);
        Assert.Equal(translucent.Alpha, second.GetPixel(35, 12).Alpha);
        AssertColorNear(SKColors.Blue, third.GetPixel(35, 12), colorTolerance);
    }

    /// <summary>Checks that a one-frame recording decodes and passes the supplied 24-bit duration into its container.</summary>
    [Fact]
    public void SingleOpaqueFrameKeepsItsDurationAndLeavesOutputOpen()
    {
        using var output = new MemoryStream();
        output.WriteByte(0x41);
        using (var writer = new AnimatedWebP(output, 100))
        {
            writer.AddFrame(CreatePng(SKColors.Green), 0x010203);
            writer.Complete();
            Assert.Throws<InvalidOperationException>(() => writer.AddFrame(CreatePng(SKColors.Red), 80));
        }

        Assert.True(output.CanWrite);
        byte[] appended = output.ToArray();
        Assert.Equal(0x41, appended[0]);
        byte[] bytes = appended[1..];
        Assert.Equal(0x02, bytes[20]);
        Assert.Equal(new byte[] { 0x03, 0x02, 0x01 }, bytes[64..67]);
        using var codec = OpenImage(bytes);
        Assert.Equal(1, codec.FrameCount);
        using var frame = DecodeFrame(codec, 0);
        Assert.Equal(SKColors.Green, frame.GetPixel(36, 24));
    }

    /// <summary>Checks validation without publishing changes to the stream, and successful recovery with a new valid frame.</summary>
    [Fact]
    public void InvalidFramesLeaveEarlierDataAndCanvasIntact()
    {
        using var output = new MemoryStream();
        using var writer = new AnimatedWebP(output, 100);
        Assert.Throws<InvalidOperationException>(writer.Complete);
        var validPng = CreatePng(SKColors.Green);
        Assert.Throws<ArgumentOutOfRangeException>(() => writer.AddFrame(validPng, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => writer.AddFrame(validPng, 1 << 24));
        Assert.Throws<InvalidDataException>(() => writer.AddFrame([1, 2, 3], 70));
        Assert.Throws<InvalidDataException>(() => writer.AddFrame(validPng[..(validPng.Length / 2)], 70));
        var tooWide = CreatePng(SKColors.Green, width: 16_384, height: 1);
        Assert.Throws<InvalidDataException>(() => writer.AddFrame(tooWide, 70));
        Assert.Equal(0, output.Length);

        writer.AddFrame(validPng, 70);
        long frameEnd = output.Length;
        var differentSize = CreatePng(SKColors.Blue, width: 38);
        Assert.Throws<InvalidDataException>(() => writer.AddFrame(differentSize, 70));
        Assert.Equal(frameEnd, output.Position);
        Assert.Equal(frameEnd, output.Length);
        writer.AddFrame(CreatePng(SKColors.Blue), 71);
        writer.Complete();
        using var codec = OpenImage(output.ToArray());
        Assert.Equal([70, 71], codec.FrameInfo.Select(frame => frame.Duration));
    }

    /// <summary>Checks argument errors and verifies that disposal never finalizes an abandoned recording.</summary>
    [Fact]
    public void InvalidExportArgumentsAndAbandonedRecordingAreRejected()
    {
        using var readOnly = new MemoryStream([], writable: false);
        Assert.Throws<ArgumentException>(() => new AnimatedWebP(readOnly, 90));
        using var output = new MemoryStream();
        Assert.Throws<ArgumentOutOfRangeException>(() => new AnimatedWebP(output, 101));
        Assert.Throws<ArgumentOutOfRangeException>(() => CaptureExport.Extension((ScreenshotFormat)999));
        Assert.Throws<InvalidDataException>(() => CaptureExport.Encode([1, 2, 3], ScreenshotFormat.WebP, 90));
        var png = CreatePng(SKColors.Blue);
        Assert.Throws<ArgumentOutOfRangeException>(() => CaptureExport.Encode(png, ScreenshotFormat.Jpeg, -1));
        var writer = new AnimatedWebP(output, 90);
        writer.AddFrame(png, 70);
        writer.Dispose();
        Assert.True(output.CanWrite);
        Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(output.ToArray().AsSpan(4, 4)));
        Assert.Throws<ObjectDisposedException>(writer.Complete);
    }

    /// <summary>Checks that a partial stream write aborts the encoder and cannot be finalized or retried.</summary>
    [Fact]
    public void InterruptedWriteCannotPublishAnInvalidContainer()
    {
        using var stream = new PartialWriteStream();
        using var writer = new AnimatedWebP(stream, 90);
        byte[] png = CreatePng(SKColors.Blue);
        writer.AddFrame(png, 70);
        long end = stream.Length;
        stream.FailNextWrite = true;
        Assert.Throws<IOException>(() => writer.AddFrame(png, 80));
        Assert.Equal(end + 1, stream.Length);
        Assert.Throws<InvalidOperationException>(writer.Complete);
        Assert.Throws<InvalidOperationException>(() => writer.AddFrame(png, 80));
        Assert.True(stream.CanWrite);
    }

    /// <summary>Creates a synthetic PNG with a solid background and an optional differently colored right half.</summary>
    private static byte[] CreatePng(SKColor background, SKColor? rightHalf = null, int width = 37, int height = 25)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(background);
        if (rightHalf is { } color)
        {
            bitmap.Erase(color, new SKRectI(width / 2, 0, width, height));
        }

        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }

    /// <summary>Opens encoded bytes and fails the test if the decoder rejects the container.</summary>
    private static SKCodec OpenImage(byte[] bytes) =>
        Assert.IsType<SKCodec>(SKCodec.Create(new MemoryStream(bytes, writable: false)));

    /// <summary>Decodes a frame with straight alpha into fresh storage with no earlier animation canvas.</summary>
    private static SKBitmap DecodeFrame(SKCodec codec, int index)
    {
        var info = codec.Info.WithColorType(SKColorType.Rgba8888).WithAlphaType(SKAlphaType.Unpremul);
        var bitmap = new SKBitmap(info);
        Assert.Equal(SKCodecResult.Success, codec.GetPixels(info, bitmap.GetPixels(), bitmap.RowBytes, new SKCodecOptions(index)));
        return bitmap;
    }

    /// <summary>Compares expected RGB channels with a tolerance for chroma conversion or alpha rounding.</summary>
    private static void AssertColorNear(SKColor expected, SKColor actual, int tolerance)
    {
        Assert.InRange(Math.Abs(expected.Red - actual.Red), 0, tolerance);
        Assert.InRange(Math.Abs(expected.Green - actual.Green), 0, tolerance);
        Assert.InRange(Math.Abs(expected.Blue - actual.Blue), 0, tolerance);
    }

    /// <summary>Simulates a writable stream whose next write fails after committing one byte.</summary>
    private sealed class PartialWriteStream : MemoryStream
    {
        internal bool FailNextWrite { get; set; }

        /// <summary>Commits either the entire buffer, or one byte followed by a synthetic I/O failure.</summary>
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (FailNextWrite)
            {
                FailNextWrite = false;
                base.Write(buffer[..1]);
                throw new IOException("Synthetic partial write.");
            }

            base.Write(buffer);
        }
    }
}
