using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Platform;
using SkiaSharp;

namespace ClipboardPal.Tests;

[Collection("Feedback rendering")]
public sealed class CapturePrecisionConstraintTests
{
    /// <summary>Keeps exact dimensions and viewport boundaries when the fixed crop is moved on a nonintegral grid.</summary>
    [Fact]
    public void FixedSizeClampsPositionWithoutClipping()
    {
        var grid = new CaptureRegionGrid(new Size(400, 280), new Vector(1.25, 1.25));
        var size = new PixelSize(113, 71);
        Assert.False(grid.Fits(new PixelSize(501, 350)));
        Assert.False(grid.Fits(new PixelSize(4, 5)));
        Assert.True(grid.Fits(new PixelSize(5, 5)));
        Assert.True(grid.Fits(size));

        var crop = grid.Place(new Point(399, 279), size);
        Assert.Equal(size, grid.Measure(crop));
        Assert.Equal(400, crop.Right, 8);
        Assert.Equal(280, crop.Bottom, 8);
        Assert.Equal(crop, grid.Nudge(crop, 1, 0, resize: false, null));
        Assert.Equal(crop, grid.Nudge(crop, -1, 0, resize: true, null));
        var moved = grid.Nudge(crop, -1, 0, resize: false, null);
        Assert.Equal(crop.X - 0.8, moved.X, 8);
        Assert.Equal(size, grid.Measure(moved));
    }

    /// <summary>Fitting an exact ratio never adds pixels on either side of the original selection.</summary>
    [Fact]
    public void FittingRatioStaysWithinOriginalCapturePixels()
    {
        var grid = new CaptureRegionGrid(new Size(400, 280), new Vector(2, 2));
        var original = new Rect(12, 14, 52, 30);
        var pair = new PixelSize(16, 9);
        Assert.Equal(new PixelSize(104, 60), grid.Measure(original));
        var fitted = Assert.IsType<Rect>(grid.Fit(original, pair));
        Assert.Equal(original.TopLeft, fitted.TopLeft);
        Assert.Equal(new PixelSize(96, 54), grid.Measure(fitted));
        Assert.True(original.Contains(fitted));
        Assert.Null(grid.Fit(new Rect(12, 14, 7.5, 30), pair));
    }

    /// <summary>Preserves the exact source ratio at monitor edges, during handle drag and after a keyboard step.</summary>
    [Fact]
    public void RatioHoldsAtOppositeCornersAndOnEitherScaleAxis()
    {
        var grid = new CaptureRegionGrid(new Size(120, 80), new Vector(2, 1.25));
        var pair = new PixelSize(16, 9);
        var anchor = new Point(110, 72);
        var drawn = Assert.IsType<Rect>(grid.DrawRatio(anchor, default, pair));
        Assert.Equal(anchor.X, drawn.Right, 8);
        Assert.Equal(anchor.Y, drawn.Bottom, 8);
        Assert.True(drawn.X >= 0);
        Assert.True(drawn.Y >= 0);
        var size = grid.Measure(drawn);
        Assert.Equal(size.Width * 9, size.Height * 16);

        var fitted = Assert.IsType<Rect>(grid.Fit(new Rect(30, 25, 40, 35), pair));
        var resized = Assert.IsType<Rect>(grid.ResizeRatio(fitted, new Vector(-200, 0), -1, 0, pair));
        Assert.Equal(fitted.Right, resized.Right, 8);
        Assert.InRange(Math.Abs(fitted.Center.Y - resized.Center.Y), 0, 0.400001);
        size = grid.Measure(resized);
        Assert.Equal(size.Width * 9, size.Height * 16);

        var nudged = grid.Nudge(fitted, 0, 1, resize: true, pair);
        Assert.Equal(fitted.TopLeft, nudged.TopLeft);
        Assert.Equal(grid.Measure(fitted).Width + 16, grid.Measure(nudged).Width);
        Assert.Equal(grid.Measure(fitted).Height + 9, grid.Measure(nudged).Height);
        Assert.Null(grid.DrawRatio(new Point(119, 79), new Point(120, 80), pair));
    }

