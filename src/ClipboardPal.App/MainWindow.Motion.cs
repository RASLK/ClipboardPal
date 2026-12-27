using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ClipboardPal.Core.Models;

namespace ClipboardPal;

internal partial class MainWindow
{
    private DispatcherOperation? _panelMotionLayout;
    private (PanelMotionKind Kind, Guid Source)? _pendingPanelMotion;
    private long? _lastKeyboardMotion;
    private int _keyboardMotionBurst;

    private bool PanelMotionIsReduced => _settings.ReducePanelMotion || _settings.PanelEffects == PanelEffects.Off;
    private bool CanAnimatePanel => IsPanelOnScreen && IsVisible && WindowState != WindowState.Minimized &&
        HistorySurface.IsVisible && !CommandPalette.IsVisible && !_viewModel.IsSearching && !PanelMotionIsReduced;

    /// <summary>Invalidates measured decoration when the real card layout or its owner changes.</summary>
    private void InitializePanelMotion()
    {
        ClipsScroll.ScrollChanged += PanelMotionScrolled;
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
        HeaderArtwork.EffectLevel = LegendScene.EffectLevel = _settings.PanelEffects;
        RefreshHeaderArtwork(this, EventArgs.Empty);
        RefreshPanelArtwork();
    }

    /// <summary>Keeps the reusable panel idle when hidden, obscured or in a quieter effects mode.</summary>
    private void RefreshPanelArtwork()
    {
        var suppressed = !_panelShown || _settings.ReducePanelMotion || _settings.PanelEffects is PanelEffects.Off or PanelEffects.Subtle ||
            !HistorySurface.IsVisible || CommandPalette.IsVisible;
        PanelTrim.SetMotionSuppressed(suppressed);
        HeaderArtwork.SetMotionSuppressed(suppressed);
        LegendScene.SetMotionSuppressed(suppressed);
    }

