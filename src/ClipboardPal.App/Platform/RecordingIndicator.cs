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
    internal static RecordingIndicator? Show(CaptureArea area, int seconds, ILocalizationService text,
        Action stop, Action discard, bool burst = false, bool preparing = false, string format = "WebP",
        RecordingSession? session = null, Action? togglePause = null)
    {
        if (FindPlacement(area, preparing, togglePause is not null) is not { } placement)
        {
            return null;
        }

        var (frame, layout) = placement;
        var indicator = new RecordingIndicator(seconds, new RecordingCountdownView(seconds, text, stop, discard,
            burst: burst, layout: layout, preparing: preparing, format: format, togglePause: togglePause), session);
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
    internal static Rect? Place(CaptureArea area) => FindPlacement(area)?.Frame;

    /// <summary>Checks each corner in global coordinates, reducing the panel dimensions when space is tight.</summary>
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
                    var frame = new Rect(x, y, width, height);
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
    private RecordingIndicator(int seconds, RecordingCountdownView view, RecordingSession? session)
    {
        _duration = TimeSpan.FromSeconds(seconds);
        _view = view;
        _session = session;
        _timer.Tick += Tick;
    }

    /// <summary>Uses the monotonic clock even when the dispatcher skips frames.</summary>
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
