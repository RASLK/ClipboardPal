using Avalonia;
using ClipboardPal.Core.Abstractions;

namespace ClipboardPal.Tests;

public sealed class OcrRegionPlanTests
{
    /// <summary>Validates source bounds, rejects duplicate regions, and keeps the last valid selection.</summary>
    [Fact]
    public void AddAcceptsEdgeRegionsAndStopsAtEight()
    {
        var plan = new OcrRegionPlan(new PixelSize(20, 20));
        Assert.Equal(-1, plan.SelectedIndex);
        Assert.False(plan.Ready);
        Assert.Null(plan.Combine(" "));
        Assert.False(plan.Select(0));
        Assert.False(plan.Start(0));
        Assert.False(plan.Move(1));
        Assert.False(plan.Remove());

        var edge = new PixelRect(18, 18, 2, 2);
        Assert.True(plan.Add(edge));
        Assert.False(plan.Add(edge));
        Assert.False(plan.Add(new PixelRect(19, 18, 2, 2)));
        Assert.False(plan.Add(new PixelRect(18, 19, 2, 2)));
        Assert.False(plan.Add(new PixelRect(-1, 0, 3, 3)));
        Assert.False(plan.Add(new PixelRect(0, -1, 3, 3)));
        Assert.False(plan.Add(new PixelRect(0, 0, 1, 2)));
        Assert.False(plan.Add(new PixelRect(0, 0, 2, 1)));
        Assert.False(plan.Add(new PixelRect(int.MaxValue, 0, 2, 2)));
        Assert.Equal(edge, Assert.Single(plan.Entries).Bounds);
        Assert.Equal(0, plan.SelectedIndex);

        for (var index = 0; index < 7; index++)
        {
            Assert.True(plan.Add(new PixelRect(index, 0, 2, 2)));
        }

        Assert.False(plan.Add(new PixelRect(7, 0, 2, 2)));
        Assert.False(plan.Select(-1));
        Assert.Equal(8, plan.Entries.Count);
        Assert.Equal(7, plan.SelectedIndex);
    }

    /// <summary>Preserves the result on an invalid edit and invalidates only the changed region.</summary>
    [Fact]
    public void ChangeResetsOnlyTheEditedRegion()
    {
        var plan = CreatePlan(2);
        Recognize(plan, 0, "first");
        Recognize(plan, 1, "second");

        Assert.False(plan.Change(0, plan.Entries[0].Bounds));
        Assert.False(plan.Change(0, plan.Entries[1].Bounds));
        Assert.False(plan.Change(0, new PixelRect(99, 99, 2, 2)));
        Assert.False(plan.Change(2, new PixelRect(0, 8, 2, 2)));
        Assert.Equal("first second", plan.Combine(" "));

        var changed = new PixelRect(0, 8, 2, 2);
        Assert.True(plan.Change(0, changed));
        Assert.Equal(new OcrRegionEntry(changed, OcrRegionStatus.Pending), plan.Entries[0]);
        Assert.Equal(OcrRegionStatus.Recognized, plan.Entries[1].Status);
        Assert.Equal("second", plan.Entries[1].Text);
        Assert.Equal(1, plan.SelectedIndex);
        Assert.False(plan.Ready);
        Assert.Null(plan.Combine(" "));
    }

    /// <summary>Preserves exact text and follows the current order after a move.</summary>
    [Theory]
    [InlineData("\n", "  second  \nfirst\n")]
    [InlineData("\n\n", "  second  \n\nfirst\n")]
    [InlineData("\t", "  second  \tfirst\n")]
    [InlineData(" ", "  second   first\n")]
    public void CombineUsesAllowedSeparatorsInCurrentOrder(string separator, string expected)
    {
        var plan = CreatePlan(2);
        Recognize(plan, 0, "first\n");
        Recognize(plan, 1, "  second  ");

        Assert.False(plan.Move(1));
        Assert.False(plan.Move(-2));
        Assert.True(plan.Move(-1));
        Assert.Equal(0, plan.SelectedIndex);
        Assert.True(plan.Ready);
        Assert.Equal(expected, plan.Combine(separator));
        Assert.Null(plan.Combine(""));
        Assert.Null(plan.Combine("\r\n"));
        Assert.Null(plan.Combine(","));
        Assert.False(plan.Start(0));
    }

    /// <summary>Selects the nearest remaining entry after removing a middle, last or only region.</summary>
    [Fact]
    public void RemoveKeepsTheNearestRemainingRegionSelected()
    {
        var plan = CreatePlan(3);
        Recognize(plan, 0, "first");
        Recognize(plan, 1, "middle");
        Recognize(plan, 2, "last");
        Assert.True(plan.Select(1));
        Assert.True(plan.Remove());
        Assert.Equal(1, plan.SelectedIndex);
        Assert.Equal("first last", plan.Combine(" "));
        Assert.True(plan.Remove());
        Assert.Equal(0, plan.SelectedIndex);
        Assert.Equal("first", plan.Combine(" "));
        Assert.True(plan.Remove());
        Assert.Equal(-1, plan.SelectedIndex);
        Assert.Empty(plan.Entries);
        Assert.False(plan.Ready);
    }

