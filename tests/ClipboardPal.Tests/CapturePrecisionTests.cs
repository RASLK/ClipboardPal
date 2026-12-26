using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Platform;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Platform;
using SkiaSharp;

namespace ClipboardPal.Tests;

[Collection("Feedback rendering")]
public sealed class CapturePrecisionTests
{
    /// <summary>Confines reuse to the session and to the recorded display, scale and viewport.</summary>
    [Fact]
    public void ReuseRequiresTheSameDisplayAndCoordinateSpace()
    {
        var display = new CaptureDisplay("Synthetic", 1, new Rect(-1200, 0, 1200, 800), 2);
        var viewport = new Size(600, 400);
        var region = new Rect(50, 25, 210, 180);
        var memory = new LastCaptureSelection();

        Assert.Null(memory.Find(display, viewport));
        memory.Remember(display, viewport, region);
        Assert.Equal<Rect?>(region, memory.Find(display, viewport));
        Assert.Null(memory.Find(display with { Id = 2 }, viewport));
        Assert.Null(memory.Find(display with { Bounds = new Rect(0, 0, 1200, 800) }, viewport));
        Assert.Null(memory.Find(display with { Scaling = 1 }, viewport));
        Assert.Null(memory.Find(display with { Orientation = ScreenOrientation.LandscapeFlipped }, viewport));
        Assert.Null(memory.Find(display, new Size(600, 399)));
        Assert.Null(new LastCaptureSelection().Find(display, viewport));
        memory.Forget();
        Assert.Null(memory.Find(display, viewport));
    }

    /// <summary>Preserves the opposite axis and advances exactly one physical pixel on scaled desktop hosts.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(1.25)]
    [InlineData(2)]
    public void NudgeStepsOnTheCaptureGrid(double scaling)
    {
        var region = new Rect(10 / scaling, 12 / scaling, 30 / scaling, 40 / scaling);
        var viewport = new Size(160, 160);
        var moved = CaptureSelection.Nudge(region, viewport, new Vector(scaling, scaling), 1, 0, resize: false);
        Assert.Equal(11, moved.Left * scaling, 8);
        Assert.Equal(41, moved.Right * scaling, 8);
        Assert.Equal(region.Top, moved.Top);
        Assert.Equal(region.Bottom, moved.Bottom, 8);

        var resized = CaptureSelection.Nudge(region, viewport, new Vector(scaling, scaling), 0, 1, resize: true);
        Assert.Equal(region.Top, resized.Top);
        Assert.Equal(53, resized.Bottom * scaling, 8);
        Assert.Equal(region.Left, resized.Left);
        Assert.Equal(region.Right, resized.Right, 8);
    }

    /// <summary>Does not shrink a minimum selection or grow a crop outside the work surface.</summary>
    [Fact]
    public void NudgeStopsAtViewportAndMinimumSize()
    {
        var viewport = new Size(40, 30);
        var right = new Rect(36, 20, 4, 10);
        var fractional = new Rect(4.4, 1, 4.6, 8);
        var scaling = new Vector(1, 1);

        Assert.Equal(right, CaptureSelection.Nudge(right, viewport, scaling, 1, 0, resize: false));
        Assert.Equal(right, CaptureSelection.Nudge(right, viewport, scaling, 1, 0, resize: true));
        Assert.Equal(fractional, CaptureSelection.Nudge(fractional, viewport, scaling, -1, 0, resize: true));
    }

    /// <summary>Rejects truncated and unrelated bytes before inspecting PNG dimensions.</summary>
    [Fact]
    public void ReadPngSizeRejectsMissingHeader()
    {
        Assert.Equal((0, 0), PlatformScreenCaptureService.ReadPngSize([137, 80, 78, 71]));
        Assert.Equal((0, 0), PlatformScreenCaptureService.ReadPngSize(new byte[64]));
    }

