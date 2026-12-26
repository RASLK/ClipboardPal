using Avalonia;
using Avalonia.Media.Imaging;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Platform;
using SkiaSharp;

namespace ClipboardPal.Tests;

[Collection("Feedback rendering")]
public sealed class NativeRegionMaskTests
{
    /// <summary>Trims native point padding in physical pixels before exporting a fully redacted or plain crop.</summary>
    /// <param name="scale">Native response pixels per desktop point</param>
    /// <param name="x">Left edge of the editor selection in logical units</param>
    /// <param name="y">Top edge of the editor selection in logical units</param>
    /// <param name="width">Expected output width in pixels after trimming point padding</param>
    /// <param name="height">Expected output height in pixels after trimming point padding</param>
    [Theory]
    [InlineData(2, 10.5, 6, 42, 40)]
    [InlineData(2, 10.6, 6.6, 42, 40)]
    [InlineData(1, 11.5, 6, 20, 20)]
    public async Task NativeCropAndBurstMatchFrozenSizeWithoutExposingPaddedPixels(int scale, double x, double y,
        int width, int height)
    {
        var display = new PixelRect(
            x: -240,
            y: -100,
            width: 100,
            height: 100);
        var selection = new Rect(
            x: x,
            y: y,
            width: 21,
            height: 20);
        var region = new Rect(
            x: display.X + Math.Floor(selection.Left),
            y: display.Y + Math.Floor(selection.Top),
            width: Math.Ceiling(selection.Right) - Math.Floor(selection.Left),
            height: Math.Ceiling(selection.Bottom) - Math.Floor(selection.Top));
        var area = new CaptureArea(
            Display: display,
            ScreenCount: 2,
            NativeRegion: true,
            Origin: display.Position,
            Scaling: 1,
            Viewport: new Size(100, 100),
            Selection: selection);
        var nativeWidth = (int)region.Width * scale;
        var nativeHeight = (int)region.Height * scale;
        var source = new NativeSource(WhiteFrame(nativeWidth, nativeHeight));
        var frozenFrame = WhiteFrame(display.Width * scale, display.Height * scale);
        using var recorder = new SKPictureRecorder();
        using var black = new SKPaint { Color = SKColors.Black };
        var canvas = recorder.BeginRecording(new SKRect(
            left: 0,
            top: 0,
            right: 100,
            bottom: 100));
        canvas.DrawRect(SKRect.Create(
            x: (float)selection.X,
            y: (float)selection.Y,
            width: (float)selection.Width,
            height: (float)selection.Height), black);
        using var mask = recorder.EndRecording();

        var liveBytes = await area.ReadAsync(
            source: source,
            frozen: null,
            annotations: mask,
            token: default);
        using var live = SKBitmap.Decode(liveBytes);
        Assert.Equal(new SKSizeI(width, height), live.Info.Size);
        Assert.All(live.Pixels, pixel => Assert.Equal(SKColors.Black, pixel));
        source.Frame = WhiteFrame(
            width: nativeWidth,
            height: nativeHeight,
            padX: nativeWidth > width,
            padY: nativeHeight > height);
        var burstArea = area.ForBurst();
        var unmarkedBytes = await burstArea.ReadAsync(
            source: source,
            frozen: null,
            annotations: null,
            token: default);
        using var unmarked = SKBitmap.Decode(unmarkedBytes);
        using var frozen = SKBitmap.Decode(await area.ReadAsync(
            source: source,
            frozen: frozenFrame.Png,
            annotations: null,
            token: default));
        using var burst = SKBitmap.Decode(await burstArea.AnnotateBurstAsync(unmarkedBytes, mask, default));
        Assert.Equal(frozen.Info.Size, unmarked.Info.Size);
        Assert.Equal(frozen.Pixels, unmarked.Pixels);
        Assert.Equal(live.Pixels, burst.Pixels);
        Assert.Equal([region, region], source.Requests);
    }

