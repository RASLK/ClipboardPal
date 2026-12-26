using Avalonia;
using Avalonia.Skia.Helpers;
using ClipboardPal.Core.Abstractions;
using SkiaSharp;

namespace ClipboardPal.Platform;

/// <summary>Composites editor marks at native resolution without retaining the editor or its display surface.</summary>
internal static class CaptureRenderer
{
    /// <summary>
    /// Maps editor coordinates to the output bitmap on the source pixel grid
    /// </summary>
    /// <param name="Scale">Source pixels per editor unit on each axis</param>
    /// <param name="Offset">Position of the editor origin in the resulting bitmap</param>
    /// <param name="Size">Dimensions of the rounded output crop in pixels</param>
    internal readonly record struct CropTransform(Vector Scale, Vector Offset, PixelSize Size);

    /// <summary>Maps a desktop PNG to its native origin or to one screen at a uniform scale.</summary>
    internal static PixelRect? ResolveDesktopCaptureBounds(ScreenCaptureResult capture, int screenCount, PixelRect screenBounds)
    {
        if (capture.PixelWidth <= 0 || capture.PixelHeight <= 0)
            return null;
        if (capture.DesktopOrigin is { } origin)
            return new PixelRect(origin.X, origin.Y, capture.PixelWidth, capture.PixelHeight);
        if (screenCount != 1 || screenBounds.Width <= 0 || screenBounds.Height <= 0)
            return null;

        // A uniform scale may round each PNG dimension to the nearest pixel.
        var ratioError = Math.Abs((double)capture.PixelWidth * screenBounds.Height -
                                  (double)capture.PixelHeight * screenBounds.Width);
        var roundingTolerance = ((double)screenBounds.Width + screenBounds.Height) / 2;
        return ratioError <= roundingTolerance ? screenBounds : null;
    }

    /// <summary>Composites sRGB annotations onto an already cropped macOS capture in its original color space.</summary>
    internal static byte[] BuildAnnotatedPngPreCropped(byte[] png, Visual annotations, Size viewport, Rect selection)
    {
        using var picture = RecordAnnotations(annotations);
        return BuildAnnotatedPngPreCropped(png, picture, viewport, selection);
    }

    /// <summary>Records the visual tree on the dispatcher for reuse by a background encoder.</summary>
    internal static SKPicture RecordAnnotations(Visual annotations)
    {
        using var recorder = new SKPictureRecorder();
        var bounds = annotations.Bounds.Size;
        var recording = recorder.BeginRecording(new SKRect(0, 0, (float)bounds.Width, (float)bounds.Height));
        DrawingContextHelper.RenderAsync(recording, annotations, new Rect(bounds), new Vector(96, 96))
            .GetAwaiter().GetResult();
        return recorder.EndRecording();
    }

    /// <summary>Matches the stored drawing to the actual resolution of an individual region.</summary>
    internal static byte[] BuildAnnotatedPngPreCropped(byte[] png, SKPicture annotations, Size viewport, Rect selection)
    {
        using var capture = SKBitmap.Decode(png) ?? throw new InvalidDataException("Invalid screen capture PNG.");
        return CompositeCropAnnotations(capture, annotations, viewport, selection) ? EncodePng(capture) : png;
    }

