using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using ClipboardPal.Core.Abstractions;

namespace ClipboardPal.Platform;

/// <summary>Hosts interactive capture controls outside the selected region without requesting focus.</summary>
internal sealed class RecordingIndicator : IDisposable
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(80) };
    private readonly Stopwatch _clock = new();
    private readonly RecordingCountdownView _view;
    private readonly TimeSpan _duration;
    private readonly RecordingSession? _session;
    private Window? _window;
    private MacOverlayPanel? _panel;

    /// <summary>Displays the countdown in free space or leaves the capture shortcut and tray available.</summary>
    /// <param name="area">The captured region and display geometry used to position the controls</param>
    /// <param name="seconds">The countdown duration in seconds when no session clock is supplied</param>
    /// <param name="text">The localization service for the displayed controls</param>
    /// <param name="stop">The action that finishes the capture and keeps its output</param>
    /// <param name="discard">The action that cancels the capture</param>
    /// <param name="burst">Whether to show still-burst controls</param>
    /// <param name="preparing">Whether to show preparation status before capture</param>
    /// <param name="format">The format name displayed by the countdown</param>
    /// <param name="session">An optional live recording session supplying elapsed and paused state</param>
    /// <param name="togglePause">An optional action that toggles the recording pause</param>
    /// <returns>The active control host, or null when placement is unavailable</returns>
    internal static RecordingIndicator? Show(CaptureArea area, int seconds, ILocalizationService text,
        Action stop, Action discard, bool burst = false, bool preparing = false, string format = "WebP",
        RecordingSession? session = null, Action? togglePause = null)
    {
        if (FindPlacement(area, preparing, togglePause is not null) is not { } placement)
        {
            return null;
        }

        var (frame, layout) = placement;
        var indicator = new RecordingIndicator(seconds, new RecordingCountdownView(
            seconds: seconds,
            text: text,
            stop: stop,
            discard: discard,
            burst: burst,
            layout: layout,
            preparing: preparing,
            format: format,
            togglePause: togglePause), session);
        try
        {
            if (OperatingSystem.IsMacOS() && area.NativeRegion)
            {
                indicator._panel = new MacOverlayPanel(indicator._view, MacOverlayPanel.ToCocoaFrame(frame), interactive: true);
                indicator._panel.Show();
            }
            else
            {
                var window = new Window
                {
                    Position = new PixelPoint((int)frame.X, (int)frame.Y),
                    Width = frame.Width / area.Scaling,
                    Height = frame.Height / area.Scaling,
                    ShowActivated = false,
                    Focusable = false,
                    CanResize = false,
                    ShowInTaskbar = false,
                    Topmost = true,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    SystemDecorations = SystemDecorations.None,
                    TransparencyLevelHint = [WindowTransparencyLevel.Transparent],
                    Background = Brushes.Transparent,
                    Content = indicator._view
                };
                indicator._window = window;
                if (OperatingSystem.IsWindows())
                {
                    Win32Properties.AddWndProcHookCallback(window, HandleMouseActivation);
                }
                window.Show();
            }
            if (session is null)
            {
                indicator._clock.Start();
            }
            indicator._timer.Start();
            return indicator;
        }
        catch
        {
            indicator.Dispose();
            throw;
        }
    }

    /// <summary>Returns the frame selected by the same layout search used by the desktop host.</summary>
    /// <param name="area">The display bounds, selected region and scale used in the search</param>
    /// <returns>The proposed control frame in global coordinates, or null when no suitable slot exists</returns>
    internal static Rect? Place(CaptureArea area) => FindPlacement(area)?.Frame;

    /// <summary>Checks each corner in global coordinates, reducing the panel dimensions when space is tight.</summary>
    /// <param name="area">The display bounds, selected region and scale used in the search</param>
    /// <param name="preparing">Whether a preparation overlay may overlap the selection as a fallback</param>
    /// <param name="canPause">Whether the layout must reserve space for a pause control</param>
    /// <returns>The chosen global frame and layout, or null when no placement fits</returns>
    internal static (Rect Frame, RecordingCountdownLayout Layout)? FindPlacement(CaptureArea area, bool preparing = false,
        bool canPause = false)
    {
        var scale = area.Scaling;
        var screen = area.Display;
        var capture = area.DesktopRegion;
        foreach (var layout in new[] { RecordingCountdownLayout.Wide, RecordingCountdownLayout.Compact, RecordingCountdownLayout.Narrow })
        {
            var size = RecordingCountdownView.SizeFor(layout, canPause);
            var width = Math.Ceiling(size.Width * scale);
            var height = Math.Ceiling(size.Height * scale);
            var margin = Math.Ceiling((layout == RecordingCountdownLayout.Wide ? 12 : 8) * scale);
            if (width + margin * 2 > screen.Width || height + margin * 2 > screen.Height)
            {
                continue;
            }
            foreach (var y in new[] { screen.Bottom - margin - height, screen.Y + margin })
            {
                foreach (var x in new[] { screen.Right - margin - width, screen.X + margin })
                {
                    var frame = new Rect(
                        x: x,
                        y: y,
                        width: width,
                        height: height);
                    if (!capture.Intersects(frame.Inflate(margin)))
                    {
                        return (frame, layout);
                    }
                }
            }
        }
        // Preparation ends before any sampling, so the countdown may occupy a full-screen crop.
        return preparing ? FindPlacement(area with { Selection = default }) : null;
    }

    /// <summary>Owns the refresh timer and reads the capture engine's timeline when sampling live video.</summary>
    /// <param name="seconds">The fallback countdown duration in seconds</param>
    /// <param name="view">The hosted countdown view to update</param>
    /// <param name="session">The optional live session supplying elapsed and paused state</param>
    private RecordingIndicator(int seconds, RecordingCountdownView view, RecordingSession? session)
    {
        _duration = TimeSpan.FromSeconds(seconds);
        _view = view;
        _session = session;
        _timer.Tick += Tick;
    }

    /// <summary>Uses the monotonic clock even when the dispatcher skips frames.</summary>
    /// <param name="sender">The dispatcher timer that raised the tick</param>
    /// <param name="e">The event data supplied by the dispatcher timer</param>
    private void Tick(object? sender, EventArgs e)
    {
        var state = _session?.Read();
        var elapsed = state?.Elapsed ?? _clock.Elapsed;
        _view.UpdatePause(state?.Paused == true, canToggle: state?.Ended != true);
        _view.UpdateElapsed(elapsed, (Application.Current as App)?.ReduceMotion == true);
        if (state?.Ended ?? elapsed >= _duration)
        {
            _timer.Stop();
        }
    }

    /// <summary>Lets Windows deliver the command's mouse click while the current application keeps activation.</summary>
    /// <param name="window">The handle of the indicator window</param>
    /// <param name="message">The native Windows message identifier</param>
    /// <param name="wParam">The message's unused first native argument</param>
    /// <param name="lParam">The message's unused second native argument</param>
    /// <param name="handled">Set to true when the mouse activation message is consumed</param>
    /// <returns>The Windows no-activation result for mouse activation, or zero for other messages</returns>
    private static nint HandleMouseActivation(nint window, uint message, nint wParam, nint lParam, ref bool handled)
    {
        const uint mouseActivate = 0x0021;
        const int noActivate = 3;
        if (message == mouseActivate)
        {
            handled = true;
            return noActivate;
        }
        return 0;
    }

    /// <summary>Stops refreshes and closes the host, releasing the view's active subscriptions.</summary>
    public void Dispose()
    {
        _timer.Stop();
        _timer.Tick -= Tick;
        if (OperatingSystem.IsMacOS())
        {
            _panel?.Dispose();
            _panel = null;
        }
        if (_window is { } window)
        {
            _window = null;
            if (OperatingSystem.IsWindows())
            {
                Win32Properties.RemoveWndProcHookCallback(window, HandleMouseActivation);
            }
            window.Close();
        }
    }
}
