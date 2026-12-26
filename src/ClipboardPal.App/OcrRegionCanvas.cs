using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;

namespace ClipboardPal;

/// <summary>Frames ordered source-pixel regions over a shared OCR preview.</summary>
public sealed partial class OcrRegionCanvas : Control
{
    private const double MaxZoom = 16;
    private Bitmap? _preview;
    private PixelSize _sourceSize;
    private PixelRect[] _regions = [];
    private int _selected = -1;
    private Point _viewCenter;
    private Gesture? _gesture;
    private PixelRect? _draft;
    private IPointer? _secondTouch;
    private Point _firstPosition;
    private Point _secondPosition;
    private bool _addingFrame;

    internal double Zoom { get; private set; } = 1;
    internal event Action? ZoomChanged;
    internal event Action<PixelRect>? RegionAdded;
    internal event Action<int>? RegionSelected;
    internal event Action<int, PixelRect>? RegionChanged;
    internal event Action? RemoveRequested;

    /// <summary>Enables keyboard editing and clips zoomed content at the viewport edge.</summary>
    public OcrRegionCanvas()
    {
        Focusable = true;
        ClipToBounds = true;
        LostFocus += (_, _) => _addingFrame = false;
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
    }

    /// <summary>Borrows the preview until the session ends and defines geometry in original PNG pixels.</summary>
    internal void Begin(Bitmap preview, PixelSize sourceSize)
    {
        Reset();
        _preview = preview;
        _sourceSize = sourceSize;
        Fit();
    }

    /// <summary>Accepts the owner's current geometry and invalidates a gesture if its region changed.</summary>
    internal void SetRegions(IReadOnlyList<PixelRect> regions, int selected)
    {
        _regions = regions.ToArray();
        _selected = selected >= 0 && selected < _regions.Length ? selected : -1;
        if (_gesture is { Index: >= 0 } gesture &&
            (gesture.Index != _selected || _regions[gesture.Index] != gesture.Original))
        {
            CancelGesture();
        }
        InvalidateVisual();
    }

    /// <summary>Releases capture and discards the borrowed bitmap reference.</summary>
    internal void End()
    {
        Reset();
        ApplyView(1, default);
    }

    /// <summary>Zooms around the center of the viewport.</summary>
    internal void ZoomBy(double factor) => ZoomAt(factor, ViewportCenter);

    /// <summary>Centers and fits the entire image in the current viewport.</summary>
    internal void Fit()
    {
        CancelGesture();
        ApplyView(1, ImageCenter);
    }

    /// <summary>Discards the pending geometry or restores the viewport before a cancelled pan.</summary>
    internal bool CancelGesture()
    {
        if (_gesture is not { } gesture)
        {
            return false;
        }
        ReleaseGesture(gesture);
        if (gesture.Grip == Grip.Pan)
        {
            ApplyView(Zoom, gesture.ViewCenter);
        }
        return true;
    }

    /// <summary>Clears the session without disposing the caller's bitmap.</summary>
    private void Reset()
    {
        CancelGesture();
        _addingFrame = false;
        _preview = null;
        _sourceSize = default;
        _regions = [];
        _selected = -1;
    }

