using Avalonia;
using Avalonia.Controls;
using Avalonia.Styling;
using ClipboardPal.Platform;
using SkiaSharp;

namespace ClipboardPal.Tests;

[Collection("Feedback rendering")]
public sealed class TrayThemeTests
{
    /// <summary>The additional themes share their artwork with the tray and keep an identical outer silhouette during a pulse.</summary>
    [Theory]
    [InlineData(16)]
    [InlineData(22)]
    [InlineData(64)]
    public void CollectionTrayEmblemsRemainDistinctAndInsideTheBadge(int size)
    {
        ThemeVariant[] themes =
        [
            App.GraphiteTheme, App.NordicTheme, App.AuroraTheme, App.ForestTheme,
            App.PaperTheme, App.MidnightTheme, App.AutumnTheme
        ];
        var previous = new List<SKColor[]>();
        foreach (var theme in themes)
        {
            using var resting = TrayThemeIcon.Render(theme, size);
            using var pulse = TrayThemeIcon.Render(theme, size, 1);
            var before = resting.Pixels;
            var after = pulse.Pixels;
            Assert.Equal(before.Select(c => c.Alpha), after.Select(c => c.Alpha));
            Assert.False(before.SequenceEqual(after));
            Assert.DoesNotContain(previous, pixels => pixels.SequenceEqual(before));
            previous.Add(before);
            Assert.All(Enumerable.Range(0, size), row =>
                Assert.Equal(resting.GetPixel(size / 4, row), pulse.GetPixel(size / 4, row)));
        }
    }

    /// <summary>Checks motif contrast and a fixed silhouette in each theme at tray display sizes.</summary>
    [Theory]
    [InlineData("NewYear", 16, 0x153759, 0xAFEEFF)]
    [InlineData("NewYear", 22, 0x153759, 0xAFEEFF)]
    [InlineData("Dusk", 16, 0x4C3940, 0xE4BAAB)]
    [InlineData("Dusk", 22, 0x4C3940, 0xE4BAAB)]
    [InlineData("Light", 16, 0xE6FFFB, 0x74FAD6)]
    [InlineData("Light", 22, 0xE6FFFB, 0x74FAD6)]
    [InlineData("Dark", 16, 0x20365C, 0x7CAFFF)]
    [InlineData("Dark", 22, 0x20365C, 0x7CAFFF)]
    public void TrayMotifHasContrastAndPulsesWithoutMovingTheClipboard(
        string name, int size, int bodyRgb, int glyphRgb)
    {
        var theme = name switch
        {
            "NewYear" => App.NewYearTheme,
            "Dusk" => App.DuskTheme,
            "Light" => ThemeVariant.Light,
            "Dark" => ThemeVariant.Dark,
            _ => throw new ArgumentOutOfRangeException(nameof(name))
        };
        using var resting = TrayThemeIcon.Render(theme, size);
        using var peak = TrayThemeIcon.Render(theme, size, strength: 1);
        var stillPixels = resting.Pixels;
        var peakPixels = peak.Pixels;
        var glyph = new SKColor(0xFF000000u | (uint)glyphRgb);

        Assert.Equal(0, resting.GetPixel(0, 0).Alpha);
        // The clip's antialiased edge reaches the top center row at 16 px. Sample clear paper beside it.
        Assert.Equal(new SKColor(0xFF000000u | (uint)bodyRgb), resting.GetPixel(3 * size / 4, size / 4));
        Assert.Contains(stillPixels, pixel => pixel.Alpha == 255 && ColorDistance(pixel, glyph) < 48);
        Assert.Contains(peakPixels, pixel => pixel.Alpha == 255 && ColorDistance(pixel, glyph) < 48);
        Assert.Equal(stillPixels.Select(pixel => pixel.Alpha), peakPixels.Select(pixel => pixel.Alpha));
        Assert.False(stillPixels.SequenceEqual(peakPixels));
        Assert.All(Enumerable.Range(0, size), row =>
            Assert.Equal(resting.GetPixel(size / 4, row), peak.GetPixel(size / 4, row)));
    }

    /// <summary>Checks that the winter motif keeps six arms around its hub.</summary>
    [Fact]
    public void WinterMotifHasSixIceColoredArms()
    {
        using var winter = TrayThemeIcon.Render(App.NewYearTheme, 64);
        for (var arm = 0; arm < 6; arm++)
        {
            var angle = arm * MathF.PI / 3;
            var x = (int)MathF.Round(44 + 9 * MathF.Sin(angle));
            var y = (int)MathF.Round(41.2f - 9 * MathF.Cos(angle));
            Assert.True(winter.GetPixel(x, y).Green > 180, $"Arm {arm + 1} is visible");
        }
    }

    /// <summary>Exercises pulse replacement, reduced motion, tooltip expiry and shutdown on a headless tray object.</summary>
    [Fact]
    public async Task ThemeChangesAndShutdownRetireTheCurrentPulse()
    {
        var session = HeadlessTestHost.For<Application>();
        await session.Dispatch<bool>(async () =>
        {
            using var tray = new TrayIcon { ToolTipText = "ClipboardPal", IsVisible = true };
            using var feedback = new TrayFeedbackService();
            var templateChanges = new List<bool>();
            tray.PropertyChanged += (_, args) =>
            {
                if (OperatingSystem.IsMacOS() && args.Property == MacOSProperties.IsTemplateIconProperty)
                {
                    templateChanges.Add(MacOSProperties.GetIsTemplateIcon(tray));
                }
            };
            feedback.Attach(tray);
            if (OperatingSystem.IsMacOS())
            {
                Assert.Equal(new[] { true, false }, templateChanges);
            }
            feedback.SetTheme(App.NewYearTheme, reduceMotion: false);
            var resting = Assert.IsType<WindowIcon>(tray.Icon);
            feedback.AnimateCopy();
            Assert.NotSame(resting, tray.Icon);

            feedback.SetTheme(App.DuskTheme, reduceMotion: true);
            var dusk = Assert.IsType<WindowIcon>(tray.Icon);
            Assert.NotSame(resting, dusk);
            feedback.AnimateCopy();
            Assert.Same(dusk, tray.Icon);
            await Task.Delay(390);
            Assert.Same(dusk, tray.Icon);

            feedback.ShowMessage("Synthetic feedback", seconds: 1);
            feedback.SetVisible(false);
            feedback.SetTheme(ThemeVariant.Light, reduceMotion: false);
            var light = Assert.IsType<WindowIcon>(tray.Icon);
            Assert.False(tray.IsVisible);
            Assert.NotSame(dusk, light);
            feedback.AnimateCopy();
            Assert.Same(light, tray.Icon);
            Assert.Equal("Synthetic feedback", tray.ToolTipText);
            await Task.Delay(1200);
            Assert.Equal("ClipboardPal", tray.ToolTipText);

            feedback.SetVisible(true);
            feedback.AnimateCopy();
            Assert.NotSame(light, tray.Icon);
            var lastFrame = tray.Icon;
            feedback.Dispose();
            await Task.Delay(390);
            Assert.Same(lastFrame, tray.Icon);
            return true;
        }, CancellationToken.None);
    }

    /// <summary>Measures RGB separation with tolerance for subpixel rasterization.</summary>
    private static int ColorDistance(SKColor a, SKColor b) =>
        Math.Abs(a.Red - b.Red) + Math.Abs(a.Green - b.Green) + Math.Abs(a.Blue - b.Blue);
}
