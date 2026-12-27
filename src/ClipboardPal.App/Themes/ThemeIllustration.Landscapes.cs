using static System.MathF;

namespace ClipboardPal;

internal readonly partial struct ThemeIllustration
{
    /// <summary>Paints the lake at two times of day, with birds at dawn and a crescent at dusk.</summary>
    private uint LakePanorama(bool dusk, bool tile)
    {
        var (baseColor, sky, horizon, far, near, shore, light) = dusk
            ? (0xFF2A232Fu, 0xFF493A58u, 0xFFF9B48Fu, 0xFFA47085u, 0xFF704B69u, 0xFF3C3049u, 0xFFFFD6A9u)
            : (0xFFF3F4F4u, 0xFF90C4C9u, 0xFFFFEDC7u, 0xFFABBCABu, 0xFF689B95u, 0xFF22535Bu, 0xFFFFF2CAu);
        var x = _width * (tile ? .63f : .755f);
        var y = _height * (dusk ? .31f : .38f);
        var horizonY = _height * .73f;
        Gradient(0, 0, _width, _height, 0, 0, 0, horizonY, sky, horizon);
        Glow(x, y, Min(_height * .43f, 64), light, dusk ? .43f : .75f);
        if (dusk)
        {
            Stars(0xFFFFEDDF, 17, .45f);
            Crescent(x, y, 15, light);
            Spark(x + 14, y - 9, 2.4f + Sin(_time * 1.2f), 0xFFFFE6BD);
        }
        else
        {
            Circle(x, y, 20, light);
            for (var i = 0; i < 4; i++)
            {
                var span = Min(_width * .11f, 64);
                var glide = _width * .38f + Sin(_time * .43f + i * .31f) * 7;
                Swallow(glide + i * span * .28f, y - 6 - i % 3 * 5, 3.2f - i * .25f, 0x96658E87);
            }
        }

        for (var i = 0; i < 6; i++)
        {
            var center = (_width * (.28f + i * .14f) + _time * (3 + i % 3) + 60) % (_width + 120) - 60;
            var top = y + (i * 19 % 30) - (dusk ? 6 : 16);
            _path.Rewind();
            _path.MoveTo(center - 44, top + 2);
            _path.CubicTo(center - 23, top - 4, center + 1, top + 1, center + 50, top - 1);
            _path.QuadTo(center + 7, top + 7, center - 44, top + 2);
            Fill(dusk ? 0x39FFD7B1u : 0x6EFFFFF5u);
        }
        Ridge(.58f, .09f, far, dusk ? 2 : 0);
        Ridge(.67f, .09f, near, dusk ? 0 : 4);
        Lake(horizonY, x, horizon, near, shore, light);
        return baseColor;
    }

    /// <summary>Draws a tiny gliding silhouette with two joined curves.</summary>
    private void Swallow(float x, float y, float span, uint ink)
    {
        _path.Rewind();
        _path.MoveTo(x - span, y - span * .4f);
        _path.QuadTo(x - span * .15f, y - span * .45f, x, y);
        _path.QuadTo(x + span * .38f, y - span * .65f, x + span, y - span * .63f);
        Stroke(ink, Max(.64f, span * .19f));
    }

    /// <summary>Builds a dark geometric horizon with a faceted blue diamond suspended above it.</summary>
    private void DarkFacets(bool tile)
    {
        Gradient(0, 0, _width, _height, 0, 0, 0, _height, 0xFF181B20, 0xFF2C394F);
        var x = _width * (tile ? .66f : .76f);
        var pulse = .5f + .5f * Sin(_time * 1.8f);
        var y = _height * .4f + pulse * 2.8f;
        var radius = Min(_height * .17f, _width * .094f);
        Glow(x, y, radius * 2.05f, 0xFF9AB8F7, .25f + pulse * .21f);
        FacetBand(.60f, 0xFF485975, 0xFF60789A);
        FacetBand(.70f, 0xFF34435D, 0xFF526783);
        FacetBand(.83f, 0xFF243247, 0xFF3C506C);
        FacetBand(.94f, 0xFF182336, 0xFF304560);
        Diamond(x, y, radius, 0xFFC5D7FA, 0xFF374F77, 0xFF7998BF);
        Spark(x + radius * .9f, y - radius * .69f, Max(1, radius * (.15f + .1f * pulse)),
            Fade(0xFFD8F6FF, .62f + .38f * pulse));
    }

    /// <summary>Folds a wide matte plane across the horizon and lights its upper edge.</summary>
    private void FacetBand(float level, uint face, uint edge)
    {
        var y = _height * level;
        _path.Rewind();
        _path.MoveTo(0, y + _height * .17f);
        _path.LineTo(_width * .32f, y - _height * .08f);
        _path.LineTo(_width * .53f, y - _height * .22f);
        _path.LineTo(_width * .78f, y + _height * .12f);
        _path.LineTo(_width, y - _height * .27f);
        Stroke(edge, .8f);
        _path.LineTo(_width, _height);
        _path.LineTo(0, _height);
        _path.Close();
        Fill(face);
    }

    /// <summary>Fills the gem with one bright face and a fine facet cut.</summary>
    private void Diamond(float x, float y, float r, uint edge, uint shadow, uint face)
    {
        var middle = y - r * .26f;
        _path.Rewind();
        _path.MoveTo(x - r, middle);
        _path.LineTo(x - r * .55f, y - r * .72f);
        _path.LineTo(x + r * .53f, y - r * .72f);
        _path.LineTo(x + r, middle);
        _path.LineTo(x, y + r);
        _path.Close();
        Fill(shadow);
        Stroke(edge, Max(.78f, r * .053f));

        _path.Rewind();
        _path.MoveTo(x - r * .40f, middle);
        _path.LineTo(x, y - r * .72f);
        _path.LineTo(x + r * .42f, middle);
        _path.LineTo(x, y + r);
        _path.Close();
        Fill(face);
        Stroke(edge, Max(.55f, r * .039f));
        Line(x - r, middle, x + r, middle, edge, Max(.55f, r * .039f));
    }
}