    /// <summary>Cancels a gesture whose coordinate space or input availability changed.</summary>
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BoundsProperty)
        {
            CancelGesture();
            if (FitScale > 0)
            {
                ApplyView(Zoom, _viewCenter);
            }
        }
        else if (change.Property == IsEffectivelyEnabledProperty && !IsEffectivelyEnabled)
        {
            CancelGesture();
        }
    }

    /// <summary>Cleans up input and removes the borrowed source when the viewport is detached.</summary>
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        End();
        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>Starts a crop gesture or a two-finger pan over the image.</summary>
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!IsEffectivelyEnabled || FitScale <= 0)
        {
            return;
        }

        var point = e.GetCurrentPoint(this);
        var touch = e.Pointer.Type == PointerType.Touch;
        if (_gesture is { } active)
        {
            if (touch && active.Pointer.Type == PointerType.Touch && _secondTouch is null &&
                e.Pointer != active.Pointer)
            {
                _secondTouch = e.Pointer;
                _secondPosition = point.Position;
                _draft = null;
                _gesture = new Gesture(active.Pointer, Grip.Pan, -1, default, TouchMidpoint, _viewCenter,
                    PointerUpdateKind.Other);
                e.Pointer.Capture(this);
                InvalidateVisual();
                e.PreventGestureRecognition();
                e.Handled = true;
            }
            return;
        }

        var kind = point.Properties.PointerUpdateKind;
        var grip = Grip.None;
        var index = -1;
        if (kind is PointerUpdateKind.MiddleButtonPressed or PointerUpdateKind.RightButtonPressed)
        {
            if (Zoom > 1)
            {
                grip = Grip.Pan;
            }
        }
        else if (touch || kind == PointerUpdateKind.LeftButtonPressed)
        {
            (grip, index) = HitTest(point.Position, (e.KeyModifiers & KeyModifiers.Shift) != 0, touch);
            if (touch && grip == Grip.None)
            {
                grip = Grip.Pan;
            }
        }
        if (grip == Grip.None)
        {
            return;
        }

        Focus();
        _firstPosition = point.Position;
        _gesture = new Gesture(e.Pointer, grip, index, index < 0 ? default : _regions[index], point.Position,
            _viewCenter, kind);
        e.Pointer.Capture(this);
        if (index >= 0 && index != _selected)
        {
            RegionSelected?.Invoke(index);
        }
        if (!touch && _gesture is not null)
        {
            Cursor = CursorFor(grip);
        }
        e.PreventGestureRecognition();
        e.Handled = true;
    }

    /// <summary>Previews the drag without sending interim crop coordinates to the owner.</summary>
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_gesture is { } gesture)
        {
            if (UpdateGesture(gesture, e.Pointer, e.GetPosition(this)))
            {
                e.PreventGestureRecognition();
                e.Handled = true;
            }
        }
        else if (IsEffectivelyEnabled && FitScale > 0 && e.Pointer.Type == PointerType.Mouse)
        {
            var (grip, _) = HitTest(e.GetPosition(this), (e.KeyModifiers & KeyModifiers.Shift) != 0, false);
            Cursor = CursorFor(grip);
        }
    }

    /// <summary>Commits the final coordinates once the gesture's triggering button or touch is released.</summary>
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_gesture is not { } gesture || (e.Pointer != gesture.Pointer && e.Pointer != _secondTouch) ||
            (e.Pointer.Type != PointerType.Touch && !EndsGesture(gesture.Button, e.Properties.PointerUpdateKind)))
        {
            return;
        }

        UpdateGesture(gesture, e.Pointer, e.GetPosition(this));
        var proposed = _draft;
        ReleaseGesture(gesture);
        if (proposed is { } region)
        {
            if (gesture.Grip == Grip.Create)
            {
                RegionAdded?.Invoke(region);
            }
            else if (region != gesture.Original)
            {
                RegionChanged?.Invoke(gesture.Index, region);
            }
        }
        e.PreventGestureRecognition();
        e.Handled = true;
    }

    /// <summary>Discards pending geometry if another control takes either pointer.</summary>
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_gesture is { } gesture && (e.Pointer == gesture.Pointer || e.Pointer == _secondTouch))
        {
            CancelGesture();
        }
    }

    /// <summary>Restores the default cursor when the pointer leaves an inactive viewport.</summary>
    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_gesture is null)
        {
            Cursor = null;
        }
    }

    /// <summary>Scales around the pixel underneath the cursor.</summary>
    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (IsEffectivelyEnabled && FitScale > 0 && e.Delta.Y != 0)
        {
            ZoomAt(Math.Pow(1.25, e.Delta.Y), e.GetPosition(this));
            e.Handled = true;
        }
    }

    /// <summary>Applies pixel-sized edits to the selected region and lets Escape abandon a drag.</summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || !IsEffectivelyEnabled)
        {
            return;
        }
        if (e.Key == Key.Escape && CancelGesture())
        {
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Space && e.KeyModifiers == KeyModifiers.None)
        {
            // Insert on release so auto-repeat cannot fill the list.
            _addingFrame = _gesture is null;
            e.Handled = true;
            return;
        }
        if (_gesture is not null || _selected < 0 || (e.KeyModifiers & ~(KeyModifiers.Alt | KeyModifiers.Shift)) != 0)
        {
            return;
        }
        if ((e.Key is Key.Delete or Key.Back) && e.KeyModifiers == KeyModifiers.None)
        {
            RemoveRequested?.Invoke();
            e.Handled = true;
            return;
        }

        var (dx, dy) = e.Key switch
        {
            Key.Left => (-1, 0), Key.Right => (1, 0), Key.Up => (0, -1), Key.Down => (0, 1), _ => (0, 0)
        };
        if (dx == 0 && dy == 0)
        {
            return;
        }
        var original = _regions[_selected];
        var step = (e.KeyModifiers & KeyModifiers.Alt) != 0 ? 10 : 1;
        dx *= step;
        dy *= step;
        var region = (e.KeyModifiers & KeyModifiers.Shift) != 0
            ? Resize(original, dx, dy, Grip.Right | Grip.Bottom)
            : Move(original, dx, dy);
        if (region != original)
        {
            RegionChanged?.Invoke(_selected, region);
        }
        e.Handled = true;
    }

    /// <summary>Offer one adjustable frame per keystroke, including before the first pointer gesture.</summary>
    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (e.Key == Key.Space && _addingFrame)
        {
            _addingFrame = false;
            if (!e.Handled && e.KeyModifiers == KeyModifiers.None)
            {
                e.Handled = true;
                AddFrame();
            }
        }
    }

    /// <summary>Offer an unused box from a two-column reading grid in the visible part of the screenshot.</summary>
    internal void AddFrame()
    {
        if (!IsEffectivelyEnabled || FitScale <= 0 || _gesture is not null)
        {
            return;
        }
        Focus();
        var frame = ImageFrame();
        var visible = frame.Intersect(Viewport);
        if (Crop(Unproject(visible.TopLeft, frame), Unproject(visible.BottomRight, frame)) is not { } pixels)
        {
            return;
        }
        int width = Math.Max(OcrRegionPlan.MinimumSide, pixels.Width * 2 / 5);
        int height = Math.Max(OcrRegionPlan.MinimumSide, pixels.Height / 5);
        for (int i = 0; i < OcrRegionPlan.Limit; i++)
        {
            int x = pixels.X + pixels.Width * (1 + 2 * (i % 2)) / 4 - width / 2;
            int y = pixels.Y + pixels.Height * (1 + 2 * (i / 2)) / 8 - height / 2;
            var bounds = new PixelRect(Math.Clamp(x, 0, Math.Max(0, _sourceSize.Width - width)),
                Math.Clamp(y, 0, Math.Max(0, _sourceSize.Height - height)), width, height);
            if (!_regions.Contains(bounds))
            {
                RegionAdded?.Invoke(bounds);
                return;
            }
        }
        // The owner explains a duplicate on a tiny image, or the eight-region limit.
        RegionAdded?.Invoke(_regions[0]);
    }

    /// <summary>Accepts input only from the pointers that own the current gesture.</summary>
    private bool UpdateGesture(Gesture gesture, IPointer pointer, Point position)
    {
        if (pointer == gesture.Pointer)
        {
            _firstPosition = position;
        }
        else if (pointer == _secondTouch)
        {
            _secondPosition = position;
        }
        else
        {
            return false;
        }

        if (gesture.Grip == Grip.Pan)
        {
            if (Zoom > 1)
            {
                var target = _secondTouch is null ? position : TouchMidpoint;
                ApplyView(Zoom, gesture.ViewCenter - (target - gesture.Origin) / (FitScale * Zoom));
            }
        }
        else
        {
            _draft = ProposeRegion(gesture, position);
            InvalidateVisual();
        }
        return true;
    }

    /// <summary>Clears transient state before releasing the pointer to avoid reentrant capture cancellation.</summary>
    private void ReleaseGesture(Gesture gesture)
    {
        var secondTouch = _secondTouch;
        _secondTouch = null;
        _gesture = null;
        _draft = null;
        Cursor = null;
        if (gesture.Pointer.Captured == this)
        {
            gesture.Pointer.Capture(null);
        }
        if (secondTouch is not null && secondTouch.Captured == this)
        {
            secondTouch.Capture(null);
        }
        InvalidateVisual();
    }

    /// <summary>Prevents release of another mouse button from committing a running gesture.</summary>
    private static bool EndsGesture(PointerUpdateKind button, PointerUpdateKind release) => button switch
    {
        PointerUpdateKind.MiddleButtonPressed => release == PointerUpdateKind.MiddleButtonReleased,
        PointerUpdateKind.RightButtonPressed => release == PointerUpdateKind.RightButtonReleased,
        _ => release == PointerUpdateKind.LeftButtonReleased
    };

    private Point TouchMidpoint => new((_firstPosition.X + _secondPosition.X) / 2,
        (_firstPosition.Y + _secondPosition.Y) / 2);

    /// <summary>Stores input ownership and the initial coordinates used by the drag.</summary>
    private sealed record Gesture(IPointer Pointer, Grip Grip, int Index, PixelRect Original, Point Origin,
        Point ViewCenter, PointerUpdateKind Button);
}
