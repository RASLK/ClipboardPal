using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Platform;
using SkiaSharp;

namespace ClipboardPal.Tests;

[Collection("Feedback rendering")]
public sealed class Mp4CaptureUiTests
{
    private static readonly string LocalEncoder = Path.Combine(Path.GetTempPath(), "synthetic-ffmpeg.exe");
    private static readonly Rect Region = new(
        x: 50,
        y: 180,
        width: 110,
        height: 75);

    /// <summary>Keeps MP4 opt-in across editor reopening and refuses to replace an unavailable persisted choice.</summary>
    [Fact]
    public async Task Mp4SelectionSurvivesSettingsRoundTripAndShowsMissingConfiguration()
    {
        var session = HeadlessTestHost.For<ScreenshotEditorTests.ScreenshotEditorApplication>();
        await session.Dispatch(() =>
        {
            var settings = new AppSettings { RecordGif = true };
            string? configuredPath = null;
            var editor = new ScreenshotOverlayWindow(
                screenCapture: null!,
                l10n: new LocalizationService(),
                saveService: null!,
                settings: settings,
                feedback: null!,
                mp4Path: () => configuredPath,
                writeMp4: NeverEncode);
            var window = new Window { Width = 900, Height = 680, Content = editor };
            window.Show();
            try
            {
                var mp4 = editor.FindControl<RadioButton>("RecordMp4")!;
                Assert.False(mp4.IsVisible);
                Assert.Equal("GIF", editor.FindControl<TextBlock>("RecordFormat")!.Text);
                configuredPath = LocalEncoder;
                settings.RecordGif = false;
                Assert.True(mp4.IsVisible);
                mp4.IsChecked = true;
                Assert.True(settings.RecordMp4);
                Assert.False(settings.RecordGif);
                Assert.Equal("MP4", editor.FindControl<TextBlock>("RecordFormat")!.Text);

                settings.RecordGif = true;
                Assert.True(editor.FindControl<RadioButton>("RecordGif")!.IsChecked);
                Assert.False(settings.RecordMp4);
                mp4.IsChecked = true;
            }
            finally
            {
                window.Close();
            }

            var persisted = JsonSerializer.Serialize(settings, AppJson.SettingsType);
            var reloaded = JsonSerializer.Deserialize(persisted, AppJson.SettingsType)!;
            var reopened = new ScreenshotOverlayWindow(
                screenCapture: null!,
                l10n: new LocalizationService(),
                saveService: null!,
                settings: reloaded,
                feedback: null!,
                mp4Path: () => null,
                writeMp4: NeverEncode);
            var unavailable = reopened.FindControl<RadioButton>("RecordMp4")!;
            Assert.True(unavailable.IsVisible);
            Assert.True(unavailable.IsChecked);
            Assert.False(unavailable.IsEnabled);
            Assert.True(reopened.FindControl<TextBlock>("Mp4Unavailable")!.IsVisible);
            Assert.False(reopened.FindControl<Button>("RecordButton")!.IsEnabled);
            Assert.False(reopened.FindControl<Button>("StartRecording")!.IsEnabled);
            Assert.False(reopened.FindControl<Button>("PrepareRecording")!.IsEnabled);
            Assert.True(reloaded.RecordMp4);

            reopened.FindControl<RadioButton>("RecordWebP")!.IsChecked = true;
            Assert.False(reloaded.RecordMp4);
            Assert.False(reloaded.RecordGif);
            Assert.True(reopened.FindControl<Button>("RecordButton")!.IsEnabled);
        }, CancellationToken.None);
    }

