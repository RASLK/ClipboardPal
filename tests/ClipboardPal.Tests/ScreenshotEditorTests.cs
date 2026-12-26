using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Platform;
using SkiaSharp;

namespace ClipboardPal.Tests;

[Collection("Feedback rendering")]
public sealed partial class ScreenshotEditorTests
{
    private static readonly SKColor Background = new(32, 64, 96);
    private static readonly SKColor Ink = new(255, 59, 48);
    private static readonly Rect Selection = new(
        x: 20,
        y: 20,
        width: 280,
        height: 200);

    /// <summary>Pressing an active drawing command again must keep drawing instead of silently moving the crop.</summary>
    [Fact]
    public Task RepeatedToolClickKeepsDrawingUntilSelectionIsExplicitlyChosen() =>
        InEditor((window, overlay) =>
        {
            SelectRegion(window);
            Click(window, overlay, "MarkupGoal");
            Click(window, overlay, "ArrowButton");
            Click(window, overlay, "ArrowButton");
            Drag(window, new Point(95, 94), new Point(180, 95));
            window.UpdateLayout();
            Assert.Single(overlay.FindControl<Panel>("AnnotationLayer")!.Children);
            Assert.Equal(Selection, overlay.FindControl<Rectangle>("Marquee")!.Bounds);
            Click(window, overlay, "SelectButton");
            Drag(window, new Point(300, 120), new Point(328, 120));
            window.UpdateLayout();
            Assert.Equal(328, overlay.FindControl<Rectangle>("Marquee")!.Bounds.Right);
        });