    /// <summary>Compares partial mask edges on both axes in live, frozen, burst preview and filmstrip export</summary>
    /// <param name="nativeRegion">Whether the backend reads native point regions instead of a scaled desktop bitmap</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FractionalNativeCropAndBurstMatchFrozenPartialMask(bool nativeRegion)
    {
        var viewport = new Size(100, 100);
        var display = new PixelRect(
            x: -240,
            y: -100,
            width: 100,
            height: 100);
        var selection = new Rect(
            x: 10.6,
            y: 6.6,
            width: 21,
            height: 20);
        var area = new CaptureArea(
            Display: display,
            ScreenCount: nativeRegion ? 2 : 1,
            NativeRegion: nativeRegion,
            Origin: display.Position,
            Scaling: 1,
            Viewport: viewport,
            Selection: selection);
        var frozenFrame = FrameWithSentinels(
            width: 200,
            height: 200,
            left: 0,
            top: 0);
        var source = new NativeSource(FrameWithSentinels(
            width: 44,
            height: 42,
            left: 20,
            top: 12))
        {
            DesktopFrame = nativeRegion ? null : frozenFrame
        };
        using var mask = PartialMask();

        var burstArea = area.ForBurst();
        var frame = await burstArea.ReadAsync(
            source: source,
            frozen: null,
            annotations: null,
            token: default);
        using var plain = SKBitmap.Decode(frame);
        var frozenPng = await area.ReadAsync(
            source: source,
            frozen: frozenFrame.Png,
            annotations: mask,
            token: default);
        using var frozen = SKBitmap.Decode(frozenPng);
        using var live = SKBitmap.Decode(await area.ReadAsync(
            source: source,
            frozen: null,
            annotations: mask,
            token: default));
        var burstPng = await burstArea.AnnotateBurstAsync(frame, mask, default);
        using var burst = SKBitmap.Decode(burstPng);

        Assert.Equal(new SKSizeI(42, 40), frozen.Info.Size);
        Assert.Equal(frozen.Info.Size, live.Info.Size);
        Assert.Equal(frozen.Info.Size, burst.Info.Size);
        Assert.Equal(SKColors.Blue, plain.GetPixel(14, 10));
        Assert.Equal(SKColors.Blue, plain.GetPixel(10, 14));
        foreach (var output in new[] { frozen, live, burst })
        {
            Assert.Equal(SKColors.Black, output.GetPixel(14, 10));
            Assert.Equal(SKColors.Black, output.GetPixel(10, 14));
            Assert.Equal(SKColors.White, output.GetPixel(6, 10));
            Assert.Equal(SKColors.White, output.GetPixel(10, 6));
            Assert.Equal(SKColors.Black, output.GetPixel(7, 10));
            Assert.Equal(SKColors.Black, output.GetPixel(10, 7));
            Assert.Equal(SKColors.White, output.GetPixel(15, 10));
            Assert.Equal(SKColors.White, output.GetPixel(10, 15));
        }
        Assert.Equal(frozen.Pixels, live.Pixels);
        Assert.Equal(frozen.Pixels, burst.Pixels);

        var expected = frozen.Pixels;
        await HeadlessTestHost.For<FeedbackRenderTests.RenderApplication>().Dispatch(async () =>
        {
            const int previewLimit = 160;
            using var expectedStream = new MemoryStream(frozenPng, writable: false);
            using var expectedPreview = ImagePreview.Decode(expectedStream, previewLimit)!;
            using var preview = BurstPreview.Create(
                png: frame,
                marks: mask,
                area: burstArea,
                longestSide: previewLimit,
                token: default);
            using var expectedPreviewPixels = ReadPreviewPixels(expectedPreview);
            using var previewPixels = ReadPreviewPixels(preview);
            Assert.Equal(expectedPreview.PixelSize, preview.PixelSize);
            Assert.Equal(expectedPreviewPixels.Pixels, previewPixels.Pixels);

            await using var filmstrip = new BurstStripSession(
                view: new BurstStripView(),
                frames: [new BurstFrame(frame, TimeSpan.Zero)],
                area: burstArea,
                marks: PartialMask(),
                shutdown: default);
            using var rendered = SKBitmap.Decode(filmstrip.Render(frame, default));
            Assert.Equal(expected, rendered.Pixels);
        }, default);
    }

    /// <summary>
    /// Reads the actual pixels produced by the Avalonia preview decoder
    /// </summary>
    /// <param name="preview">Avalonia bitmap prepared for a filmstrip tile or preview</param>
    /// <returns>Decoded bitmap owned by the caller</returns>
    private static SKBitmap ReadPreviewPixels(Bitmap preview)
    {
        using var png = new MemoryStream();
        preview.Save(png);
        png.Position = 0;
        return SKBitmap.Decode(png) ?? throw new InvalidDataException("Invalid preview PNG.");
    }

    /// <summary>Verifies that a later sample cannot silently replace the source grid of a burst</summary>
    [Fact]
    public async Task BurstRejectsChangedSourcePixelGrid()
    {
        var viewport = new Size(100, 100);
        var display = new PixelRect(
            x: 0,
            y: 0,
            width: 100,
            height: 100);
        var area = new CaptureArea(
            Display: display,
            ScreenCount: 1,
            NativeRegion: true,
            Origin: default,
            Scaling: 1,
            Viewport: viewport,
            Selection: new Rect(
                x: 10.6,
                y: 6.6,
                width: 21,
                height: 20)).ForBurst();
        var source = new NativeSource(WhiteFrame(44, 42));
        var first = await area.ReadAsync(
            source: source,
            frozen: null,
            annotations: null,
            token: default);

        source.Frame = WhiteFrame(22, 21);
        await Assert.ThrowsAsync<UnmappedDesktopCaptureException>(() => area.ReadAsync(
            source: source,
            frozen: null,
            annotations: null,
            token: default));

        using var picture = PartialMask();
        using var originalGrid = SKBitmap.Decode(await area.AnnotateBurstAsync(first, picture, default));
        Assert.Equal(SKColors.Black, originalGrid.GetPixel(14, 10));
        Assert.Equal(SKColors.Black, originalGrid.GetPixel(10, 14));
    }

