using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using ClipboardPal.Core.Abstractions;

namespace ClipboardPal;

/// <summary>Shows two local images in selection order with a shared viewport and exact pixel results.</summary>
internal partial class ImageComparisonWindow : Window
{
    private static readonly TimeSpan LoadDeadline = TimeSpan.FromSeconds(30);
    private const double ZoomStep = 1.25;
    private const double MinimumZoom = 0.25;
    private const double MaximumZoom = 16;
    private const double KeyboardPan = 32;

    private readonly ILocalizationService _loc;
    private readonly Func<CancellationToken, Task<ImageComparisonOutput>> _load;
    private readonly Func<bool> _isCurrent;
    private CancellationTokenSource? _request;
    private ImageComparisonOutput? _result;
    private string _statusKey = "imageCompare.working";
    private bool _started;
    private bool _closed;
    private bool _invalidated;
    private double _zoom = 1;
    private Vector _offset;
    private IPointer? _panPointer;
    private Point _panStart;
    private Vector _panOffset;

    /// <summary>Creates a window that owns its decoded images until its sources expire or it closes.</summary>
    internal ImageComparisonWindow(ILocalizationService loc,
        Func<CancellationToken, Task<ImageComparisonOutput>> load, Func<bool> isCurrent)
    {
        _loc = loc;
        _load = load;
        _isCurrent = isCurrent;
        InitializeComponent();
        AddHandler(KeyDownEvent, Window_KeyDown, RoutingStrategies.Tunnel);
        ScalingChanged += Window_ScalingChanged;
        RefreshText();
    }

    /// <summary>Gets the request task, including disposal of any late result after cancellation.</summary>
    internal Task Loading { get; private set; } = Task.CompletedTask;

    /// <summary>Starts the single comparison when the window opens and makes dismissal keyboard accessible.</summary>
    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (_closed || _started)
        {
            return;
        }

