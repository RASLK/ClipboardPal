using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using ClipboardPal.Platform;

namespace ClipboardPal;

internal partial class ScreenshotOverlayWindow
{
    private const string LoupeRedactionClass = "redaction";
    private Task _loupeLoad = Task.CompletedTask;
    private Bitmap? _loupeBitmap;
    private Size _loupeViewport;
    private Point? _loupePointer;
    private bool? _loupeResizeAim;
    private TopLevel? _loupeHost;
    private Screens? _loupeScreens;

    /// <summary>Registers the toggle, pointer tracking and geometry invalidation for the optional loupe.</summary>
    private void ConfigureLoupe()
    {
        SetCommandLabel(LoupeToggle, "shot.loupe");
        UpdateLoupeHelp();
        LoupeToggle.IsCheckedChanged += LoupeToggle_Changed;
        Surface.AddHandler(PointerMovedEvent, TrackLoupePointer, RoutingStrategies.Tunnel, handledEventsToo: true);
        Surface.PointerExited += (_, _) =>
        {
            _loupePointer = null;
            _loupeResizeAim = null;
            LoupeFrame.IsVisible = false;
        };
        AttachedToVisualTree += (_, _) =>
        {
            _loupeHost = TopLevel.GetTopLevel(this);
            _loupeScreens = _loupeHost?.Screens;
            if (_loupeScreens is not null)
            {
                _loupeScreens.Changed += LoupeGeometryChanged;
            }
            if (_loupeHost is not null)
            {
                _loupeHost.ScalingChanged += LoupeGeometryChanged;
            }
            if (_loupeHost is WindowBase desktop)
            {
                desktop.PositionChanged += LoupeGeometryChanged;
            }
        };
        DetachedFromVisualTree += (_, _) =>
        {
            if (_loupeScreens is not null)
            {
                _loupeScreens.Changed -= LoupeGeometryChanged;
            }
            if (_loupeHost is not null)
            {
                _loupeHost.ScalingChanged -= LoupeGeometryChanged;
            }
            if (_loupeHost is WindowBase desktop)
            {
                desktop.PositionChanged -= LoupeGeometryChanged;
            }
            _loupeScreens = null;
            _loupeHost = null;
            ResetLoupe();
        };
    }

    /// <summary>Discards the active magnifier when screen metrics or the host's scaling change.</summary>
    private void LoupeGeometryChanged(object? sender, EventArgs e)
    {
        ResetLoupe();
        UpdateLoupeHelp(CurrentCaptureDisplay() is null ? "shot.loupe.geometry" : null);
    }

    /// <summary>Returns the explanation for a mode or source that cannot be magnified safely.</summary>
    private string? LoupeIssue()
    {
        if (_activeTool != ScreenshotTool.Select)
        {
            return "shot.loupe.select";
        }
        if (AnnotationLayer.Children.Any(annotation => annotation.Classes.Contains(LoupeRedactionClass)))
        {
            return "shot.loupe.redaction";
        }
        if (_frozen is not { } png || !FrozenFrame.IsVisible || IsCroppedFrame || _frameError)
        {
            return "shot.loupe.frozen";
        }
        if (_initialCaptureDisplay is null)
        {
            return "shot.loupe.geometry";
        }

        return CaptureLoupe.Supports(LoupePixelSize(png)) ? null : "shot.loupe.image";
    }

    /// <summary>Reads the original frame size without decoding its pixel data.</summary>
    private static PixelSize LoupePixelSize(byte[] png)
    {
        var (width, height) = PlatformScreenCaptureService.ReadPngSize(png);
        return new PixelSize(width, height);
    }

    /// <summary>Uses the shared command help for mouse, keyboard and accessibility users.</summary>
    private void UpdateLoupeHelp(string? issue = null) =>
        AutomationProperties.SetHelpText(LoupeToggle, _l10n[issue ?? LoupeIssue() ?? "shot.loupe.hint"]);

    /// <summary>Starts a decode only after explicit activation and explains an unavailable source.</summary>
    private void LoupeToggle_Changed(object? sender, RoutedEventArgs e)
    {
        LoupeFrame.IsVisible = false;
        if (LoupeToggle.IsChecked != true)
        {
            LoupeImage.Present(null);
            _loupeBitmap?.Dispose();
            _loupeBitmap = null;
            _loupeResizeAim = null;
            return;
        }
        if (_finished)
        {
            ResetLoupe();
            return;
        }

        var issue = !_frameChange.IsCompleted ? "shot.loupe.frozen" : LoupeIssue();
        if (issue is null && (Surface.Bounds.Width <= 0 || Surface.Bounds.Height <= 0 || CurrentCaptureDisplay() is null))
        {
            issue = "shot.loupe.geometry";
        }
        if (issue is not null)
        {
            ExplainLoupeIssue(issue);
            return;
        }

        DismissHint();
        UpdateLoupeHelp();
        _loupeViewport = ViewportSize;
        if (_loupeLoad.IsCompleted)
        {
            _loupeLoad = LoadLoupeAsync();
        }
    }

