using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using ClipboardPal.Core.Services;
using SkiaSharp;

namespace ClipboardPal.Tests;

[Collection("Feedback rendering")]
public sealed class ImageComparisonLoaderTests
{
    /// <summary>Never reports equal pictures from a static fallback frame or after losing low channel bits.</summary>
    [Fact]
    public async Task AnimationAndHighDepthRequireALosslessRepresentation()
    {
        using var files = new SavedPictures();
        var wide = files.Write(RawPng(1, 1, [0, 1, 0, 0, 0, 0, 0, 255, 255], CompressionLevel.Optimal, 16));
        var different = files.Write(RawPng(1, 1, [0, 1, 1, 0, 0, 0, 0, 255, 255], CompressionLevel.Optimal, 16));
        var animated = files.Write(RawPng(1, 1, [0, 0, 0, 0, 255], CompressionLevel.Optimal, animated: true));
        await Assert.ThrowsAsync<NotSupportedException>(() => ImageComparisonLoader.LoadAsync(wide, different, default));
        await Assert.ThrowsAsync<NotSupportedException>(() => ImageComparisonLoader.LoadAsync(animated, animated, default));
    }

    /// <summary>Checks exact comparison across PNG encodings, including invisible straight-alpha differences.</summary>
    [Fact]
    public async Task EncodedBytesDoNotDefineEquality()
    {
        var session = HeadlessTestHost.For<FeedbackRenderTests.RenderApplication>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var files = new SavedPictures();
        // The first byte is the PNG row filter, followed by two RGBA pixels.
        byte[] original = [0, 80, 81, 82, 0, 120, 121, 122, 1];
        byte[] changed = [0, 80, 82, 82, 0, 120, 121, 123, 1];
        var first = files.Write(RawPng(2, 1, original, CompressionLevel.NoCompression));
        var same = files.Write(RawPng(2, 1, original, CompressionLevel.Optimal));
        var second = files.Write(RawPng(2, 1, changed, CompressionLevel.Optimal));

        await session.Dispatch<bool>(async () =>
        {
            using var identical = await ImageComparisonLoader.LoadAsync(first, same, timeout.Token);
            Assert.Equal(0L, identical.ChangedPixels);
            Assert.Null(identical.Difference);

            using var distinct = await ImageComparisonLoader.LoadAsync(first, second, timeout.Token);
            Assert.Equal(2L, distinct.ChangedPixels);
            Assert.Equal(new PixelSize(2, 1), Assert.IsType<Bitmap>(distinct.Difference).PixelSize);
            distinct.Dispose();
            return true;
        }, timeout.Token);
    }

    /// <summary>Checks selection order and that a single original change stays visible in a reduced map.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SingleChangeRemainsHighlightedOnDarkAndLightImages(bool light)
    {
        var session = HeadlessTestHost.For<FeedbackRenderTests.RenderApplication>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var files = new SavedPictures();
        var background = light ? SKColors.White : SKColors.Black;
        var replacement = light ? SKColors.Black : SKColors.White;
        var first = files.Write(SkiaPng(3200, 1800, background));
        var second = files.Write(SkiaPng(3200, 1800, background, replacement));

        await session.Dispatch<bool>(async () =>
        {
            using var result = await ImageComparisonLoader.LoadAsync(first, second, timeout.Token);
            Assert.Equal((3200, 1800, 3200, 1800),
                (result.FirstWidth, result.FirstHeight, result.SecondWidth, result.SecondHeight));
            Assert.Equal(new PixelSize(1600, 900), result.First.PixelSize);
            Assert.Equal(new PixelSize(1600, 900), result.Second.PixelSize);
            Assert.Equal(1L, result.ChangedPixels);
            using var map = ReadPreview(Assert.IsType<Bitmap>(result.Difference));
            Assert.Equal(new SKColor(255, 225, 0), map.GetPixel(1599, 899));
            var original = map.GetPixel(10, 10);
            Assert.Equal(original.Red, original.Green);
            Assert.Equal(original.Green, original.Blue);
            Assert.InRange(original.Red, 24, 109);
            return true;
        }, timeout.Token);
    }

    /// <summary>Returns both ordered previews with their original dimensions when their sizes differ.</summary>
    [Fact]
    public async Task UnequalDimensionsHaveNoDifferenceMap()
    {
        var session = HeadlessTestHost.For<FeedbackRenderTests.RenderApplication>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var files = new SavedPictures();
        var first = files.Write(SkiaPng(4, 1, SKColors.Blue));
        var second = files.Write(SkiaPng(1, 4, SKColors.Red));

        await session.Dispatch<bool>(async () =>
        {
            using var output = await ImageComparisonLoader.LoadAsync(first, second, timeout.Token);
            Assert.Equal((4, 1, 1, 4), (output.FirstWidth, output.FirstHeight, output.SecondWidth, output.SecondHeight));
            Assert.Equal(-1L, output.ChangedPixels);
            Assert.Null(output.Difference);
            using var left = ReadPreview(output.First);
            using var right = ReadPreview(output.Second);
            Assert.Equal(SKColors.Blue, left.GetPixel(0, 0));
            Assert.Equal(SKColors.Red, right.GetPixel(0, 0));
            return true;
        }, timeout.Token);
    }

