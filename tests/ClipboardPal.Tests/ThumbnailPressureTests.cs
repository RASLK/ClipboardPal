using Avalonia.Media.Imaging;
using SkiaSharp;

namespace ClipboardPal.Tests;

[Collection("Feedback rendering")]
public sealed class ThumbnailPressureTests
{
    /// <summary>Measures decoded bytes evicted under pressure, validates live ownership and refills after recovery.</summary>
    [Fact]
    public async Task PressureReclaimsLeastRecentlyUsedDecodedBytesUntilLoadRecovers()
    {
        const int Side = 64;
        const long ImageBytes = 4L * Side * Side;
        const int ImageCount = 8;
        var folder = Directory.CreateTempSubdirectory("clip-pressure-");
        try
        {
            using var source = new SKBitmap(Side, Side);
            source.Erase(SKColors.CornflowerBlue);
            using var png = source.Encode(SKEncodedImageFormat.Png, 100);
            var encoded = png.ToArray();
            var paths = Enumerable.Range(0, ImageCount).Select(index => Path.Combine(folder.FullName, $"{index}.png")).ToArray();
            foreach (var path in paths)
            {
                File.WriteAllBytes(path, encoded);
            }

            var session = HeadlessTestHost.For<FeedbackRenderTests.RenderApplication>();
            await session.Dispatch(() =>
            {
                var cache = new ThumbnailCache(ImageCount * ImageBytes);
                using var displayed = Assert.IsType<ThumbnailCache.Lease>(cache.Get(paths[0]));
                var images = new Bitmap[ImageCount];
                images[0] = displayed.Image;
                for (var index = 1; index < paths.Length; index++)
                {
                    using var lease = Assert.IsType<ThumbnailCache.Lease>(cache.Get(paths[index]));
                    images[index] = lease.Image;
                }

                using (var recentlyUsed = Assert.IsType<ThumbnailCache.Lease>(cache.Get(paths[1])))
                {
                    Assert.Same(images[1], recentlyUsed.Image);
                }

                var fullCacheBytes = cache.CachedBytes;
                Assert.Equal(ImageCount * ImageBytes, fullCacheBytes);
                cache.RefreshMemoryBudget(sampleIndex: 0, memoryLoadBytes: 100, highLoadThresholdBytes: 100);
                cache.RefreshMemoryBudget(sampleIndex: 9, memoryLoadBytes: 100, highLoadThresholdBytes: 0);
                Assert.Equal(fullCacheBytes, cache.CachedBytes);

                cache.RefreshMemoryBudget(sampleIndex: 10, memoryLoadBytes: 100, highLoadThresholdBytes: 100);
                Assert.Equal(6 * ImageBytes, fullCacheBytes - cache.CachedBytes);
                for (var index = 2; index < ImageCount - 1; index++)
                {
                    Assert.Null(images[index].Format);
                }

                using var visiblePixels = new MemoryStream();
                displayed.Image.Save(visiblePixels);
                Assert.True(visiblePixels.Length > 0);
                displayed.Dispose();
                Assert.Null(images[0].Format);

                using (var retained = Assert.IsType<ThumbnailCache.Lease>(cache.Get(paths[1])))
                {
                    Assert.Same(images[1], retained.Image);
                }

                cache.RefreshMemoryBudget(sampleIndex: 12, memoryLoadBytes: 86, highLoadThresholdBytes: 100);
                cache.RefreshMemoryBudget(sampleIndex: 12, memoryLoadBytes: 85, highLoadThresholdBytes: 100);
                cache.RefreshMemoryBudget(sampleIndex: 11, memoryLoadBytes: 80, highLoadThresholdBytes: 100);
                cache.RefreshMemoryBudget(sampleIndex: 13, memoryLoadBytes: 0, highLoadThresholdBytes: 100);
                using (var reloaded = Assert.IsType<ThumbnailCache.Lease>(cache.Get(paths[2])))
                {
                    Assert.NotSame(images[2], reloaded.Image);
                    Assert.Equal(2 * ImageBytes, cache.CachedBytes);
                }

                cache.RefreshMemoryBudget(sampleIndex: 14, memoryLoadBytes: 85, highLoadThresholdBytes: 100);
                foreach (var path in paths)
                {
                    using var lease = Assert.IsType<ThumbnailCache.Lease>(cache.Get(path));
                }

                Assert.Equal(fullCacheBytes, cache.CachedBytes);
            }, CancellationToken.None);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
