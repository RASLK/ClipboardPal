using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using SkiaSharp;

namespace ClipboardPal.Tests;

[Collection("Feedback rendering")]
public sealed class ThumbnailTests
{
    /// <summary>Exercises rapid recycling, invalid files and detachment under the headless renderer.</summary>
    [Fact]
    public async Task RecycledImageDisplaysOnlyTheLastPathAndClearsOnMissingData()
    {
        var session = HeadlessTestHost.For<FeedbackRenderTests.RenderApplication>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var folder = Directory.CreateTempSubdirectory("clip-thumbs-");
        var cache = new ThumbnailCache(0);
        var readers = new List<Task>();
        var closing = false;
        try
        {
            var red = CreatePng(
                folder: folder,
                name: "old",
                color: SKColors.Red,
                width: 1400,
                height: 900);
            var blue = CreatePng(
                folder: folder,
                name: "new",
                color: SKColors.Blue,
                width: 90,
                height: 1800);
            var bad = Path.Combine(folder.FullName, "invalid.png");
            await File.WriteAllTextAsync(bad, "not a PNG", timeout.Token);
            await session.Dispatch<bool>(async () =>
            {
                var image = new ClipThumbnail { ThumbnailPath = red, ReadThumbnail = Read };
                var published = new TaskCompletionSource<Bitmap>(TaskCreationOptions.RunContinuationsAsynchronously);
                image.PropertyChanged += (_, change) =>
                {
                    if (change.Property == Image.SourceProperty && image.ThumbnailPath == blue && image.Source is Bitmap source)
                    {
                        published.TrySetResult(source);
                    }
                };
                var window = new Window { Width = 160, Height = 200, Content = image };
                window.Show();
                try
                {
                    for (int i = 0; i < 10; i++)
                    {
                        image.ThumbnailPath = bad;
                        image.ThumbnailPath = red;
                    }
                    image.ThumbnailPath = blue;
                    var final = await published.Task.WaitAsync(timeout.Token);
                    Assert.Same(final, image.Source);
                    Assert.Equal(new PixelSize(20, 400), final.PixelSize);
                    using var output = new MemoryStream();
                    final.Save(output);
                    using var pixels = SKBitmap.Decode(output.ToArray());
                    Assert.Equal(SKColors.Blue, pixels.GetPixel(10, 100));
                    image.ThumbnailPath = bad;
                    Assert.Null(image.Source);
                    image.ThumbnailPath = red;
                    window.Content = null;
                    window.UpdateLayout();
                    Assert.Null(image.Source);
                }
                finally
                {
                    window.Close();
                }
                return true;
            }, CancellationToken.None);
        }
        finally
        {
            lock (readers)
            {
                closing = true;
            }
            await Task.WhenAll(readers).WaitAsync(TimeSpan.FromSeconds(5));
            folder.Delete(recursive: true);
        }

        /// <summary>Tracks active readers and prevents late decoder calls from reopening a fixture at teardown.</summary>
        /// <param name="path">Fixture image requested by the card</param>
        /// <param name="token">Token cancelled when the request is superseded or the card detaches</param>
        /// <returns>The display lease, or null once teardown has begun</returns>
        ThumbnailCache.Lease? Read(string path, CancellationToken token)
        {
            var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (readers)
            {
                if (closing)
                {
                    return null;
                }
                readers.Add(completed.Task);
            }
            try
            {
                return cache.Get(path, token);
            }
            finally
            {
                completed.SetResult();
            }
        }
    }

