using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.VisualTree;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Platform;

namespace ClipboardPal;

/// <summary>
/// Shows interactive selection and annotation controls over a live or frozen desktop.
/// On confirmation the host hides before the capture is taken.
/// Selections use desktop points. The resulting image uses native-resolution pixels.
/// </summary>
internal partial class ScreenshotOverlayWindow : UserControl
{
    private enum Grip
    {
        None, NewSelection, Move,
        TopLeft, Top, TopRight, Right, BottomRight, Bottom, BottomLeft, Left
    }

    private enum ConfirmAction { Image, Text, ReviewText, ReviewRegions, File, FileAs, Record }

    private const double HandleSize = 10;
    private const double GrabTolerance = 7;

    private static readonly Color[] Palette =
    [
        Colors.Black,
        Colors.White,
        Color.FromRgb(0xFF, 0x3B, 0x30), // red
        Color.FromRgb(0xFF, 0x8A, 0x00), // orange
        Color.FromRgb(0xFF, 0xCC, 0x00), // yellow
        Color.FromRgb(0x34, 0xC7, 0x59), // green
        Color.FromRgb(0x4C, 0x8D, 0xFF), // blue
        Color.FromRgb(0xAF, 0x52, 0xDE)  // purple
    ];

    private readonly IScreenCaptureService _screenCapture;
    private readonly ILocalizationService _l10n;
    private readonly ScreenshotCaptureService _saveService;
    private readonly AppSettings _settings;
    private readonly IFeedbackOverlay _feedback;
    private readonly Rectangle[] _handles = new Rectangle[8];
    private readonly RectangleGeometry _annotationClip = new();
    private readonly Dictionary<RadioButton, (ScreenshotTool Tool, string Label)> _tools;
    private readonly List<RadioButton> _colorDots = [];
    private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _shutdown = new();
    private MacOverlayPanel? _macPanel;
    private Window? _desktopWindow;
    private IDisposable? _feedbackSuspension;

    private Rect _selection;
    private Grip _grip = Grip.None;
    private Point _dragOrigin;
    private Rect _selectionAtDragStart;
    private Size? _repeatedViewportAtDragStart;
    private Point? _toolbarPositionAtDragStart;
    private IPointer? _gesturePointer;
    private StandardCursorType? _cursorType;
    private Cursor? _gestureCursor;
    private Vector _toolbarOffset;
    private Point? _toolbarPosition;

    private ScreenshotTool _activeTool = ScreenshotTool.Select;
    private Color _strokeColor = Palette[2];
    private Color _markerColor = Palette[4];
    private double _strokeWidth = 4;
    private double _markerWidth = 18;
    private ScreenshotAnnotation? _preview;

    private bool _finished;

    /// <summary>Reports a failure before a screenshot reaches the clipboard service.</summary>
    public event Action<ScreenPoint?>? CaptureFailed;

    /// <summary>Indicates that the overlay no longer accepts screenshot commands.</summary>
    public event Action? InteractionEnded;

    /// <summary>Reports the first native show request, before any selection or retry, without claiming compositor timing.</summary>
    internal Action? HostShown { get; init; }

    internal bool IsRecognizingText { get; private set; }

    /// <summary>Binds one selection session to its capture, export, feedback and editing controls.</summary>
    /// <param name="screenCapture">Service supplying live and frozen screen pixels</param>
    /// <param name="l10n">Service supplying localized editor labels and guidance</param>
    /// <param name="saveService">Service handling screenshot and OCR output</param>
    /// <param name="settings">Settings supplying capture defaults and motion preferences</param>
    /// <param name="feedback">Feedback overlay suspended during capture and resumed for status messages</param>
    public ScreenshotOverlayWindow(
        IScreenCaptureService screenCapture,
        ILocalizationService l10n,
        ScreenshotCaptureService saveService,
        AppSettings settings,
        IFeedbackOverlay feedback)
        : this(
            screenCapture: screenCapture,
            l10n: l10n,
            saveService: saveService,
            settings: settings,
            feedback: feedback,
            mp4Path: () => Mp4Encoder.ConfiguredPath,
            writeMp4: RegionRecording.WriteMp4Async)
    {
    }

    /// <summary>Binds the editor to a recording writer and local opt-in path reader.</summary>
    /// <param name="screenCapture">Service supplying live and frozen screen pixels</param>
    /// <param name="l10n">Service supplying localized editor labels and guidance</param>
    /// <param name="saveService">Service handling screenshot and OCR output</param>
    /// <param name="settings">Settings supplying capture defaults and motion preferences</param>
    /// <param name="feedback">Feedback overlay suspended during capture and resumed for status messages</param>
    /// <param name="mp4Path">Reader returning the configured local encoder path, or null if unavailable</param>
    /// <param name="writeMp4">Writer used when exporting an MP4 recording</param>
    internal ScreenshotOverlayWindow(
        IScreenCaptureService screenCapture,
        ILocalizationService l10n,
        ScreenshotCaptureService saveService,
        AppSettings settings,
        IFeedbackOverlay feedback,
        Func<string?> mp4Path,
        Mp4RecordingWriter writeMp4)
    {
        InitializeComponent();
        _settings = settings;
        _mp4Path = mp4Path;
        _writeMp4 = writeMp4;
        // A null destination requests the picker. An empty path asks for a reusable folder on first export.
        _destination = settings.AskWhereToSave ? null : settings.ScreenshotFolder;
        Classes.Set("reduced", _settings.ReducePanelMotion);
        _screenCapture = screenCapture;
        _l10n = l10n;
        _tools = new()
        {
            [SelectButton] = (ScreenshotTool.Select, "shot.select"),
            [EditMarkButton] = (ScreenshotTool.EditObjects, "shot.editor.objects"),
            [PencilButton] = (ScreenshotTool.Pencil, "shot.pencil"),
            [ArrowButton] = (ScreenshotTool.Arrow, "shot.arrow"),
            [RectangleButton] = (ScreenshotTool.Rectangle, "shot.rectangle"),
            [EllipseButton] = (ScreenshotTool.Ellipse, "shot.ellipse"),
            [MarkerButton] = (ScreenshotTool.Marker, "shot.marker"),
            [RedactButton] = (ScreenshotTool.Redact, "shot.redact"),
            [NumberButton] = (ScreenshotTool.Number, "shot.number")
        };
        ApplyLocalization();
        ConfigureEditorGoals();
        ConfigureSelectionControls();
        ConfigureLoupe();
        AddHandler(
            routedEvent: PointerPressedEvent,
            handler: (_, _) => DismissHint(),
            routes: RoutingStrategies.Tunnel,
            handledEventsToo: true);
        DetachedFromVisualTree += (_, _) => DismissHint();
        ConfigureExportOptions();
        _saveService = saveService;
        _feedback = feedback;
        SelectButton.IsChecked = true;
        foreach (var button in _tools.Keys)
        {
            button.IsCheckedChanged += ToolChanged;
        }
        if (OperatingSystem.IsWindows())
        {
            // A fully transparent pixel in a layered HWND can pass clicks through to the desktop.
            Surface.Background = new SolidColorBrush(Color.FromArgb(
                a: 1,
                r: 0,
                g: 0,
                b: 0));
        }

        for (var i = 0; i < _handles.Length; i++)
        {
            var handle = new Rectangle
            {
                Width = HandleSize,
                Height = HandleSize,
                RadiusX = HandleSize / 2,
                RadiusY = HandleSize / 2,
                Fill = Brushes.White,
                Stroke = MarqueeOutline.Stroke,
                StrokeThickness = 1.5,
                UseLayoutRounding = false,
                IsHitTestVisible = false,
                IsVisible = false
            };
            _handles[i] = handle;
            Surface.Children.Add(handle);
        }

        AnnotationLayer.Clip = _annotationClip;
        BuildColorPalette();
        UpdateToolControls();
        WidthSlider.ValueChanged += WidthSlider_ValueChanged;
        UpdateHistoryButtons();
        AddHandler(KeyDownEvent, Window_KeyDown, RoutingStrategies.Tunnel);
        AddHandler(
            routedEvent: KeyUpEvent,
            handler: Window_KeyUp,
            routes: RoutingStrategies.Tunnel,
            handledEventsToo: true);
        DragHandle.PointerCaptureLost += (_, _) => _draggingToolbar = false;

        // Nested grids invalidate their ancestors on the next layout pass. Re-anchor using the final ink row height.
        Toolbar.SizeChanged += (_, _) =>
        {
            if (Toolbar.IsVisible && _gesturePointer is null && !_finished)
            {
                ApplyLayout();
                ShowToolbarIfSettled();
            }
        };
        Surface.PropertyChanged += (_, e) =>
        {
            if (e.Property == BoundsProperty)
            {
                // The selected region stays fixed when the host changes size, including
                // when the next sample reuses the already displayed bitmap.
                if (IsCroppedFrame)
                {
                    FrozenFrame.Margin = BurstFrameMargin;
                }
                ApplyLayout();
                if (_gesturePointer is null)
                {
                    ShowToolbarIfSettled();
                }
            }
        };
        Surface.PointerCaptureLost += (_, e) =>
        {
            if (e.Pointer == _gesturePointer)
            {
                EndGesture(commit: false);
            }
        };
    }

