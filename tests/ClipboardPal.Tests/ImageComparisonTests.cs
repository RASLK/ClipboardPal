using ClipboardPal.Core.Services;

namespace ClipboardPal.Tests;

public sealed class ImageComparisonTests
{
    /// <summary>Counts all changed original pixels even when they collapse into a single preview position.</summary>
    [Fact]
    public void FullResolutionCountIsIndependentOfMaskSize()
    {
        var first = new byte[8 * 4 * 4];
        var second = (byte[])first.Clone();
        second[(8 * 3 + 6) * 4] = 1;
        second[(8 * 3 + 7) * 4 + 2] = 1;
        var result = ImageComparison.Compare(first, second, 8, 4, 2, 1, default);

        Assert.Equal(2L, result.ChangedPixels);
        Assert.Equal((6, 3), result.FirstChange);
        Assert.Equal(new[] { false, true }, result.Mask);
    }

    /// <summary>Includes both alpha and unassociated color channels in exact equality.</summary>
    [Fact]
    public void StraightBgraIncludesHiddenAndLowAlphaChannels()
    {
        byte[] first = [51, 52, 53, 0, 100, 101, 102, 1, 200, 201, 202, 254, 0, 0, 0, 255];
        byte[] second = [51, 53, 53, 0, 100, 101, 103, 1, 200, 201, 202, 255, 0, 0, 0, 255];

        var result = ImageComparison.Compare(first, second, 4, 1, 4, 1, default);

        Assert.Equal(3L, result.ChangedPixels);
        Assert.Equal(new[] { true, true, true, false }, result.Mask);
    }

    /// <summary>Avoids constructing a mask for a pixel-identical pair and honors cancellation.</summary>
    [Fact]
    public void EqualBuffersHaveNoDifferenceMask()
    {
        var pixels = new byte[16];
        var result = ImageComparison.Compare(pixels, pixels, 2, 2, 2, 2, default);

        Assert.Equal(0L, result.ChangedPixels);
        Assert.Null(result.Mask);
        Assert.Null(result.FirstChange);
        Assert.Throws<OperationCanceledException>(() =>
            ImageComparison.Compare(pixels, pixels, 2, 2, 2, 2, new CancellationToken(canceled: true)));
    }
}