    /// <summary>A thumbnail read must allow history cleanup to remove its source file during decoding.</summary>
    [Fact]
    public async Task SourceFileCanBeDeletedDuringThumbnailDecode()
    {
        var session = HeadlessTestHost.For<FeedbackRenderTests.RenderApplication>();
        var folder = Directory.CreateTempSubdirectory("clip-retired-thumbnail-");
        try
        {
            var path = CreatePng(
                folder: folder,
                name: "retired",
                color: SKColors.Red,
                width: 64,
                height: 32);
            await session.Dispatch(() =>
            {
                var cache = new ThumbnailCache(0, (stream, size, token) =>
                {
                    File.Delete(path);
                    return ImagePreview.Decode(stream, size, token);
                });
                using var lease = Assert.IsType<ThumbnailCache.Lease>(cache.Get(path));
                Assert.Equal(new PixelSize(64, 32), lease.Image.PixelSize);
                Assert.False(File.Exists(path));
            }, CancellationToken.None);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>Keeps narrow valid images readable in both orientations even when the scaled short side is below one pixel.</summary>
    /// <param name="width">The source image width in pixels</param>
    /// <param name="height">The source image height in pixels</param>
    /// <param name="previewWidth">The expected nonzero thumbnail width</param>
    /// <param name="previewHeight">The expected nonzero thumbnail height</param>
    [Theory]
    [InlineData(1, 600, 1, 400)]
    [InlineData(600, 1, 400, 1)]
    public async Task ThinCaptureProducesABoundedThumbnail(int width, int height, int previewWidth, int previewHeight)
    {
        var session = HeadlessTestHost.For<FeedbackRenderTests.RenderApplication>();
        var folder = Directory.CreateTempSubdirectory("clip-thin-asset-");
        try
        {
            var path = CreatePng(
                folder: folder,
                name: "thin",
                color: SKColors.BlueViolet,
                width: width,
                height: height);
            await session.Dispatch(() =>
            {
                // A zero budget checks the returned lease without leaving native pixels in the fixture cache.
                var cache = new ThumbnailCache(0);
                using var lease = Assert.IsType<ThumbnailCache.Lease>(cache.Get(path));
                Assert.Equal(new PixelSize(previewWidth, previewHeight), lease.Image.PixelSize);
                using var encoded = new MemoryStream();
                lease.Image.Save(encoded);
                using var pixels = SKBitmap.Decode(encoded.ToArray());
                Assert.Equal(SKColors.BlueViolet, pixels.GetPixel(previewWidth / 2, previewHeight / 2));
            }, CancellationToken.None);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>Checks that recycling the last card lets LRU eviction release the native image immediately.</summary>
    [Fact]
    public async Task EvictionDisposesAThumbnailThatNoCardKeeps()
    {
        var session = HeadlessTestHost.For<FeedbackRenderTests.RenderApplication>();
        var folder = Directory.CreateTempSubdirectory("clip-release-");
        try
        {
            var oldPath = CreatePng(
                folder: folder,
                name: "old",
                color: SKColors.Red,
                width: 64,
                height: 64);
            var nextPath = CreatePng(
                folder: folder,
                name: "next",
                color: SKColors.Blue,
                width: 64,
                height: 64);
            await session.Dispatch(() =>
            {
                var cache = new ThumbnailCache(64 * 64 * 4);
                var lease = Assert.IsType<ThumbnailCache.Lease>(cache.Get(oldPath));
                var discarded = lease.Image;
                lease.Dispose();
                Assert.Equal(new PixelSize(64, 64), discarded.PixelSize);
                Assert.NotNull(discarded.Format);

                using var replacement = cache.Get(nextPath);
                Assert.NotNull(replacement);
                Assert.Null(discarded.Format);
            }, CancellationToken.None);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>Checks that eviction preserves outstanding references and disposes the last released bitmap.</summary>
    [Fact]
    public async Task DecodedByteBudgetEvictsLeastRecentlyUsedButLeavesDisplayedImageReadable()
    {
        var session = HeadlessTestHost.For<FeedbackRenderTests.RenderApplication>();
        var folder = Directory.CreateTempSubdirectory("clip-cache-");
        try
        {
            var a = CreatePng(
                folder: folder,
                name: "a",
                color: SKColors.Red,
                width: 64,
                height: 64);
            var b = CreatePng(
                folder: folder,
                name: "b",
                color: SKColors.Green,
                width: 64,
                height: 64);
            var c = CreatePng(
                folder: folder,
                name: "c",
                color: SKColors.Blue,
                width: 64,
                height: 64);
            await session.Dispatch(() =>
            {
                var cache = new ThumbnailCache(2 * 64 * 64 * 4);
                using var first = cache.Get(a);
                using var old = cache.Get(b);
                using var firstHit = cache.Get(a);
                Assert.Same(first?.Image, firstHit?.Image);
                using var third = cache.Get(c);
                using var anotherFirstHit = cache.Get(a);
                Assert.Same(first?.Image, anotherFirstHit?.Image);
                using var reloaded = cache.Get(b);
                Assert.NotNull(old);
                var evictedBitmap = old.Image;
                Assert.NotSame(evictedBitmap, reloaded?.Image);
                using var bytes = new MemoryStream();
                evictedBitmap.Save(bytes);
                Assert.True(bytes.Length > 0);
                old.Dispose();
                Assert.Null(evictedBitmap.Format);
            }, CancellationToken.None);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>Writes an isolated solid-color PNG whose displayed dimensions and pixels are known.</summary>
    /// <param name="folder">Temporary directory owned by this test</param>
    /// <param name="name">Filename stem within the test directory</param>
    /// <param name="color">Fill color used for the pixel assertion</param>
    /// <param name="width">Source width in pixels</param>
    /// <param name="height">Source height in pixels</param>
    /// <returns>Path to the encoded image</returns>
    private static string CreatePng(DirectoryInfo folder, string name, SKColor color, int width, int height)
    {
        var path = Path.Combine(folder.FullName, name + ".png");
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(color);
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path, png.ToArray());
        return path;
    }
}
