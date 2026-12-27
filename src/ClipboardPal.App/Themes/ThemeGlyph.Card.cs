using Avalonia;
using Avalonia.Media;

namespace ClipboardPal;

internal sealed partial class ThemeGlyph
{
    // Geometry is immutable. Only the small strokes that convey a change are redrawn during a transition.
    private static readonly Geometry LinkEnd = Geometry.Parse("M8 13V16A4 4 0 0 0 16 16V13");
    private static readonly Geometry Mountains = Geometry.Parse("M3 17L9 11L13 15L16 12L21 17");
    private static readonly Geometry Eye = Geometry.Parse("M2 12Q12 -3 22 12Q12 27 2 12Z");
    private static readonly Geometry CodeBracket = Geometry.Parse("M8 5L2 12L8 19 M16 5L22 12L16 19");
    private static readonly Geometry Dropper = Geometry.Parse("M3 17L14 6L18 10L7 21L2 22Z M12 4L20 12 M15 7L19 3Q22 1 22 5L18 9");
    private static readonly Geometry Pencil = Geometry.Parse("M3 20L5 14L16 3L20 7L9 18Z M13 6L17 10");
    private static readonly Geometry Bin = Geometry.Parse("M5 8L6 21H18L19 8 M10 11V17 M14 11V17");
    private static readonly Geometry Lid = Geometry.Parse("M3 6H21 M9 3H15");

    public static readonly StyledProperty<double> EngagementProperty =
        AvaloniaProperty.Register<ThemeGlyph, double>(nameof(Engagement));
    public static readonly StyledProperty<double> ConfirmationProperty =
        AvaloniaProperty.Register<ThemeGlyph, double>(nameof(Confirmation));

    /// <summary>Pointer and keyboard attention share the same reversible transition.</summary>
    public double Engagement
    {
        get => GetValue(EngagementProperty);
        set => SetValue(EngagementProperty, value);
    }

    /// <summary>Follows the actual pinned or queued state independently of pointer position.</summary>
    public double Confirmation
    {
        get => GetValue(ConfirmationProperty);
        set => SetValue(ConfirmationProperty, value);
    }

    /// <summary>Animate the drawing in its fixed 24-unit box without moving the hit area or the preview.</summary>
    private bool DrawCardGlyph(DrawingContext context, Pen pen)
    {
        var t = Engagement;
        switch (Role)
        {
            case GlyphRole.ClipCode:
                context.DrawGeometry(null, pen, CodeBracket);
                context.DrawLine(pen, new Point(14 + t, 3), new Point(10 - t, 21));
                break;
            case GlyphRole.ClipColor:
                using (context.PushTransform(Matrix.CreateTranslation(t, -t)))
                {
                    context.DrawGeometry(null, pen, Dropper);
                }
                break;
            case GlyphRole.ClipText:
                context.DrawLine(pen, new Point(4, 5), new Point(16 + 4 * t, 5));
                context.DrawLine(pen, new Point(4, 12), new Point(20 - 5 * t, 12));
                context.DrawLine(pen, new Point(4, 19), new Point(11 + 9 * t, 19));
                break;
            case GlyphRole.ClipImage:
                context.DrawRectangle(null, pen, new Rect(3, 4, 18, 16), 2, 2);
                context.DrawGeometry(null, pen, Mountains);
                context.DrawEllipse(Foreground, null, new Point(8 + 8 * t, 8), 1.65, 1.65);
                break;
            case GlyphRole.ClipLink:
                using (context.PushTransform(Matrix.CreateRotation(Math.PI / 4, new Point(12, 12))))
                {
                    var offset = 1.5 * (1 - t);
                    using (context.PushTransform(Matrix.CreateTranslation(0, offset)))
                    {
                        context.DrawGeometry(null, pen, LinkEnd);
                    }
                    using (context.PushTransform(Matrix.CreateRotation(Math.PI, new Point(12, 12)) *
                                                 Matrix.CreateTranslation(0, -offset)))
                    {
                        context.DrawGeometry(null, pen, LinkEnd);
                    }
                    context.DrawLine(pen, new Point(12, 8), new Point(12, 16));
                }
                break;
            case GlyphRole.View:
                context.DrawGeometry(null, pen, Eye);
                context.DrawEllipse(Foreground, null, new Point(12, 12), 2.8 + 1.5 * t, 2.8 + 1.5 * t);
                break;
            case GlyphRole.Edit:
                using (context.PushTransform(Matrix.CreateTranslation(2 * t, -t)))
                {
                    context.DrawGeometry(null, pen, Pencil);
                }
                if (t > 0)
                {
                    context.DrawLine(pen, new Point(11, 21), new Point(11 + 10 * t, 21));
                }
                break;
            case GlyphRole.Delete:
                context.DrawGeometry(null, pen, Bin);
                using (context.PushTransform(Matrix.CreateRotation(-0.2 * t, new Point(3, 6))))
                {
                    context.DrawGeometry(null, pen, Lid);
                }
                break;
            case GlyphRole.Pin:
                var angle = t * (1 - Confirmation) * Math.PI / 6;
                using (context.PushTransform(Matrix.CreateRotation(angle, new Point(12, 12))))
                {
                    context.DrawGeometry(Confirmation >= 0.5 ? Foreground : null, pen, Commands[GlyphRole.Pin]);
                }
                break;
            case GlyphRole.Queue:
                DrawQueue(context, pen, t, Confirmation);
                break;
            default:
                return false;
        }
        return true;
    }

    /// <summary>The plus folds into a check around a shared joint. Reversing mid-stroke never leaves a blank icon.</summary>
    private static void DrawQueue(DrawingContext context, Pen pen, double hover, double progress)
    {
        var joint = new Point(12 - 2.5 * progress, 12 + 5.5 * progress);
        var arm = (8 + 1.5 * hover) * (1 - progress);
        using var turn = context.PushTransform(Matrix.CreateRotation(-Math.PI / 4 * progress, joint));
        context.DrawLine(pen, new Point(joint.X - arm, joint.Y), new Point(joint.X + arm + 15 * progress, joint.Y));
        context.DrawLine(pen, new Point(joint.X, joint.Y - arm - 7.5 * progress), new Point(joint.X, joint.Y + arm));
    }
}
