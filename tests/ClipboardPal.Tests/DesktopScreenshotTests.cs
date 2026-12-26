using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Media;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Platform;
using SkiaSharp;

namespace ClipboardPal.Tests;

[Collection("Feedback rendering")]
public sealed class DesktopScreenshotTests
{
    /// <summary>
    /// Keeps the native worker slot occupied after interruption until the blocked operation exits
    /// </summary>
    /// <param name="callerCancelled">Whether the caller cancels or the worker reaches its own timeout</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NativeCaptureInterruptionKeepsTheWorkerSlotUntilItReturns(bool callerCancelled)
    {
        var worker = new NativeScreenCaptureWorker(TimeSpan.FromMilliseconds(750));
        using var caller = new CancellationTokenSource();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var first = worker.TryRunAsync<int?>(() =>
        {
            started.TrySetResult();
            release.Task.Wait(deadline.Token);
            return 1;
        }, caller.Token).AsTask();

        try
        {
            await started.Task.WaitAsync(deadline.Token);
            if (callerCancelled)
            {
                caller.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
            }
            else
            {
                Assert.Null(await first.WaitAsync(deadline.Token));
            }

            // Interruption releases the caller while the native capture still occupies the worker slot
            Assert.Null(await worker.TryRunAsync<int?>(() => 2, deadline.Token));
        }
        finally
        {
            release.TrySetResult();
        }

        int? next;
        do
        {
            await Task.Delay(10, deadline.Token);
            next = await worker.TryRunAsync<int?>(() => 3, deadline.Token);
        } while (next is null);
        Assert.Equal(3, next);
    }

    /// <summary>
    /// Starts a temporary shell child and checks that cancellation or timeout closes its output pipe
    /// </summary>
    /// <param name="callerCancelled">Whether the caller cancels or the capture wait times out</param>
    [UnixTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CaptureInterruptionStopsAChildWriter(bool callerCancelled)
    {
        var directory = Directory.CreateTempSubdirectory("clipboardpal-capture-test-");
        var release = System.IO.Path.Combine(directory.FullName, "release");
        var command = new ProcessStartInfo("/bin/sh") { UseShellExecute = false, RedirectStandardOutput = true };
        command.ArgumentList.Add("-c");
        command.ArgumentList.Add("""
            (
                tries=0
                while [ ! -f "$1" ] && [ "$tries" -lt 100 ]; do
                    tries=$((tries+1))
                    /bin/sleep 0.05
                done
                if [ -f "$1" ]; then printf 'late writer\n'; fi
            ) &
            printf 'ready\n'
            wait
            """);
        command.ArgumentList.Add("clipboardpal-capture-test");
        command.ArgumentList.Add(release);

        try
        {
            using var process = Process.Start(command) ?? throw new InvalidOperationException("Could not start the test writer.");
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var cancellation = new CancellationTokenSource();
            try
            {
                Assert.Equal("ready", await process.StandardOutput.ReadLineAsync(deadline.Token));
                if (callerCancelled)
                {
                    cancellation.Cancel();
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                        PlatformScreenCaptureService.WaitForCaptureExitAsync(process, TimeSpan.FromSeconds(5), cancellation.Token));
                }
                else
                {
                    Assert.False(await PlatformScreenCaptureService.WaitForCaptureExitAsync(
                        process, TimeSpan.FromMilliseconds(50), cancellation.Token));
                }

                File.WriteAllText(release, "release");
                Assert.Null(await process.StandardOutput.ReadLineAsync(deadline.Token));
            }
            finally
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
        }
        finally
        {
            File.Delete(release);
            directory.Delete();
        }
    }

    /// <summary>
    /// Accepts originless captures only when a single screen has proportions compatible with the PNG
    /// </summary>
    /// <param name="screenCount">Number of candidate screens</param>
    /// <param name="pngWidth">PNG width in pixels</param>
    /// <param name="pngHeight">PNG height in pixels</param>
    /// <param name="expectedMatch">Whether the screen bounds should be inferred</param>
    [Theory]
    [InlineData(2, 3840, 1080, false)]
    [InlineData(2, 3840, 2160, false)]
    [InlineData(1, 3840, 2160, true)]
    [InlineData(1, 2881, 1620, true)]
    [InlineData(1, 3840, 1080, false)]
    [InlineData(0, 1920, 1080, false)]
    public void CaptureWithoutOriginRequiresOneProportionateScreen(
        int screenCount, int pngWidth, int pngHeight, bool expectedMatch)
    {
        var screen = new PixelRect(0, 0, 1920, 1080);
        var capture = new ScreenCaptureResult([], pngWidth, pngHeight);

        var bounds = CaptureRenderer.ResolveDesktopCaptureBounds(capture, screenCount, screen);

        Assert.Equal(expectedMatch ? screen : (PixelRect?)null, bounds);
    }