    /// <summary>Removes the whole-point capture padding before composing marks on the actual native pixels.</summary>
    /// <param name="frame">PNG and pixel dimensions returned by the native region reader</param>
    /// <param name="annotations">Recorded vector marks, or null when only the source pixels are needed</param>
    /// <param name="requested">Covering native region mapped back into editor coordinates</param>
    /// <param name="selection">Exact crop rectangle in editor coordinates</param>
    /// <param name="transform">Source scale and rounded crop origin used for the returned pixels</param>
    /// <returns>PNG bytes for the exact crop with any annotations applied</returns>
    internal static byte[] CropNativeRegion(ScreenCaptureResult frame, SKPicture? annotations, Rect requested,
        Rect selection, out CropTransform transform)
    {
        var scaleX = frame.PixelWidth / requested.Width;
        var scaleY = frame.PixelHeight / requested.Height;

        // Round on the same display grid as the frozen path. Subtracting the origin afterwards
        // matters at 1x when an odd capture origin changes which side a half-pixel rounds to.
        var originX = (int)Math.Round(requested.Left * scaleX);
        var originY = (int)Math.Round(requested.Top * scaleY);
        var left = (int)Math.Round(selection.Left * scaleX) - originX;
        var top = (int)Math.Round(selection.Top * scaleY) - originY;
        var right = (int)Math.Round(selection.Right * scaleX) - originX;
        var bottom = (int)Math.Round(selection.Bottom * scaleY) - originY;
        var full = new PixelRect(new PixelSize(frame.PixelWidth, frame.PixelHeight));
        var region = new PixelRect(left, top, right - left, bottom - top);
        if (region.Width <= 0 || region.Height <= 0 || region.Intersect(full) != region)
        {
            throw new UnmappedDesktopCaptureException();
        }
        transform = new CropTransform(new Vector(scaleX, scaleY), new Vector(-originX - left, -originY - top), region.Size);
        if (region == full && annotations is null)
        {
            return frame.Png;
        }

        using var capture = SKBitmap.Decode(frame.Png) ?? throw new InvalidDataException("Invalid screen capture PNG.");
        if (capture.Width != full.Width || capture.Height != full.Height)
        {
            throw new UnmappedDesktopCaptureException();
        }
        if (region == full)
        {
            return ComposeCroppedPng(capture, annotations!, transform);
        }

        // The subset shares the capture's storage and retains its color profile for the final PNG.
        using var crop = new SKBitmap();
        if (!capture.ExtractSubset(crop, new SKRectI(region.X, region.Y, region.Right, region.Bottom)))
        {
            throw new UnmappedDesktopCaptureException();
        }
        return annotations is null ? EncodePng(crop) : ComposeCroppedPng(crop, annotations, transform);
    }

    /// <summary>
    /// Composites a retained burst frame using the grid recorded when its source pixels were cropped
    /// </summary>
    /// <param name="png">Original bytes of the frame cropped during sampling</param>
    /// <param name="annotations">Recorded vector marks to apply to the frame</param>
    /// <param name="transform">Exact mapping from editor coordinates to the frame's pixels</param>
    /// <returns>A PNG with the annotations composited at source resolution</returns>
    internal static byte[] BuildAnnotatedPngPreCropped(byte[] png, SKPicture annotations, CropTransform transform)
    {
        using var capture = SKBitmap.Decode(png) ?? throw new InvalidDataException("Invalid screen capture PNG.");
        return ComposeCroppedPng(capture, annotations, transform);
    }

    /// <summary>
    /// Rasterizes vector marks on the source grid and clips them to the resulting bitmap
    /// </summary>
    /// <param name="capture">Decoded bitmap containing exactly the pixels of the crop</param>
    /// <param name="annotations">Recorded vector marks in editor coordinates</param>
    /// <param name="transform">Exact mapping from editor coordinates to the crop pixels</param>
    /// <returns>Encoded PNG with the annotations applied</returns>
    private static byte[] ComposeCroppedPng(SKBitmap capture, SKPicture annotations, CropTransform transform)
    {
        if (new PixelSize(capture.Width, capture.Height) != transform.Size)
        {
            throw new UnmappedDesktopCaptureException();
        }
        CompositeAnnotations(capture, annotations, transform, new PixelRect(transform.Size));
        return EncodePng(capture);
    }

