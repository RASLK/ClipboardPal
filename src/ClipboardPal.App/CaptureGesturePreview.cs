using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using ClipboardPal.Platform;

namespace ClipboardPal;

/// <summary>Demonstrates a gesture on a miniature example, outside the user's annotation layer.</summary>
internal sealed class CaptureGesturePreview : Control
{
    private static readonly Geometry Pointer = Geometry.Parse("M0 0L2 13L5 9L8 14L11 12L8 7L13 7Z");
    private static readonly Geometry One = Geometry.Parse("M-2 -2L0 -4V4M-2 4H2");
    private static readonly Geometry Arrowhead = Geometry.Parse("M-9 -2L0 0L-5 7");
    private static readonly Pen Outline = new(Brushes.Black, 1.2, lineJoin: PenLineJoin.Round);
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background)
    {
        Interval = TimeSpan.FromMilliseconds(33)
    };
    private readonly Stopwatch _elapsed = new();
    private IBrush _ink = Brushes.Red;

    internal ScreenshotTool Tool { get; private set; }
    internal double Progress { get; private set; } = 1;
    internal bool IsPlaying => _timer.IsEnabled;

    /// <summary>Attach one bounded animation clock to this preview, never to the desktop.</summary>
    public CaptureGesturePreview()
    {
        IsHitTestVisible = false;
        _timer.Tick += Advance;
        DetachedFromVisualTree += (_, _) => Finish();
    }

    /// <summary>Switch only the illustration. Changing the stroke color does not restart the gesture.</summary>
    internal void Present(ScreenshotTool tool, Color ink, bool animate)
    {
        var continuing = Tool == tool && IsPlaying && IsEffectivelyVisible;
        Tool = tool;
        _ink = new SolidColorBrush(ink);
        if (animate && IsEffectivelyVisible && TopLevel.GetTopLevel(this) is not null)
        {
            Progress = 0;
            _elapsed.Restart();
            _timer.Start();
            InvalidateVisual();
        }
        else if (!continuing || Application.Current is App { ReduceMotion: true })
        {
            Finish();
        }
    }

    /// <summary>Use elapsed time so a delayed frame never prolongs the preview.</summary>
    private void Advance(object? sender, EventArgs args)
    {
        var t = _elapsed.Elapsed.TotalMilliseconds / 850;
        if (t >= 1 || !IsEffectivelyVisible || Application.Current is App { ReduceMotion: true })
        {
            Finish();
            return;
        }
        Progress = t * t * (3 - 2 * t);
        InvalidateVisual();
    }

    /// <summary>Leave the final result legible when idle, hidden or in reduced-motion mode.</summary>
    internal void Finish()
    {
        _timer.Stop();
        _elapsed.Reset();
        Progress = 1;
        InvalidateVisual();
    }

    /// <summary>Follow the drag tip with a pointer. The number tool uses a single click instead.</summary>
    public override void Render(DrawingContext context)
    {
        var t = .16 + .84 * Progress;
        var point = new Point(15 + t * 76, 15 + t * 35);
        var pen = new Pen(_ink, 3.6, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        switch (Tool)
        {
            case ScreenshotTool.Select:
                var selection = new Rect(new Point(15, 15), point);
                context.DrawRectangle(null, new Pen(Brushes.Black, 3), selection);
                context.DrawRectangle(null, new Pen(Brushes.White, 1.8), selection);
                foreach (var corner in new[] { selection.TopLeft, selection.TopRight, selection.BottomLeft, point })
                {
                    context.DrawEllipse(Brushes.White, Outline, corner, 3.2, 3.2);
                }
                break;
            case ScreenshotTool.Pencil:
                point = new Point(14, 35);
                for (var i = 1; i <= 32 * t; i++)
                {
                    var next = new Point(14 + i * 2.45, 35 + 9 * Math.Sin(i * .49));
                    context.DrawLine(pen, point, next);
                    point = next;
                }
                break;
            case ScreenshotTool.Arrow:
                point = new Point(16 + 69 * t, 49 - t * 28);
                context.DrawLine(pen, new Point(16, 49), point);
                using (context.PushTransform(Matrix.CreateTranslation(point.X, point.Y)))
                {
                    context.DrawGeometry(null, pen, Arrowhead);
                }
                break;
            case ScreenshotTool.Rectangle:
                context.DrawRectangle(null, pen, new Rect(new Point(15, 15), point));
                break;
            case ScreenshotTool.Ellipse:
                var oval = new Rect(new Point(15, 15), point);
                context.DrawEllipse(null, pen, oval.Center, oval.Width / 2, oval.Height / 2);
                break;
            case ScreenshotTool.Marker:
            case ScreenshotTool.Redact:
                context.FillRectangle(Brushes.WhiteSmoke, new Rect(0, 0, 110, 70));
                var line = new Pen(Brushes.SlateGray, 4, lineCap: PenLineCap.Round);
                for (var i = 0; i < 3; i++)
                {
                    context.DrawLine(line, new Point(15, 19 + 15 * i), new Point(i == 2 ? 61 : 89, 19 + 15 * i));
                }
                point = new Point(11 + 83 * t, 34);
                if (Tool == ScreenshotTool.Marker)
                {
                    using var translucent = context.PushOpacity(.42);
                    context.DrawLine(new Pen(_ink, 13), new Point(11, 34), point);
                }
                else
                {
                    point = point.WithY(41);
                    context.FillRectangle(Brushes.Black, new Rect(new Point(11, 27), point));
                }
                break;
            case ScreenshotTool.Number:
                point = new Point(56, 35);
                context.DrawEllipse(Brushes.White, new Pen(_ink, 3), point, 12, 12);
                using (context.PushTransform(Matrix.CreateScale(1.5, 1.5) * Matrix.CreateTranslation(56, 35)))
                {
                    context.DrawGeometry(null, new Pen(Brushes.Black, 1.5), One);
                }
                context.DrawEllipse(null, new Pen(Brushes.White, 2 * (1 - Progress)), point, 12 + 15 * t, 12 + 15 * t);
                point += new Vector(7 + Math.Abs(.5 - Progress) * 24, 6);
                break;
        }
        using var cursor = context.PushTransform(Matrix.CreateTranslation(point.X, point.Y));
        context.DrawGeometry(Brushes.White, Outline, Pointer);
    }
}
