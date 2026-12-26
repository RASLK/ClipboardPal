using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Input;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Platform;
using SkiaSharp;

namespace ClipboardPal.Tests;

[Collection("Feedback rendering")]
public sealed class CaptureLoupeTests
{
    /// <summary>Keeps the same center cell at display edges and maps pointer positions to Retina pixels.</summary>
    [Fact]
    public void MagnifiesOriginalPixelsAndClipsAtDisplayEdges()
    {
        var viewport = new Size(100, 80);
        var pixels = new PixelSize(200, 160);
        Assert.Equal<PixelPoint?>(new PixelPoint(21, 28), CaptureLoupe.PixelAt(new Point(10.75, 14), viewport, pixels));
        Assert.Equal<PixelPoint?>(new PixelPoint(199, 159), CaptureLoupe.PixelAt(new Point(99.9, 79.9), viewport, pixels));
        Assert.Null(CaptureLoupe.PixelAt(new Point(100, 79), viewport, pixels));
        Assert.Null(CaptureLoupe.PixelAt(new Point(-0.1, 0), viewport, pixels));

        var (topLeftSource, topLeftDestination) = CaptureLoupe.Sample(new PixelPoint(0, 0), pixels);
        Assert.Equal(new PixelRect(0, 0, 7, 7), topLeftSource);
        Assert.Equal(new Rect(48, 48, 56, 56), topLeftDestination);
        var (bottomRightSource, bottomRightDestination) = CaptureLoupe.Sample(new PixelPoint(199, 159), pixels);
        Assert.Equal(new PixelRect(193, 153, 7, 7), bottomRightSource);
        Assert.Equal(new Rect(0, 0, 56, 56), bottomRightDestination);
        Assert.False(CaptureLoupe.Supports(new PixelSize(8192, 8192)));
        Assert.False(CaptureLoupe.Supports(new PixelSize(int.MaxValue, int.MaxValue)));
    }

    /// <summary>Uses the exporter's edge rounding for both crop corners during a pixel nudge.</summary>
    [Fact]
    public void CropAimFollowsTheFirstAndLastIncludedPixels()
    {
        var viewport = new Size(100, 80);
        var pixels = new PixelSize(200, 160);
        var crop = new Rect(10.3, 5.3, 9.5, 9.5);
        Assert.Equal(new PixelPoint(21, 11), CaptureLoupe.CropCorner(crop, viewport, pixels, resize: false));
        Assert.Equal(new PixelPoint(39, 29), CaptureLoupe.CropCorner(crop, viewport, pixels, resize: true));

        var resized = CaptureSelection.Nudge(crop, viewport, new Vector(2, 2), 1, 0, resize: true);
        Assert.Equal(new PixelPoint(40, 29), CaptureLoupe.CropCorner(resized, viewport, pixels, resize: true));
    }

    /// <summary>Places the loupe entirely outside the crop, controls, cursor and reserved top inset.</summary>
    [Fact]
    public void PlacementAvoidsObstaclesAndReturnsNoPositionForAFullCrop()
    {
        var viewport = new Size(800, 600);
        var crop = new Rect(50, 50, 385, 375);
        var controls = new Rect(435, 400, 365, 200);
        var pointer = new Point(429, 422);
        var aim = new Point(51, 51);
        var bounds = Assert.IsType<Rect>(CaptureLoupe.Place(aim, pointer, viewport, 35, [crop, controls]));
        Assert.True(bounds.Top >= 39);
        Assert.True(new Rect(viewport).Contains(bounds));
        Assert.False(bounds.Intersects(crop));
        Assert.False(bounds.Intersects(controls));
        Assert.False(bounds.Contains(pointer));
        Assert.False(bounds.Contains(aim));
        Assert.Null(CaptureLoupe.Place(aim, pointer, viewport, 35, [new Rect(viewport)]));
    }

    /// <summary>Enables the loupe through its real button, leaves selection input intact and takes no additional frame.</summary>
    [Fact]
    public async Task FrozenLoupeIsExplicitNoninteractiveAndLeavesWithTheSource()
    {
        await RunEditorAsync(ScreenshotTiming.Frozen, knownDisplay: true, async (window, editor, capture, token) =>
        {
            var toggle = editor.FindControl<ToggleButton>("LoupeToggle")!;
            var loupe = editor.FindControl<Border>("LoupeFrame")!;
            var marquee = editor.FindControl<Rectangle>("Marquee")!;
            Assert.Equal("Pixel loupe", AutomationProperties.GetName(toggle));
            Assert.False(loupe.IsVisible);

            var pointer = new Point(64, 190);
            Click(window, toggle);
            window.MouseMove(pointer);
            while (!loupe.IsVisible)
            {
                await Task.Delay(10, token);
            }
            Assert.True(toggle.IsChecked);
            Assert.False(loupe.IsHitTestVisible);
            Assert.False(marquee.IsVisible);
            window.UpdateLayout();
            Assert.False(loupe.Bounds.Contains(pointer));
            Assert.Equal(1, capture.Reads);

            Click(window, toggle);
            Assert.False(toggle.IsChecked);
            Assert.False(loupe.IsVisible);

            Click(window, toggle);
            window.MouseMove(pointer + new Vector(1, 0));
            while (!loupe.IsVisible)
            {
                await Task.Delay(10, token);
            }
            window.UpdateLayout();
            var start = loupe.Bounds.Center;
            var end = start + new Vector(170, 170);
            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            window.MouseUp(end, MouseButton.Left);
            window.UpdateLayout();
            Assert.Equal(new Rect(start, end), marquee.Bounds);
            Assert.True(editor.IsFocused);

            Click(window, toggle);
            Click(window, toggle);
            Assert.True(toggle.Focus(NavigationMethod.Tab));
            Assert.True(toggle.IsChecked);
            window.KeyPress(Key.Right, RawInputModifiers.Shift, PhysicalKey.ArrowRight, null);
            window.UpdateLayout();
            Assert.True(marquee.Bounds.Right > end.X);
            if (loupe.IsVisible)
            {
                Assert.False(loupe.Bounds.Intersects(marquee.Bounds));
                Assert.False(loupe.Bounds.Contains(end));
            }
            Assert.Equal(1, capture.Reads);

            Click(window, editor.FindControl<Button>("LiveFrame")!);
            Assert.False(toggle.IsChecked);
            Assert.False(loupe.IsVisible);
            Assert.Equal(1, capture.Reads);
        });
    }

