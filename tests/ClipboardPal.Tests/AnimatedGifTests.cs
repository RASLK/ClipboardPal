using System.Diagnostics;
using ClipboardPal.Platform;
using SkiaSharp;

namespace ClipboardPal.Tests;

/// <summary>Decodes streamed GIF frames through Skia, including payloads that reach the LZW dictionary limit.</summary>
public sealed class AnimatedGifTests
{
    /// <summary>Checks looping, centisecond delays, local palettes and opaque replacement of a transparent PNG.</summary>
    [Fact]
    public void StreamsFramesWithTheirOwnColorsAndDelays()
    {
        using var output = new MemoryStream();
        using var writer = new AnimatedGif(output);
        writer.AddFrame(CreateSolidPng(SKColors.Red), 37);
        long firstFrameEnd = output.Position;
        Assert.True(firstFrameEnd > 32);
        writer.AddFrame(CreateSolidPng(SKColors.Transparent), 271);
        Assert.True(output.Position > firstFrameEnd);
        writer.AddFrame(CreateSolidPng(new SKColor(20, 120, 200, 128)), 85);
        long frameEnd = output.Position;
        writer.Complete();
        writer.Complete();
        Assert.Equal(frameEnd + 1, output.Position);
        var bytes = output.ToArray();
        Assert.True(bytes.AsSpan(0, 6).SequenceEqual("GIF89a"u8));
        Assert.Equal(0x3b, bytes[^1]);
        writer.Dispose();
        Assert.True(output.CanWrite);

        using var codec = OpenGif(bytes);
        Assert.Equal(new SKSizeI(37, 25), codec.Info.Size);
        Assert.Equal(3, codec.FrameCount);
        Assert.Equal(-1, codec.RepetitionCount);
        Assert.Equal([40, 270, 90], codec.FrameInfo.Select(frame => frame.Duration));
        using var first = DecodeFrame(codec, 0);
        using var second = DecodeFrame(codec, 1);
        using var third = DecodeFrame(codec, 2);
        Assert.Equal(SKColors.Red, first.GetPixel(36, 24));
        Assert.Equal(SKColors.White, second.GetPixel(36, 24));
        var flattened = third.GetPixel(36, 24);
        Assert.InRange(flattened.Red, 136, 138);
        Assert.InRange(flattened.Green, 186, 188);
        Assert.InRange(flattened.Blue, 226, 228);
        Assert.Equal(255, flattened.Alpha);
    }

    /// <summary>Decodes a dense 256-color frame across code-width transitions, dictionary resets and sub-block boundaries.</summary>
    [Fact]
    public void PreservesEveryPixelOfAFullExactPalette()
    {
        using var source = new SKBitmap(251, 263);
        var random = new Random(5340);
        SKColor[] expected = new SKColor[source.Width * source.Height];
        for (int i = 0; i < expected.Length; i++)
        {
            int entry = random.Next(256);
            expected[i] = new SKColor((byte)entry, (byte)(entry * 3), (byte)(entry * 7));
            source.SetPixel(i % source.Width, i / source.Width, expected[i]);
        }

        using var output = new MemoryStream();
        using var writer = new AnimatedGif(output);
        writer.AddFrame(EncodePng(source), 200);
        writer.Complete();
        Assert.True(output.Length > 4096);
        using var codec = OpenGif(output.ToArray());
        using var actual = DecodeFrame(codec, 0);
        Assert.Equal(expected, actual.Pixels);
    }

    /// <summary>Checks that captures with more than 256 colors stay sharp around neutral greys and cube colors.</summary>
    [Fact]
    public void QuantizesManyColorsToTheLocalPalette()
    {
        using var source = new SKBitmap(128, 40);
        for (int y = 0; y < source.Height; y++)
        {
            for (int x = 0; x < source.Width; x++)
            {
                source.SetPixel(x, y, new SKColor((byte)(x * 2), (byte)(y * 6), (byte)((x + y) * 2)));
            }
        }
        source.SetPixel(0, 0, new SKColor(128, 128, 128));
        source.SetPixel(127, 39, new SKColor(0, 102, 255));

        using var output = new MemoryStream();
        using var writer = new AnimatedGif(output);
        writer.AddFrame(EncodePng(source), 200);
        writer.Complete();
        using var codec = OpenGif(output.ToArray());
        using var actual = DecodeFrame(codec, 0);
        SKColor gray = actual.GetPixel(0, 0);
        Assert.InRange(gray.Red, 125, 131);
        Assert.Equal(gray.Red, gray.Green);
        Assert.Equal(gray.Red, gray.Blue);
        Assert.Equal(new SKColor(0, 102, 255), actual.GetPixel(127, 39));
        Assert.InRange(actual.Pixels.Distinct().Count(), 80, 256);
    }

