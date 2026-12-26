using ClipboardPal.Core.ViewModels;

namespace ClipboardPal.Tests;

public sealed class SpellingSuggestionTests
{
    /// <summary>Finds each supported edit and returns the first matching surface form.</summary>
    [Theory]
    [InlineData("recieve", "(receive),", "receive")]
    [InlineData("clpboard", "before: Clipboard. After", "Clipboard")]
    [InlineData("clipbboard", "before “clipboard” after", "clipboard")]
    [InlineData("clupboard", "clipboard; clip-board", "clipboard")]
    [InlineData("lipboard", "clipboard", "clipboard")]
    [InlineData("clipboardx", "clipboard", "clipboard")]
    [InlineData("plna", "pla", "pla")]
    [InlineData("plne", "pine plane", "pine")]
    public void FindsOneEdit(string queryWord, string field, string expected)
    {
        var suggestion = SpellingSuggestion.Create(queryWord, caseSensitive: false, CancellationToken.None);

        Assert.NotNull(suggestion);
        Assert.Equal(expected, suggestion.FindIn(field));
    }

    /// <summary>Rejects fragments of other tokens, exact words and words with two edits.</summary>
    [Theory]
    [InlineData("clipboard123")]
    [InlineData("123clipboard")]
    [InlineData("clipboard²")]
    [InlineData("Ⅰclipboard")]
    [InlineData("clipboard_")]
    [InlineData("archive_clipboard")]
    [InlineData("xclipboardx")]
    [InlineData("clip-board")]
    [InlineData("CLPBOARD")]
    [InlineData("clupboerd")]
    public void SkipsIncompleteOrDistantWords(string field)
    {
        var suggestion = SpellingSuggestion.Create("clpboard", caseSensitive: false, CancellationToken.None);

        Assert.NotNull(suggestion);
        Assert.Null(suggestion.FindIn(field));
    }

    /// <summary>Applies the selected case rules while ignoring edits that only change case.</summary>
    [Fact]
    public void HonorsCaseSensitivity()
    {
        var strict = SpellingSuggestion.Create("Clpboard", caseSensitive: true, CancellationToken.None);
        var insensitive = SpellingSuggestion.Create("Clpboard", caseSensitive: false, CancellationToken.None);
        var caseOnly = SpellingSuggestion.Create("aAbc", caseSensitive: true, CancellationToken.None);
        var singleCaseChange = SpellingSuggestion.Create("clipboard", caseSensitive: true, CancellationToken.None);

        Assert.NotNull(strict);
        Assert.NotNull(insensitive);
        Assert.NotNull(caseOnly);
        Assert.NotNull(singleCaseChange);
        Assert.Equal("Clipboard", strict.FindIn("clipboard Clipboard"));
        Assert.Equal("clipboard", insensitive.FindIn("clipboard Clipboard"));
        Assert.Null(caseOnly.FindIn("Aabc"));
        Assert.Null(singleCaseChange.FindIn("Clipboard"));
    }

    /// <summary>Uses Unicode letters as units and keeps combining marks attached during edits.</summary>
    [Theory]
    [InlineData("првиет", "привет", "привет")]
    [InlineData("a\U00010428bc", "\U00010428abc", "\U00010428abc")]
    [InlineData("ab\U00010400c", "ab\U00010428yc", "ab\U00010428yc")]
    [InlineData("ca\u0301fe", "cfa\u0301e", "cfa\u0301e")]
    [InlineData("abcd\u0301", "abc\u0301d", null)]
    public void ComparesUnicodeLetters(string queryWord, string field, string? expected)
    {
        var suggestion = SpellingSuggestion.Create(queryWord, caseSensitive: false, CancellationToken.None);

        Assert.NotNull(suggestion);
        Assert.Equal(expected, suggestion.FindIn(field));
    }