    /// <summary>Shows MP4 in both actual countdown windows and publishes the selected encoder output as .mp4.</summary>
    [Fact]
    public Task PreparedMp4UsesTheMp4IndicatorAndOutputExtension()
    {
        byte[] encoded = [4, 12, 24, 42];
        var invocations = 0;
        return WithEditorAsync(async (output, sample, _, _, stop, shutdown, path) =>
        {
            Assert.Equal(LocalEncoder, path);
            Interlocked.Increment(ref invocations);
            var preview = await sample(stop);
            await output.WriteAsync(encoded, shutdown);
            output.Position = 0;
            return preview;
        }, async (window, editor, source, settings, scenario, running, token) =>
        {
            var modes = new List<string?>();
            using var subscription = Window.WindowOpenedEvent.AddClassHandler<Window>((opened, _) =>
            {
                if (opened.Content is RecordingCountdownView countdown)
                {
                    modes.Add(countdown.FindControl<TextBlock>("ModeText")!.Text);
                }
            });
            RaiseClick(editor, "PrepareRecording");
            Assert.True(editor.IsPreparingRecording);
            Assert.Equal(0, invocations);
            await running.WaitAsync(token);
            var file = Assert.Single(Directory.GetFiles(settings.ScreenshotFolder));
            Assert.Equal(".mp4", Path.GetExtension(file));
            Assert.Equal(encoded, await File.ReadAllBytesAsync(file, token));
            Assert.Equal(new[] { "MP4 · Preparing", "MP4" }, modes);
            Assert.Equal(1, invocations);
            Assert.Equal(2, source.Reads);
            Assert.Equal(FeedbackKind.Success, Assert.Single(scenario.Feedback).Kind);
        });
    }

    /// <summary>Rejects a sample across a display change and keeps frames validated before a later display change.</summary>
    /// <param name="changeDuringRead">Whether the display changes before the first live read can be accepted</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task DisplayChangeRejectsAnInFlightSampleAndKeepsACompletedRecording(bool changeDuringRead)
    {
        byte[] encoded = [7, 11, 23, 71];
        var displayReplaced = false;
        var acceptedFrames = 0;
        return WithEditorAsync(async (output, sample, _, _, stop, shutdown, _) =>
        {
            var preview = await sample(stop);
            Interlocked.Increment(ref acceptedFrames);
            Volatile.Write(ref displayReplaced, true);
            await output.WriteAsync(encoded, shutdown);
            return preview;
        }, async (_, editor, source, settings, scenario, running, token) =>
        {
            if (changeDuringRead)
            {
                source.BeforeRead = () => Volatile.Write(ref displayReplaced, true);
            }
            RaiseClick(editor, "RecordButton");
            await running.WaitAsync(token);

            Assert.True(Volatile.Read(ref displayReplaced));
            Assert.Equal(2, source.Reads);
            var files = Directory.GetFiles(settings.ScreenshotFolder);
            var feedback = Assert.Single(scenario.Feedback);
            if (changeDuringRead)
            {
                Assert.Equal(0, acceptedFrames);
                Assert.Empty(files);
                Assert.Equal(FeedbackKind.Failure, feedback.Kind);
                Assert.Equal(new LocalizationService()["shot.selection.displayChanged"], feedback.Caption);
            }
            else
            {
                Assert.Equal(1, acceptedFrames);
                var file = Assert.Single(files);
                Assert.Equal(".mp4", Path.GetExtension(file));
                Assert.Equal(encoded, await File.ReadAllBytesAsync(file, token));
                Assert.Equal(FeedbackKind.Success, feedback.Kind);
            }
        }, screen => screen is null ? null : new CaptureDisplay(
            Kind: "Synthetic",
            Id: Volatile.Read(ref displayReplaced) ? 2 : 1,
            Bounds: new Rect(screen.Bounds.X, screen.Bounds.Y, screen.Bounds.Width, screen.Bounds.Height),
            Scaling: screen.Scaling,
            Orientation: screen.CurrentOrientation));
    }

    /// <summary>Reports a missing encoder or codec without publishing a substitute animation.</summary>
    /// <param name="codecMissing">Whether the injected writer reports a missing codec or failure to start the encoder</param>
    /// <param name="expectedMessage">Exact caption expected from the failure feedback</param>
    [Theory]
    [InlineData(true, "MP4 encoding failed. Verify that your ffmpeg includes libx264.")]
    [InlineData(false, "Could not start the configured ffmpeg for MP4.")]
    public Task EncoderFailureProducesExplicitFeedbackAndNoFallback(bool codecMissing, string expectedMessage) =>
        WithEditorAsync((_, _, _, _, _, _, _) => Task.FromException<byte[]>(new Mp4EncodingException(codecMissing
            ? Mp4EncodingFailure.EncodingFailed
            : Mp4EncodingFailure.StartFailed)), async (_, editor, source, settings, scenario, running, token) =>
        {
            RaiseClick(editor, "RecordButton");
            await running.WaitAsync(token);
            Assert.Equal(1, source.Reads);
            Assert.Empty(Directory.GetFiles(settings.ScreenshotFolder));
            Assert.True(settings.RecordMp4);
            var feedback = Assert.Single(scenario.Feedback);
            Assert.Equal(FeedbackKind.Failure, feedback.Kind);
            Assert.Equal(expectedMessage, feedback.Caption);
        });