    /// <summary>Rejects malformed data, incompatible canvas sizes and invalid encoder states.</summary>
    [Fact]
    public void InvalidFramesLeaveEarlierDataAndCanvasIntact()
    {
        using var readOnly = new MemoryStream([], writable: false);
        Assert.Throws<ArgumentException>(() => new AnimatedGif(readOnly));
        using var output = new MemoryStream();
        using var writer = new AnimatedGif(output);
        byte[] valid = CreateSolidPng(SKColors.Red);
        Assert.Throws<InvalidOperationException>(writer.Complete);
        Assert.Throws<ArgumentOutOfRangeException>(() => writer.AddFrame(valid, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => writer.AddFrame(valid, ushort.MaxValue * 10 + 1));
        Assert.Throws<InvalidDataException>(() => writer.AddFrame([1, 2, 3], 70));
        Assert.Throws<InvalidDataException>(() => writer.AddFrame(valid[..(valid.Length / 2)], 70));
        Assert.Throws<InvalidDataException>(() => writer.AddFrame(CreateSolidPng(SKColors.Red, 65_536, 1), 70));
        Assert.Equal(0, output.Length);

        writer.AddFrame(valid, 70);
        long end = output.Length;
        Assert.Throws<InvalidDataException>(() => writer.AddFrame(CreateSolidPng(SKColors.Blue, 38), 70));
        Assert.Equal(end, output.Position);
        writer.AddFrame(CreateSolidPng(SKColors.Blue), 80);
        writer.Complete();
        Assert.Throws<InvalidOperationException>(() => writer.AddFrame(valid, 70));
        using var codec = OpenGif(output.ToArray());
        Assert.Equal([70, 80], codec.FrameInfo.Select(frame => frame.Duration));
    }

    /// <summary>Verifies that early stop saves complete synthetic frames and keeps a last-frame PNG preview.</summary>
    [Fact]
    public async Task RegionRecordingEarlyStopProducesAReadableGif()
    {
        byte[] first = CreateSolidPng(SKColors.Purple);
        byte[] last = CreateSolidPng(SKColors.Cyan);
        int samples = 0;
        using var output = new MemoryStream();
        using var stop = new CancellationTokenSource();
        using var shutdown = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        byte[] preview = await RegionRecording.WriteAsync(output, token =>
        {
            if (++samples == 3)
            {
                stop.Cancel();
                token.ThrowIfCancellationRequested();
            }

            return Task.FromResult(samples == 1 ? first : last);
        }, 5, quality: -1, stop.Token, shutdown.Token, gif: true);

        Assert.Same(last, preview);
        Assert.Equal(0, output.Position);
        using var codec = OpenGif(output.ToArray());
        Assert.Equal(2, codec.FrameCount);
        Assert.All(codec.FrameInfo, frame => Assert.True(frame.Duration >= 190));
        using var firstFrame = DecodeFrame(codec, 0);
        using var lastFrame = DecodeFrame(codec, 1);
        Assert.Equal(SKColors.Purple, firstFrame.GetPixel(18, 12));
        Assert.Equal(SKColors.Cyan, lastFrame.GetPixel(18, 12));
    }

    /// <summary>Checks decoded GIF timings when a cancelled capture takes extra time to release its resources.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RegionRecordingExcludesCaptureCleanupFromPlayback(bool stopManually)
    {
        const int deadlineMs = 2_000;
        const int cleanupMs = 400;
        const int roundingMs = 10;
        byte[] frame = CreateSolidPng(SKColors.Red);
        int samples = 0;
        long firstFrameAt = 0;
        long manualStopAt = 0;
        using var output = new MemoryStream();
        using var stop = new CancellationTokenSource();
        using var shutdown = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var clock = Stopwatch.StartNew();

        await RegionRecording.WriteAsync(output, async token =>
        {
            samples++;
            if (samples == 1)
            {
                firstFrameAt = clock.ElapsedMilliseconds;
            }

            if (samples <= 2)
            {
                return frame;
            }

            if (stopManually)
            {
                stop.Cancel();
                manualStopAt = clock.ElapsedMilliseconds;
            }

            try
            {
                await Task.Delay(Timeout.Infinite, token);
            }
            finally
            {
                await Task.Delay(cleanupMs, shutdown.Token);
            }

            return frame;
        }, stopManually ? 5 : deadlineMs / 1_000, 90, stop.Token, shutdown.Token, gif: true);

        Assert.Equal(3, samples);
        using var codec = OpenGif(output.ToArray());
        Assert.Equal(2, codec.FrameCount);
        int playbackMs = codec.FrameInfo.Sum(frameInfo => frameInfo.Duration);
        long minimum = stopManually ? 380 : deadlineMs - firstFrameAt - roundingMs;
        long maximum = (stopManually ? manualStopAt : deadlineMs) + roundingMs;
        Assert.InRange(playbackMs, minimum, maximum);
    }

    /// <summary>Checks that shutdown before the next capture discards the pending first frame.</summary>
    [Fact]
    public async Task RegionRecordingShutdownDoesNotFinalizeGif()
    {
        byte[] frame = CreateSolidPng(SKColors.Red);
        int samples = 0;
        using var output = new MemoryStream();
        using var shutdown = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RegionRecording.WriteAsync(output, token =>
        {
            if (++samples == 2)
            {
                shutdown.Cancel();
                token.ThrowIfCancellationRequested();
            }

            return Task.FromResult(frame);
        }, 5, 90, CancellationToken.None, shutdown.Token, gif: true));

        Assert.Equal(2, samples);
        Assert.Equal(0, output.Length);
    }

