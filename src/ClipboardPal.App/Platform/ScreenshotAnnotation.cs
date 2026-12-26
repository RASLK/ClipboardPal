using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace ClipboardPal.Platform;

internal enum ScreenshotTool
{
    Select, EditObjects, Pencil, Arrow, Rectangle, Ellipse, Marker, Redact, Number
}

// Each annotation owns one visual. Preview and PNG export render the same geometry, and
// updating a live stroke leaves the drawing commands for completed annotations intact.
internal sealed class ScreenshotAnnotation : Control
{
    private const double MinSampleDistanceSquared = 0.25;
    private readonly ScreenshotTool _tool;
    private readonly Point _start;
    private readonly List<Point>? _points;
    private readonly SolidColorBrush _brush;
    private readonly Pen _pen;
    private readonly FormattedText? _numberLabel;
    private readonly Rect _selection;
    private Point _end;
    private Point _minimum;
    private Point _maximum;
    private Vector _offset;

    /// <summary>
    /// Creates a noninteractive overlay visual used by both preview and exported screenshots
    /// </summary>
    /// <param name="tool">The tool that produced the annotation</param>
    /// <param name="start">The initial pointer position</param>
    /// <param name="color">The selected drawing color</param>
    /// <param name="width">The requested stroke thickness</param>
    /// <param name="selection">The selected image region</param>
    /// <param name="number">The number badge value, when applicable</param>
    public ScreenshotAnnotation(ScreenshotTool tool, Point start, Color color, double width, Rect selection, int? number)
    {
        _tool = tool;
        _start = _end = _minimum = _maximum = start;
        _selection = selection;
        _points = tool is ScreenshotTool.Pencil or ScreenshotTool.Marker ? [start] : null;
        _brush = new SolidColorBrush(tool switch
        {
            ScreenshotTool.Marker => Color.FromArgb(
                a: 96,
                r: color.R,
                g: color.G,
                b: color.B),
            ScreenshotTool.Redact => Colors.Black,
            _ => color
        });
        _pen = new Pen(
            brush: _brush,
            thickness: tool == ScreenshotTool.Number ? 2 : width,
            lineCap: PenLineCap.Round,
            lineJoin: PenLineJoin.Round);
        Number = number;
        if (number is { } value)
        {
            _numberLabel = new FormattedText(
                textToFormat: value.ToString(CultureInfo.CurrentCulture),
                culture: CultureInfo.CurrentCulture,
                flowDirection: FlowDirection.LeftToRight,
                typeface: new Typeface(FontFamily.Default, weight: FontWeight.Bold),
                emSize: 13,
                foreground: Brushes.Black);
        }
        IsHitTestVisible = false;
        if (tool == ScreenshotTool.Redact)
        {
            RenderOptions.SetEdgeMode(this, EdgeMode.Aliased);
        }
    }

    public int? Number { get; }
    internal Vector Offset => _offset;
    internal Rect MarkBounds
    {
        get
        {
            var bounds = UnmovedBounds;
            return new Rect(bounds.Position + _offset, bounds.Size);
        }
    }

    private Rect UnmovedBounds => _tool switch
    {
        ScreenshotTool.Redact => BoundsFromDrag,
        ScreenshotTool.Number => new Rect(NumberCenter - new Vector(NumberRadiusX + 1, 13),
            new Size(2 * (NumberRadiusX + 1), 26)),
        ScreenshotTool.Arrow when CanCommit => ArrowBounds(),
        _ => new Rect(_minimum, _maximum).Inflate(_pen.Thickness / 2)
    };

    public bool CanCommit => _tool switch
    {
        ScreenshotTool.Pencil or ScreenshotTool.Marker or ScreenshotTool.Number => true,
        ScreenshotTool.Arrow => ((Vector)_end - (Vector)_start).SquaredLength >= 16,
        _ => BoundsFromDrag is { Width: >= 1, Height: >= 1 }
    };