    /// <summary>Scrubbing over tools does not disturb the toolbar. Dwelling shows one example outside the controls.</summary>
    /// <param name="manualClock">Whether to advance the hover timer manually or let the editor schedule it</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HintsWaitForHoverAndCancelOnClickOrExit(bool manualClock)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var session = HeadlessTestHost.For<ScreenshotEditorApplication>();
        await session.Dispatch<bool>(async () =>
        {
            var editor = new ScreenshotOverlayWindow(
                screenCapture: null!,
                l10n: new LocalizationService(),
                saveService: null!,
                settings: new AppSettings(),
                feedback: null!);
            using var clock = manualClock ? new HintClock() : null;
            if (clock is not null)
            {
                editor.ScheduleHint = clock.Schedule;
            }
            editor.ConfigureFrameBar();
            var window = new Window { Width = 1440, Height = 800, Content = editor };
            window.Show();
            var preview = editor.FindControl<CaptureGesturePreview>("GesturePreview")!;
            var hint = editor.FindControl<Border>("HintCard")!;
            var toolbar = editor.FindControl<Border>("Toolbar")!;
            try
            {
                window.UpdateLayout();
                Drag(window, new Point(290, 90), new Point(1150, 440));
                Click(window, editor, "MarkupGoal");
                window.UpdateLayout();
                var original = toolbar.Bounds;
                var arrow = editor.FindControl<RadioButton>("ArrowButton")!;
                var number = editor.FindControl<RadioButton>("NumberButton")!;
                window.MouseMove(Center(window, arrow));
                clock?.Advance(450);
                Assert.False(hint.IsVisible);
                window.MouseMove(Center(window, number));
                // Only a controlled clock can prove the lower bound under dispatcher load.
                clock?.Advance(799);
                Assert.False(hint.IsVisible);
                Assert.False(preview.IsPlaying);
                if (clock is not null)
                {
                    clock.Advance(1);
                    Assert.True(hint.IsVisible);
                }
                else
                {
                    while (!hint.IsVisible)
                    {
                        await Task.Delay(20, timeout.Token);
                    }
                }
                window.UpdateLayout();
                Assert.True(hint.Bounds.Left >= original.Right + 18);
                Assert.False(hint.IsHitTestVisible);
                Assert.Equal(original, toolbar.Bounds);
                Assert.Equal(ScreenshotTool.Number, preview.Tool);
                Assert.True(preview.IsPlaying);
                Assert.True(editor.FindControl<RadioButton>("SelectButton")!.IsChecked);
                Assert.Empty(editor.FindControl<Panel>("AnnotationLayer")!.Children);
                Click(window, editor, "NumberButton");
                Assert.False(hint.IsVisible);
                Assert.False(preview.IsPlaying);
                Assert.True(number.IsChecked);
                window.UpdateLayout();
                window.MouseMove(Center(window, arrow));
                clock?.Advance(799);
                window.MouseMove(new Point(120, 64));
                if (clock is not null)
                {
                    Assert.False(clock.Pending);
                    window.MouseMove(Center(window, arrow));
                    clock.Advance(799);
                    Assert.False(hint.IsVisible);
                    Click(window, editor, "ArrowButton");
                    Assert.True(arrow.IsChecked);
                    Assert.False(clock.Pending);
                    window.UpdateLayout();
                }
                Assert.False(hint.IsVisible);
                Assert.Null(ToolTip.GetTip(editor.FindControl<Button>("RecordButton")!));
                Click(window, editor, "RecordingGoal");
                window.UpdateLayout();
                var options = editor.FindControl<Button>("RecordingOptions")!;
                window.MouseMove(Center(window, options));
                clock?.Advance(799);
                Click(window, editor, "RecordingOptions");
                if (clock is not null)
                {
                    Assert.False(clock.Pending);
                }
                window.UpdateLayout();
                Assert.True(options.Flyout!.IsOpen);
                Assert.False(hint.IsVisible);
                await editor.HandleEscapeAsync();
                Assert.False(options.Flyout.IsOpen);
            }
            finally
            {
                window.Close();
            }
            return true;
        }, CancellationToken.None);
    }

    /// <summary>Requires the previous hover to be cancelled before another tool can start its dwell.</summary>
    private sealed class HintClock : IDisposable
    {
        private Action? _callback;
        private TimeSpan _remaining;

        public bool Pending => _callback is not null;

        /// <summary>Accepts one cancellable callback on the test dispatcher.</summary>
        /// <param name="callback">Action invoked when the fixture reaches the due time</param>
        /// <param name="delay">Initial delay before the callback becomes due</param>
        /// <returns>A handle that clears the pending callback when disposed</returns>
        public IDisposable Schedule(Action callback, TimeSpan delay)
        {
            Assert.False(Pending);
            _remaining = delay;
            _callback = callback;
            return this;
        }

        /// <summary>Runs a due callback synchronously without yielding the editor to the system scheduler.</summary>
        /// <param name="milliseconds">Number of synthetic milliseconds to subtract from the pending delay</param>
        public void Advance(int milliseconds)
        {
            Assert.True(Pending);
            _remaining -= TimeSpan.FromMilliseconds(milliseconds);
            if (_remaining <= TimeSpan.Zero)
            {
                var callback = _callback!;
                _callback = null;
                callback();
            }
        }

        /// <summary>Discards the interrupted hover when the editor releases its timer.</summary>
        public void Dispose() => _callback = null;
    }

    /// <summary>Keyboard users get immediate help for all eight gestures. Leaving the view stops the example.</summary>
    [Fact]
    public async Task KeyboardHelpKeepsTheSelectionAndStopsWithTheEditor()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var session = HeadlessTestHost.For<ScreenshotEditorApplication>();
        await session.Dispatch<bool>(async () =>
        {
            var editor = new ScreenshotOverlayWindow(
                screenCapture: null!,
                l10n: new LocalizationService(),
                saveService: null!,
                settings: new AppSettings(),
                feedback: null!);
            editor.ConfigureFrameBar();
            var window = new Window { Width = 1024, Height = 800, Content = editor };
            window.Show();
            var preview = editor.FindControl<CaptureGesturePreview>("GesturePreview")!;
            var hint = editor.FindControl<Border>("HintCard")!;
            try
            {
                window.UpdateLayout();
                Drag(window, new Point(82, 70), new Point(942, 400));
                Click(window, editor, "MarkupGoal");
                window.UpdateLayout();
                var selection = editor.FindControl<RadioButton>("SelectButton")!;
                foreach (var tool in Enum.GetValues<ScreenshotTool>())
                {
                    var button = editor.FindControl<RadioButton>(tool == ScreenshotTool.EditObjects ? "EditMarkButton" : tool + "Button")!;
                    Assert.True(button.Focus(NavigationMethod.Tab));
                    window.UpdateLayout();
                    var text = button.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Classes.Contains("tool-label"));
                    Assert.True(text.IsEffectivelyVisible);
                    Assert.Equal(button.Tag, text.Text);
                    Assert.True(hint.IsEffectivelyVisible);
                    Assert.False(hint.Bounds.Intersects(editor.FindControl<Border>("Toolbar")!.Bounds));
                    Assert.True(new Rect(window.ClientSize).Contains(hint.Bounds));
                    Assert.Equal(text.Text, editor.FindControl<TextBlock>("ToolCaption")!.Text);
                    Assert.NotEmpty(editor.FindControl<TextBlock>("ToolTipLine")!.Text!);
                    Assert.True(selection.IsChecked);
                    if (tool == ScreenshotTool.EditObjects)
                    {
                        Assert.False(editor.FindControl<Border>("DemoFrame")!.IsVisible);
                    }
                    else
                    {
                        Assert.Equal(tool, preview.Tool);
                    }
                    Assert.Empty(editor.FindControl<Panel>("AnnotationLayer")!.Children);
                }
                Assert.True(preview.IsPlaying);
                while (preview.IsPlaying)
                {
                    await Task.Delay(20, timeout.Token);
                }
                Assert.Equal(1, preview.Progress);
                editor.Classes.Set("reduced", true);
                editor.FindControl<Button>("ArrowButton")!.Focus(NavigationMethod.Tab);
                Assert.Equal(ScreenshotTool.Arrow, preview.Tool);
                Assert.False(preview.IsPlaying);
                editor.Classes.Set("reduced", false);
                editor.FindControl<Button>("NumberButton")!.Focus(NavigationMethod.Tab);
                Assert.True(preview.IsPlaying);
            }
            finally
            {
                window.Close();
            }
            Assert.False(preview.IsPlaying);
            Assert.False(hint.IsVisible);
            return true;
        }, CancellationToken.None);
    }

    /// <summary>Adding the ink row must not move tool buttons across the selection or out from under the pointer.</summary>
    /// <param name="top">Logical vertical coordinate of the selection's upper edge</param>
    /// <param name="bottom">Logical vertical coordinate of the selection's lower edge</param>
    [Theory]
    [InlineData(250, 580)]
    [InlineData(180, 510)]
    public async Task DrawingOptionsStayOnTheSameSideOfTheSelection(int top, int bottom)
    {
        var session = HeadlessTestHost.For<ScreenshotEditorApplication>();
        await session.Dispatch(() =>
        {
            var editor = new ScreenshotOverlayWindow(
                screenCapture: null!,
                l10n: new LocalizationService(),
                saveService: null!,
                settings: new AppSettings(),
                feedback: null!);
            editor.ConfigureFrameBar();
            var window = new Window { Width = 1280, Height = 760, Content = editor };
            window.Show();
            try
            {
                window.UpdateLayout();
                Drag(window, new Point(210, top), new Point(1070, bottom));
                Click(window, editor, "MarkupGoal");
                window.UpdateLayout();
                var button = editor.FindControl<Button>("ArrowButton")!;
                var target = Center(window, button);
                foreach (var name in new[] { "ArrowButton", "NumberButton", "RedactButton", "SelectButton" })
                {
                    Click(window, editor, name);
                    window.UpdateLayout();
                    var bar = editor.FindControl<Border>("Toolbar")!;
                    Assert.True(target == Center(window, button),
                        $"{name} center {Center(window, button)} expected {target}, toolbar {bar.Bounds} desired {bar.DesiredSize}");
                }
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);
    }

    /// <summary>The camera housing excludes controls, never pixels, even after dragging the toolbar back to the top.</summary>
    /// <param name="width">Logical width of the selected display in the fixture</param>
    /// <param name="height">Logical height of the selected display in the fixture</param>
    /// <param name="inset">Logical height reserved at the top for the camera housing</param>
    [Theory]
    [InlineData(1800, 1169, 38)]
    [InlineData(1280, 832, 32)]
    [InlineData(1280, 480, 38)]
    [InlineData(1440, 900, 0)]
    public async Task FullScreenControlsRespectTheSelectedDisplay(int width, int height, int inset)
    {
        var session = HeadlessTestHost.For<ScreenshotEditorApplication>();
        await session.Dispatch<bool>(async () =>
        {
            var settings = new AppSettings { ReducePanelMotion = true };
            var editor = new ScreenshotOverlayWindow(
                screenCapture: null!,
                l10n: new LocalizationService(),
                saveService: null!,
                settings: settings,
                feedback: null!)
            {
                SafeTopInset = inset
            };
            editor.ConfigureFrameBar();
            var window = new Window { Width = width, Height = height, Content = editor };
            window.Show();
            try
            {
                window.UpdateLayout();
                Assert.True(editor.FindControl<Border>("StartGuide")!.Bounds.Top >= inset);
                Click(window, editor, "FullScreenButton");
                window.UpdateLayout();
                var toolbar = editor.FindControl<Border>("Toolbar")!;
                var selection = editor.FindControl<Rectangle>("Marquee")!;
                Assert.Equal(new Rect(window.ClientSize), selection.Bounds);
                var top = inset == 0 ? 4 : inset + 12;
                Assert.Equal(top, toolbar.Bounds.Top);
                Assert.True(editor.FindControl<Border>("SizeLabel")!.Bounds.Top >= inset);
                Assert.True(editor.FindControl<Button>("CancelButton")!.Bounds.Top >= inset);
                var grip = Center(window, editor.FindControl<Border>("DragHandle")!);
                Drag(window, grip, new Point(grip.X, 0));
                window.UpdateLayout();
                Assert.Equal(top, toolbar.Bounds.Top);
                Click(window, editor, "MarkupGoal");
                Click(window, editor, "ArrowButton");
                window.UpdateLayout();
                Assert.Equal(top, toolbar.Bounds.Top);
                Assert.True(editor.FindControl<Button>("LiveFrame")!.Focus(NavigationMethod.Tab));
                window.UpdateLayout();
                var hint = editor.FindControl<Border>("HintCard")!;
                Assert.True(hint.IsVisible);
                Assert.True(hint.Bounds.Top >= inset);
                foreach (var (command, title) in new[] { ("RecordingOptions", "RecordingTitle"), ("ExportOptions", "ExportTitle") })
                {
                    Click(window, editor, command == "RecordingOptions" ? "RecordingGoal" : "ScreenshotGoal");
                    var bounds = await CheckMenuBoundsAsync(
                        window: window,
                        editor: editor,
                        command: command,
                        title: title);
                    if (inset == 0)
                    {
                        continue;
                    }

                    // The popup would fit above its button only by extending into the camera housing.
                    var button = editor.FindControl<Button>(command)!;
                    var anchor = Center(window, button);
                    grip = Center(window, editor.FindControl<Border>("DragHandle")!);
                    var targetY = Math.Min(bounds.Height + inset / 2d, height / 2d + inset / 4d);
                    var offset = new Vector(width / 2d - anchor.X, targetY - anchor.Y + button.Bounds.Height / 2);
                    Drag(window, grip, grip + offset);
                    await CheckMenuBoundsAsync(
                        window: window,
                        editor: editor,
                        command: command,
                        title: title);
                }
                Assert.Equal(new Rect(window.ClientSize), selection.Bounds);
            }
            finally
            {
                window.Close();
            }
            return true;
        }, CancellationToken.None);
    }

    /// <summary>Check the actual popup including its padding and border, then return to the active editor.</summary>
    /// <param name="window">Headless window defining the coordinate space for the popup bounds</param>
    /// <param name="editor">Editor containing the toolbar button and popup heading</param>
    /// <param name="command">Name of the button that opens the menu</param>
    /// <param name="title">Name of the heading inside the opened menu</param>
    /// <returns>Bounds of the flyout presenter in the headless window's coordinate space</returns>
    private static async Task<Rect> CheckMenuBoundsAsync(Window window, ScreenshotOverlayWindow editor, string command, string title)
    {
        Click(window, editor, command);
        await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
        var heading = editor.FindControl<TextBlock>(title)!;
        var menu = heading.GetVisualAncestors().OfType<FlyoutPresenter>().Single();
        var bounds = new Rect(menu.TranslatePoint(default, window)!.Value, menu.Bounds.Size);
        Assert.True(bounds.Top >= editor.SafeTopInset && new Rect(window.ClientSize).Contains(bounds), $"{command} at {bounds}");
        Assert.False(bounds.Contains(Center(window, editor.FindControl<Button>(command)!)), $"{command} covered by {bounds}");
        await editor.HandleEscapeAsync();
        return bounds;
    }

    /// <summary>Full-screen selection and a movable toolbar remain usable in all six locales with a two-digit duration.</summary>
    [Fact]
    public async Task EveryLocaleKeepsToolAndOutputActionsClickable()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var session = HeadlessTestHost.For<ScreenshotEditorApplication>();
        await session.Dispatch<bool>(async () =>
        {
            foreach (var language in Enum.GetValues<UiLanguage>())
            {
                var text = new LocalizationService();
                text.SetLanguage(language);
                var settings = new AppSettings { RecordingSeconds = 30, RecordGif = true, ReducePanelMotion = true };
                var editor = new ScreenshotOverlayWindow(
                    screenCapture: null!,
                    l10n: text,
                    saveService: null!,
                    settings: settings,
                    feedback: null!);
                editor.ConfigureFrameBar();
                var window = new Window { Width = 1024, Height = 720, Content = editor };
                window.Show();
                try
                {
                    window.UpdateLayout();
                    Click(window, editor, "FullScreenButton");
                    window.UpdateLayout();
                    var toolbar = editor.FindControl<Border>("Toolbar")!;
                    var area = editor.FindControl<Rectangle>("Marquee")!;
                    Assert.Equal(new Rect(window.ClientSize), area.Bounds);
                    var start = toolbar.Bounds.Top;
                    var grip = Center(window, editor.FindControl<Border>("DragHandle")!);
                    Drag(window, grip, grip + new Vector(0, 98));
                    window.UpdateLayout();
                    Assert.True(toolbar.Bounds.Top > start);
                    Assert.Equal(new Rect(window.ClientSize), area.Bounds);
                    Assert.Contains("GIF", editor.FindControl<TextBlock>("RecordTime")!.Text);
                    Assert.Contains("30", editor.FindControl<TextBlock>("RecordTime")!.Text);
                    foreach (var width in new[] { 1024, 800, 784, 640, 606, 380, 320, 280 })
                    {
                        await CaptureLayout.ResizeAsync(
                            window: window,
                            width: width,
                            height: 720,
                            token: timeout.Token);
                        CheckButtons(window, editor, language, width, "ScreenshotGoal", "MarkupGoal", "TextGoal", "RecordingGoal",
                            "ShortcutFrame", "LiveFrame", "FreezeNow", "BurstButton");
                        Click(window, editor, "MarkupGoal");
                        CheckButtons(window, editor, language, width, "SelectButton", "EditMarkButton", "RedactButton", "NumberButton");
                        Click(window, editor, "EditMarkButton");
                        CheckButtons(window, editor, language, width, "SaveButton", "ExportOptions", "CopyButton");
                        Click(window, editor, "RecordingGoal");
                        CheckButtons(window, editor, language, width, "RecordButton", "RecordingOptions");
                        Click(window, editor, "TextGoal");
                        CheckButtons(window, editor, language, width, "CopyTextButton", "ReviewTextButton", "ReviewRegionsButton");
                        Click(window, editor, "ScreenshotGoal");
                        CheckButtons(window, editor, language, width, "SaveButton", "ExportOptions", "CopyButton");
                    }
                }
                finally
                {
                    window.Close();
                }
            }
            return true;
        }, timeout.Token);
    }

    /// <summary>Checks the effective hit target and all visible labels after a goal or viewport change.</summary>
    /// <param name="window">Headless window used to hit-test each button center</param>
    /// <param name="editor">Editor that owns the controls named by the scenario</param>
    /// <param name="language">Active localization reported in assertion messages</param>
    /// <param name="width">Viewport width reported in assertion messages</param>
    /// <param name="names">Button names to verify after layout</param>
    private static void CheckButtons(Window window, ScreenshotOverlayWindow editor, UiLanguage language, int width, params string[] names)
    {
        window.UpdateLayout();
        foreach (var name in names)
        {
            var button = editor.GetControl<Button>(name);
            var center = Center(window, button);
            var hit = window.InputHitTest(center) as Visual;
            Assert.True(hit?.GetSelfAndVisualAncestors().OfType<Button>().FirstOrDefault() == button,
                $"{language} {width} {name} center {center.X:0},{center.Y:0} hit={hit?.GetSelfAndVisualAncestors().OfType<Button>().FirstOrDefault()?.Name ?? hit?.GetType().Name ?? "none"}");
            foreach (var label in button.GetVisualDescendants().OfType<TextBlock>()
                         .Where(t => t.IsEffectivelyVisible && (t.Classes.Contains("action-label") ||
                             t.Classes.Contains("goal-title") || t.Classes.Contains("goal-detail"))))
            {
                var origin = label.TranslatePoint(default, button)!.Value;
                Assert.True(origin.X >= 0 && origin.X + label.TextLayout.Width <= button.Bounds.Width + 1,
                    $"{language} {width} {name} label overflow at {origin.X:0} + {label.TextLayout.Width:0} of {button.Bounds.Width:0}");
            }
        }
    }

    /// <summary>Verifies the X11 smoke fixture's clicks against the editor after toolbar or font changes.</summary>
    [Fact]
    public async Task LinuxSmokeClicksReachTheirNamedCommands()
    {
        var path = System.IO.Path.Combine(AppContext.BaseDirectory, "screenshot-toolbar.json");
        var clicks = JsonSerializer.Deserialize<Dictionary<string, int[]>>(File.ReadAllText(path))!;
        Assert.Equal(["CopyButton", "CopyTextButton", "EditMarkButton", "MarkupGoal", "NumberButton", "RedactButton", "TextGoal"],
            clicks.Keys.Order());
        var missed = new List<string>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var session = HeadlessTestHost.For<PanelInteractionTests.PanelApplication>();
        await session.Dispatch(() =>
        {
            var editor = new ScreenshotOverlayWindow(
                screenCapture: null!,
                l10n: new LocalizationService(),
                saveService: null!,
                settings: new AppSettings(),
                feedback: null!);
            editor.ConfigureFrameBar();
            var window = new Window { Width = 1280, Height = 800, Content = editor };
            window.Show();
            try
            {
                window.UpdateLayout();
                Drag(window, new Point(170, 145), new Point(1030, 390));
                window.UpdateLayout();
                CheckStep("TextGoal", invoke: true);
                CheckStep("CopyTextButton");
                Click(window, editor, "ScreenshotGoal");
                CheckStep("MarkupGoal", invoke: true);
                CheckStep("RedactButton", invoke: true);
                Drag(window, new Point(435, 210), new Point(530, 235));
                CheckStep("EditMarkButton", invoke: true);
                Drag(window, new Point(480, 222), new Point(534, 232));
                CheckStep("NumberButton", invoke: true);
                Drag(window, new Point(560, 220), new Point(560, 220));
                CheckStep("CopyButton");

                /// <summary>Checks a coordinate against the named control in the same order as the shell fixture.</summary>
                void CheckStep(string name, bool invoke = false)
                {
                    window.UpdateLayout();
                    var button = editor.GetControl<Button>(name);
                    var point = clicks[name];
                    var target = window.InputHitTest(new Point(point[0], point[1])) as Visual;
                    if (target?.GetSelfAndVisualAncestors().OfType<Button>().FirstOrDefault() != button)
                    {
                        var center = Center(window, button);
                        missed.Add($"{name} center {center.X:0},{center.Y:0}");
                    }
                    if (invoke)
                    {
                        Click(window, editor, name);
                    }
                }
            }
            finally
            {
                window.Close();
            }
        }, timeout.Token);
        Assert.True(missed.Count == 0, string.Join(", ", missed));
    }

    /// <summary>
    /// Draws each outline with headless input and samples both painted and untouched pixels in the cropped PNG
    /// </summary>
    /// <param name="tool">Toolbar button that selects the outline tool</param>
    /// <param name="colorX">Viewport X coordinate of a painted pixel</param>
    /// <param name="colorY">Viewport Y coordinate of a painted pixel</param>
    /// <param name="backgroundX">Viewport X coordinate of an untouched pixel</param>
    /// <param name="backgroundY">Viewport Y coordinate of an untouched pixel</param>
    [Theory]
    [InlineData("PencilButton", 145, 110, 125, 87)]
    [InlineData("ArrowButton", 160, 124, 125, 60)]
    [InlineData("RectangleButton", 90, 110, 125, 87)]
    [InlineData("EllipseButton", 145, 60, 90, 60)]
    public Task DragRendersEachOutlineToolIntoTheCroppedPng(
        string tool, int colorX, int colorY, int backgroundX, int backgroundY) =>
        InEditor((window, overlay) =>
        {
            SelectRegion(window);
            Click(window, overlay, "MarkupGoal");
            Click(window, overlay, tool);
            Drag(window, new Point(200, 160), new Point(90, 60));
            using var png = ExportDesktop(overlay);
            Assert.Equal(Ink, AtSelection(png, colorX, colorY));
            Assert.Equal(Background, AtSelection(png, backgroundX, backgroundY));
        });

    /// <summary>
    /// Checks that retracing a marker stroke does not darken it and that a fractional edge leaves the redacted pixels black at 2x
    /// </summary>
    [Fact]
    public Task MarkerKeepsASingleOpacityAcrossTheSamePathAndRedactionIsOpaqueOnRetina() =>
        InEditor((window, overlay) =>
        {
            SelectRegion(window);
            Click(window, overlay, "MarkupGoal");
            Click(window, overlay, "MarkerButton");
            window.MouseDown(new Point(105, 75), MouseButton.Left);
            window.MouseMove(new Point(195, 75), RawInputModifiers.LeftMouseButton);
            window.MouseMove(new Point(105, 75), RawInputModifiers.LeftMouseButton);
            window.MouseUp(new Point(195, 75), MouseButton.Left);

            Click(window, overlay, "RedactButton");
            Drag(window, new Point(185.25, 160.25), new Point(100.25, 100.25));
            window.UpdateLayout();
            using var fixture = new SKBitmap(560, 400);
            fixture.Erase(Background);
            using var input = fixture.Encode(SKEncodedImageFormat.Png, 100);
            var layer = overlay.FindControl<Panel>("AnnotationLayer")!;
            var bytes = CaptureRenderer.BuildAnnotatedPngPreCropped(
                png: input.ToArray(),
                annotations: layer,
                viewport: overlay.Bounds.Size,
                selection: Selection);
            using var png = SKBitmap.Decode(bytes);
            var marker = AtSelection(
                png: png,
                x: 145,
                y: 75,
                scale: 2);
            Assert.InRange(marker.Red, 114, 118);
            Assert.InRange(marker.Green, 115, 119);
            Assert.InRange(marker.Blue, 58, 62);
            for (var y = 161; y < 280; y++)
                for (var x = 161; x < 330; x++)
                    Assert.Equal(SKColors.Black, png.GetPixel(x, y));
            Assert.Equal(Background, AtSelection(
                png: png,
                x: 99,
                y: 130,
                scale: 2));
            Assert.Equal(Background, AtSelection(
                png: png,
                x: 186,
                y: 130,
                scale: 2));
        });

    /// <summary>
    /// Checks that undo and redo handle complete gestures, and that only a recorded gesture discards redo
    /// </summary>
    [Fact]
    public Task UndoAndRedoRestoreWholeGesturesInOrderAndANewGestureDropsRedo() =>
        InEditor((window, overlay) =>
        {
            SelectRegion(window);
            Click(window, overlay, "MarkupGoal");
            Click(window, overlay, "ArrowButton");
            Drag(window, new Point(100, 80), new Point(190, 80));
            Click(window, overlay, "RedactButton");
            Drag(window, new Point(140, 70), new Point(200, 140));
            var undo = overlay.FindControl<Button>("UndoButton")!;
            var redo = overlay.FindControl<Button>("RedoButton")!;
            Assert.True(undo.IsEnabled);
            Assert.False(redo.IsEnabled);
            var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            undo.Focus();
            window.KeyPress(
                key: Key.Y,
                modifiers: primary,
                physicalKey: PhysicalKey.Z,
                keySymbol: null);
            Assert.False(redo.IsEnabled);
            using var annotated = ExportDesktop(overlay);
            Assert.Equal(SKColors.Black, AtSelection(annotated, 178, 80));

            Click(window, overlay, "UndoButton");
            Assert.True(undo.IsEnabled);
            Assert.True(redo.IsEnabled);
            using var onlyArrow = ExportDesktop(overlay);
            Assert.Equal(Ink, AtSelection(onlyArrow, 126, 80));
            Assert.Equal(Ink, AtSelection(onlyArrow, 178, 80));

            undo.Focus();
            window.KeyPress(
                key: Key.Z,
                modifiers: primary,
                physicalKey: PhysicalKey.Z,
                keySymbol: null);
            Assert.False(undo.IsEnabled);
            using var empty = ExportDesktop(overlay);
            Assert.Equal(Background, AtSelection(empty, 126, 80));
            Assert.Equal(Background, AtSelection(empty, 178, 80));

            redo.Focus();
            window.KeyPress(
                key: Key.Z,
                modifiers: primary | RawInputModifiers.Shift,
                physicalKey: PhysicalKey.Z,
                keySymbol: null);
            using var arrowAgain = ExportDesktop(overlay);
            Assert.Equal(Ink, AtSelection(arrowAgain, 178, 80));
            Click(window, overlay, "RedoButton");
            Assert.False(redo.IsEnabled);
            using var bothAgain = ExportDesktop(overlay);
            // A zero-size redaction records no gesture, so redo remains available
            Assert.Equal(SKColors.Black, AtSelection(bothAgain, 178, 80));

            Click(window, overlay, "UndoButton");
            Drag(window, new Point(110, 115), new Point(110, 115));
            Assert.True(redo.IsEnabled);
            Click(window, overlay, "PencilButton");
            Drag(window, new Point(110, 115), new Point(110, 115));
            Assert.False(redo.IsEnabled);
            using var afterBranch = ExportDesktop(overlay);
            Assert.Equal(Ink, AtSelection(afterBranch, 110, 115));
            Assert.Equal(Ink, AtSelection(afterBranch, 178, 80));
        });

    /// <summary>
    /// Checks that a stroke must start inside the selection and that switching tools restores precise edge resizing
    /// </summary>
    [Fact]
    public Task DrawingStartsOnlyInsideSelectionAndSwitchingBackAllowsPreciseResize() =>
        InEditor((window, overlay) =>
        {
            SelectRegion(window);
            Click(window, overlay, "MarkupGoal");
            Click(window, overlay, "PencilButton");
            Drag(window, new Point(310, 120), new Point(220, 120));
            Assert.False(overlay.FindControl<Button>("UndoButton")!.IsEnabled);
            Drag(window, new Point(280, 120), new Point(310, 120));
            using var png = ExportDesktop(overlay);
            Assert.Equal(Ink, AtSelection(png, 299, 120));
            Assert.Equal(Background, AtSelection(png, 220, 120));

            Click(window, overlay, "SelectButton");
            Drag(window, new Point(298, 125), new Point(298, 125));
            var marquee = overlay.FindControl<Rectangle>("Marquee")!;
            window.UpdateLayout();
            Assert.Equal(Selection, marquee.Bounds);
            Drag(window, new Point(298, 125), new Point(288, 125));
            window.UpdateLayout();
            Assert.Equal(290, marquee.Bounds.Right);
        });

    /// <summary>
    /// Checks that numbered markers stay within the selection and reuse the next visible number after undo
    /// </summary>
    [Fact]
    public Task MarkerNumbersFollowVisibleHistoryAndStayInsideTheSelectionEdge() =>
        InEditor((window, overlay) =>
        {
            SelectRegion(window);
            Click(window, overlay, "MarkupGoal");
            Click(window, overlay, "NumberButton");
            Drag(window, new Point(21, 21), new Point(21, 21));
            Drag(window, new Point(180, 105), new Point(180, 105));

            var layer = overlay.FindControl<Panel>("AnnotationLayer")!;
            var firstNumber = Assert.IsType<ScreenshotAnnotation>(layer.Children[0]);
            var secondNumber = Assert.IsType<ScreenshotAnnotation>(layer.Children[1]);
            Assert.Equal(1, firstNumber.Number);
            Assert.Equal(2, secondNumber.Number);
            using var png = ExportDesktop(overlay);
            Assert.Equal(SKColors.White, AtSelection(png, 28, 28));
            Assert.Equal(SKColors.White, AtSelection(png, 187, 105));
            Assert.Contains(Enumerable.Range(177, 7).Select(x => AtSelection(png, x, 105)), color => color.Red < 48);

            Click(window, overlay, "UndoButton");
            Click(window, overlay, "RedoButton");
            Assert.Same(secondNumber, layer.Children[1]);
            Click(window, overlay, "UndoButton");
            Drag(window, new Point(250, 150), new Point(250, 150));
            var replacement = Assert.IsType<ScreenshotAnnotation>(layer.Children[1]);
            Assert.Equal(2, replacement.Number);
            Assert.False(overlay.FindControl<Button>("RedoButton")!.IsEnabled);
        });

    /// <summary>
    /// Vector outlines and the width sample must track the visible presenter as tools change state.
    /// </summary>
    [Fact]
    public Task ToolbarGlyphsFollowTheActiveToolAndPalette() =>
        InEditor((window, overlay) =>
        {
            var app = Assert.IsAssignableFrom<App>(Application.Current);
            overlay.Classes.Set("reduced", true);
            SelectRegion(window);
            Click(window, overlay, "MarkupGoal");
            window.UpdateLayout();
            var pencil = Assert.IsType<Avalonia.Controls.Shapes.Path>(overlay.FindControl<Button>("PencilButton")!.Content);
            var dot = overlay.FindControl<Ellipse>("WidthDot")!;
            var toolPresenter = pencil.GetVisualAncestors().OfType<ContentPresenter>().First();

            foreach (var theme in new[] { ThemeKind.Light, ThemeKind.Dark, ThemeKind.Dusk, ThemeKind.NewYear })
            {
                app.ApplyTheme(theme);
                Assert.True(app.Resources.TryGetResource("TextMutedBrush", app.ActualThemeVariant, out var idle));
                Assert.True(app.Resources.TryGetResource("AccentBrush", app.ActualThemeVariant, out var active));
                Click(window, overlay, "SelectButton");
                window.MouseMove(new Point(4, 4));
                window.UpdateLayout();
                Assert.Same(idle, pencil.Stroke);
                Assert.Same(toolPresenter.Foreground, pencil.Stroke);
                Assert.False(overlay.FindControl<StackPanel>("InkControls")!.IsVisible);
                Click(window, overlay, "PencilButton");
                window.MouseMove(new Point(4, 4));
                window.UpdateLayout();
                Assert.Same(toolPresenter.Foreground, pencil.Stroke);
                Assert.Same(active, pencil.Stroke);
                Assert.True(dot.IsEffectivelyVisible);
                Assert.Same(idle, dot.Fill);
                Assert.Same(dot.GetVisualAncestors().OfType<ContentPresenter>().First().Foreground, dot.Fill);
            }
        });

    /// <summary>
    /// Lays out a narrow editor and checks that the wrapped toolbar leaves the OCR and save buttons inside the viewport
    /// </summary>
    [Fact]
    public Task ToolbarWrapsAndKeepsCopyAndSaveActionsReachable() =>
        InEditor((window, overlay) =>
        {
            Drag(window, new Point(10, 8), new Point(275, 300));
            window.UpdateLayout();
            var toolbar = overlay.FindControl<Border>("Toolbar")!;
            Assert.True(toolbar.IsVisible);
            Assert.InRange(toolbar.Bounds.Right, 0, overlay.Bounds.Width - 4);
            Assert.InRange(toolbar.Bounds.Bottom, 0, overlay.Bounds.Height - 4);
            Assert.False(toolbar.Bounds.Intersects(overlay.FindControl<Button>("CancelButton")!.Bounds));
            Click(window, overlay, "TextGoal");
            window.UpdateLayout();
            var ocr = Center(window, overlay.FindControl<Button>("CopyTextButton")!);
            Assert.True(overlay.GetControl<Button>("CopyTextButton").IsEffectivelyVisible);
            Assert.InRange(ocr.X, 0, overlay.Bounds.Width);
            Assert.InRange(ocr.Y, 0, overlay.Bounds.Height);
            Click(window, overlay, "ScreenshotGoal");
            window.UpdateLayout();
            var save = Center(window, overlay.FindControl<Button>("SaveButton")!);
            Assert.True(overlay.GetControl<Button>("SaveButton").IsEffectivelyVisible);
            Assert.InRange(save.X, 0, overlay.Bounds.Width);
            Assert.InRange(save.Y, 0, overlay.Bounds.Height);
        }, width: 280, height: 350);

    /// <summary>
    /// Writes PNG bytes to a longer in-memory stream from a nonzero offset and verifies complete replacement
    /// </summary>
    [Fact]
    public async Task WritingPngToAnExistingFileLeavesOnlyTheCapturedBytes()
    {
        using var bitmap = new SKBitmap(32, 24);
        bitmap.Erase(SKColors.CornflowerBlue);
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        var png = encoded.ToArray();
        using var existingFile = new MemoryStream(new byte[png.Length + 100]);
        existingFile.Position = 17;

        using var source = new MemoryStream(png, writable: false);
        await CaptureDestination.ReplaceContentsAsync(existingFile, source, CancellationToken.None);

        Assert.Equal(png, existingFile.ToArray());
    }

    /// <summary>
    /// Opens a headless editor on its dispatcher and closes the fixture window after the supplied assertions
    /// </summary>
    /// <param name="check">Actions performed while the editor window is open</param>
    /// <param name="width">Headless window width for the layout under test</param>
    /// <param name="height">Headless window height for the layout under test</param>
    private static async Task InEditor(Action<Window, ScreenshotOverlayWindow> check, int width = 540, int height = 480)
    {
        var session = HeadlessTestHost.For<ScreenshotEditorApplication>();
        await session.Dispatch(() =>
        {
            var overlay = new ScreenshotOverlayWindow(
                screenCapture: null!,
                l10n: new LocalizationService(),
                saveService: null!,
                settings: new AppSettings(),
                feedback: null!);
            var window = new Window { Width = width, Height = height, Content = overlay };
            window.Show();
            try
            {
                window.UpdateLayout();
                check(window, overlay);
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);
    }

    /// <summary>
    /// Renders the current annotation layer over a synthetic desktop and returns the decoded crop for pixel checks
    /// </summary>
    /// <param name="overlay">Editor whose annotation layer should be exported</param>
    /// <returns>Decoded bitmap of the selected desktop region with the current annotations applied</returns>
    private static SKBitmap ExportDesktop(ScreenshotOverlayWindow overlay)
    {
        overlay.UpdateLayout();
        var layer = overlay.FindControl<Panel>("AnnotationLayer")!;
        using var picture = CaptureRenderer.RecordAnnotations(layer);
        using var fixture = new SKBitmap(540, 350);
        fixture.Erase(Background);
        using var input = fixture.Encode(SKEncodedImageFormat.Png, 100);
        var output = CaptureRenderer.BuildAnnotatedPngFullScreen(
            png: input.ToArray(),
            annotations: picture,
            selection: Selection,
            surfaceOrigin: default,
            scaling: 1,
            captureBounds: new PixelRect(
                x: 0,
                y: 0,
                width: fixture.Width,
                height: fixture.Height));
        return SKBitmap.Decode(output!);
    }

    /// <summary>
    /// Samples the cropped PNG at the location of a logical point in the original viewport
    /// </summary>
    /// <param name="png">Decoded screenshot crop</param>
    /// <param name="x">Logical horizontal viewport coordinate</param>
    /// <param name="y">Logical vertical viewport coordinate</param>
    /// <param name="scale">PNG pixels per viewport unit</param>
    /// <returns>Pixel color at the corresponding location within the crop</returns>
    private static SKColor AtSelection(SKBitmap png, int x, int y, int scale = 1) =>
        png.GetPixel((x - (int)Selection.X) * scale, (y - (int)Selection.Y) * scale);

    /// <summary>
    /// Creates the common fixture selection using the same pointer input as the editor
    /// </summary>
    /// <param name="window">Headless window receiving the selection gesture</param>
    private static void SelectRegion(Window window) => Drag(window, Selection.TopLeft, Selection.BottomRight);

    /// <summary>
    /// Lays out the editor and dispatches a real pointer click at the center of the requested button
    /// </summary>
    /// <param name="window">Headless window receiving the pointer events</param>
    /// <param name="overlay">Editor that owns the named button</param>
    /// <param name="name">Button name in the editor markup</param>
    private static void Click(Window window, ScreenshotOverlayWindow overlay, string name)
    {
        window.UpdateLayout();
        var button = overlay.GetControl<Button>(name);
        Assert.True(button.IsEffectivelyVisible, name);
        var point = Center(window, button);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }

    /// <summary>
    /// Translates a control's center to coordinates accepted by headless window input
    /// </summary>
    /// <param name="window">Window defining the target coordinate space</param>
    /// <param name="control">Laid-out control to measure</param>
    /// <returns>Point at the control's center expressed relative to the headless window</returns>
    private static Point Center(Window window, Control control) =>
        control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;

    /// <summary>
    /// Sends a left-button press, motion, and release to the editor
    /// </summary>
    /// <param name="window">Headless window receiving the gesture</param>
    /// <param name="start">Point where the pointer is pressed</param>
    /// <param name="end">Point where the pointer is released</param>
    private static void Drag(Window window, Point start, Point end)
    {
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        window.MouseUp(end, MouseButton.Left);
    }

    public sealed class ScreenshotEditorApplication : App
    {
        /// <summary>
        /// Leaves desktop service initialization to the test fixture.
        /// </summary>
        public override void OnFrameworkInitializationCompleted() { }
    }
}