    /// <summary>
    /// Uses the origin and size supplied by native capture across multiple screens, including negative desktop coordinates
    /// </summary>
    [Fact]
    public void CaptureWithNativeOriginUsesItsDesktopGeometryAcrossMultipleScreens()
    {
        var capture = new ScreenCaptureResult([], 3840, 1440) { DesktopOrigin = new ScreenPoint(-1920, -180) };

        var bounds = CaptureRenderer.ResolveDesktopCaptureBounds(capture, 2, default);

        Assert.Equal(new PixelRect(-1920, -180, 3840, 1440), bounds);
    }

    /// <summary>
    /// Renders a synthetic desktop capture and checks exact crop pixels and annotation placement despite DPI or bitmap scaling
    /// </summary>
    /// <param name="screenX">Screen left edge in desktop pixels</param>
    /// <param name="screenY">Screen top edge in desktop pixels</param>
    /// <param name="captureX">Native capture left edge</param>
    /// <param name="captureY">Native capture top edge</param>
    /// <param name="captureWidth">Native capture width in pixels</param>
    /// <param name="captureHeight">Native capture height in pixels</param>
    /// <param name="scaling">Screen scaling applied to selection coordinates</param>
    /// <param name="sourceDpi">Optional DPI encoded in the PNG</param>
    /// <param name="bitmapScale">Optional scale applied when decoding the bitmap</param>
    [Theory]
    [InlineData(-120, -30, -120, -30, 240, 150, 1.5)]
    [InlineData(0, 0, -120, -30, 240, 150, 1.0)]
    [InlineData(-120, -30, -120, -30, 120, 90, 1.5)]
    [InlineData(120, 30, 120, 30, 120, 90, 1.25)]
    [InlineData(120, 30, 120, 30, 120, 90, 1.25, 144)]
    [InlineData(120, 30, 120, 30, 120, 90, 1.25, 96, 2)]
    public async Task DesktopCaptureCropsNativePixelsAndAlignsAnnotations(
        int screenX, int screenY, int captureX, int captureY, int captureWidth, int captureHeight, double scaling,
        int sourceDpi = 96, int bitmapScale = 1)
    {
        var session = HeadlessTestHost.For<FeedbackRenderTests.RenderApplication>();
        await session.Dispatch<bool>(async () =>
        {
            var viewport = new Size(120 / scaling, 90 / scaling);
            var selection = new Rect(12, 8, 24, 20);
            var captureBounds = new PixelRect(captureX, captureY, captureWidth, captureHeight);
            using var fixture = new SKBitmap(captureWidth * bitmapScale, captureHeight * bitmapScale,
                SKColorType.Rgba8888, SKAlphaType.Opaque);
            for (var y = 0; y < fixture.Height; y++)
            {
                for (var x = 0; x < fixture.Width; x++)
                    fixture.SetPixel(x, y, new SKColor((byte)x, (byte)y, 16));
            }
            using var source = fixture.Encode(SKEncodedImageFormat.Png, 100);
            var sourcePng = source.ToArray();
            if (sourceDpi == 144)
            {
                // Insert a pHYs chunk after IHDR for 5669 pixels/metre (144 DPI).
                var density = Convert.FromHexString("0000000970485973000016250000162501495224F0");
                sourcePng = [.. sourcePng.AsSpan(0, 33), .. density, .. sourcePng.AsSpan(33)];
            }

            var annotations = new Canvas { Width = viewport.Width, Height = viewport.Height };
            annotations.Children.Add(new Polyline
            {
                Points = [new Point(20, 18), new Point(32, 18)],
                Stroke = Brushes.Red,
                StrokeThickness = 4,
            });
            annotations.Measure(viewport);
            annotations.Arrange(new Rect(viewport));

            using var picture = CaptureRenderer.RecordAnnotations(annotations);
            var png = await Task.Run(() => CaptureRenderer.BuildAnnotatedPngFullScreen(
                sourcePng, picture, selection, new PixelPoint(screenX, screenY), scaling, captureBounds));
            Assert.NotNull(png);
            using var result = SKBitmap.Decode(png);

            var outputScale = scaling * bitmapScale;
            Assert.Equal((24 * outputScale, 20 * outputScale), ((double)result.Width, (double)result.Height));
            var selectedX = (screenX - captureX) * bitmapScale + (int)(12 * outputScale);
            var selectedY = (screenY - captureY) * bitmapScale + (int)(8 * outputScale);
            Assert.Equal(fixture.GetPixel(selectedX, selectedY), result.GetPixel(0, 0));
            Assert.Equal(fixture.GetPixel(selectedX + result.Width - 1, selectedY + result.Height - 1),
                result.GetPixel(result.Width - 1, result.Height - 1));
            Assert.Equal(SKColors.Red, result.GetPixel((int)(13 * outputScale), (int)(10 * outputScale)));
            Assert.Equal(fixture.GetPixel(selectedX + (int)(2 * outputScale), selectedY + (int)(10 * outputScale)),
                result.GetPixel((int)(2 * outputScale), (int)(10 * outputScale)));
            return true;
        }, CancellationToken.None);
    }

    private sealed class UnixTheoryAttribute : TheoryAttribute
    {
        /// <summary>
        /// Skips shell child fixtures on Windows
        /// </summary>
        public UnixTheoryAttribute()
        {
            if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
                Skip = "Requires a POSIX shell.";
        }
    }
}
