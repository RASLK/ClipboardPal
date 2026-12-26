using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace ClipboardPal;

/// <summary>Shows which of two points in the selection timeline provides the screenshot.</summary>
internal sealed class CaptureTimingDiagram : Control
{
    private static readonly Geometry CropMarks =
        Geometry.Parse("M0 5V0H6 M20 0H26V5 M26 13V18H20 M6 18H0V13");
    private static readonly Geometry Pause = Geometry.Parse("M3 0V6 M6 0V6");
    private static readonly Geometry Arrow = Geometry.Parse("M0 3H17 M14 0L17 3 14 6");

    public bool Frozen { get; set; }

    /// <summary>Keeps the diagram decorative and refreshes its colors immediately on theme changes.</summary>
    public CaptureTimingDiagram()
    {
        IsHitTestVisible = false;
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
    }

    /// <summary>Frames the changing screen at confirmation or the unchanged screen at the shortcut.</summary>
    public override void Render(DrawingContext context)
    {
        const double diagramWidth = 210;
        var scale = Math.Min(1, Bounds.Width / diagramWidth);
        if (scale <= 0)
        {
            return;
        }

        var detail = FindBrush("ThemeDetailBrush", Brushes.LightGray);
        var muted = FindBrush("TextMutedBrush", Brushes.Gray);
        var border = FindBrush("FieldBorderBrush", Brushes.Gray);
        var fill = FindBrush("SectionBrush", Brushes.Transparent);
        var activeFill = FindBrush("AccentSoftBrush", Brushes.Transparent);
        using var transform = context.PushTransform(
            Matrix.CreateScale(scale, 1) * Matrix.CreateTranslation(1, 2));
        DrawScreen(context, 0, Frozen, false, Frozen, detail, muted, border, fill, activeFill);
        DrawScreen(context, 119, !Frozen, !Frozen, false, detail, muted, border, fill, activeFill);
        using var arrow = context.PushTransform(Matrix.CreateTranslation(96, 19));
        context.DrawGeometry(null, new Pen(muted, 1, lineCap: PenLineCap.Round), Arrow);
    }

    /// <summary>Depicts the same synthetic frame after a freeze and a changed frame after a live selection.</summary>
    private static void DrawScreen(DrawingContext context, double left, bool captured, bool changed, bool paused,
        IBrush detail, IBrush muted, IBrush border, IBrush fill, IBrush activeFill)
    {
        using var position = context.PushTransform(Matrix.CreateTranslation(left, 0));
        var emphasis = captured ? detail : border;
        context.DrawRectangle(captured ? activeFill : fill, new Pen(emphasis, 1), new Rect(0, 0, 89, 42), 5, 5);
        context.DrawLine(new Pen(emphasis, 1), new Point(0, 10), new Point(89, 10));
        context.DrawEllipse(emphasis, null, new Point(7, 5), 1.15, 1.15);
        context.DrawEllipse(emphasis, null, new Point(12, 5), 1.15, 1.15);

        context.DrawRectangle(border, null, new Rect(changed ? 15 : 10, 17, 26, 17), 3, 3);
        context.DrawRectangle(muted, null, new Rect(48, 18, changed ? 17 : 26, 2), 1, 1);
        context.DrawRectangle(muted, null, new Rect(48, 24, changed ? 31 : 21, 2), 1, 1);
        context.DrawRectangle(border, null, new Rect(48, 30, 16, 2), 1, 1);
        if (captured)
        {
            using var crop = context.PushTransform(Matrix.CreateTranslation(changed ? 18 : 13, 16.5));
            context.DrawGeometry(null, new Pen(detail, 1.4, lineCap: PenLineCap.Round), CropMarks);
        }
        if (paused)
        {
            using var pause = context.PushTransform(Matrix.CreateTranslation(74, 2));
            context.DrawGeometry(null, new Pen(detail, 1.5, lineCap: PenLineCap.Round), Pause);
        }
    }

    /// <summary>Uses the currently resolved app palette, including an operating-system theme switch.</summary>
    private IBrush FindBrush(string key, IBrush fallback) =>
        this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush brush ? brush : fallback;
}
