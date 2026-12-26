using Avalonia.Controls;
using Avalonia.Styling;
using Avalonia.Threading;
using ClipboardPal.Core.Abstractions;
using SkiaSharp;

namespace ClipboardPal.Platform;

public sealed class TrayFeedbackService : ITrayFeedbackService, IDisposable
{
    private const int IconPixels = 64;
    private static readonly TimeSpan CopyStep = TimeSpan.FromMilliseconds(65);
    private static readonly float[] CopyStrengths = [0.35f, 0.72f, 1f];
    private static readonly int[] CopySequence = [0, 1, 2, 1, 0];

    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background);
    private TrayIcon? _tray;
    private ThemeVariant? _theme;
    private volatile bool _disposed;
    private bool _reduceMotion;
    private string _baseTip = "ClipboardPal";
    private WindowIcon? _fallbackIcon;
    private WindowIcon? _restIcon;
    private WindowIcon?[]? _copyIcons;
    private int _copyStep = -1;

    /// <summary>Creates a single UI timer shared by copy pulses and temporary tooltips.</summary>
    public TrayFeedbackService() => _timer.Tick += AdvanceFeedback;

    /// <summary>Captures the tray host's original tooltip and fallback icon.</summary>
    public void Attach(TrayIcon tray)
    {
        if (_disposed || ReferenceEquals(_tray, tray))
        {
            return;
        }

        StopFeedback();
        _tray = tray;
        _baseTip = tray.ToolTipText ?? "ClipboardPal";
        _fallbackIcon = tray.Icon;
        if (OperatingSystem.IsMacOS())
        {
            // Avalonia 11.3 forwards template mode to AppKit on a value change only.
            // Force that transition before sending the colored motif and its pulse frames.
            MacOSProperties.SetIsTemplateIcon(tray, true);
            MacOSProperties.SetIsTemplateIcon(tray, false);
        }
        UpdateIcon(_restIcon ?? _fallbackIcon);
    }

    /// <summary>Switches to the effective palette and cancels motion from the previous appearance.</summary>
    internal void SetTheme(ThemeVariant theme, bool reduceMotion)
    {
        if (_disposed || (_theme == theme && _reduceMotion == reduceMotion))
        {
            return;
        }

        if (_copyStep >= 0)
        {
            // Cancel before changing the palette, without flashing the old resting frame.
            _timer.Stop();
            _copyStep = -1;
        }

        if (_theme != theme)
        {
            _restIcon = CreateIcon(theme, 0);
        }

        _theme = theme;
        _reduceMotion = reduceMotion;
        _copyIcons = null;
        UpdateIcon(_restIcon ?? _fallbackIcon);
    }

    /// <summary>Applies the user's tray visibility setting and stops motion while hidden.</summary>
    public void SetVisible(bool visible)
    {
        if (_tray is not { } tray)
        {
            return;
        }

        tray.IsVisible = visible;
        if (!visible && _copyStep >= 0)
        {
            StopFeedback();
        }
    }

    /// <summary>Shows a temporary tooltip until it expires or newer feedback replaces it.</summary>
    public void ShowMessage(string message, int seconds = 6)
    {
        if (_tray is not { } tray)
        {
            return;
        }

        StopFeedback();
        if (seconds > 0)
        {
            tray.ToolTipText = message;
            _timer.Interval = TimeSpan.FromSeconds(Math.Min(seconds, int.MaxValue / 1000));
            _timer.Start();
        }
    }

    /// <summary>Pulses the theme motif once, coalescing further copies during the same pulse.</summary>
    public void AnimateCopy()
    {
        if (_tray is not { IsVisible: true } || _theme is not { } theme || _restIcon is null
            || _reduceMotion || _copyStep >= 0)
        {
            return;
        }

        _copyIcons ??= Array.ConvertAll(CopyStrengths, strength => CreateIcon(theme, strength));
        if (_copyIcons[0] is not { } firstFrame)
        {
            return;
        }

        StopFeedback();
        _copyStep = 0;
        UpdateIcon(firstFrame);
        _timer.Interval = CopyStep;
        _timer.Start();
    }

    /// <summary>Stops pending feedback on the UI thread and releases the current palette's icons.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        Dispatcher.UIThread.VerifyAccess();
        _disposed = true;
        _timer.Stop();
        _timer.Tick -= AdvanceFeedback;
        _tray = null;
        _fallbackIcon = null;
        _restIcon = null;
        _copyIcons = null;
    }

    /// <summary>Advances the active pulse or restores the tray after the timer's final tick.</summary>
    private void AdvanceFeedback(object? sender, EventArgs args)
    {
        if (_copyStep >= 0 && _tray is { IsVisible: true } && _copyStep + 1 < CopySequence.Length)
        {
            _copyStep++;
            UpdateIcon(_copyIcons![CopySequence[_copyStep]]);
            return;
        }

        StopFeedback();
    }

    /// <summary>Stops the pending tick and restores the theme icon and baseline tooltip.</summary>
    private void StopFeedback()
    {
        _timer.Stop();
        _copyStep = -1;
        UpdateIcon(_restIcon ?? _fallbackIcon);
        if (_tray is { } tray)
        {
            tray.ToolTipText = _baseTip;
        }
    }

    /// <summary>Encodes one frame for the native icon loader and releases temporary Skia resources.</summary>
    private static WindowIcon? CreateIcon(ThemeVariant theme, float strength)
    {
        try
        {
            using var bitmap = TrayThemeIcon.Render(theme, IconPixels, strength);
            using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            using var stream = png.AsStream();
            return new WindowIcon(stream);
        }
        catch
        {
            // Rendering and icon decoding depend on the platform. Keep the bundled fallback.
            return null;
        }
    }

    /// <summary>Updates the native image only when needed and tolerates hosts that reject updates.</summary>
    private void UpdateIcon(WindowIcon? icon)
    {
        if (_tray is not { } tray || icon is null || ReferenceEquals(tray.Icon, icon))
        {
            return;
        }

        try
        {
            tray.Icon = icon;
        }
        catch
        {
            // Some tray hosts reject icon updates.
        }
    }
}