    /// <summary>Moves the frozen crop by one output pixel when one point spans two pixels.</summary>
    [Fact]
    public void RetinaFrozenNudgeChangesTheExportByOnePixel()
    {
        var viewport = new Size(100, 80);
        var original = new Rect(10, 10, 20, 20);
        using var display = new SKBitmap(200, 160);
        display.Erase(SKColors.Blue);
        display.SetPixel(20, 20, SKColors.Red);
        display.SetPixel(21, 20, SKColors.Green);
        using var data = display.Encode(SKEncodedImageFormat.Png, 100);
        var png = data.ToArray();
        var size = PlatformScreenCaptureService.ReadPngSize(png);
        var scaling = new Vector(size.Width / viewport.Width, size.Height / viewport.Height);

        var moved = CaptureSelection.Nudge(original, viewport, scaling, 1, 0, resize: false);
        using var first = SKBitmap.Decode(CaptureRenderer.CropFrozen(png, null, viewport, original));
        using var second = SKBitmap.Decode(CaptureRenderer.CropFrozen(png, null, viewport, moved));
        Assert.Equal(first.Info.Size, second.Info.Size);
        Assert.Equal(SKColors.Red, first.GetPixel(0, 0));
        Assert.Equal(SKColors.Green, second.GetPixel(0, 0));
    }

