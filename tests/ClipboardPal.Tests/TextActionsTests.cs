using System.Text.Json;
using ClipboardPal.Core.Services;

namespace ClipboardPal.Tests;

public sealed class TextActionsTests
{
    /// <summary>Preserves JSON number tokens and processes a payload larger than the detection limit.</summary>
    [Fact]
    public void JsonFormattingPreservesNumbersAndTheEntirePayload()
    {
        var payload = new string('x', 350_000);
        var input = "{\"integer\":9007199254740993,\"decimal\":-0.123456789012345678901,\"exponent\":1.00e+300,\"payload\":\"" + payload + "\"}";
        Assert.Equal(TextAction.FormatJson, TextActions.Detect(input)[0]);
        Assert.True(TextActions.TryApply(input, TextAction.FormatJson, out var pretty));
        Assert.Contains('\n', pretty);
        Assert.True(TextActions.TryApply(pretty, TextAction.CompactJson, out var compact));
        Assert.Equal(input, compact);
    }

    /// <summary>Rejects malformed JSON without yielding a replacement.</summary>
    [Theory]
    [InlineData("{]")]
    [InlineData("{\"x\":1,}")]
    [InlineData("{} {}")]
    public void InvalidJsonDoesNotYieldAReplacement(string input)
    {
        Assert.Empty(TextActions.Detect(input));
        Assert.False(TextActions.TryApply(input, TextAction.FormatJson, out var output));
        Assert.Empty(output);
    }

    /// <summary>Serializes exact string values with logical blank lines and Unicode intact.</summary>
    [Fact]
    public void JsonLinesRetainDataAndOmitThePhantomFinalLine()
    {
        const string input = " 001 \r\n\r\n\"quoted\"\rvalue\\🧪\n";
        Assert.True(TextActions.TryApply(input, TextAction.LinesToJson, out var output));
        using var document = JsonDocument.Parse(output);
        Assert.Equal(new[] { " 001 ", "", "\"quoted\"", "value\\🧪" }, document.RootElement.EnumerateArray().Select(value => value.GetString()));
        Assert.False(TextActions.TryApply(new string('\ud800', 1), TextAction.LinesToJson, out _));
    }

    /// <summary>Quotes SQL text values, including apostrophes, apparent SQL syntax and values with leading zeroes.</summary>
    [Fact]
    public void SqlInQuotesEachLineAsText()
    {
        const string fragmentLikeText = "text'); SELECT 'value";
        const string input = "001\n O'Reilly \n\n" + fragmentLikeText + "\n";
        Assert.True(TextActions.TryApply(input, TextAction.LinesToSqlIn, out var output));
        Assert.Equal("IN ('001', ' O''Reilly ', '', 'text''); SELECT ''value')", output);
    }

    /// <summary>Rejects SQL controls, invalid Unicode and backslash escapes rather than emitting ambiguous literals.</summary>
    [Theory]
    [InlineData("with\\escape")]
    [InlineData("with\0control")]
    [InlineData("with\tcontrol")]
    [InlineData("")]
    public void SqlRejectsValuesWithoutSafeLiteralRepresentation(string input)
    {
        Assert.False(TextActions.TryApply(input, TextAction.LinesToSqlIn, out var output));
        Assert.Empty(output);
        Assert.False(TextActions.TryApply(new string('\ud800', 1), TextAction.LinesToSqlIn, out _));
    }

    /// <summary>Sorts ordinally and removes only exact duplicates while keeping the first occurrence and line endings.</summary>
    [Fact]
    public void SortAndDeduplicateKeepBlankLinesAndDistinguishCaseAndSpacing()
    {
        const string input = "b\r\na\r\nA\r\n\r\nb\r\n a\r\n";
        Assert.True(TextActions.TryApply(input, TextAction.SortLines, out var sorted));
        Assert.Equal("\r\n a\r\nA\r\na\r\nb\r\nb\r\n", sorted);
        Assert.True(TextActions.TryApply(input, TextAction.DistinctLines, out var distinct));
        Assert.Equal("b\r\na\r\nA\r\n\r\n a\r\n", distinct);
        Assert.Contains(TextAction.DistinctLines, TextActions.Detect("a\n\n"));
        Assert.Empty(TextActions.Detect("a\r\n"));
    }

    /// <summary>Generates a canonical version 4 UUID from an empty draft.</summary>
    [Fact]
    public void GeneratesUuid()
    {
        Assert.True(TextActions.TryApply(string.Empty, TextAction.GenerateUuid, out var output));
        Assert.True(Guid.TryParseExact(output, "D", out var uuid));
        Assert.Equal(4, uuid.Version);
        Assert.Contains(output[19], "89ab");
    }

    /// <summary>Supports explicit epoch units and ISO offsets, including dates just before the epoch.</summary>
    [Theory]
    [InlineData("0", TextAction.UnixSecondsToDate, "1970-01-01T00:00:00.0000000Z")]
    [InlineData("-1", TextAction.UnixMillisecondsToDate, "1969-12-31T23:59:59.9990000Z")]
    [InlineData("1970-01-01T03:00:00+03:00", TextAction.DateToUnixSeconds, "0")]
    [InlineData("1969-12-31T23:59:59.999Z", TextAction.DateToUnixMilliseconds, "-1")]
    [InlineData("1970-01-01T00:00:00.0000000Z", TextAction.DateToUnixSeconds, "0")]
    public void TimestampConversionsUseExplicitUnitsAndZone(string input, TextAction action, string expected)
    {
        Assert.True(TextActions.TryApply(input, action, out var output));
        Assert.Equal(expected, output);
    }