    /// <summary>Uses the nonactivating AppKit host on macOS and the desktop host elsewhere.</summary>
    public Task RunAsync() => RunAsync(OperatingSystem.IsMacOS() ? null : PlatformScreenCaptureService.DesktopPointerPositionAsync);

    /// <summary>Runs a single editor session with optional desktop pointer and display readers.</summary>
    /// <param name="desktopPointer">Optional desktop pointer reader for choosing the monitor, with null selecting the native host on macOS</param>
    /// <param name="desktopDisplay">Optional reader for desktop display identity and geometry</param>
    internal async Task RunAsync(Func<CancellationToken, ValueTask<PixelPoint?>>? desktopPointer,
        Func<Screen?, CaptureDisplay?>? desktopDisplay = null)
    {
        try
        {
            if (_finished)
            {
                return;
            }
            _readDesktopDisplay = desktopDisplay ?? DescribeDesktopDisplay;
            _feedbackSuspension = _feedback.SuspendForCapture();
            if (desktopPointer is null && OperatingSystem.IsMacOS())
            {
                var (frame, safeTop, display) = MacOverlayPanel.CaptureScreenAtPointer();
                _macCaptureFrame = frame;
                _initialCaptureDisplay = display;
                SafeTopInset = safeTop;
                var screen = MacOverlayPanel.ToCocoaFrame(frame);
                _display = new PixelRect(
                    x: (int)screen.X,
                    y: (int)screen.Y,
                    width: (int)screen.Width,
                    height: (int)screen.Height);
                _screenCount = 1;
            }
            else
            {
                var pointer = desktopPointer is null ? null : await desktopPointer(_shutdown.Token);
                if (_finished)
                {
                    return;
                }
                PrepareDesktopWindow(pointer);
            }

            var initial = PrepareFramesAsync();
            try
            {
                // Attach and style the editor while the capture provider reads the unobstructed display.
                // Nothing is ordered on-screen until the requested pixels are ready.
                if (OperatingSystem.IsMacOS() && _macCaptureFrame is { } frame)
                {
                    _macPanel = new MacOverlayPanel(this, frame, interactive: true);
                }
                else
                {
                    _desktopWindow!.Content = this;
                    _desktopWindow.ApplyTemplate();
                    _desktopWindow.Presenter?.ApplyTemplate();
                }
            }
            catch
            {
                // Drain the single in-flight read before releasing its owner. Preserve the host error.
                _shutdown.Cancel();
                await initial.ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);
                throw;
            }
            await initial;
            if (_finished)
            {
                return;
            }
            if (OperatingSystem.IsMacOS() && _macPanel is not null)
            {
                _macPanel.Show();
            }
            else
            {
                _desktopWindow!.Show();
                _desktopWindow.Activate();
                Focus();
            }

            HostShown?.Invoke();
            await _completion.Task;
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
        {
            // Shutdown can interrupt monitor lookup or the initial frozen capture.
        }
        catch (UnmappedDesktopCaptureException)
        {
            ResumeFeedback();
            _feedback.Flash(FeedbackKind.Failure, PointerAnchor, _l10n["screenshot.error.desktopGeometry"]);
        }
        catch (Exception) when (!_finished)
        {
            ResumeFeedback();
            CaptureFailed?.Invoke(PointerAnchor);
        }
        finally
        {
            try
            {
                if (OperatingSystem.IsMacOS())
                {
                    _macPanel?.Dispose();
                }
                _desktopWindow?.Close();
            }
            finally
            {
                try
                {
                    await _frameChange;
                    CloseBurstStrip();
                    await _stripCleanup;
                    ReleasePreview();
                    await _loupeLoad;
                    ResumeFeedback();
                }
                finally
                {
                    _feedbackSuspension = null;
                    _gestureCursor?.Dispose();
                    _completion.TrySetResult();
                    _shutdown.Dispose();
                    _closed.TrySetResult();
                }
            }
        }
    }

    /// <summary>Cancels remaining work and waits until native hosts and preview resources are released.</summary>
    internal Task StopAsync()
    {
        if (!_completion.Task.IsCompleted)
        {
            _shutdown.Cancel();
            CancelCapture();
        }
        return _closed.Task;
    }

    /// <summary>Chooses the monitor and sizes a borderless host without exposing it in a frozen capture.</summary>
    /// <param name="pointer">Desktop pixel position used to select the monitor, or null to use the primary display</param>
    private void PrepareDesktopWindow(PixelPoint? pointer)
    {
        var window = new Window
        {
            Title = "ClipboardPal",
            WindowStartupLocation = WindowStartupLocation.Manual,
            SystemDecorations = SystemDecorations.None,
            ExtendClientAreaToDecorationsHint = true,
            ExtendClientAreaTitleBarHeightHint = -1,
            ExtendClientAreaChromeHints = Avalonia.Platform.ExtendClientAreaChromeHints.NoChrome,
            ShowInTaskbar = false,
            TransparencyLevelHint = [WindowTransparencyLevel.Transparent],
            Background = Brushes.Transparent,
            Topmost = true
        };
        var primary = window.Screens.Primary ?? window.Screens.All.FirstOrDefault();
        var screen = pointer is { } position
            ? window.Screens.ScreenFromPoint(position) ?? primary
            : primary;
        var bounds = screen?.Bounds ?? new PixelRect(
            x: 0,
            y: 0,
            width: 1920,
            height: 1080);
        var scaling = screen?.Scaling ?? 1;
        window.Position = bounds.Position;
        window.Width = bounds.Width / scaling;
        window.Height = bounds.Height / scaling;
        window.Closed += (_, _) => CancelCapture();
        _desktopWindow = window;
        _display = bounds;
        _screenCount = window.Screens.All.Count;
        _initialCaptureDisplay = _readDesktopDisplay(screen);
    }

    private Size ViewportSize => new(Math.Max(1, Surface.Bounds.Width), Math.Max(1, Surface.Bounds.Height));

    /// <summary>Top edge obscured by the display housing, in local points. Only editor controls use this inset.</summary>
    internal double SafeTopInset { get; set; }

    private Rect CancelBounds => new(
        x: Canvas.GetLeft(LoupeToggle),
        y: Canvas.GetTop(CancelButton),
        width: Canvas.GetLeft(CancelButton) + CancelButton.Width - Canvas.GetLeft(LoupeToggle),
        height: CancelButton.Height);

    // ---- layout ---------------------------------------------------------