    /// <summary>Composites the vector layer onto a bitmap that covers precisely the supplied selection.</summary>
    private static bool CompositeCropAnnotations(SKBitmap capture, SKPicture annotations, Size viewport, Rect selection)
    {
        // Rasterize directly at the PNG's scale so Retina edges stay sharp and opaque fills
        // keep their coverage. A separate sRGB layer preserves the capture's color profile.
        // These are logical coordinates. Rounding before applying the source scale can uncover the last
        // redacted row or column on an odd physical display size at 2x.
        var visible = selection.Intersect(new Rect(viewport));
        if (visible.Width <= 0 || visible.Height <= 0)
        {
            return false;
        }

        var scaleX = capture.Width / selection.Width;
        var scaleY = capture.Height / selection.Height;
        var pixelLeft = (int)Math.Floor((visible.X - selection.X) * scaleX);
        var pixelTop = (int)Math.Floor((visible.Y - selection.Y) * scaleY);
        var pixelRight = Math.Min(capture.Width, (int)Math.Ceiling((visible.Right - selection.X) * scaleX));
        var pixelBottom = Math.Min(capture.Height, (int)Math.Ceiling((visible.Bottom - selection.Y) * scaleY));
        var transform = new CropTransform(new Vector(scaleX, scaleY), new Vector(-selection.X * scaleX, -selection.Y * scaleY),
            new PixelSize(capture.Width, capture.Height));
        CompositeAnnotations(capture, annotations, transform,
            new PixelRect(pixelLeft, pixelTop, pixelRight - pixelLeft, pixelBottom - pixelTop), visible);
        return true;
    }

    /// <summary>
    /// Rasterizes a vector picture into a separate sRGB layer while preserving the original color profile
    /// </summary>
    /// <param name="capture">Destination bitmap in its original color space</param>
    /// <param name="annotations">Recorded vector marks in editor coordinates</param>
    /// <param name="transform">Mapping from editor coordinates to the destination bitmap</param>
    /// <param name="destination">Pixel bounds of the composited layer</param>
    /// <param name="clip">Optional logical clip for a frame supplied without its original grid</param>
    private static void CompositeAnnotations(SKBitmap capture, SKPicture annotations, CropTransform transform,
        PixelRect destination, Rect? clip = null)
    {
        using var srgb = SKColorSpace.CreateSrgb();
        using var strokePixels = new SKBitmap(new SKImageInfo(destination.Width, destination.Height,
            SKImageInfo.PlatformColorType, SKAlphaType.Premul, srgb));

        using (var strokes = new SKCanvas(strokePixels))
        {
            strokes.Clear(SKColors.Transparent);
            strokes.Translate((float)(transform.Offset.X - destination.X), (float)(transform.Offset.Y - destination.Y));
            strokes.Scale((float)transform.Scale.X, (float)transform.Scale.Y);
            if (clip is { } visible)
            {
                strokes.ClipRect(new SKRect((float)visible.X, (float)visible.Y, (float)visible.Right, (float)visible.Bottom));
            }
            strokes.DrawPicture(annotations);
        }
        strokePixels.SetImmutable();
        using var strokeImage = SKImage.FromBitmap(strokePixels);

        using (var canvas = new SKCanvas(capture))
        {
            canvas.DrawImage(strokeImage, destination.X, destination.Y);
        }
    }

    /// <summary>Crops a desktop bitmap using the overlay's native origin and scaling.</summary>
    /// <param name="png">Desktop capture PNG</param>
    /// <param name="annotations">Recorded vector marks, or null when only the source pixels are needed</param>
    /// <param name="selection">Exact crop in editor coordinates</param>
    /// <param name="surfaceOrigin">Desktop pixel location of the editor's origin</param>
    /// <param name="scaling">Desktop pixels per editor unit</param>
    /// <param name="captureBounds">Desktop bounds covered by the PNG</param>
    /// <param name="retainTransform">Optional receiver of the source grid for later annotation</param>
    /// <returns>PNG for the crop, or null when it has no pixels in the capture bounds</returns>
    internal static byte[]? BuildAnnotatedPngFullScreen(byte[] png, SKPicture? annotations, Rect selection,
        PixelPoint surfaceOrigin, double scaling, PixelRect captureBounds, Action<CropTransform>? retainTransform = null)
    {
        using var bitmap = SKBitmap.Decode(png) ?? throw new InvalidDataException("Invalid screen capture PNG.");
        var desktopToBitmapX = bitmap.Width / (double)captureBounds.Width;
        var desktopToBitmapY = bitmap.Height / (double)captureBounds.Height;
        return Crop(bitmap, annotations, selection, scaling * desktopToBitmapX, scaling * desktopToBitmapY,
            (surfaceOrigin.X - captureBounds.X) * desktopToBitmapX,
            (surfaceOrigin.Y - captureBounds.Y) * desktopToBitmapY, retainTransform);
    }