        _started = true;
        _loc.LanguageChanged += RefreshText;
        Status.Focus();
        if (!_invalidated)
        {
            var request = new CancellationTokenSource(LoadDeadline);
            _request = request;
            Loading = LoadAsync(request);
        }
    }

    /// <summary>Clears the pair immediately when either selected source becomes unavailable.</summary>
    internal void InvalidateSource()
    {
        if (_closed || _invalidated)
        {
            return;
        }

        _invalidated = true;
        SetFailure("imageCompare.unavailable");
        _request?.Cancel();
        Status.Focus();
    }

    /// <summary>Cancels decoding and detaches the image controls before releasing their native bitmaps.</summary>
    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _loc.LanguageChanged -= RefreshText;
        ScalingChanged -= Window_ScalingChanged;
        _request?.Cancel();
        ReleaseResult();
        Status.Text = string.Empty;
        base.OnClosed(e);
    }

    /// <summary>Publishes only a current pair and observes the operation through completion after cancellation.</summary>
    private async Task LoadAsync(CancellationTokenSource request)
    {
        using (request)
        {
            var token = request.Token;
            Task<ImageComparisonOutput>? pending = null;
            ImageComparisonOutput? output = null;
            try
            {
                if (!_isCurrent())
                {
                    InvalidateSource();
                    return;
                }

                token.ThrowIfCancellationRequested();
                pending = _load(token);
                output = await pending.WaitAsync(token);
                pending = null;
                token.ThrowIfCancellationRequested();
                if (!_isCurrent())
                {
                    InvalidateSource();
                    return;
                }

                token.ThrowIfCancellationRequested();
                _result = output;
                output = null;
                ShowResult(_result);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                SetFailure("imageCompare.timeout");
            }
            catch (NotSupportedException)
            {
                SetFailure("imageCompare.format");
            }
            catch (ImageComparisonLimitException)
            {
                SetFailure("imageCompare.limit");
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException)
            {
                SetFailure("imageCompare.unavailable");
            }
            catch (Exception)
            {
                SetFailure("imageCompare.error");
            }
            finally
            {
                output?.Dispose();
                _request = null;
                if (pending is not null)
                {
                    await DisposeLateResultAsync(pending).ConfigureAwait(false);
                }
            }
        }
    }

    /// <summary>Retires an unclaimed result, including one returned by a decoder after the deadline.</summary>
    private static async Task DisposeLateResultAsync(Task<ImageComparisonOutput> pending)
    {
        try
        {
            using var unused = await pending.ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The window already handled this outcome. Observe the task even if it faults after cancellation.
        }
    }

    /// <summary>Displays the pair and exposes the difference map only when one was generated.</summary>
    private void ShowResult(ImageComparisonOutput result)
    {
        _statusKey = result.ChangedPixels switch
        {
            < 0 => "imageCompare.differentSize",
            0 => "imageCompare.equal",
            _ => "imageCompare.different"
        };
        FirstImage.Source = result.First;
        SecondImage.Source = result.Second;
        FirstViewport.IsEnabled = SecondViewport.IsEnabled = true;
        DifferenceToggle.IsVisible = result.Difference is not null;
        InteractionTools.IsVisible = GestureHint.IsVisible = true;
        RefreshStatus();
        LayoutViews();
    }

    /// <summary>Reports a failure without replacing the state of a closed or invalidated session.</summary>
    private void SetFailure(string key)
    {
        if (_closed)
        {
            return;
        }

        ReleaseResult();
        _statusKey = _invalidated ? "imageCompare.unavailable" : key;
        RefreshStatus();
    }

    /// <summary>Detaches all displayed bitmaps before disposing the owned result.</summary>
    private void ReleaseResult()
    {
        EndPan();
        FirstImage.Source = SecondImage.Source = null;
        FirstSize.Text = SecondSize.Text = ZoomText.Text = string.Empty;
        PreviewNote.IsVisible = DifferenceMarker.IsVisible = false;
        FirstViewport.IsEnabled = SecondViewport.IsEnabled = false;
        DifferenceToggle.IsChecked = false;
        DifferenceToggle.IsVisible = InteractionTools.IsVisible = GestureHint.IsVisible = false;
        var result = _result;
        _result = null;
        result?.Dispose();
    }

    /// <summary>Refreshes captions and keyboard guidance when the application language changes.</summary>
    private void RefreshText()
    {
        Title = _loc["imageCompare.start"];
        FirstHeader.Text = _loc["imageCompare.first"];
        CloseButton.Content = _loc["dialog.close"];
        FitButton.Content = _loc["imageCompare.fit"];
        ResetButton.Content = _loc["imageCompare.center"];
        DifferenceToggle.Content = _loc["imageCompare.difference"];
        PreviewNote.Text = _loc["imageCompare.reduced"];
        ToolTip.SetTip(CloseButton, $"{CloseButton.Content} (Esc)");
        ToolTip.SetTip(FitButton, $"{FitButton.Content} (F)");
        ToolTip.SetTip(ResetButton, $"{ResetButton.Content} (0)");
        ToolTip.SetTip(DifferenceToggle, _loc["imageCompare.legend"]);
        ToolTip.SetTip(ZoomText, _loc["imageCompare.zoom"]);
        SetZoomButtonLabel(ZoomInButton, "imageCompare.zoomIn", "+");
        SetZoomButtonLabel(ZoomOutButton, "imageCompare.zoomOut", "−");
        RefreshStatus();
        LayoutViews();
    }

    /// <summary>Gives the symbol-only zoom control a spoken label and a shortcut tooltip.</summary>
    private void SetZoomButtonLabel(Button button, string key, string shortcut)
    {
        var label = _loc[key];
        AutomationProperties.SetName(button, label);
        ToolTip.SetTip(button, $"{label} ({shortcut})");
    }

    /// <summary>Shows original dimensions and comparison statistics separately from the rendered previews.</summary>
    private void RefreshStatus()
    {
        var culture = CultureInfo.CurrentCulture;
        Status.Classes.Set("result", _statusKey is "imageCompare.equal" or "imageCompare.different");
        Status.Classes.Set("failure", _result is null && _statusKey != "imageCompare.working");
        var status = _loc[_statusKey];
        if (_result is { } result)
        {
            FirstSize.Text = string.Format(culture, _loc["imageCompare.size"], result.FirstWidth, result.FirstHeight);
            SecondSize.Text = string.Format(culture, _loc["imageCompare.size"], result.SecondWidth, result.SecondHeight);
            PreviewNote.IsVisible = result.First.PixelSize != new PixelSize(result.FirstWidth, result.FirstHeight) ||
                                    result.Second.PixelSize != new PixelSize(result.SecondWidth, result.SecondHeight);
            if (result.ChangedPixels >= 0)
            {
                var total = (long)result.FirstWidth * result.FirstHeight;
                var share = (decimal)result.ChangedPixels / total;
                var shareText = share.ToString(share is > 0 and < 0.0001m or > 0.9999m and < 1 ? "P6" : "P2", culture);
                status = string.Format(culture, status, result.ChangedPixels, total, shareText);
            }
        }

        Status.Text = status;
        AutomationProperties.SetName(FirstViewport, FirstHeader.Text);
        AutomationProperties.SetHelpText(FirstViewport, $"{FirstSize.Text}. {_loc["imageCompare.gestures"]}");
        RefreshSecondHeader();
    }

    /// <summary>Announces the second pane's current content and gives the map a key for its highlight color.</summary>
    private void RefreshSecondHeader()
    {
        var showingMap = DifferenceToggle.IsChecked == true;
        SecondHeader.Text = _loc[showingMap ? "imageCompare.secondDifference" : "imageCompare.second"];
        SecondHeader.Classes.Set("result", showingMap);
        var gestures = _loc["imageCompare.gestures"];
        var legend = _loc["imageCompare.legend"];
        GestureHint.Text = showingMap ? legend : gestures;
        AutomationProperties.SetName(SecondViewport, SecondHeader.Text);
        var help = $"{SecondSize.Text}. {gestures}";
        AutomationProperties.SetHelpText(SecondViewport, showingMap ? $"{help} {legend}" : help);
    }

    /// <summary>Fits both original coordinate spaces with one scale, then applies shared zoom and pan.</summary>
    private void LayoutViews()
    {
        if (_result is not { } result || FirstSurface.Bounds.Width <= 0 || FirstSurface.Bounds.Height <= 0 ||
            SecondSurface.Bounds.Width <= 0 || SecondSurface.Bounds.Height <= 0)
        {
            return;
        }

        var first = FirstSurface.Bounds.Size;
        var second = SecondSurface.Bounds.Size;
        var fit = Math.Min(1, Math.Min(
            Math.Min(first.Width / result.FirstWidth, first.Height / result.FirstHeight),
            Math.Min(second.Width / result.SecondWidth, second.Height / result.SecondHeight)));
        var scale = fit * _zoom;
        var firstPicture = new Size(result.FirstWidth * scale, result.FirstHeight * scale);
        var secondPicture = new Size(result.SecondWidth * scale, result.SecondHeight * scale);
        var maxX = Math.Max(0, Math.Max(firstPicture.Width - first.Width, secondPicture.Width - second.Width) / 2);
        var maxY = Math.Max(0, Math.Max(firstPicture.Height - first.Height, secondPicture.Height - second.Height) / 2);
        _offset = new Vector(Math.Clamp(_offset.X, -maxX, maxX), Math.Clamp(_offset.Y, -maxY, maxY));
        PlacePicture(FirstImage, firstPicture, first, _offset);
        PlacePicture(SecondImage, secondPicture, second, _offset);
        PositionDifferenceMarker(result, scale, second);
        ZoomText.Text = $"{_zoom.ToString("0.##", CultureInfo.CurrentCulture)}×";
        ZoomInButton.IsEnabled = _zoom < MaximumZoom;
        ZoomOutButton.IsEnabled = _zoom > MinimumZoom;
    }

    /// <summary>Positions one preview in its own clipped pane using the common offset.</summary>
    private static void PlacePicture(Image image, Size picture, Size viewport, Vector offset)
    {
        image.Width = picture.Width;
        image.Height = picture.Height;
        Canvas.SetLeft(image, (viewport.Width - picture.Width) / 2 + offset.X);
        Canvas.SetTop(image, (viewport.Height - picture.Height) / 2 + offset.Y);
    }

    /// <summary>Keeps the ring centered on the first changed source pixel when the map is reduced.</summary>
    private void PositionDifferenceMarker(ImageComparisonOutput result, double scale, Size viewport)
    {
        if (DifferenceToggle.IsChecked != true || result.FirstChange is not { } pixel || result.Difference is not { } map ||
            (scale * RenderScaling >= 1 && map.PixelSize == new PixelSize(result.SecondWidth, result.SecondHeight)))
        {
            DifferenceMarker.IsVisible = false;
            return;
        }

        var x = Canvas.GetLeft(SecondImage) + (pixel.X + 0.5) * scale;
        var y = Canvas.GetTop(SecondImage) + (pixel.Y + 0.5) * scale;
        Canvas.SetLeft(DifferenceMarker, x - DifferenceMarker.Width / 2);
        Canvas.SetTop(DifferenceMarker, y - DifferenceMarker.Height / 2);
        DifferenceMarker.IsVisible = x >= 0 && x < viewport.Width && y >= 0 && y < viewport.Height;
    }

    /// <summary>Magnifies both panes around the same point relative to each pane's center.</summary>
    private void ZoomBy(double factor, Vector anchor = default)
    {
        var adjusted = Math.Clamp(_zoom * factor, MinimumZoom, MaximumZoom);
        _offset = anchor + (_offset - anchor) * (adjusted / _zoom);
        _zoom = adjusted;
        LayoutViews();
    }

    /// <summary>Restores the centered scale that fits both original images.</summary>
    private void Fit()
    {
        _zoom = 1;
        Center();
    }

    /// <summary>Recenters both panes at their current magnification.</summary>
    private void Center()
    {
        _offset = default;
        LayoutViews();
    }

    /// <summary>Refits the shared base scale when either pane changes size.</summary>
    private void Viewport_SizeChanged(object? sender, SizeChangedEventArgs e) => LayoutViews();

    /// <summary>Rechecks display reduction when the window moves between display scales.</summary>
    private void Window_ScalingChanged(object? sender, EventArgs e) => LayoutViews();

    /// <summary>Zooms both previews around the corresponding position under the pointer.</summary>
    private void Viewport_PointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (_result is null || sender is not Border viewport || e.Delta.Y == 0)
        {
            return;
        }

        var center = new Point(viewport.Bounds.Width / 2, viewport.Bounds.Height / 2);
        ZoomBy(e.Delta.Y > 0 ? ZoomStep : 1 / ZoomStep, e.GetPosition(viewport) - center);
        e.Handled = true;
    }

    /// <summary>Captures a primary-button drag so it can pan beyond the originating preview.</summary>
    private void Viewport_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_result is null || _panPointer is not null || sender is not Border viewport ||
            !e.GetCurrentPoint(viewport).Properties.IsLeftButtonPressed)
        {
            return;
        }

        viewport.Focus(NavigationMethod.Pointer);
        _panPointer = e.Pointer;
        _panStart = e.GetPosition(viewport);
        _panOffset = _offset;
        e.Pointer.Capture(viewport);
        e.Handled = true;
    }

    /// <summary>Applies the same displacement to both panes for the duration of a drag.</summary>
    private void Viewport_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (!ReferenceEquals(_panPointer, e.Pointer) || sender is not Border viewport)
        {
            return;
        }

        _offset = _panOffset + (e.GetPosition(viewport) - _panStart);
        LayoutViews();
        e.Handled = true;
    }

    /// <summary>Ends the active pane drag when its captured pointer is released.</summary>
    private void Viewport_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (ReferenceEquals(_panPointer, e.Pointer) && e.InitialPressMouseButton == MouseButton.Left)
        {
            EndPan();
            e.Handled = true;
        }
    }

    /// <summary>Forgets the drag if another control or platform interaction takes pointer capture.</summary>
    private void Viewport_PointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (ReferenceEquals(_panPointer, e.Pointer))
        {
            _panPointer = null;
        }
    }

    /// <summary>Releases capture only when it still belongs to this comparison window.</summary>
    private void EndPan()
    {
        var pointer = _panPointer;
        _panPointer = null;
        if (pointer is not null && (pointer.Captured == FirstViewport || pointer.Captured == SecondViewport))
        {
            pointer.Capture(null);
        }
    }

    /// <summary>Zooms in around the center of the paired views.</summary>
    private void ZoomIn_Click(object? sender, RoutedEventArgs e) => ZoomBy(ZoomStep);

    /// <summary>Zooms out around the center of the paired views.</summary>
    private void ZoomOut_Click(object? sender, RoutedEventArgs e) => ZoomBy(1 / ZoomStep);

    /// <summary>Returns the pair to its centered fit scale.</summary>
    private void Fit_Click(object? sender, RoutedEventArgs e) => Fit();

    /// <summary>Centers both panes without changing the zoom level.</summary>
    private void Reset_Click(object? sender, RoutedEventArgs e) => Center();

    /// <summary>Switches the second pane between the original preview and its aligned difference map.</summary>
    private void Difference_Click(object? sender, RoutedEventArgs e)
    {
        if (_result is { Difference: { } difference } result)
        {
            DifferenceMarker.IsVisible = false;
            SecondImage.Source = DifferenceToggle.IsChecked == true ? difference : result.Second;
            RefreshSecondHeader();
            LayoutViews();
        }
    }

    /// <summary>Dismisses the comparison window.</summary>
    private void Close_Click(object? sender, RoutedEventArgs e) => Close();

    /// <summary>Supports dismissal, shared zoom, fit and keyboard movement of the focused pane.</summary>
    private void Window_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
            return;
        }

        if (_result is null || (e.KeyModifiers & ~KeyModifiers.Shift) != KeyModifiers.None)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.OemPlus or Key.Add:
                ZoomBy(ZoomStep);
                break;
            case Key.OemMinus or Key.Subtract:
                ZoomBy(1 / ZoomStep);
                break;
            case Key.F:
                Fit();
                break;
            case Key.D0 or Key.NumPad0:
                Center();
                break;
            default:
                e.Handled = PanFromKeyboard(e.Key);
                return;
        }

        e.Handled = true;
    }

    /// <summary>Moves the viewing position when either preview owns the keyboard focus.</summary>
    private bool PanFromKeyboard(Key key)
    {
        if (!FirstViewport.IsFocused && !SecondViewport.IsFocused)
        {
            return false;
        }

        var movement = key switch
        {
            Key.Left => new Vector(KeyboardPan, 0),
            Key.Right => new Vector(-KeyboardPan, 0),
            Key.Up => new Vector(0, KeyboardPan),
            Key.Down => new Vector(0, -KeyboardPan),
            _ => default
        };
        if (movement.Equals(default(Vector)))
        {
            return false;
        }

        _offset += movement;
        LayoutViews();
        return true;
    }
}
