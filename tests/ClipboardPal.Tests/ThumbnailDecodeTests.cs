using Avalonia.Media.Imaging;
using SkiaSharp;

namespace ClipboardPal.Tests;

[Collection("Feedback rendering")]
public sealed class ThumbnailDecodeTests
{
    /// <summary>Keeps the same dimensions, pixel format and pixels as the Avalonia preview path.</summary>
    [Theory]
    [InlineData(3072, 1537, SKAlphaType.Premul)]
    [InlineData(1537, 3072, SKAlphaType.Opaque)]
    [InlineData(65_536, 128, SKAlphaType.Premul)]
    [InlineData(128, 65_536, SKAlphaType.Opaque)]
    public async Task StreamedPngMatchesOriginalThumbnail(int width, int height, SKAlphaType alpha)
    {
        var png = CreatePng(width, height, alpha);
        var session = HeadlessTestHost.For<FeedbackRenderTests.RenderApplication>();
        await session.Dispatch(() =>
        {
            using var input = new MemoryStream(png);
            using var expected = Assert.IsType<Bitmap>(ImagePreview.Decode(input, 400));
            input.Position = 0;
            using var actual = Assert.IsType<Bitmap>(ImagePreview.DecodeThumbnail(input, 400, CancellationToken.None));
            Assert.Equal(expected.PixelSize, actual.PixelSize);
            Assert.Equal(expected.Format, actual.Format);
            Assert.Equal(expected.AlphaFormat, actual.AlphaFormat);
            Assert.Equal(expected.Dpi, actual.Dpi);
            using var expectedPixels = ReadPixels(expected);
            using var actualPixels = ReadPixels(actual);
            Assert.Equal(expectedPixels.Pixels, actualPixels.Pixels);
        }, CancellationToken.None);
    }

    /// <summary>Keeps the legacy decoder's outcome when the PNG payload ends unexpectedly.</summary>
    [Fact]
    public async Task TruncatedLargePngMatchesOriginalDecoder()
    {
        var png = CreatePng(3072, 1537, SKAlphaType.Premul);
        var session = HeadlessTestHost.For<FeedbackRenderTests.RenderApplication>();
        await session.Dispatch(() =>
        {
            using var input = new MemoryStream(png, 0, png.Length / 2);
            Bitmap? original = null;
            var failure = Record.Exception(() => { original = ImagePreview.Decode(input, 400); });
            using var expected = original;
            input.Position = 0;
            if (failure is not null)
            {
                Assert.IsType<ArgumentException>(failure);
                Assert.Throws<ArgumentException>(() =>
                {
                    using var unexpected = ImagePreview.DecodeThumbnail(input, 400, CancellationToken.None);
                });
                return;
            }

            using var actual = Assert.IsType<Bitmap>(ImagePreview.DecodeThumbnail(input, 400, CancellationToken.None));
            using var expectedPixels = ReadPixels(Assert.IsType<Bitmap>(expected));
            using var actualPixels = ReadPixels(actual);
            Assert.Equal(expectedPixels.Pixels, actualPixels.Pixels);
        }, CancellationToken.None);
    }

    /// <summary>Aborts a read after the PNG header and confirms that a new request can acquire the decoder.</summary>
    [Theory]
    [InlineData(3072, 1537)]
    [InlineData(65_536, 128)]
    public async Task CancellationDuringPngPayloadLeavesTheDecoderAvailable(int width, int height)
    {
        var png = CreatePng(width, height, SKAlphaType.Premul);
        var session = HeadlessTestHost.For<FeedbackRenderTests.RenderApplication>();
        await session.Dispatch(() =>
        {
            using var cancellation = new CancellationTokenSource();
            using var input = new ObservedPng(png, cancellation.Cancel);
            var failure = Assert.Throws<OperationCanceledException>(() =>
                ImagePreview.DecodeThumbnail(input, 400, cancellation.Token));
            Assert.Equal(cancellation.Token, failure.CancellationToken);
            Assert.InRange(input.Position, 1024, png.Length - 1);
            using var retry = new MemoryStream(png);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var decoded = Assert.IsType<Bitmap>(ImagePreview.DecodeThumbnail(retry, 400, timeout.Token));
            Assert.Equal(400, decoded.PixelSize.Width);
        }, CancellationToken.None);
    }