    /// <summary>Routes arrows to the workspace in selection mode and leaves the annotation slider in control.</summary>
    [Fact]
    public async Task WorkspaceArrowsKeepTheirFocusAndToolBoundaries()
    {
        var session = HeadlessTestHost.For<ScreenshotEditorTests.ScreenshotEditorApplication>();
        await session.Dispatch(() =>
        {
            var editor = new ScreenshotOverlayWindow(null!, new LocalizationService(), null!, new AppSettings(), null!);
            var window = new Window { Width = 900, Height = 680, Content = editor };
            window.Show();
            try
            {
                window.UpdateLayout();
                var start = new Point(64, 130);
                var end = new Point(284, 290);
                window.MouseDown(start, MouseButton.Left);
                window.MouseMove(end, RawInputModifiers.LeftMouseButton);
                window.MouseUp(end, MouseButton.Left);
                Assert.True(editor.IsFocused);

                window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
                window.KeyPress(Key.Down, RawInputModifiers.Shift, PhysicalKey.ArrowDown, null);
                window.UpdateLayout();
                var marquee = editor.FindControl<Rectangle>("Marquee")!;
                var adjusted = new Rect(65, 130, 220, 161);
                Assert.Equal(adjusted, marquee.Bounds);

                window.KeyPress(Key.D2, RawInputModifiers.Alt, PhysicalKey.Digit2, null);
                editor.FindControl<RadioButton>("PencilButton")!.IsChecked = true;
                window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
                Assert.Equal(adjusted, marquee.Bounds);
                Assert.False(editor.FindControl<Button>("PrecisionButton")!.IsEnabled);

                var slider = editor.FindControl<Slider>("WidthSlider")!;
                window.UpdateLayout();
                Assert.True(slider.Focus());
                var width = slider.Value;
                window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
                window.UpdateLayout();
                Assert.True(slider.Value > width);
                Assert.Equal(adjusted, marquee.Bounds);
                Assert.Empty(editor.FindControl<Panel>("AnnotationLayer")!.Children);
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);
    }

    /// <summary>Reopens the last area only on request and captures the new session's pixels.</summary>
    [Fact]
    public async Task RepeatUsesNewPixelsAndEscapeWithoutExplicitRepeatCancels()
    {
        var session = HeadlessTestHost.For<ScreenshotEditorTests.ScreenshotEditorApplication>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await session.Dispatch<bool>(async () =>
        {
            var display = new Window();
            var bounds = display.Screens.Primary!.Bounds;
            display.Close();
            await using var scenario = new FeedbackCaptureTests.CaptureScenario();
            var writes = new List<byte[]>();
            scenario.Clipboard.ImageWrite = bytes => { writes.Add(bytes); return Task.CompletedTask; };
            var memory = new LastCaptureSelection();
            var settings = new AppSettings { ScreenshotTiming = ScreenshotTiming.Frozen, ScreenshotEscSavesOcrText = false };
            var region = new Rect(50, 180, 110, 75);

            await Run(SKColors.Red, (window, _) =>
            {
                window.MouseDown(region.TopLeft, MouseButton.Left);
                window.MouseMove(region.BottomRight, RawInputModifiers.LeftMouseButton);
                window.MouseUp(region.BottomRight, MouseButton.Left);
            });
            Assert.Single(writes);

            await Run(SKColors.Blue, (_, editor) =>
            {
                Assert.True(editor.FindControl<Button>("RepeatSelectionButton")!.IsEffectivelyVisible);
                Assert.False(editor.FindControl<Rectangle>("Marquee")!.IsVisible);
            });
            Assert.Single(writes);

            await Run(SKColors.Green, (window, editor) =>
            {
                Click(window, editor, "RepeatSelectionButton");
                window.UpdateLayout();
                Assert.Equal(region, editor.FindControl<Rectangle>("Marquee")!.Bounds);
                Assert.Equal("110 × 75 px", editor.FindControl<TextBlock>("SizeText")!.Text);
                Assert.Single(writes);
            });
            Assert.Equal(2, writes.Count);
            using var first = SKBitmap.Decode(writes[0]);
            using var repeated = SKBitmap.Decode(writes[1]);
            Assert.Equal(new SKSizeI(110, 75), repeated.Info.Size);
            Assert.Equal(SKColors.Red, first.GetPixel(10, 10));
            Assert.Equal(SKColors.Green, repeated.GetPixel(10, 10));
            return true;

            // Reopen the editor with new pixels while retaining the same selection memory.
            Task Run(SKColor color, Action<Window, ScreenshotOverlayWindow> check) =>
                RunEditorAsync(new SolidCapture(bounds, color), scenario, settings, memory, timeout.Token,
                    async (window, editor) =>
                    {
                        check(window, editor);
                        await editor.HandleEscapeAsync();
                    });
        }, CancellationToken.None);
    }

    /// <summary>Aborts a delayed live action if its crop loses the original screen before or during capture.</summary>
    [Theory]
    [InlineData("FreezeNow", false, true)]
    [InlineData("FreezeNow", true, true)]
    [InlineData("BurstButton", false, true)]
    [InlineData("CopyButton", false, true)]
    [InlineData("RecordButton", false, true)]
    [InlineData("FreezeNow", true, false)]
    [InlineData("BurstButton", false, false)]
    [InlineData("CopyButton", false, false)]
    [InlineData("RecordButton", false, false)]
    public async Task CaptureAreaRejectsAChangedDisplayWhenTheHostIsHidden(string command, bool changeDuringRead,
        bool restored)
    {
        var session = HeadlessTestHost.For<ScreenshotEditorTests.ScreenshotEditorApplication>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await session.Dispatch<bool>(async () =>
        {
            var display = new Window();
            var bounds = display.Screens.Primary!.Bounds;
            display.Close();
            await using var scenario = new FeedbackCaptureTests.CaptureScenario();
            var writes = 0;
            scenario.Clipboard.ImageWrite = _ => { writes++; return Task.CompletedTask; };
            var memory = new LastCaptureSelection();
            var settings = new AppSettings { ScreenshotTiming = ScreenshotTiming.Live, ScreenshotEscSavesOcrText = false };

            await RunEditorAsync(new SolidCapture(bounds, SKColors.Red), scenario, settings, memory, timeout.Token,
                async (window, editor) =>
                {
                    window.MouseDown(new Point(50, 180), MouseButton.Left);
                    window.MouseMove(new Point(160, 255), RawInputModifiers.LeftMouseButton);
                    window.MouseUp(new Point(160, 255), MouseButton.Left);
                    await editor.HandleEscapeAsync();
                });
            Assert.Equal(1, writes);

            var source = new SolidCapture(bounds, SKColors.Green);
            await RunEditorAsync(source, scenario, settings, memory, timeout.Token, (window, editor) =>
            {
                if (restored)
                {
                    Click(window, editor, "RepeatSelectionButton");
                }
                else
                {
                    window.MouseDown(new Point(50, 180), MouseButton.Left);
                    window.MouseMove(new Point(160, 255), RawInputModifiers.LeftMouseButton);
                    window.MouseUp(new Point(160, 255), MouseButton.Left);
                }
                Assert.True(editor.FindControl<Rectangle>("Marquee")!.IsVisible);
                Assert.Equal("110 × 75 screen px", editor.FindControl<TextBlock>("SizeText")!.Text);
                if (changeDuringRead)
                {
                    source.OnRead = () => window.Position = new PixelPoint(160, 0);
                }
                if (command == "RecordButton")
                {
                    Click(window, editor, "RecordingGoal");
                }
                Click(window, editor, command);
                Assert.False(window.IsVisible);
                if (!changeDuringRead)
                {
                    window.Position = new PixelPoint(160, 0);
                }
                return Task.CompletedTask;
            });
            Assert.Equal(changeDuringRead ? 2 : 1, source.Reads);
            Assert.Equal(1, writes);
            Assert.Equal(FeedbackKind.Failure, scenario.Feedback[^1].Kind);
            Assert.Equal("Display changed. Start a new capture.", scenario.Feedback[^1].Caption);
            return true;
        }, CancellationToken.None);
    }

    /// <summary>Runs the real editor lifecycle in a headless desktop window.</summary>
    private static async Task RunEditorAsync(SolidCapture capture, FeedbackCaptureTests.CaptureScenario scenario,
        AppSettings settings, LastCaptureSelection memory, CancellationToken token,
        Func<Window, ScreenshotOverlayWindow, Task> check)
    {
        var editor = new ScreenshotOverlayWindow(capture, new LocalizationService(),
            scenario.Capture, settings, scenario) { LastSelection = memory };
        var running = editor.RunAsync(_ => ValueTask.FromResult<PixelPoint?>(null));
        try
        {
            while (TopLevel.GetTopLevel(editor) is not Window { IsVisible: true } && !running.IsCompleted)
            {
                await Task.Delay(10, token);
            }
            var window = Assert.IsType<Window>(TopLevel.GetTopLevel(editor));
            window.UpdateLayout();
            await check(window, editor);
            await running.WaitAsync(token);
        }
        finally
        {
            await editor.StopAsync().WaitAsync(TimeSpan.FromSeconds(2));
        }
    }

    /// <summary>Invokes a visible editor command through actual headless pointer input.</summary>
    private static void Click(Window window, ScreenshotOverlayWindow editor, string name)
    {
        window.UpdateLayout();
        var button = editor.FindControl<Button>(name)!;
        Assert.True(button.IsEffectivelyVisible);
        var center = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
        window.MouseDown(center, MouseButton.Left);
        window.MouseUp(center, MouseButton.Left);
    }

    /// <summary>Supplies one synthetic solid-color desktop and its origin.</summary>
    private sealed class SolidCapture(PixelRect bounds, SKColor color) : IScreenCaptureService
    {
        public int Reads { get; private set; }
        public Action? OnRead { get; set; }

        /// <summary>Returns a solid PNG for the test display.</summary>
        public Task<ScreenCaptureResult?> CaptureScreenAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Reads++;
            OnRead?.Invoke();
            using var bitmap = new SKBitmap(bounds.Width, bounds.Height);
            bitmap.Erase(color);
            using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            return Task.FromResult<ScreenCaptureResult?>(new ScreenCaptureResult(png.ToArray(), bounds.Width, bounds.Height)
            {
                DesktopOrigin = new ScreenPoint(bounds.X, bounds.Y)
            });
        }

        /// <summary>Rejects native region reads in the desktop-only fixture.</summary>
        public Task<ScreenCaptureResult?> CaptureRegionAsync(double x, double y, double width, double height,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
