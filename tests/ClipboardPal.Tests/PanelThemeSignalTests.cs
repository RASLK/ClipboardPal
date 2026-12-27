using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using ClipboardPal.Core.Models;
using SkiaSharp;

namespace ClipboardPal.Tests;

public sealed partial class PanelInteractionTests
{
    /// <summary>Each resolved palette contributes a distinct, transparent motif to the standard header.</summary>
    [Fact]
    public Task PanelThemeSignalUsesDistinctMotifsInStandardMode() =>
        WithPanelAsync(SampleCards(3), async (window, _, settings, _, _) =>
        {
            var app = Assert.IsAssignableFrom<App>(Application.Current);
            var header = window.GetControl<ThemeScene>("HeaderArtwork");
            var palettes = new Dictionary<ThemeKind, SKColor[]>();
            settings.PanelEffects = PanelEffects.Standard;
            window.Width = 1440;
            foreach (var theme in Enum.GetValues<ThemeKind>().Where(theme => theme != ThemeKind.System))
            {
                settings.ReducePanelMotion = theme == ThemeKind.NewYear;
                app.ApplyTheme(theme);
                await SettleLayoutAsync(window);

                Assert.True(header.IsVisible);
                Assert.False(header.IsPlaying);
                Assert.Equal(theme, header.Palette);
                var pixels = RenderThemeSignal(header);
                Assert.InRange(pixels.Count(pixel => pixel.Alpha > 0), 40, pixels.Length * 3 / 4);
                Assert.DoesNotContain(palettes.Values, previous => previous.AsSpan().SequenceEqual(pixels));
                palettes.Add(theme, pixels);
            }

            app.ApplyTheme(ThemeKind.System);
            await SettleLayoutAsync(window);
            Assert.True(header.IsVisible);
            Assert.False(header.IsPlaying);
            Assert.Contains(header.Palette, new[] { ThemeKind.Light, ThemeKind.Dark });
            Assert.True(palettes[header.Palette].AsSpan().SequenceEqual(RenderThemeSignal(header)));
        });

    /// <summary>Preserves the intensity choices while keeping the standard art in free space and off the timer.</summary>
    [Fact]
    public Task PanelThemeSignalRespectsSpaceAndMotionPreferences() =>
        WithPanelAsync(SampleCards(3), async (window, _, settings, _, _) =>
        {
            var app = Assert.IsAssignableFrom<App>(Application.Current);
            var header = window.GetControl<ThemeScene>("HeaderArtwork");
            var footer = window.GetControl<ThemeScene>("LegendScene");
            var tabs = window.GetControl<Border>("SpaceSwitcher");
            var legend = window.GetControl<WrapPanel>("HintBar");
            settings.PanelEffects = PanelEffects.Standard;
            settings.ReducePanelMotion = false;
            app.ApplyTheme(ThemeKind.Forest);
            window.Width = 1440;
            window.Height = 348;
            await SettleLayoutAsync(window);

            Assert.True(header.IsVisible);
            Assert.True(footer.IsVisible);
            var compactWidth = header.Bounds.Width;
            Assert.True(header.TranslatePoint(new Point(compactWidth, 0), window)!.Value.X <
                tabs.TranslatePoint(default, window)!.Value.X);
            Assert.True(footer.TranslatePoint(new Point(footer.Bounds.Width, 0), window)!.Value.X <
                legend.TranslatePoint(default, window)!.Value.X);
            Assert.False(footer.IsHitTestVisible);
            Assert.False(header.IsPlaying);
            Assert.False(footer.IsPlaying);
            Assert.Contains(RenderThemeSignal(footer), pixel => pixel.Alpha > 0);

            foreach (var level in new[] { PanelEffects.Off, PanelEffects.Subtle })
            {
                settings.PanelEffects = level;
                await SettleLayoutAsync(window);
                Assert.False(header.IsVisible);
                Assert.False(header.IsPlaying);
                Assert.False(footer.IsPlaying);
                Assert.DoesNotContain(RenderThemeSignal(footer), pixel => pixel.Alpha > 0);
            }

            settings.PanelEffects = PanelEffects.Atmospheric;
            await SettleLayoutAsync(window);
            Assert.True(header.Bounds.Width > compactWidth);
            Assert.True(header.IsPlaying);
            Assert.True(footer.IsPlaying);

            settings.ReducePanelMotion = true;
            Assert.True(header.IsVisible);
            Assert.False(header.IsPlaying);
            Assert.False(footer.IsPlaying);
            Assert.Contains(RenderThemeSignal(footer), pixel => pixel.Alpha > 0);
            settings.ReducePanelMotion = false;
            await SettleLayoutAsync(window);
            Assert.True(header.IsPlaying);
            window.HidePanel();
            Assert.False(header.IsPlaying);
            Assert.False(footer.IsPlaying);
        });

    /// <summary>Samples the artwork control directly, excluding the panel background and caret.</summary>
    /// <param name="scene">Laid-out header or footer artwork to sample</param>
    private static SKColor[] RenderThemeSignal(ThemeScene scene)
    {
        using var target = new RenderTargetBitmap(PixelSize.FromSize(scene.Bounds.Size, 1));
        target.Render(scene);
        using var png = new MemoryStream();
        target.Save(png);
        using var bitmap = SKBitmap.Decode(png.ToArray());
        return bitmap.Pixels;
    }
}
