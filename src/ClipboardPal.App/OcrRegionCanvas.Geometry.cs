using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace ClipboardPal;

public sealed partial class OcrRegionCanvas
{
    [Flags]
    private enum Grip
    {
        None = 0, Left = 1, Right = 2, Top = 4, Bottom = 8, Create = 16, Move = 32, Pan = 64,
        TopLeft = Left | Top, TopRight = Right | Top, BottomLeft = Left | Bottom, BottomRight = Right | Bottom
    }

    private static readonly Grip[] Handles =
    [
        Grip.TopLeft, Grip.TopRight, Grip.BottomRight, Grip.BottomLeft,
        Grip.Top, Grip.Right, Grip.Bottom, Grip.Left
    ];

    private static readonly IBrush Active = new SolidColorBrush(Color.FromRgb(129, 244, 216));
    private static readonly IBrush Inactive = new SolidColorBrush(Color.FromRgb(178, 210, 242));
    private static readonly IBrush BadgeInk = new SolidColorBrush(Color.FromRgb(14, 29, 42));
    private static readonly IBrush ActiveFill = new SolidColorBrush(Color.FromArgb(32, 71, 221, 193));
    private static readonly IPen Outline = new Pen(BadgeInk, 3.5);
    private static readonly IPen ActiveEdge = new Pen(Active, 1.65);
    private static readonly IPen InactiveEdge = new Pen(Inactive, 1.15);
    private static readonly IPen DraftEdge = new Pen(Active, 1.65, DashStyle.Dash);
    private static readonly IPen GripEdge = new Pen(BadgeInk, 1);
    private static readonly IBrush TransparentImageBase = new SolidColorBrush(Color.FromRgb(37, 46, 60));
    private static readonly Typeface BadgeTypeface = new(FontFamily.Default, weight: FontWeight.Bold);

    private static readonly Cursor CreateCursor = new(StandardCursorType.Cross);
    private static readonly Cursor MoveCursor = new(StandardCursorType.SizeAll);
    private static readonly Cursor HorizontalCursor = new(StandardCursorType.SizeWestEast);
    private static readonly Cursor VerticalCursor = new(StandardCursorType.SizeNorthSouth);
    private static readonly Cursor DownDiagonalCursor = new(StandardCursorType.TopLeftCorner);
    private static readonly Cursor UpDiagonalCursor = new(StandardCursorType.TopRightCorner);

    private Rect Viewport => new(Bounds.Size);
    private Point ViewportCenter => Viewport.Center;
    private Point ImageCenter => new(_sourceSize.Width / 2.0, _sourceSize.Height / 2.0);
    private double FitScale => _preview is null || _sourceSize.Width <= 0 || _sourceSize.Height <= 0 ? 0 :
        Math.Min(Bounds.Width / _sourceSize.Width, Bounds.Height / _sourceSize.Height);

    /// <summary>Renders the original aspect ratio, ordered outlines, and a distinct active marquee.</summary>
    public override void Render(DrawingContext context)
    {
        var field = this.TryFindResource("FieldBrush", ActualThemeVariant, out var value) && value is IBrush brush
            ? brush : TransparentImageBase;
        context.DrawRectangle(field, null, Viewport);
        var scale = FitScale * Zoom;
        if (_preview is not { } preview || scale <= 0)
        {
            return;
        }

        var frame = ImageFrame();
        using var viewport = context.PushClip(Viewport);
        context.DrawRectangle(TransparentImageBase, null, frame);
        using (context.PushRenderOptions(new RenderOptions
        {
            BitmapInterpolationMode = scale >= 1 ? BitmapInterpolationMode.None : BitmapInterpolationMode.HighQuality
        }))
        {
            context.DrawImage(preview, frame);
        }

        for (var index = 0; index < _regions.Length; index++)
        {
            if (index != _selected)
            {
                DrawRegion(context, Project(_regions[index], frame), index, false);
            }
        }
        if (_selected >= 0)
        {
            var region = _gesture is { Index: >= 0 } && _draft is { } adjusted ? adjusted : _regions[_selected];
            DrawRegion(context, Project(region, frame), _selected, true);
        }
        if (_gesture is { Grip: Grip.Create } && _draft is { } draft)
        {
            var rect = Project(draft, frame);
            context.DrawRectangle(ActiveFill, Outline, rect);
            context.DrawRectangle(null, DraftEdge, rect);
        }
    }