    /// <summary>
    /// Updates the live geometry and filters closely spaced freehand samples before release
    /// </summary>
    /// <param name="point">The latest pointer position</param>
    /// <param name="final">Whether to keep the release sample even when it is close to the previous one</param>
    public void Update(Point point, bool final = false)
    {
        if (point == _end)
        {
            return;
        }
        if (_points is { } points)
        {
            if (!final && ((Vector)point - (Vector)_end).SquaredLength < MinSampleDistanceSquared)
            {
                return;
            }
            points.Add(point);
            _minimum = new Point(Math.Min(point.X, _minimum.X), Math.Min(point.Y, _minimum.Y));
            _maximum = new Point(Math.Max(point.X, _maximum.X), Math.Max(point.Y, _maximum.Y));
        }
        else
        {
            var bounds = ScreenshotGeometry.Normalize(_start, point);
            _minimum = bounds.TopLeft;
            _maximum = bounds.BottomRight;
        }

        _end = point;
        InvalidateVisual();
    }

    /// <summary>Moves the existing geometry in both the editor and every export.</summary>
    /// <param name="offset">Absolute translation from the annotation's original position</param>
    internal void SetOffset(Vector offset)
    {
        if (_offset != offset)
        {
            _offset = offset;
            InvalidateVisual();
        }
    }

    /// <summary>Limits dragging to the crop even when the original stroke was partly clipped at an edge.</summary>
    /// <param name="original">Translation at the start of the move</param>
    /// <param name="requested">Desired translation from the original geometry</param>
    /// <param name="crop">Crop bounds in editor coordinates</param>
    /// <returns>The closest allowed translation within each axis, taking the starting translation into account</returns>
    internal Vector ConstrainOffset(Vector original, Vector requested, Rect crop)
    {
        var unmoved = UnmovedBounds;
        return new Vector(
            Math.Clamp(requested.X, Math.Min(original.X, crop.Left - unmoved.Left), Math.Max(original.X, crop.Right - unmoved.Right)),
            Math.Clamp(requested.Y, Math.Min(original.Y, crop.Top - unmoved.Top), Math.Max(original.Y, crop.Bottom - unmoved.Bottom)));
    }

    /// <summary>Hit-tests the visible stroke or fill so an empty outline does not hide an object behind it.</summary>
    /// <param name="point">Pointer position in editor coordinates</param>
    /// <param name="tolerance">Additional hit margin in editor units</param>
    /// <returns>True when the point hits the annotation's stroke or fill</returns>
    internal bool HitMark(Point point, double tolerance)
    {
        var local = point - _offset;
        if (!UnmovedBounds.Inflate(tolerance).Contains(local))
        {
            return false;
        }
        var stroke = _pen.Thickness / 2 + tolerance;
        if (_points is { } points)
        {
            var distance = stroke * stroke;
            if (((Vector)_start - (Vector)local).SquaredLength <= distance)
            {
                return true;
            }
            for (var i = 1; i < points.Count; i++)
            {
                if (DistanceToSegmentSquared(local, points[i - 1], points[i]) <= distance)
                {
                    return true;
                }
            }
            return false;
        }
        var bounds = BoundsFromDrag;
        return _tool switch
        {
            ScreenshotTool.Arrow => HitArrow(local, tolerance),
            ScreenshotTool.Rectangle => bounds.Width <= 2 * stroke || bounds.Height <= 2 * stroke || !bounds.Deflate(stroke).Contains(local),
            ScreenshotTool.Ellipse => HitEllipse(
                point: local,
                center: bounds.Center,
                radiusX: bounds.Width / 2,
                radiusY: bounds.Height / 2,
                tolerance: stroke,
                outline: true),
            ScreenshotTool.Number => HitEllipse(
                point: local,
                center: NumberCenter,
                radiusX: NumberRadiusX,
                radiusY: 12,
                tolerance: stroke,
                outline: false),
            ScreenshotTool.Redact => true,
            _ => false
        };
    }