    /// <summary>Briefly emphasizes the existing outline of the selected card.</summary>
    /// <param name="previous">Previous selection used to ignore a key press at the end of the list</param>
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
        SchedulePanelMotion(PanelMotionKind.Selection, _viewModel.FilteredItems[index].Id);
    }

    /// <summary>Connects a confirmed queue addition to its tab and cancels an immediately reversed addition.</summary>
    /// <param name="item">Clip whose current membership decides whether to play or cancel the effect</param>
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
    /// <param name="kind">Requested cue, which may combine selection and preview effects</param>
    /// <param name="source">Clip identity used to resolve the current card after layout</param>
    private void SchedulePanelMotion(PanelMotionKind kind, Guid source)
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
        _pendingPanelMotion = (kind, source);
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
        PanelEffectsLayer.Play(
            source: motion.Source,
            kind: motion.Kind,
            card: cardBounds,
            viewport: clipViewport,
            preview: preview,
            queue: queue,
            anchor: source,
            radius: card.CornerRadius.TopLeft,
            vertical: _clipsVertical == true,
            subtle: subtle);
    }

    /// <summary>Maps a currently visible target into the decoration's common coordinate space.</summary>
    /// <param name="target">Arranged visual to locate within the effects layer</param>
    /// <returns>The rectangle in effects-layer coordinates, or null when the target is hidden, empty, or cannot be mapped</returns>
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
    /// <param name="sender">Scroll viewer receiving the routed scroll notification</param>
    /// <param name="args">Notification carrying the offset change that can invalidate the painted cue</param>
    private void PanelMotionScrolled(object? sender, ScrollChangedEventArgs args)
    {
        if (ReferenceEquals(args.Source, ClipsScroll) && args.OffsetDelta != default)
        {
            // ScrollChanged bubbles. Scrolling text inside a card does not move its edges.
            PanelEffectsLayer.Stop();
        }
    }

    /// <summary>A recycled card can no longer be the source of a recorded effect.</summary>
    /// <param name="source">Identity of the clip previously associated with the card</param>
    private void PanelMotionCardRecycling(Guid source)
    {
        if (_pendingPanelMotion?.Source == source || PanelEffectsLayer.Source == source)
        {
            CancelPanelMotion();
        }
    }

    /// <summary>Discard old-palette effects when the explicit or system theme changes.</summary>
    /// <param name="sender">Panel whose resolved theme changed</param>
    /// <param name="args">Notification that the panel switched its resolved palette</param>
    private void PanelMotionThemeChanged(object? sender, EventArgs args) => CancelPanelMotion();

    /// <summary>Discard coordinates when the panel receives a different arrangement.</summary>
    /// <param name="sender">Effects layer whose arranged size changed</param>
    /// <param name="args">Notification that the available drawing area was resized</param>
    private void PanelMotionResized(object? sender, SizeChangedEventArgs args) => PanelEffectsLayer.Stop();

    /// <summary>Stops effects when a different surface owns the panel or the window ceases to be visible.</summary>
    /// <param name="sender">Panel or surface whose visibility or state may have changed</param>
    /// <param name="args">Notification checked for a visibility or window-state change</param>
    private void PanelMotionVisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
    {
        if (args.Property == IsVisibleProperty || args.Property == WindowStateProperty)
        {
            RefreshPanelArtwork();
            if (!CanAnimatePanel)
            {
                CancelPanelMotion();
            }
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
        Point Anchor, double Radius, bool Vertical) _motion;
    private Color _accent;
    private Color _detail;
    private long _started;
    private long _lastFrame;
    private double _durationMs;
    private double _progress;

    internal TimeProvider Clock { get; set; } = TimeProvider.System;
    internal Guid? Source { get; private set; }
    internal PanelMotionKind? ActiveKind => Source.HasValue ? _motion.Kind : null;
    internal bool IsSimplified { get; private set; }

    /// <summary>Updates at most one frame per tick and stays idle when there is no decoration.</summary>
    public PanelMotionLayer() => _timer.Tick += (_, _) => AdvanceFrame();

    /// <summary>Starts the current effect with the resolved palette and no references to card visuals or view models.</summary>
    /// <param name="source">Clip identity used to cancel the cue when its card is recycled</param>
    /// <param name="kind">Decoration or combination of decorations to paint</param>
    /// <param name="card">Arranged card rectangle in effects-layer coordinates</param>
    /// <param name="viewport">Card viewport used to clip the selection cue</param>
    /// <param name="preview">Optional preview rectangle for the reveal cue</param>
    /// <param name="queue">Optional tab rectangle for the queue confirmation cue</param>
    /// <param name="anchor">Point on the source card from which the preview or transfer cue originates</param>
    /// <param name="radius">Outer corner radius resolved from the active card layout</param>
    /// <param name="vertical">Whether the cards flow along the vertical axis</param>
    /// <param name="subtle">Whether to start with a shorter cue without spatial movement</param>
    internal void Play(Guid source, PanelMotionKind kind, Rect card, Rect viewport, Rect? preview, Rect? queue,
        Point anchor, double radius, bool vertical, bool subtle)
    {
        Source = source;
        _motion = (kind, card, viewport, preview, queue, anchor, radius, vertical);
        _accent = ResolvePanelColor("AccentBrush");
        _detail = ResolvePanelColor("ThemeDetailBrush");
        _started = _lastFrame = Clock.GetTimestamp();
        _durationMs = subtle ? 170 : kind == PanelMotionKind.Queue ? 440 : 320;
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
        var elapsed = Clock.GetElapsedTime(_started, now).TotalMilliseconds;
        if (!IsSimplified && Clock.GetElapsedTime(_lastFrame, now) > LateFrame)
        {
            // Bound the remaining acknowledgement rather than retroactively shortening the
            // whole animation. A slow first frame must not erase a still-current receipt.
            IsSimplified = true;
            _durationMs = Math.Min(_durationMs, elapsed + 150);
            _timer.Interval = SubtleFrameInterval;
        }

        _lastFrame = now;
        _progress = elapsed / _durationMs;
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
    /// <param name="e">Notification that the effects layer has left the visual tree</param>
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Stop();
        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>Paints accents above the final content, with no translation, clipping or opacity of the content itself.</summary>
    /// <param name="context">Drawing context for the current overlay frame</param>
    public override void Render(DrawingContext context)
    {
        if (!Source.HasValue)
        {
            return;
        }

        // Keep the edge readable during travel. A cubic ease-out used as opacity would
        // leave only one eighth of the light at the midpoint.
        var eased = SmoothStep(_progress);
        var fade = 1 - SmoothStep(Math.Max(0, (_progress - .38) / .62));
        if (_motion.Kind.HasFlag(PanelMotionKind.Selection))
        {
            using var viewport = context.PushClip(_motion.Viewport);
            DrawSelection(context, fade);
        }
        if (_motion.Preview is { } preview)
        {
            DrawPreviewReveal(
                context: context,
                preview: preview,
                eased: eased,
                fade: fade);
        }
        if (_motion.Queue is { } queue)
        {
            DrawQueueTransfer(context, queue, fade);
        }
    }

    /// <summary>Interpolates a unit interval with zero velocity at both ends.</summary>
    private static double SmoothStep(double t) => t * t * (3 - 2 * t);

    /// <summary>Fades a single accent outline without moving a stripe across the card or its contents.</summary>
    /// <param name="context">Drawing context clipped to the card viewport</param>
    /// <param name="fade">Remaining opacity of the temporary outline</param>
    private void DrawSelection(DrawingContext context, double fade)
    {
        var radius = Math.Max(0, _motion.Radius - 1);
        context.DrawRectangle(
            brush: null,
            pen: new ImmutablePen(Tinted(_accent, fade * (IsSimplified ? .4 : .62)), 2),
            rect: _motion.Card.Deflate(1),
            radiusX: radius,
            radiusY: radius);
    }

    /// <summary>Reveals only an edge light, expanding from the selected card's position.</summary>
    /// <param name="context">Drawing context for the preview outline and edge light</param>
    /// <param name="preview">Preview rectangle in effects-layer coordinates</param>
    /// <param name="eased">Eased progress controlling how far the light has spread along the edge</param>
    /// <param name="fade">Remaining opacity applied to the outline and light</param>
    private void DrawPreviewReveal(DrawingContext context, Rect preview, double eased, double fade)
    {
        var fromSide = preview.X >= _motion.Card.Right - 2;
        var edgeStart = fromSide ? preview.Top + 8 : preview.Left + 8;
        var edgeEnd = fromSide ? preview.Bottom - 8 : preview.Right - 8;
        var center = Math.Clamp(fromSide ? _motion.Anchor.Y : _motion.Anchor.X, edgeStart, Math.Max(edgeStart, edgeEnd));
        var growth = IsSimplified ? 1 : .08 + .92 * (1 - (1 - eased) * (1 - eased));
        var start = center + (edgeStart - center) * growth;
        var end = center + (edgeEnd - center) * growth;
        context.DrawRectangle(
            brush: null,
            pen: new ImmutablePen(Tinted(_accent, fade * .6), 2),
            rect: preview.Deflate(2),
            radiusX: 10,
            radiusY: 10);
        context.DrawLine(new ImmutablePen(Tinted(_accent, fade * .42), 1.5, lineCap: PenLineCap.Round),
            fromSide ? new Point(preview.Left + 3, start) : new Point(start, preview.Top + 3),
            fromSide ? new Point(preview.Left + 3, end) : new Point(end, preview.Top + 3));
    }

    /// <summary>Links the queue command to the tab, with stationary endpoint flashes in the quiet mode.</summary>
    /// <param name="context">Drawing context for the source cue, travel trail, and tab outline</param>
    /// <param name="queue">Queue tab rectangle in effects-layer coordinates</param>
    /// <param name="fade">Remaining opacity for the source cue and the simplified destination flash</param>
    private void DrawQueueTransfer(DrawingContext context, Rect queue, double fade)
    {
        if (!IsSimplified && _motion.Vertical)
        {
            // Partial vertical scrolling can bring text right up to the viewport edge.
            // Let the queue underline open into the arrival outline within the tab instead.
            var half = Math.Max(0, queue.Width / 2 - 7) * SmoothStep(Math.Min(1, _progress / .6));
            var center = new Point(queue.Center.X, queue.Bottom - 2);
            var offset = new Vector(half, 0);
            context.DrawLine(new ImmutablePen(Tinted(_detail, fade), 2.5, lineCap: PenLineCap.Round),
                center - offset, center + offset);
        }
        else if (!IsSimplified)
        {
            // Run along the seam between the header and the list. A direct flight from the
            // button would cross the text of neighbouring clips and the other tab labels.
            var seam = _motion.Viewport.Top + 7;
            var start = new Point(_motion.Anchor.X, seam);
            var end = new Point(queue.Center.X, Math.Min(seam, Math.Max(queue.Bottom + 8, seam - 9)));
            var progress = Math.Min(1, _progress / .74);
            for (var index = 3; index >= 0; index--)
            {
                var sample = SmoothStep(Math.Max(0, progress - index * .032));
                var point = start + (end - start) * sample;
                var radius = 6 - index * 1.4;
                var alpha = (1 - index * .23) * (1 - SmoothStep(Math.Max(0, (_progress - .7) / .3)));
                if (index == 0)
                {
                    context.DrawEllipse(Tinted(_detail, alpha * .21), null, point, 10, 10);
                    if (ThemeGlyph.QueueEmblem(ThemeScene.Resolve(ActualThemeVariant)) is { } emblem)
                    {
                        var pose = Matrix.CreateTranslation(-12, -12) * Matrix.CreateScale(.78, .78) *
                            Matrix.CreateRotation(Math.Sin(sample * Math.PI) * .22) * Matrix.CreateTranslation(point.X, point.Y);
                        using var turn = context.PushTransform(pose);
                        context.DrawGeometry(null, new ImmutablePen(Tinted(_detail, alpha), 2, lineCap: PenLineCap.Round), emblem);
                        continue;
                    }
                }
                context.DrawEllipse(Tinted(_detail, alpha), null, point, radius, radius);
            }
        }

        var ring = IsSimplified ? 9 : 9 + 6 * SmoothStep(_progress);
        var arrival = IsSimplified ? fade : SmoothStep(Math.Max(0, 1 - Math.Abs(_progress - .74) / .26));
        context.DrawEllipse(
            brush: null,
            pen: new ImmutablePen(Tinted(_detail, fade), 1.5),
            center: _motion.Anchor,
            radiusX: ring,
            radiusY: ring);
        if (arrival > 0)
        {
            context.DrawRectangle(
                brush: null,
                pen: new ImmutablePen(Tinted(_detail, arrival * 0.9), 2),
                rect: queue.Deflate(2),
                radiusX: 7,
                radiusY: 7);
        }
    }

    /// <summary>Reads the current palette's solid accent without introducing a second color palette.</summary>
    /// <param name="key">Theme resource key for the solid brush to sample</param>
    /// <returns>The solid brush color from the resolved palette, or transparent if the resource is missing or not a solid brush</returns>
    private Color ResolvePanelColor(string key) =>
        this.TryFindResource(key, ActualThemeVariant, out var value) && value is ISolidColorBrush brush
            ? brush.Color : Colors.Transparent;

    /// <summary>Applies frame opacity to a theme color without changing target controls.</summary>
    /// <param name="color">Theme color used by the decoration</param>
    /// <param name="opacity">Opacity the brush applies to the current frame</param>
    /// <returns>A brush with the supplied color and frame opacity</returns>
    private static ImmutableSolidColorBrush Tinted(Color color, double opacity) => new(color, opacity);
}
