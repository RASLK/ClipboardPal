using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Media;
using ClipboardPal.Platform;
using SkiaSharp;

namespace ClipboardPal.Tests;

[Collection("Feedback rendering")]
public sealed class ScreenshotAnnotationColorTests
{
    /// <summary>
    /// Renders annotations over synthetic Display P3 swatches and checks that the original profile, untouched pixels, and sRGB ink survive export
    /// </summary>
    /// <param name="scale">Pixels per desktop point in the synthetic capture</param>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task MacAnnotationsPreserveDisplayP3BackgroundAndSrgbStroke(int scale)
    {
        var session = HeadlessTestHost.For<FeedbackRenderTests.RenderApplication>();
        await session.Dispatch(() =>
        {
            var viewport = new Size(80, 60);
            var selection = new Rect(20, 12, 32, 24);
            var width = (int)selection.Width * scale;
            var height = (int)selection.Height * scale;
            using var displayP3 = SKColorSpace.CreateRgb(SKColorSpaceTransferFn.Srgb, SKColorSpaceXyz.DisplayP3);
            using var fixture = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque, displayP3));
            using (var canvas = new SKCanvas(fixture))
            using (var paint = new SKPaint())
            {
                paint.SetColor(new SKColorF(1f, 0.1f, 0.2f, 1f), displayP3);
                canvas.DrawRect(0, 0, width, height, paint);
                paint.SetColor(new SKColorF(0.1f, 0.9f, 0.3f, 1f), displayP3);
                canvas.DrawRect(width / 2, 0, width / 2, height, paint);
            }
            using var png = fixture.Encode(SKEncodedImageFormat.Png, 100);
            using var input = SKBitmap.Decode(png);
            Assert.False(input.ColorSpace.IsSrgb);

            var ink = Color.FromRgb(255, 59, 48);
            var annotations = new Canvas { Width = viewport.Width, Height = viewport.Height };
            annotations.Children.Add(new Polyline
            {
                Points = [new Point(28, 22), new Point(43, 22)],
                Stroke = new SolidColorBrush(ink),
                StrokeThickness = 4,
                StrokeLineCap = PenLineCap.Round,
            });
            annotations.Measure(viewport);
            annotations.Arrange(new Rect(viewport));

            var bytes = CaptureRenderer.BuildAnnotatedPngPreCropped(png.ToArray(), annotations, viewport, selection);
            using var output = SKBitmap.Decode(bytes);
            Assert.Equal((width, height), (output.Width, output.Height));
            Assert.True(SKColorSpace.Equal(input.ColorSpace, output.ColorSpace));

            // Check every background pixel outside the stroke, including both wide-gamut swatches.
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    if (y < 7 * scale || y >= 13 * scale || x < 5 * scale || x >= 26 * scale)
                    {
                        Assert.Equal(input.GetPixel(x, y), output.GetPixel(x, y));
                    }
                }
            }

            using var srgb = SKColorSpace.CreateSrgb();
            using var sample = new SKBitmap(new SKImageInfo(1, 1, SKColorType.Rgba8888, SKAlphaType.Opaque, srgb));
            using var pixmap = output.PeekPixels();
            Assert.True(pixmap.ReadPixels(sample.Info, sample.GetPixels(), sample.RowBytes, 15 * scale, 10 * scale));
            var stroke = sample.GetPixel(0, 0);
            // The profile round trip can quantize a channel by about one 8-bit level.
            Assert.InRange((int)stroke.Red, ink.R - 2, Math.Min(byte.MaxValue, ink.R + 2));
            Assert.InRange((int)stroke.Green, ink.G - 2, ink.G + 2);
            Assert.InRange((int)stroke.Blue, ink.B - 2, ink.B + 2);
        }, CancellationToken.None);
    }

    /// <summary>
    /// Checks clipped pencil and arrow pixels where the selection crosses the viewport boundary
    /// </summary>
    /// <param name="scale">Pixels per desktop point in the synthetic capture</param>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task MacSelectionClipsPencilAndArrowAtTheViewportEdge(int scale)
    {
        var session = HeadlessTestHost.For<FeedbackRenderTests.RenderApplication>();
        await session.Dispatch(() =>
        {
            var viewport = new Size(80, 60);
            var selection = new Rect(56, 44, 25, 17);
            var width = (int)selection.Width * scale;
            var height = (int)selection.Height * scale;
            var background = new SKColor(30, 60, 90);
            using var fixture = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque));
            fixture.Erase(background);
            using var png = fixture.Encode(SKEncodedImageFormat.Png, 100);

            var pencil = new SolidColorBrush(Colors.OrangeRed);
            var arrow = new SolidColorBrush(Colors.DodgerBlue);
            var annotations = new Canvas { Width = viewport.Width, Height = viewport.Height };
            annotations.Children.Add(new Polyline
            {
                Points = [new Point(51, 46), new Point(62, 46), new Point(62, 63)],
                Stroke = pencil,
                StrokeThickness = 2,
                StrokeJoin = PenLineJoin.Round,
            });
            annotations.Children.Add(new Line
            {
                StartPoint = new Point(65, 53),
                EndPoint = new Point(72, 53),
                Stroke = arrow,
                StrokeThickness = 2,
            });
            annotations.Children.Add(new Polygon
            {
                Points = [new Point(72, 49), new Point(81, 53), new Point(72, 57)],
                Fill = arrow,
            });
            annotations.Measure(viewport);
            annotations.Arrange(new Rect(viewport));

            var bytes = CaptureRenderer.BuildAnnotatedPngPreCropped(png.ToArray(), annotations, viewport, selection);
            using var output = SKBitmap.Decode(bytes);
            Assert.Equal((width, height), (output.Width, output.Height));
            var pencilColor = new SKColor(pencil.Color.R, pencil.Color.G, pencil.Color.B);
            var arrowColor = new SKColor(arrow.Color.R, arrow.Color.G, arrow.Color.B);
            Assert.Equal(pencilColor, output.GetPixel(2 * scale, 2 * scale));
            Assert.Equal(pencilColor, output.GetPixel(6 * scale, 15 * scale));
            Assert.Equal(arrowColor, output.GetPixel(11 * scale, 9 * scale));
            Assert.Equal(arrowColor, output.GetPixel(19 * scale, 9 * scale));
            Assert.NotEqual(background, output.GetPixel(23 * scale, 9 * scale));
            Assert.Equal(background, output.GetPixel(24 * scale, 9 * scale));
            Assert.Equal(background, output.GetPixel(6 * scale, 16 * scale));
            Assert.Equal(background, output.GetPixel(13 * scale, 4 * scale));
        }, CancellationToken.None);
    }
}