    /// <summary>Applies an exact preset through the menu and keeps it through a keyboard resize and a new drag.</summary>
    [Fact]
    public async Task RatioPresetSurvivesGesturesAndReleasesOnAFrozenToLiveTransition()
    {
        await InEditorAsync(ScreenshotTiming.Frozen, new LastCaptureSelection(), true, (window, editor, source, _) =>
        {
            Draw(window, new Point(50, 180), new Point(210, 280));
            window.UpdateLayout();
            OpenPrecision(editor).SelectedItem = "16:9";
            ApplyDraft(editor);
            window.UpdateLayout();
            var before = Crop(editor);
            Assert.Equal(before.Width * 9, before.Height * 16);

            window.KeyPress(Key.Right, RawInputModifiers.Shift, PhysicalKey.ArrowRight, null);
            window.UpdateLayout();
            var larger = Crop(editor);
            Assert.Equal(before.Width + 8, larger.Width);
            Assert.Equal(before.Height + 4.5, larger.Height);

            var edge = new Point(window.ClientSize.Width - 2, window.ClientSize.Height - 2);
            Draw(window, edge, edge - new Vector(130, 170));
            window.UpdateLayout();
            var drawn = Crop(editor);
            Assert.Equal(drawn.Width * 9, drawn.Height * 16);
            Assert.True(drawn.Width > 0);
            Assert.Equal(edge.X, drawn.Right, 8);
            Assert.Equal(edge.Y, drawn.Bottom, 8);

            editor.FindControl<Button>("LiveFrame")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.UpdateLayout();
            Assert.Equal("Free", OpenPrecision(editor).SelectedItem);
            Assert.Equal(1, source.Reads);
            return Task.CompletedTask;
        });
    }

    /// <summary>Syncs untouched fields with the precise resize commands while retaining user-entered values.</summary>
    [Fact]
    public async Task FixedDraftTracksPrecisionResizeUntilAFieldIsEdited()
    {
        await InEditorAsync(ScreenshotTiming.Frozen, new LastCaptureSelection(), true, (window, editor, source, _) =>
        {
            Draw(window, new Point(50, 180), new Point(210, 280));
            window.UpdateLayout();
            var mode = OpenPrecision(editor);
            var resize = editor.FindControl<StackPanel>("PreciseResize")!;
            var right = resize.Children.OfType<Button>().Single(button => button.Content is "→");
            var down = resize.Children.OfType<Button>().Single(button => button.Content is "↓");
            var width = editor.FindControl<TextBox>("ConstraintWidth")!;
            var height = editor.FindControl<TextBox>("ConstraintHeight")!;

            right.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            mode.SelectedItem = "Fixed size";
            Assert.Equal("321", width.Text);
            Assert.Equal("200", height.Text);
            width.Text = "322";
            right.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            right.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            down.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("322", width.Text);
            Assert.Equal("201", height.Text);
            ApplyDraft(editor);
            window.UpdateLayout();
            Assert.Equal(new Size(161, 100.5), Crop(editor).Size);
            Assert.Equal(1, source.Reads);
            return Task.CompletedTask;
        });
    }

