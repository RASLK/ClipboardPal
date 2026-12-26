using System.Collections.Concurrent;
using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Avalonia.Threading;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Platform;
using KeyCode = SharpHook.Native.KeyCode;
using SkiaSharp;

namespace ClipboardPal.Tests;

[Collection("Feedback rendering")]
public sealed class RecordingPreparationTests
{
    private static readonly Rect Region = new(
        x: 50,
        y: 180,
        width: 110,
        height: 75);

    /// <summary>Offers cancellation during preparation and the appropriate recording controls afterwards.</summary>
    [Fact]
    public async Task TrayReflectsRecordingPhaseInEveryLanguage()
    {
        var session = HeadlessTestHost.For<RecordingIndicatorTests.CountdownApplication>();
        await session.Dispatch(() =>
        {
            var stop = new NativeMenuItem();
            var discard = new NativeMenuItem();
            var pause = new NativeMenuItem();
            App.SetMenuKey(pause, "shot.record.pause");
            App.SetMenuKey(stop, "shot.record.stop");
            App.SetMenuKey(discard, "shot.record.discard");
            var menu = new NativeMenu { Items = { pause, stop, discard } };
            var text = new LocalizationService();
            foreach (var language in Enum.GetValues<UiLanguage>())
            {
                text.SetLanguage(language);
                App.UpdateRecordingCommands(
                    menu: menu,
                    text: text,
                    recording: true,
                    burst: false,
                    preparing: true);
                Assert.False(pause.IsVisible);
                Assert.False(stop.IsVisible);
                Assert.True(discard.IsVisible);
                Assert.Equal(text["shot.record.cancelPreparation"], discard.Header);
                App.UpdateRecordingCommands(
                    menu: menu,
                    text: text,
                    recording: true,
                    burst: false,
                    preparing: false);
                Assert.True(pause.IsVisible);
                Assert.Equal(text["shot.record.pause"], pause.Header);
                Assert.True(stop.IsVisible);
                Assert.True(discard.IsVisible);
                Assert.Equal(text["shot.record.stop"], stop.Header);
                Assert.Equal(text["shot.record.discard"], discard.Header);
                App.UpdateRecordingCommands(
                    menu: menu,
                    text: text,
                    recording: true,
                    burst: false,
                    preparing: false,
                    paused: true);
                Assert.Equal(text["shot.record.resume"], pause.Header);
                App.UpdateRecordingCommands(
                    menu: menu,
                    text: text,
                    recording: true,
                    burst: true,
                    preparing: false);
                Assert.False(pause.IsVisible);
                Assert.Equal(text["shot.burst.stop"], stop.Header);
                App.UpdateRecordingCommands(
                    menu: menu,
                    text: text,
                    recording: false,
                    burst: false,
                    preparing: false);
                Assert.False(pause.IsVisible);
                Assert.False(stop.IsVisible);
                Assert.False(discard.IsVisible);
            }
        }, CancellationToken.None);
    }

    /// <summary>Keeps the full-screen preparation visible while reserving recording indicators for the outside of a crop.</summary>
    [Fact]
    public void FullScreenPreparationHasAPlacement()
    {
        var viewport = new Size(1280, 720);
        var area = new CaptureArea(
            Display: new PixelRect(
                x: 0,
                y: 0,
                width: 1280,
                height: 720),
            ScreenCount: 1,
            NativeRegion: false,
            Origin: default,
            Scaling: 1,
            Viewport: viewport,
            Selection: new Rect(viewport));
        Assert.Null(RecordingIndicator.FindPlacement(area));
        Assert.True(area.DesktopRegion.Contains(RecordingIndicator.FindPlacement(area, preparing: true)!.Value.Frame));
    }

