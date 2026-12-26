using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using ClipboardPal.Platform;
using Xunit;

namespace ClipboardPal.Tests;

[Collection("Feedback rendering")]
public sealed class CaptureGeometryTests
{
    /// <summary>Only one display may provide the capture frame and safe inset on a shared edge in Cocoa coordinates.</summary>
    [Fact]
    public void MacPointerBelongsToOneDisplayAtSharedEdges()
    {
        var builtIn = new Rect(0, 0, 1440, 900);
        var left = new Rect(-1280, 0, 1280, 832);
        var above = new Rect(0, 900, 1920, 1080);
        var verticalSeam = new Point(0, 400);
        var horizontalSeam = new Point(720, 900);
        Assert.False(ScreenshotGeometry.ContainsMacPointer(left, verticalSeam));
        Assert.True(ScreenshotGeometry.ContainsMacPointer(builtIn, verticalSeam));
        Assert.False(ScreenshotGeometry.ContainsMacPointer(above, horizontalSeam));
        Assert.True(ScreenshotGeometry.ContainsMacPointer(builtIn, horizontalSeam));
    }

    /// <summary>
    /// Checks that macOS capture rounds both desktop edges independently and preserves a minimum one-point selection
    /// </summary>
    /// <param name="x">Fractional desktop left edge</param>
    /// <param name="y">Fractional desktop top edge</param>
    /// <param name="width">Selection width in desktop points</param>
    /// <param name="height">Selection height in desktop points</param>
    /// <param name="expectedX">Expected rounded left edge</param>
    /// <param name="expectedY">Expected rounded top edge</param>
    /// <param name="expectedWidth">Expected width after rounding both edges</param>
    /// <param name="expectedHeight">Expected height after rounding both edges</param>
    [Theory]
    [InlineData(10.49, 20.49, 4.02, 4.02, 10, 20, 5, 5)]
    [InlineData(-360.51, -200.51, 4.02, 4.02, -361, -201, 5, 5)]
    [InlineData(10.51, 20.51, 4.02, 4.02, 11, 21, 4, 4)]
    [InlineData(10.1, 20.1, 0.1, 0.1, 10, 20, 1, 1)]
    public void MacCaptureRoundsBothEdgesInDesktopPoints(
        double x, double y, double width, double height,
        int expectedX, int expectedY, int expectedWidth, int expectedHeight)
    {
        var actual = ScreenshotGeometry.RoundRegion(new Rect(x, y, width, height));

        Assert.Equal(new Rect(expectedX, expectedY, expectedWidth, expectedHeight), actual);
    }

    /// <summary>
    /// Checks that measuring the toolbar on first show gives a visible position inside the viewport
    /// </summary>
    /// <param name="x">Selection left edge</param>
    /// <param name="y">Selection top edge</param>
    /// <param name="width">Selection width</param>
    /// <param name="height">Selection height</param>
    /// <param name="expectedLeft">Expected toolbar left coordinate</param>
    /// <param name="expectedTop">Expected toolbar top coordinate</param>
    [Theory]
    [InlineData(780, 575, 20, 20, 556, 525)]
    [InlineData(5, 8, 20, 20, 4, 38)]
    [InlineData(0, 0, 800, 600, 280, 4)]
    [InlineData(0, 8, 800, 565, 280, 556)]
    public async Task ToolbarFitsViewportOnFirstShow(
        double x, double y, double width, double height, double expectedLeft, double expectedTop)
    {
        var session = HeadlessTestHost.For<PanelInteractionTests.PanelApplication>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await session.Dispatch(() =>
        {
            var toolbar = new Border { Width = 240, Height = 40, IsVisible = false };
            ScreenshotGeometry.ShowToolbar(toolbar, new Rect(x, y, width, height), new Size(800, 600));
            Assert.True(toolbar.IsVisible);
            Assert.Equal(new Size(240, 40), toolbar.DesiredSize);
            Assert.Equal(expectedLeft, Canvas.GetLeft(toolbar));
            Assert.Equal(expectedTop, Canvas.GetTop(toolbar));
        }, timeout.Token);
    }
}