    /// <summary>Exercises the menu draft and fixed selection through the real editor and its frozen export.</summary>
    [Fact]
    public async Task FixedDraftAppliesExplicitlyAndExportsOriginalPixelDimensions()
    {
        var last = new LastCaptureSelection();
        await InEditorAsync(ScreenshotTiming.Frozen, last, true, async (window, editor, source, scenario) =>
        {
            var writes = new List<byte[]>();
            scenario.Clipboard.ImageWrite = bytes => { writes.Add(bytes); return Task.CompletedTask; };
            Draw(window, new Point(70, 180), new Point(230, 300));
            window.UpdateLayout();
            var original = Crop(editor);
            var mode = OpenPrecision(editor);
            var width = editor.FindControl<TextBox>("ConstraintWidth")!;
            var height = editor.FindControl<TextBox>("ConstraintHeight")!;
            Assert.Equal("Free", mode.SelectedItem);
            mode.SelectedItem = "Fixed size";
            Assert.Equal("px", editor.FindControl<TextBlock>("ConstraintUnits")!.Text);
            width.Text = "999999";
            height.Text = "71";
            ApplyDraft(editor);
            Assert.True(editor.FindControl<TextBlock>("ConstraintError")!.IsVisible);
            Assert.Equal(original, Crop(editor));

            width.Text = "113";
            await editor.HandleEscapeAsync();
            Assert.Equal(original, Crop(editor));
            Assert.Empty(writes);

            mode = OpenPrecision(editor);
            mode.SelectedItem = "Fixed size";
            width.Text = "113";
            height.Text = "71";
            ApplyDraft(editor);
            window.UpdateLayout();
            Assert.Equal(new Size(56.5, 35.5), Crop(editor).Size);
            Assert.Equal(Crop(editor), editor.FindControl<Rectangle>("MarqueeOutline")!.Bounds);
            Assert.False(editor.FindControl<StackPanel>("PreciseResize")!.IsEnabled);
            window.KeyPress(Key.Right, RawInputModifiers.Shift, PhysicalKey.ArrowRight, null);
            window.UpdateLayout();
            Assert.Equal(new Size(56.5, 35.5), Crop(editor).Size);

            var atEdge = new Point(window.ClientSize.Width - 2, window.ClientSize.Height - 2);
            window.MouseDown(atEdge, MouseButton.Left);
            window.MouseUp(atEdge, MouseButton.Left);
            window.UpdateLayout();
            Assert.Equal(new Size(56.5, 35.5), Crop(editor).Size);
            Assert.Equal(window.ClientSize.Width, Crop(editor).Right, 8);
            Assert.Equal(window.ClientSize.Height, Crop(editor).Bottom, 8);

            await editor.HandleEscapeAsync();
            using var png = SKBitmap.Decode(Assert.Single(writes));
            Assert.Equal(new SKSizeI(113, 71), png.Info.Size);
            Assert.Equal(1, source.Reads);
        });

        await InEditorAsync(ScreenshotTiming.Frozen, last, true, (window, editor, _, _) =>
        {
            var repeat = editor.FindControl<Button>("RepeatSelectionButton")!;
            Assert.True(repeat.IsVisible);
            repeat.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.UpdateLayout();
            Assert.Equal(new Size(56.5, 35.5), Crop(editor).Size);
            Assert.Equal("Free", OpenPrecision(editor).SelectedItem);
            Assert.True(editor.FindControl<StackPanel>("PreciseResize")!.IsEnabled);
            return Task.CompletedTask;
        });
    }

    /// <summary>Keeps live dimensions in screen units and rejects a lock when the display cannot be matched.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LiveGridAdvertisesScreenPixelsWhenSupported(bool knownDisplay)
    {
        await InEditorAsync(ScreenshotTiming.Live, new LastCaptureSelection(), knownDisplay, (window, editor, source, _) =>
        {
            Draw(window, new Point(50, 180), new Point(170, 260));
            window.UpdateLayout();
            var crop = Crop(editor);
            var mode = OpenPrecision(editor);
            Assert.Equal(knownDisplay, mode.IsEnabled);
            if (knownDisplay)
            {
                mode.SelectedItem = "Fixed size";
                Assert.Equal("screen px", editor.FindControl<TextBlock>("ConstraintUnits")!.Text);
            }
            else
            {
                Assert.True(editor.FindControl<TextBlock>("ConstraintError")!.IsVisible);
            }
            Assert.Equal(crop, Crop(editor));
            Assert.Equal(1, source.Reads);
            return Task.CompletedTask;
        });
    }

    /// <summary>Renders the actual precision menu for opt-in workflow documentation with synthetic pixels.</summary>
    [Fact]
    public async Task RenderPrecisionMenuDocumentation()
    {
        var directory = Environment.GetEnvironmentVariable("CLIPBOARDPAL_WORKFLOW_CAPTURE_DIR");
        if (string.IsNullOrEmpty(directory))
        {
            return;
        }

        var localization = new LocalizationService();
        localization.SetLanguage(UiLanguage.Russian);
        await InEditorAsync(ScreenshotTiming.Frozen, new LastCaptureSelection(), true, (window, editor, _, _) =>
        {
            Draw(window, new Point(50, 180), new Point(210, 280));
            window.UpdateLayout();
            var mode = OpenPrecision(editor);
            mode.SelectedItem = localization["shot.selection.constraint.fixed"];
            var menuHost = TopLevel.GetTopLevel(mode);
            Assert.NotNull(menuHost);
            menuHost.UpdateLayout();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
            using var frame = menuHost.CaptureRenderedFrame();
            Assert.NotNull(frame);
            frame.Save(System.IO.Path.Combine(directory, "precision-selection.ru.png"));
            return Task.CompletedTask;
        }, localization);
    }