    /// <summary>Blocks mutations while recognition runs and ignores a completion after cancellation.</summary>
    [Fact]
    public void RunningIsExclusiveAndCancellationPreservesCompletedRegions()
    {
        var plan = CreatePlan(3);
        Recognize(plan, 0, "saved");
        Assert.True(plan.Start(1));
        Assert.True(plan.Select(1));
        Assert.False(plan.Add(new PixelRect(0, 8, 2, 2)));
        Assert.False(plan.Change(0, new PixelRect(0, 8, 2, 2)));
        Assert.False(plan.Move(1));
        Assert.False(plan.Remove());
        Assert.False(plan.Start(2));
        Assert.False(plan.Complete(2, OcrResult.Success("wrong region", "test")));
        Assert.Equal(OcrRegionStatus.Running, plan.Entries[1].Status);
        Assert.True(plan.Select(2));

        Assert.True(plan.CancelRunning());
        Assert.False(plan.CancelRunning());
        Assert.False(plan.Complete(1, OcrResult.Success("late result", "test")));
        Assert.Equal(OcrRegionStatus.Pending, plan.Entries[1].Status);
        Assert.Null(plan.Entries[1].Text);
        Assert.Equal("saved", plan.Entries[0].Text);
        Assert.Equal(2, plan.SelectedIndex);
        Recognize(plan, 1, "fresh");
        Recognize(plan, 2, "end");
        Assert.Equal("saved fresh end", plan.Combine(" "));
    }

    /// <summary>Maps recoverable outcomes, discards diagnostics, and accepts a successful retry.</summary>
    [Fact]
    public void RecoverableOutcomesRetainNoText()
    {
        var plan = CreatePlan(1);
        var attempts = new (OcrResult Result, OcrRegionStatus Status)[]
        {
            (OcrResult.Success(" \t\n", "test"), OcrRegionStatus.Empty),
            (new OcrResult(OcrOutcome.Success, null, "test", null), OcrRegionStatus.Empty),
            (new OcrResult(OcrOutcome.NoText, "unexpected", "test", "detail"), OcrRegionStatus.Empty),
            (new OcrResult(OcrOutcome.EngineUnavailable, "unexpected", "test", "detail"), OcrRegionStatus.Unavailable),
            (new OcrResult(OcrOutcome.Failed, "unexpected", "test", "detail"), OcrRegionStatus.Failed)
        };

        foreach (var (result, status) in attempts)
        {
            Assert.True(plan.Start(0));
            Assert.True(plan.Complete(0, result));
            Assert.Equal(status, plan.Entries[0].Status);
            Assert.Null(plan.Entries[0].Text);
            Assert.Null(plan.Combine(" "));
        }

        Recognize(plan, 0, "recognized");
        Assert.Equal("recognized", plan.Combine(" "));
    }

    /// <summary>Reports overflow without truncation and reserves space for the longest separator.</summary>
    [Fact]
    public void TextLimitIncludesSeparatorsAndKeepsEarlierResults()
    {
        const int limit = 1_048_576;
        var plan = CreatePlan(2);
        Recognize(plan, 1, new string('a', limit + 1));
        Assert.Equal(OcrRegionStatus.TooLong, plan.Entries[1].Status);
        Assert.Null(plan.Entries[1].Text);
        Assert.False(plan.Start(1));
        Assert.True(plan.Change(1, new PixelRect(0, 8, 2, 2)));

        var first = new string('a', limit - 3);
        Recognize(plan, 0, first);
        Recognize(plan, 1, "bc");
        Assert.Equal(OcrRegionStatus.TooLong, plan.Entries[1].Status);
        Assert.Null(plan.Entries[1].Text);
        Assert.False(plan.Ready);
        Assert.Null(plan.Combine("\n"));
        Assert.Equal(first, plan.Entries[0].Text);

        Assert.True(plan.Change(1, new PixelRect(4, 8, 2, 2)));
        Recognize(plan, 1, "b");
        Assert.Equal(first + "\n\nb", plan.Combine("\n\n"));
    }

    /// <summary>Allows a retry only for regions that fit after a retained result is released.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReleasingRecognizedTextAllowsEligibleRegionsToRetry(bool remove)
    {
        const int limit = 1_048_576;
        var plan = CreatePlan(5);
        var retained = new string('b', limit - 8);
        Recognize(plan, 0, "first");
        Recognize(plan, 1, retained);
        Recognize(plan, 2, "exact!");
        Recognize(plan, 3, "too far");
        Recognize(plan, 4, new string('e', limit + 1));

        var bounds = plan.Entries[2].Bounds;
        Assert.All(plan.Entries.Skip(2), entry => Assert.Equal(OcrRegionStatus.TooLong, entry.Status));
        Assert.False(plan.Start(2));

        if (remove)
        {
            Assert.True(plan.Select(0));
            Assert.True(plan.Remove());
        }
        else
        {
            Assert.True(plan.Change(0, new PixelRect(0, 8, 2, 2)));
        }

        var retry = remove ? 1 : 2;
        Assert.Equal(retained, plan.Entries[retry - 1].Text);
        Assert.Equal(new OcrRegionEntry(bounds, OcrRegionStatus.Pending), plan.Entries[retry]);
        Assert.Equal(OcrRegionStatus.TooLong, plan.Entries[retry + 1].Status);
        Assert.Equal(OcrRegionStatus.TooLong, plan.Entries[retry + 2].Status);
        Assert.False(plan.Start(retry + 1));
        Assert.False(plan.Start(retry + 2));

        Recognize(plan, retry, "exact!");
        Assert.Equal(OcrRegionStatus.Recognized, plan.Entries[retry].Status);
        Assert.Equal("exact!", plan.Entries[retry].Text);
    }

    /// <summary>Creates a plan with the given number of distinct regions.</summary>
    private static OcrRegionPlan CreatePlan(int count)
    {
        var plan = new OcrRegionPlan(new PixelSize(100, 100));
        for (var index = 0; index < count; index++)
        {
            Assert.True(plan.Add(new PixelRect(index * 4, 0, 3, 3)));
        }

        return plan;
    }

    /// <summary>Completes a region with an OCR success result.</summary>
    private static void Recognize(OcrRegionPlan plan, int index, string text)
    {
        Assert.True(plan.Start(index));
        Assert.True(plan.Complete(index, OcrResult.Success(text, "test")));
    }
}
