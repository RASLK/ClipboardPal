using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ClipboardPal.Core.Models;

namespace ClipboardPal;

public partial class MainWindow
{
    private DispatcherOperation? _panelMotionLayout;
    private (PanelMotionKind Kind, Guid Source, int Direction)? _pendingPanelMotion;
    private long? _lastKeyboardMotion;
    private int _keyboardMotionBurst;

    private bool PanelMotionIsReduced => _settings.ReducePanelMotion || _settings.PanelEffects == PanelEffects.Off;
    private bool CanAnimatePanel => IsPanelOnScreen && IsVisible && WindowState != WindowState.Minimized &&
        HistorySurface.IsVisible && !CommandPalette.IsVisible && !_viewModel.IsSearching && !PanelMotionIsReduced;

    /// <summary>Invalidates measured decoration when the real card layout or its owner changes.</summary>
    private void InitializePanelMotion()
    {
        ClipsScroll.ScrollChanged += PanelMotionScrolled;
        PreviewTextScroll.ScrollChanged += PanelMotionScrolled;
        ClipsList.CardRecycling += PanelMotionCardRecycling;
        ActualThemeVariantChanged += PanelMotionThemeChanged;
        PanelEffectsLayer.SizeChanged += PanelMotionResized;
        HistorySurface.PropertyChanged += PanelMotionVisibilityChanged;
        CommandPalette.PropertyChanged += PanelMotionVisibilityChanged;
        PropertyChanged += PanelMotionVisibilityChanged;
    }

    /// <summary>Removes the panel's subscriptions and stops any pending decoration on close.</summary>
    private void DisposePanelMotion()
    {
        CancelPanelMotion();
        ClipsScroll.ScrollChanged -= PanelMotionScrolled;
        PreviewTextScroll.ScrollChanged -= PanelMotionScrolled;
        ClipsList.CardRecycling -= PanelMotionCardRecycling;
        ActualThemeVariantChanged -= PanelMotionThemeChanged;
        PanelEffectsLayer.SizeChanged -= PanelMotionResized;
        HistorySurface.PropertyChanged -= PanelMotionVisibilityChanged;
        CommandPalette.PropertyChanged -= PanelMotionVisibilityChanged;
        PropertyChanged -= PanelMotionVisibilityChanged;
    }

    /// <summary>Stops in-flight decoration and keeps the selected intensity for future actions.</summary>
    private void RefreshPanelMotionPreferences()
    {
        CancelPanelMotion();
        _lastKeyboardMotion = null;
        _keyboardMotionBurst = 0;
        var subtle = _settings.PanelEffects == PanelEffects.Subtle;
        Classes.Set("subtle-effects", subtle);
        PanelTrim.SetMotionSuppressed(!_panelShown || PanelMotionIsReduced || subtle);
    }

    /// <summary>Gives the new keyboard selection a directional accent, inside its own stationary card.</summary>
    private void AnimatePanelSelection(ClipItem? previous)
    {
        var index = _viewModel.SelectedIndex();
        if (index < 0 || !CanAnimatePanel || ReferenceEquals(previous, _viewModel.FilteredItems[index]))
        {
            return;
        }

        var clock = PanelEffectsLayer.Clock;
        var now = clock.GetTimestamp();
        _keyboardMotionBurst = _lastKeyboardMotion is { } last &&
            clock.GetElapsedTime(last, now) < TimeSpan.FromMilliseconds(105)
            ? Math.Min(_keyboardMotionBurst + 1, 4)
            : 1;
        _lastKeyboardMotion = now;
        var direction = previous is null || index >= _viewModel.FilteredItems.IndexOf(previous) ? 1 : -1;
        SchedulePanelMotion(PanelMotionKind.Selection, _viewModel.FilteredItems[index].Id, direction);
    }

    /// <summary>Connects a confirmed queue addition to its tab and cancels an immediately reversed addition.</summary>
    private void AnimatePanelQueue(ClipItem item)
    {
        if (item.IsQueued)
        {
            SchedulePanelMotion(PanelMotionKind.Queue, item.Id);
        }
        else
        {
            PanelMotionCardRecycling(item.Id);
        }
    }