    /// <summary>Rejects corrupt or missing sources and releases the worker slot for the next pair.</summary>
    [Fact]
    public async Task BadSecondPictureReleasesSlotForRetry()
    {
        var session = HeadlessTestHost.For<FeedbackRenderTests.RenderApplication>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var files = new SavedPictures();
        var png = SkiaPng(2, 2, SKColors.Cyan);
        var good = files.Write(png);
        var truncated = files.Write(png[..^12]);
        png[^1] ^= 1;
        var badCrc = files.Write(png);
        var removed = files.Write(png);
        File.Delete(removed);

        await session.Dispatch<bool>(async () =>
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => ImageComparisonLoader.LoadAsync(good, truncated, timeout.Token));
            await Assert.ThrowsAsync<InvalidDataException>(() => ImageComparisonLoader.LoadAsync(good, badCrc, timeout.Token));
            await Assert.ThrowsAsync<FileNotFoundException>(() => ImageComparisonLoader.LoadAsync(good, removed, timeout.Token));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                ImageComparisonLoader.LoadAsync(good, good, new CancellationToken(canceled: true)));
            using var output = await ImageComparisonLoader.LoadAsync(good, good, timeout.Token);
            Assert.Equal(0L, output.ChangedPixels);
            return true;
        }, timeout.Token);
    }

    /// <summary>Rejects traversal, network names and files outside the saved pictures directory.</summary>
    [Fact]
    public async Task RestrictsInputsToDirectManagedPngFiles()
    {
        using var files = new SavedPictures();
        var png = SkiaPng(2, 2, SKColors.Cyan);
        var good = files.Write(png);
        var wrongExtension = files.Write(png, ".jpg");
        var fakePng = files.Write(new byte[24]);
        var traversal = Path.Combine(AppDataPaths.ImagesDirectory, "..", "images", Path.GetFileName(good));
        var sibling = Path.Combine(AppDataPaths.Root, Path.GetFileName(good));

        await Assert.ThrowsAsync<IOException>(() => ImageComparisonLoader.LoadAsync(good, sibling, default));
        await Assert.ThrowsAsync<IOException>(() => ImageComparisonLoader.LoadAsync(good, traversal, default));
        await Assert.ThrowsAsync<IOException>(() => ImageComparisonLoader.LoadAsync(good, @"\\invalid\pictures\image.png", default));
        await Assert.ThrowsAsync<InvalidDataException>(() => ImageComparisonLoader.LoadAsync(good, wrongExtension, default));
        await Assert.ThrowsAsync<InvalidDataException>(() => ImageComparisonLoader.LoadAsync(good, fakePng, default));
    }

    /// <summary>Rejects a symbolic link even when it targets a valid managed PNG.</summary>
    [Fact]
    public async Task RejectsLinkedPicturesWhereSymlinksAreSupported()
    {
        // Windows agents may not grant their test process permission to create symlinks.
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var files = new SavedPictures();
        var target = files.Write(SkiaPng(2, 2, SKColors.Red));
        var link = files.Reserve();
        File.CreateSymbolicLink(link, target);

        await Assert.ThrowsAsync<IOException>(() => ImageComparisonLoader.LoadAsync(target, link, default));
    }

    /// <summary>Declines a valid, oversized PNG header before allocating a decoded surface.</summary>
    [Fact]
    public async Task PixelLimitIsCheckedBeforeDecoding()
    {
        using var files = new SavedPictures();
        var good = files.Write(SkiaPng(2, 2, SKColors.Red));
        var huge = files.Write(RawPng(6000, 6000, [0, 1, 2, 3, 4], CompressionLevel.Optimal));
        await Assert.ThrowsAsync<ImageComparisonLimitException>(() => ImageComparisonLoader.LoadAsync(good, huge, default));
    }

    /// <summary>Measures one synthetic Retina pair only when an aggregate output directory is configured.</summary>
    [Fact]
    public async Task OptionalRetinaPairMetrics()
    {
        var directory = Environment.GetEnvironmentVariable("CLIPBOARDPAL_COMPARE_SAMPLE_DIR");
        if (string.IsNullOrWhiteSpace(directory))
        {
            return;
        }

        var session = HeadlessTestHost.For<FeedbackRenderTests.RenderApplication>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var files = new SavedPictures();
        const int width = 3456;
        const int height = 2234;
        var first = files.Write(SkiaPng(width, height, SKColors.DarkSlateBlue));
        var second = files.Write(SkiaPng(width, height, SKColors.DarkSlateBlue, SKColors.White));
        var measurement = await session.Dispatch<string>(async () =>
        {
            using var process = Process.GetCurrentProcess();
            var baseline = WorkingSet(process);
            var peak = baseline;
            var start = Stopwatch.GetTimestamp();
            var loading = ImageComparisonLoader.LoadAsync(first, second, timeout.Token);
            while (!loading.IsCompleted)
            {
                await Task.WhenAny(loading, Task.Delay(10, timeout.Token));
                peak = Math.Max(peak, WorkingSet(process));
            }

            using var result = await loading;
            var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            var retained = WorkingSet(process);
            var previewSize = result.First.PixelSize;
            Assert.Equal(1L, result.ChangedPixels);
            Assert.Equal(previewSize, Assert.IsType<Bitmap>(result.Difference).PixelSize);
            Assert.Equal(previewSize, result.Second.PixelSize);
            return FormattableString.Invariant(
                $"{width},{height},{elapsed:F3},{8L * width * height},{12L * previewSize.Width * previewSize.Height},{baseline},{retained},{Math.Max(peak, retained)}");
        }, timeout.Token);

        using var report = new FileStream(Path.Combine(directory, "image-comparison.csv"), FileMode.CreateNew, FileAccess.Write);
        using var writer = new StreamWriter(report);
        await writer.WriteLineAsync("width,height,elapsed_ms,decoded_pair_bgra_bytes,retained_preview_bgra_bytes,baseline_working_set_bytes,ready_working_set_bytes,sampled_peak_working_set_bytes");
        await writer.WriteLineAsync(measurement);
    }

    /// <summary>Samples the process's resident working set, including native allocations.</summary>
    private static long WorkingSet(Process process)
    {
        process.Refresh();
        return process.WorkingSet64;
    }

    /// <summary>Creates a synthetic Skia screenshot, optionally flipping its last pixel.</summary>
    private static byte[] SkiaPng(int width, int height, SKColor background, SKColor? replacement = null)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(background);
        if (replacement is { } color)
        {
            bitmap.SetPixel(width - 1, height - 1, color);
        }

        using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }

    /// <summary>Encodes known unassociated RGBA bytes without Skia normalizing transparent colors in the fixture.</summary>
    private static byte[] RawPng(int width, int height, byte[] scanlines, CompressionLevel compression, byte bitDepth = 8, bool animated = false)
    {
        using var png = new MemoryStream();
        png.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = bitDepth;
        header[9] = 6;
        AppendChunk(png, "IHDR"u8, header);
        if (animated)
        {
            AppendChunk(png, "acTL"u8, [0, 0, 0, 1, 0, 0, 0, 0]);
        }
        using var payload = new MemoryStream();
        using (var zlib = new ZLibStream(payload, compression, leaveOpen: true))
        {
            zlib.Write(scanlines);
        }

        AppendChunk(png, "IDAT"u8, payload.ToArray());
        AppendChunk(png, "IEND"u8, []);
        return png.ToArray();
    }

    /// <summary>Writes a complete PNG chunk with a checksum calculated over its name and payload.</summary>
    private static void AppendChunk(Stream png, ReadOnlySpan<byte> name, ReadOnlySpan<byte> payload)
    {
        Span<byte> word = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(word, payload.Length);
        png.Write(word);
        png.Write(name);
        png.Write(payload);
        var crc = Crc32(Crc32(uint.MaxValue, name), payload);
        BinaryPrimitives.WriteUInt32BigEndian(word, ~crc);
        png.Write(word);
    }

    /// <summary>Calculates the standard PNG checksum for a small synthetic chunk.</summary>
    private static uint Crc32(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (var value in data)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc >> 1) ^ ((crc & 1) == 1 ? 0xedb88320u : 0);
            }
        }

        return crc;
    }

    /// <summary>Reads actual preview pixels from Avalonia's result after the loader releases its originals.</summary>
    private static SKBitmap ReadPreview(Bitmap preview)
    {
        using var png = new MemoryStream();
        preview.Save(png);
        return SKBitmap.Decode(png.ToArray());
    }

    private sealed class SavedPictures : IDisposable
    {
        private readonly List<string> _paths = [];

        /// <summary>Confines all fixtures to the test assembly's temporary profile.</summary>
        internal SavedPictures()
        {
            Assert.Equal(Environment.GetEnvironmentVariable("CLIPBOARDPAL_DATA_DIR"), AppDataPaths.Root);
            Directory.CreateDirectory(AppDataPaths.ImagesDirectory);
        }

        /// <summary>Reserves a unique fixture name directly in the managed images directory.</summary>
        internal string Reserve(string extension = ".png")
        {
            var path = Path.Combine(AppDataPaths.ImagesDirectory, $"comparison-{Guid.NewGuid():N}{extension}");
            _paths.Add(path);
            return path;
        }

        /// <summary>Writes supplied synthetic bytes to a managed fixture path.</summary>
        internal string Write(byte[] bytes, string extension = ".png")
        {
            var path = Reserve(extension);
            File.WriteAllBytes(path, bytes);
            return path;
        }

        /// <summary>Removes the fixture files without touching other tests' shared profile state.</summary>
        public void Dispose()
        {
            foreach (var path in _paths)
            {
                File.Delete(path);
            }
        }
    }
}