    /// <summary>Shows localized preparation and leaves only a cancel action on the countdown.</summary>
    [Fact]
    public async Task PreparationCountdownShowsSecondsAndCancelsInEveryLayout()
    {
        var session = HeadlessTestHost.For<RecordingIndicatorTests.CountdownApplication>();
        await session.Dispatch(() =>
        {
            foreach (var layout in Enum.GetValues<RecordingCountdownLayout>())
            {
                var text = new LocalizationService();
                var cancelled = 0;
                var view = new RecordingCountdownView(
                    seconds: 3,
                    text: text,
                    stop: () => throw new InvalidOperationException(),
                    discard: () => cancelled++,
                    layout: layout,
                    preparing: true);
                var size = RecordingCountdownView.SizeFor(layout);
                var window = new Window { Width = size.Width, Height = size.Height, Content = view };
                window.Show();
                try
                {
                    window.UpdateLayout();
                    var clock = view.FindControl<TextBlock>("TimeText")!;
                    var mode = view.FindControl<TextBlock>("ModeText")!;
                    var cancel = view.FindControl<Button>("Discard")!;
                    Assert.False(view.FindControl<Button>("Finish")!.IsVisible);
                    Assert.Equal("0:03", clock.Text);
                    view.UpdateElapsed(TimeSpan.FromSeconds(1.1), reduceMotion: false);
                    Assert.Equal("0:02", clock.Text);
                    foreach (var language in Enum.GetValues<UiLanguage>())
                    {
                        text.SetLanguage(language);
                        Assert.Equal(text["shot.record.prepare.status"], mode.Text);
                        Assert.Equal(text["shot.cancel"], AutomationProperties.GetName(cancel));
                    }
                    Click(window, cancel);
                    Assert.Equal(1, cancelled);
                }
                finally
                {
                    window.Close();
                }
            }
        }, CancellationToken.None);
    }

    /// <summary>Escape, the tray stop or second shortcut, and discard cancel before the first recording sample.</summary>
    /// <param name="command">Action that cancels preparation through Escape, stop, discard, or the synthetic hook</param>
    [Theory]
    [InlineData("escape")]
    [InlineData("stop")]
    [InlineData("discard")]
    [InlineData("hook")]
    public Task CancellingPreparationDoesNotSampleOrExport(string command) =>
        WithEditorAsync(async (window, editor, source, settings, memory, _, running, token) =>
        {
            var phases = new List<bool>();
            editor.RecordingPreparationChanged += phases.Add;
            var screen = window.Screens.Primary!;
            var handle = screen.TryGetPlatformHandle()!;
            var bounds = screen.Bounds;
            var display = new CaptureDisplay(
                Kind: handle.HandleDescriptor!,
                Id: handle.Handle,
                Bounds: new Rect(
                    x: bounds.X,
                    y: bounds.Y,
                    width: bounds.Width,
                    height: bounds.Height),
                Scaling: screen.Scaling,
                Orientation: screen.CurrentOrientation);
            var viewport = editor.FindControl<Canvas>("Surface")!.Bounds.Size;

            StartPreparation(window, editor);
            Assert.True(editor.IsPreparingRecording);
            Assert.True(editor.IsRecording);
            Assert.Equal(1, source.Reads);
            switch (command)
            {
                case "escape":
                    await editor.HandleEscapeAsync();
                    break;
                case "stop":
                    Assert.True(editor.FinishRecording());
                    break;
                case "hook":
                    var cancel = Assert.IsType<Func<bool>>(editor.RecordingPreparationCancellation);
                    Assert.True(await Task.Run(cancel, token));
                    break;
                default:
                    editor.DiscardRecording();
                    break;
            }
            await running.WaitAsync(token);
            Assert.Equal(new[] { true, false }, phases);
            Assert.False(editor.IsPreparingRecording);
            Assert.False(editor.FinishRecording());
            Assert.Equal(1, source.Reads);
            Assert.Empty(Directory.GetFiles(settings.ScreenshotFolder));
            Assert.Equal<Rect?>(Region, memory.Find(display, viewport));
        });

    /// <summary>Starts sampling only after preparation and encodes the whole chosen duration.</summary>
    [Fact]
    public Task PreparationTimeDoesNotConsumeTheRecordingDuration() =>
        WithEditorAsync(async (window, editor, source, settings, _, _, running, token) =>
        {
            var clock = Stopwatch.StartNew();
            var samples = new ConcurrentQueue<TimeSpan>();
            source.Sampled = () => samples.Enqueue(clock.Elapsed);
            StartPreparation(window, editor);
            Assert.Empty(samples);
            var oldCancellation = Assert.IsType<Func<bool>>(editor.RecordingPreparationCancellation);
            bool? acceptedAfterPreparation = null;
            editor.RecordingPreparationChanged += preparing =>
            {
                if (!preparing)
                {
                    acceptedAfterPreparation = oldCancellation();
                }
            };
            await running.WaitAsync(token);
            Assert.False(acceptedAfterPreparation);
            Assert.True(samples.TryPeek(out var first));
            Assert.True(first >= TimeSpan.FromSeconds(3), $"The first recording sample started at {first}.");
            var file = Assert.Single(Directory.GetFiles(settings.ScreenshotFolder));
            using var codec = SKCodec.Create(file);
            Assert.Equal(SKEncodedImageFormat.Gif, codec.EncodedFormat);
            Assert.Equal(new SKSizeI(110, 75), codec.Info.Size);
            Assert.InRange(codec.FrameInfo.Sum(frame => frame.Duration), 1940, 2060);
        });

