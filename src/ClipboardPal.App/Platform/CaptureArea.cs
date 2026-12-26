using Avalonia;
using ClipboardPal.Core.Abstractions;
using SkiaSharp;

namespace ClipboardPal.Platform;

/// <summary>Stops a capture when a desktop bitmap cannot be associated with the selected display.</summary>
internal sealed class UnmappedDesktopCaptureException : Exception;

/// <summary>
/// A snapshot of the editor geometry, independent of any window that will be hidden during capture.
/// AppKit takes global points. Other backends return a desktop bitmap with a native pixel origin.
/// </summary>
/// <param name="Display">The selected display's global bounds in backend coordinates</param>
/// <param name="ScreenCount">The number of displays used to resolve desktop bitmap bounds</param>
/// <param name="NativeRegion">Whether the backend captures regions in native points</param>
/// <param name="Origin">The overlay origin in global coordinates</param>
/// <param name="Scaling">The scale from overlay units to backend coordinates</param>
/// <param name="Viewport">The editor viewport in logical units</param>
/// <param name="Selection">The selected region in viewport coordinates</param>
internal sealed record CaptureArea(PixelRect Display, int ScreenCount, bool NativeRegion,
    PixelPoint Origin, double Scaling, Size Viewport, Rect Selection)
{
    private BurstGrid? _burstGrid;

    private sealed class BurstGrid
    {
        internal CaptureRenderer.CropTransform? Transform { get; set; }
    }

    private Rect GlobalSelection => new(
        x: Origin.X + Selection.X * Scaling,
        y: Origin.Y + Selection.Y * Scaling,
        width: Selection.Width * Scaling,
        height: Selection.Height * Scaling);

    /// <summary>Maps the selection to native points or desktop pixels before the editor hides.</summary>
    internal Rect DesktopRegion => NativeRegion ? GlobalSelection : ScreenshotGeometry.RoundRegion(GlobalSelection);

    /// <summary>
    /// Creates a capture snapshot that keeps the first sample's source grid for every burst output
    /// </summary>
    /// <returns>Geometry snapshot for serial burst sampling and later composition</returns>
    internal CaptureArea ForBurst() => this with { _burstGrid = new BurstGrid() };

    /// <summary>Captures exactly the display used as the editor background, before showing any controls.</summary>
    /// <param name="source">The platform capture service</param>
    /// <param name="display">The display bounds to capture in backend coordinates</param>
    /// <param name="screenCount">The number of displays used to resolve a full desktop capture</param>
    /// <param name="nativeRegion">Whether to use native region capture for the display</param>
    /// <param name="token">Cancellation for capture and any required crop</param>
    /// <returns>The PNG covering the selected display</returns>
    internal static async Task<byte[]> FreezeAsync(IScreenCaptureService source, PixelRect display,
        int screenCount, bool nativeRegion, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (nativeRegion)
        {
            var frame = await source.CaptureRegionAsync(
                x: display.X,
                y: display.Y,
                width: display.Width,
                height: display.Height,
                cancellationToken: token)
                .ConfigureAwait(false);
            return frame?.Png ?? throw new InvalidDataException("Display capture failed.");
        }

        var desktop = await source.CaptureScreenAsync(token).ConfigureAwait(false)
            ?? throw new InvalidDataException("Desktop capture failed.");
        var bounds = CaptureRenderer.ResolveDesktopCaptureBounds(desktop, screenCount, display)
            ?? throw new UnmappedDesktopCaptureException();
        if (bounds == display)
        {
            return desktop.Png;
        }

        // Do not stretch a partial or unrelated monitor across the editor.
        if (bounds.Intersect(display) != display)
        {
            throw new UnmappedDesktopCaptureException();
        }

        return await Task.Run(() => CaptureRenderer.BuildAnnotatedPngFullScreen(
            png: desktop.Png,
            annotations: null,
            selection: new Rect(
                x: 0,
                y: 0,
                width: display.Width,
                height: display.Height),
            surfaceOrigin: display.Position,
            scaling: 1,
            captureBounds: bounds)
            ?? throw new UnmappedDesktopCaptureException(), token).ConfigureAwait(false);
    }

    /// <summary>Uses the displayed frozen pixels for stills or obtains one fresh frame for live captures.</summary>
    /// <param name="source">The platform capture service for a live frame</param>
    /// <param name="frozen">The frozen display PNG, or null to capture a fresh frame</param>
    /// <param name="annotations">Optional recorded editor marks in viewport coordinates</param>
    /// <param name="token">Cancellation for capture and image processing</param>
    /// <returns>A PNG of the selected region with any supplied marks</returns>
    internal async Task<byte[]> ReadAsync(IScreenCaptureService source, byte[]? frozen, SKPicture? annotations,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (frozen is not null)
        {
            // Frozen frames contain only the selected display. Its native resolution can differ
            // from the editor size, including a non-integral scale on mixed-DPI desktops.
            return await Task.Run(() => CaptureRenderer.CropFrozen(
                png: frozen,
                annotations: annotations,
                viewport: Viewport,
                selection: Selection), token)
                .ConfigureAwait(false);
        }

        if (NativeRegion)
        {
            // The native API accepts whole points. Read outward, then remove the padding in source pixels.
            var exact = DesktopRegion;
            var start = new Point(Math.Floor(exact.Left), Math.Floor(exact.Top));
            var end = new Point(Math.Ceiling(exact.Right), Math.Ceiling(exact.Bottom));
            var requested = new Rect(start, end);
            var frame = await source.CaptureRegionAsync(
                x: requested.X,
                y: requested.Y,
                width: requested.Width,
                height: requested.Height,
                cancellationToken: token)
                .ConfigureAwait(false) ?? throw new InvalidDataException("Region capture failed.");
            token.ThrowIfCancellationRequested();
            if (annotations is null && requested == exact && _burstGrid is null)
            {
                return frame.Png;
            }
            var aligned = new Rect(
                x: (requested.X - Origin.X) / Scaling,
                y: (requested.Y - Origin.Y) / Scaling,
                width: requested.Width / Scaling,
                height: requested.Height / Scaling);
            return await Task.Run(() =>
            {
                var png = CaptureRenderer.CropNativeRegion(
                    frame: frame,
                    annotations: annotations,
                    requested: aligned,
                    selection: Selection,
                    transform: out var transform);
                if (_burstGrid is { } grid)
                {
                    RetainBurstTransform(grid, transform);
                }
                return png;
            }, token).ConfigureAwait(false);
        }

        var desktop = await source.CaptureScreenAsync(token).ConfigureAwait(false)
            ?? throw new InvalidDataException("Desktop capture failed.");
        var bounds = CaptureRenderer.ResolveDesktopCaptureBounds(desktop, ScreenCount, Display)
            ?? throw new UnmappedDesktopCaptureException();
        // The virtual desktop can shrink between selection and capture, even between recording frames.
        // A clipped result would silently omit part of the user's selection.
        var selected = DesktopRegion;
        if (selected.X < bounds.X || selected.Y < bounds.Y ||
            selected.Right > bounds.Right || selected.Bottom > bounds.Bottom)
        {
            throw new UnmappedDesktopCaptureException();
        }
        Action<CaptureRenderer.CropTransform>? retainTransform = _burstGrid is { } burstGrid
            ? transform => RetainBurstTransform(burstGrid, transform) : null;
        return await Task.Run(() => CaptureRenderer.BuildAnnotatedPngFullScreen(
            png: desktop.Png,
            annotations: annotations,
            selection: Selection,
            surfaceOrigin: Origin,
            scaling: Scaling,
            captureBounds: bounds,
            retainTransform: retainTransform) ?? throw new UnmappedDesktopCaptureException(), token)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Rejects a sample if its scale, origin or size changed within the burst
    /// </summary>
    /// <param name="grid">Source grid state owned by this burst</param>
    /// <param name="transform">Actual pixel grid of the new sample</param>
    private static void RetainBurstTransform(BurstGrid grid, CaptureRenderer.CropTransform transform)
    {
        if (grid.Transform is { } captured && captured != transform)
        {
            throw new UnmappedDesktopCaptureException();
        }
        grid.Transform = transform;
    }

    /// <summary>Match the displayed crop exactly. Rounding the edges again can expose a column under a redaction.</summary>
    /// <param name="png">The stored PNG already cropped to the selection</param>
    /// <param name="annotations">Optional recorded marks to compose over the frame</param>
    /// <param name="token">Cancellation for frame composition</param>
    /// <returns>The original PNG when there are no marks, or the pre-cropped frame with the marks rendered</returns>
    internal Task<byte[]> AnnotateBurstAsync(byte[] png, SKPicture? annotations, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (annotations is null)
        {
            return Task.FromResult(png);
        }
        return Task.Run(() => RenderBurstFrame(png, annotations), token);
    }

    /// <summary>
    /// Applies current marks on the same source grid used to crop the sampled frame
    /// </summary>
    /// <param name="png">Unmarked burst PNG cropped during sampling</param>
    /// <param name="annotations">Recorded marks for the current export or preview</param>
    /// <returns>PNG composited at source resolution</returns>
    internal byte[] RenderBurstFrame(byte[] png, SKPicture annotations) => _burstGrid is { } grid
        ? CaptureRenderer.BuildAnnotatedPngPreCropped(png, annotations, grid.Transform ?? throw new UnmappedDesktopCaptureException())
        : CaptureRenderer.BuildAnnotatedPngPreCropped(
            png: png,
            annotations: annotations,
            viewport: Viewport,
            selection: Selection);
}
