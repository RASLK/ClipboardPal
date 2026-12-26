using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using SkiaSharp;

namespace ClipboardPal.Tests;

[Collection("Feedback rendering")]
public sealed class OcrRegionCanvasTests
{
    /// <summary>Maps a reduced preview to the original pixels, clips at the image edge, and creates nested areas.</summary>
    [Fact]
    public Task DrawsMultipleSourcePixelCropsThroughTheViewport() => WithCanvasAsync((window, canvas) =>
    {
        var regions = new List<PixelRect>();
        canvas.RegionAdded += region =>
        {
            regions.Add(region);
            canvas.SetRegions(regions, regions.Count - 1);
        };

        Drag(window, new Point(25, 25), new Point(110, 120));
        Drag(window, new Point(60, 80), new Point(120, 80));
        Assert.Empty(regions);

        var end = new Point(24.5, 31);
        window.MouseDown(new Point(105.25, 130.75), MouseButton.Left);
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        Assert.Empty(regions);
        window.MouseUp(end, MouseButton.Left);
        Assert.Equal(new PixelRect(49, 0, 162, 162), Assert.Single(regions));

        Drag(window, new Point(300, 175), new Point(450, 275));
        Drag(window, new Point(60, 70), new Point(88, 89), RawInputModifiers.Shift);
        Assert.Equal(new[]
        {
            new PixelRect(49, 0, 162, 162),
            new PixelRect(600, 250, 200, 150),
            new PixelRect(120, 40, 56, 38)
        }, regions);
    });

    /// <summary>Selects a different area, clamps moves, adjusts a corner, and edits the result by keyboard.</summary>
    [Fact]
    public Task SelectsMovesResizesAndRemovesAnExistingCrop() => WithCanvasAsync((window, canvas) =>
    {
        PixelRect[] regions = [new(40, 40, 120, 100), new(400, 200, 120, 80)];
        var selected = 0;
        var changes = new List<PixelRect>();
        var removals = 0;
        canvas.SetRegions(regions, selected);
        canvas.RegionSelected += index => canvas.SetRegions(regions, selected = index);
        canvas.RegionChanged += (index, rect) =>
        {
            Assert.Equal(1, index);
            changes.Add(rect);
            regions[index] = rect;
            canvas.SetRegions(regions, selected);
        };
        canvas.RemoveRequested += () => removals++;

        var center = new Point(230, 170);
        window.MouseDown(center, MouseButton.Left);
        window.MouseUp(center, MouseButton.Left);
        Assert.Equal(1, selected);
        Assert.Empty(changes);

        Drag(window, center, new Point(470, 260));
        Drag(window, new Point(340, 210), new Point(360, 235));
        Press(window, Key.Left, PhysicalKey.ArrowLeft);
        Press(window, Key.Left, PhysicalKey.ArrowLeft, RawInputModifiers.Shift);
        Press(window, Key.Delete, PhysicalKey.Delete);
        Assert.Equal(new[]
        {
            new PixelRect(680, 320, 120, 80),
            new PixelRect(720, 370, 80, 30),
            new PixelRect(719, 370, 80, 30),
            new PixelRect(719, 370, 79, 30)
        }, changes);
        Assert.Equal(1, removals);
    });

    /// <summary>Start a crop without a pointer and keep the keyboard increments in the source coordinate system.</summary>
    [Fact]
    public Task KeyboardPlacesDistinctFramesAndCoarseStepsUseSourcePixels() => WithCanvasAsync((window, canvas) =>
    {
        var regions = new List<PixelRect>();
        canvas.RegionAdded += bounds =>
        {
            regions.Add(bounds);
            canvas.SetRegions(regions, regions.Count - 1);
        };
        canvas.RegionChanged += (index, bounds) =>
        {
            regions[index] = bounds;
            canvas.SetRegions(regions, index);
        };
        Assert.True(canvas.Focus());
        window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
        Assert.Empty(regions);
        window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
        window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
        window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
        Assert.Equal(new PixelRect(40, 10, 320, 80), Assert.Single(regions));
        Press(window, Key.Space, PhysicalKey.Space);
        Assert.Equal(new PixelRect(440, 10, 320, 80), regions[1]);
        Press(window, Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.Alt);
        Press(window, Key.Left, PhysicalKey.ArrowLeft, RawInputModifiers.Alt | RawInputModifiers.Shift);
        Assert.Equal(new PixelRect(440, 20, 310, 80), regions[1]);
        canvas.ZoomBy(4);
        Press(window, Key.Space, PhysicalKey.Space);
        Assert.Equal(3, regions.Count);
        Assert.InRange(regions[2].X, 300, 499);
        Assert.InRange(regions[2].Y, 125, 274);
        Assert.Equal(80, regions[2].Width);
    });

    /// <summary>Clamp coarse keyboard resizing to the smallest usable crop and commit both dimensions.</summary>
    [Fact]
    public Task CoarseResizeStopsAtTheSmallestValidRegion() => WithCanvasAsync((window, canvas) =>
    {
        var plan = new OcrRegionPlan(new PixelSize(800, 400));
        Assert.True(plan.Add(new PixelRect(0, 0, 8, 6)));
        canvas.SetRegions([plan.Entries[0].Bounds], 0);
        canvas.RegionChanged += (index, rect) =>
        {
            Assert.True(plan.Change(index, rect));
            canvas.SetRegions([plan.Entries[0].Bounds], 0);
        };
        Assert.True(canvas.Focus());
        Press(window, Key.Left, PhysicalKey.ArrowLeft, RawInputModifiers.Alt | RawInputModifiers.Shift);
        Press(window, Key.Up, PhysicalKey.ArrowUp, RawInputModifiers.Alt | RawInputModifiers.Shift);
        Press(window, Key.Up, PhysicalKey.ArrowUp, RawInputModifiers.Shift);
        Assert.Equal(new PixelRect(0, 0, 2, 2), plan.Entries[0].Bounds);
    });

