using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Platform;

namespace ClipboardPal.Tests;

[Collection("Feedback rendering")]
public sealed class RecordingIndicatorTests
{
    /// <summary>A slim horizontal margin that held the original stop control must remain usable.</summary>
    [Fact]
    public void CompactCountdownFitsTheLowerEdgeOfANearlyFullScreenSelection()
    {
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
            Viewport: new Size(1280, 720),
            Selection: new Rect(
                x: 0,
                y: 0,
                width: 1280,
                height: 656));
        var (frame, layout) = RecordingIndicator.FindPlacement(area)!.Value;
        Assert.Equal(RecordingCountdownLayout.Compact, layout);
        Assert.True(frame.Top >= area.DesktopRegion.Bottom + 8);
        Assert.True(frame.Bottom <= area.Display.Bottom - 8);
    }

    /// <summary>Keeps the most readable layout that fits outside the selection at fractional display scaling.</summary>
    /// <param name="freeWidth">Logical width left outside the selection at the fixture scaling</param>
    /// <param name="expectedLayout">Expected layout name, or <see langword="null"/> when the indicator cannot fit</param>
    [Theory]
    [InlineData(240, "Wide")]
    [InlineData(185, "Compact")]
    [InlineData(112, "Narrow")]
    [InlineData(90, null)]
    [InlineData(0, null)]
    public void PlacementKeepsControlsOutsideTheCapture(int freeWidth, string? expectedLayout)
    {
        var area = new CaptureArea(
            Display: new PixelRect(
                x: -1920,
                y: -180,
                width: 1920,
                height: 1080),
            ScreenCount: 2,
            NativeRegion: false,
            Origin: new PixelPoint(-1920, -180),
            Scaling: 1.5,
            Viewport: new Size(1280, 720),
            Selection: new Rect(
                x: 0,
                y: 0,
                width: 1280 - freeWidth,
                height: 720));
        if (expectedLayout is null)
        {
            Assert.Null(RecordingIndicator.FindPlacement(area));
            return;
        }

        var (frame, layout) = RecordingIndicator.FindPlacement(area)!.Value;
        Assert.Equal(expectedLayout, layout.ToString());
        Assert.True(new Rect(
            x: -1920,
            y: -180,
            width: 1920,
            height: 1080).Contains(frame));
        Assert.False(area.DesktopRegion.Intersects(frame));
    }

    /// <summary>Checks theme brushes, localized actions, countdown steps, and command hit targets in every layout.</summary>
    [Fact]
    public async Task CountdownUpdatesAndBothCommandsWorkWithoutFocusing()
    {
        var session = HeadlessTestHost.For<CountdownApplication>();
        await session.Dispatch(() =>
        {
            var app = Assert.IsType<CountdownApplication>(Application.Current);
            var text = new LocalizationService();
            foreach (var layout in Enum.GetValues<RecordingCountdownLayout>())
            {
                var finished = 0;
                var discarded = 0;
                var view = new RecordingCountdownView(
                    seconds: 5,
                    text: text,
                    stop: () => finished++,
                    discard: () => discarded++,
                    burst: layout == RecordingCountdownLayout.Narrow,
                    gif: layout == RecordingCountdownLayout.Wide,
                    layout: layout);
                var size = RecordingCountdownView.SizeFor(layout);
                var window = new Window { Width = size.Width, Height = size.Height, Content = view };
                window.Show();
                try
                {
                    window.UpdateLayout();
                    var finish = view.FindControl<Button>("Finish")!;
                    var discard = view.FindControl<Button>("Discard")!;
                    var mode = view.FindControl<TextBlock>("ModeText")!;
                    var clock = view.FindControl<TextBlock>("TimeText")!;
                    var progress = Assert.IsType<ScaleTransform>(view.FindControl<Border>("RemainingBar")!.RenderTransform);
                    var card = view.FindControl<Border>("Card")!;
                    var burst = layout == RecordingCountdownLayout.Narrow;

                    text.SetLanguage(UiLanguage.English);
                    var format = layout == RecordingCountdownLayout.Wide ? "GIF" : "WebP";
                    Assert.Equal(burst ? "Burst" : format, mode.Text);
                    text.SetLanguage(UiLanguage.Russian);
                    Assert.Equal(burst ? text["shot.burst"] : format, mode.Text);
                    Assert.Equal(text[burst ? "shot.burst.stop" : "shot.record.stop"], AutomationProperties.GetName(finish));
                    Assert.Equal(text[burst ? "shot.cancel" : "shot.record.discard"], AutomationProperties.GetName(discard));
                    Assert.Null(ToolTip.GetTip(discard));

                    foreach (var (theme, color) in new[]
                             {
                                 (ThemeKind.Light, "#FFFCFCFA"),
                                 (ThemeKind.Dark, "#FF202329"),
                                 (ThemeKind.NewYear, "#FF182A38"),
                                 (ThemeKind.Dusk, "#FF322934")
                             })
                    {
                        app.ApplyTheme(theme);
                        Assert.Equal(Color.Parse(color), Assert.IsAssignableFrom<ISolidColorBrush>(card.Background).Color);
                    }
                    window.UpdateLayout();

                    Assert.Equal("0:05", clock.Text);
                    Assert.Equal(1, progress.ScaleX);
                    var initialClockBounds = clock.Bounds;
                    var initialTextWidth = clock.TextLayout.Width;
                    view.UpdateElapsed(TimeSpan.FromSeconds(2.4), reduceMotion: false);
                    Assert.Equal("0:03", clock.Text);
                    Assert.Equal(0.52, progress.ScaleX, 2);
                    view.UpdateElapsed(TimeSpan.FromSeconds(2.4), reduceMotion: true);
                    Assert.Equal(0.6, progress.ScaleX, 2);
                    view.UpdateElapsed(TimeSpan.FromSeconds(2.8), reduceMotion: true);
                    Assert.Equal(0.6, progress.ScaleX, 2);
                    view.UpdateElapsed(TimeSpan.FromSeconds(4.5), reduceMotion: true);
                    Assert.Equal("0:01", clock.Text);
                    Assert.Equal(initialTextWidth, clock.TextLayout.Width, 2);
                    view.UpdateElapsed(TimeSpan.FromSeconds(8), reduceMotion: false);
                    Assert.Equal("0:00", clock.Text);
                    Assert.Equal(0, progress.ScaleX);
                    window.UpdateLayout();
                    Assert.Equal(initialClockBounds, clock.Bounds);

                    foreach (var command in new[] { finish, discard })
                    {
                        Assert.False(command.Focusable);
                        Assert.False(command.IsTabStop);
                        var center = command.TranslatePoint(new Point(command.Bounds.Width / 2, command.Bounds.Height / 2), window);
                        Assert.NotNull(center);
                        Assert.True(new Rect(size).Contains(center.Value));
                        window.MouseMove(center.Value);
                        if (layout == RecordingCountdownLayout.Wide && command == discard)
                        {
                            Assert.Equal(text["shot.cancel"], mode.Text);
                            Assert.Equal(format, AutomationProperties.GetName(mode));
                            window.MouseMove(new Point(2, 2));
                            Assert.Equal(format, mode.Text);
                        }
                        window.MouseDown(center.Value, MouseButton.Left);
                        window.MouseUp(center.Value, MouseButton.Left);
                        Assert.False(command.IsFocused);
                    }
                    Assert.Equal(1, finished);
                    Assert.Equal(1, discarded);
                }
                finally
                {
                    window.Close();
                }
            }
        }, CancellationToken.None);
    }

    /// <summary>Exposes a localized pause target without hiding stop, discard or the remaining time.</summary>
    [Fact]
    public async Task PauseControlFitsAndChangesToResumeInEveryLayout()
    {
        var host = HeadlessTestHost.For<CountdownApplication>();
        await host.Dispatch(() =>
        {
            var text = new LocalizationService();
            foreach (var layout in Enum.GetValues<RecordingCountdownLayout>())
            {
                bool paused = false;
                var view = new RecordingCountdownView(
                    seconds: 5,
                    text: text,
                    stop: () => { },
                    discard: () => { },
                    layout: layout,
                    togglePause: () => paused = !paused);
                var size = RecordingCountdownView.SizeFor(layout, canPause: true);
                var window = new Window { Width = size.Width, Height = size.Height, Content = view };
                window.Show();
                try
                {
                    window.UpdateLayout();
                    var pause = view.FindControl<Button>("Pause")!;
                    var time = view.FindControl<TextBlock>("TimeText")!;
                    var center = pause.TranslatePoint(new Point(pause.Bounds.Width / 2, pause.Bounds.Height / 2), window)!.Value;
                    Assert.True(new Rect(size).Contains(center));
                    Assert.Equal(text["shot.record.pause"], AutomationProperties.GetName(pause));
                    window.MouseDown(center, MouseButton.Left);
                    window.MouseUp(center, MouseButton.Left);
                    Assert.True(paused);
                    view.UpdatePause(paused);
                    view.UpdateElapsed(TimeSpan.FromSeconds(1.2), reduceMotion: false);
                    foreach (var language in Enum.GetValues<UiLanguage>())
                    {
                        text.SetLanguage(language);
                        Assert.Equal(text["shot.record.resume"], AutomationProperties.GetName(pause));
                        Assert.Equal("0:04", time.Text);
                    }
                    Assert.True(view.FindControl<Button>("Finish")!.IsVisible);
                    Assert.True(view.FindControl<Button>("Discard")!.IsVisible);
                    Assert.False(pause.IsFocused);
                    Assert.Equal(center, pause.TranslatePoint(new Point(pause.Bounds.Width / 2, pause.Bounds.Height / 2), window)!.Value);
                }
                finally
                {
                    window.Close();
                }
            }
        }, CancellationToken.None);
    }

    public sealed class CountdownApplication : App
    {
        /// <summary>Leaves desktop integrations uninitialized during the headless test.</summary>
        public override void OnFrameworkInitializationCompleted()
        {
        }
    }
}
