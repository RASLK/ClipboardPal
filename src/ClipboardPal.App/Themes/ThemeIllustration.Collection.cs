using ClipboardPal.Core.Models;
using SkiaSharp;
using static System.MathF;

namespace ClipboardPal;

internal readonly partial struct ThemeIllustration
{
    /// <summary>Keeps the composition legible on a compact capture card and leaves room for preview controls.</summary>
    private uint DrawCollectionScene(ThemeKind theme, bool capture, bool tile = false)
    {
        (uint title, uint top, uint bottom) = theme switch
        {
            ThemeKind.Graphite => (0xFF232528, 0xFF25292E, 0xFF47535D),
            ThemeKind.Nordic => (0xFFE9F1F5, 0xFF98B7CA, 0xFFDCE9E8),
            ThemeKind.Aurora => (0xFF122329, 0xFF101A2D, 0xFF234B49),
            ThemeKind.Forest => (0xFF202B20, 0xFF182A22, 0xFF506042),
            ThemeKind.Paper => (0xFFF4ECDB, 0xFFFFF3DC, 0xFFD1A77C),
            ThemeKind.Midnight => (0xFF171C34, 0xFF11152E, 0xFF282C56),
            ThemeKind.Autumn => (0xFF33251F, 0xFF3B2720, 0xFFA3694E),
            _ => throw new ArgumentOutOfRangeException(nameof(theme))
        };
        Gradient(0, 0, _width, _height, 0, 0, _width * .9f, _height, top, bottom);

        using var restore = new SKAutoCanvasRestore(_canvas, true);
        var continuousHorizon = !capture && theme is (ThemeKind.Nordic or ThemeKind.Aurora);
        var width = continuousHorizon ? _width : Min(_width, _height * (capture ? 1.65f : 2.45f));
        var height = continuousHorizon ? _height : Min(_height, width * .67f);
        var left = capture || tile ? (_width - width) / 2 : _width - width;
        _canvas.Translate(left, (_height - height) / 2);
        _canvas.Scale(width / 160, height / 100);
        var drift = Sin(_time * 1.3f);

        switch (theme)
        {
            case ThemeKind.Graphite:
                GraphiteDraft(drift);
                break;
            case ThemeKind.Nordic:
                NordicFjord(drift, height * 1.6f / width);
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
        for (var i = 0; i < 7; i++)
        {
            var x = 1 + i * 20;
            Line(x, 90, x + 24, 63, 0x437D8E9D, .48f);
        }
        Line(25, 82, 138, 82, 0x618C9BA8, .65f);
        Line(25, 79, 25, 85, 0xFFB1BECA, .9f);
        Line(138, 79, 138, 85, 0xFFB1BECA, .9f);

        DraftPlate(61, 0xFF303A43, 0xFF7C8C99);
        DraftPlate(49, 0xFF434F59, 0xFF9EADB8);
        DraftPlate(37, 0xFF63717D, 0xFFD4DEE9);
        Line(30, 37, 137, 37, 0x589AAFBF, .7f);
        Line(83, 12, 83, 60, 0x988B9EAE, .7f);
        for (var i = 0; i < 4; i++)
        {
            var x = 53 + i * 5;
            Line(x, 41 + i * 2.3f, x + 19, 32 + i * 2.3f, 0x7AC7D1DB, .64f);
        }
        var marker = 82 + 12 * drift;
        Line(marker, 9, marker, 33, 0xFFE1C99F, .75f);
        Glow(marker, 35, 7, 0xFFE9D7B5, .61f);
        Circle(marker, 35, 1.65f, 0xFFE9D7B5);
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
    private void NordicFjord(float drift, float aspect)
    {
        _paint.Style = SKPaintStyle.Fill;
        _paint.Color = new SKColor(0xFFF5CE9F);
        _canvas.DrawOval(120, 26, 12 * aspect, 12, _paint);
        Line(20, 29, 48, 28, 0xA8FBFCF3, .77f);
        Line(125, 19, 154, 19, 0x9EFBFCF3, .77f);
        _path.Rewind();
        _path.MoveTo(0, 61);
        _path.LineTo(19, 34);
        _path.LineTo(34, 52);
        _path.LineTo(60, 23);
        _path.LineTo(85, 49);
        _path.LineTo(116, 35);
        _path.LineTo(143, 49);
        _path.LineTo(151, 35);
        _path.LineTo(160, 46);
        _path.LineTo(160, 74);
        _path.LineTo(0, 74);
        _path.Close();
        Fill(0xFF98B4C2);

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
        Fill(0xFF547C96);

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

        _path.Rewind();
        _path.MoveTo(43, 24);
        _path.LineTo(42, 37);
        _path.LineTo(35, 50);
        _path.LineTo(27, 55);
        _path.LineTo(15, 66);
        _path.LineTo(6, 67);
        _path.Close();
        _path.MoveTo(91, 13);
        _path.LineTo(87, 37);
        _path.LineTo(76, 57);
        _path.LineTo(63, 65);
        _path.LineTo(46, 67);
        _path.Close();
        Fill(0x687494AD);

        Gradient(0, 68, 160, 32, 0, 68, 12, 100, 0xFFBBD8E1, 0xFF6D96AB);
        for (var i = 0; i < 19; i++)
        {
            var x = (11 + 31 * i % 147) + drift * (i % 3 + 1);
            var y = 71 + i * 1.48f;
            Line(x, y, x + 4 + i % 3 * 5, y, i % 2 == 0 ? 0xA2F7FBFAu : 0x784D8499u, .74f);
        }
        _path.Rewind();
        _path.MoveTo(0, 89);
        _path.QuadTo(19, 90, 38, 100);
        _path.LineTo(0, 100);
        _path.Close();
        _path.MoveTo(160, 83);
        _path.QuadTo(150, 88, 142, 100);
        _path.LineTo(160, 100);
        Fill(0xE94A6E7B);

        var boat = 123 + drift * 1.8f;
        _path.Rewind();
        _path.MoveTo(boat, 77);
        _path.LineTo(boat, 69);
        _path.LineTo(boat + 3.6f, 77);
        Fill(0xFFFFE6B9);
        Line(boat - 2.8f, 79.4f, boat + 5.2f, 79.4f, 0xFF315565, 1.1f);
    }

    /// <summary>Folds translucent aurora ribbons without blur, shaders per strand, or particle layers.</summary>
    private void AuroraCurtains(float drift)
    {
        for (var i = 0; i < 23; i++)
        {
            Circle((i * 43 + 19) % 158, 5 + i * 29 % 62, i % 5 == 0 ? .68f : .33f, 0xA8CFDBFF);
        }
        AuroraRibbon(7, drift * 4, 0xFF96E4C0);
        AuroraRibbon(22, -drift * 5, 0xFFB8AAF1);
        AuroraRibbon(34, drift * 3, 0xFF7EDDC4);
        _path.Rewind();
        _path.MoveTo(0, 82);
        _path.CubicTo(24, 76, 56, 83, 77, 78);
        _path.QuadTo(111, 63, 160, 80);
        _path.LineTo(160, 100);
        _path.LineTo(0, 100);
        _path.Close();
        Fill(0xFF183539);
        Gradient(0, 85, 160, 15, 0, 85, 0, 100, 0xFF356563, 0xFF132D31);
        for (var i = 0; i < 8; i++)
        {
            var x = 26 + i * 29 % 110 + drift * (i % 3 + 1);
            var y = 86 + i * 1.64f;
            Line(x, y, x + 7 + i % 3 * 5, y, i % 2 == 0 ? 0x5D9CDFC9u : 0x3BB8BAF1u, .74f);
        }
    }

    /// <summary>Paints one light ribbon with a clean leading edge.</summary>
    private void AuroraRibbon(float level, float drift, uint color)
    {
        _path.Rewind();
        _path.MoveTo(0, level + 29);
        _path.CubicTo(33, level + 52, 48, level - 9 + drift, 87, level + 6);
        _path.CubicTo(117, level + 18, 139, level + 3 - drift, 160, level - 10);
        Stroke(Fade(color, .095f), 16);
        Stroke(Fade(color, .21f), 8);
        Stroke(Fade(color, .36f), 4);
        Stroke(Fade(color, .85f), 1.05f);
    }

    /// <summary>Stages layered fronds in the light between tall trunks.</summary>
    private void ForestFronds(float drift)
    {
        Glow(117, 17, 58, 0xFFD8E1A3, .71f);
        for (var i = 0; i < 6; i++)
        {
            var x = 18 + 24 * i;
            var baseX = x + (i % 3 - 1) * 9;
            var ink = i % 2 == 0 ? 0x40213829u : 0x74172821u;
            Line(x, 0, baseX, 100, ink, 3.2f + i % 3 * 1.7f);
            Line(x + 13, 12, x, 34, ink, 1.8f);
        }
        _path.Rewind();
        _path.MoveTo(86, 0);
        _path.LineTo(97, 0);
        _path.LineTo(66, 92);
        _path.LineTo(49, 100);
        _path.Close();
        _path.MoveTo(112, 0);
        _path.LineTo(121, 0);
        _path.LineTo(96, 95);
        _path.LineTo(76, 100);
        Fill(0x19D1DB9A);

        Frond(22, 105, .68f, -35, 0xFF597651, 0xFF83986C);
        Frond(46, 105, .69f, 19, 0xFF517550, 0xFF829B67);
        Frond(144, 106, .94f, 19, 0xFF536F50, 0xFF8F9D72);
        Frond(111, 103, 1.16f, 15 + drift * 2.1f, 0xFFA8C489, 0xFFC7DD9B);
        Frond(91, 108, .57f, -33, 0xFF6D8E63, 0xFF9CBA7F);
        for (var i = 0; i < 9; i++)
        {
            var x = 71 + i * 17 % 74 + drift * (i % 3 + 1);
            var color = Fade(0xFFF6DEA0, .64f + .27f * Sin(_time * 1.9f + i));
            Circle(x, 11 + i * 19 % 62, i % 4 == 0 ? 1.15f : .62f, color);
        }
    }

    /// <summary>Constructs each fern with tapered paired leaflets along its central stem.</summary>
    private void Frond(float x, float y, float scale, float angle, uint leaf, uint stem)
    {
        _canvas.Save();
        _canvas.Translate(x, y);
        _canvas.RotateDegrees(angle);
        _canvas.Scale(scale);
        _path.Rewind();
        _path.MoveTo(0, 0);
        _path.QuadTo(1, -35, -13, -75);
        Stroke(stem, 1.35f);
        for (var i = 0; i < 8; i++)
        {
            var baseY = -12 - i * 7.6f;
            var stemX = -i * i * .235f;
            var reach = 20 + i * 1.25f - i * i * .43f;
            _path.Rewind();
            _path.MoveTo(stemX, baseY);
            _path.QuadTo(stemX - reach * .68f, baseY + 1, stemX - reach, baseY - 10);
            _path.QuadTo(stemX - reach * .35f, baseY - 10, stemX, baseY - 1);
            _path.QuadTo(stemX + reach * .63f, baseY - 13, stemX + reach, baseY - 15);
            _path.QuadTo(stemX + reach * .77f, baseY - 5, stemX, baseY);
            _path.Close();
            Fill(leaf);
        }
        _canvas.Restore();
    }

    /// <summary>Layers ruled vellum and a small wax seal with a gently lifting fold.</summary>
    private void PaperLeaves(float drift)
    {
        _path.Rewind();
        _path.AddOval(new SKRect(20, 72, 152, 100));
        Fill(0x235C351C);
        _path.Rewind();
        _path.MoveTo(14, 40);
        _path.LineTo(91, 23);
        _path.LineTo(103, 79);
        _path.LineTo(25, 94);
        _path.Close();
        Fill(0xFFE5C59C);
        Stroke(0xCBBC9976, .75f);
        _path.Rewind();
        _path.MoveTo(14, 40);
        _path.LineTo(60, 63);
        _path.LineTo(91, 23);
        _path.Close();
        Fill(0xFFEED4AF);
        Stroke(0xA6BA946C, .66f);

        PaperSheet(53, 12, 7, 0xFFD1AA87, 0xFFA88061, 0);
        PaperSheet(54, 8, 6, 0xFFFFF4DA, 0xFFAB876A, drift);
        Circle(109, 79, 10.1f, 0xFF8A4536);
        Circle(109, 78, 8.6f, 0xFFA7604A);
        Circle(108, 77, 6.5f, 0xFFAE6C52);
        Line(105, 78, 108, 81, 0xFFE7B993, 1);
        Line(108, 81, 113, 74, 0xFFE7B993, 1);

        Line(128, 79, 150, 42, 0x3D754C33, 3.5f);
        Line(129, 73, 151, 34, 0xFF704D37, 3.2f);
        Line(130, 72, 150, 36, 0xC5986A4D, 1.1f);
        Line(128, 75, 125, 80, 0xFF413128, 1.4f);
        Line(143, 49, 146, 44, 0xFFE3AE74, 2.3f);
    }

    /// <summary>Draws the sheet and its folded corner without storing layered images.</summary>
    private void PaperSheet(float x, float y, float rotation, uint paper, uint ink, float fold)
    {
        _canvas.Save();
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
        Line(8, 14, 24, 14, Fade(ink, .83f), 1.1f);
        Line(8, 21, 33, 21, Fade(ink, .56f), .85f);
        for (var i = 0; i < 7; i++)
        {
            Line(8, 30 + i * 5.3f, 46 - i % 3 * 3, 30 + i * 5.3f, Fade(ink, .60f), .76f);
        }
        _path.Rewind();
        _path.MoveTo(8, 71);
        _path.CubicTo(18, 60, 10, 78, 23, 68);
        _path.LineTo(27, 70);
        Stroke(Fade(ink, .72f), .77f);
        _canvas.Restore();
    }

    /// <summary>Draws a small planetary instrument with orbit lines and a moving satellite.</summary>
    private void MidnightOrbit(float drift)
    {
        for (var i = 0; i < 34; i++)
        {
            var x = 2 + i * 71 % 156;
            var y = 5 + i * 37 % 91;
            var opacity = .52f + .27f * Sin(i + _time * 1.26f);
            Circle(x, y, i % 7 == 0 ? 1 : .45f, Fade(0xFFCADCFF, opacity));
        }

        Glow(85, 49, 54, 0xFF8C9CFF, .51f);
        PlotOrbit(85, 49, 61, 18, -20, 0x738B9DCF, .62f);
        PlotOrbit(85, 49, 51, 14, -20, 0x978A9DD0, 3.1f);
        PaintPlanet();
        PlotOrbit(85, 49, 51, 14, -20, 0xA390A2D8, 3.1f, foreground: true);
        PlotOrbit(85, 49, 58, 16, -20, 0x9E9BAEE4, .76f, foreground: true);
        var satelliteX = 127 + 9 * drift;
        var satelliteY = 28 - 3 * drift;
        Glow(satelliteX, satelliteY, 7, 0xFFDBE4FF, .78f);
        Circle(satelliteX, satelliteY, 2.5f, 0xFFDFBDC5);
        Spark(147, 23, 3.3f, 0xFFA7E0F1);
    }

    /// <summary>Clips curved planetary bands to the lit sphere.</summary>
    private void PaintPlanet()
    {
        using var restore = new SKAutoCanvasRestore(_canvas, true);
        _path.Rewind();
        _path.AddCircle(85, 49, 25);
        _canvas.ClipPath(_path, antialias: true);
        Gradient(60, 24, 50, 50, 68, 28, 102, 71, 0xFFD2DCFF, 0xFF3A4B7E);
        for (var i = 0; i < 6; i++)
        {
            var y = 33 + i * 6.4f;
            _path.Rewind();
            _path.MoveTo(55, y + 6);
            _path.CubicTo(70, y + 11, 94, y + 7, 114, y - 10);
            Stroke(i % 2 == 0 ? 0x68C0CFFFu : 0x712E416Eu, 1.4f + i % 3 * .8f);
        }
    }

    /// <summary>Paints one inclined elliptical ring with the same reusable path as the rest of the scene.</summary>
    private void PlotOrbit(float x, float y, float rx, float ry, float rotation, uint color, float weight,
        bool foreground = false)
    {
        _canvas.Save();
        _canvas.Translate(x, y);
        _canvas.RotateDegrees(rotation);
        _path.Rewind();
        var oval = new SKRect(-rx, -ry, rx, ry);
        if (foreground)
        {
            _path.AddArc(oval, 0, 180);
        }
        else
        {
            _path.AddOval(oval);
        }
        Stroke(color, weight);
        _canvas.Restore();
    }

    /// <summary>Holds the branch still while a maple leaf turns gently in the foreground.</summary>
    private void AutumnBranch(float drift)
    {
        Glow(115, 35, 63, 0xFFFFC782, .61f);
        _path.Rewind();
        _path.MoveTo(16, 98);
        _path.CubicTo(62, 82, 98, 64, 124, 26);
        _path.QuadTo(137, 16, 157, 8);
        _path.MoveTo(78, 72);
        _path.QuadTo(106, 55, 144, 57);
        Stroke(0xD6CF9A77, 1.1f);
        MapleLeaf(112, 23, .40f, 35, 0xA6DB9F62, 0xAAFFD3A4);
        MapleLeaf(147, 31, .56f, 51, 0xA1BC654D, 0x9CEAAD87);
        MapleLeaf(52, 70, .56f, -52, 0xB4C1845E, 0xCCF1BE8E);
        MapleLeaf(121, 61, .78f, 45, 0xFFBA7257, 0xFFF4BD93);
        MapleLeaf(91 + drift * 3, 67, 1.13f, -19 + drift * 7, 0xFFF4AE70, 0xFFFFE6B1);
        MapleLeaf(31 + drift * 6, 43 + drift * 4, .34f, -44 + drift * 15, 0xD8CF8E68, 0xD8F7CF9D);
        MapleLeaf(150 - drift * 2, 85 + drift * 6, .35f, 47 + drift * 12, 0xD6D38E59, 0xC8FBD69E);
        for (var i = 0; i < 12; i++)
        {
            var x = 26 + i * 17 % 126 + drift * (i % 3 + 2);
            Circle(x, 9 + i * 19 % 84, i % 5 == 0 ? 1.05f : .45f, Fade(0xFFF9DA9F, .36f + .10f * drift));
        }
    }

    /// <summary>Uses the asymmetrical profile and veining of a maple leaf.</summary>
    private void MapleLeaf(float x, float y, float scale, float rotation, uint fill, uint vein)
    {
        _canvas.Save();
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
        _canvas.Restore();
    }
}
