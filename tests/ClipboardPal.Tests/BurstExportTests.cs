using ClipboardPal.Platform;
using SkiaSharp;

namespace ClipboardPal.Tests;

public sealed class BurstExportTests
{
    /// <summary>Decodes a trimmed range with adjacent and nonadjacent repetitions and variable delays.</summary>
    [Theory]
    [InlineData("GIF")]
    [InlineData("WebP")]
    public async Task AnimationRespectsTheSelectedTimeline(string format)
    {
        byte[] outside = MakePng(SKColors.Yellow);
        byte[] red = MakePng(SKColors.Red);
        byte[] blue = MakePng(SKColors.Blue);
        byte[] purple = MakePng(SKColors.Purple);
        byte[] cyan = MakePng(SKColors.Cyan);
        BurstFrame[] frames =
        [
            Frame(outside, 0), Frame(red, 350), Frame(red, 706), Frame(blue, 1_062),
            Frame(red, 1_568), Frame(outside, 1_903, 90)
        ];
        var rendered = new List<byte[]>();
        using var output = new MemoryStream();

        byte[] preview = await BurstExport.WriteAsync(output, frames, 1, 4, (png, _) =>
        {
            rendered.Add(png);
            return ReferenceEquals(png, red) ? purple : cyan;
        }, 100, format, null, default);

        Assert.Collection(rendered, png => Assert.Same(red, png), png => Assert.Same(red, png),
            png => Assert.Same(blue, png), png => Assert.Same(red, png));
        Assert.Same(purple, preview);
        Assert.Equal(0, output.Position);
        Assert.Equal(TimeSpan.FromMilliseconds(1_553), BurstExport.Duration(frames, 1, 4));
        using var codec = Assert.IsType<SKCodec>(SKCodec.Create(new MemoryStream(output.ToArray(), writable: false)));
        Assert.Equal(format == "GIF" ? SKEncodedImageFormat.Gif : SKEncodedImageFormat.Webp, codec.EncodedFormat);
        Assert.Equal(4, codec.FrameCount);
        Assert.Equal(-1, codec.RepetitionCount);
        int[] delays = format == "GIF" ? [360, 350, 510, 330] : [356, 356, 506, 335];
        Assert.Equal(delays, codec.FrameInfo.Select(frame => frame.Duration));
        SKColor[] colors = [SKColors.Purple, SKColors.Purple, SKColors.Cyan, SKColors.Purple];
        for (int index = 0; index < colors.Length; index++)
        {
            var alpha = format == "GIF" ? SKAlphaType.Opaque : SKAlphaType.Unpremul;
            var info = codec.Info.WithColorType(SKColorType.Rgba8888).WithAlphaType(alpha);
            using var bitmap = new SKBitmap(info);
            Assert.Equal(SKCodecResult.Success,
                codec.GetPixels(info, bitmap.GetPixels(), bitmap.RowBytes, new SKCodecOptions(index)));
            Assert.Equal(colors[index], bitmap.GetPixel(8, 8));
        }
    }

    /// <summary>Measures the actual terminal exposure and accepts legacy fixtures without that value.</summary>
    [Theory]
    [InlineData(126, 426)]
    [InlineData(0, 650)]
    public async Task AnimationKeepsTheTerminalExposure(int terminalMs, int expectedMs)
    {
        byte[] png = MakePng(SKColors.Red);
        BurstFrame[] frames = [Frame(png, 650), Frame(png, 950, terminalMs)];
        using var output = new MemoryStream();

        await BurstExport.WriteAsync(output, frames, 0, 1, (frame, _) => frame, 100, "WebP", null, default);

        Assert.Equal(TimeSpan.FromMilliseconds(expectedMs), BurstExport.Duration(frames, 0, 1));
        using var codec = Assert.IsType<SKCodec>(SKCodec.Create(new MemoryStream(output.ToArray(), writable: false)));
        Assert.Equal([300, expectedMs - 300], codec.FrameInfo.Select(frame => frame.Duration));
    }

    /// <summary>Keeps a sub-unit final exposure visible without adding a unit to the rounded total.</summary>
    [Theory]
    [InlineData("GIF", 10)]
    [InlineData("WebP", 1)]
    public async Task VeryShortTerminalExposureKeepsTheRoundedDuration(string format, int unitMs)
    {
        byte[] red = MakePng(SKColors.Red);
        byte[] blue = MakePng(SKColors.Blue);
        using var output = new MemoryStream();

        await BurstExport.WriteAsync(output, ShortTerminalExposure(red, blue), 0, 1, (frame, _) => frame,
            100, format, null, default);

        using var codec = Assert.IsType<SKCodec>(SKCodec.Create(new MemoryStream(output.ToArray(), writable: false)));
        Assert.Equal([400 - unitMs, unitMs], codec.FrameInfo.Select(frame => frame.Duration));
    }