    /// <summary>Combines the preview reveal and keyboard accent into one layout request and one frame stream.</summary>
    private void SchedulePanelMotion(PanelMotionKind kind, Guid source, int direction = 0)
    {
        if (!CanAnimatePanel)
        {
            return;
        }

        PanelEffectsLayer.Stop();
        if (_pendingPanelMotion is { } pending && pending.Source == source &&
            kind != PanelMotionKind.Queue && pending.Kind != PanelMotionKind.Queue)
        {
            kind |= pending.Kind;
        }
        _pendingPanelMotion = (kind, source, direction);
        _panelMotionLayout ??= Dispatcher.UIThread.InvokeAsync(CommitPanelMotion, DispatcherPriority.Loaded);
    }

    /// <summary>Measures the current visual targets after layout. The animation owns only coordinates and a clip ID.</summary>
    private void CommitPanelMotion()
    {
        _panelMotionLayout = null;
        var pending = _pendingPanelMotion;
        _pendingPanelMotion = null;
        if (!CanAnimatePanel || pending is not { } motion ||
            ClipsList.FindAncestorOfType<ScrollContentPresenter>() is not { } viewport ||
            PanelMotionBounds(viewport) is not { } clipViewport)
        {
            return;
        }

        var container = ClipsList.GetRealizedContainers().FirstOrDefault(candidate =>
            candidate.DataContext is ClipItem clip && clip.Id == motion.Source);
        var card = container?.GetVisualDescendants().OfType<Border>().FirstOrDefault(border => border.Classes.Contains("clip-card"));
        if (card is null || PanelMotionBounds(card) is not { } cardBounds || !clipViewport.Intersects(cardBounds))
        {
            return;
        }

        var preview = motion.Kind.HasFlag(PanelMotionKind.Preview) ? PanelMotionBounds(PreviewPane) : null;
        Rect? queue = null;
        var source = cardBounds.Intersect(clipViewport).Center;
        if (motion.Kind == PanelMotionKind.Queue && container?.DataContext is ClipItem { IsQueued: true })
        {
            var button = card.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Classes.Contains("queue-toggle"));
            if (button is not null && PanelMotionBounds(button) is { } buttonBounds && clipViewport.Intersects(buttonBounds))
            {
                source = buttonBounds.Intersect(clipViewport).Center;
            }
            queue = PanelMotionBounds(QueueTab);
        }

        if (queue is null && preview is null && !motion.Kind.HasFlag(PanelMotionKind.Selection))
        {
            return;
        }

        var subtle = _settings.PanelEffects == PanelEffects.Subtle ||
            (motion.Kind.HasFlag(PanelMotionKind.Selection) && _keyboardMotionBurst >= 4);
        PanelEffectsLayer.Play(motion.Source, motion.Kind, cardBounds, clipViewport, preview, queue,
            source, motion.Direction, _clipsVertical == true, subtle);
    }

    /// <summary>Maps a currently visible target into the decoration's common coordinate space.</summary>
    private Rect? PanelMotionBounds(Control target) =>
        target.IsEffectivelyVisible && target.Bounds.Width > 0 && target.Bounds.Height > 0 &&
        target.TranslatePoint(default, PanelEffectsLayer) is { } origin
            ? new Rect(origin, target.Bounds.Size)
            : null;

    /// <summary>Cancels coordinates that no longer belong to a visible clip or preview.</summary>
    private void CancelPanelMotion()
    {
        _panelMotionLayout?.Abort();
        _panelMotionLayout = null;
        _pendingPanelMotion = null;
        PanelEffectsLayer.Stop();
    }

    /// <summary>Only a position change invalidates coordinates; unrelated extent changes are harmless.</summary>
    private void PanelMotionScrolled(object? sender, ScrollChangedEventArgs args)
    {
        if (args.OffsetDelta != default)
        {
            // ScrollChanged bubbles. A preview request already awaiting layout will measure the
            // new offset, including the reset to the top of a newly selected preview.
            PanelEffectsLayer.Stop();
        }
    }

    /// <summary>A recycled card can no longer be the source of a recorded effect.</summary>
    private void PanelMotionCardRecycling(Guid source)
    {
        if (_pendingPanelMotion?.Source == source || PanelEffectsLayer.Source == source)
        {
            CancelPanelMotion();
        }
    }

    /// <summary>Discard old-palette effects when the explicit or system theme changes.</summary>
    private void PanelMotionThemeChanged(object? sender, EventArgs args) => CancelPanelMotion();

    /// <summary>Discard coordinates when the panel receives a different arrangement.</summary>
    private void PanelMotionResized(object? sender, SizeChangedEventArgs args) => PanelEffectsLayer.Stop();

    /// <summary>Stops effects when a different surface owns the panel or the window ceases to be visible.</summary>
    private void PanelMotionVisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
    {
        if ((args.Property == IsVisibleProperty || args.Property == WindowStateProperty) && !CanAnimatePanel)
        {
            CancelPanelMotion();
        }
    }
}

