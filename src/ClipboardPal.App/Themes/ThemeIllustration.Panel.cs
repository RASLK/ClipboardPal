using ClipboardPal.Core.Models;
using static System.MathF;

namespace ClipboardPal;

internal readonly partial struct ThemeIllustration
{
    /// <summary>Fits the theme's open silhouettes inside the free header or shortcut strip.</summary>
    private void DrawPanelArtwork(ThemeKind theme, bool header)
    {
        _canvas.Save();
        var scale = Min(_height / 40, 1);
        _canvas.Translate(0, (_height - 40 * scale) / 2);
        _canvas.Scale(scale);
        var width = _width / scale;
        var drift = Sin(_time * 1.65f);
        switch (theme)
        {
            case ThemeKind.Light:
                PanelLake(width, header, drift, dusk: false);
                break;
            case ThemeKind.Dusk:
                PanelLake(width, header, drift, dusk: true);
                break;
            case ThemeKind.Graphite:
                PanelGraphite(width, header, drift);
                break;
            case ThemeKind.Nordic:
                PanelNordic(width, header, drift);
                break;
            case ThemeKind.Aurora:
                PanelAurora(width, header, drift);
                break;
            case ThemeKind.Forest:
                PanelForest(width, header, drift);
                break;
            case ThemeKind.Paper:
                PanelPaper(width, header, drift);
                break;
            case ThemeKind.Midnight:
                PanelMidnight(width, header, drift);
                break;
            case ThemeKind.Autumn:
                PanelAutumn(width, header, drift);
                break;
            default:
                PanelDark(width, header, drift);
                break;
        }
        _canvas.Restore();
    }

    /// <summary>Pairs a low sun or crescent with birds, stars and thin reflections.</summary>
    private void PanelLake(float width, bool header, float drift, bool dusk)
    {
        var x = width * .71f;
        var ink = dusk ? 0xFFEAB99Du : 0xFF387E74u;
        var sun = dusk ? 0xFFF9CAACu : 0xFFC78947u;
        var y = header ? 17 : 14;
        var glimmer = Fade(sun, .66f + drift * .15f);
        if (dusk)
        {
            Crescent(x, y, header ? 7 : 9, glimmer);
            Spark(x + 10, y - 5, 2.4f + drift * .7f, Fade(ink, .72f));
            Circle(width * .36f, 10, .95f, Fade(ink, .48f));
        }
        else
        {
            Glow(x, y, 13, sun, .52f);
            Circle(x, y, header ? 5.3f : 7, glimmer);
            Swallow(width * .37f + drift * 5, 14, 4, Fade(ink, .75f));
            Swallow(width * .49f + drift * 5, 10, 3.2f, Fade(ink, .65f));
        }
        _path.Rewind();
        _path.MoveTo(width * .11f, 29);
        _path.QuadTo(width * .49f, 25, x, 28);
        _path.QuadTo(width * .86f, 30, width * .96f, 26);
        Stroke(Fade(ink, .23f), .85f);
        if (!header)
        {
            for (var i = 0; i < 5; i++)
            {
                var middle = x + (i % 3 - 1) * (4 + i * 2) + drift * (i % 2 + 1);
                var reach = 3 + i * 2;
                Line(middle - reach, 26 + i * 2, middle + reach, 26 + i * 2, Fade(sun, .58f - i * .06f), .9f);
            }
        }
    }

    /// <summary>Frames the small cut diamond in understated angular contours.</summary>
    private void PanelDark(float width, bool header, float drift)
    {
        var x = width * .72f;
        for (var i = 0; i < (header ? 2 : 3); i++)
        {
            var y = 16 + i * 5;
            _path.Rewind();
            _path.MoveTo(width * .11f, y + 9);
            _path.LineTo(width * .44f, y);
            _path.LineTo(width * .59f, y - 6);
            _path.LineTo(width * .84f, y + 7);
            _path.LineTo(width * .96f, y + 2);
            Stroke(Fade(0xFFA4BEFC, .30f - i * .07f), .9f);
        }
        Diamond(x, 17 + drift * 1.15f, header ? 7 : 9, 0xB0A4BEFC, 0x8B293D60, 0x922F587D);
        Spark(x + 10, 10, 2 + drift * .7f, 0xAAC9F4FF);
    }

    /// <summary>Suspends a moving measurement marker over the graphite drafting plates.</summary>
    private void PanelGraphite(float width, bool header, float drift)
    {
        var x = width * .70f;
        Line(width * .12f, 27, width * .95f, 27, 0x387D8E9D, .75f);
        for (var i = 1; i <= 8; i++)
        {
            var tick = width * (.12f + i * .097f);
            Line(tick, i % 4 == 0 ? 23 : 25, tick, 30, 0x537D8E9D, .75f);
        }
        var scale = header ? .40f : .45f;
        _canvas.Save();
        _canvas.Translate(x - 83 * scale, -2);
        _canvas.Scale(scale, .43f);
        DraftPlate(58, 0xC6303A43, 0x777C8C99);
        DraftPlate(45, 0xEC434F59, 0xA6ACB9C4);
        var marker = 91 + drift * 14;
        Line(marker, 13, marker, 41, 0xCFE1C99F, 1.8f);
        Circle(marker, 43, 2.3f, 0xDCE9D7B5);
        _canvas.Restore();
    }

    /// <summary>Sets a cold mountain skyline over sparse blue water marks.</summary>
    private void PanelNordic(float width, bool header, float drift)
    {
        var x = width * .66f;
        Circle(x + 13, 12, 4.2f, Fade(0xFFB36F43, .52f + .12f * drift));
        _path.Rewind();
        _path.MoveTo(width * .13f, 31);
        _path.LineTo(x - 30, 27);
        _path.LineTo(x - 15, 15);
        _path.LineTo(x - 7, 22);
        _path.LineTo(x + 3, 10);
        _path.LineTo(x + 25, 29);
        _path.LineTo(width * .95f, 30);
        Stroke(0xA0245E7E, 1.05f);
        _path.QuadTo(x, 27, width * .13f, 31);
        Fill(0x3E56839C);
        Line(x - 5, 20, x + 3, 11, 0xAAFBFFFF, 1.1f);
        Line(x + 3, 11, x + 11, 18, 0xAAFBFFFF, 1.1f);
        for (var i = 0; i < (header ? 3 : 6); i++)
        {
            var start = width * (.21f + .12f * i) + drift * (i % 3 + 1);
            var y = 32 + i % 2 * 3;
            Line(start, y, start + 8 + i % 3 * 3, y, 0x6B407A91, .85f);
        }
    }

    /// <summary>Glides two thin curtains across the panel without filling its background.</summary>
    private void PanelAurora(float width, bool header, float drift)
    {
        for (var i = 0; i < (header ? 2 : 3); i++)
        {
            var y = 10 + i * 7;
            var wave = i % 2 == 0 ? drift * 4 : -drift * 3;
            var color = i % 2 == 0 ? 0xFF8EE6C0u : 0xFFBBA7F1u;
            _path.Rewind();
            _path.MoveTo(width * .12f, y + 11);
            _path.CubicTo(width * .34f, y + 17, width * .53f, y - 7 + wave, width * .68f, y + 2);
            _path.QuadTo(width * .84f, y + 10 - wave, width * .94f, y - 3);
            Stroke(Fade(color, .12f), 5);
            Stroke(Fade(color, .46f), .95f);
        }
        Circle(width * .82f, 8, 1, Fade(0xFFD4DDFB, .58f + .20f * drift));
    }

    /// <summary>Lets a nearby fern and a few specks of light move independently of the dark grove.</summary>
    private void PanelForest(float width, bool header, float drift)
    {
        var x = width * .72f;
        Frond(x + 10, 38, .36f, 34, 0x926D9268, 0xA5A8BC86);
        Frond(x - 7, 38, .45f, -24 + drift * 6, 0xAF9ABC80, 0xB8BDD992);
        if (!header)
        {
            Frond(width * .39f, 39, .33f, 37, 0x815E8359, 0xA19AAE76);
        }
        for (var i = 0; i < 5; i++)
        {
            var light = Fade(0xFFEDC683, .52f + .27f * Sin(_time * 1.8f + i));
            Circle(x - 30 + i * 11 + drift * 2, 8 + i * 13 % 22, i % 2 == 0 ? 1.3f : .8f, light);
        }
    }

    /// <summary>Shows ruled stationery with a small moving turned edge and a wax seal.</summary>
    private void PanelPaper(float width, bool header, float drift)
    {
        var x = width * .68f;
        var scale = header ? .34f : .43f;
        _canvas.Save();
        _canvas.Translate(x - 29 * scale, header ? 5 : 2);
        _canvas.Scale(scale);
        PaperSheet(-19, 17, -14, 0x9DE6CBA9, 0xFF8D6043, 0);
        PaperSheet(0, 0, 5 + drift * 3, 0xFFFFF8E8, 0xFFA37755, drift);
        Circle(59, 69, header ? 8 : 10, 0xC7954A38);
        Line(55, 69, 58, 72, 0xE7FFDEB6, 2.4f);
        Line(58, 72, 63, 66, 0xE7FFDEB6, 2.4f);
        if (!header)
        {
            Line(75, 67, 94, 29, 0xA67C563D, 3.8f);
            Line(74, 69, 71, 74, 0xB0634130, 2.05f);
        }
        _canvas.Restore();
    }

    /// <summary>Places a ringed planet and a gliding moon in the available sky.</summary>
    private void PanelMidnight(float width, bool header, float drift)
    {
        var x = width * .72f;
        var radius = header ? 7.5f : 9.5f;
        PlotOrbit(x, 21, radius * 2.35f, radius * .59f, -17, 0x77A7B3E8, .83f);
        Circle(x, 20, radius, 0xC97687C2);
        Circle(x + radius * .21f, 18, radius * .75f, 0xB1495887);
        Line(x - radius, 22, x + radius * .76f, 18, 0x75A2B6ED, .9f);
        Circle(x + drift * 10 + 16, 16 - drift * 3, 1.9f, 0xCEDCE9FF);
        Spark(width * .39f, 16, 1.9f + .6f * drift, 0xAAA7E0F1);
        Circle(width * .24f, 24, .72f, 0x96BCC7FF);
    }

    /// <summary>Lets amber leaves drift past the branch while keeping the silhouette anchored.</summary>
    private void PanelAutumn(float width, bool header, float drift)
    {
        var x = width * .71f;
        _path.Rewind();
        _path.MoveTo(width * .19f, 36);
        _path.QuadTo(x - 20, 33, x + 14, 13);
        _path.QuadTo(x + 26, 11, width * .96f, 17);
        Stroke(0xA6CF9A77, .98f);
        MapleLeaf(x + 17, 23, .29f, 62, 0xABBA7257, 0xADF4BD93);
        MapleLeaf(x - 5 + drift * 3, 24, .46f, -16 + drift * 11, 0xDCEDA774, 0xB8FFDAA8);
        if (!header)
        {
            MapleLeaf(width * .33f + drift * 5, 24 + drift * 3, .25f, -45 + drift * 15, 0xAFC1845E, 0xB0F1BE8E);
        }
    }
}
