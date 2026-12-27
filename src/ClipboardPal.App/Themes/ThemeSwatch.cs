using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using ClipboardPal.Core.Models;
using SkiaSharp;

namespace ClipboardPal;

/// <summary>Paints one stationary theme miniature inside its parent radio button.</summary>
internal sealed class ThemeSwatch : Control
{
    public static readonly StyledProperty<ThemeKind> PaletteProperty =
        AvaloniaProperty.Register<ThemeSwatch, ThemeKind>(nameof(Palette), ThemeKind.System);

    public ThemeKind Palette
    {
        get => GetValue(PaletteProperty);
        set => SetValue(PaletteProperty, value);
    }

    /// <summary>Repaints a swatch if its declared theme changes.</summary>
    static ThemeSwatch() => AffectsRender<ThemeSwatch>(PaletteProperty);

    /// <summary>Leaves all hit testing to the parent radio button.</summary>
    public ThemeSwatch() => IsHitTestVisible = false;

    /// <summary>Submits the vector artwork at its arranged size.</summary>
    public override void Render(DrawingContext context)
    {
        if (Bounds.Width > 0 && Bounds.Height > 0)
        {
            context.Custom(new SwatchFrame(new Rect(Bounds.Size), Palette));
        }
    }

    /// <summary>Composes the stationary landscape or the split day and night swatch.</summary>
    internal static void DrawTile(SKCanvas canvas, float width, float height, ThemeKind theme)
    {
        if (theme != ThemeKind.System)
        {
            ThemeIllustration.Draw(canvas, width, height, theme, ScenePlacement.GalleryTile, seconds: 0);
            return;
        }

        ThemeIllustration.Draw(canvas, width, height, ThemeKind.Light, ScenePlacement.GalleryTile, seconds: 0);
        using var split = new SKPath();
        split.MoveTo(width, 0);
        split.LineTo(width, height);
        split.LineTo(0, height);
        split.Close();
        using (new SKAutoCanvasRestore(canvas, true))
        {
            canvas.ClipPath(split, antialias: true);
            ThemeIllustration.Draw(canvas, width, height, ThemeKind.Dark, ScenePlacement.GalleryTile, seconds: 0);
        }

        var center = new SKPoint(width / 2, height / 2);
        var radius = Math.Min(width, height) * .23f;
        using var paint = new SKPaint { IsAntialias = true, Color = new SKColor(0xFF202C3E) };
        canvas.DrawCircle(center, radius, paint);
        paint.Color = new SKColor(0xFFF4F4EF);
        var disk = SKRect.Create(center.X - radius, center.Y - radius, radius * 2, radius * 2);
        canvas.DrawArc(disk, -90, 180, useCenter: true, paint);
        paint.Style = SKPaintStyle.Stroke;
        paint.StrokeWidth = 1;
        paint.Color = new SKColor(0xFFC6D1D8);
        canvas.DrawCircle(center, radius, paint);
    }

    /// <summary>Retains the arranged bounds and theme for the compositor render pass.</summary>
    private sealed class SwatchFrame(Rect bounds, ThemeKind theme) : ICustomDrawOperation
    {
        public Rect Bounds { get; } = bounds;
        private ThemeKind Theme { get; } = theme;

        /// <summary>Lets input pass through the artwork.</summary>
        public bool HitTest(Point point) => false;

        /// <summary>Reuses an unchanged scene across composition passes.</summary>
        public bool Equals(ICustomDrawOperation? other) =>
            other is SwatchFrame frame && frame.Bounds == Bounds && frame.Theme == Theme;

        /// <summary>Borrows the compositor canvas for this draw only.</summary>
        public void Render(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is { } feature)
            {
                using var lease = feature.Lease();
                DrawTile(lease.SkCanvas, (float)Bounds.Width, (float)Bounds.Height, Theme);
            }
        }

        /// <summary>All drawing resources are released before rendering completes.</summary>
        public void Dispose() { }
    }
}