/// <summary>Renders theme artwork in a 32-unit square independently of the desktop tray.</summary>
internal static class TrayThemeIcon
{
    private enum Motif { Snowflake, Star, Sun, Crystal }

    /// <summary>
    /// Colors and success emblem for rendering a tray icon at rest or during feedback
    /// </summary>
    /// <param name="Motif">Badge symbol associated with this theme</param>
    /// <param name="Body">Fill of the clipboard silhouette</param>
    /// <param name="Rim">Outline of the clipboard body</param>
    /// <param name="Paper">Color of the sheet and clip</param>
    /// <param name="Badge">Background under the status symbol</param>
    /// <param name="Glyph">Color of the symbol on the badge</param>
    private readonly record struct Palette(
        Motif Motif, SKColor Body, SKColor Rim, SKColor Paper, SKColor Badge, SKColor Glyph);

    private static readonly Palette Winter = new(Motif.Snowflake,
        new(0x15, 0x37, 0x59), new(0x88, 0xC4, 0xF5), new(0xE2, 0xF4, 0xFF), new(0x0C, 0x24, 0x40), new(0xAF, 0xEE, 0xFF));
    private static readonly Palette Dusk = new(Motif.Star,
        new(0x4C, 0x39, 0x40), new(0xD5, 0xA9, 0x9E), new(0xF9, 0xF0, 0xEE), new(0x26, 0x1F, 0x2A), new(0xE4, 0xBA, 0xAB));
    private static readonly Palette Light = new(Motif.Sun,
        new(0xE6, 0xFF, 0xFB), new(0x22, 0x65, 0x65), new(0x20, 0x66, 0x69), new(0x0E, 0x3B, 0x43), new(0x74, 0xFA, 0xD6));
    private static readonly Palette Dark = new(Motif.Crystal,
        new(0x20, 0x36, 0x5C), new(0x65, 0x93, 0xE8), new(0xDF, 0xEB, 0xFF), new(0x10, 0x23, 0x41), new(0x7C, 0xAF, 0xFF));