[Flags]
internal enum PanelMotionKind { Selection = 1, Preview = 2, Queue = 4 }

/// <summary>Paints one bounded, one-shot decoration across stationary, independently clickable controls.</summary>
internal sealed class PanelMotionLayer : Control
{
    private static readonly TimeSpan FullFrameInterval = TimeSpan.FromMilliseconds(16);
    private static readonly TimeSpan SubtleFrameInterval = TimeSpan.FromMilliseconds(33);
    private static readonly TimeSpan LateFrame = TimeSpan.FromMilliseconds(72);
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background);
    private (PanelMotionKind Kind, Rect Card, Rect Viewport, Rect? Preview, Rect? Queue,
        Point Anchor, int Direction, bool Vertical) _motion;
    private Color _accent;
    private Color _detail;
    private long _started;
    private long _lastFrame;
    private double _progress;

    internal TimeProvider Clock { get; set; } = TimeProvider.System;
    internal Guid? Source { get; private set; }
    internal PanelMotionKind? ActiveKind => Source.HasValue ? _motion.Kind : null;
    internal bool IsSimplified { get; private set; }

    /// <summary>Updates at most one frame per tick and stays idle when there is no decoration.</summary>
    public PanelMotionLayer() => _timer.Tick += (_, _) => AdvanceFrame();

    /// <summary>Starts the current effect with the resolved palette and no references to card visuals or view models.</summary>
    internal void Play(Guid source, PanelMotionKind kind, Rect card, Rect viewport, Rect? preview, Rect? queue,
        Point anchor, int direction, bool vertical, bool subtle)
    {
        Source = source;
        _motion = (kind, card, viewport, preview, queue, anchor, direction, vertical);
        _accent = ResolvePanelColor("AccentBrush");
        _detail = ResolvePanelColor("ThemeDetailBrush");
        _started = _lastFrame = Clock.GetTimestamp();
        _progress = 0;
        IsSimplified = subtle;
        _timer.Interval = subtle ? SubtleFrameInterval : FullFrameInterval;
        InvalidateVisual();
        _timer.Start();
    }

    /// <summary>Uses elapsed time instead of replaying late frames. A missed budget drops spatial detail.</summary>
    internal void AdvanceFrame()
    {
        if (Source is null)
        {
            return;
        }

        var now = Clock.GetTimestamp();
        if (!IsSimplified && Clock.GetElapsedTime(_lastFrame, now) > LateFrame)
        {
            IsSimplified = true;
            _timer.Interval = SubtleFrameInterval;
        }

        _lastFrame = now;
        var duration = IsSimplified ? 170 : _motion.Kind == PanelMotionKind.Queue ? 380 : 260;
        _progress = Clock.GetElapsedTime(_started, now).TotalMilliseconds / duration;
        if (_progress >= 1)
        {
            Stop();
        }
        else
        {
            InvalidateVisual();
        }
    }

    /// <summary>Stops scheduling frames and clears the last painted overlay.</summary>
    internal void Stop()
    {
        if (Source.HasValue)
        {
            Source = null;
            _timer.Stop();
            InvalidateVisual();
        }
    }

    /// <summary>A detached visual cannot own a dispatcher timer.</summary>
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Stop();
        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>Paints accents above the final content, with no translation, clipping or opacity of the content itself.</summary>
    public override void Render(DrawingContext context)
    {
        if (!Source.HasValue)
        {
            return;
        }

        var eased = 1 - Math.Pow(1 - _progress, 3);
        var fade = 1 - eased;
        if (_motion.Kind.HasFlag(PanelMotionKind.Selection))
        {
            using var viewport = context.PushClip(_motion.Viewport);
            DrawSelection(context, eased, fade);
        }
        if (_motion.Preview is { } preview)
        {
            DrawPreviewReveal(context, preview, eased, fade);
        }
        if (_motion.Queue is { } queue)
        {
            DrawQueueTransfer(context, queue, fade);
        }
    }

    /// <summary>Travels in the direction of navigation while the actual selected outline remains anchored.</summary>
    private void DrawSelection(DrawingContext context, double eased, double fade)
    {
        var card = _motion.Card;
        if (IsSimplified)
        {
            context.DrawRectangle(null, new Pen(Tinted(_accent, fade * 0.6), 2), card.Deflate(2), 8, 8);
            return;
        }

        var fraction = _motion.Direction < 0 ? 1 - eased : eased;
        var start = _motion.Vertical
            ? new Point(card.X + 2.5, card.Y + 8 + Math.Max(0, card.Height - 44) * fraction)
            : new Point(card.X + 8 + Math.Max(0, card.Width - 56) * fraction, card.Bottom - 3.5);
        var end = start + (_motion.Vertical ? new Vector(0, 32) : new Vector(44, 0));
        context.DrawLine(new Pen(Tinted(_accent, fade * 0.28), 7, lineCap: PenLineCap.Round), start, end);
        context.DrawLine(new Pen(Tinted(_detail, fade), 2.5, lineCap: PenLineCap.Round), start, end);
    }

    /// <summary>Reveals only an edge light, expanding from the selected card's position.</summary>
    private void DrawPreviewReveal(DrawingContext context, Rect preview, double eased, double fade)
    {
        var fromSide = preview.X >= _motion.Card.Right - 2;
        var edgeStart = fromSide ? preview.Top + 8 : preview.Left + 8;
        var edgeEnd = fromSide ? preview.Bottom - 8 : preview.Right - 8;
        var center = Math.Clamp(fromSide ? _motion.Anchor.Y : _motion.Anchor.X, edgeStart, Math.Max(edgeStart, edgeEnd));
        var growth = IsSimplified ? 1 : 0.12 + 0.88 * eased;
        var start = center + (edgeStart - center) * growth;
        var end = center + (edgeEnd - center) * growth;
        context.DrawRectangle(null, new Pen(Tinted(_accent, fade * 0.45), 2), preview.Deflate(2), 10, 10);
        context.DrawLine(new Pen(Tinted(_accent, fade * 0.95), 3, lineCap: PenLineCap.Round),
            fromSide ? new Point(preview.Left + 3, start) : new Point(start, preview.Top + 3),
            fromSide ? new Point(preview.Left + 3, end) : new Point(end, preview.Top + 3));
    }

    /// <summary>Links the queue command to the tab, with stationary endpoint flashes in the quiet mode.</summary>
    private void DrawQueueTransfer(DrawingContext context, Rect queue, double fade)
    {
        var end = new Point(queue.Right - 8, queue.Top + 5);
        if (!IsSimplified)
        {
            var progress = Math.Clamp(_progress / 0.74, 0, 1);
            for (var index = 3; index >= 0; index--)
            {
                var sample = Math.Max(0, progress - index * 0.055);
                var point = _motion.Anchor + (end - _motion.Anchor) * sample +
                    new Vector(18 * Math.Sin(Math.PI * sample), 0);
                var radius = 4 - index * 0.85;
                var alpha = (1 - index * 0.21) * (1 - _progress);
                context.DrawEllipse(Tinted(_detail, alpha), null, point, radius, radius);
            }
        }

        var arrival = IsSimplified ? fade : Math.Max(0, 1 - Math.Abs(_progress - 0.74) * 4);
        context.DrawEllipse(null, new Pen(Tinted(_detail, fade), 1.5), _motion.Anchor, 9, 9);
        if (arrival > 0)
        {
            context.DrawRectangle(null, new Pen(Tinted(_detail, arrival * 0.9), 2), queue.Deflate(2), 7, 7);
        }
    }

    /// <summary>Reads the current palette's solid accent without introducing a second color palette.</summary>
    private Color ResolvePanelColor(string key) =>
        this.TryFindResource(key, ActualThemeVariant, out var value) && value is ISolidColorBrush brush
            ? brush.Color : Colors.Transparent;

    /// <summary>Applies frame opacity to a theme color without changing target controls.</summary>
    private static SolidColorBrush Tinted(Color color, double opacity) => new(color, opacity);
}