    /// <summary>Suggests the conventional timestamp unit and rejects overflow and implicit time zones.</summary>
    [Fact]
    public void TimestampDetectionAvoidsImplicitLocalTime()
    {
        Assert.Equal(TextAction.UnixSecondsToDate, TextActions.Detect(" 1700000000 ")[0]);
        Assert.Equal(TextAction.UnixMillisecondsToDate, TextActions.Detect("1700000000000")[0]);
        Assert.False(TextActions.TryApply("9223372036854775807", TextAction.UnixMillisecondsToDate, out _));
        Assert.False(TextActions.TryApply("2026-02-01T12:34:56", TextAction.DateToUnixSeconds, out _));
    }

    /// <summary>Converts shorthand and full RGB literals and leaves ambiguous bare words out of suggestions.</summary>
    [Theory]
    [InlineData("#aBc", "rgb(170, 187, 204)")]
    [InlineData(" 12abFF ", "rgb(18, 171, 255)")]
    public void HexSupportsShortAndFullForms(string input, string expected)
    {
        Assert.True(TextActions.TryApply(input, TextAction.HexToRgb, out var output));
        Assert.Equal(expected, output);
        Assert.Empty(TextActions.Detect("deface"));
        Assert.False(TextActions.TryApply("#abcdef12", TextAction.HexToRgb, out _));
    }

    /// <summary>Removes repeated known trackers without reserializing the URL or its remaining query fields.</summary>
    [Theory]
    [InlineData(" https://EXAMPLE.test/%7e?b=%2b+%20&UTM_SOURCE=x&b=2&%75tm_medium=y&ref=home#part?x=1 ",
        " https://EXAMPLE.test/%7e?b=%2b+%20&b=2&ref=home#part?x=1 ")]
    [InlineData("https://example.test/a?fbclid=x&fbclid=y#frag", "https://example.test/a#frag")]
    [InlineData("https://example.test/a?utm_source=x&keep=&bare", "https://example.test/a?keep=&bare")]
    public void CleanUrlPreservesUnrelatedComponents(string input, string expected)
    {
        Assert.Contains(TextAction.RemoveUrlTracking, TextActions.Detect(input));
        Assert.True(TextActions.TryApply(input, TextAction.RemoveUrlTracking, out var output));
        Assert.Equal(expected, output);
    }

    /// <summary>Skips signed, credentialed, ambiguous or non-web URLs and leaves unknown query fields alone.</summary>
    [Theory]
    [InlineData("https://example.test/?utm_source=sample&X-Amz-Signature=synthetic")]
    [InlineData("https://example.test/?utm_source=sample&%73ig=synthetic")]
    [InlineData("https://example.test/?utm_source=sample;id=5")]
    [InlineData("https://user@example.test/?utm_source=sample")]
    [InlineData("https://example.test/#fragment?utm_source=sample")]
    [InlineData("ftp://example.test/?utm_source=sample")]
    [InlineData("https://example.test/?utm_unknown=x&ref=sample")]
    public void CleanUrlRejectsAmbiguousChanges(string input)
    {
        Assert.DoesNotContain(TextAction.RemoveUrlTracking, TextActions.Detect(input));
        Assert.False(TextActions.TryApply(input, TextAction.RemoveUrlTracking, out _));
    }

    /// <summary>Performs one decoding pass and keeps unescaped text and literal plus signs.</summary>
    [Theory]
    [InlineData("a%20b+c", "a b+c")]
    [InlineData("+ café/%E2%82%AC/%f0%9f%a7%aa", "+ café/€/🧪")]
    [InlineData("%2520%25ZZ", "%20%ZZ")]
    [InlineData("обычный текст + 日本語", "обычный текст + 日本語")]
    public void UrlDecodePreservesTextOutsideEscapes(string input, string expected)
    {
        Assert.True(TextActions.TryApply(input, TextAction.UrlDecode, out var output));
        Assert.Equal(expected, output);
    }

    /// <summary>Rejects an entire transformation when any triplet or UTF-8 sequence is malformed.</summary>
    [Theory]
    [InlineData("a%20b%ZZ")]
    [InlineData("a%20b%")]
    [InlineData("a%20b%2")]
    [InlineData("%20%E2%28%A1")]
    [InlineData("%20%F0%9F%AA")]
    [InlineData("%E2%82plain%AC")]
    [InlineData("%C0%AF")]
    [InlineData("%ED%A0%80")]
    [InlineData("%F4%90%80%80")]
    public void UrlDecodeRejectsMalformedEscapesWithoutPartialOutput(string input)
    {
        Assert.False(TextActions.TryApply(input, TextAction.UrlDecode, out var output));
        Assert.Empty(output);
    }

    /// <summary>Handles a large draft with adjacent multibyte escapes without truncating the tail.</summary>
    [Fact]
    public void UrlDecodePreservesTheEntireLargeDraft()
    {
        const int repeats = 20_000;
        var input = string.Concat(Enumerable.Repeat("%F0%9F%A7%AA%20+", repeats)) + " tail";
        Assert.True(TextActions.TryApply(input, TextAction.UrlDecode, out var output));
        Assert.Equal(string.Concat(Enumerable.Repeat("🧪 +", repeats)) + " tail", output);
        Assert.False(TextActions.TryApply(input + "%80", TextAction.UrlDecode, out _));
    }

    /// <summary>Honors cancellation before performing detection or a transformation.</summary>
    [Fact]
    public void CancelledActionsDoNotStart()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => TextActions.Detect("{}", cancellation.Token));
        Assert.Throws<OperationCanceledException>(() => TextActions.TryApply("{}", TextAction.FormatJson, out _, cancellation.Token));
    }
}