    /// <summary>Draws a readable number and resize grips over the visible part of a crop.</summary>
    private void DrawRegion(DrawingContext context, Rect rect, int index, bool selected)
    {
        var visible = rect.Intersect(Viewport);
        if (visible.Width <= 0 || visible.Height <= 0)
        {
            return;
        }
        context.DrawRectangle(selected ? ActiveFill : null, Outline, rect);
        context.DrawRectangle(null, selected ? ActiveEdge : InactiveEdge, rect);

        const double badgeHeight = 16;
        var label = new FormattedText((index + 1).ToString(CultureInfo.CurrentCulture), CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight, BadgeTypeface, 10, BadgeInk);
        var badgeWidth = Math.Max(badgeHeight, label.Width + 9);
        // Keep the number outside the recognized text whenever the viewport has room.
        var left = visible.Left + 6;
        var top = visible.Top + 6;
        if (visible.Left >= badgeWidth + 7)
        {
            left = visible.Left - badgeWidth - 7;
            top = visible.Top;
        }
        else if (visible.Right + badgeWidth + 7 <= Bounds.Width)
        {
            left = visible.Right + 7;
            top = visible.Top;
        }
        else if (visible.Top >= badgeHeight + 7)
        {
            top = visible.Top - badgeHeight - 7;
        }
        else if (visible.Bottom + badgeHeight + 7 <= Bounds.Height)
        {
            top = visible.Bottom + 7;
        }
        var badge = new Rect(Math.Clamp(left, 0, Math.Max(0, Bounds.Width - badgeWidth)),
            Math.Clamp(top, 0, Math.Max(0, Bounds.Height - badgeHeight)), badgeWidth, badgeHeight);
        context.DrawRectangle(selected ? Active : Inactive, GripEdge, badge, 4, 4);
        context.DrawText(label, new Point(badge.Center.X - label.Width / 2, badge.Center.Y - label.Height / 2));

        if (selected)
        {
            var radius = Math.Clamp(Math.Min(rect.Width, rect.Height) * 0.21, 2, 4);
            foreach (var grip in Handles)
            {
                if (ShowHandle(rect, grip))
                {
                    context.DrawEllipse(Active, GripEdge, HandlePosition(rect, grip), radius, radius);
                }
            }
        }
    }

    /// <summary>Uses the shared image transform for selection, handles, and overlap order.</summary>
    private (Grip Grip, int Index) HitTest(Point point, bool createOverRegion, bool touch)
    {
        var frame = ImageFrame();
        if (!createOverRegion && _selected >= 0)
        {
            var selected = Project(_regions[_selected], frame);
            var grip = NearestHandle(selected, point, touch);
            if (grip != Grip.None)
            {
                return (grip, _selected);
            }
            if (selected.Contains(point))
            {
                return (Grip.Move, _selected);
            }
        }
        if (!frame.Contains(point))
        {
            return (Grip.None, -1);
        }
        if (!createOverRegion)
        {
            for (var index = _regions.Length - 1; index >= 0; index--)
            {
                if (index != _selected && Project(_regions[index], frame).Contains(point))
                {
                    return (Grip.Move, index);
                }
            }
        }
        return (Grip.Create, -1);
    }

    /// <summary>Keeps the center of small regions movable while finding the nearest visible grip.</summary>
    private static Grip NearestHandle(Rect rect, Point point, bool touch)
    {
        var tolerance = Math.Clamp(Math.Min(rect.Width, rect.Height) * 0.37, 2, touch ? 14 : 8);
        var best = tolerance * tolerance;
        var winner = Grip.None;
        foreach (var grip in Handles)
        {
            if (ShowHandle(rect, grip))
            {
                var delta = point - HandlePosition(rect, grip);
                var distance = delta.X * delta.X + delta.Y * delta.Y;
                if (distance < best)
                {
                    best = distance;
                    winner = grip;
                }
            }
        }
        return winner;
    }