    /// <summary>Positions the marquee, dimension label and resize handles relative to the selected region.</summary>
    private void ApplyLayout()
    {
        CheckConstraintGrid();
        AnnotationLayer.Width = ViewportSize.Width;
        AnnotationLayer.Height = ViewportSize.Height;
        Shade.Width = ViewportSize.Width;
        Shade.Height = ViewportSize.Height;
        Shade.SetCrop(_selection);
        _annotationClip.Rect = _selection;
        UpdateMarkOutline();
        if (ClippedMarksNotice.IsVisible && new Rect(ViewportSize).Contains(_selection))
        {
            ClippedMarksNotice.IsVisible = false;
        }
        Canvas.SetLeft(CancelButton, Math.Max(0, ViewportSize.Width - CancelButton.Width - 12));
        Canvas.SetTop(CancelButton, SafeTopInset + 12);
        Canvas.SetLeft(LoupeToggle, Math.Max(0, Canvas.GetLeft(CancelButton) - LoupeToggle.Width - 6));
        Canvas.SetTop(LoupeToggle, Canvas.GetTop(CancelButton));

        var visible = _selection is { Width: > 0, Height: > 0 };
        StartGuide.IsVisible = !visible && _gesturePointer is null;
        if (StartGuide.IsVisible)
        {
            RepeatSelectionButton.IsVisible = FindLastSelection() is not null;
            StartGuide.MaxWidth = Math.Max(1, ViewportSize.Width - 24);
            GuideArt.IsVisible = ViewportSize.Width >= 620;
            FullScreenLabel.IsVisible = ViewportSize.Width >= 480 || RepeatSelectionButton.IsVisible;
            StartGuide.Measure(Size.Infinity);
            Canvas.SetLeft(StartGuide, (ViewportSize.Width - StartGuide.DesiredSize.Width) / 2);
            var guideTop = ViewportSize.Height < 430 ? ViewportSize.Height - StartGuide.DesiredSize.Height - 8 : 54;
            Canvas.SetTop(StartGuide, Math.Max(SafeTopInset + 12, guideTop));
        }
        MarqueeOutline.IsVisible = visible;
        Marquee.IsVisible = visible;
        SizeLabel.IsVisible = visible;

        if (!visible)
        {
            foreach (var handle in _handles)
                handle.IsVisible = false;
            Toolbar.IsVisible = false;
            RefreshLoupe();
            return;
        }

        Canvas.SetLeft(Marquee, _selection.X);
        Canvas.SetTop(Marquee, _selection.Y);
        Marquee.Width = _selection.Width;
        Marquee.Height = _selection.Height;
        Canvas.SetLeft(MarqueeOutline, _selection.X);
        Canvas.SetTop(MarqueeOutline, _selection.Y);
        MarqueeOutline.Width = _selection.Width;
        MarqueeOutline.Height = _selection.Height;

        var right = _selection.Right;
        var bottom = _selection.Bottom;
        var midX = _selection.X + _selection.Width / 2;
        var midY = _selection.Y + _selection.Height / 2;
        ReadOnlySpan<Point> spots = stackalloc Point[]
        {
            new Point(_selection.X, _selection.Y), new Point(midX, _selection.Y), new Point(right, _selection.Y),
            new Point(right, midY), new Point(right, bottom), new Point(midX, bottom),
            new Point(_selection.X, bottom), new Point(_selection.X, midY)
        };

        var showHandles = _activeTool == ScreenshotTool.Select && !IsCroppedFrame && _selectionConstraint?.IsFixed != true;
        for (var i = 0; i < _handles.Length; i++)
        {
            _handles[i].IsVisible = showHandles;
            Canvas.SetLeft(_handles[i], spots[i].X - HandleSize / 2);
            Canvas.SetTop(_handles[i], spots[i].Y - HandleSize / 2);
        }

        // Measure the new digits before positioning on the first frame and at a change of magnitude.
        SizeText.Text = FormatSelectionSize();
        SizeLabel.Measure(Size.Infinity);
        var (w, h) = SizeLabel.DesiredSize;
        var margin = SafeTopInset > 0 ? 12 : 4;
        var labelX = Math.Clamp(_selection.X, margin, Math.Max(margin, ViewportSize.Width - w - margin));
        var labelY = _selection.Y - h - 8;
        if (labelY < SafeTopInset + 4)
        {
            var inside = Math.Max(_selection.Y + 9, SafeTopInset + margin);
            labelY = Math.Min(inside, Math.Max(SafeTopInset + 4, ViewportSize.Height - h - 4));
        }
        if (labelY < Canvas.GetTop(CancelButton) + CancelButton.Height + 4)
        {
            labelX = Math.Min(labelX, Math.Max(4, CancelBounds.Left - w - 6));
        }
        Canvas.SetLeft(SizeLabel, labelX);
        Canvas.SetTop(SizeLabel, labelY);
        RefreshLoupe();
    }

    /// <summary>Shows commands only for a usable crop and avoids the fixed corner buttons.</summary>
    private void ShowToolbarIfSettled()
    {
        if (_selection is not { Width: >= 4, Height: >= 4 })
        {
            Toolbar.IsVisible = false;
            return;
        }

        Toolbar.Width = Math.Min(846, Math.Max(1, ViewportSize.Width - 8));
        bool compact = Toolbar.Width < 820 || ViewportSize.Height < 430;
        Toolbar.Classes.Set("compact", compact);
        Toolbar.Classes.Set("tiny", Toolbar.Width < 598);
        ArrangeEditorGoals();
        OpenBurstStripLabel.IsVisible = Toolbar.Width >= 420;
        CommandRows.Spacing = RecentBar.IsVisible ? 2 : 4;
        DismissHint();
        ArrangeInspector();
        ScreenshotGeometry.ShowToolbar(
            toolbar: Toolbar,
            selection: _selection,
            viewport: ViewportSize,
            reserved: CancelBounds,
            safeTop: SafeTopInset);
        // Open the ink controls away from the crop so the tools stay under the pointer.
        Grid.SetRow(MarkupInspector, _toolbarPosition is null && Canvas.GetTop(Toolbar) < _selection.Top ? 0 : 2);
        if (_toolbarPosition is { } position)
        {
            PositionToolbar(position);
        }
        else
        {
            AvoidLabelOverlap();
        }
        RefreshLoupe();
    }

    /// <summary>Only override Avalonia's normal placement on a display with a camera housing.</summary>
    /// <param name="sender">Flyout being opened and repositioned if necessary</param>
    /// <param name="e">Flyout opening event</param>
    private void CaptureMenu_Opening(object? sender, EventArgs e)
    {
        LoupeFrame.IsVisible = false;
        if (SafeTopInset > 0 && sender is Flyout menu)
        {
            menu.CustomPopupPlacementCallback = PlaceCaptureMenu;
            menu.Placement = PlacementMode.Custom;
        }
    }

    /// <summary>Place the measured menu outside the cutout. On short displays keep the trigger reachable beside it.</summary>
    /// <param name="popup">Placement request containing the target and measured flyout size</param>
    private void PlaceCaptureMenu(CustomPopupPlacement popup)
    {
        var target = popup.Target;
        if (target.TranslatePoint(default, Surface) is not { } origin)
        {
            return;
        }

        var button = new Rect(origin, target.Bounds.Size);
        var height = popup.PopupSize.Height;
        var top = SafeTopInset + 4;
        popup.ConstraintAdjustment = PopupPositionerConstraintAdjustment.SlideX | PopupPositionerConstraintAdjustment.SlideY;
        if (button.Top - top >= height)
        {
            popup.Anchor = PopupAnchor.Top;
            popup.Gravity = PopupGravity.Top;
        }
        else if (ViewportSize.Height - button.Bottom >= height)
        {
            popup.Anchor = PopupAnchor.Bottom;
            popup.Gravity = PopupGravity.Bottom;
        }
        else
        {
            var right = button.Center.X < ViewportSize.Width / 2;
            popup.Anchor = right ? PopupAnchor.Right : PopupAnchor.Left;
            popup.Gravity = right ? PopupGravity.Right : PopupGravity.Left;
            var y = Math.Clamp(button.Center.Y - height / 2, top, Math.Max(top, ViewportSize.Height - height));
            popup.Offset = new Point(0, y + height / 2 - button.Center.Y);
        }
    }