    /// <summary>Explains missing pixels or display mapping without taking a replacement capture.</summary>
    [Theory]
    [InlineData(ScreenshotTiming.Live, true, "To use the loupe, choose At shortcut or Freeze now in the frame controls.")]
    [InlineData(ScreenshotTiming.Frozen, false, "The loupe needs a frozen frame that matches this display.")]
    public async Task UnavailableSourceExplainsWhyWithoutSampling(ScreenshotTiming timing, bool knownDisplay, string help)
    {
        await RunEditorAsync(timing, knownDisplay, (window, editor, capture, _) =>
        {
            var toggle = editor.FindControl<ToggleButton>("LoupeToggle")!;
            Click(window, toggle);
            Assert.False(toggle.IsChecked);
            Assert.False(editor.FindControl<Border>("LoupeFrame")!.IsVisible);
            Assert.Equal(help, AutomationProperties.GetHelpText(toggle));
            Assert.Equal(help, editor.FindControl<TextBlock>("ToolTipLine")!.Text);
            Assert.Equal(1, capture.Reads);
            return Task.CompletedTask;
        });
    }

    /// <summary>Runs a desktop editor with a synthetic frame and waits for its resources to close.</summary>
    private static async Task RunEditorAsync(ScreenshotTiming timing, bool knownDisplay,
        Func<Window, ScreenshotOverlayWindow, SyntheticCapture, CancellationToken, Task> check)
    {
        var session = HeadlessTestHost.For<ScreenshotEditorTests.ScreenshotEditorApplication>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await session.Dispatch<bool>(async () =>
        {
            var probe = new Window();
            var bounds = probe.Screens.Primary!.Bounds;
            probe.Close();
            var capture = new SyntheticCapture(bounds);
            await using var scenario = new FeedbackCaptureTests.CaptureScenario();
            var editor = new ScreenshotOverlayWindow(capture, new LocalizationService(), scenario.Capture,
                new AppSettings { ScreenshotTiming = timing }, scenario);
            var running = editor.RunAsync(_ => ValueTask.FromResult<PixelPoint?>(null),
                knownDisplay ? ScreenshotOverlayWindow.DescribeDesktopDisplay : _ => null);
            try
            {
                while (TopLevel.GetTopLevel(editor) is not Window { IsVisible: true } && !running.IsCompleted)
                {
                    await Task.Delay(10, timeout.Token);
                }

                var window = Assert.IsType<Window>(TopLevel.GetTopLevel(editor));
                await check(window, editor, capture, timeout.Token);
                return true;
            }
            finally
            {
                await editor.StopAsync().WaitAsync(TimeSpan.FromSeconds(2));
                await running.WaitAsync(TimeSpan.FromSeconds(2));
            }
        }, CancellationToken.None);
    }

    /// <summary>Activates a real visible button with headless pointer input.</summary>
    private static void Click(Window window, Button button)
    {
        window.UpdateLayout();
        Assert.True(button.IsEffectivelyVisible);
        var center = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
        window.MouseDown(center, MouseButton.Left);
        window.MouseUp(center, MouseButton.Left);
    }

    /// <summary>Supplies known pixels without reading a native desktop or creating a file.</summary>
    private sealed class SyntheticCapture(PixelRect bounds) : IScreenCaptureService
    {
        internal int Reads { get; private set; }

        /// <summary>Produces one PNG for the test display and counts every request for it.</summary>
        public Task<ScreenCaptureResult?> CaptureScreenAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Reads++;
            using var bitmap = new SKBitmap(bounds.Width, bounds.Height);
            bitmap.Erase(SKColors.CornflowerBlue);
            using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            return Task.FromResult<ScreenCaptureResult?>(new ScreenCaptureResult(png.ToArray(), bounds.Width, bounds.Height)
            {
                DesktopOrigin = new ScreenPoint(bounds.X, bounds.Y)
            });
        }

        /// <summary>Rejects any attempt to sample the native desktop in the test.</summary>
        public Task<ScreenCaptureResult?> CaptureRegionAsync(double x, double y, double width, double height,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
