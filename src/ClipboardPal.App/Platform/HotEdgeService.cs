using System.Runtime.InteropServices;
using Avalonia;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using SharpHook.Native;

namespace ClipboardPal.Platform;

/// <summary>Shows the panel when the cursor rests on a screen edge (Win / macOS / Linux).</summary>
public sealed class HotEdgeService : IHotEdgeService
{
    private readonly AppSettings _settings;
    private readonly IUiDispatcher _dispatcher;
    private readonly IPointerTracker _pointer;
    private readonly CancellationTokenSource _cts = new();

    private DateTime? _edgeSince;
    private Func<long>? _readPanelGeneration;

    public event Action? EdgeTriggered;

    /// <summary>Links a queued corner trigger to the panel session visible when the dwell completed.</summary>
    /// <param name="readGeneration">A callback that reads the current panel activation generation</param>
    internal void TrackPanelSession(Func<long> readGeneration) => Volatile.Write(ref _readPanelGeneration, readGeneration);

    /// <summary>
    /// Starts polling for a configurable hover at a screen corner
    /// </summary>
    /// <param name="settings">The live corner and delay settings</param>
    /// <param name="dispatcher">The dispatcher that delivers corner triggers</param>
    /// <param name="pointer">The pointer tracker used before the Win32 fallback</param>
    public HotEdgeService(AppSettings settings, IUiDispatcher dispatcher, IPointerTracker pointer)
    {
        _settings = settings;
        _dispatcher = dispatcher;
        _pointer = pointer;
        _ = LoopAsync(_cts.Token);
    }

    /// <summary>
    /// Measures continuous corner dwell and posts a single UI trigger per visit
    /// </summary>
    /// <param name="cancellationToken">Cancellation from service disposal</param>
    private async Task LoopAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(50));
        while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
        {
            if (!_settings.HotEdgeEnabled)
            {
                _edgeSince = null;
                continue;
            }

            if (!TryGetCursor(out var x, out var y))
            {
                continue;
            }

            var onCorner = IsOnConfiguredCorner(x, y, _settings.HotEdgeCorner);
            if (!onCorner)
            {
                _edgeSince = null;
                continue;
            }

            _edgeSince ??= DateTime.UtcNow;
            var delay = TimeSpan.FromSeconds(Math.Clamp(_settings.HotEdgeDelaySeconds, 0.05, 5));
            if (DateTime.UtcNow - _edgeSince >= delay)
            {
                _edgeSince = DateTime.UtcNow.AddYears(1); // prevent retrigger until leave corner
                QueueActivation(cancellationToken);
            }
        }
    }

    /// <summary>Delivers the corner event on the UI thread if the original panel session still owns it.</summary>
    /// <param name="cancellationToken">Cancellation that invalidates a queued activation when the service stops</param>
    internal void QueueActivation(CancellationToken cancellationToken)
    {
        var readGeneration = Volatile.Read(ref _readPanelGeneration);
        var generation = readGeneration?.Invoke();
        _dispatcher.Post(() =>
        {
            if (!cancellationToken.IsCancellationRequested && ReferenceEquals(readGeneration, _readPanelGeneration) &&
                generation == readGeneration?.Invoke())
            {
                EdgeTriggered?.Invoke();
            }
        });
    }

    /// <summary>
    /// Reads the hook's pointer location or falls back to User32 on Windows
    /// </summary>
    /// <param name="x">Receives the desktop X coordinate</param>
    /// <param name="y">Receives the desktop Y coordinate</param>
    /// <returns>True when a pointer location is available</returns>
    private bool TryGetCursor(out int x, out int y)
    {
        if (_pointer.TryGetPosition(out x, out y))
        {
            return true;
        }

        if (OperatingSystem.IsWindows() && GetCursorPos(out var p))
        {
            x = p.X;
            y = p.Y;
            return true;
        }

        x = y = 0;
        return false;
    }

    /// <summary>
    /// Checks the configured corner of each reported monitor, with a Windows virtual-desktop fallback
    /// </summary>
    /// <param name="x">The pointer's desktop X coordinate</param>
    /// <param name="y">The pointer's desktop Y coordinate</param>
    /// <param name="corner">The configured corner</param>
    /// <returns>True when the pointer is in an activation zone</returns>
    private static bool IsOnConfiguredCorner(int x, int y, HotEdgeCorner corner)
    {
        var point = new PixelPoint(x, y);
        try
        {
            var screens = UioHook.CreateScreenInfo();
            if (screens is { Length: > 0 })
            {
                return screens.Any(screen => PanelPlacement.IsHotCorner(
                    new PixelRect(
                        x: screen.X,
                        y: screen.Y,
                        width: screen.Width,
                        height: screen.Height), point, corner));
            }
        }
        catch
        {
            // Fall back to the virtual desktop if the hook cannot enumerate the screens.
        }

        return OperatingSystem.IsWindows() && PanelPlacement.IsHotCorner(
            new PixelRect(
                x: GetSystemMetrics(76),
                y: GetSystemMetrics(77),
                width: GetSystemMetrics(78),
                height: GetSystemMetrics(79)),
            point, corner);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    /// <summary>
    /// Reads the native pointer when the hook has no position yet
    /// </summary>
    /// <param name="lpPoint">Receives the pointer's desktop coordinates</param>
    /// <returns>True when the query succeeds</returns>
    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    /// <summary>
    /// Reads a coordinate or extent of the Windows virtual desktop
    /// </summary>
    /// <param name="nIndex">The Win32 virtual-screen metric index</param>
    /// <returns>The requested coordinate or extent</returns>
    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    /// <summary>
    /// Cancels corner polling and disposes its cancellation source
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync().ConfigureAwait(false);
        _cts.Dispose();
    }
}
