using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Avalonia.Threading;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Platform;
using SkiaSharp;

namespace ClipboardPal;

internal partial class ScreenshotOverlayWindow
{
    private Rect? _macCaptureFrame;
    private CaptureDisplay? _initialCaptureDisplay;
    private Size? _repeatedViewport;
    private Func<Screen?, CaptureDisplay?> _readDesktopDisplay = DescribeDesktopDisplay;

    private sealed class CaptureDisplayChangedException : Exception;

    internal LastCaptureSelection? LastSelection { get; init; }

    /// <summary>Names the repeat action and exposes precision controls without expanding the toolbar.</summary>
    private void ConfigureSelectionControls()
    {
        RepeatSelectionButton.Content = _l10n["shot.selection.repeat"];
        SetCommandLabel(RepeatSelectionButton, "shot.selection.repeat");
        AutomationProperties.SetHelpText(RepeatSelectionButton, _l10n["shot.selection.repeat.hint"]);
        SetCommandLabel(PrecisionButton, "shot.selection.precision");
        AutomationProperties.SetHelpText(PrecisionButton, _l10n["shot.selection.precision.hint"]);
        AddPrecisionCommands(PreciseMove, "shot.selection.move", resize: false);
        AddPrecisionCommands(PreciseResize, "shot.selection.resize", resize: true);
        ConfigureConstraints();
    }

    /// <summary>Uses the same directional operations for pointer and keyboard input.</summary>
    /// <param name="row">Container populated with the label and four arrow commands</param>
    /// <param name="labelKey">Localization key for the visible row label and accessible command names</param>
    /// <param name="resize">Whether the commands resize the crop instead of moving it</param>
    private void AddPrecisionCommands(StackPanel row, string labelKey, bool resize)
    {
        var title = _l10n[labelKey];
        row.Children.Add(new TextBlock
        {
            Text = title,
            Width = 88,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            Margin = new Thickness(
                left: 0,
                top: 0,
                right: 5,
                bottom: 0)
        });
        foreach (var (arrow, direction, key) in new (string, string, Key)[]
        {
            ("←", "left", Key.Left), ("↑", "up", Key.Up), ("↓", "down", Key.Down), ("→", "right", Key.Right)
        })
        {
            var button = new Button { Content = arrow, MinWidth = 32, Width = 32 };
            button.Classes.Add("shot-command");
            AutomationProperties.SetName(button, $"{title} · {_l10n[$"shot.selection.{direction}"]}");
            button.Click += (_, _) => TryNudgeSelection(key, resize ? KeyModifiers.Shift : KeyModifiers.None);
            row.Children.Add(button);
        }
    }

    /// <summary>Restores only a rectangle. The current screenshot session keeps its own timing and pixels.</summary>
    /// <param name="sender">Repeat selection button that raised the event</param>
    /// <param name="e">Routed click event</param>
    private void RepeatSelection_Click(object? sender, RoutedEventArgs e)
    {
        if (_finished || _gesturePointer is not null || _selection.Width > 0)
        {
            return;
        }
        if (FindLastSelection() is not { } region)
        {
            ApplyLayout();
            return;
        }

        _repeatedViewport = ViewportSize;
        OpenSelection(region);
    }

    /// <summary>Opens a usable crop and places focus on the work surface for directional adjustment.</summary>
    /// <param name="region">Rectangle in surface coordinates to use as the new crop</param>
    private void OpenSelection(Rect region)
    {
        SetConstraint(null);
        _selection = region;
        ApplyLayout();
        ShowToolbarIfSettled();
        Toolbar.Classes.Set("arriving", true);
        Focus();
    }

    /// <summary>Looks up previous geometry only while the original display is available.</summary>
    /// <returns>The remembered crop matched to the current display and viewport, or null when it cannot be reused</returns>
    private Rect? FindLastSelection() =>
        LastSelection is { } last && CurrentCaptureDisplay() is { } display
            ? last.Find(display, ViewportSize)
            : null;

    /// <summary>Remembers the area when the editor accepts a confirmation.</summary>
    private void RememberConfirmedSelection()
    {
        if (LastSelection is null)
        {
            return;
        }

        if (CurrentCaptureDisplay() is { } display)
        {
            LastSelection.Remember(display, ViewportSize, _selection);
        }
        else
        {
            LastSelection.Forget();
        }
    }

