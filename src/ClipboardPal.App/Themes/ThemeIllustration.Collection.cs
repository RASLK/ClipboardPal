using ClipboardPal.Core.Models;
using SkiaSharp;
using static System.MathF;

namespace ClipboardPal;

internal readonly partial struct ThemeIllustration
{
    /// <summary>Keeps the composition legible on a compact capture card and leaves room for preview controls.</summary>
    private uint DrawCollectionScene(ThemeKind theme, bool capture)
    {
        (uint title, uint top, uint bottom) = theme switch
        {
            ThemeKind.Graphite => (0xFF232528, 0xFF25292E, 0xFF47535D),
            ThemeKind.Nordic => (0xFFE9F1F5, 0xFFE0EDF3, 0xFFB7D1E0),
            ThemeKind.Aurora => (0xFF122329, 0xFF101D32, 0xFF1E4248),
            ThemeKind.Forest => (0xFF202B20, 0xFF202D24, 0xFF394E38),
            ThemeKind.Paper => (0xFFF4ECDB, 0xFFF8EDDA, 0xFFE5C8A6),
            ThemeKind.Midnight => (0xFF171C34, 0xFF11152E, 0xFF282C56),
            ThemeKind.Autumn => (0xFF33251F, 0xFF37251F, 0xFF714B3D),
            _ => throw new ArgumentOutOfRangeException(nameof(theme))
        };
        Gradient(0, 0, _width, _height, 0, 0, _width * .9f, _height, top, bottom);

        using var restore = new SKAutoCanvasRestore(_canvas, true);
        var width = Min(_width, _height * (capture ? 1.65f : 2.45f));
        var height = Min(_height, width * .67f);
        var left = capture ? (_width - width) / 2 : Max(0, _width - width * .95f);
        _canvas.Translate(left, (_height - height) / 2);
        _canvas.Scale(width / 160, height / 100);
        var drift = Sin(_time * 1.3f);

        switch (theme)
        {
            case ThemeKind.Graphite:
                GraphiteDraft(drift);
                break;
            case ThemeKind.Nordic:
                NordicFjord(drift);
                break;
            case ThemeKind.Aurora:
                AuroraCurtains(drift);
                break;
            case ThemeKind.Forest:
                ForestFronds(drift);
                break;
            case ThemeKind.Paper:
                PaperLeaves(drift);
                break;
            case ThemeKind.Midnight:
                MidnightOrbit(drift);
                break;
            case ThemeKind.Autumn:
                AutumnBranch(drift);
                break;
        }

        return title;
    }

    /// <summary>Settles a small vector mark in the header without adding another animation clock.</summary>
    private void DrawCollectionEmblem(ThemeKind theme)
    {
        var (source, accent) = ThemeCollectionArt.SceneEmblem(theme);
        using var emblem = SKPath.ParseSvgPathData(source);
        using var restore = new SKAutoCanvasRestore(_canvas, true);
        var unit = Min(_width, _height) / 28;
        var phase = Sin(_time * 2.8f);
        _canvas.Translate(_width / 2, _height / 2 + phase * .8f);
        _canvas.RotateDegrees(phase * (theme == ThemeKind.Graphite ? 2 : 5));
        _canvas.Scale(unit, unit);
        _canvas.Translate(-12, -12);
        _paint.Style = SKPaintStyle.Stroke;
        _paint.StrokeWidth = 1.9f;
        _paint.Color = new SKColor(accent);
        _canvas.DrawPath(emblem, _paint);
    }

    /// <summary>Layers measured graphite plates over a faint drafting grid.</summary>
    private void GraphiteDraft(float drift)
    {
        const uint grid = 0x347D8E9D;
        for (var i = 0; i < 10; i++)
        {
            Line(12 + i * 15, 11, 12 + i * 15, 88, grid, .48f);
        }
        for (var i = 0; i < 6; i++)
        {
            Line(12, 12 + i * 15, 147, 12 + i * 15, grid, .48f);
        }
        Line(25, 82, 138, 82, 0x618C9BA8, .65f);
        Line(25, 79, 25, 85, 0xFFB1BECA, .9f);
        Line(138, 79, 138, 85, 0xFFB1BECA, .9f);

        DraftPlate(61, 0xFF303A43, 0xFF7C8C99);
        DraftPlate(49, 0xFF434F59, 0xFF9EADB8);
        DraftPlate(37, 0xFF63717D, 0xFFD4DEE9);
        Line(45, 37, 84, 55, 0xFFB2C0CD, .7f);
        Line(84, 55, 121, 37, 0xFFB2C0CD, .7f);
        var marker = 82 + 12 * drift;
        Line(marker, 15, marker, 33, 0xFFE1C99F, .75f);
        Circle(marker, 35, 1.45f, 0xFFE9D7B5);
    }

    /// <summary>Draws a single isometric plate for the stack.</summary>
    private void DraftPlate(float y, uint surface, uint edge)
    {
        _path.Rewind();
        _path.MoveTo(30, y);
        _path.LineTo(83, y - 25);
        _path.LineTo(137, y);
        _path.LineTo(83, y + 23);
        _path.Close();
        Fill(surface);
        Stroke(edge, 1.02f);
    }

    /// <summary>Builds a pale shoreline from angular glacial peaks and gently moving water.</summary>
    private void NordicFjord(float drift)
    {
        Circle(114, 24, 10, 0xFFE5B88B);
        _path.Rewind();
        _path.MoveTo(1, 68);
        _path.LineTo(43, 24);
        _path.LineTo(68, 51);
        _path.LineTo(91, 13);
        _path.LineTo(143, 64);
        _path.LineTo(160, 57);
        _path.LineTo(160, 100);
        _path.LineTo(0, 100);
        _path.Close();
        Fill(0xFF7299B0);

        _path.Rewind();
        _path.MoveTo(32, 35);
        _path.LineTo(43, 24);
        _path.LineTo(57, 39);
        _path.LineTo(45, 35);
        _path.LineTo(39, 39);
        _path.Close();
        _path.MoveTo(76, 36);
        _path.LineTo(91, 13);
        _path.LineTo(112, 34);
        _path.LineTo(94, 29);
        _path.LineTo(85, 35);
        _path.Close();
        Fill(0xFFF1F6F7);

        Gradient(0, 68, 160, 32, 45, 68, 110, 100, 0xFFD2E7ED, 0xFF82AFBF);
        for (var i = 0; i < 8; i++)
        {
            var x = 26 + 17 * i % 92 + drift * (i % 3 + 2);
            var y = 73 + i * 3.2f;
            Line(x, y, x + 17 + i % 3 * 9, y, i % 2 == 0 ? 0xFFF7FBFA : 0x9489A8B5, 1);
        }
    }

    /// <summary>Folds translucent aurora ribbons without blur, shaders per strand, or particle layers.</summary>
    private void AuroraCurtains(float drift)
    {
        for (var i = 0; i < 12; i++)
        {
            Circle((i * 43 + 19) % 158, 7 + i * 29 % 53, i % 3 == 0 ? .8f : .45f, 0xA8CFDBFF);
        }
        AuroraRibbon(7, drift * 4, 0xFF96E4C0);
        AuroraRibbon(22, -drift * 5, 0xFFB8AAF1);
        AuroraRibbon(34, drift * 3, 0xFF63C5B4);
        _path.Rewind();
        _path.MoveTo(0, 91);
        _path.CubicTo(32, 67, 45, 76, 71, 83);
        _path.QuadTo(103, 65, 160, 79);
        _path.LineTo(160, 100);
        _path.LineTo(0, 100);
        _path.Close();
        Fill(0xFF183539);
    }

    /// <summary>Paints one light ribbon with a clean leading edge.</summary>
    private void AuroraRibbon(float level, float drift, uint color)
    {
        _path.Rewind();
        _path.MoveTo(0, level + 29);
        _path.CubicTo(33, level + 52, 48, level - 9 + drift, 87, level + 6);
        _path.CubicTo(117, level + 18, 139, level + 3 - drift, 160, level - 10);
        Stroke(Fade(color, .13f), 13);
        Stroke(Fade(color, .37f), 5);
        Stroke(Fade(color, .83f), 1.2f);
    }

    /// <summary>Stages three fern fronds with a small movement in the nearest frond.</summary>
    private void ForestFronds(float drift)
    {
        Glow(117, 18, 38, 0xFFDBD4A0, .48f);
        Frond(28, 102, .83f, -31, 0xFF6D895F, 0xFF8F9D72);
        Frond(128, 108, .90f, 23, 0xFF536F50, 0xFF8F9D72);
        Frond(87, 100, 1.11f, 18 + drift * 2.1f, 0xFFA8C489, 0xFFC7DD9B);
        for (var i = 0; i < 6; i++)
        {
            var x = 91 + i * 11 % 56 + drift * (i % 3 + 1);
            Circle(x, 15 + i * 13 % 47, i % 2 == 0 ? 1.2f : .65f, 0xC8F6DEA0);
        }
    }

    /// <summary>Constructs each fern with tapered paired leaflets along its central stem.</summary>
    private void Frond(float x, float y, float scale, float angle, uint leaf, uint stem)
    {
        using var restore = new SKAutoCanvasRestore(_canvas, true);
        _canvas.Translate(x, y);
        _canvas.RotateDegrees(angle);
        _canvas.Scale(scale);
        Line(0, 0, 0, -72, stem, 1.35f);
        for (var i = 0; i < 7; i++)
        {
            var baseY = -15 - i * 7.7f;
            var reach = 25 - i * 2.75f;
            _path.Rewind();
            _path.MoveTo(0, baseY);
            _path.QuadTo(-reach * .68f, baseY + 1, -reach, baseY - 12);
            _path.QuadTo(-reach * .35f, baseY - 11, 0, baseY - 1);
            _path.QuadTo(reach * .63f, baseY - 13, reach, baseY - 15);
            _path.QuadTo(reach * .77f, baseY - 5, 0, baseY);
            _path.Close();
            Fill(leaf);
        }
    }

    /// <summary>Layers ruled vellum and a small wax seal with a gently lifting fold.</summary>
    private void PaperLeaves(float drift)
    {
        PaperSheet(31, 18, -14, 0xFFCAAA89, 0xFFE6C9A6, 0);
        PaperSheet(53, 14, 9, 0xFFE6CBA9, 0xFFBC9876, 0);
        PaperSheet(56, 10, -5, 0xFFFFF8E8, 0xFFD1AB88, drift);
        Circle(115, 77, 9.5f, 0xFF9F5D43);
        Circle(114, 76, 6.7f, 0xFFB27155);
        Line(110, 76, 113, 79, 0xFFE9BF9A, 1);
        Line(113, 79, 118, 73, 0xFFE9BF9A, 1);
    }

    /// <summary>Draws the sheet and its folded corner without storing layered images.</summary>
    private void PaperSheet(float x, float y, float rotation, uint paper, uint ink, float fold)
    {
        using var restore = new SKAutoCanvasRestore(_canvas, true);
        _canvas.Translate(x, y);
        _canvas.RotateDegrees(rotation);
        _path.Rewind();
        _path.MoveTo(0, 0);
        _path.LineTo(42, 0);
        _path.LineTo(60, 17);
        _path.LineTo(60, 79);
        _path.QuadTo(29, 82, 0, 77);
        _path.Close();
        Fill(paper);
        Stroke(Fade(ink, .53f), .85f);
        _path.Rewind();
        _path.MoveTo(42, 0);
        _path.QuadTo(42 - fold * 3, 11, 42, 18 + fold);
        _path.LineTo(60, 17);
        _path.Close();
        Fill(Fade(ink, .57f));
        for (var i = 0; i < 4; i++)
        {
            Line(9, 29 + i * 10, i == 3 ? 36 : 49, 29 + i * 10, Fade(ink, .65f), .85f);
        }
    }

    /// <summary>Draws a small planetary instrument with orbit lines and a moving satellite.</summary>
    private void MidnightOrbit(float drift)
    {
        for (var i = 0; i < 20; i++)
        {
            var x = 7 + (i * 71) % 148;
            var y = 7 + (i * 37) % 87;
            Circle(x, y, i % 5 == 0 ? 1 : .53f, 0xC4CADCFF);
        }

        Glow(88, 52, 50, 0xFF8C9CFF, .32f);
        Circle(88, 52, 23, 0xFF8E9DD3);
        Circle(96, 46, 22, 0xFF394978);
        PlotOrbit(88, 52, 61, 17, -19, 0xA2A7B3E8, .83f);
        PlotOrbit(88, 52, 46, 29, 27, 0x7087A7CD, .63f);
        var satelliteX = 38 + 12 * drift;
        var satelliteY = 48 - 7 * drift;
        Glow(satelliteX, satelliteY, 7, 0xFFDBE4FF, .78f);
        Circle(satelliteX, satelliteY, 2, 0xFFDCE9FF);
        Spark(133, 16, 3.7f, 0xFFA7E0F1);
    }

    /// <summary>Paints one inclined elliptical ring with the same reusable path as the rest of the scene.</summary>
    private void PlotOrbit(float x, float y, float rx, float ry, float rotation, uint color, float weight)
    {
        using var restore = new SKAutoCanvasRestore(_canvas, true);
        _canvas.Translate(x, y);
        _canvas.RotateDegrees(rotation);
        _path.Rewind();
        _path.AddOval(new SKRect(-rx, -ry, rx, ry));
        Stroke(color, weight);
    }

    /// <summary>Holds the branch still while a maple leaf turns gently in the foreground.</summary>
    private void AutumnBranch(float drift)
    {
        Glow(128, 28, 36, 0xFFF0CB90, .42f);
        _path.Rewind();
        _path.MoveTo(24, 94);
        _path.QuadTo(91, 65, 119, 18);
        _path.QuadTo(105, 47, 150, 51);
        Stroke(0xFFCF9A77, 1.3f);
        MapleLeaf(56, 57, .81f, -28, 0xFFC1845E, 0xFFF1BE8E);
        MapleLeaf(122, 49, .85f, 41, 0xFFBA7257, 0xFFF4BD93);
        MapleLeaf(88 + drift * 3, 73, 1.12f, -14 + drift * 6, 0xFFEEA774, 0xFFFFDAA8);
        Circle(139 + drift * 2, 75, 1.2f, 0xD5F9DA9F);
        Circle(45 - drift * 4, 31, .9f, 0xD5F9DA9F);
    }

    /// <summary>Uses the asymmetrical profile and veining of a maple leaf.</summary>
    private void MapleLeaf(float x, float y, float scale, float rotation, uint fill, uint vein)
    {
        using var restore = new SKAutoCanvasRestore(_canvas, true);
        _canvas.Translate(x, y);
        _canvas.RotateDegrees(rotation);
        _canvas.Scale(scale);
        _path.Rewind();
        _path.MoveTo(0, 9);
        _path.QuadTo(-14, 9, -23, -8);
        _path.LineTo(-13, -7);
        _path.LineTo(-15, -19);
        _path.LineTo(-7, -15);
        _path.LineTo(0, -33);
        _path.LineTo(7, -15);
        _path.LineTo(16, -22);
        _path.LineTo(13, -7);
        _path.LineTo(23, -10);
        _path.QuadTo(17, 7, 0, 9);
        _path.Close();
        Fill(fill);
        Line(0, 16, 0, -22, vein, 1.05f);
        Line(0, 4, -15, -7, vein, .85f);
        Line(0, 4, 15, -9, vein, .85f);
    }
}