    /// <summary>Aborts preparation of a fresh crop when a different display takes the same desktop bounds.</summary>
    [Fact]
    public Task ChangedDisplayIdentityDuringPreparationPreventsRecording()
    {
        var replaced = false;
        return WithEditorAsync(async (window, editor, source, settings, _, _, running, token) =>
        {
            var position = window.Position;
            StartPreparation(window, editor);
            Assert.True(editor.IsPreparingRecording);
            replaced = true;
            Assert.Equal(position, window.Position);

            await running.WaitAsync(token);
            Assert.Equal(1, source.Reads);
            Assert.Empty(Directory.GetFiles(settings.ScreenshotFolder));
            Assert.False(editor.IsPreparingRecording);
        }, screen => ScreenshotOverlayWindow.DescribeDesktopDisplay(screen) is { } display
            ? display with { Id = replaced ? display.Id + 1 : display.Id }
            : null);
    }

    /// <summary>Exposes and uses the scoped commands when the selected display leaves no room for an indicator.</summary>
    /// <param name="prepare">Whether to enter the delayed preparation phase before recording starts</param>
    /// <param name="loseHook">Whether the keyboard listener becomes unavailable during recording</param>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public Task FullScreenKeyboardControlsStartAfterPreparationAndDiscardWithoutWriting(bool prepare, bool loseHook)
    {
        var keys = new RecordingKeyboardBindings(
            Pause: KeyCode.VcF8,
            Discard: KeyCode.VcF9,
            AlternateStop: null,
            StopLabel: "Ctrl + Shift + 7");
        return WithEditorAsync(async (window, editor, source, settings, _, _, running, token) =>
        {
            var ready = new TaskCompletionSource<RecordingKeyboardSession>(TaskCreationOptions.RunContinuationsAsynchronously);
            RecordingKeyboardSession? active = null;
            editor.RecordingKeyboardChanged += owner =>
            {
                active = owner;
                if (owner is not null)
                {
                    ready.TrySetResult(owner);
                }
            };

            var fullScreen = editor.FindControl<Button>("FullScreenButton")!;
            Assert.True(fullScreen.IsEffectivelyVisible);
            Click(window, fullScreen);
            Click(window, editor.FindControl<Button>("RecordingGoal")!);
            var status = editor.FindControl<TextBlock>("GoalStatus")!;
            Assert.True(status.IsEffectivelyVisible);
            Assert.Contains(keys.PauseLabel, status.Text!);
            Assert.Contains(keys.DiscardLabel, status.Text!);
            if (prepare)
            {
                StartPreparation(window, editor);
                Assert.True(editor.IsPreparingRecording);
                Assert.Null(active);
                Assert.Equal(1, source.Reads);
            }
            else
            {
                editor.FindControl<Button>("RecordButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }

            var controls = await ready.Task.WaitAsync(token);
            Assert.Same(keys, controls.Bindings);
            controls.Execute(RecordingKeyboardCommand.TogglePause);
            Assert.True(editor.IsRecordingPaused);
            await Task.Delay(100, token);
            int reads = source.Reads;
            await Task.Delay(250, token);
            Assert.Equal(reads, source.Reads);
            controls.Execute(RecordingKeyboardCommand.TogglePause);
            Assert.False(editor.IsRecordingPaused);
            while (source.Reads == reads)
            {
                await Task.Delay(10, token);
            }

            if (loseHook)
            {
                editor.RevokeRecordingKeyboard();
                Assert.Null(editor.RecordingBindings);
            }
            else
            {
                controls.Execute(RecordingKeyboardCommand.Discard);
            }
            await running.WaitAsync(token);
            Assert.Null(active);
            Assert.Empty(Directory.GetFiles(settings.ScreenshotFolder));
        }, bindings: keys, selectRegion: false);
    }

    /// <summary>
    /// Keeps the full-screen selection editable when neither an indicator nor global controls can be used
    /// </summary>
    [Fact]
    public Task FullScreenWithoutRecordingControlsDoesNotStart() =>
        WithEditorAsync((window, editor, source, settings, _, _, running, _) =>
        {
            Click(window, editor.GetControl<Button>("FullScreenButton"));
            Click(window, editor.GetControl<Button>("RecordingGoal"));
            Click(window, editor.GetControl<Button>("RecordButton"));
            var notice = editor.GetControl<TextBlock>("RecordingPrivacyNotice");
            Assert.True(notice.IsEffectivelyVisible);
            Assert.Equal(new LocalizationService()["shot.record.controlsRequired"], notice.Text);
            Assert.Equal(1, source.Reads);
            Assert.False(editor.IsRecording);
            Assert.False(running.IsCompleted);
            Assert.Empty(Directory.GetFiles(settings.ScreenshotFolder));
            Assert.True(editor.GetControl<Button>("ScreenshotGoal").IsEffectivelyVisible);
            return Task.CompletedTask;
        }, bindings: null, selectRegion: false);

    /// <summary>Keeps the selected crop and redaction editable until the other app window is minimized.</summary>
    /// <param name="burst">Whether to sample a frame series instead of encoding a recording</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task VisibleAppWindowBlocksCaptureAndMinimizeAllowsRetry(bool burst)
    {
        var windows = new List<Window>();
        return WithEditorAsync(async (window, editor, source, settings, _, scenario, running, token) =>
        {
            Click(window, editor.GetControl<Button>("MarkupGoal"));
            Click(window, editor.GetControl<RadioButton>("RedactButton"));
            window.MouseDown(new Point(78, 201), MouseButton.Left);
            window.MouseMove(new Point(114, 232), RawInputModifiers.LeftMouseButton);
            window.MouseUp(new Point(114, 232), MouseButton.Left);
            window.UpdateLayout();
            var layer = editor.GetControl<Panel>("AnnotationLayer");
            Assert.Single(layer.Children);
            var marquee = editor.GetControl<Control>("Marquee");
            Assert.Equal(Region, marquee.Bounds);
            var command = GetSamplingCommand(window, editor, burst);
            var notice = editor.GetControl<TextBlock>("RecordingPrivacyNotice");

            var companion = new Window { ShowActivated = false };
            windows.Add(window);
            windows.Add(companion);
            // Use the ordinary window inventory during active sampling, including its out-of-crop indicator.
            using var observer = Window.WindowOpenedEvent.AddClassHandler<Window>((opened, _) =>
            {
                if (opened.Content is RecordingCountdownView)
                {
                    windows.Add(opened);
                }
            });
            companion.Show();
            try
            {
                Click(window, command);
                Assert.True(notice.IsEffectivelyVisible);
                Assert.Equal(new LocalizationService()["shot.record.privateWindow"], notice.Text);
                Assert.Equal(1, source.Reads);
                Assert.False(editor.IsRecording);
                Assert.False(running.IsCompleted);
                Assert.Equal(Region, marquee.Bounds);
                Assert.Single(layer.Children);
                Assert.Empty(scenario.Feedback);

                companion.WindowState = WindowState.Minimized;
                Click(window, command);
                Assert.False(notice.IsVisible);
                while (source.Reads < 3)
                {
                    await Task.Delay(10, token);
                }
                Assert.True(editor.FinishRecording());
                if (burst)
                {
                    while (!window.IsVisible)
                    {
                        await Task.Delay(10, token);
                    }
                    Assert.True(editor.GetControl<Grid>("RecentBar").IsVisible);
                    Assert.Single(layer.Children);
                    Assert.Empty(scenario.Feedback);
                    Assert.Empty(Directory.GetFiles(settings.ScreenshotFolder));
                }
                else
                {
                    await running.WaitAsync(token);
                    Assert.Equal(FeedbackKind.Success, Assert.Single(scenario.Feedback).Kind);
                    Assert.Single(Directory.GetFiles(settings.ScreenshotFolder));
                }
            }
            finally
            {
                companion.Close();
            }
        }, recordingWindows: () => windows);
    }

    /// <summary>Discards capture when a different app window appears and hides during a native read.</summary>
    /// <param name="burst">Whether to sample a frame series instead of encoding a recording</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task AppWindowShownDuringReadRejectsCaptureWithoutKnownDisplay(bool burst)
    {
        var windows = new List<Window>();
        return WithEditorAsync(async (window, editor, source, settings, _, scenario, running, token) =>
        {
            var companion = new Window { ShowActivated = false };
            windows.Add(companion);
            source.BeforeSample = async (count, sampleToken) =>
            {
                if (count == 3)
                {
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        companion.Show();
                        Assert.True(companion.IsVisible);
                        companion.Hide();
                    }, DispatcherPriority.Send, sampleToken);
                }
            };
            var notice = editor.GetControl<TextBlock>("RecordingPrivacyNotice");
            var message = new LocalizationService()["shot.record.privateWindow"];
            try
            {
                Click(window, GetSamplingCommand(window, editor, burst));
                if (burst)
                {
                    while (!notice.IsEffectivelyVisible)
                    {
                        await Task.Delay(10, token);
                    }
                    window.UpdateLayout();
                    Assert.Equal(message, notice.Text);
                    Assert.Equal(Region, editor.GetControl<Control>("Marquee").Bounds);
                    Assert.False(editor.GetControl<Grid>("RecentBar").IsVisible);
                    Assert.Empty(scenario.Feedback);
                    Assert.False(running.IsCompleted);
                }
                else
                {
                    await running.WaitAsync(token);
                    var failure = Assert.Single(scenario.Feedback);
                    Assert.Equal(FeedbackKind.Failure, failure.Kind);
                    Assert.Equal(message, failure.Caption);
                }
                Assert.False(companion.IsVisible);
                Assert.False(editor.IsRecording);
                Assert.Equal(3, source.Reads);
                Assert.Empty(Directory.GetFiles(settings.ScreenshotFolder));
            }
            finally
            {
                companion.Close();
            }
        }, desktopDisplay: _ => null, recordingWindows: () => windows);
    }

