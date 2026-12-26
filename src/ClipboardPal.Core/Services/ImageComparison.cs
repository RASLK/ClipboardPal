using System.Runtime.InteropServices;

namespace ClipboardPal.Core.Services;

/// <summary>Compares original pixels and projects every change onto a preview-sized mask.</summary>
public static class ImageComparison
{
    /// <summary>
    /// Compares tightly packed, straight-alpha BGRA8 buffers at the same original dimensions.
    /// Every channel participates, including RGB under zero alpha. Rendering and color profiles do not affect the count.
    /// </summary>
    public static (long ChangedPixels, bool[]? Mask, (int X, int Y)? FirstChange) Compare(ReadOnlySpan<byte> first, ReadOnlySpan<byte> second,
        int width, int height, int previewWidth, int previewHeight, CancellationToken token)
    {
        if (width <= 0 || height <= 0 || first.Length % 4 != 0 || first.Length / 4 != (long)width * height ||
            second.Length != first.Length)
        {
            throw new ArgumentException("The original BGRA buffers must match the specified dimensions.");
        }

        if (previewWidth <= 0 || previewWidth > width || previewHeight <= 0 || previewHeight > height)
        {
            throw new ArgumentException("The preview dimensions must fit within the original image.");
        }

        var firstPixels = MemoryMarshal.Cast<byte, uint>(first);
        var secondPixels = MemoryMarshal.Cast<byte, uint>(second);
        bool[]? mask = null;
        long changedPixels = 0;
        (int X, int Y)? firstChange = null;
        for (var y = 0; y < height; y++)
        {
            token.ThrowIfCancellationRequested();
            var firstRow = firstPixels.Slice(y * width, width);
            var secondRow = secondPixels.Slice(y * width, width);
            if (firstRow.SequenceEqual(secondRow))
            {
                continue;
            }

            mask ??= new bool[previewWidth * previewHeight];
            var previewRow = (int)((long)y * previewHeight / height) * previewWidth;
            for (var x = 0; x < width; x++)
            {
                if (firstRow[x] != secondRow[x])
                {
                    firstChange ??= (x, y);
                    changedPixels++;
                    // This is a union of source changes, so scaling cannot average a change away.
                    var previewX = (int)((long)x * previewWidth / width);
                    mask[previewRow + previewX] = true;
                }
            }
        }

        token.ThrowIfCancellationRequested();
        return (changedPixels, mask, firstChange);
    }
}