    /// <summary>
    /// Records a mask whose edges straddle pixel centers when the crop is incorrectly refitted
    /// </summary>
    /// <returns>Vector mask owned by the caller</returns>
    private static SKPicture PartialMask()
    {
        using var recorder = new SKPictureRecorder();
        using var black = new SKPaint { Color = SKColors.Black };
        var canvas = recorder.BeginRecording(new SKRect(
            left: 0,
            top: 0,
            right: 100,
            bottom: 100));
        canvas.DrawRect(new SKRect(
            left: 13.8f,
            top: 9.8f,
            right: 17.8f,
            bottom: 13.8f), black);
        return recorder.EndRecording();
    }

    /// <summary>Generates the display or a native subregion with colored samples at the sensitive edges</summary>
    /// <param name="width">Bitmap width in source pixels</param>
    /// <param name="height">Bitmap height in source pixels</param>
    /// <param name="left">Bitmap origin on the display's horizontal pixel axis</param>
    /// <param name="top">Bitmap origin on the display's vertical pixel axis</param>
    /// <returns>Opaque capture with the same sentinel row and column in display coordinates</returns>
    private static ScreenCaptureResult FrameWithSentinels(int width, int height, int left, int top)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.White);
        using var canvas = new SKCanvas(bitmap);
        using var marker = new SKPaint { Color = SKColors.Blue };
        canvas.DrawRect(
            x: 35 - left,
            y: 0,
            w: 1,
            h: height,
            paint: marker);
        canvas.DrawRect(
            x: 0,
            y: 27 - top,
            w: width,
            h: 1,
            paint: marker);
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return new ScreenCaptureResult(png.ToArray(), width, height);
    }

    /// <summary>Generates an opaque display or padded native response at the selected scale.</summary>
    /// <param name="width">Fixture image width in pixels</param>
    /// <param name="height">Fixture image height in pixels</param>
    /// <param name="padX">Whether to mark the outside columns with blue</param>
    /// <param name="padY">Whether to mark the outside rows with blue</param>
    /// <returns>White PNG with the requested edge markers and pixel dimensions</returns>
    private static ScreenCaptureResult WhiteFrame(int width, int height, bool padX = false, bool padY = false)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.White);
        using var canvas = new SKCanvas(bitmap);
        using var marker = new SKPaint { Color = SKColors.Blue };
        if (padX)
        {
            canvas.DrawRect(
                x: 0,
                y: 0,
                w: 1,
                h: height,
                paint: marker);
            canvas.DrawRect(
                x: width - 1,
                y: 0,
                w: 1,
                h: height,
                paint: marker);
        }
        if (padY)
        {
            canvas.DrawRect(
                x: 0,
                y: 0,
                w: width,
                h: 1,
                paint: marker);
            canvas.DrawRect(
                x: 0,
                y: height - 1,
                w: width,
                h: 1,
                paint: marker);
        }
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return new ScreenCaptureResult(png.ToArray(), width, height);
    }

    /// <summary>Returns only fixture pixels and records the point bounds requested by the editor.</summary>
    /// <param name="frame">Initial synthetic region response, replaceable by the scenario</param>
    private sealed class NativeSource(ScreenCaptureResult frame) : IScreenCaptureService
    {
        internal ScreenCaptureResult Frame { get; set; } = frame;
        internal ScreenCaptureResult? DesktopFrame { get; init; }
        internal List<Rect> Requests { get; } = [];

        /// <summary>Returns the synthetic desktop when the test enables desktop capture.</summary>
        /// <param name="cancellationToken">Cancellation token for the unexpected full-screen read</param>
        public Task<ScreenCaptureResult?> CaptureScreenAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<ScreenCaptureResult?>(DesktopFrame ?? throw new InvalidOperationException("Expected a native region capture."));

        /// <summary>Returns the generated response that the real integer-point capture would produce.</summary>
        /// <param name="x">Requested region origin on the desktop horizontal axis in points</param>
        /// <param name="y">Requested region origin on the desktop vertical axis in points</param>
        /// <param name="width">Requested region width in points</param>
        /// <param name="height">Requested region height in points</param>
        /// <param name="cancellationToken">Cancellation token accepted by the fixture but unused for this immediate read</param>
        /// <returns>Current synthetic response after recording the requested rectangle</returns>
        public Task<ScreenCaptureResult?> CaptureRegionAsync(double x, double y, double width, double height,
            CancellationToken cancellationToken = default)
        {
            Requests.Add(new Rect(
                x: x,
                y: y,
                width: width,
                height: height));
            return Task.FromResult<ScreenCaptureResult?>(Frame);
        }
    }
}