    /// <summary>Checks nested ellipses expanded and contracted by the pointer tolerance.</summary>
    /// <param name="point">Test point in the same coordinates as the center</param>
    /// <param name="center">Center of the ellipse</param>
    /// <param name="radiusX">Horizontal radius before adjustment</param>
    /// <param name="radiusY">Vertical radius before adjustment</param>
    /// <param name="tolerance">Margin added to the outer ellipse and subtracted from the inner ellipse</param>
    /// <param name="outline">True to exclude the inner ellipse</param>
    /// <returns>True when the point lies in the expanded ellipse and outside any excluded interior</returns>
    private static bool HitEllipse(Point point, Point center, double radiusX, double radiusY, double tolerance, bool outline)
    {
        var (x, y) = point - center;
        return Inside(radiusX + tolerance, radiusY + tolerance) &&
               (!outline || !Inside(radiusX - tolerance, radiusY - tolerance));

        /// <summary>Checks one ellipse while allowing small outlines to have no inner exclusion.</summary>
        bool Inside(double width, double height) => width > 0 && height > 0 &&
            (x / width) * (x / width) + (y / height) * (y / height) <= 1;
    }

    /// <summary>Tests the shaft and width of the same triangular head used for drawing.</summary>
    /// <param name="point">Test point in untranslated annotation coordinates</param>
    /// <param name="tolerance">Additional hit margin around the shaft and head</param>
    /// <returns>True when the point is within the shaft or arrowhead hit area</returns>
    private bool HitArrow(Point point, double tolerance)
    {
        var (back, normal) = ArrowHead();
        var shaft = Math.Min(_pen.Thickness / 2, normal.Length) + tolerance;
        if (DistanceToSegmentSquared(point, _start, back) <= shaft * shaft)
        {
            return true;
        }
        var axis = (Vector)_end - (Vector)back;
        var length = axis.Length;
        var direction = axis / length;
        var relative = (Vector)point - (Vector)back;
        var along = Vector.Dot(relative, direction);
        var sideways = Math.Abs(Vector.Dot(relative, normal / normal.Length));
        return along >= -tolerance && along <= length + tolerance &&
            sideways <= normal.Length * (1 - Math.Clamp(along / length, 0, 1)) + tolerance;
    }

    /// <summary>Finds the nearest point on a finite line segment without computing a square root.</summary>
    /// <param name="point">Point from which to measure</param>
    /// <param name="start">First endpoint of the segment</param>
    /// <param name="end">Last endpoint of the segment</param>
    /// <returns>The squared distance to the nearest point of the segment, or to the start when the endpoints coincide</returns>
    private static double DistanceToSegmentSquared(Point point, Point start, Point end)
    {
        var segment = (Vector)end - (Vector)start;
        var delta = (Vector)point - (Vector)start;
        var length = segment.SquaredLength;
        var t = length > 0 ? Math.Clamp(Vector.Dot(delta, segment) / length, 0, 1) : 0;
        return (delta - segment * t).SquaredLength;
    }

    /// <summary>
    /// Draws the selected tool's geometry once it has enough input to be visible
    /// </summary>
    /// <param name="context">The drawing context for the annotation visual</param>
    public override void Render(DrawingContext context)
    {
        using var translation = context.PushTransform(Matrix.CreateTranslation(_offset.X, _offset.Y));
        if (_points is { } points)
        {
            DrawFreehand(context, points);
            return;
        }

        if (!CanCommit)
        {
            return;
        }
        switch (_tool)
        {
            case ScreenshotTool.Arrow:
                DrawArrow(context);
                break;
            case ScreenshotTool.Rectangle:
                context.DrawRectangle(null, _pen, BoundsFromDrag);
                break;
            case ScreenshotTool.Ellipse:
                context.DrawEllipse(null, _pen, BoundsFromDrag);
                break;
            case ScreenshotTool.Redact:
                context.FillRectangle(_brush, BoundsFromDrag);
                break;
            case ScreenshotTool.Number when _numberLabel is { } label:
                DrawNumber(context, label);
                break;
        }
    }

    private Rect BoundsFromDrag => ScreenshotGeometry.Normalize(_start, _end);