    /// <summary>Reuses the exact transform that stretches the frozen background over the viewport.</summary>
    internal static byte[] CropFrozen(byte[] png, SKPicture? annotations, Size viewport, Rect selection)
    {
        using var bitmap = SKBitmap.Decode(png) ?? throw new InvalidDataException("Invalid frozen PNG.");
        return Crop(bitmap, annotations, selection, bitmap.Width / viewport.Width, bitmap.Height / viewport.Height, 0, 0)
            ?? throw new UnmappedDesktopCaptureException();
    }

    /// <summary>Rounds opposite edges independently and clips annotations to the output bitmap.</summary>
    /// <param name="bitmap">Complete native bitmap containing the selected area</param>
    /// <param name="annotations">Recorded vector marks, or null when only the source pixels are needed</param>
    /// <param name="selection">Exact crop in editor coordinates</param>
    /// <param name="scaleX">Horizontal source pixels per editor unit</param>
    /// <param name="scaleY">Vertical source pixels per editor unit</param>
    /// <param name="originX">Horizontal origin of the editor in the complete bitmap</param>
    /// <param name="originY">Vertical origin of the editor in the complete bitmap</param>
    /// <param name="retainTransform">Optional receiver of the source grid for later annotation</param>
    /// <returns>PNG for the crop, or null when it has no pixels in the source bitmap</returns>
    private static byte[]? Crop(SKBitmap bitmap, SKPicture? annotations, Rect selection,
        double scaleX, double scaleY, double originX, double originY, Action<CropTransform>? retainTransform = null)
    {
        var pixelSize = new PixelSize(bitmap.Width, bitmap.Height);
        var left = (int)Math.Round(originX + selection.X * scaleX);
        var top = (int)Math.Round(originY + selection.Y * scaleY);
        var right = (int)Math.Round(originX + selection.Right * scaleX);
        var bottom = (int)Math.Round(originY + selection.Bottom * scaleY);
        var region = new PixelRect(left, top, right - left, bottom - top).Intersect(new PixelRect(pixelSize));
        if (region.Width <= 0 || region.Height <= 0)
        {
            return null;
        }

        var transform = new CropTransform(new Vector(scaleX, scaleY), new Vector(originX - region.X, originY - region.Y), region.Size);
        retainTransform?.Invoke(transform);

        using var cropped = new SKBitmap(region.Width, region.Height, SKImageInfo.PlatformColorType, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(cropped))
        {
            canvas.Clear(SKColors.Transparent);
            var source = new SKRect(region.X, region.Y, region.Right, region.Bottom);
            canvas.DrawBitmap(bitmap, source, new SKRect(0, 0, region.Width, region.Height));

            if (annotations is not null)
            {
                canvas.Translate((float)transform.Offset.X, (float)transform.Offset.Y);
                canvas.Scale((float)transform.Scale.X, (float)transform.Scale.Y);
                canvas.DrawPicture(annotations);
            }
        }

        return EncodePng(cropped);
    }

    /// <summary>Encodes one completed crop without exposing its backing storage.</summary>
    private static byte[] EncodePng(SKBitmap bitmap)
    {
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100)
            ?? throw new InvalidDataException("Could not encode the screen capture.");
        return encoded.ToArray();
    }
}