    /// <summary>Suppresses edge centers when they would crowd the corner handles.</summary>
    private static bool ShowHandle(Rect rect, Grip grip) => grip switch
    {
        Grip.Top or Grip.Bottom => rect.Width >= 32,
        Grip.Left or Grip.Right => rect.Height >= 32,
        _ => true
    };

    /// <summary>Locates an edge center or corner on the projected rectangle.</summary>
    private static Point HandlePosition(Rect rect, Grip grip) => new(
        (grip & Grip.Left) != 0 ? rect.Left : (grip & Grip.Right) != 0 ? rect.Right : rect.Center.X,
        (grip & Grip.Top) != 0 ? rect.Top : (grip & Grip.Bottom) != 0 ? rect.Bottom : rect.Center.Y);

    /// <summary>Shows the movement or resize direction available at the pointer.</summary>
    private static Cursor? CursorFor(Grip grip) => grip switch
    {
        Grip.Create => CreateCursor,
        Grip.Move or Grip.Pan => MoveCursor,
        Grip.Left or Grip.Right => HorizontalCursor,
        Grip.Top or Grip.Bottom => VerticalCursor,
        Grip.TopLeft or Grip.BottomRight => DownDiagonalCursor,
        Grip.BottomLeft or Grip.TopRight => UpDiagonalCursor,
        _ => null
    };

    /// <summary>Computes a viewport rectangle using one scale for both source axes.</summary>
    private Rect ImageFrame()
    {
        var scale = FitScale * Zoom;
        var center = ViewportCenter;
        return new Rect(center.X - _viewCenter.X * scale, center.Y - _viewCenter.Y * scale,
            _sourceSize.Width * scale, _sourceSize.Height * scale);
    }

    /// <summary>Projects a source-pixel region onto the preview independently of bitmap decode size.</summary>
    private Rect Project(PixelRect region, Rect frame)
    {
        var scale = FitScale * Zoom;
        return new Rect(frame.X + region.X * scale, frame.Y + region.Y * scale,
            region.Width * scale, region.Height * scale);
    }

    /// <summary>Uses the inverse of the displayed image transform for crop gestures.</summary>
    private Point Unproject(Point point, Rect frame)
    {
        var scale = FitScale * Zoom;
        return new Point((point.X - frame.X) / scale, (point.Y - frame.Y) / scale);
    }

    /// <summary>Retains the source point under the anchor as far as the viewport bounds permit.</summary>
    private void ZoomAt(double factor, Point anchor)
    {
        if (!IsEffectivelyEnabled || FitScale <= 0 || _gesture is not null || !double.IsFinite(factor) || factor <= 0)
        {
            return;
        }
        var zoom = Math.Clamp(Zoom * factor, 1, MaxZoom);
        if (zoom == Zoom)
        {
            return;
        }
        var frame = ImageFrame();
        anchor = new Point(Math.Clamp(anchor.X, frame.Left, frame.Right), Math.Clamp(anchor.Y, frame.Top, frame.Bottom));
        var sourcePoint = Unproject(anchor, frame);
        ApplyView(zoom, sourcePoint - (anchor - ViewportCenter) / (FitScale * zoom));
    }

    /// <summary>Clamps the viewport, updates its view, and reports a changed zoom factor.</summary>
    private void ApplyView(double zoom, Point center)
    {
        var scale = FitScale * zoom;
        _viewCenter = zoom == 1 || scale <= 0 ? ImageCenter : new Point(
            ClampCenter(center.X, Bounds.Width / (2 * scale), _sourceSize.Width),
            ClampCenter(center.Y, Bounds.Height / (2 * scale), _sourceSize.Height));
        var changed = Zoom != zoom;
        Zoom = zoom;
        InvalidateVisual();
        if (changed)
        {
            ZoomChanged?.Invoke();
        }
    }