    private double NumberRadiusX => Math.Max(12, (_numberLabel?.Width ?? 0) / 2 + 5);

    private Point NumberCenter => new(
        _selection.Width >= 2 * (NumberRadiusX + 1)
            ? Math.Clamp(_end.X, _selection.X + NumberRadiusX + 1, _selection.Right - NumberRadiusX - 1) : _selection.Center.X,
        _selection.Height >= 26 ? Math.Clamp(_end.Y, _selection.Y + 13, _selection.Bottom - 13) : _selection.Center.Y);

    /// <summary>Centers a number label in its badge using the same geometry as object selection.</summary>
    /// <param name="context">Context in which both the badge and its label are drawn</param>
    /// <param name="label">Measured text used to center the number within the badge</param>
    private void DrawNumber(DrawingContext context, FormattedText label)
    {
        var center = NumberCenter;
        context.DrawEllipse(
            brush: Brushes.White,
            pen: _pen,
            center: center,
            radiusX: NumberRadiusX,
            radiusY: 12);
        context.DrawText(label, center - new Vector(label.Width / 2, label.Height / 2));
    }

    /// <summary>
    /// Draws a dot for a single freehand sample or strokes one combined path for all samples
    /// </summary>
    /// <param name="context">The drawing context for the annotation visual</param>
    /// <param name="points">The ordered pointer samples</param>
    private void DrawFreehand(DrawingContext context, List<Point> points)
    {
        if (points.Count == 1)
        {
            context.DrawEllipse(
                brush: _brush,
                pen: null,
                center: _start,
                radiusX: _pen.Thickness / 2,
                radiusY: _pen.Thickness / 2);
            return;
        }

        // Draw the entire marker path at one opacity, including joints and self-intersections.
        var path = new StreamGeometry();
        using (var builder = path.Open())
        {
            builder.BeginFigure(_start, isFilled: false);
            for (var i = 1; i < points.Count; i++)
            {
                builder.LineTo(points[i]);
            }
            builder.EndFigure(isClosed: false);
        }
        context.DrawGeometry(null, _pen, path);
    }

    /// <summary>
    /// Draws a shaft capped by a triangle scaled to the stroke and available length
    /// </summary>
    /// <param name="context">The drawing context for the annotation visual</param>
    private void DrawArrow(DrawingContext context)
    {
        var (back, normal) = ArrowHead();
        // A flat shaft ends under the triangle and cannot protrude through a very short arrow.
        var shaft = new Pen(_brush, Math.Min(_pen.Thickness, normal.Length * 2), lineCap: PenLineCap.Flat);
        context.DrawLine(shaft, _start, back);
        var head = new StreamGeometry();
        using (var builder = head.Open())
        {
            builder.BeginFigure(_end, isFilled: true);
            builder.LineTo(back + normal);
            builder.LineTo(back - normal);
            builder.EndFigure(isClosed: true);
        }
        context.DrawGeometry(_brush, null, head);
    }

    /// <summary>Returns the base of the arrowhead and its perpendicular half width.</summary>
    /// <returns>The midpoint of the head's base and the perpendicular vector from that midpoint to a corner</returns>
    private (Point Back, Vector Normal) ArrowHead()
    {
        var direction = (Vector)_end - (Vector)_start;
        var length = direction.Length;
        var unit = direction / length;
        var headLength = Math.Min(Math.Clamp(_pen.Thickness * 3, 10, 34), length * 0.9);
        return (_end - unit * headLength, new Vector(-unit.Y, unit.X) * (headLength * 0.55));
    }

    /// <summary>Includes the triangle as well as the shaft when showing the selection and constraining a move.</summary>
    /// <returns>Untranslated bounds covering the arrow shaft and triangular head</returns>
    private Rect ArrowBounds()
    {
        var (back, normal) = ArrowHead();
        var baseBounds = ScreenshotGeometry.Normalize(back + normal, back - normal);
        return BoundsFromDrag.Inflate(_pen.Thickness / 2).Union(baseBounds);
    }
}
