using System.Collections.Concurrent;
using System.Threading.Channels;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using SkiaSharp;

namespace ClipboardPal.Tests;

[Collection("Feedback rendering")]
public sealed class ThumbnailDispatchTests
{
    /// <summary>A paused dispatcher must not occupy the process-wide decoder slots after the pixels are ready.</summary>
    [Fact]
    public async Task UndeliveredThumbnailsDoNotPreventTheNextWindowFromLoading()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var folder = Directory.CreateTempSubdirectory("clip-thumbnail-delivery-");
        try
        {
            var files = new List<string>();
            using (var bitmap = new SKBitmap(1400, 960))
            {
                bitmap.Erase(SKColors.CadetBlue);
                using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
                for (var index = 0; index < 3; index++)
                {
                    var path = Path.Combine(folder.FullName, $"{index}.png");
                    await File.WriteAllBytesAsync(path, png.ToArray(), timeout.Token);
                    files.Add(path);
                }
            }

            var session = HeadlessTestHost.For<FeedbackRenderTests.RenderApplication>();
            await session.Dispatch(async () =>
            {
                // Force the first two requests to suspend and evict each entry before delivery.
                // A bitmap can stay alive at this point only through its pending display lease.
                using var start = new ManualResetEventSlim();
                var uncached = new ThumbnailCache(0);
                var decoded = new ConcurrentBag<Bitmap>();
                ThumbnailCache.Lease? Read(string path, CancellationToken token)
                {
                    start.Wait(timeout.Token);
                    var lease = uncached.Get(path, token);
                    if (lease is not null)
                    {
                        decoded.Add(lease.Image);
                    }
                    return lease;
                }
                var one = new ClipThumbnail { ReadThumbnail = Read };
                var two = new ClipThumbnail { ReadThumbnail = Read };
                var next = new ClipThumbnail();
                var first = new Window { Content = new StackPanel { Children = { one, two } } };
                var second = new Window { Content = next };
                var pending = new DeferredDelivery();
                var deliveries = new List<Action>();
                try
                {
                    first.Show();
                    var original = SynchronizationContext.Current;
                    try
                    {
                        SynchronizationContext.SetSynchronizationContext(pending);
                        one.ThumbnailPath = files[0];
                        two.ThumbnailPath = files[1];
                    }
                    finally
                    {
                        SynchronizationContext.SetSynchronizationContext(original);
                        start.Set();
                    }

                    // Hold callbacks for the first window without blocking the dispatcher for the next one.
                    deliveries.Add(await pending.Callbacks.Reader.ReadAsync(timeout.Token));
                    deliveries.Add(await pending.Callbacks.Reader.ReadAsync(timeout.Token));
                    Assert.Equal(2, decoded.Count);
                    Assert.All(decoded, image => Assert.NotNull(image.Format));
                    first.Close();
                    Assert.All(decoded, image => Assert.Null(image.Format));
                    second.Show();
                    next.ThumbnailPath = files[2];
                    using var limit = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
                    limit.CancelAfter(TimeSpan.FromSeconds(4));
                    while (next.Source is null)
                    {
                        await Task.Delay(10, limit.Token);
                    }
                    Assert.NotNull(next.Source);
                }
                finally
                {
                    if (first.IsVisible)
                    {
                        first.Close();
                    }
                    second.Close();
                    foreach (var deliver in deliveries)
                    {
                        deliver();
                    }
                }
                Assert.Null(one.Source);
                Assert.Null(two.Source);
            }, CancellationToken.None);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>Holds only the continuations registered during the first pair of requests.</summary>
    private sealed class DeferredDelivery : SynchronizationContext
    {
        internal Channel<Action> Callbacks { get; } = Channel.CreateUnbounded<Action>();

        /// <summary>Queues a callback for explicit execution on the original test dispatcher.</summary>
        /// <param name="callback">Continuation waiting to publish a decoded thumbnail</param>
        /// <param name="state">State passed to the continuation</param>
        public override void Post(SendOrPostCallback callback, object? state) =>
            Callbacks.Writer.TryWrite(() => callback(state));
    }
}