    /// <summary>Creates a synthetic editor session and selects a crop without desktop capture or a codec process.</summary>
    /// <param name="writer">Test implementation of the MP4 writer injected into the editor</param>
    /// <param name="check">Scenario to run after the headless editor selects a region</param>
    /// <param name="desktopDisplay">Optional display identity reader for the synthetic editor</param>
    private static async Task WithEditorAsync(Mp4RecordingWriter writer, Func<Window, ScreenshotOverlayWindow, Frames,
        AppSettings, FeedbackCaptureTests.CaptureScenario, Task, CancellationToken, Task> check,
        Func<Screen?, CaptureDisplay?>? desktopDisplay = null)
    {
        var session = HeadlessTestHost.For<ScreenshotEditorTests.ScreenshotEditorApplication>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        await session.Dispatch<bool>(async () =>
        {
            var directory = Directory.CreateTempSubdirectory("mp4-capture-ui-");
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
                    RecordMp4 = true
                };
                var editor = new ScreenshotOverlayWindow(
                    screenCapture: source,
                    l10n: new LocalizationService(),
                    saveService: scenario.Capture,
                    settings: settings,
                    feedback: scenario,
                    mp4Path: () => LocalEncoder,
                    writeMp4: writer);
                var running = editor.RunAsync(_ => ValueTask.FromResult<PixelPoint?>(null), desktopDisplay);
                try
                {
                    while (TopLevel.GetTopLevel(editor) is not Window { IsVisible: true } && !running.IsCompleted)
                    {
                        await Task.Delay(10, token);
                    }
                    var window = Assert.IsType<Window>(TopLevel.GetTopLevel(editor));
                    window.UpdateLayout();
                    window.MouseDown(Region.TopLeft, MouseButton.Left);
                    window.MouseMove(Region.BottomRight, RawInputModifiers.LeftMouseButton);
                    window.MouseUp(Region.BottomRight, MouseButton.Left);
                    await check(window, editor, source, settings, scenario, running, token);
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

    /// <summary>Invokes a named editor recording command.</summary>
    /// <param name="editor">Editor that owns the named command button</param>
    /// <param name="name">Button name in the editor markup</param>
    private static void RaiseClick(ScreenshotOverlayWindow editor, string name) =>
        editor.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    /// <summary>Rejects any attempt to invoke a writer while only the format selection is being exercised.</summary>
    /// <param name="output">Output stream that an actual encoder would write to</param>
    /// <param name="sample">Callback that would supply the next frame to the encoder</param>
    /// <param name="session">Recording state that would control the encoder</param>
    /// <param name="quality">Quality setting that would be passed to the encoder</param>
    /// <param name="stop">Token that would signal a normal recording stop</param>
    /// <param name="shutdown">Token that would cancel encoding during shutdown</param>
    /// <param name="path">Configured encoder executable path</param>
    private static Task<byte[]> NeverEncode(Stream output, Func<CancellationToken, Task<byte[]>> sample, RecordingSession session,
        int quality, CancellationToken stop, CancellationToken shutdown, string path) =>
        throw new InvalidOperationException("The choice activated the encoder.");

    /// <summary>Returns a synthetic full desktop PNG and counts input reads.</summary>
    /// <param name="bounds">Size and origin of the synthetic desktop</param>
    private sealed class Frames(PixelRect bounds) : IScreenCaptureService
    {
        private int _reads;
        public int Reads => Volatile.Read(ref _reads);
        public Action? BeforeRead { get; set; }

        /// <summary>Returns a solid image with the origin of the synthetic desktop.</summary>
        /// <param name="cancellationToken">Cancellation token checked before counting the read</param>
        /// <returns>Cornflower-blue PNG with the synthetic desktop dimensions and origin</returns>
        public Task<ScreenCaptureResult?> CaptureScreenAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Interlocked.Increment(ref _reads);
            BeforeRead?.Invoke();
            using var bitmap = new SKBitmap(bounds.Width, bounds.Height);
            bitmap.Erase(SKColors.CornflowerBlue);
            using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            return Task.FromResult<ScreenCaptureResult?>(new ScreenCaptureResult(png.ToArray(), bounds.Width, bounds.Height)
            {
                DesktopOrigin = new ScreenPoint(bounds.X, bounds.Y)
            });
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
