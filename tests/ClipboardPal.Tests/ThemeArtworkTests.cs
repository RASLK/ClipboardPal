using ClipboardPal.Core.Models;
using SkiaSharp;

namespace ClipboardPal.Tests;

public sealed class ThemeArtworkTests
{
    /// <summary>Checks that artwork fits the smallest visible panel slots and has repeatable motion.</summary>
    [Theory]
    [InlineData(ThemeKind.Light)]
    [InlineData(ThemeKind.Dark)]
    [InlineData(ThemeKind.NewYear)]
    [InlineData(ThemeKind.Dusk)]
    [InlineData(ThemeKind.Graphite)]
    [InlineData(ThemeKind.Nordic)]
    [InlineData(ThemeKind.Aurora)]
    [InlineData(ThemeKind.Forest)]
    [InlineData(ThemeKind.Paper)]
    [InlineData(ThemeKind.Midnight)]
    [InlineData(ThemeKind.Autumn)]
    public void PanelArtworkLivesInTransparentSlots(ThemeKind theme)
    {
        foreach (var (placement, width, height) in new[]
        {
            (ScenePlacement.Garland, 90, 38), (ScenePlacement.Village, 160, 42)
        })
        {
            using var bitmap = new SKBitmap(width + 2, height + 2);
            using var canvas = new SKCanvas(bitmap);
            canvas.Translate(1, 1);
            var still = Draw(bitmap, canvas, width, height, theme, placement, 0);
            var moving = Draw(bitmap, canvas, width, height, theme, placement, 1.05f);
            var painted = still.Count(color => color.Alpha != 0);
            Assert.InRange(painted, 40, width * height * 3 / 4);
            Assert.True(still.Zip(moving).Count(pair => pair.First != pair.Second) > 8, $"{theme} {placement}");
            Assert.True(still.AsSpan().SequenceEqual(Draw(bitmap, canvas, width, height, theme, placement, 0)));
            for (var x = 0; x < bitmap.Width; x++)
            {
                Assert.Equal(0, bitmap.GetPixel(x, 0).Alpha);
                Assert.Equal(0, bitmap.GetPixel(x, height + 1).Alpha);
            }
            for (var y = 0; y < bitmap.Height; y++)
            {
                Assert.Equal(0, bitmap.GetPixel(0, y).Alpha);
                Assert.Equal(0, bitmap.GetPixel(width + 1, y).Alpha);
            }
        }
    }

    /// <summary>Verifies that gallery artwork fills the tile and has no title strip or playback dependency.</summary>
    [Theory]
    [InlineData(102)]
    [InlineData(164)]
    public void GalleryUsesFullWidthStillScenes(int width)
    {
        const int height = 49;
        using var bitmap = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bitmap);
        var artwork = new List<SKColor[]>();
        foreach (var theme in Enum.GetValues<ThemeKind>().Where(theme => theme != ThemeKind.System))
        {
            var still = Draw(bitmap, canvas, width, height, theme, ScenePlacement.GalleryTile, 0);
            Assert.All(still, pixel => Assert.Equal(255, pixel.Alpha));
            Assert.NotEqual(bitmap.GetPixel(8, 8), bitmap.GetPixel(8, height - 5));
            Assert.DoesNotContain(artwork, previous => still.AsSpan().SequenceEqual(previous));
            artwork.Add(still);
            Assert.True(still.AsSpan().SequenceEqual(Draw(bitmap, canvas, width, height, theme,
                ScenePlacement.GalleryTile, 3.2f)));
        }
    }

    /// <summary>Renders the settings gallery and both panel slots from the same artwork as the application.</summary>
    [Fact]
    public void RenderPanelThemeArtDocumentation()
    {
        var target = Environment.GetEnvironmentVariable("CLIPBOARDPAL_THEME_SHEET_DIR");
        if (string.IsNullOrEmpty(target))
        {
            return;
        }

        Assert.Empty(Directory.EnumerateFileSystemEntries(target));
        (ThemeKind Theme, uint Background)[] themes =
        [
            (ThemeKind.Light, 0xFFF3F4F4), (ThemeKind.Dark, 0xFF1A1D22),
            (ThemeKind.NewYear, 0xFF142331), (ThemeKind.Dusk, 0xFF2A232F),
            (ThemeKind.Graphite, 0xFF232528), (ThemeKind.Nordic, 0xFFE9F1F5),
            (ThemeKind.Aurora, 0xFF122329), (ThemeKind.Forest, 0xFF202B20),
            (ThemeKind.Paper, 0xFFF4ECDB), (ThemeKind.Midnight, 0xFF171C34),
            (ThemeKind.Autumn, 0xFF33251F), (ThemeKind.System, 0xFF1A1D22)
        ];
        Assert.Equal(Enum.GetValues<ThemeKind>().Order(), themes.Select(pair => pair.Theme).Order());
        using var bitmap = new SKBitmap(1102, 132 * 6 + 14);
        using var canvas = new SKCanvas(bitmap);
        using var paint = new SKPaint { IsAntialias = true };
        using var font = new SKFont(SKTypeface.Default, 12);
        canvas.Clear(new SKColor(0xFF0D1726));
        for (var index = 0; index < themes.Length; index++)
        {
            var (theme, color) = themes[index];
            var x = 10 + index % 2 * 548;
            var y = 8 + index / 2 * 132;
            paint.Color = SKColors.White;
            var name = theme == ThemeKind.NewYear ? "New Year" : theme.ToString();
            canvas.DrawText(name, x, y + 11, SKTextAlign.Left, font, paint);
            var resolved = theme == ThemeKind.System ? ThemeKind.Dark : theme;
            DrawArtSlot(canvas, paint, resolved, ScenePlacement.Preview, x, y + 16, 385, 65, color);
            using (new SKAutoCanvasRestore(canvas, true))
            {
                canvas.Translate(x + 391, y + 16);
                ThemeSwatch.DrawTile(canvas, 143, 49, theme);
            }
            DrawArtSlot(canvas, paint, resolved, ScenePlacement.Garland, x, y + 84, 150, 38, color);
            DrawArtSlot(canvas, paint, resolved, ScenePlacement.Village, x + 155, y + 84, 379, 42, color);
        }
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        using var file = File.Open(Path.Combine(target, "panel-theme-art.png"), FileMode.CreateNew, FileAccess.Write);
        png.SaveTo(file);
    }

    /// <summary>Shows one fixed point in the animation on the corresponding panel surface.</summary>
    private static void DrawArtSlot(SKCanvas canvas, SKPaint paint, ThemeKind theme, ScenePlacement placement,
        int x, int y, int width, int height, uint background)
    {
        using var restore = new SKAutoCanvasRestore(canvas, true);
        canvas.Translate(x, y);
        paint.Color = new SKColor(background);
        canvas.DrawRect(0, 0, width, height, paint);
        ThemeIllustration.Draw(canvas, width, height, theme, placement, placement == ScenePlacement.Preview ? 0 : .8f);
    }

    /// <summary>Samples the production renderer on a transparent surface.</summary>
    private static SKColor[] Draw(SKBitmap bitmap, SKCanvas canvas, int width, int height, ThemeKind theme,
        ScenePlacement placement, float seconds)
    {
        canvas.Clear();
        ThemeIllustration.Draw(canvas, width, height, theme, placement, seconds);
        return bitmap.Pixels;
    }
}