    /// <summary>Reserve the full display but leave confirmation to the selected output command.</summary>
    /// <param name="sender">Full-screen button that raised the event</param>
    /// <param name="e">Routed click event</param>
    private void FullScreen_Click(object? sender, RoutedEventArgs e)
    {
        if (!_finished && _gesturePointer is null)
        {
            _repeatedViewport = null;
            OpenSelection(new Rect(ViewportSize));
        }
    }

    /// <summary>Remember where the pointer landed so the floating toolbar does not jump on pickup.</summary>
    /// <param name="sender">Toolbar grip that raised the event</param>
    /// <param name="e">Pointer press used to test the left button and capture the pointer</param>
    private void DragHandle_Pressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(Surface).Properties.IsLeftButtonPressed && _gesturePointer is null)
        {
            _toolbarOffset = e.GetPosition(Surface) - Toolbar.Bounds.Position;
            _draggingToolbar = true;
            e.Pointer.Capture(DragHandle);
            e.Handled = true;
        }
    }

    /// <summary>Move the command surface independently of the crop and all recorded marks.</summary>
    /// <param name="sender">Toolbar grip that raised the event</param>
    /// <param name="e">Move event carrying the captured pointer's surface position</param>
    private void DragHandle_Moved(object? sender, PointerEventArgs e)
    {
        if (e.Pointer.Captured == DragHandle)
        {
            PositionToolbar(e.GetPosition(Surface) - _toolbarOffset);
            e.Handled = true;
        }
    }

    /// <summary>End toolbar movement even after releasing outside the grip.</summary>
    /// <param name="sender">Toolbar grip that raised the event</param>
    /// <param name="e">Release event carrying the final surface position</param>
    private void DragHandle_Released(object? sender, PointerReleasedEventArgs e)
    {
        if (e.Pointer.Captured == DragHandle)
        {
            PositionToolbar(e.GetPosition(Surface) - _toolbarOffset);
            e.Pointer.Capture(null);
            e.Handled = true;
        }
    }

    /// <summary>Keep the drag grip and cancel action available on small or resized displays.</summary>
    /// <param name="position">Requested position of the toolbar's top-left corner in editor coordinates</param>
    private void PositionToolbar(Point position)
    {
        var target = ScreenshotGeometry.ConstrainToolbar(
            preferred: position,
            viewport: ViewportSize,
            toolbar: Toolbar.DesiredSize,
            reserved: CancelBounds,
            safeTop: SafeTopInset);
        _toolbarPosition = target;
        Canvas.SetLeft(Toolbar, target.X);
        Canvas.SetTop(Toolbar, target.Y);
        AvoidLabelOverlap();
        RefreshLoupe();
    }

    /// <summary>Move the dimensions away from the toolbar when the toolbar has to sit above a crop.</summary>
    private void AvoidLabelOverlap()
    {
        var toolbar = new Rect(new Point(Canvas.GetLeft(Toolbar), Canvas.GetTop(Toolbar)), Toolbar.DesiredSize);
        var label = new Rect(new Point(Canvas.GetLeft(SizeLabel), Canvas.GetTop(SizeLabel)), SizeLabel.DesiredSize);
        if (toolbar.Intersects(label))
        {
            var y = toolbar.Top - label.Height - 6;
            y = y >= SafeTopInset + 4 ? y : toolbar.Bottom + 6;
            if (y < Canvas.GetTop(CancelButton) + CancelButton.Height + 4)
            {
                Canvas.SetLeft(SizeLabel, Math.Min(label.Left, Math.Max(4, CancelBounds.Left - label.Width - 6)));
            }
            Canvas.SetTop(SizeLabel, y);
        }
    }

    // ---- color palette ------------------------------------------------------

    /// <summary>Creates the stroke swatches once and records a separate color for the highlighter.</summary>
    private void BuildColorPalette()
    {
        foreach (var color in Palette)
        {
            var button = new RadioButton
            {
                Classes = { "ink" },
                Background = new SolidColorBrush(color),
                Foreground = color == Colors.Black || color == Palette[7] ? Brushes.White : Brushes.Black
            };
            var name = $"{_l10n["shot.color"]} #{color.R:X2}{color.G:X2}{color.B:X2}";
            AutomationProperties.SetName(button, name);
            RegisterHint(button);
            button.IsCheckedChanged += (_, _) =>
            {
                if (button.IsChecked != true)
                {
                    return;
                }
                if (_activeTool == ScreenshotTool.Marker)
                {
                    _markerColor = color;
                }
                else
                {
                    _strokeColor = color;
                }
            };
            _colorDots.Add(button);
            ColorPalette.Children.Add(button);
        }
    }

    /// <summary>Restore the active drawing tool's color without changing earlier marks.</summary>
    private void UpdateColorSelection()
    {
        var color = _activeTool == ScreenshotTool.Marker ? _markerColor : _strokeColor;
        _colorDots[Array.IndexOf(Palette, color)].IsChecked = true;
    }

    // ---- stroke width -----------------------------------------------------

    /// <summary>Updates the active drawing width without changing existing marks.</summary>
    /// <param name="sender">Stroke-width slider that raised the event</param>
    /// <param name="e">Value change containing the newly selected width</param>
    private void WidthSlider_ValueChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (_activeTool == ScreenshotTool.Marker)
        {
            _markerWidth = e.NewValue;
        }
        else
        {
            _strokeWidth = e.NewValue;
        }
        UpdateWidthDisplay();
    }

    /// <summary>Shows the current stroke size next to the width slider and in its toolbar preview.</summary>
    private void UpdateWidthDisplay()
    {
        WidthDot.Width = WidthDot.Height = Math.Min(16, 2 + WidthSlider.Value);
        WidthValueText.Text = $"{Math.Round(WidthSlider.Value)} px";
    }

    // ---- hit testing ------------------------------------------------------

    /// <summary>Classifies a pointer as a resize, move or new selection, preferring the nearest edge.</summary>
    /// <param name="p">Pointer position in surface coordinates</param>
    /// <returns>The resize grip, move grip or new-selection grip for the pointer position</returns>
    private Grip HitTest(Point p)
    {
        if (_selection is not { Width: > 0, Height: > 0 })
        {
            return Grip.NewSelection;
        }

        if (_selectionConstraint?.IsFixed == true)
        {
            return _selection.Contains(p) ? Grip.Move : Grip.NewSelection;
        }

        var topLeft = _selection.TopLeft;
        var bottomRight = _selection.BottomRight;
        var distLeft = Math.Abs(p.X - topLeft.X);
        var distRight = Math.Abs(p.X - bottomRight.X);
        var distTop = Math.Abs(p.Y - topLeft.Y);
        var distBottom = Math.Abs(p.Y - bottomRight.Y);
        var nearLeft = distLeft <= GrabTolerance;
        var nearRight = distRight <= GrabTolerance;
        var nearTop = distTop <= GrabTolerance;
        var nearBottom = distBottom <= GrabTolerance;

        // For small selections (height/width <= 2*GrabTolerance) the top/bottom or left/right
        // tolerance zones overlap, so both edges register as "near" at once. The checks below
        // always resolve ties in favor of top/left, which silently turns a drag meant for the
        // bottom (or a bottom corner) into a move of the top edge instead — visually this looks
        // like the whole selection creeping upward every time a small selection gets nudged.
        // Break the tie by picking whichever edge the pointer is actually closer to.
        if (nearTop && nearBottom)
        {
            if (distBottom < distTop)
            {
                nearTop = false;
            }
            else if (distTop < distBottom)
            {
                nearBottom = false;
            }
        }
        if (nearLeft && nearRight)
        {
            if (distRight < distLeft)
            {
                nearLeft = false;
            }
            else if (distLeft < distRight)
            {
                nearRight = false;
            }
        }

        var insideX = p.X >= topLeft.X - GrabTolerance && p.X <= bottomRight.X + GrabTolerance;
        var insideY = p.Y >= topLeft.Y - GrabTolerance && p.Y <= bottomRight.Y + GrabTolerance;

        if (nearLeft && nearTop)
        {
            return Grip.TopLeft;
        }
        if (nearRight && nearTop)
        {
            return Grip.TopRight;
        }
        if (nearRight && nearBottom)
        {
            return Grip.BottomRight;
        }
        if (nearLeft && nearBottom)
        {
            return Grip.BottomLeft;
        }
        if (nearTop && insideX)
        {
            return Grip.Top;
        }
        if (nearBottom && insideX)
        {
            return Grip.Bottom;
        }
        if (nearLeft && insideY)
        {
            return Grip.Left;
        }
        if (nearRight && insideY)
        {
            return Grip.Right;
        }

        return new Rect(topLeft, bottomRight).Contains(p) ? Grip.Move : Grip.NewSelection;
    }

    /// <summary>Moves only the edges owned by the active grip and normalizes crossed corners.</summary>
    /// <param name="start">Crop rectangle at the beginning of the drag</param>
    /// <param name="grip">Edge or corner affected by the drag</param>
    /// <param name="change">Pointer displacement from the start of the drag</param>
    /// <returns>The normalized crop rectangle after moving the affected edges within the viewport</returns>
    private Rect Resize(Rect start, Grip grip, Vector change)
    {
        var left = start.X;
        var top = start.Y;
        var right = start.Right;
        var bottom = start.Bottom;

        if (grip is Grip.TopLeft or Grip.Left or Grip.BottomLeft)
        {
            left += change.X;
        }
        if (grip is Grip.TopRight or Grip.Right or Grip.BottomRight)
        {
            right += change.X;
        }
        if (grip is Grip.TopLeft or Grip.Top or Grip.TopRight)
        {
            top += change.Y;
        }
        if (grip is Grip.BottomLeft or Grip.Bottom or Grip.BottomRight)
        {
            bottom += change.Y;
        }

        return ScreenshotGeometry.Normalize(Clamp(new Point(left, top)), Clamp(new Point(right, bottom)));
    }

    /// <summary>Restricts a drag point to the editor viewport.</summary>
    /// <param name="p">Point in surface coordinates that may lie outside the viewport</param>
    /// <returns>The point with each coordinate clamped to the viewport</returns>
    private Point Clamp(Point p) => new(
        Math.Clamp(p.X, 0, ViewportSize.Width),
        Math.Clamp(p.Y, 0, ViewportSize.Height));

    // ---- pointer input ------------------------------------------------------

    /// <summary>Captures the initiating pointer for one drawing or selection gesture.</summary>
    /// <param name="sender">Surface control delivering the routed event</param>
    /// <param name="e">Press event used to determine the gesture and capture its pointer</param>
    private void Surface_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var point = e.GetCurrentPoint(Surface);
        if (_finished || _retryableSavePending || _gesturePointer is not null || !point.Properties.IsLeftButtonPressed ||
            (_activeTool == ScreenshotTool.Select && (IsCroppedFrame || !_frameChange.IsCompleted)) ||
            e.Source is Visual source && (source == Toolbar || Toolbar.IsVisualAncestorOf(source) ||
                                          source == CancelButton || CancelButton.IsVisualAncestorOf(source) ||
                                          source == LoupeToggle || LoupeToggle.IsVisualAncestorOf(source) ||
                                          source == FullScreenButton || FullScreenButton.IsVisualAncestorOf(source) ||
                                          source == RepeatSelectionButton || RepeatSelectionButton.IsVisualAncestorOf(source)))
        {
            return;
        }

        TrackPointer(e);
        if (_activeTool == ScreenshotTool.EditObjects)
        {
            BeginMarkMove(point.Position);
            if (_movingMark is null)
            {
                Focus();
                e.Handled = true;
                return;
            }
        }
        else if (_activeTool != ScreenshotTool.Select)
        {
            if (!_selection.Contains(point.Position))
            {
                return;
            }
            var marker = _activeTool == ScreenshotTool.Marker;
            int? number = _activeTool == ScreenshotTool.Number
                ? NextMarkNumber()
                : null;
            _preview = new ScreenshotAnnotation(
                tool: _activeTool,
                start: point.Position,
                color: marker ? _markerColor : _strokeColor,
                width: marker ? _markerWidth : _strokeWidth,
                selection: _selection,
                number: number);
            _preview.Classes.Set(LoupeRedactionClass, _activeTool == ScreenshotTool.Redact);
            AnnotationLayer.Children.Add(_preview);
        }
        else
        {
            _grip = HitTest(point.Position);
            _dragOrigin = point.Position;
            _selectionAtDragStart = _selection;
            _repeatedViewportAtDragStart = _repeatedViewport;
            _toolbarPositionAtDragStart = _toolbarPosition;
            if (_grip == Grip.NewSelection)
            {
                _repeatedViewport = null;
                _toolbarPosition = null;
                Toolbar.Classes.Set("arriving", false);
                var start = Clamp(point.Position);
                _selection = _selectionConstraint is { IsFixed: true } locked
                    ? locked.Grid.Place(start, locked.Size) : new Rect(start, start);
                ApplyLayout();
            }
        }

        _gesturePointer = e.Pointer;
        StartGuide.IsVisible = false;
        Toolbar.IsVisible = false;
        e.Pointer.Capture(Surface);
        Focus();
        e.Handled = true;
    }


    /// <summary>
    /// Screen position of the pointer while the overlay is up. The confirmation flash lands here,
    /// because this window closes before the picture is saved or the text recognized.
    /// </summary>
    public ScreenPoint? PointerAnchor { get; private set; }

    /// <summary>Names editor commands for assistive technology and labels the active timing mode.</summary>
    private void ApplyLocalization()
    {
        foreach (var (button, tool) in _tools)
        {
            button.Tag = _l10n[tool.Tool switch
            {
                ScreenshotTool.Select => "shot.crop",
                ScreenshotTool.Pencil => "shot.pen",
                ScreenshotTool.Rectangle => "shot.box",
                ScreenshotTool.Ellipse => "shot.oval",
                ScreenshotTool.Marker => "shot.highlight",
                ScreenshotTool.Redact => "shot.cover",
                ScreenshotTool.Number => "shot.count",
                _ => tool.Label
            }];
            AutomationProperties.SetName(button, (string)button.Tag);
            AutomationProperties.SetHelpText(button, ToolHelp(tool.Tool));
            RegisterHint(button);
        }
        GuideTitle.Text = _l10n["shot.start"];
        GuideDismiss.Text = $"Esc · {_l10n["shot.dismiss"]}";
        FullScreenLabel.Text = _l10n["shot.full"];
        SetCommandLabel(FullScreenButton, "shot.full");
        AutomationProperties.SetName(DragHandle, _l10n["shot.dragbar"]);
        RegisterHint(DragHandle);
        RegisterHint(RecordButton);
        RecordLabel.Text = _l10n["shot.video"];
        CopyTextLabel.Text = _l10n["shot.text"];
        CopyLabel.Text = _l10n["shot.image"];
        FileLabel.Text = _l10n["shot.file"];
        DestinationHint.Text = DescribeFileDestination(_destination);
        SetCommandLabel(UndoButton, "shot.undo", OperatingSystem.IsMacOS() ? "⌘Z" : "Ctrl+Z");
        SetCommandLabel(RedoButton, "shot.redo", OperatingSystem.IsMacOS() ? "⌘⇧Z" : "Ctrl+Shift+Z");
        CopyShortcutLabel.Text = OperatingSystem.IsMacOS() ? "Esc" : "Ctrl+C";
        SetCommandLabel(CopyButton, "shot.copy", CopyShortcutLabel.Text);
        SetCommandLabel(CopyTextButton, "shot.copyText");
        SetCommandLabel(ReviewTextButton, "shot.ocr.review");
        SetCommandLabel(ReviewRegionsButton, "shot.ocr.zones.title");
        AutomationProperties.SetHelpText(ReviewRegionsButton, _l10n["shot.ocr.zones.tip"]);
        SetCommandLabel(SaveButton, "viewer.save", OperatingSystem.IsMacOS() ? "⌘S" : "Ctrl+S");
        SetCommandLabel(ExportOptions, "shot.export.once");
        SetCommandLabel(RecordingOptions, "shot.options");
        ModeLabel.Text = _l10n[_settings.ScreenshotTiming == ScreenshotTiming.Frozen ? "shot.atStart" : "shot.atSave"];
        GuideMode.Text = ModeLabel.Text;
        LiveRecordingSource.Text = _l10n["shot.live"];
        SetCommandLabel(CancelButton, "shot.cancel");
        InkLabel.Text = _l10n["shot.color"];
        StrokeLabel.Text = _l10n["shot.width"];
        AutomationProperties.SetName(WidthSlider, StrokeLabel.Text);
        var copyHelp = _l10n["shot.tip.picture"];
        AutomationProperties.SetHelpText(CopyButton,
            _settings.ScreenshotEscSavesOcrText ? $"{copyHelp} · {_l10n["shot.tip.esc"]}" : copyHelp);
        AutomationProperties.SetHelpText(CopyTextButton, _l10n["shot.tip.text"]);
        AutomationProperties.SetHelpText(SaveButton, DestinationHint.Text);
        AutomationProperties.SetHelpText(ExportOptions, _l10n["shot.tip.export"]);
        AutomationProperties.SetHelpText(RecordingOptions, _l10n["shot.tip.format"]);
    }

    /// <summary>Registers a single accessible description for keyboard and pointer users.</summary>
    /// <param name="button">Editor command button receiving accessibility metadata</param>
    /// <param name="key">Localization key for the accessible command name</param>
    /// <param name="shortcut">Platform-specific shortcut label when one is available</param>
    private void SetCommandLabel(Button button, string key, string? shortcut = null)
    {
        AutomationProperties.SetName(button, _l10n[key]);
        if (shortcut is not null)
        {
            AutomationProperties.SetAcceleratorKey(button, shortcut);
        }
        RegisterHint(button);
    }

    /// <summary>Records the desktop anchor for feedback shown after the editor closes.</summary>
    /// <param name="e">Event containing the current pointer position in the overlay</param>
    private void TrackPointer(PointerEventArgs e)
    {
        var screen = this.PointToScreen(e.GetPosition(this));
        PointerAnchor = new ScreenPoint(screen.X, screen.Y);
    }

    /// <summary>Tracks a drag in progress or updates the resize cursor without modifying the selection.</summary>
    /// <param name="sender">Surface control delivering the routed event</param>
    /// <param name="e">Move event carrying the pointer identity and position</param>
    private void Surface_PointerMoved(object? sender, PointerEventArgs e)
    {
        TrackPointer(e);
        var position = e.GetPosition(Surface);
        if (_gesturePointer is null)
        {
            UpdateCursor(position);
            return;
        }

        if (e.Pointer != _gesturePointer)
        {
            return;
        }

        UpdateGesture(position);
        e.Handled = true;
    }

    /// <summary>Applies the latest pointer position relative to the geometry at drag start.</summary>
    /// <param name="point">Latest pointer position in surface coordinates</param>
    /// <param name="final">Whether this update supplies the final sample to an annotation preview</param>
    private void UpdateGesture(Point point, bool final = false)
    {
        if (_preview is not null)
        {
            _preview.Update(Clamp(point), final);
            return;
        }

        if (_movingMark is { } mark)
        {
            MoveMark(mark, _markDragOffset, _markDragOffset + (point - _dragOrigin));
            return;
        }
        var current = Clamp(point);

        if (_selectionConstraint is { } locked)
        {
            _selection = ConstrainGesture(locked, current, point) ??
                (_grip == Grip.NewSelection ? default : _selection);
        }
        else if (_grip == Grip.NewSelection)
        {
            _selection = ScreenshotGeometry.Normalize(Clamp(_dragOrigin), current);
        }
        else if (_grip == Grip.Move)
        {
            var dx = current.X - _dragOrigin.X;
            var dy = current.Y - _dragOrigin.Y;
            var x = Math.Clamp(_selectionAtDragStart.X + dx, 0, Math.Max(0, ViewportSize.Width - _selectionAtDragStart.Width));
            var y = Math.Clamp(_selectionAtDragStart.Y + dy, 0, Math.Max(0, ViewportSize.Height - _selectionAtDragStart.Height));
            _selection = new Rect(
                x: x,
                y: y,
                width: _selectionAtDragStart.Width,
                height: _selectionAtDragStart.Height);
        }
        else
        {
            _selection = Resize(_selectionAtDragStart, _grip, point - _dragOrigin);
        }

        ApplyLayout();
    }

    /// <summary>Processes the last point and commits the gesture owned by this pointer.</summary>
    /// <param name="sender">Surface control delivering the routed event</param>
    /// <param name="e">Release event used to identify the gesture's pointer and final position</param>
    private void Surface_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.Pointer != _gesturePointer || e.InitialPressMouseButton != MouseButton.Left)
        {
            return;
        }

        TrackPointer(e);
        UpdateGesture(e.GetPosition(Surface), final: true);
        EndGesture();
        e.Handled = true;
    }

    /// <summary>Commits pointer releases and restores the original geometry when a gesture is interrupted.</summary>
    /// <param name="commit">Whether to keep valid changes instead of rolling back the active gesture</param>
    private void EndGesture(bool commit = true)
    {
        if (_gesturePointer is not { } pointer)
        {
            return;
        }
        _gesturePointer = null;
        var selecting = _grip == Grip.NewSelection;
        var adjusting = _grip != Grip.None;
        _grip = Grip.None;
        if (_preview is { } preview)
        {
            _preview = null;
            if (commit && preview.CanCommit)
            {
                RememberChange(new MarkChange(
                    Mark: preview,
                    Index: AnnotationLayer.Children.IndexOf(preview),
                    Before: null,
                    After: preview.Offset));
            }
            else
            {
                AnnotationLayer.Children.Remove(preview);
                UpdateHistoryButtons();
            }
        }
        EndMarkMove(commit);

        if (pointer.Captured == Surface)
        {
            pointer.Capture(null);
        }
        if (adjusting && !commit)
        {
            _selection = _selectionAtDragStart;
            _repeatedViewport = _repeatedViewportAtDragStart;
            _toolbarPosition = _toolbarPositionAtDragStart;
            ApplyLayout();
        }
        if (_burstFrames.Count > 0 && _selection != _burstSelection)
        {
            ClearBurst();
        }
        if (selecting && commit)
        {
            if (_selection is not { Width: >= 4, Height: >= 4 })
            {
                _selection = _selectionConstraint is null ? default : _selectionAtDragStart;
            }
            ApplyLayout();
            Toolbar.Classes.Set("arriving", true);
        }
        ShowToolbarIfSettled();
    }

    /// <summary>Maps the active edge or corner to its corresponding resize cursor.</summary>
    /// <param name="grip">Crop grip classified for the current pointer position</param>
    /// <returns>The cursor shape for that grip, with a crosshair for a new selection</returns>
    private static StandardCursorType HitTestCursor(Grip grip) => grip switch
    {
        Grip.Move => StandardCursorType.SizeAll,
        Grip.Top or Grip.Bottom => StandardCursorType.SizeNorthSouth,
        Grip.Left or Grip.Right => StandardCursorType.SizeWestEast,
        Grip.TopLeft or Grip.BottomRight => StandardCursorType.TopLeftCorner,
        Grip.TopRight or Grip.BottomLeft => StandardCursorType.TopRightCorner,
        _ => StandardCursorType.Cross
    };

    // ---- drawing tools ------------------------------------------------------

    /// <summary>Replaces the native cursor only when the requested shape changes.</summary>
    /// <param name="position">Pointer position in surface coordinates</param>
    private void UpdateCursor(Point position)
    {
        var type = _activeTool switch
        {
            ScreenshotTool.Select when !IsCroppedFrame => HitTestCursor(HitTest(position)),
            ScreenshotTool.EditObjects when HitMark(position) is not null => StandardCursorType.SizeAll,
            not (ScreenshotTool.Select or ScreenshotTool.EditObjects) when _selection.Contains(position) => StandardCursorType.Cross,
            _ => StandardCursorType.Arrow
        };
        if (_cursorType == type)
        {
            return;
        }

        _cursorType = type;
        var previous = _gestureCursor;
        Surface.Cursor = _gestureCursor = new Cursor(type);
        previous?.Dispose();
    }

    /// <summary>Only a positive radio choice changes tools. Repeated clicks keep the current tool.</summary>
    /// <param name="sender">Drawing tool radio button whose checked state changed</param>
    /// <param name="e">Routed checked-state change event</param>
    private void ToolChanged(object? sender, RoutedEventArgs e)
    {
        if (_goal != CaptureGoal.Markup || _restoringMarkupTool ||
            sender is not RadioButton { IsChecked: true } button || !_tools.TryGetValue(button, out var entry))
        {
            return;
        }

        EndGesture(commit: false);
        _activeTool = _markupTool = entry.Tool;
        SelectMark(null);
        if (_activeTool != ScreenshotTool.Select)
        {
            ResetLoupe();
        }
        UpdateLoupeHelp();
        UpdateToolControls();
        ApplyLayout();
        ShowToolbarIfSettled();
        if (_activeTool == ScreenshotTool.EditObjects)
        {
            Focus();
        }
    }

    /// <summary>Reflects the active tool in button states and disables irrelevant drawing options.</summary>
    private void UpdateToolControls()
    {
        var marker = _activeTool == ScreenshotTool.Marker;
        var width = marker ? _markerWidth : _strokeWidth;
        WidthSlider.Maximum = marker ? 36 : 12;
        WidthSlider.Value = width;
        UpdateWidthDisplay();
        UpdateColorSelection();
        InkControls.IsVisible = _activeTool is not (ScreenshotTool.Select or ScreenshotTool.EditObjects or ScreenshotTool.Redact);
        MarkupHint.IsVisible = !InkControls.IsVisible;
        DeleteMarkButton.IsVisible = _activeTool == ScreenshotTool.EditObjects;
        StrokeControls.IsVisible = _activeTool != ScreenshotTool.Number;
        PrecisionButton.IsEnabled = _activeTool == ScreenshotTool.Select && !IsCroppedFrame;
    }

    /// <summary>Keep controls available while removing redundant labels on narrow displays.</summary>
    private void ArrangeInspector()
    {
        var narrow = Toolbar.Width < 420;
        InkControls.Orientation = narrow ? Avalonia.Layout.Orientation.Vertical : Avalonia.Layout.Orientation.Horizontal;
        InkControls.Spacing = narrow ? 2 : 12;
        // Reserve a fixed slot for either guidance or ink controls, including when placement is edge-constrained.
        MarkupInspector.Height = narrow ? 76 : 42;
        InkLabel.IsVisible = StrokeLabel.IsVisible = Toolbar.Width >= 640;
    }

    // ---- finishing ------------------------------------------------------

    /// <summary>Publishes the annotated crop as a PNG on the clipboard.</summary>
    /// <param name="sender">Copy image button that raised the event</param>
    /// <param name="e">Routed click event</param>
    private async void Copy_Click(object? sender, RoutedEventArgs e) => await ConfirmAsync(ConfirmAction.Image);

    /// <summary>Requests OCR on the selected pixels and copies the recognized text.</summary>
    /// <param name="sender">Copy text button that raised the event</param>
    /// <param name="e">Routed click event</param>
    private async void CopyText_Click(object? sender, RoutedEventArgs e) => await ConfirmAsync(ConfirmAction.Text);

    /// <summary>Keeps the recognized text private until the user accepts the edited draft.</summary>
    /// <param name="sender">Review text button that raised the event</param>
    /// <param name="e">Routed click event</param>
    private async void ReviewText_Click(object? sender, RoutedEventArgs e) => await ConfirmAsync(ConfirmAction.ReviewText);

    /// <summary>Review selected parts of the final crop without first recognizing the entire screenshot.</summary>
    /// <param name="sender">Review regions button that raised the event</param>
    /// <param name="e">Routed click event</param>
    private async void ReviewRegions_Click(object? sender, RoutedEventArgs e) => await ConfirmAsync(ConfirmAction.ReviewRegions);

    /// <summary>Exports the selected frame using the displayed format and configured destination.</summary>
    /// <param name="sender">Save button that raised the event</param>
    /// <param name="e">Routed click event</param>
    private async void Save_Click(object? sender, RoutedEventArgs e) => await ConfirmAsync(ConfirmAction.File);

    /// <summary>Starts a time-limited animation of the selected region, including every annotation.</summary>
    /// <param name="sender">Record button that raised the event</param>
    /// <param name="e">Routed click event</param>
    private async void Record_Click(object? sender, RoutedEventArgs e) => await ConfirmAsync(ConfirmAction.Record);

    /// <summary>Leaves time to prepare the desktop before starting the selected recording duration.</summary>
    /// <param name="sender">Preparation command that raised the event</param>
    /// <param name="e">Routed click event</param>
    private async void PrepareRecording_Click(object? sender, RoutedEventArgs e) =>
        await ConfirmAsync(ConfirmAction.Record, prepareRecording: true);

    /// <summary>Discards this selection without a clipboard or file write.</summary>
    /// <param name="sender">Cancel button that raised the event</param>
    /// <param name="e">Routed click event</param>
    private void Cancel_Click(object? sender, RoutedEventArgs e) => CancelCapture();

    /// <summary>Ends an unfinished editor session and cancels acquisition of the frozen background.</summary>
    private void CancelCapture()
    {
        if (_finished)
        {
            return;
        }
        DismissHint();
        EndGesture(commit: false);
        _finished = true;
        ResetLoupe();
        try
        {
            InteractionEnded?.Invoke();
            _shutdown.Cancel();
        }
        finally
        {
            if (!_retryableSavePending)
            {
                _completion.TrySetResult();
            }
        }
    }

    // Keep the latch across activation changes. Losing a release can require one extra press,
    // whereas treating a held repeat as a fresh confirmation could replace another app's clipboard.
    private bool _escapeHeld;
    private bool _copyHeld;

    /// <summary>Do not turn an auto-repeat into an unintended clipboard write when a gesture or menu ends.</summary>
    /// <param name="sender">Control delivering the routed key event</param>
    /// <param name="e">Key release used to clear the matching shortcut latch</param>
    private void Window_KeyUp(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            _escapeHeld = false;
        }
        else if (e.Key == Key.C)
        {
            _copyHeld = false;
        }
    }

    /// <summary>Handles Escape and capture shortcuts while preserving input owned by child controls.</summary>
    /// <param name="sender">Control delivering the routed key event</param>
    /// <param name="e">Key press and modifiers used to select an editor shortcut</param>
    private async void Window_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (!_escapeHeld)
            {
                _escapeHeld = true;
                await HandleEscapeAsync();
            }
            return;
        }

        // Observe the press before checking the gesture or flyout. Its repeat can arrive
        // after that control has closed, while the same physical key is still held.
        if (e.Key == Key.C)
        {
            if (_copyHeld)
            {
                return;
            }
            _copyHeld = true;
        }

        if (_strip is not null || PrecisionButton.Flyout?.IsOpen == true)
        {
            return;
        }

        if (TryChooseGoal(e.Key, e.KeyModifiers) || IsFocused && TryEditMark(e.Key, e.KeyModifiers) ||
            (IsFocused || LoupeToggle.IsFocused) && TryNudgeSelection(e.Key, e.KeyModifiers))
        {
            e.Handled = true;
            return;
        }

        var shortcutModifier = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        if ((e.KeyModifiers & ~KeyModifiers.Shift) != shortcutModifier)
        {
            return;
        }

        var shift = (e.KeyModifiers & KeyModifiers.Shift) != 0;
        if (e.Key == Key.S)
        {
            e.Handled = true;
            await ConfirmAsync(shift ? ConfirmAction.FileAs : ConfirmAction.File);
        }
        else if (e.Key == Key.Z)
        {
            e.Handled = true;
            if (shift)
            {
                RedoAnnotation();
            }
            else
            {
                UndoAnnotation();
            }
        }
        else if (shortcutModifier == KeyModifiers.Control && e.Key == Key.Y && !shift)
        {
            e.Handled = true;
            RedoAnnotation();
        }
        else if (e.Key == Key.C && !shift && CanCopySelection(e.Source))
        {
            e.Handled = true;
            await ConfirmAsync(ConfirmAction.Image);
        }
    }

    /// <summary>Dismisses an open tool menu, cancels an empty region or saves one image with optional history OCR.</summary>
    public async Task HandleEscapeAsync()
    {
        if (IsPreparingRecording)
        {
            FinishRecording();
            return;
        }

        if (_finished)
        {
            return;
        }

        if (_strip is not null)
        {
            DismissBurstStrip();
            return;
        }
        if (IsTakingBurst)
        {
            FinishRecording();
            return;
        }
        if (CancelPendingFrame())
        {
            return;
        }
        if (RecordingOptions.Flyout is { IsOpen: true } recordingMenu)
        {
            recordingMenu.Hide();
            return;
        }
        if (ExportOptions.Flyout is { IsOpen: true } exportFlyout)
        {
            exportFlyout.Hide();
            return;
        }
        if (PrecisionButton.Flyout is { IsOpen: true } precisionFlyout)
        {
            precisionFlyout.Hide();
            return;
        }

        if (_gesturePointer is not null)
        {
            EndGesture(commit: false);
            return;
        }
        if (_retryableSavePending)
        {
            _stillExportCancellation?.Cancel();
            return;
        }
        if (_selection is not { Width: >= 4, Height: >= 4 })
        {
            CancelCapture();
            return;
        }

        await ConfirmAsync(ConfirmAction.Image, recognizeTextForHistory: _settings.ScreenshotEscSavesOcrText);
    }

    /// <summary>Never rasterize a clipped annotation layer over a larger source. Retain the selection for retry.</summary>
    /// <returns>True when there are no marks or the full crop fits both the viewport and annotation layer</returns>
    private bool PrepareAnnotationLayout()
    {
        // Flush a pending monitor resize before taking the geometry snapshot, never between the check and the picture.
        AnnotationLayer.UpdateLayout();
        if (AnnotationLayer.Children.Count == 0 ||
            (new Rect(ViewportSize).Contains(_selection) && new Rect(AnnotationLayer.Bounds.Size).Contains(_selection)))
        {
            ClippedMarksNotice.IsVisible = false;
            return true;
        }
        ClippedMarksNotice.Margin = new Thickness(
            left: 8,
            top: SafeTopInset + 8,
            right: 8,
            bottom: 8);
        ClippedMarksMessage.Text = _l10n["shot.selection.clippedMarks"];
        ClippedMarksNotice.IsVisible = true;
        return false;
    }

    /// <summary>Commits only the first confirmation and releases the session on every outcome.</summary>
    /// <param name="action">Requested output action for the current selection</param>
    /// <param name="recognizeTextForHistory">Whether to recognize image text for history</param>
    /// <param name="prepareRecording">Whether to run the preparation countdown before recording</param>
    private async Task ConfirmAsync(ConfirmAction action, bool recognizeTextForHistory = false, bool prepareRecording = false)
    {
        if (_strip is not null || _retryableSavePending || _gesturePointer is not null)
        {
            return;
        }
        // A later click can queue another decoder before the dispatcher resumes this confirmation.
        while (!_frameChange.IsCompleted)
        {
            await _frameChange;
        }
        if (_finished || _retryableSavePending || _strip is not null || _frameError || _gesturePointer is not null ||
            _selection is not { Width: >= 4, Height: >= 4 })
        {
            return;
        }
        if (action == ConfirmAction.Record)
        {
            UpdateRecordingOptions();
            if (!RecordButton.IsEnabled || !CanStartPrivateRecording() || !HasRecordingControls())
            {
                return;
            }
        }
        if (!PrepareAnnotationLayout())
        {
            return;
        }
        try
        {
            EnsureCaptureDisplay(usesLivePixels: action == ConfirmAction.Record || _frozen is null);
        }
        catch (CaptureDisplayChangedException)
        {
            AbortChangedDisplay();
            return;
        }
        DismissHint();
        if (action is ConfirmAction.File or ConfirmAction.FileAs or ConfirmAction.Text or ConfirmAction.ReviewText)
        {
            await TryStillExportAsync(action);
            return;
        }
        RememberConfirmedSelection();
        _finished = true;

        var anchor = PointerAnchor;
        var cancellationToken = _shutdown.Token;
        try
        {
            IsRecognizingText = action is ConfirmAction.Text or ConfirmAction.ReviewText or ConfirmAction.ReviewRegions;
            InteractionEnded?.Invoke();
            await CaptureSelectionAsync(
                action: action,
                recognizeText: recognizeTextForHistory,
                prepareRecording: prepareRecording,
                token: cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Shutdown or a fresh screenshot requested while text recognition was pending.
        }
        catch (CaptureDisplayChangedException)
        {
            AbortChangedDisplay();
        }
        catch (UnmappedDesktopCaptureException)
        {
            _feedback.Flash(FeedbackKind.Failure, anchor, _l10n["screenshot.error.desktopGeometry"]);
        }
        catch (RecordingWindowVisibleException)
        {
            ResumeFeedback();
            _feedback.Flash(FeedbackKind.Failure, anchor, _l10n["shot.record.privateWindow"]);
        }
        catch (Mp4EncodingException failure)
        {
            ResumeFeedback();
            var message = failure.Failure switch
            {
                Mp4EncodingFailure.MissingConfiguration => "shot.mp4.unavailable",
                Mp4EncodingFailure.StartFailed => "shot.mp4.startFailed",
                Mp4EncodingFailure.EncodingFailed => "shot.mp4.failed",
                _ => "shot.record.failed"
            };
            _feedback.Flash(FeedbackKind.Failure, anchor, _l10n[message]);
        }
        catch (Exception) when (action == ConfirmAction.Record)
        {
            ResumeFeedback();
            _feedback.Flash(FeedbackKind.Failure, anchor, _l10n["shot.record.failed"]);
        }
        catch (Exception)
        {
            CaptureFailed?.Invoke(anchor);
        }
        finally
        {
            IsRecognizingText = false;
            _completion.TrySetResult();
        }
    }
}