    /// <summary>Keeps at most one full-resolution decode in flight and drops superseded results.</summary>
    private async Task LoadLoupeAsync()
    {
        while (!_finished && LoupeToggle.IsChecked == true && _frozen is { } png)
        {
            var size = LoupePixelSize(png);
            Bitmap bitmap;
            try
            {
                bitmap = await Task.Run(() => DecodeLoupe(png, size), _shutdown.Token);
            }
            catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
            {
                return;
            }
            catch (Exception)
            {
                if (!ReferenceEquals(png, _frozen))
                {
                    continue;
                }
                if (!_finished && LoupeToggle.IsChecked == true)
                {
                    ExplainLoupeIssue("shot.loupe.image");
                }
                return;
            }

            if (_finished || LoupeToggle.IsChecked != true || !ReferenceEquals(png, _frozen))
            {
                bitmap.Dispose();
                continue;
            }
            if (ViewportSize != _loupeViewport || CurrentCaptureDisplay() is null)
            {
                bitmap.Dispose();
                ExplainLoupeIssue("shot.loupe.geometry");
                return;
            }

            _loupeBitmap = bitmap;
            RefreshLoupe();
            return;
        }
    }

    /// <summary>Decodes a bounded PNG once for use at native pixel resolution.</summary>
    private static Bitmap DecodeLoupe(byte[] png, PixelSize size)
    {
        if (!CaptureLoupe.Supports(size))
        {
            throw new InvalidDataException("The capture loupe image exceeds its allowed dimensions.");
        }
        using var stream = new MemoryStream(png, writable: false);
        var bitmap = new Bitmap(stream);
        if (bitmap.PixelSize != size)
        {
            bitmap.Dispose();
            throw new InvalidDataException("The capture loupe image dimensions changed during decoding.");
        }
        return bitmap;
    }

    /// <summary>Releases the previous frame before changing source, mode or host visibility.</summary>
    private void ResetLoupe()
    {
        LoupeToggle.IsChecked = false;
        _loupePointer = null;
    }

    /// <summary>Leaves the toggle off and shows why it was unavailable.</summary>
    private void ExplainLoupeIssue(string issue)
    {
        ResetLoupe();
        UpdateLoupeHelp(issue);
        _hintOwner = LoupeToggle;
        ShowHint(LoupeToggle);
    }

    /// <summary>Remembers pointer motion without claiming input from selection, controls or sliders.</summary>
    private void TrackLoupePointer(object? sender, PointerEventArgs e)
    {
        if (LoupeToggle.IsChecked != true)
        {
            return;
        }

        _loupePointer = e.Pointer.Type == PointerType.Touch ? null : e.GetPosition(Surface);
        _loupeResizeAim = null;
        RefreshLoupe();
    }

    /// <summary>Shows the first or last included crop pixel after a directional move or resize.</summary>
    private void AimLoupeAtCrop(bool resize)
    {
        if (LoupeToggle.IsChecked == true)
        {
            _loupeResizeAim = resize;
            RefreshLoupe();
        }
    }

    /// <summary>Refreshes only the local view when the target changes and space remains outside the crop.</summary>
    private void RefreshLoupe()
    {
        if (LoupeToggle.IsChecked != true)
        {
            return;
        }
        if (_loupeViewport != ViewportSize)
        {
            ResetLoupe();
            return;
        }
        if (_loupeBitmap is not { } bitmap || _finished || HintCard.IsVisible ||
            PrecisionButton.Flyout?.IsOpen == true ||
            ExportOptions.Flyout?.IsOpen == true || RecordingOptions.Flyout?.IsOpen == true)
        {
            LoupeFrame.IsVisible = false;
            return;
        }

        ReadOnlySpan<Rect> controls = stackalloc Rect[]
        {
            CancelBounds, LoupeObstacle(StartGuide), LoupeObstacle(Toolbar), LoupeObstacle(SizeLabel)
        };
        var pointer = _loupePointer;
        var aim = pointer;
        PixelPoint? center;
        if (_loupeResizeAim is { } resize && _selection is { Width: > 0, Height: > 0 })
        {
            center = CaptureLoupe.CropCorner(_selection, _loupeViewport, bitmap.PixelSize, resize);
            aim = resize ? _selection.BottomRight : _selection.TopLeft;
        }
        else
        {
            center = aim is { } point && !CaptureLoupe.Overlaps(new Rect(point, new Size(1, 1)), controls)
                ? CaptureLoupe.PixelAt(point, _loupeViewport, bitmap.PixelSize)
                : null;
        }

        ReadOnlySpan<Rect> obstacles = stackalloc Rect[]
        {
            controls[0], controls[1], controls[2], controls[3], _selection
        };
        if (center is not { } pixel || aim is not { } target ||
            CaptureLoupe.Place(target, pointer, _loupeViewport, SafeTopInset, obstacles) is not { } location)
        {
            LoupeFrame.IsVisible = false;
            return;
        }

        Canvas.SetLeft(LoupeFrame, location.X);
        Canvas.SetTop(LoupeFrame, location.Y);
        LoupeImage.Present(bitmap, pixel);
        LoupeFrame.IsVisible = true;
    }

    /// <summary>Reads the upcoming canvas position even while a layout pass is pending.</summary>
    private static Rect LoupeObstacle(Control control) =>
        control.IsVisible ? new Rect(new Point(Canvas.GetLeft(control), Canvas.GetTop(control)), control.DesiredSize) : default;

    /// <summary>Shows the adjusted corner when the precision menu has fully closed.</summary>
    private void LoupeMenu_Closed(object? sender, EventArgs e) => RefreshLoupe();
}