    /// <summary>Requires the original display for a restored or locked crop and new reads of a known display.</summary>
    /// <param name="usesLivePixels">Whether the operation will read new desktop pixels</param>
    /// <param name="viewport">Expected viewport to compare against the current geometry when supplied</param>
    private void EnsureCaptureDisplay(bool usesLivePixels, Size? viewport = null)
    {
        if (_initialCaptureDisplay is null || (!usesLivePixels && _repeatedViewport is null && _selectionConstraint is null))
        {
            return;
        }

        var currentViewport = ViewportSize;
        if (CurrentCaptureDisplay() is null ||
            viewport is { } expected && currentViewport != expected ||
            _repeatedViewport is { } restored && currentViewport != restored ||
            _selectionConstraint is { } locked && currentViewport != locked.Grid.Viewport)
        {
            throw new CaptureDisplayChangedException();
        }
    }

    /// <summary>Ends the capture session and explains why its current output was discarded.</summary>
    private void AbortChangedDisplay()
    {
        CancelCapture();
        ResumeFeedback();
        _feedback.Flash(FeedbackKind.Failure, PointerAnchor, _l10n["shot.selection.displayChanged"]);
    }

    /// <summary>Checks privacy and geometry surrounding each live read, including captures without display identity.</summary>
    /// <param name="area">Capture area to read and revalidate</param>
    /// <param name="annotations">Vector marks to composite into the frame, or null for unmodified pixels</param>
    /// <param name="token">Token that cancels the read and validation</param>
    /// <returns>PNG bytes for the selected area once the privacy and display checks pass</returns>
    private async Task<byte[]> ReadLiveAreaAsync(CaptureArea area, SKPicture? annotations, CancellationToken token)
    {
        var observation = await Dispatcher.UIThread.InvokeAsync(() =>
        {
            EnsurePrivateLiveRead(area);
            return new RecordingWindowObservation(IsOtherVisibleAppWindow);
        }, DispatcherPriority.Send, token);
        bool readCompleted = false;
        try
        {
            var png = await area.ReadAsync(
                source: _screenCapture,
                frozen: null,
                annotations: annotations,
                token: token).ConfigureAwait(false);
            readCompleted = true;
            return png;
        }
        finally
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                observation.Dispose();
                if (readCompleted || !token.IsCancellationRequested)
                {
                    token.ThrowIfCancellationRequested();
                    EnsurePrivateLiveRead(area, observation.WindowAppeared);
                }
            }, DispatcherPriority.Send);
        }
    }

    /// <summary>Validates identity, bounds and scale again when the known geometry is about to be reused.</summary>
    /// <returns>The original display description if identity and geometry still match, or null otherwise</returns>
    private CaptureDisplay? CurrentCaptureDisplay()
    {
        if (_initialCaptureDisplay is not { } initial)
        {
            return null;
        }

        if (OperatingSystem.IsMacOS() && _macCaptureFrame is { } frame)
        {
            return MacOverlayPanel.CaptureDisplayAt(frame.Center) == initial ? initial : null;
        }

        if (_desktopWindow is not { } desktop || desktop.RenderScaling != initial.Scaling ||
            desktop.Position != _display.Position ||
            desktop.IsVisible && Surface.PointToScreen(default) != _display.Position)
        {
            return null;
        }
        var screens = desktop.Screens;
        var current = desktop.IsVisible ? screens.ScreenFromWindow(desktop) : screens.ScreenFromBounds(_display);
        return _readDesktopDisplay(current) == initial ? initial : null;
    }

    /// <summary>Requires a native display identifier before remembering a desktop crop.</summary>
    /// <param name="screen">Avalonia screen to identify through its native platform handle</param>
    /// <returns>Native display identity, bounds, scale and orientation, or null when the identity cannot be established</returns>
    internal static CaptureDisplay? DescribeDesktopDisplay(Screen? screen)
    {
        if (screen is null || !double.IsFinite(screen.Scaling) || screen.Scaling <= 0 ||
            screen.TryGetPlatformHandle() is not { Handle: not 0 } handle || handle.HandleDescriptor is not { } kind)
        {
            return null;
        }

        var bounds = screen.Bounds;
        var geometry = new Rect(
            x: bounds.X,
            y: bounds.Y,
            width: bounds.Width,
            height: bounds.Height);
        return new CaptureDisplay(
            Kind: kind,
            Id: handle.Handle,
            Bounds: geometry,
            Scaling: screen.Scaling,
            Orientation: screen.CurrentOrientation);
    }

    /// <summary>Moves the crop or its lower-right edge when selection owns the input.</summary>
    /// <param name="key">Arrow key selecting the nudge direction</param>
    /// <param name="modifiers">Active modifiers, with Shift requesting a resize</param>
    /// <returns>True when the arrow command is handled, even at a boundary where the crop cannot change</returns>
    private bool TryNudgeSelection(Key key, KeyModifiers modifiers)
    {
        if (_finished || _gesturePointer is not null || _activeTool != ScreenshotTool.Select || IsCroppedFrame ||
            !_frameChange.IsCompleted || _selection is not { Width: >= 4, Height: >= 4 } ||
            modifiers is not (KeyModifiers.None or KeyModifiers.Shift))
        {
            return false;
        }

        var (x, y) = key switch
        {
            Key.Left => (-1, 0),
            Key.Right => (1, 0),
            Key.Up => (0, -1),
            Key.Down => (0, 1),
            _ => (0, 0)
        };
        if (x == 0 && y == 0)
        {
            return false;
        }

        var viewport = ViewportSize;
        var resize = modifiers == KeyModifiers.Shift;
        var region = _selectionConstraint is { } locked
            ? locked.Grid.Nudge(
                region: _selection,
                x: x,
                y: y,
                resize: resize,
                ratio: locked.Ratio)
            : CaptureSelection.Nudge(
                region: _selection,
                viewport: viewport,
                scaling: SelectionScaling(viewport),
                x: x,
                y: y,
                resize: resize);
        if (region != _selection)
        {
            _selection = region;
            if (_burstFrames.Count > 0 && _selection != _burstSelection)
            {
                ClearBurst();
            }
            if (resize && PrecisionButton.Flyout?.IsOpen == true && GetConstraintGrid() is { } source)
            {
                UpdateConstraintDraftSize(source.Grid);
            }
            ApplyLayout();
            ShowToolbarIfSettled();
            AimLoupeAtCrop(resize);
        }
        return true;
    }

    /// <summary>Matches the original frozen bitmap's crop transform, including on Retina.</summary>
    /// <param name="viewport">Viewport dimensions in editor coordinates</param>
    /// <returns>The number of source pixels per editor unit on each axis for the current capture source</returns>
    private Vector SelectionScaling(Size viewport)
    {
        if (_frozen is { } png && PlatformScreenCaptureService.ReadPngSize(png) is { Width: > 0, Height: > 0 } size)
        {
            return new Vector(size.Width / viewport.Width, size.Height / viewport.Height);
        }

        // The live macOS region command accepts whole desktop points.
        var scale = _desktopWindow?.RenderScaling ?? 1;
        return new Vector(scale, scale);
    }

    /// <summary>Labels the source pixel size where it is known and the live capture units elsewhere.</summary>
    /// <returns>Localized crop dimensions and units for the current frame source</returns>
    private string FormatSelectionSize()
    {
        if (_frozen is { } png && PlatformScreenCaptureService.ReadPngSize(png) is { Width: > 0, Height: > 0 } size)
        {
            if (IsCroppedFrame)
            {
                return string.Format(_l10n["shot.selection.size.pixels"], size.Width, size.Height);
            }

            var scaleX = size.Width / ViewportSize.Width;
            var scaleY = size.Height / ViewportSize.Height;
            var left = Math.Clamp(Math.Round(_selection.Left * scaleX), 0, size.Width);
            var right = Math.Clamp(Math.Round(_selection.Right * scaleX), 0, size.Width);
            var top = Math.Clamp(Math.Round(_selection.Top * scaleY), 0, size.Height);
            var bottom = Math.Clamp(Math.Round(_selection.Bottom * scaleY), 0, size.Height);
            return string.Format(_l10n["shot.selection.size.pixels"], right - left, bottom - top);
        }

        var region = TopLevel.GetTopLevel(Surface) is null
            ? ScreenshotGeometry.RoundRegion(_selection)
            : CurrentArea().DesktopRegion;
        var unit = _desktopWindow is null ? "shot.selection.size.points" : "shot.selection.size.screenPixels";
        return string.Format(_l10n[unit], region.Width, region.Height);
    }
}