    /// <summary>Selects the editor goal required by the visible recording command.</summary>
    /// <param name="window">Headless host that dispatches the goal change</param>
    /// <param name="editor">Editor with the committed selection</param>
    /// <param name="burst">Whether to choose the frame series command</param>
    /// <returns>The button that starts sampling the selected area</returns>
    private static Button GetSamplingCommand(Window window, ScreenshotOverlayWindow editor, bool burst)
    {
        if (!burst)
        {
            Click(window, editor.GetControl<Button>("RecordingGoal"));
        }
        return editor.GetControl<Button>(burst ? "BurstButton" : "RecordButton");
    }

    /// <summary>Runs a desktop overlay with its ordinary capture flow and isolated synthetic output.</summary>
    /// <param name="check">Scenario invoked after the overlay has drawn its fixture selection</param>
    /// <param name="desktopDisplay">Optional provider used to resolve the current desktop display</param>
    /// <param name="bindings">Optional set of scoped recording shortcuts</param>
    /// <param name="selectRegion">Whether to drag the fixture rectangle before running the scenario</param>
    /// <param name="recordingWindows">Optional inventory of application windows used to test privacy checks</param>
    private static async Task WithEditorAsync(Func<Window, ScreenshotOverlayWindow, Frames, AppSettings,
        LastCaptureSelection, FeedbackCaptureTests.CaptureScenario, Task, CancellationToken, Task> check,
        Func<Screen?, CaptureDisplay?>? desktopDisplay = null, RecordingKeyboardBindings? bindings = null,
        bool selectRegion = true, Func<IEnumerable<Window>>? recordingWindows = null)
    {
        var session = HeadlessTestHost.For<ScreenshotEditorTests.ScreenshotEditorApplication>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        await session.Dispatch<bool>(async () =>
        {
            var directory = Directory.CreateTempSubdirectory("recording-preparation-");
            try
            {
                var probe = new Window();
                var bounds = probe.Screens.Primary!.Bounds;
                probe.Close();
                var source = new Frames(bounds);
                await using var scenario = new FeedbackCaptureTests.CaptureScenario();
                var settings = new AppSettings
                {
                    ScreenshotTiming = ScreenshotTiming.Frozen,
                    ScreenshotFolder = directory.FullName,
                    RecordingSeconds = 2,
                    RecordGif = true
                };
                var memory = new LastCaptureSelection();
                var editor = new ScreenshotOverlayWindow(
                    screenCapture: source,
                    l10n: new LocalizationService(),
                    saveService: scenario.Capture,
                    settings: settings,
                    feedback: scenario)
                {
                    LastSelection = memory,
                    RecordingBindings = bindings,
                    RecordingWindows = recordingWindows ?? (() => [])
                };
                var running = editor.RunAsync(_ => ValueTask.FromResult<PixelPoint?>(null), desktopDisplay);
                try
                {
                    while (TopLevel.GetTopLevel(editor) is not Window { IsVisible: true } && !running.IsCompleted)
                    {
                        await Task.Delay(10, token);
                    }
                    var window = Assert.IsType<Window>(TopLevel.GetTopLevel(editor));
                    window.UpdateLayout();
                    if (selectRegion)
                    {
                        window.MouseDown(Region.TopLeft, MouseButton.Left);
                        window.MouseMove(Region.BottomRight, RawInputModifiers.LeftMouseButton);
                        window.MouseUp(Region.BottomRight, MouseButton.Left);
                    }
                    await check(window, editor, source, settings, memory, scenario, running, token);
                }
                finally
                {
                    await editor.StopAsync().WaitAsync(TimeSpan.FromSeconds(2));
                }
                return true;
            }
            finally
            {
                directory.Delete(true);
            }
        }, CancellationToken.None);
    }

