using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using SkiaSharp;
using ShapePath = Avalonia.Controls.Shapes.Path;

namespace ClipboardPal.Tests;

[Collection("Feedback rendering")]
public sealed class ThemeCollectionArtTests
{
    private static readonly (ThemeKind Theme, GlyphRole Role, bool Light)[] Collection =
    [
        (ThemeKind.Graphite, GlyphRole.Graphite, false),
        (ThemeKind.Nordic, GlyphRole.Nordic, true),
        (ThemeKind.Aurora, GlyphRole.Aurora, false),
        (ThemeKind.Forest, GlyphRole.Forest, false),
        (ThemeKind.Paper, GlyphRole.Paper, true),
        (ThemeKind.Midnight, GlyphRole.Midnight, false),
        (ThemeKind.Autumn, GlyphRole.Autumn, false)
    ];

    /// <summary>Checks palette identity, accessible foregrounds and the confirmation shown by the actual feedback control.</summary>
    [Fact]
    public async Task CollectionPaletteAndSymbolsFollowTheResolvedTheme()
    {
        var session = HeadlessTestHost.For<PanelInteractionTests.PanelApplication>();
        await session.Dispatch<bool>(async () =>
        {
            var app = Assert.IsAssignableFrom<App>(Application.Current);
            var foreground = new HashSet<Color>();
            var feedback = new HashSet<string>();
            var view = new FeedbackFlashView(FeedbackKind.Success, "Saved");
            var window = new Window { Width = 260, Height = 140, Content = view };
            window.Show();
            try
            {
                foreach (var (theme, role, light) in Collection)
                {
                    app.ApplyTheme(theme);
                    await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                    var variant = window.ActualThemeVariant;
                    Assert.Equal(theme, ThemeScene.Resolve(variant));
                    var card = ResourceColor(app, variant, "CardBrush");
                    Assert.Equal(light, Luminance(card) > .5);
                    Assert.True(foreground.Add(ResourceColor(app, variant, "AccentBrush")));
                    foreach (var (ink, background) in new[]
                    {
                        ("TextBrush", "CardBrush"), ("TextMutedBrush", "CardSelectedBrush"),
                        ("AccentTextBrush", "AccentBrush"), ("TextBrush", "FeedbackCardBrush"),
                        ("FeedbackGlyphBrush", "FeedbackSeatBrush"), ("ErrorBrush", "FeedbackCardBrush")
                    })
                    {
                        var a = Luminance(ResourceColor(app, variant, ink));
                        var b = Luminance(ResourceColor(app, variant, background));
                        var contrast = (Math.Max(a, b) + .05) / (Math.Min(a, b) + .05);
                        Assert.True(contrast >= 4.5, $"{theme}: {ink} against {background} is {contrast:F2}:1.");
                    }

                    var success = Assert.IsAssignableFrom<Geometry>(ThemeCollectionArt.SuccessGlyph(theme));
                    var rendered = Assert.IsAssignableFrom<Geometry>(view.GetControl<ShapePath>("Glyph").Data);
                    Assert.Equal(success.Bounds, rendered.Bounds);
                    Assert.True(feedback.Add(Assert.IsType<string>(ThemeCollectionArt.SuccessPath(theme))));
                    Assert.Same(ThemeCollectionArt.EmblemGlyph(role, ThemeKind.Dark),
                        ThemeCollectionArt.EmblemGlyph(GlyphRole.Emblem, theme));
                    var command = ThemeCollectionArt.CommandGlyph(theme, GlyphRole.Save);
                    Assert.NotNull(command);
                    Assert.InRange(command.Value.Signature.Bounds.Left, 16, 20);
                }

                app.ApplyTheme(ThemeKind.Dark);
                await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                Assert.Null(ThemeCollectionArt.SuccessGlyph(ThemeKind.Dark));
                Assert.Equal(ThemeKind.Dark, ThemeScene.Resolve(window.ActualThemeVariant));
            }
            finally
            {
                window.Close();
            }
            return true;
        }, CancellationToken.None);
    }