    /// <summary>Releases a canceled waiter before the active large PNG finishes consuming its payload.</summary>
    [Fact]
    public async Task WaitingLargePngCanCancelWithoutReadingPixels()
    {
        var png = CreatePng(3072, 1537, SKAlphaType.Premul);
        var thinPng = CreatePng(65_536, 128, SKAlphaType.Premul);
        var session = HeadlessTestHost.For<FeedbackRenderTests.RenderApplication>();
        await session.Dispatch(async () =>
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var heldInPayload = new ManualResetEventSlim();
            using var finishDecode = new ManualResetEventSlim();
            using var activeInput = new ObservedPng(png, () =>
            {
                heldInPayload.Set();
                finishDecode.Wait(TimeSpan.FromSeconds(10));
            });
            var active = Task.Run(() => ImagePreview.DecodeThumbnail(activeInput, 400, timeout.Token), timeout.Token);
            try
            {
                heldInPayload.Wait(timeout.Token);
                using var waiting = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
                var headerRead = new TaskCompletionSource<Thread>(TaskCreationOptions.RunContinuationsAsynchronously);
                using var waitingInput = new ObservedPng(thinPng, () => { }, () => headerRead.TrySetResult(Thread.CurrentThread));
                var queued = Task.Factory.StartNew(() => ImagePreview.DecodeThumbnail(waitingInput, 400, waiting.Token),
                    waiting.Token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                try
                {
                    var worker = await headerRead.Task.WaitAsync(timeout.Token);
                    // This dedicated worker has only the memory stream and the decoder. Wait for
                    // it to block after probing the header, so cancellation exercises the semaphore.
                    while ((worker.ThreadState & ThreadState.WaitSleepJoin) == 0)
                    {
                        Assert.False(queued.IsCompleted);
                        await Task.Delay(1, timeout.Token);
                    }
                    Assert.False(waitingInput.ReadPayload);
                    waiting.Cancel();
                    var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                    {
                        using var bitmap = await queued.WaitAsync(TimeSpan.FromSeconds(3));
                    });
                    Assert.Equal(waiting.Token, failure.CancellationToken);
                    Assert.False(waitingInput.ReadPayload);
                    Assert.False(active.IsCompleted);
                }
                finally
                {
                    waiting.Cancel();
                    finishDecode.Set();
                    try
                    {
                        using var unclaimed = await queued;
                    }
                    catch (OperationCanceledException) when (waiting.IsCancellationRequested) { }
                }
            }
            finally
            {
                finishDecode.Set();
                using var completed = await active;
            }
        }, CancellationToken.None);
    }

    /// <summary>Builds a compressible PNG with color changes, nonintegral scaling and optional transparency.</summary>
    private static byte[] CreatePng(int width, int height, SKAlphaType alpha)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, alpha));
        using var canvas = new SKCanvas(bitmap);
        using var paint = new SKPaint();
        var samples = new Random(4725);
        for (var y = 0; y < height; y += 37)
        {
            for (var x = 0; x < width; x += 53)
            {
                paint.Color = new SKColor((byte)samples.Next(256), (byte)samples.Next(256), (byte)samples.Next(256),
                    alpha == SKAlphaType.Opaque ? byte.MaxValue : (byte)samples.Next(256));
                canvas.DrawRect(x, y, 53, 37, paint);
            }
        }

        using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }

    /// <summary>Reads the rendered raster for an exact comparison.</summary>
    private static SKBitmap ReadPixels(Bitmap bitmap)
    {
        using var output = new MemoryStream();
        bitmap.Save(output);
        output.Position = 0;
        return SKBitmap.Decode(output);
    }

    /// <summary>Lets a test observe the header and the first encoded payload read separately.</summary>
    private sealed class ObservedPng(byte[] bytes, Action onPayload, Action? onHeader = null) : MemoryStream(bytes)
    {
        public bool ReadPayload { get; private set; }

        /// <summary>Reports the first payload read separately from the shorter reads Skia uses to probe the header.</summary>
        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = base.Read(buffer, offset, count);
            if (!ReadPayload && Position >= 1024)
            {
                ReadPayload = true;
                onPayload();
            }
            else if (Position < 1024)
            {
                onHeader?.Invoke();
            }
            return read;
        }
    }
}