    /// <summary>Renders a fixed clipboard silhouette and one theme motif at the requested size.</summary>
    internal static SKBitmap Render(ThemeVariant theme, int size, float strength = 0)
    {
        var palette = GetPalette(theme);
        var bitmap = new SKBitmap(size, size, SKColorType.Rgba8888, SKAlphaType.Premul);
        try
        {
            using var canvas = new SKCanvas(bitmap);
            using var fill = new SKPaint { IsAntialias = true };
            using var stroke = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 1.65f,
                StrokeCap = SKStrokeCap.Round,
                StrokeJoin = SKStrokeJoin.Round
            };
            canvas.Clear(SKColors.Transparent);
            canvas.Scale(size / 32f);
            fill.Color = palette.Rim;
            canvas.DrawRoundRect(new SKRect(1, 1, 31, 31), 8, 8, fill);
            fill.Color = palette.Body;
            canvas.DrawRoundRect(new SKRect(2.4f, 2.4f, 29.6f, 29.6f), 6.6f, 6.6f, fill);

            stroke.Color = palette.Paper;
            canvas.DrawRoundRect(new SKRect(6.6f, 9.1f, 21.3f, 25.3f), 2, 2, stroke);
            var clip = new SKRect(10.3f, 6.7f, 17.6f, 11.1f);
            canvas.DrawRoundRect(clip, 1.3f, 1.3f, fill);
            canvas.DrawRoundRect(clip, 1.3f, 1.3f, stroke);
            canvas.DrawLine(9.9f, 15, 14.4f, 15, stroke);
            canvas.DrawLine(9.9f, 19.2f, 14.4f, 19.2f, stroke);

            // Keep the body and its opacity fixed. Only the motif moves during feedback.
            canvas.Translate(22, 20.6f);
            fill.Color = palette.Badge;
            canvas.DrawCircle(0, 0, 8.25f, fill);
            stroke.Color = palette.Rim;
            stroke.StrokeWidth = 1.1f;
            canvas.DrawCircle(0, 0, 7.7f, stroke);
            stroke.Color = palette.Glyph;
            stroke.StrokeWidth = 1.45f;
            fill.Color = palette.Glyph;
            var design = ThemeScene.Resolve(theme);
            if (ThemeCollectionArt.HasArtwork(design))
            {
                var (emblem, _) = ThemeCollectionArt.SceneEmblem(design);
                DrawCollectionMotif(canvas, emblem, stroke, strength);
            }
            else
            {
                DrawMotif(canvas, palette.Motif, fill, stroke, strength);
            }
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    /// <summary>Maps the resolved Avalonia variant to its tray glyph and colors.</summary>
    private static Palette GetPalette(ThemeVariant theme)
    {
        var design = ThemeScene.Resolve(theme);
        if (ThemeCollectionArt.HasArtwork(design))
        {
            var (_, accent) = ThemeCollectionArt.SceneEmblem(design);
            var paper = theme.InheritVariant == ThemeVariant.Light ? Light : Dark;
            var badge = theme.InheritVariant == ThemeVariant.Light ? new SKColor(0xFFFAFAF8u) : new SKColor(0xFF172127u);
            return paper with { Body = badge, Rim = new SKColor(accent), Badge = badge, Glyph = new SKColor(accent) };
        }
        if (theme == App.NewYearTheme) { return Winter; }
        if (theme == App.DuskTheme) { return Dusk; }
        if (theme == ThemeVariant.Light) { return Light; }
        return Dark;
    }

    /// <summary>Centers a scene emblem in the tray badge at a legible size without moving its outer silhouette.</summary>
    private static void DrawCollectionMotif(SKCanvas canvas, string emblem, SKPaint stroke, float strength)
    {
        using var shape = SKPath.ParseSvgPathData(emblem);
        var bounds = shape.Bounds;
        var scale = (10.4f + strength * 0.9f) / Math.Max(bounds.Width, bounds.Height);
        canvas.Scale(scale);
        canvas.Translate(-bounds.MidX, -bounds.MidY);
        stroke.StrokeWidth = 1.15f / scale;
        canvas.DrawPath(shape, stroke);
    }

    /// <summary>Draws the selected glyph and adjusts its geometry for the copy pulse.</summary>
    private static void DrawMotif(SKCanvas canvas, Motif motif, SKPaint fill, SKPaint stroke, float strength)
    {
        switch (motif)
        {
            case Motif.Snowflake:
                canvas.RotateDegrees(strength * 16);
                for (var arm = 0; arm < 6; arm++)
                {
                    var tip = -5.3f - strength * 0.55f;
                    canvas.DrawLine(0, 0, 0, tip, stroke);
                    canvas.DrawLine(0, tip + 2.15f, -1.5f, tip + 1, stroke);
                    canvas.DrawLine(0, tip + 2.15f, 1.5f, tip + 1, stroke);
                    canvas.RotateDegrees(60);
                }
                break;
            case Motif.Star:
                canvas.Translate(0, -0.5f * strength);
                canvas.Scale(1 + 0.12f * strength);
                using (var star = new SKPath())
                {
                    star.MoveTo(0, -5.9f);
                    star.LineTo(1.7f, -1.7f);
                    star.LineTo(5.9f, 0);
                    star.LineTo(1.7f, 1.7f);
                    star.LineTo(0, 5.9f);
                    star.LineTo(-1.7f, 1.7f);
                    star.LineTo(-5.9f, 0);
                    star.LineTo(-1.7f, -1.7f);
                    star.Close();
                    canvas.DrawPath(star, fill);
                }
                break;
            case Motif.Sun:
                canvas.DrawCircle(0, 0, 2.1f + strength * 0.25f, fill);
                for (var ray = 0; ray < 8; ray++)
                {
                    canvas.DrawLine(0, -3.8f, 0, -5.45f - strength * 0.55f, stroke);
                    canvas.RotateDegrees(45);
                }
                break;
            case Motif.Crystal:
                canvas.Scale(1 + 0.12f * strength);
                using (var crystal = new SKPath())
                {
                    crystal.MoveTo(0, -5.8f);
                    crystal.LineTo(4.5f, 0);
                    crystal.LineTo(0, 5.8f);
                    crystal.LineTo(-4.5f, 0);
                    crystal.Close();
                    canvas.DrawPath(crystal, fill);
                    fill.Color = new SKColor(0xDC, 0xEC, 0xFF);
                    crystal.Rewind();
                    crystal.MoveTo(0, -5.8f);
                    crystal.LineTo(0, 0);
                    crystal.LineTo(-4.5f, 0);
                    crystal.Close();
                    canvas.DrawPath(crystal, fill);
                }
                break;
        }
    }
}
