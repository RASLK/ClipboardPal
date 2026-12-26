using ClipboardPal.Core.Services;

namespace ClipboardPal.Tests;

public sealed class TextComparisonTests
{
    /// <summary>Keeps matching lines aligned around an insertion and a deletion.</summary>
    [Fact]
    public void TextComparisonKeepsOriginalLineNumbers()
    {
        var result = TextComparison.Compare("top\ndiscarded\nmatch\nbottom", "top\nmatch\nadded\nbottom", TextComparisonMode.Lines);
        Assert.Equal(TextComparisonStatus.Different, result.Status);
        Assert.Equal(new TextDifference[] { new("2", "discarded", null, null), new(null, null, "3", "added") }, result.Differences);
    }

    /// <summary>Ignores line break encoding but preserves the distinction between a blank line and a missing line.</summary>
    [Fact]
    public void TextComparisonTreatsOnlyDelimiterStyleAsEquivalent()
    {
        Assert.Equal(TextComparisonStatus.Equal, TextComparison.Compare("a\r\nb\r", "a\nb\n", TextComparisonMode.Lines).Status);
        var result = TextComparison.Compare("a\r\nb", "a\nb\n", TextComparisonMode.Lines);
        Assert.Equal(new TextDifference(null, null, "3", ""), Assert.Single(result.Differences));
        var whitespace = TextComparison.Compare("value", "value ", TextComparisonMode.Lines);
        Assert.Equal("value ", Assert.Single(whitespace.Differences).SecondValue);
    }

    /// <summary>Skips a large common prefix and enforces a work limit on regions that actually need alignment.</summary>
    [Fact]
    public void TextComparisonBoundsTheUnmatchedLineMatrix()
    {
        var shared = string.Concat(Enumerable.Repeat("same\n", 6_000));
        var comparable = TextComparison.Compare(shared + "old", shared + "new", TextComparisonMode.Lines);
        Assert.Equal(new TextDifference("6001", "old", "6001", "new"), Assert.Single(comparable.Differences));
        var first = string.Join('\n', Enumerable.Repeat("same only on the left", 1_001));
        var second = string.Join('\n', Enumerable.Repeat("same only on the right", 1_001));
        Assert.Equal(TextComparisonStatus.TooManyLinePairs, TextComparison.Compare(first, second, TextComparisonMode.Lines).Status);
    }

    /// <summary>Checks exact and over-limit results separately and rejects oversized input before parsing.</summary>
    [Fact]
    public void TextComparisonReportsLimitsWithoutPresentingPartialEquality()
    {
        var atLimit = string.Join('\n', Enumerable.Repeat("changed", TextComparison.MaxDifferences));
        var exact = TextComparison.Compare("", atLimit, TextComparisonMode.Lines);
        Assert.False(exact.HasMoreDifferences);
        var larger = TextComparison.Compare("", atLimit + "\nchanged", TextComparisonMode.Lines);
        Assert.True(larger.HasMoreDifferences);
        Assert.Equal(TextComparison.MaxDifferences, larger.Differences.Count);
        var tooLong = new string('x', TextComparison.MaxInputLength + 1);
        Assert.Equal(TextComparisonStatus.InputTooLarge, TextComparison.Compare(tooLong, "", TextComparisonMode.Json).Status);
    }

    /// <summary>Ignores object order, whitespace and equivalent number spellings without rounding large numbers.</summary>
    [Fact]
    public void JsonComparisonUsesStructuralAndExactNumericEquality()
    {
        const string first = """{"big":9007199254740993,"nested":{"items":[10,"ok"],"flag":true}}""";
        const string second = """{"nested":{"flag":true,"items":[1e1,"\u006fk"]},"big":9007199254740993.0}""";
        Assert.Equal(TextComparisonStatus.Equal, TextComparison.Compare(first, second, TextComparisonMode.Json).Status);
        var result = TextComparison.Compare(first, second.Replace("9007199254740993.0", "9007199254740992.0"), TextComparisonMode.Json);
        Assert.Equal(new TextDifference("$/big", "9007199254740993", "$/big", "9007199254740992.0"), Assert.Single(result.Differences));
    }

    /// <summary>Reports exact paths and orders array entries by index with missing values kept distinct from JSON null.</summary>
    [Fact]
    public void JsonComparisonReportsChangedRemovedAndAddedValues()
    {
        const string first = """{"a/b~":[1,null],"remove":false}""";
        const string second = """{"a/b~":[null,1,2],"add":{"key":"value"}}""";
        var result = TextComparison.Compare(first, second, TextComparisonMode.Json);
        Assert.Equal(TextComparisonStatus.Different, result.Status);
        Assert.Equal(new TextDifference[]
        {
            new("$/a~1b~0/0", "1", "$/a~1b~0/0", "null"),
            new("$/a~1b~0/1", "null", "$/a~1b~0/1", "1"),
            new(null, null, "$/a~1b~0/2", "2"),
            new("$/remove", "false", null, null),
            new(null, null, "$/add", """{"key":"value"}""")
        }, result.Differences);
    }

    /// <summary>Reports malformed JSON or ambiguous duplicate keys on the correct side.</summary>
    [Theory]
    [InlineData("{", "{}", TextComparisonStatus.InvalidFirstJson)]
    [InlineData("{}", "{\"x\":1,}", TextComparisonStatus.InvalidSecondJson)]
    [InlineData("[]", "\"\\uD800\"", TextComparisonStatus.InvalidSecondJson)]
    [InlineData("{\"a\":1,\"\\u0061\":2}", "{}", TextComparisonStatus.DuplicateFirstJsonKey)]
    [InlineData("{}", "{\"added\":{\"x\":1,\"x\":2}}", TextComparisonStatus.DuplicateSecondJsonKey)]
    [InlineData("[1e2147483648]", "[0]", TextComparisonStatus.JsonExponentOutOfRange)]
    [InlineData("[1e2147483647]", "[0.1e-2147483648]", TextComparisonStatus.JsonExponentOutOfRange)]
    public void JsonComparisonRejectsAmbiguousOrInvalidSources(string first, string second, TextComparisonStatus expected)
    {
        var result = TextComparison.Compare(first, second, TextComparisonMode.Json);
        Assert.Equal(expected, result.Status);
        Assert.Empty(result.Differences);
    }

    /// <summary>Honors cancellation before entering either comparison mode.</summary>
    [Theory]
    [InlineData(TextComparisonMode.Lines)]
    [InlineData(TextComparisonMode.Json)]
    public void ComparisonHonorsCancellation(TextComparisonMode mode)
    {
        using var source = new CancellationTokenSource();
        source.Cancel();
        Assert.Throws<OperationCanceledException>(() => TextComparison.Compare("{}", "[]", mode, source.Token));
    }
}