    /// <summary>Rejects out-of-range indices and single-frame selections before rendering.</summary>
    [Theory]
    [InlineData(-1, 1)]
    [InlineData(0, 0)]
    [InlineData(1, 0)]
    [InlineData(0, 2)]
    public async Task InvalidRangesDoNotWrite(int first, int last)
    {
        using var output = new MemoryStream();
        BurstFrame[] frames = [Frame([], 0), Frame([], 350)];
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => BurstExport.WriteAsync(output, frames, first, last,
            (_, _) => throw new InvalidOperationException(), 100, "GIF", null, default));
        Assert.Empty(output.ToArray());
    }

    /// <summary>Validates timestamps, the next boundary and the upper bound before starting an encoder.</summary>
    [Theory]
    [InlineData(350, 0, 700, 0, 1)]
    [InlineData(0, 350, 350, 0, 1)]
    [InlineData(0, 350, 700, -1, 2)]
    [InlineData(0, 350, 6_000, 0, 1)]
    public async Task InvalidTimelinesDoNotWrite(int firstMs, int secondMs, int thirdMs, int tailMs, int last)
    {
        using var output = new MemoryStream();
        BurstFrame[] frames = [Frame([], firstMs), Frame([], secondMs), Frame([], thirdMs, tailMs)];
        await Assert.ThrowsAsync<InvalidDataException>(() => BurstExport.WriteAsync(output, frames, 0, last,
            (_, _) => throw new InvalidOperationException(), 100, "WebP", null, default));
        Assert.Empty(output.ToArray());
    }

    /// <summary>Stops before publishing a rendered frame and never renders the rest of the selection.</summary>
    [Theory]
    [InlineData("GIF")]
    [InlineData("WebP")]
    public async Task CancellationDiscardsAnInFlightRender(string format)
    {
        byte[] png = MakePng(SKColors.Red);
        using var output = new MemoryStream();
        using var cancellation = new CancellationTokenSource();
        BurstFrame[] frames = [Frame(png, 0), Frame(png, 350)];
        int renders = 0;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => BurstExport.WriteAsync(output, frames, 0, 1,
            (frame, token) =>
            {
                Assert.Equal(cancellation.Token, token);
                renders++;
                cancellation.Cancel();
                return frame;
            }, 100, format, null, cancellation.Token));
        Assert.Equal(1, renders);
        Assert.Empty(output.ToArray());
    }

    /// <summary>Uses the chosen animation writer's validation after rendering.</summary>
    [Theory]
    [InlineData("GIF", false)]
    [InlineData("GIF", true)]
    [InlineData("WebP", false)]
    [InlineData("WebP", true)]
    public async Task InvalidRenderedFrameFails(string format, bool changeDimensions)
    {
        byte[] png = MakePng(SKColors.Red);
        byte[] invalid = changeDimensions ? MakePng(SKColors.Red, 17) : [1, 2, 3];
        using var output = new MemoryStream();
        BurstFrame[] frames = [Frame(png, 0), Frame(invalid, 350)];
        await Assert.ThrowsAsync<InvalidDataException>(() => BurstExport.WriteAsync(output, frames, 0, 1,
            (frame, _) => frame, 100, format, null, default));
    }

    /// <summary>Refuses an unavailable MP4 configuration before rendering and keeps the selected format.</summary>
    [Fact]
    public async Task Mp4RequiresAnExplicitExecutable()
    {
        using var output = new MemoryStream();
        BurstFrame[] frames = [Frame([], 0), Frame([], 350)];
        var error = await Assert.ThrowsAsync<Mp4EncodingException>(() => BurstExport.WriteAsync(output, frames, 0, 1,
            (_, _) => throw new InvalidOperationException(), 100, "MP4", null, default));
        Assert.Equal(Mp4EncodingFailure.MissingConfiguration, error.Failure);
        Assert.Empty(output.ToArray());
    }

    /// <summary>Creates synthetic pixels for the animation decoders.</summary>
    internal static byte[] MakePng(SKColor color, int width = 16)
    {
        using var bitmap = new SKBitmap(width, 16);
        bitmap.Erase(color);
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }

    /// <summary>Builds a synthetic captured instant on the supplied clock.</summary>
    internal static BurstFrame Frame(byte[] png, int elapsedMs, int terminalMs = 0) =>
        new(png, TimeSpan.FromMilliseconds(elapsedMs)) { Duration = TimeSpan.FromMilliseconds(terminalMs) };

    /// <summary>Creates a range ending just before a timing boundary with a fraction of a millisecond left.</summary>
    internal static BurstFrame[] ShortTerminalExposure(byte[] first, byte[] last) =>
        [Frame(first, 0), new BurstFrame(last, TimeSpan.FromTicks(3_999_000)) { Duration = TimeSpan.FromTicks(500) }];
}
