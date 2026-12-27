using static System.MathF;

namespace ClipboardPal;

internal readonly partial struct ThemeIllustration
{
    /// <summary>Fits a strand of lights between existing controls. The snow never falls over the search field.</summary>
    private void WinterLights()
    {
        var span = _width - 10;
        var depth = Min(10, span * .06f);
        var count = (int)Math.Clamp(span / 13, 7, 33);
        for (var i = 0; i < count * 2; i++)
        {
            var x = 5 + span * ((i * 43 + 17) % 101) / 101 + 4 * Sin(i + _time * .94f);
            var y = (i * 19.55f + _time * (7 + i % 9)) % (_height + 14) - 7;
            if (i % 9 == 2)
            {
                Flake(x, y, 4.5f, i + _time * .32f, 0x9CC4EAFF);
            }
            else
            {
                Circle(x, y, .65f + .27f * (i % 3), 0xA6D8F4FF);
            }
        }

        _path.Rewind();
        _path.MoveTo(5, 3);
        _path.QuadTo(_width / 2, 3 + 2 * depth, _width - 5, 3);
        Stroke(0xB7BCD3CC, 1);
        for (var i = 0; i < count; i++)
        {
            var t = (i + .5f) / count;
            var x = 5 + span * t;
            var y = 5 + 4 * depth * t * (1 - t);
            var light = .72f + .26f * Sin(2.4f * _time - i * .82f);
            Glow(x, y, 8, 0xFFFFB85D, light);
            Circle(x, y, 1 + .6f * light, Fade(0xFFFFDB91, light));
            Circle(x, y, .72f, 0xFFFFF8D8);
        }

        for (var i = 0; i < 3; i++)
        {
            var t = .19f + i * .31f;
            var x = 5 + span * t;
            var y = 3 + 4 * depth * t * (1 - t);
            var swing = 2.4f * Sin(_time * 1.48f + i * 1.97f);
            var bottom = _height - (i == 1 ? 9 : 15);
            var radius = i == 1 ? 7.3f : 5.7f;
            Line(x, y, x + swing, bottom - radius, 0xD6F1D69E, .85f);
            if (i == 1)
            {
                Glow(x + swing, bottom, 13, 0xFFFFB351, .7f);
                GoldStar(x + swing, bottom, radius, swing * .05f);
            }
            else
            {
                Ornament(x + swing, bottom, radius, i == 0 ? 0xFFC44C59u : 0xFF3686A6u);
            }
        }
        if (_width >= 150)
        {
            FirSprig(5, 1);
            FirSprig(_width - 5, -1);
        }
    }

    /// <summary>Draws two small sprigs with green shadows and ice on the outer needles.</summary>
    private void FirSprig(float x, float direction)
    {
        Line(x, 3, x + 23 * direction, 7, 0xFF88AFA1, 1);
        for (var i = 0; i < 10; i++)
        {
            var start = x + direction * i * 2;
            var y = 3 + i * .37f;
            var length = 8 - i * .42f;
            Line(start, y, start + direction * 4, y + length, i % 2 == 0 ? 0xFF418D84u : 0xFF78BBACu, 1.55f);
            Line(start, y, start + direction * length, y - 2, 0xFF9CD6CA, 1.1f);
        }
        Circle(x + direction * 6, 6, 2.2f, 0xFFEF6872);
        Circle(x + direction * 10, 8, 1.75f, 0xFFB63F57);
    }

    /// <summary>Uses the spare left end of the shortcut legend for a miniature, edge-to-edge snow bank.</summary>
    private void WinterVillage()
    {
        var floor = _height - 5;
        var house = Min(122, _width * .37f);
        var tree = Min(_width - 27, house + 45);
        var glow = .5f + .5f * Sin(_time * 1.9f);
        for (var i = 0; i < 46; i++)
        {
            var x = (i * 137 + 17) % 251 / 251f * _width;
            var y = 5 + i * 13 % 25;
            if (i % 8 == 3)
            {
                Spark(x, y, 1.5f + glow, 0xA0D4F0FF);
            }
            else
            {
                Circle(x, y, .6f + .25f * (i % 3), 0x9FD5EAF9);
            }
        }

        for (var i = 0; i < 48; i++)
        {
            var t = i / 48f;
            var x = t * _width;
            var height = (10 + i * 31 % 14 + 5 * Cos(i * .49f)) * (1 - t * .55f);
            Pine(x, floor + 1, height, Fade(0xFF386384, 1 - t * t));
        }
        _path.Rewind();
        _path.MoveTo(0, floor - 6);
        _path.CubicTo(_width * .25f, floor + 7, _width * .50f, floor - 14, _width, _height);
        _path.LineTo(0, _height);
        Fill(0xFF689CB9);
        _canvas.Save();
        _canvas.Translate(house, floor + 1);
        _canvas.Scale(.63f);
        Cabin(0, 0);
        _canvas.Restore();
        FestiveFir(tree, floor + 1, 28);
        for (var i = 0; i < 4; i++)
        {
            var x = house * (.12f + i * .17f);
            Pine(x, floor + 3, 18 + i * 11 % 15, 0xFF18505A);
            Pine(x - 1, floor, 15 + i * 11 % 15, 0xFF65A7A4);
        }
        _path.Rewind();
        _path.MoveTo(0, floor - 2);
        _path.CubicTo(house * .44f, floor + 6, tree - 5, floor - 7, _width, _height);
        _path.LineTo(0, _height);
        Fill(0xFFC7E3F2);
    }

    /// <summary>Layers snowy boughs, staggered warm lights and a star at either landscape scale.</summary>
    private void FestiveFir(float x, float floor, float height)
    {
        var top = floor - height;
        var scale = height / 70;
        for (var tier = 0; tier < 4; tier++)
        {
            var y = top + scale * (23 + tier * 15);
            var half = (9 + tier * 3.8f) * scale;
            _path.Rewind();
            _path.MoveTo(x, y - 24 * scale);
            _path.QuadTo(x + half * .37f, y - 8 * scale, x + half, y);
            _path.QuadTo(x, y + 6 * scale, x - half, y);
            _path.QuadTo(x - half * .37f, y - 8 * scale, x, y - 24 * scale);
            Fill(tier % 2 == 0 ? 0xFF176063u : 0xFF104B54u);
            _path.Rewind();
            _path.MoveTo(x - half, y);
            _path.QuadTo(x - half * .54f, y - scale, x, y + scale * 2);
            _path.QuadTo(x + half * .38f, y + scale * 3, x + half, y);
            Stroke(0xFFD8F2F9, 1.9f * scale);
        }
        for (var row = 0; row < 4; row++)
        {
            for (var i = 0; i < row + 3; i++)
            {
                var t = i / (row + 2f);
                var cx = x + (t - .5f) * (11 + row * 7) * scale;
                var cy = top + (14 + 15 * row + 4 * Sin(PI * t + row)) * scale;
                var pulse = .76f + .22f * Sin(_time * 2.75f + i * 2 + row);
                Glow(cx, cy, 5 * scale, 0xFFFFB95B, pulse);
                Circle(cx, cy, Max(.85f, 1.5f * scale), (i + row) % 4 == 2 ? 0xFFFF8085u : 0xFFFFDF94u);
            }
        }
        Glow(x, top, 14 * scale, 0xFFFFB55B, .84f);
        GoldStar(x, top, Max(3.2f, 6 * scale), 0);
    }

    /// <summary>Draws a five-point star suspended from a light or crowning a tree.</summary>
    private void GoldStar(float x, float y, float radius, float tilt)
    {
        _path.Rewind();
        for (var i = 0; i < 10; i++)
        {
            var angle = tilt - PI / 2 + i * PI / 5;
            var r = i % 2 == 0 ? radius : radius * .48f;
            var px = x + r * Cos(angle);
            var py = y + r * Sin(angle);
            if (i == 0)
            {
                _path.MoveTo(px, py);
            }
            else
            {
                _path.LineTo(px, py);
            }
        }
        _path.Close();
        Fill(0xFFFFD17B);
        Stroke(0xFFFFEABD, .85f);
    }
}
