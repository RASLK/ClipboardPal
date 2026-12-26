using ClipboardPal.Core.Models;
using SkiaSharp;
using static System.MathF;

namespace ClipboardPal;

/// <summary>Draws the settings panorama and compact ornaments in logical coordinates, independent of display DPI.</summary>
internal readonly partial struct ThemeIllustration
{
    private readonly SKCanvas _canvas;
    private readonly SKPaint _paint;
    private readonly SKPath _path;
    private readonly float _width;
    private readonly float _height;
    private readonly float _time;

    /// <summary>Shares a single reusable path and paint across the primitives of one frame.</summary>
    private ThemeIllustration(SKCanvas canvas, SKPaint paint, SKPath path, float width, float height, float time)
    {
        _canvas = canvas;
        _paint = paint;
        _path = path;
        _width = width;
        _height = height;
        _time = time;
    }

    /// <summary>Render at the compositor's current scale without caching bitmaps or creating a particle tree.</summary>
    internal static void Draw(SKCanvas canvas, float width, float height, ThemeKind theme, ScenePlacement placement,
        float seconds, ThemeKind? outgoing = null, float progress = 1)
    {
        using var paint = new SKPaint { IsAntialias = true, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
        using var path = new SKPath();
        using var restore = new SKAutoCanvasRestore(canvas, true);
        canvas.ClipRect(new SKRect(0, 0, width, height));
        var art = new ThemeIllustration(canvas, paint, path, width, height, seconds);
        if (placement == ScenePlacement.Preview)
        {
            // Crossfade the scenery only. Switch the opaque title area and its text together for contrast.
            var baseColor = art.Panorama(theme);
            if (outgoing is { } previous && progress < 1)
            {
                var weight = 1 - progress;
                using var blend = new SKPaint { Color = SKColors.White.WithAlpha((byte)(255 * weight * weight)) };
                canvas.SaveLayer(new SKRect(0, 0, width, height), blend);
                art.Panorama(previous);
                canvas.Restore();
            }
            art.Gradient(0, 0, width, height, Max(151, width * .20f), 0, Max(221, width * .56f), 0,
                baseColor, baseColor & 0x00FFFFFF);
        }
        else if (placement == ScenePlacement.Capture)
        {
            art.CapturePostcard(theme);
        }
        else
        {
            art.Emblem(theme);
        }
    }

    /// <summary>A crop-sized view of the theme. The moving lights settle as soon as the user starts selecting.</summary>
    private void CapturePostcard(ThemeKind theme)
    {
        if (ThemeCollectionArt.HasArtwork(theme))
        {
            DrawCollectionScene(theme, capture: true);
            return;
        }

        var winter = theme == ThemeKind.NewYear;
        var (sky, horizon, branches, light) = theme switch
        {
            ThemeKind.NewYear => (0xFF16314Cu, 0xFFA8C9E2u, 0xFF112D41u, 0xFFFFD18Du),
            ThemeKind.Light => (0xFF99CBCD, 0xFFFFE6B9u, 0xFF165955u, 0xFFFFF4D6u),
            ThemeKind.Dusk => (0xFF543F65u, 0xFFF9B48Fu, 0xFF3D2D49u, 0xFFFFDEBAu),
            _ => (0xFF1E2249u, 0xFF95AEDBu, 0xFF1B2340u, 0xFFC9F4FFu)
        };
        Gradient(0, 0, _width, _height, 0, 0, 0, _height, sky, horizon);
        var phase = Sin(_time * 1.91f);
        var disk = winter ? 0xFFE9F7FFu : light;
        Glow(30, 21, 20 + 4 * phase, disk, .45f);
        if (theme == ThemeKind.Dusk)
        {
            Crescent(30, 21, 11, disk);
        }
        else
        {
            Circle(30, 21, 8, disk);
        }
        Ridge(.56f, .13f, Fade(branches, .35f), 1);
        Ridge(.66f, .07f, Fade(branches, .5f), 4);
        if (winter)
        {
            Cabin(56, 59);
            _path.Rewind();
            _path.MoveTo(0, 62);
            _path.QuadTo(40, 48, _width, 60);
            _path.LineTo(_width, _height);
            _path.LineTo(0, _height);
            Fill(0xFFD8EBF5);
        }
        else
        {
            Lake(50, 30, horizon, sky, branches, light);
        }
        Pine(9, 75, 43, branches);
        Pine(101, 75, 66, branches);
        Pine(84, 76, 43, branches);
        for (var i = 0; i < 17; i++)
        {
            var x = (i * 43 + 4) % 107;
            var y = (i * 19 + 6 + 14 * phase) % 67;
            if (winter)
            {
                Circle(x, y, i % 2 + .55f, 0xBCE7F7FF);
            }
            else if (i % 3 == 0)
            {
                Spark(x, y, 1 + phase, light);
            }
        }
        if (winter)
        {
            Flake(67, 15 + phase * 7, 8, phase * .5f, 0xFFEBF9FF);
            for (var i = 0; i < 5; i++)
            {
                var x = 100 + Sin(i * 2.4f) * (2 + i);
                var y = 24 + i * 8;
                Glow(x, y, 7, light, .65f + .3f * Sin(phase * 5 + i));
                Circle(x, y, 1.65f, light);
            }
        }
    }

    /// <summary>One small mark in the title and panel leaves the full landscape to the appearance page.</summary>
    private void Emblem(ThemeKind theme)
    {
        if (ThemeCollectionArt.HasArtwork(theme))
        {
            DrawCollectionEmblem(theme);
            return;
        }

        var x = _width / 2;
        var y = _height / 2;
        var radius = Min(x, y) * .78f;
        var phase = Sin(_time * 1.9f);
        if (theme == ThemeKind.NewYear)
        {
            Flake(x, y, radius, -PI / 2 + phase * .16f, 0xFFABD9EF);
        }
        else if (theme == ThemeKind.Light)
        {
            Circle(x, y, radius * .5f, 0xFF126A62);
            for (var i = 0; i < 8; i++)
            {
                var a = i * PI / 4 + phase * .18f;
                Line(x + Cos(a) * radius * .76f, y + Sin(a) * radius * .76f,
                    x + Cos(a) * radius, y + Sin(a) * radius, 0xFF126A62, 1.65f);
            }
        }
        else if (theme == ThemeKind.Dusk)
        {
            Crescent(x - 1, y + 1, radius * .86f, 0xFFE4BAAB);
            Spark(x + .47f * radius, y - .46f * radius, radius * (.26f + .12f * phase), 0xFFFFE6D8);
        }
        else
        {
            _path.MoveTo(x - radius, y - radius * .25f);
            _path.LineTo(x - radius * .52f, y - radius * .82f);
            _path.LineTo(x + radius * .52f, y - radius * .82f);
            _path.LineTo(x + radius, y - radius * .25f);
            _path.LineTo(x, y + radius * .92f);
            _path.Close();
            Stroke(0xFFA4BEFC, 1.6f);
            Line(x - radius, y - radius * .25f, x + radius, y - radius * .25f, 0xFFA4BEFC, 1.4f);
            var tilt = (.38f + phase * .12f) * radius;
            Line(x - tilt, y - radius * .25f, x, y + .88f * radius, 0xFFA4BEFC, 1.25f);
            Line(x + tilt, y - radius * .25f, x, y + .88f * radius, 0xFFA4BEFC, 1.25f);
        }
    }

    /// <summary>Keep the sky continuous on compact displays and reserve an opaque margin for translated controls.</summary>
    private uint Panorama(ThemeKind theme)
    {
        if (ThemeCollectionArt.HasArtwork(theme))
        {
            return DrawCollectionScene(theme, capture: false);
        }

        var (baseColor, sky, horizon, far, near, shore) = theme switch
        {
            ThemeKind.NewYear => (0xFF192F43u, 0xFF1E3856u, 0xFF91B7D1u, 0xFF6386A3u, 0xFF3B5D79u, 0xFF193750u),
            ThemeKind.Dusk => (0xFF392C3Du, 0xFF564665u, 0xFFF9B48Fu, 0xFFAE737Cu, 0xFF764E66u, 0xFF3C3049u),
            ThemeKind.Light => (0xFFE5EEE9u, 0xFF94C5C6u, 0xFFFFEBC4u, 0xFF95B8AEu, 0xFF5C918Cu, 0xFF22535Bu),
            _ => (0xFF212734u, 0xFF19203Du, 0xFF758BC5u, 0xFF515F91u, 0xFF313D65u, 0xFF1B243Du)
        };
        var winter = theme == ThemeKind.NewYear;
        var light = theme == ThemeKind.Light;
        var dusk = theme == ThemeKind.Dusk;
        var horizonY = _height * .73f;
        var sunX = _width * (winter ? .67f : .755f);
        var sunY = _height * (winter ? .325f : dusk ? .31f : .38f);
        Gradient(0, 0, _width, _height, 0, 0, 0, horizonY, sky, horizon);
        if (!light)
        {
            Stars(dusk ? 0xFFFFE6DF : 0xFFE3EFF9, 29, .55f);
        }
        var disk = light || dusk ? 0xFFFFE6B7u : 0xFFE5F3FAu;
        Glow(sunX, sunY, light ? 58 : 40, disk, light ? .64f : .27f);
        if (dusk)
        {
            Crescent(sunX, sunY, 15, disk);
            Spark(sunX + 10, sunY - 8, 2.7f + Sin(_time * 1.2f), disk);
        }
        else
        {
            Circle(sunX, sunY, light ? 19 : winter ? 11 : 13, disk);
        }
        if (theme == ThemeKind.Dark)
        {
            Meteor(0, 8);
        }
        if (light || dusk)
        {
            for (var i = 0; i < 6; i++)
            {
                var center = (_width * (.28f + i * .14f) + _time * (3 + i % 3) + 60) % (_width + 120) - 60;
                var top = 15 + i * 19 % 51;
                _path.Rewind();
                _path.AddOval(new SKRect(center - 42, top, center + 40, top + 3));
                _path.AddOval(new SKRect(center - 16, top - 3, center + 16, top + 2));
                Fill(light ? 0x65FFFFF5u : 0x28FFD7B1u);
            }
        }
        Ridge(.52f, .16f, far, 0);
        Ridge(.61f, .12f, near, 2);
        Ridge(.72f, .09f, shore, 4);
        if (winter)
        {
            WinterValley();
            Snow();
            Garland();
        }
        else
        {
            Lake(horizonY, sunX, horizon, near, shore, disk);
        }

        return baseColor;
    }

    /// <summary>Reflect the sky in moving bands across the lake between two forested shores.</summary>
    private void Lake(float y, float sunX, uint sky, uint ridge, uint trees, uint glint)
    {
        Gradient(0, y, _width, _height - y, 0, y, 0, _height, sky, ridge);
        for (var i = 0; i < 23; i++)
        {
            var wave = i * .93f + _time * .94f;
            var center = sunX + (i % 3 - 1) * (i + 2) * 1.12f + Sin(wave) * 5;
            var half = 4 + i % 5 * 2 + Cos(wave) * 3;
            var row = y + 2 + i * 1.5f;
            Line(center - half, row, center + half, row, Fade(glint, .36f + .24f * Cos(wave)), 1.1f);
        }
        for (var side = 0; side < 2; side++)
        {
            var edge = side == 0 ? _width * .19f : _width;
            var length = (side == 0 ? .44f : -.16f) * _width;
            var bottom = side == 0 ? .83f : .93f;
            _path.Rewind();
            _path.MoveTo(edge, _height);
            _path.LineTo(edge, y - 10);
            _path.QuadTo(edge + length * .5f, y + 2, edge + length, _height * bottom);
            _path.LineTo(edge, _height + 5);
            Fill(trees);
            for (var i = 0; i < 21; i++)
            {
                var t = i / 21f;
                Pine(edge + t * length, (y - 8) * (1 - t) + _height * bottom * t + 2,
                    (1 - t) * (10 + i * 17 % 28) + 4, trees);
            }
        }
    }

    /// <summary>Paint a prepared gradient into a local rectangle without retaining the native shader.</summary>
    private void Gradient(float x, float y, float width, float height, float startX, float startY,
        float endX, float endY, uint from, uint to)
    {
        using var shader = SKShader.CreateLinearGradient(new SKPoint(startX, startY), new SKPoint(endX, endY),
            [new SKColor(from), new SKColor(to)], SKShaderTileMode.Clamp);
        _paint.Style = SKPaintStyle.Fill;
        _paint.Color = SKColors.White;
        _paint.Shader = shader;
        _canvas.DrawRect(x, y, width, height, _paint);
        _paint.Shader = null;
    }

    /// <summary>Keep ridges still as the sky changes. Each layer has its own skyline and foothills.</summary>
    private void Ridge(float baseline, float height, uint color, int depth)
    {
        _path.Rewind();
        _path.MoveTo(0, _height);
        for (var i = 0; i <= 86; i++)
        {
            var t = i / 86f;
            var ridge = Sin(t * 19 + depth) * .54f + Cos(t * 35 + depth * 2) * .21f + Sin(i * 1.75f) * .09f;
            _path.LineTo(_width * t, _height * (baseline + height * ridge));
        }
        _path.LineTo(_width, _height);
        _path.Close();
        Fill(color);
    }

    /// <summary>Cut an irregular silhouette from a single closed path with alternating branch lengths.</summary>
    private void Pine(float x, float y, float height, uint color)
    {
        _path.Rewind();
        var top = y - height;
        _path.MoveTo(x, top);
        for (var i = 1; i <= 8; i++)
        {
            var reach = height * (.025f + i * .023f);
            var row = top + height * (.09f + i * .11f);
            _path.LineTo(x + reach * (i % 3 == 0 ? 1.13f : 1), row);
            _path.LineTo(x + reach * .48f, row - height * .028f);
        }
        _path.LineTo(x, y);
        for (var i = 8; i > 0; i--)
        {
            var reach = height * (.025f + i * .024f);
            var row = top + height * (.09f + i * .11f);
            _path.LineTo(x - reach * .48f, row - height * .035f);
            _path.LineTo(x - reach * (i % 3 == 1 ? 1.1f : .89f), row);
        }
        _path.Close();
        Fill(color);
    }

    /// <summary>Layer evergreens, snow banks and a lit cabin at the point where the hills meet.</summary>
    private void WinterValley()
    {
        var floor = _height - 29;
        for (var i = 0; i < 56; i++)
        {
            var x = _width - i * _width / 78;
            var h = 10 + i * 19 % 23 + 6 * Cos(i * .49f);
            Pine(x, floor + 1, h, 0xFF274861);
        }
        _path.Rewind();
        _path.MoveTo(0, floor - 3);
        _path.CubicTo(_width * .53f, floor - 22, _width * .76f, floor + 12, _width, floor - 17);
        _path.LineTo(_width, _height);
        _path.LineTo(0, _height);
        Fill(0xFFA8C5D8);
        var house = _width * .75f;
        for (var i = 0; i < 16; i++)
        {
            var x = _width * (.39f + .04f * i);
            if (Abs(x - house) > 42)
            {
                Pine(x, floor + 6, 14 + i * 31 % 37, 0xFF17344B);
            }
        }
        Cabin(house, floor + 4);
        _path.Rewind();
        _path.MoveTo(0, floor);
        _path.CubicTo(_width * .4f, floor - 12, house - 72, floor + 18, _width, floor - 6);
        _path.LineTo(_width, _height);
        _path.LineTo(0, _height);
        Fill(0xFFDEEAF0);
        _path.Rewind();
        _path.MoveTo(0, floor + 8);
        _path.QuadTo(_width * .54f, floor - 4, _width, _height + 8);
        _path.LineTo(0, _height);
        Fill(0xFFBCD4E4);
        for (var i = 0; i < 7; i++)
        {
            var x = i < 4 ? _width * (.40f + .038f * i) : _width - (i - 4) * 21 - 5;
            Pine(x, _height + 5, 33 + i * 13 % 34, 0xFF10283A);
        }
    }

    /// <summary>The amber windows and lights share one warm tone against the cool snow.</summary>
    private void Cabin(float x, float y)
    {
        _path.Rewind();
        _path.MoveTo(x - 23, y);
        _path.LineTo(x - 23, y - 16);
        _path.LineTo(x - 10, y - 32);
        _path.LineTo(x + 13, y - 32);
        _path.LineTo(x + 24, y - 15);
        _path.LineTo(x + 24, y);
        Fill(0xFF24374A);
        Line(x + 7, y - 37, x + 7, y - 28, 0xFF273543, 4);
        _path.Rewind();
        _path.MoveTo(x - 10, y - 32);
        _path.LineTo(x + 15, y - 32);
        _path.LineTo(x + 29, y - 14);
        _path.LineTo(x + 3, y - 14);
        Fill(0xFFBFD9E9);
        Line(x - 26, y - 14, x - 10, y - 32, 0xFFF2F7FC, 3.2f);
        Line(x - 10, y - 32, x + 4, y - 14, 0xFFF2F7FC, 3.2f);
        Line(x - 10, y - 32, x + 15, y - 32, 0xFFF2F7FC, 2.8f);
        for (var i = 0; i < 3; i++)
        {
            var cx = x + (i == 0 ? -10 : i == 1 ? 8 : 18);
            var cy = y - (i == 0 ? 14 : 8);
            Glow(cx, cy, 10, 0xFFFFB767, .64f + .08f * Sin(_time * 2));
            Line(cx - 1.6f, cy - 2, cx - 1.6f, cy + 2, 0xFFFFCF8A, 2.2f);
            Line(cx + 1.6f, cy - 2, cx + 1.6f, cy + 2, 0xFFFFE6A8, 2.2f);
        }
    }

    /// <summary>Drift snow at two depths. A few crystals are just large enough to resolve their branches.</summary>
    private void Snow()
    {
        for (var i = 0; i < 54; i++)
        {
            var y = (i * 53f + _time * (7 + i % 11)) % (_height + 16) - 8;
            var x = _width * (.32f + ((i * 37) % 97) / 140f) + 6 * Sin(i + _time * .65f);
            if (i % 13 == 0)
            {
                Flake(x, y, 4.5f + i % 3, i + _time * .20f, 0xBAE6F6FE);
            }
            else
            {
                Circle(x, y, .5f + i % 4 * .25f, 0xBCE6F6FE);
            }
        }
    }

    /// <summary>Hang two brushed ornaments from one shallow arc of warm white lights.</summary>
    private void Garland()
    {
        var span = Min(_width * .56f, 345f);
        var left = _width - span;
        _path.Rewind();
        _path.MoveTo(left, -5);
        _path.QuadTo(left + span * .42f, 30, _width + 4, -7);
        Stroke(0x88E1D2B1, .9f);
        for (var i = 0; i < 17; i++)
        {
            var t = (i + .5f) / 17f;
            var x = left + span * (.84f * t + .16f * t * t);
            var y = -5 + 70 * t * (1 - t) - 2 * t * t;
            var pulse = .68f + .27f * Sin(1.7f * _time + i * 1.07f);
            Glow(x, y + 1.4f, 6, 0xFFF9BD70, pulse);
            Circle(x, y + 1.4f, 1.2f + .35f * pulse, Fade(0xFFFFE1A3, pulse));
            if (i == 5 || i == 14)
            {
                var shift = Sin(_time * .91f + i) * 1.6f;
                var r = i == 5 ? 7 : 9;
                var bottom = i == 5 ? 35 : 40;
                Line(x, y, x + shift, bottom - r, 0xBFE6D5B6, .85f);
                Ornament(x + shift, bottom, r, i == 5 ? 0xFF65879Fu : 0xFFBC875Cu);
            }
        }
    }

    /// <summary>Use a thin rim and one reflected highlight on each bauble.</summary>
    private void Ornament(float x, float y, float radius, uint color)
    {
        Line(x - 1, y - radius - 1, x + 1, y - radius - 1, 0xFFEDD3A4, 2);
        Circle(x, y, radius + .6f, 0xFFFBE2B4);
        Circle(x, y, radius, color);
        Circle(x - radius * .15f, y - radius * .17f, radius * .79f, 0x24FFFFFF);
        Circle(x - radius * .37f, y - radius * .43f, radius * .135f, 0xDAFFFFFF);
        Spark(x + 1, y + 1, radius * .45f, 0xFFFCEDD4);
    }

    /// <summary>Build a symmetric six-arm ice crystal including the forks at each tip.</summary>
    private void Flake(float x, float y, float radius, float angle, uint color)
    {
        _path.Rewind();
        for (var i = 0; i < 6; i++)
        {
            var a = angle + i * PI / 3;
            var dx = Cos(a) * radius;
            var dy = Sin(a) * radius;
            _path.MoveTo(x, y);
            _path.LineTo(x + dx, y + dy);
            for (var side = -1; side <= 1; side += 2)
            {
                _path.MoveTo(x + dx * .5f, y + dy * .5f);
                _path.LineTo(x + dx * .75f - side * dy * .24f, y + dy * .75f + side * dx * .24f);
            }
        }
        Stroke(color, Max(1, radius * .13f));
    }

    /// <summary>A deterministic sky keeps frames continuous during layout or switching tabs.</summary>
    private void Stars(uint color, int count, float height)
    {
        for (var i = 0; i < count; i++)
        {
            var x = _width * ((i * 41 + 24) % 97) / 97;
            var y = _height * ((i * 31 + 17) % 67) / 67 * height;
            var alpha = .6f + .36f * Sin(_time * 1.7f + i);
            if (i % 6 == 0)
            {
                Spark(x, y, 2 + alpha * 2, Fade(color, alpha));
            }
            else
            {
                Circle(x, y, i % 2 == 0 ? .8f : 1.3f, Fade(color, alpha));
            }
        }
    }

    /// <summary>Leave a short tapering trail during a small part of each orbital period.</summary>
    private void Meteor(float offset, float period)
    {
        var progress = (_time + offset) % period / 1.8f;
        if (progress >= 1)
        {
            return;
        }
        var x = _width * (1.04f - .55f * progress);
        var y = _height * (.10f + .45f * progress);
        for (var i = 0; i < 14; i++)
        {
            Circle(x + i * 4, y - i * 1.3f, 1.5f - .075f * i, Fade(0xFFCAECFF, (14 - i) / 14f));
        }
    }

    /// <summary>Form a crescent with two curves, leaving the sky visible through its opening.</summary>
    private void Crescent(float x, float y, float radius, uint color)
    {
        _path.Rewind();
        _path.MoveTo(x + .25f * radius, y - radius);
        _path.CubicTo(x - 1.5f * radius, y - radius, x - 1.3f * radius, y + 1.7f * radius, x + radius, y + .46f * radius);
        _path.CubicTo(x + .02f * radius, y + .54f * radius, x - .26f * radius, y - .38f * radius, x + .25f * radius, y - radius);
        _path.Close();
        Fill(color);
    }

    /// <summary>Draw a four-point glint with a bright center.</summary>
    private void Spark(float x, float y, float radius, uint color)
    {
        Line(x, y - radius, x, y + radius, color, 1.1f);
        Line(x - radius * .75f, y, x + radius * .75f, y, color, 1.1f);
        Circle(x, y, radius * .38f, color);
    }

    /// <summary>Approximate a glow using translucent rings instead of a full-surface blur.</summary>
    private void Glow(float x, float y, float radius, uint color, float intensity)
    {
        for (var i = 1; i <= 4; i++)
        {
            Circle(x, y, radius * i / 4, Fade(color, intensity * (.26f - .047f * i)));
        }
    }

    /// <summary>Set the opacity of an opaque theme swatch.</summary>
    private static uint Fade(uint color, float opacity) => (color & 0x00FFFFFF) | ((uint)(255 * opacity) << 24);

    /// <summary>Reuse the frame paint for a single filled disc.</summary>
    private void Circle(float x, float y, float radius, uint color)
    {
        _paint.Color = new SKColor(color);
        _paint.Style = SKPaintStyle.Fill;
        _canvas.DrawCircle(x, y, radius, _paint);
    }

    /// <summary>Draw a round-ended detail with an explicit logical stroke width.</summary>
    private void Line(float x, float y, float endX, float endY, uint color, float thickness)
    {
        _paint.Style = SKPaintStyle.Stroke;
        _paint.StrokeWidth = thickness;
        _paint.Color = new SKColor(color);
        _canvas.DrawLine(x, y, endX, endY, _paint);
    }

    /// <summary>Outline the current path without creating a native paint per element.</summary>
    private void Stroke(uint color, float thickness)
    {
        _paint.Style = SKPaintStyle.Stroke;
        _paint.StrokeWidth = thickness;
        _paint.Color = new SKColor(color);
        _canvas.DrawPath(_path, _paint);
    }

    /// <summary>Fill the current path before it is rewound for the next shape.</summary>
    private void Fill(uint color)
    {
        _paint.Style = SKPaintStyle.Fill;
        _paint.Color = new SKColor(color);
        _canvas.DrawPath(_path, _paint);
    }
}