    /// <summary>Keeps the pointer over the same source position while zooming and remaps after panning.</summary>
    [Fact]
    public Task AnchorsWheelZoomAndPansWithoutEditingRegions() => WithCanvasAsync((window, canvas) =>
    {
        var added = new List<PixelRect>();
        var zoomEvents = new List<double>();
        canvas.RegionAdded += added.Add;
        canvas.ZoomChanged += () => zoomEvents.Add(canvas.Zoom);
        var start = new Point(160, 130);
        var end = new Point(185, 155);

        window.MouseWheel(start, new Vector(0, 1), RawInputModifiers.None);
        Drag(window, start, end);
        var panStart = new Point(210, 160);
        var panEnd = new Point(235, 175);
        window.MouseDown(panStart, MouseButton.Middle);
        window.MouseMove(panEnd, RawInputModifiers.MiddleMouseButton);
        window.MouseUp(panEnd, MouseButton.Middle);
        Drag(window, start, end);

        canvas.Fit();
        Drag(window, start, end);
        Assert.Equal(new[] { 1.25, 1 }, zoomEvents);
        Assert.Equal(new[]
        {
            new PixelRect(320, 160, 40, 40),
            new PixelRect(280, 136, 40, 40),
            new PixelRect(320, 160, 50, 50)
        }, added);
    });

    /// <summary>Cancels a drag on resize and maps subsequent input against the refitted preview.</summary>
    [Fact]
    public Task RefitsAfterViewportResizeWithoutPublishingTheOldDrag() => WithCanvasAsync((window, canvas) =>
    {
        var added = new List<PixelRect>();
        canvas.RegionAdded += added.Add;
        var start = new Point(100, 100);
        var end = new Point(130, 125);
        Drag(window, start, end);
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);

        canvas.Width = 320;
        canvas.Height = 240;
        window.UpdateLayout();
        Assert.False(canvas.CancelGesture());
        window.MouseUp(end, MouseButton.Left);

        var smallerStart = canvas.TranslatePoint(new Point(80, 80), window)!.Value;
        var smallerEnd = canvas.TranslatePoint(new Point(104, 100), window)!.Value;
        Drag(window, smallerStart, smallerEnd);
        var expected = new PixelRect(200, 100, 60, 50);
        Assert.Equal(new[] { expected, expected }, added);
    });

    /// <summary>Discards unfinished edits on Escape, input disablement, and detach.</summary>
    [Fact]
    public Task ReleasesCancelledGesturesWithoutPublishing() => WithCanvasAsync((window, canvas) =>
    {
        var added = new List<PixelRect>();
        canvas.RegionAdded += added.Add;
        var start = new Point(110, 90);
        var end = new Point(150, 125);

        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        Press(window, Key.Escape, PhysicalKey.Escape);
        Assert.False(canvas.CancelGesture());
        window.MouseUp(end, MouseButton.Left);
        Assert.Empty(added);

        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        canvas.IsEnabled = false;
        Assert.False(canvas.CancelGesture());
        window.MouseUp(end, MouseButton.Left);
        canvas.IsEnabled = true;
        Assert.Empty(added);

        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        window.Content = null;
        Assert.False(canvas.CancelGesture());
        window.MouseUp(end, MouseButton.Left);
        Assert.Empty(added);
    });

    /// <summary>Hosts the production control with a synthetic downsampled bitmap and real headless input routing.</summary>
    private static async Task WithCanvasAsync(Action<Window, OcrRegionCanvas> scenario)
    {
        var session = HeadlessTestHost.For<PanelInteractionTests.PanelApplication>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await session.Dispatch<bool>(async () =>
        {
            using var raster = new SKBitmap(80, 40);
            raster.Erase(SKColors.WhiteSmoke);
            using var encoded = raster.Encode(SKEncodedImageFormat.Png, 100);
            using var pixels = encoded.AsStream();
            using var preview = new Bitmap(pixels);
            var canvas = new OcrRegionCanvas();
            var window = new Window { Width = 400, Height = 300, SystemDecorations = SystemDecorations.None, Content = canvas };
            canvas.Begin(preview, new PixelSize(800, 400));
            window.Show();
            try
            {
                await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                Assert.Equal(new Size(400, 300), canvas.Bounds.Size);
                scenario(window, canvas);
            }
            finally
            {
                canvas.End();
                window.Close();
            }
            return true;
        }, timeout.Token);
    }

    /// <summary>Sends a primary-button drag through the headless window.</summary>
    private static void Drag(Window window, Point start, Point end, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.MouseDown(start, MouseButton.Left, modifiers);
        window.MouseMove(end, modifiers | RawInputModifiers.LeftMouseButton);
        window.MouseUp(end, MouseButton.Left, modifiers);
    }

    /// <summary>Sends a complete keystroke through the focused control.</summary>
    private static void Press(Window window, Key key, PhysicalKey physicalKey,
        RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physicalKey, null);
        window.KeyRelease(key, modifiers, physicalKey, null);
    }
}
