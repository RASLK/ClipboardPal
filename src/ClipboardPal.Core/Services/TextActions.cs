using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace ClipboardPal.Core.Services;

/// <summary>Text transformations available in the private draft editor.</summary>
public enum TextAction
{
    FormatJson,
    CompactJson,
    LinesToJson,
    LinesToSqlIn,
    SortLines,
    DistinctLines,
    GenerateUuid,
    UnixSecondsToDate,
    UnixMillisecondsToDate,
    DateToUnixSeconds,
    DateToUnixMilliseconds,
    HexToRgb,
    RemoveUrlTracking,
    UrlEncode,
    UrlDecode,
    CamelCase,
    PascalCase,
    SnakeCase,
    NumberLines,
    EncodeBase64,
    DecodeBase64,
    PathName,
    PathDirectory,
    PathToFileUrl,
    FileUrlToPath
}

/// <summary>Detailed reasons for a transformation that could not produce a draft.</summary>
public enum TextActionFailure
{
    None,
    InvalidInput,
    InvalidBase64,
    InvalidUtf8,
    Base64TooLarge,
    InvalidPath
}

/// <summary>Finds and applies local draft transformations using invariant input formats.</summary>
public static partial class TextActions
{
    private const int JsonDetectionLimit = 128 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly string[] IsoDateFormats = ["yyyy-MM-dd'T'HH:mm:sszzz", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz"];

    /// <summary>Suggests operations suited to the draft while leaving generation and general edits to the menu.</summary>
    public static IReadOnlyList<TextAction> Detect(string input, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var trimmed = input.AsSpan().Trim();
        if (trimmed.IsEmpty)
        {
            return [];
        }

        // Check full JSON at operation time. Large drafts can be identified by their outer delimiters.
        if ((trimmed[0], trimmed[^1]) is ('{', '}') or ('[', ']') &&
            (input.Length > JsonDetectionLimit || IsJson(input)))
        {
            return [TextAction.FormatJson, TextAction.CompactJson];
        }

        if (trimmed[0] == '#' && ToRgb(trimmed) is not null)
        {
            return [TextAction.HexToRgb];
        }

        if (TryReadIsoDate(trimmed, out _))
        {
            return [TextAction.DateToUnixSeconds, TextAction.DateToUnixMilliseconds];
        }

        var digitCount = trimmed.Length - (trimmed[0] is '-' or '+' ? 1 : 0);
        if (digitCount == 10 && FromUnixTime(trimmed, milliseconds: false) is not null)
        {
            return [TextAction.UnixSecondsToDate, TextAction.UnixMillisecondsToDate];
        }
        if (digitCount == 13 && FromUnixTime(trimmed, milliseconds: true) is not null)
        {
            return [TextAction.UnixMillisecondsToDate];
        }

        if (CleanTrackingUrl(input, cancellationToken) is not null)
        {
            return [TextAction.RemoveUrlTracking];
        }

        if (input.StartsWith("file://", StringComparison.OrdinalIgnoreCase) &&
            FileUrlToPath(input, cancellationToken) is not null)
        {
            return [TextAction.FileUrlToPath];
        }

        if (TryReadPath(input, out var path))
        {
            if (PathPart(input, path, directory: false) is not null)
            {
                return CanCreateFileUrl(input, path)
                    ? [TextAction.PathName, TextAction.PathDirectory, TextAction.PathToFileUrl]
                    : [TextAction.PathName, TextAction.PathDirectory];
            }

            if (CanCreateFileUrl(input, path))
            {
                return [TextAction.PathToFileUrl];
            }
        }

        if (LooksLikeBase64(input, cancellationToken))
        {
            return [TextAction.DecodeBase64];
        }

        var firstBreak = input.AsSpan().IndexOfAny('\r', '\n');
        if (firstBreak >= 0 && AfterLineBreak(input, firstBreak) < input.Length)
        {
            return [TextAction.LinesToJson, TextAction.LinesToSqlIn, TextAction.SortLines, TextAction.DistinctLines];
        }

        return [];
    }

    /// <summary>Applies an explicit action to the complete draft and reports unsupported input without an output.</summary>
    public static bool TryApply(string input, TextAction action, out string output, CancellationToken cancellationToken = default) =>
        TryApply(input, action, out output, out _, cancellationToken);

    /// <summary>Applies an action and identifies failures the editor can explain more precisely.</summary>
    public static bool TryApply(string input, TextAction action, out string output, out TextActionFailure failure,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        failure = TextActionFailure.InvalidInput;
        string? transformed = action switch
        {
            TextAction.FormatJson => FormatJson(input, indented: true, cancellationToken),
            TextAction.CompactJson => FormatJson(input, indented: false, cancellationToken),
            TextAction.LinesToJson or TextAction.LinesToSqlIn or TextAction.SortLines or TextAction.DistinctLines =>
                TransformLines(input, action, cancellationToken),
            TextAction.GenerateUuid => Guid.NewGuid().ToString("D"),
            TextAction.UnixSecondsToDate => FromUnixTime(input.AsSpan().Trim(), milliseconds: false),
            TextAction.UnixMillisecondsToDate => FromUnixTime(input.AsSpan().Trim(), milliseconds: true),
            TextAction.DateToUnixSeconds => ToUnixTime(input.AsSpan().Trim(), milliseconds: false),
            TextAction.DateToUnixMilliseconds => ToUnixTime(input.AsSpan().Trim(), milliseconds: true),
            TextAction.HexToRgb => ToRgb(input.AsSpan().Trim()),
            TextAction.RemoveUrlTracking => CleanTrackingUrl(input, cancellationToken),
            TextAction.UrlEncode => IsWellFormedText(input) ? Uri.EscapeDataString(input) : null,
            TextAction.UrlDecode => DecodeUrl(input, cancellationToken),
            TextAction.CamelCase or TextAction.PascalCase or TextAction.SnakeCase => ChangeCase(input, action),
            TextAction.NumberLines => string.Join(Environment.NewLine, input.ReplaceLineEndings("\n").Split('\n')
                .Select((line, index) => $"{index + 1}. {line}")),
            TextAction.EncodeBase64 => EncodeBase64(input, out failure),
            TextAction.DecodeBase64 => DecodeBase64(input, out failure),
            TextAction.PathName or TextAction.PathDirectory or TextAction.PathToFileUrl or TextAction.FileUrlToPath =>
                TransformPath(input, action, cancellationToken, out failure),
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        };
        cancellationToken.ThrowIfCancellationRequested();
        output = transformed ?? string.Empty;
        if (transformed is not null)
        {
            failure = TextActionFailure.None;
        }
        return transformed is not null;
    }

    /// <summary>Validates strict JSON without a formatted output for draft suggestions.</summary>
    private static bool IsJson(string input)
    {
        if (!IsWellFormedText(input))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(input);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Writes JSON without converting number tokens through numeric types.</summary>
    private static string? FormatJson(string input, bool indented, CancellationToken cancellationToken)
    {
        if (!IsWellFormedText(input))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(input);
            cancellationToken.ThrowIfCancellationRequested();
            var output = new ArrayBufferWriter<byte>();
            using (var writer = new Utf8JsonWriter(output, new JsonWriterOptions { Indented = indented }))
            {
                document.WriteTo(writer);
            }
            return Encoding.UTF8.GetString(output.WrittenSpan);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            // JsonDocument can accept an escaped unpaired surrogate, which cannot be emitted as valid Unicode.
            return null;
        }
    }

    /// <summary>Rejects unpaired UTF-16 surrogates before writing literals that require valid Unicode.</summary>
    private static bool IsWellFormedText(string input)
    {
        try
        {
            StrictUtf8.GetByteCount(input);
            return true;
        }
        catch (EncoderFallbackException)
        {
            return false;
        }
    }

    /// <summary>Reads logical lines including intentional blanks, treating a final delimiter as a terminator.</summary>
    private static string? TransformLines(string input, TextAction action, CancellationToken cancellationToken)
    {
        if (input.Length == 0)
        {
            return null;
        }

        var lines = new List<string>();
        string? separator = null;
        var trailingSeparator = string.Empty;
        var start = 0;
        while (start < input.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var offset = input.AsSpan(start).IndexOfAny('\r', '\n');
            if (offset < 0)
            {
                lines.Add(input[start..]);
                break;
            }

            var end = start + offset;
            lines.Add(input[start..end]);
            start = AfterLineBreak(input, end);
            separator ??= input[end..start];
            if (start == input.Length)
            {
                trailingSeparator = input[end..start];
            }
        }

        switch (action)
        {
            case TextAction.LinesToJson:
                return LinesAsJson(lines, cancellationToken);
            case TextAction.LinesToSqlIn:
                return LinesAsSqlIn(lines, cancellationToken);
            case TextAction.SortLines:
                lines.Sort(StringComparer.Ordinal);
                return string.Join(separator, lines) + trailingSeparator;
            case TextAction.DistinctLines:
                var seen = new HashSet<string>(StringComparer.Ordinal);
                return string.Join(separator, lines.Where(seen.Add)) + trailingSeparator;
            default:
                throw new ArgumentOutOfRangeException(nameof(action));
        }
    }

    /// <summary>Returns the index after a line break, counting CRLF as one delimiter.</summary>
    private static int AfterLineBreak(string input, int index) =>
        index + (input[index] == '\r' && index + 1 < input.Length && input[index + 1] == '\n' ? 2 : 1);

    /// <summary>Quotes each line as a Unicode JSON string without interpreting numbers or whitespace.</summary>
    private static string? LinesAsJson(IEnumerable<string> lines, CancellationToken cancellationToken)
    {
        var output = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(output))
        {
            writer.WriteStartArray();
            foreach (var line in lines)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!IsWellFormedText(line))
                {
                    return null;
                }
                writer.WriteStringValue(line);
            }
            writer.WriteEndArray();
        }
        return Encoding.UTF8.GetString(output.WrittenSpan);
    }

    /// <summary>Builds a text-only SQL fragment with standard quote doubling and rejects ambiguous escape characters.</summary>
    private static string? LinesAsSqlIn(IEnumerable<string> lines, CancellationToken cancellationToken)
    {
        var output = new StringBuilder("IN (");
        var separator = string.Empty;
        foreach (var line in lines)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsWellFormedText(line) || line.Any(c => c == '\\' || char.IsControl(c)))
            {
                return null;
            }
            output.Append(separator).Append('\'').Append(line.Replace("'", "''", StringComparison.Ordinal)).Append('\'');
            separator = ", ";
        }
        return output.Append(')').ToString();
    }

    /// <summary>Converts a signed Unix value in the chosen unit to ISO 8601 UTC.</summary>
    private static string? FromUnixTime(ReadOnlySpan<char> input, bool milliseconds)
    {
        if (!long.TryParse(input, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value))
        {
            return null;
        }

        try
        {
            var date = milliseconds ? DateTimeOffset.FromUnixTimeMilliseconds(value) : DateTimeOffset.FromUnixTimeSeconds(value);
            return date.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>Converts an ISO 8601 date with an explicit zone to the chosen Unix unit.</summary>
    private static string? ToUnixTime(ReadOnlySpan<char> input, bool milliseconds) => TryReadIsoDate(input, out var date)
        ? (milliseconds ? date.ToUnixTimeMilliseconds() : date.ToUnixTimeSeconds()).ToString(CultureInfo.InvariantCulture)
        : null;

    /// <summary>Parses an ISO 8601 date only when UTC or a numerical offset was supplied.</summary>
    private static bool TryReadIsoDate(ReadOnlySpan<char> input, out DateTimeOffset date)
    {
        if (input.Length is < 20 or > 33)
        {
            date = default;
            return false;
        }

        if (input[^1] == 'Z')
        {
            Span<char> withOffset = stackalloc char[input.Length + 5];
            input[..^1].CopyTo(withOffset);
            "+00:00".CopyTo(withOffset[(input.Length - 1)..]);
            return DateTimeOffset.TryParseExact(withOffset, IsoDateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
        }

        return DateTimeOffset.TryParseExact(input, IsoDateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }

    /// <summary>Converts an RGB hex literal with three or six digits to CSS rgb notation.</summary>
    private static string? ToRgb(ReadOnlySpan<char> input)
    {
        if (!input.IsEmpty && input[0] == '#')
        {
            input = input[1..];
        }
        if (input.Length is not (3 or 6) || !int.TryParse(input, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var hex))
        {
            return null;
        }

        return input.Length == 3
            ? $"rgb({(hex >> 8) * 17}, {((hex >> 4) & 15) * 17}, {(hex & 15) * 17})"
            : $"rgb({hex >> 16}, {(hex >> 8) & 255}, {hex & 255})";
    }

    /// <summary>Converts words using the existing .NET JSON case policy and separator rules.</summary>
    private static string ChangeCase(string input, TextAction action)
    {
        var spaced = JsonNamingPolicy.SnakeCaseLower.ConvertName(input);
        var words = spaced.Split(['_', ' ', '-', '.', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
        {
            return input;
        }
        if (action == TextAction.SnakeCase)
        {
            return string.Join('_', words);
        }

        for (var i = action == TextAction.CamelCase ? 1 : 0; i < words.Length; i++)
        {
            words[i] = char.ToUpperInvariant(words[i][0]) + words[i][1..];
        }
        return string.Concat(words);
    }
}