    /// <summary>Checks that a cancelled or interrupted frame cannot be finalized and leaves ownership with the caller.</summary>
    [Fact]
    public void StopsWritingWhenCancelledWithinAFrame()
    {
        using var shutdown = new CancellationTokenSource();
        using var output = new CancelOnWriteStream(shutdown);
        using var writer = new AnimatedGif(output, shutdown.Token);
        byte[] frame = CreateSolidPng(SKColors.Red);
        Assert.Throws<OperationCanceledException>(() => writer.AddFrame(frame, 70));
        Assert.NotEqual(0, output.Length);
        Assert.Throws<InvalidOperationException>(writer.Complete);
        writer.Dispose();
        Assert.True(output.CanWrite);
        Assert.Throws<ObjectDisposedException>(writer.Complete);
    }

    /// <summary>Creates a synthetic solid-color PNG of the requested dimensions.</summary>
    private static byte[] CreateSolidPng(SKColor color, int width = 37, int height = 25)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(color);
        return EncodePng(bitmap);
    }

    /// <summary>Encodes a synthetic bitmap as an input PNG.</summary>
    private static byte[] EncodePng(SKBitmap bitmap)
    {
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }

    /// <summary>Opens the result using Skia's GIF decoder.</summary>
    private static SKCodec OpenGif(byte[] bytes)
    {
        var codec = Assert.IsType<SKCodec>(SKCodec.Create(new MemoryStream(bytes, writable: false)));
        Assert.Equal(SKEncodedImageFormat.Gif, codec.EncodedFormat);
        return codec;
    }

    /// <summary>Decodes one full frame into its own canvas.</summary>
    private static SKBitmap DecodeFrame(SKCodec codec, int index)
    {
        var info = codec.Info.WithColorType(SKColorType.Rgba8888).WithAlphaType(SKAlphaType.Opaque);
        var bitmap = new SKBitmap(info);
        Assert.Equal(SKCodecResult.Success, codec.GetPixels(info, bitmap.GetPixels(), bitmap.RowBytes, new SKCodecOptions(index)));
        return bitmap;
    }

    /// <summary>Requests shutdown after the encoder writes the GIF header to the output.</summary>
    private sealed class CancelOnWriteStream : MemoryStream
    {
        private readonly CancellationTokenSource _shutdown;

        /// <summary>Creates a stream that cancels the supplied recording token on its first write.</summary>
        internal CancelOnWriteStream(CancellationTokenSource shutdown) => _shutdown = shutdown;

        /// <summary>Commits bytes and signals a synthetic shutdown during encoding.</summary>
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            base.Write(buffer);
            _shutdown.Cancel();
        }
    }
}