    /// <summary>Opens the real editor menu and triggers the user's draft-application command.</summary>
    private static ComboBox OpenPrecision(ScreenshotOverlayWindow editor)
    {
        var button = editor.FindControl<Button>("PrecisionButton")!;
        button.Flyout!.ShowAt(button);
        return editor.FindControl<ComboBox>("ConstraintMode")!;
    }

    /// <summary>Applies the selected precision option through its routed button event.</summary>
    private static void ApplyDraft(ScreenshotOverlayWindow editor) =>
        editor.FindControl<Button>("ConstraintApply")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    /// <summary>Reads the same marquee geometry the user adjusts.</summary>
    private static Rect Crop(ScreenshotOverlayWindow editor) => editor.FindControl<Rectangle>("Marquee")!.Bounds;

    /// <summary>Draws a crop with the editor's normal pointer route.</summary>
    private static void Draw(Window window, Point start, Point end)
    {
        window.UpdateLayout();
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        window.MouseUp(end, MouseButton.Left);
    }

    /// <summary>Hosts a synthetic screenshot and uses a fake clipboard for optional confirmation.</summary>
    private static async Task InEditorAsync(ScreenshotTiming timing, LastCaptureSelection last, bool knownDisplay,
        Func<Window, ScreenshotOverlayWindow, SyntheticCapture, FeedbackCaptureTests.CaptureScenario, Task> check,
        LocalizationService? localization = null)
    {
        var session = HeadlessTestHost.For<ScreenshotEditorTests.ScreenshotEditorApplication>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await session.Dispatch<bool>(async () =>
        {
            var probe = new Window();
            var screen = probe.Screens.Primary!.Bounds;
            probe.Close();
            var capture = new SyntheticCapture(new PixelSize(2 * screen.Width, 2 * screen.Height));
            await using var scenario = new FeedbackCaptureTests.CaptureScenario();
            var editor = new ScreenshotOverlayWindow(capture, localization ?? new LocalizationService(), scenario.Capture,
                new AppSettings { ScreenshotTiming = timing, ScreenshotEscSavesOcrText = false }, scenario)
            {
                LastSelection = last
            };
            var running = editor.RunAsync(_ => ValueTask.FromResult<PixelPoint?>(null),
                knownDisplay ? ScreenshotOverlayWindow.DescribeDesktopDisplay : _ => null);
            try
            {
                while (TopLevel.GetTopLevel(editor) is not Window { IsVisible: true } && !running.IsCompleted)
                {
                    await Task.Delay(10, timeout.Token);
                }

                var window = Assert.IsType<Window>(TopLevel.GetTopLevel(editor));
                await check(window, editor, capture, scenario).WaitAsync(timeout.Token);
                return true;
            }
            finally
            {
                await editor.StopAsync().WaitAsync(TimeSpan.FromSeconds(2));
                await running.WaitAsync(TimeSpan.FromSeconds(2));
            }
        }, CancellationToken.None);
    }

    /// <summary>Returns a synthetic 2× source without querying a native desktop.</summary>
    private sealed class SyntheticCapture(PixelSize pixels) : IScreenCaptureService
    {
        internal int Reads { get; private set; }

        /// <summary>Supplies a synthetic PNG at the configured source pixel resolution.</summary>
        public Task<ScreenCaptureResult?> CaptureScreenAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Reads++;
            using var bitmap = new SKBitmap(pixels.Width, pixels.Height);
            bitmap.Erase(SKColors.CornflowerBlue);
            using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            return Task.FromResult<ScreenCaptureResult?>(new ScreenCaptureResult(png.ToArray(), pixels.Width, pixels.Height));
        }

        /// <summary>Disallows native region capture in the headless fixture.</summary>
        public Task<ScreenCaptureResult?> CaptureRegionAsync(double x, double y, double width, double height,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
