using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using SkiaSharp;
using ShapePath = Avalonia.Controls.Shapes.Path;

namespace ClipboardPal.Tests;

[CollectionDefinition("Feedback rendering", DisableParallelization = true)]
public sealed class FeedbackRenderCollection;

[Collection("Feedback rendering")]
public sealed class FeedbackRenderTests
{
    /// <summary>A selected tab changes its inherited brush without switching themes or changing size.</summary>
    [Fact]
    public async Task SelectionRepaintsTheGlyphWhenOnlyTheForegroundChanges()
    {
        var session = HeadlessTestHost.For<FeedbackApplication>();
        await session.Dispatch(() =>
        {
            var glyph = new ThemeGlyph { Role = GlyphRole.Save, Foreground = Brushes.Blue };
            var window = new Window { Width = 48, Height = 48, Content = glyph, Background = Brushes.Black };
            window.Show();
            try
            {
                using var first = Capture(window);
                Assert.Contains(first.Pixels, pixel => pixel.Blue > 200 && pixel.Red < 30);
                glyph.Foreground = Brushes.Red;
                using var second = Capture(window);
                Assert.Contains(second.Pixels, pixel => pixel.Red > 200 && pixel.Blue < 30);
                Assert.DoesNotContain(second.Pixels, pixel => pixel.Blue > 200 && pixel.Red < 30);
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);
    }

    /// <summary>Renders the entrance, stable hold and exit without shifting the card or its caption.</summary>
    [Theory]
    [InlineData(ThemeKind.Light)]
    [InlineData(ThemeKind.Dark)]
    [InlineData(ThemeKind.Dusk)]
    [InlineData(ThemeKind.NewYear)]
    public async Task SuccessFramesFadeInAndOutAroundAStableHold(ThemeKind theme)
    {
        var session = HeadlessTestHost.For<FeedbackApplication>();
        await session.Dispatch(() =>
        {
            Assert.IsType<FeedbackApplication>(Application.Current).ApplyTheme(theme);
            var view = new FeedbackFlashView(FeedbackKind.Success, "Saved");
            var window = new Window { Width = 272, Height = 152, Content = view, Background = Brushes.Black };
            window.Show();
            try
            {
                var card = view.GetControl<Border>("StatusCard");
                var seat = view.GetControl<Border>("GlyphSeat");
                var glyph = view.GetControl<ShapePath>("Glyph");
                var caption = view.GetControl<TextBlock>("CaptionText");

                view.RenderSuccessFrame(0);
                using var start = Capture(window);
                Assert.Equal(0, card.Opacity);
                var cardBounds = card.Bounds;
                var captionBounds = caption.Bounds;

                view.RenderSuccessFrame(80);
                using var enter = Capture(window);
                Assert.InRange(card.Opacity, .35, .65);
                Assert.False(seat.RenderTransform?.Value.IsIdentity ?? true);
                Assert.Equal(theme != ThemeKind.NewYear, glyph.RenderTransform?.Value.IsIdentity ?? true);

                view.RenderSuccessFrame(240);
                using var still = Capture(window);
                Assert.Equal(1, card.Opacity);
                Assert.True(seat.RenderTransform?.Value.IsIdentity ?? true);
                Assert.True(glyph.RenderTransform?.Value.IsIdentity ?? true);

                view.RenderSuccessFrame(610);
                using var hold = Capture(window);
                Assert.True(still.Pixels.AsSpan().SequenceEqual(hold.Pixels));

                view.RenderSuccessFrame(770);
                using var exit = Capture(window);
                Assert.InRange(card.Opacity, .35, .65);
                Assert.True(seat.RenderTransform?.Value.IsIdentity ?? true);

                view.RenderSuccessFrame(880);
                using var end = Capture(window);
                Assert.Equal(0, card.Opacity);
                Assert.Equal(cardBounds, card.Bounds);
                Assert.Equal(captionBounds, caption.Bounds);
                Assert.True(start.Pixels.AsSpan().SequenceEqual(end.Pixels));
                Assert.False(start.Pixels.AsSpan().SequenceEqual(enter.Pixels));
                Assert.False(still.Pixels.AsSpan().SequenceEqual(exit.Pixels));
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);
    }

    /// <summary>Checks that the live timer releases the host only when the card is transparent.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SuccessClockReleasesTheViewAfterTheFade(bool queuedResult)
    {
        var session = HeadlessTestHost.For<FeedbackApplication>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        await session.Dispatch(async () =>
        {
            var completion = new TaskCompletionSource<FeedbackFlashView>();
            var view = new FeedbackFlashView(FeedbackKind.Success, "Saved", finished => completion.TrySetResult(finished));
            var window = new Window { Width = 272, Height = 152, Content = view };
            window.Show();
            try
            {
                if (queuedResult)
                {
                    view.FinishSoon();
                    view.RenderSuccessFrame(300);
                    Assert.Equal(0, view.GetControl<Border>("StatusCard").Opacity);
                }
                Assert.Same(view, await completion.Task.WaitAsync(timeout.Token));
                Assert.Equal(0, view.GetControl<Border>("StatusCard").Opacity);
            }
            finally
            {
                window.Close();
            }
            return true;
        }, timeout.Token);
    }

    /// <summary>Changing the preference during the live exit must never bring back an already fading card.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReducedMotionPreservesTheLiveOpacityTail(bool initiallyReduced)
    {
        var session = HeadlessTestHost.For<FeedbackApplication>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await session.Dispatch<bool>(async () =>
        {
            var app = Assert.IsType<FeedbackApplication>(Application.Current);
            app.ReduceMotion = initiallyReduced;
            var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var view = new FeedbackFlashView(FeedbackKind.Success, "Saved", _ => completed.TrySetResult());
            var window = new Window { Width = 272, Height = 152, Content = view };
            var card = view.GetControl<Border>("StatusCard");
            var exit = new List<double>();
            var reachedHold = false;
            card.PropertyChanged += (_, change) =>
            {
                if (change.Property != Visual.OpacityProperty)
                {
                    return;
                }
                if (reachedHold)
                {
                    exit.Add(card.Opacity);
                    if (card.Opacity is > 0 and < .9 && !app.ReduceMotion)
                    {
                        app.ReduceMotion = true;
                    }
                }
                reachedHold |= card.Opacity == 1;
            };
            window.Show();
            try
            {
                reachedHold |= card.Opacity == 1;
                await completed.Task.WaitAsync(timeout.Token);
                Assert.True(app.ReduceMotion);
                Assert.Contains(exit, opacity => opacity is > 0 and < .9);
                Assert.Equal(0, exit.Last());
                Assert.Equal(exit.OrderDescending(), exit);
            }
            finally
            {
                window.Close();
            }
            return true;
        }, CancellationToken.None);
    }

    /// <summary>Every palette must visibly move when time advances and remain still at a fixed time.</summary>
    [Theory]
    [InlineData(ThemeKind.Light)]
    [InlineData(ThemeKind.Dark)]
    [InlineData(ThemeKind.Dusk)]
    [InlineData(ThemeKind.NewYear)]
    public void EverySceneAnimatesWithoutRandomJitter(ThemeKind theme)
    {
        using var bitmap = new SKBitmap(520, 134);
        using var canvas = new SKCanvas(bitmap);
        foreach (var placement in Enum.GetValues<ScenePlacement>())
        {
            canvas.Clear();
            ThemeIllustration.Draw(canvas, bitmap.Width, bitmap.Height, theme, placement, 0);
            var first = bitmap.Pixels;
            canvas.Clear();
            ThemeIllustration.Draw(canvas, bitmap.Width, bitmap.Height, theme, placement, 1.2f);
            if (placement == ScenePlacement.GalleryTile)
            {
                Assert.Contains(first, color => color.Alpha != 0);
                Assert.True(first.AsSpan().SequenceEqual(bitmap.Pixels));
                continue;
            }
            Assert.True(first.Zip(bitmap.Pixels).Count(pair => pair.First != pair.Second) > 20,
                $"Expected a moving {theme} {placement}.");
            canvas.Clear();
            ThemeIllustration.Draw(canvas, bitmap.Width, bitmap.Height, theme, placement, 0);
            Assert.True(first.AsSpan().SequenceEqual(bitmap.Pixels));
        }
    }

    /// <summary>Switch the readable title background immediately while the landscape blends between palettes.</summary>
    [Fact]
    public void OnlyTheLandscapeBlendsDuringAPaletteChange()
    {
        using var bitmap = new SKBitmap(580, 144);
        using var canvas = new SKCanvas(bitmap);
        // Sample an opaque part of the title strip and the unobstructed sky to its right.
        (SKColor Title, byte Sky) Sample(ThemeKind theme, ThemeKind? previous = null, float progress = 1)
        {
            canvas.Clear();
            ThemeIllustration.Draw(canvas, bitmap.Width, bitmap.Height, theme, ScenePlacement.Preview, 0,
                previous, progress);
            return (bitmap.GetPixel(80, 40), bitmap.GetPixel(420, 38).Red);
        }

        var winter = Sample(ThemeKind.NewYear);
        var light = Sample(ThemeKind.Light);
        var start = Sample(ThemeKind.Light, ThemeKind.NewYear, 0);
        var midpoint = Sample(ThemeKind.Light, ThemeKind.NewYear, .5f);
        Assert.NotEqual(winter.Title, light.Title);
        Assert.Equal(light.Title, start.Title);
        Assert.Equal(light.Title, midpoint.Title);
        Assert.Equal(winter.Sky, start.Sky);
        Assert.InRange((int)midpoint.Sky, winter.Sky + 1, light.Sky - 1);
        Assert.Equal(light, Sample(ThemeKind.Light, ThemeKind.NewYear, 1));
    }

    /// <summary>
    /// Checks that the first rendered frame already shows the status glyph in the active palette.
    /// </summary>
    /// <param name="theme">Application appearance preference.</param>
    /// <param name="kind">Status used to select the glyph.</param>
    /// <param name="color">Expected glyph color.</param>
    /// <param name="background">Expected card color.</param>
    [Theory]
    [InlineData(ThemeKind.Light, FeedbackKind.Success, "#126A62", "#FCFCFA")]
    [InlineData(ThemeKind.Dark, FeedbackKind.Success, "#A4BEFC", "#202329")]
    [InlineData(ThemeKind.Dusk, FeedbackKind.Success, "#E4BAAB", "#322934")]
    [InlineData(ThemeKind.NewYear, FeedbackKind.Success, "#ABD9EF", "#182A38")]
    [InlineData(ThemeKind.Graphite, FeedbackKind.Success, "#D4DEE9", "#292D31")]
    [InlineData(ThemeKind.Nordic, FeedbackKind.Success, "#245E7E", "#F3F8FB")]
    [InlineData(ThemeKind.Aurora, FeedbackKind.Success, "#88E6BC", "#162B32")]
    [InlineData(ThemeKind.Forest, FeedbackKind.Success, "#BDD992", "#263125")]
    [InlineData(ThemeKind.Paper, FeedbackKind.Success, "#704D31", "#FCF5E9")]
    [InlineData(ThemeKind.Midnight, FeedbackKind.Success, "#BCC7FF", "#1C2340")]
    [InlineData(ThemeKind.Autumn, FeedbackKind.Success, "#FFBD86", "#3B2A22")]
    [InlineData(ThemeKind.Light, FeedbackKind.Failure, "#A5314C", "#FCFCFA")]
    [InlineData(ThemeKind.Light, FeedbackKind.Pending, "#464F61", "#FCFCFA")]
    [InlineData(ThemeKind.NewYear, FeedbackKind.Failure, "#F0A5AD", "#182A38")]
    [InlineData(ThemeKind.NewYear, FeedbackKind.Pending, "#C4CDDE", "#182A38")]
    public async Task FirstRenderedFrameContainsTheStatusGlyph(
        ThemeKind theme, FeedbackKind kind, string color, string background)
    {
        // The extra palettes use the actual theme dictionaries for feedback colors.
        var session = HeadlessTestHost.For<PanelInteractionTests.PanelApplication>();
        await session.Dispatch(() =>
        {
            Assert.IsAssignableFrom<App>(Application.Current).ApplyTheme(theme);
            var window = new Window
            {
                Width = 116,
                Height = 116,
                Content = new FeedbackFlashView(kind, null)
            };
            window.Show();
            try
            {
                using var bitmap = Capture(window);
                var expected = SKColor.Parse(color);
                var center = bitmap.Width / 2;
                Assert.True(NearColor(bitmap.GetPixel(center - 27, center), SKColor.Parse(background)));
                var matches = 0;
                // Sample the symbol inside its seat, away from the surrounding card.
                for (var y = center - 19; y < center + 19; y++)
                {
                    for (var x = center - 19; x < center + 19; x++)
                    {
                        if (NearColor(bitmap.GetPixel(x, y), expected))
                        {
                            matches++;
                        }
                    }
                }
                Assert.True(matches > 20, $"Only {matches} pixels matched the status glyph.");
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);
    }

    /// <summary>Updates the attached feedback view when the system's resolved palette changes.</summary>
    [Fact]
    public async Task SystemThemeFollowsTheResolvedPalette()
    {
        var session = HeadlessTestHost.For<FeedbackApplication>();
        await session.Dispatch(() =>
        {
            var app = Assert.IsType<FeedbackApplication>(Application.Current);
            app.ApplyTheme(ThemeKind.System);
            var view = new FeedbackFlashView(FeedbackKind.Success, "Saved");
            var window = new Window { Width = 272, Height = 152, Content = view };
            window.Show();
            try
            {
                var glyph = view.GetControl<ShapePath>("Glyph");
                // Avalonia publishes the platform palette at Template priority.
                app.SetValue(Application.ActualThemeVariantProperty, ThemeVariant.Light, BindingPriority.Template);
                Dispatcher.UIThread.RunJobs();
                var lightShape = glyph.Data;
                Assert.NotNull(lightShape);
                Assert.Equal(Color.Parse("#126A62"), Assert.IsAssignableFrom<ISolidColorBrush>(glyph.Stroke).Color);

                app.SetValue(Application.ActualThemeVariantProperty, ThemeVariant.Dark, BindingPriority.Template);
                Dispatcher.UIThread.RunJobs();
                Assert.NotNull(glyph.Data);
                Assert.NotSame(lightShape, glyph.Data);
                Assert.Equal(Color.Parse("#A4BEFC"), Assert.IsAssignableFrom<ISolidColorBrush>(glyph.Stroke).Color);
                Assert.Equal("Saved", view.GetControl<TextBlock>("CaptionText").Text);
                Assert.False(view.IsHitTestVisible);
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);
    }

    /// <summary>
    /// Confirms that reduced motion reveals the winter glyph immediately and cannot restart an active result.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReducedMotionKeepsTheSnowflakeAndStopsTheAnimation(bool initiallyReduced)
    {
        var session = HeadlessTestHost.For<FeedbackApplication>();
        await session.Dispatch(() =>
        {
            var app = Assert.IsType<FeedbackApplication>(Application.Current);
            app.ApplyTheme(ThemeKind.NewYear);
            app.ReduceMotion = initiallyReduced;
            var completed = 0;
            var view = new FeedbackFlashView(FeedbackKind.Success, null, _ => completed++);
            var window = new Window { Width = 116, Height = 116, Content = view };
            window.Show();
            try
            {
                var seat = view.GetControl<Border>("GlyphSeat");
                var card = view.GetControl<Border>("StatusCard");
                var glyph = view.GetControl<ShapePath>("Glyph");
                Assert.Equal(initiallyReduced, card.Opacity == 1);
                app.ReduceMotion = true;
                using var still = Capture(window);
                var cyan = SKColor.Parse("#ABD9EF");
                // Each point is near one of the six tips of the resting snowflake.
                (int X, int Y)[] tips = [(58, 45), (69, 52), (69, 64), (58, 71), (47, 64), (47, 52)];
                Assert.All(tips, tip => Assert.True(HasColorNear(still, tip.X, tip.Y, cyan),
                    $"Missing snowflake tip at ({tip.X}, {tip.Y})."));
                Assert.True(seat.RenderTransform?.Value.IsIdentity ?? true);
                Assert.True(glyph.RenderTransform?.Value.IsIdentity ?? true);
                Assert.Equal(1, card.Opacity);

                app.ReduceMotion = false;
                using var unchanged = Capture(window);
                Assert.True(still.Pixels.AsSpan().SequenceEqual(unchanged.Pixels));
                view.RenderSuccessFrame(770);
                Assert.InRange(card.Opacity, .49, .51);
                Assert.True(seat.RenderTransform?.Value.IsIdentity ?? true);
                Assert.True(glyph.RenderTransform?.Value.IsIdentity ?? true);
                view.RenderSuccessFrame(880);
                Assert.Equal(0, card.Opacity);
            }
            finally
            {
                window.Close();
            }

            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, completed);
            Assert.Equal(0, view.GetControl<Border>("StatusCard").Opacity);
        }, CancellationToken.None);
    }

    /// <summary>Keeps localized results fully laid out inside the captioned desktop overlay.</summary>
    [Theory]
    [InlineData(UiLanguage.English)]
    [InlineData(UiLanguage.Russian)]
    [InlineData(UiLanguage.German)]
    [InlineData(UiLanguage.French)]
    [InlineData(UiLanguage.Chinese)]
    [InlineData(UiLanguage.Japanese)]
    public async Task LocalizedCaptionsFitTheOverlay(UiLanguage language)
    {
        var session = HeadlessTestHost.For<FeedbackApplication>();
        await session.Dispatch(() =>
        {
            var app = Assert.IsType<FeedbackApplication>(Application.Current);
            app.ApplyTheme(ThemeKind.Light);
            app.ReduceMotion = true;
            var localization = new LocalizationService();
            localization.SetLanguage(language);
            (FeedbackKind Kind, string Key)[] examples =
            [
                (FeedbackKind.Success, "screenshot.saved.file"),
                (FeedbackKind.Pending, "screenshot.working.ocr"),
                (FeedbackKind.Failure, "screenshot.error.screenPermission")
            ];
            var window = new Window { Width = 272, Height = 152 };
            window.Show();
            try
            {
                foreach (var (kind, key) in examples)
                {
                    var message = localization[key];
                    var view = new FeedbackFlashView(kind, message);
                    window.Content = view;
                    using var frame = Capture(window);
                    var card = view.GetControl<Border>("StatusCard");
                    var caption = view.GetControl<TextBlock>("CaptionText");
                    Assert.True(caption.IsVisible);
                    Assert.Equal(message, caption.Text);
                    Assert.True(caption.TextLayout.TextLines.Sum(line => line.Length) >= message.Length,
                        $"The {language} caption for {kind} is truncated.");
                    Assert.InRange(card.Bounds.Right, 1, frame.Width);
                    Assert.InRange(card.Bounds.Bottom, 1, frame.Height);
                    Assert.True(caption.TextLayout.Height <= caption.Bounds.Height);
                }
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);
    }

    /// <summary>Finds the expected color in a small square around a snowflake tip.</summary>
    private static bool HasColorNear(SKBitmap frame, int centerX, int centerY, SKColor expected)
    {
        for (var y = centerY - 2; y <= centerY + 2; y++)
        {
            for (var x = centerX - 2; x <= centerX + 2; x++)
            {
                if (NearColor(frame.GetPixel(x, y), expected))
                {
                    return true;
                }
            }
        }
        return false;
    }

    /// <summary>Matches glyph pixels while allowing small differences from antialiasing.</summary>
    private static bool NearColor(SKColor pixel, SKColor expected) =>
        pixel.Alpha > 230 &&
        Math.Abs(pixel.Red - expected.Red) < 14 &&
        Math.Abs(pixel.Green - expected.Green) < 14 &&
        Math.Abs(pixel.Blue - expected.Blue) < 14;

    /// <summary>Renders the headless window and decodes its pixels for sampling.</summary>
    private static SKBitmap Capture(Window window)
    {
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        using var bytes = new MemoryStream();
        frame.Save(bytes);
        return SKBitmap.Decode(bytes.ToArray());
    }

    public sealed class FeedbackApplication : App
    {
        /// <summary>Leaves the application styles unloaded so feedback uses its own palette.</summary>
        public override void Initialize()
        {
        }

        /// <summary>Leaves the desktop services uninitialized during the headless test.</summary>
        public override void OnFrameworkInitializationCompleted()
        {
        }
    }

    public sealed class RenderApplication : Application
    {
        /// <summary>
        /// Supplies neutral panel and text brushes so surrounding pixels cannot match a colored status glyph
        /// </summary>
        public override void Initialize()
        {
            Resources["PanelBrush"] = Brushes.White;
            Resources["PanelBorderBrush"] = Brushes.Gray;
            Resources["TextBrush"] = Brushes.Black;
        }
    }
}
