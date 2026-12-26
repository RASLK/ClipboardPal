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
internal sealed record CaptureArea(PixelRect Display, int ScreenCount, bool NativeRegion,
    PixelPoint Origin, double Scaling, Size Viewport, Rect Selection)
{
    private BurstGrid? _burstGrid;

    private sealed class BurstGrid
    {
        internal CaptureRenderer.CropTransform? Transform { get; set; }
    }

    private Rect GlobalSelection => new(Origin.X + Selection.X * Scaling, Origin.Y + Selection.Y * Scaling,
        Selection.Width * Scaling, Selection.Height * Scaling);

    /// <summary>Maps the selection to native points or desktop pixels before the editor hides.</summary>
    internal Rect DesktopRegion => NativeRegion ? GlobalSelection : ScreenshotGeometry.RoundRegion(GlobalSelection);

    /// <summary>
    /// Creates a capture snapshot that keeps the first sample's source grid for every burst output
    /// </summary>
    /// <returns>Geometry snapshot for serial burst sampling and later composition</returns>
    internal CaptureArea ForBurst() => this with { _burstGrid = new BurstGrid() };

    /// <summary>Captures exactly the display used as the editor background, before showing any controls.</summary>
    internal static async Task<byte[]> FreezeAsync(IScreenCaptureService source, PixelRect display,
        int screenCount, bool nativeRegion, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (nativeRegion)
        {
            var frame = await source.CaptureRegionAsync(display.X, display.Y, display.Width, display.Height, token)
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

        return await Task.Run(() => CaptureRenderer.BuildAnnotatedPngFullScreen(desktop.Png, null,
            new Rect(0, 0, display.Width, display.Height), display.Position, 1, bounds)
            ?? throw new UnmappedDesktopCaptureException(), token).ConfigureAwait(false);
    }

    /// <summary>Uses the displayed frozen pixels for stills or obtains one fresh frame for live captures.</summary>
    internal async Task<byte[]> ReadAsync(IScreenCaptureService source, byte[]? frozen, SKPicture? annotations,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (frozen is not null)
        {
            // Frozen frames contain only the selected display. Its native resolution can differ
            // from the editor size, including a non-integral scale on mixed-DPI desktops.
            return await Task.Run(() => CaptureRenderer.CropFrozen(frozen, annotations, Viewport, Selection), token)
                .ConfigureAwait(false);
        }

        if (NativeRegion)
        {
            // The native API accepts whole points. Read outward, then remove the padding in source pixels.
            var exact = DesktopRegion;
            var start = new Point(Math.Floor(exact.Left), Math.Floor(exact.Top));
            var end = new Point(Math.Ceiling(exact.Right), Math.Ceiling(exact.Bottom));
            var requested = new Rect(start, end);
            var frame = await source.CaptureRegionAsync(requested.X, requested.Y, requested.Width, requested.Height, token)
                .ConfigureAwait(false) ?? throw new InvalidDataException("Region capture failed.");
            token.ThrowIfCancellationRequested();
            if (annotations is null && requested == exact && _burstGrid is null)
            {
                return frame.Png;
            }
            var aligned = new Rect((requested.X - Origin.X) / Scaling, (requested.Y - Origin.Y) / Scaling,
                requested.Width / Scaling, requested.Height / Scaling);
            return await Task.Run(() =>
            {
                var png = CaptureRenderer.CropNativeRegion(frame, annotations, aligned, Selection, out var transform);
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
        return await Task.Run(() => CaptureRenderer.BuildAnnotatedPngFullScreen(desktop.Png, annotations,
            Selection, Origin, Scaling, bounds, retainTransform) ?? throw new UnmappedDesktopCaptureException(), token)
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
        : CaptureRenderer.BuildAnnotatedPngPreCropped(png, annotations, Viewport, Selection);
}