    /// <summary>Keeps the smaller of the viewport and image fully covered along an axis.</summary>
    private static double ClampCenter(double center, double halfViewport, int imageLength)
    {
        var otherLimit = imageLength - halfViewport;
        return Math.Clamp(center, Math.Min(halfViewport, otherLimit), Math.Max(halfViewport, otherLimit));
    }

    /// <summary>Transforms an input gesture into a candidate region in source pixels.</summary>
    private PixelRect? ProposeRegion(Gesture gesture, Point position)
    {
        if (gesture.Grip == Grip.Create)
        {
            var frame = ImageFrame();
            return Crop(Unproject(gesture.Origin, frame), Unproject(position, frame));
        }
        var offset = (position - gesture.Origin) / (FitScale * Zoom);
        var dx = RoundOffset(offset.X, _sourceSize.Width);
        var dy = RoundOffset(offset.Y, _sourceSize.Height);
        return gesture.Grip == Grip.Move ? Move(gesture.Original, dx, dy) :
            Resize(gesture.Original, dx, dy, gesture.Grip);
    }

    /// <summary>Keeps off-canvas drags bounded before converting an offset to integer pixels.</summary>
    private static int RoundOffset(double offset, int extent) =>
        (int)Math.Round(Math.Clamp(offset, -extent, extent), MidpointRounding.AwayFromZero);

    /// <summary>Rounds crop edges outward so each covered pixel is included once.</summary>
    private PixelRect? Crop(Point start, Point end)
    {
        var x = PixelEdges(start.X, end.X, _sourceSize.Width);
        var y = PixelEdges(start.Y, end.Y, _sourceSize.Height);
        return x.Start < x.End && y.Start < y.End
            ? new PixelRect(x.Start, y.Start, x.End - x.Start, y.End - y.Start) : null;
    }

    /// <summary>Clips both edges and snaps away floating-point noise around integral input coordinates.</summary>
    private static (int Start, int End) PixelEdges(double first, double second, int extent)
    {
        const double precision = 1e-8;
        var lower = Math.Clamp(Math.Min(first, second), 0, extent);
        var upper = Math.Clamp(Math.Max(first, second), 0, extent);
        return upper - lower > precision
            ? ((int)Math.Floor(lower + precision), (int)Math.Ceiling(upper - precision)) : (0, 0);
    }

    /// <summary>Clamps a translated crop as a unit so its dimensions stay fixed.</summary>
    private PixelRect Move(PixelRect region, int dx, int dy) => new(
        (int)Math.Clamp((long)region.X + dx, 0, _sourceSize.Width - region.Width),
        (int)Math.Clamp((long)region.Y + dy, 0, _sourceSize.Height - region.Height),
        region.Width, region.Height);

    /// <summary>Moves the grabbed sides while keeping opposing edges and respecting the plan's minimum side.</summary>
    private PixelRect Resize(PixelRect region, int dx, int dy, Grip grip)
    {
        var left = (grip & Grip.Left) != 0
            ? (int)Math.Clamp((long)region.X + dx, 0, region.Right - OcrRegionPlan.MinimumSide) : region.X;
        var top = (grip & Grip.Top) != 0
            ? (int)Math.Clamp((long)region.Y + dy, 0, region.Bottom - OcrRegionPlan.MinimumSide) : region.Y;
        var right = (grip & Grip.Right) != 0
            ? (int)Math.Clamp((long)region.Right + dx, left + OcrRegionPlan.MinimumSide, _sourceSize.Width) : region.Right;
        var bottom = (grip & Grip.Bottom) != 0
            ? (int)Math.Clamp((long)region.Bottom + dy, top + OcrRegionPlan.MinimumSide, _sourceSize.Height) : region.Bottom;
        return new PixelRect(left, top, right - left, bottom - top);
    }
}
