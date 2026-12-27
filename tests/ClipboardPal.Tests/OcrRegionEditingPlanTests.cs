using Avalonia;
using ClipboardPal.Core.Abstractions;

namespace ClipboardPal.Tests;

public sealed class OcrRegionEditingPlanTests
{
    /// <summary>Keeps exact corrections with their source through recognition retry and reordering.</summary>
    [Fact]
    public void CorrectedTextFollowsItsRegionAndCombinesWithTab()
    {
        var plan = new OcrRegionPlan(new PixelSize(20, 20));
        var first = new PixelRect(0, 0, 3, 3);
        Assert.True(plan.Add(first));
        Assert.True(plan.Add(new PixelRect(7, 0, 3, 3)));
        Assert.False(plan.EditText(0, "pending"));
        Recognize(plan, 0, "original");
        Assert.True(plan.Start(1));
        Assert.False(plan.EditText(0, "during recognition"));
        Assert.True(plan.Complete(1, OcrResult.NoText("test")));
        Assert.False(plan.EditText(1, "failed"));
        Assert.False(plan.EditText(0, " \t\r\n"));
        Assert.Equal("original", plan.Entries[0].Text);

        const string corrected = " 北極星\n  Polaris ";
        Assert.True(plan.EditText(0, corrected));
        Recognize(plan, 1, "21:45");
        Assert.True(plan.Move(-1));
        Assert.Equal(first, plan.Entries[1].Bounds);
        Assert.Equal("21:45\t" + corrected, plan.Combine("\t"));
    }

    /// <summary>Counts a replacement once, reserves separator space and makes a rejected region eligible after a reduction.</summary>
    [Fact]
    public void ReplacementUsesRemainingCapacityAndShorteningAllowsRetry()
    {
        var plan = new OcrRegionPlan(new PixelSize(20, 20));
        Assert.True(plan.Add(new PixelRect(0, 0, 3, 3)));
        Assert.True(plan.Add(new PixelRect(7, 0, 3, 3)));
        Assert.True(plan.Add(new PixelRect(14, 0, 3, 3)));
        const int limit = OcrRegionPlan.TextLimit;
        var first = new string('a', limit - 5);
        Recognize(plan, 0, first);
        Recognize(plan, 1, "xyz");
        Recognize(plan, 2, "p");
        Assert.Equal(OcrRegionStatus.TooLong, plan.Entries[2].Status);

        Assert.True(plan.EditText(0, first));
        Assert.False(plan.EditText(0, first + "a"));
        Assert.Same(first, plan.Entries[0].Text);
        Assert.True(plan.EditText(0, first[..^3]));
        Assert.Equal(OcrRegionStatus.Pending, plan.Entries[2].Status);
        Recognize(plan, 2, "p");
        Assert.Equal(limit, plan.Combine("\n\n")!.Length);
    }

    /// <summary>Feeds an OCR success into the same plan methods used by the recognition worker.</summary>
    private static void Recognize(OcrRegionPlan plan, int index, string text)
    {
        Assert.True(plan.Start(index));
        Assert.True(plan.Complete(index, OcrResult.Success(text, "test")));
    }
}