    /// <summary>Opens the recording options and selects the explicit preparation command.</summary>
    /// <param name="window">Headless window receiving toolbar pointer events</param>
    /// <param name="editor">Editor that owns the preparation command</param>
    private static void StartPreparation(Window window, ScreenshotOverlayWindow editor)
    {
        Click(window, editor.FindControl<Button>("RecordingGoal")!);
        var options = editor.FindControl<Button>("RecordingOptions")!;
        Click(window, options);
        Assert.True(options.Flyout!.IsOpen);
        var command = editor.FindControl<Button>("PrepareRecording")!;
        Assert.Equal("In 3 s", command.Content);
        command.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    /// <summary>Clicks a laid-out headless button in desktop coordinates.</summary>
    /// <param name="window">Headless window receiving the click in its coordinate space</param>
    /// <param name="button">Laid-out fixture button to click</param>
    private static void Click(Window window, Button button)
    {
        window.UpdateLayout();
        var center = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
        window.MouseDown(center, MouseButton.Left);
        window.MouseUp(center, MouseButton.Left);
    }

    /// <summary>Feeds desktop PNGs with a stable size and counts the calls before producing pixels.</summary>
    /// <param name="bounds">Desktop pixel bounds, including the origin reported by the fixture</param>
    private sealed class Frames(PixelRect bounds) : IScreenCaptureService
    {
        private int _reads;
        public int Reads => Volatile.Read(ref _reads);
        public Action? Sampled { get; set; }
        public Func<int, CancellationToken, Task>? BeforeSample { get; set; }

        /// <summary>Returns a synthetic desktop frame and distinguishes the invocation still from later samples.</summary>
        /// <param name="cancellationToken">Cancellation token checked before the fixture counts a sample</param>
        /// <returns>Alternating blue and green desktop PNGs with stable dimensions and origin</returns>
        public async Task<ScreenCaptureResult?> CaptureScreenAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = Interlocked.Increment(ref _reads);
            if (count > 1)
            {
                Sampled?.Invoke();
                if (BeforeSample is { } beforeSample)
                {
                    await beforeSample(count, cancellationToken);
                }
            }
            using var bitmap = new SKBitmap(bounds.Width, bounds.Height);
            bitmap.Erase(count % 2 == 0 ? SKColors.Green : SKColors.Blue);
            using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            return new ScreenCaptureResult(png.ToArray(), bounds.Width, bounds.Height)
            {
                DesktopOrigin = new ScreenPoint(bounds.X, bounds.Y)
            };
        }

        /// <summary>Rejects native region reads in the desktop-only fixture.</summary>
        /// <param name="x">Requested horizontal crop origin in desktop points</param>
        /// <param name="y">Requested vertical crop origin in desktop points</param>
        /// <param name="width">Requested crop width in desktop points</param>
        /// <param name="height">Requested crop height in desktop points</param>
        /// <param name="cancellationToken">Cancellation token for the unsupported read</param>
        public Task<ScreenCaptureResult?> CaptureRegionAsync(double x, double y, double width, double height,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