    /// <summary>Ignores malformed UTF-16 while continuing to read complete words elsewhere.</summary>
    [Fact]
    public void SkipsMalformedUtf16()
    {
        Assert.Null(SpellingSuggestion.Create("clp\uD800board", caseSensitive: false, CancellationToken.None));

        var suggestion = SpellingSuggestion.Create("clpboard", caseSensitive: false, CancellationToken.None);
        Assert.NotNull(suggestion);
        Assert.Null(suggestion.FindIn("\uD800clipboard clipboard\uDC00"));
        Assert.Equal("clipboard", suggestion.FindIn("\uDC00bad, clipboard"));
    }

    /// <summary>Only accepts standalone query words within the allowed letter range.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("a\u0301bc")]
    [InlineData("abc1")]
    [InlineData("_abcd")]
    [InlineData("abcd ef")]
    [InlineData("abcdefghijklmnopqrstuvwxyzabcdefg")]
    public void RejectsIneligibleQueries(string? queryWord)
    {
        Assert.Null(SpellingSuggestion.Create(queryWord, caseSensitive: false, CancellationToken.None));
    }

    /// <summary>A long sequence of combining marks cannot become a query or a large button label.</summary>
    [Fact]
    public void OversizedTextElementsStayOutOfTheSuggestion()
    {
        var oversized = "word" + new string('\u0301', 140);
        Assert.Null(SpellingSuggestion.Create(oversized, false, CancellationToken.None));
        var spelling = SpellingSuggestion.Create("work", false, CancellationToken.None);
        Assert.NotNull(spelling);
        Assert.Equal("word", spelling.FindIn(oversized + " word"));
    }

    /// <summary>Allows a single inserted letter after the longest query.</summary>
    [Fact]
    public void FindsLongWord()
    {
        var queryWord = new string('a', 32);
        var suggestion = SpellingSuggestion.Create(queryWord, caseSensitive: true, CancellationToken.None);
        Assert.NotNull(suggestion);

        Assert.Equal(queryWord + "b", suggestion.FindIn(queryWord + "b"));
        Assert.Null(suggestion.FindIn(queryWord + "bc"));
    }

    /// <summary>Requires a known word boundary even when a field ends at the scan limit.</summary>
    [Fact]
    public void SkipsWordsCutOffByTheFieldLimit()
    {
        const int fieldLimit = 16_384;
        const string word = "clipboard";
        var suggestion = SpellingSuggestion.Create("clpboard", caseSensitive: false, CancellationToken.None);
        Assert.NotNull(suggestion);

        var prefix = new string(' ', fieldLimit - word.Length);
        Assert.Null(suggestion.FindIn(prefix + word + "x"));
        Assert.Equal(word, suggestion.FindIn(prefix + word));
        Assert.Equal(word, suggestion.FindIn(prefix[1..] + word + " tail"));
    }

    /// <summary>Shares the input budget across fields and ignores any token cut off at that limit.</summary>
    [Fact]
    public void StopsAtTheSearchLimit()
    {
        const int fieldLimit = 16_384;
        const int searchLimit = 4 * 1024 * 1024;
        var emptyField = new string(' ', fieldLimit);
        var suggestion = SpellingSuggestion.Create("clpboard", caseSensitive: false, CancellationToken.None);
        Assert.NotNull(suggestion);

        for (var consumed = 0; consumed < searchLimit - fieldLimit; consumed += fieldLimit)
        {
            Assert.Null(suggestion.FindIn(emptyField));
            Assert.False(suggestion.Exhausted);
        }
        Assert.Null(suggestion.FindIn(emptyField[8..]));
        Assert.Null(suggestion.FindIn("clipboard"));
        Assert.True(suggestion.Exhausted);
        Assert.Null(suggestion.FindIn("clipboard"));
    }

    /// <summary>Observes the search's cancellation before reading another field.</summary>
    [Fact]
    public void ObservesCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        var suggestion = SpellingSuggestion.Create("clpboard", caseSensitive: false, cancellation.Token);
        Assert.NotNull(suggestion);

        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => suggestion.FindIn("clipboard"));
    }
}