    /// <summary>Exercises the shared animation lifetime through a palette change, reduced motion and a hidden window.</summary>
    [Fact]
    public async Task CollectionIllustrationsHaveTheSameMotionOwnershipAsEarlierThemes()
    {
        var session = HeadlessTestHost.For<PanelInteractionTests.PanelApplication>();
        await session.Dispatch<bool>(async () =>
        {
            var app = Assert.IsAssignableFrom<App>(Application.Current);
            var scene = new ThemeScene { Placement = ScenePlacement.Preview };
            var window = new Window { Width = 480, Height = 180, Content = scene };
            app.ApplyTheme(ThemeKind.Aurora);
            window.Show();
            try
            {
                await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                Assert.True(scene.IsPlaying);
                Assert.False(scene.IsHitTestVisible);
                app.ApplyTheme(ThemeKind.Nordic);
                await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                Assert.Equal(ThemeKind.Nordic, scene.Palette);
                app.ReduceMotion = true;
                Assert.False(scene.IsPlaying);
                app.ReduceMotion = false;
                Assert.True(scene.IsPlaying);
                window.Hide();
                Assert.False(scene.IsPlaying);
            }
            finally
            {
                window.Close();
            }
            return true;
        }, CancellationToken.None);
    }

    /// <summary>Checks stable render samples and bounded movement at sizes used by the panel, settings and capture UI.</summary>
    [Fact]
    public void CollectionIllustrationsAreStableAndAnimateAtEveryPlacement()
    {
        foreach (var (theme, _, _) in Collection)
        {
            foreach (var (placement, width, height) in new[]
            {
                (ScenePlacement.Preview, 520, 184), (ScenePlacement.Capture, 110, 70),
                (ScenePlacement.Header, 25, 25), (ScenePlacement.Trim, 24, 24)
            })
            {
                using var bitmap = new SKBitmap(width, height);
                using var canvas = new SKCanvas(bitmap);
                var still = Sample(bitmap, canvas, theme, placement, 0);
                var moving = Sample(bitmap, canvas, theme, placement, 1.05f);
                var differences = still.Zip(moving).Count(pair => pair.First != pair.Second);
                Assert.True(differences >= 6, $"{theme} {placement} only changed {differences} pixels.");
                Assert.True(still.AsSpan().SequenceEqual(Sample(bitmap, canvas, theme, placement, 0)));
            }
        }
    }

    /// <summary>Exports an optional comparison of the production Skia artwork at its runtime proportions.</summary>
    [Fact]
    public void RenderThemeCollectionArtDocumentation()
    {
        var target = Environment.GetEnvironmentVariable("CLIPBOARDPAL_WORKFLOW_CAPTURE_DIR");
        if (string.IsNullOrEmpty(target))
        {
            return;
        }

        using var bitmap = new SKBitmap(702, 150 * Collection.Length + 12);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(new SKColor(0xFF20252B));
        for (var index = 0; index < Collection.Length; index++)
        {
            var theme = Collection[index].Theme;
            var top = 12 + index * 150;
            DrawReferenceTile(canvas, 12, top, 512, 134, theme, ScenePlacement.Preview);
            DrawReferenceTile(canvas, 536, top, 154, 98, theme, ScenePlacement.Capture);
            DrawReferenceTile(canvas, 601, top + 108, 24, 24, theme, ScenePlacement.Header);
        }

        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        using var file = File.Create(Path.Combine(target, "theme-collection-art.png"));
        png.SaveTo(file);
    }

    /// <summary>Composes one production drawing onto the reference sheet.</summary>
    private static void DrawReferenceTile(SKCanvas canvas, int x, int y, int width, int height, ThemeKind theme,
        ScenePlacement placement)
    {
        using var restore = new SKAutoCanvasRestore(canvas, true);
        canvas.Translate(x, y);
        ThemeIllustration.Draw(canvas, width, height, theme, placement, 0);
    }

    /// <summary>Reads the resolved brush by key, including inherited resources.</summary>
    private static Color ResourceColor(App app, ThemeVariant variant, string key)
    {
        Assert.True(app.TryGetResource(key, variant, out var value), $"{variant} did not define {key}.");
        return Assert.IsAssignableFrom<ISolidColorBrush>(value).Color;
    }

    /// <summary>Copies the pixels of a production scene rendered at one chosen time.</summary>
    private static SKColor[] Sample(SKBitmap bitmap, SKCanvas canvas, ThemeKind theme, ScenePlacement placement, float time)
    {
        canvas.Clear();
        ThemeIllustration.Draw(canvas, bitmap.Width, bitmap.Height, theme, placement, time);
        return bitmap.Pixels;
    }

    /// <summary>Calculates relative luminance from the brush's sRGB channels.</summary>
    private static double Luminance(Color color) =>
        .2126 * Linearize(color.R) + .7152 * Linearize(color.G) + .0722 * Linearize(color.B);

    /// <summary>Converts one sRGB channel to linear light.</summary>
    private static double Linearize(byte channel)
    {
        var value = channel / 255d;
        return value <= .04045 ? value / 12.92 : Math.Pow((value + .055) / 1.055, 2.4);
    }
}
