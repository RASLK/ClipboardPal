using System.Globalization;

namespace ClipboardPal.Core.Services;

/// <summary>Determines how two source texts are interpreted.</summary>
public enum TextComparisonMode
{
    Lines,
    Json
}

/// <summary>Describes a comparison result or the reason a comparison could not be completed.</summary>
public enum TextComparisonStatus
{
    Equal,
    Different,
    InputTooLarge,
    TooManyLinePairs,
    InvalidFirstJson,
    InvalidSecondJson,
    DuplicateFirstJsonKey,
    DuplicateSecondJsonKey,
    JsonExponentOutOfRange
}

/// <summary>Holds the locations and previews for up to two sides of one difference.</summary>
public sealed record TextDifference(string? FirstLocation, string? FirstValue, string? SecondLocation, string? SecondValue);

/// <summary>Holds a bounded comparison result in source order.</summary>
public sealed record TextComparisonResult(TextComparisonStatus Status, IReadOnlyList<TextDifference> Differences, bool HasMoreDifferences = false);

/// <summary>Compares local text snapshots without mutating either input.</summary>
public static partial class TextComparison
{
    public const int MaxInputLength = 512 * 1024;
    public const int MaxDifferences = 200;
    private const int MaxLinePairs = 1_000_000;
    private const int MaxPreviewLength = 240;

    /// <summary>Compares two sources in selection order within fixed input, work and output limits.</summary>
    public static TextComparisonResult Compare(string first, string second, TextComparisonMode mode,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (first.Length > MaxInputLength || second.Length > MaxInputLength)
        {
            return new(TextComparisonStatus.InputTooLarge, []);
        }
        return mode switch
        {
            TextComparisonMode.Lines => CompareLines(first, second, cancellationToken),
            TextComparisonMode.Json => CompareJson(first, second, cancellationToken),
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };
    }

    /// <summary>Compares line contents ordinally, ignoring delimiter style and preserving a final line break.</summary>
    private static TextComparisonResult CompareLines(string first, string second, CancellationToken cancellationToken)
    {
        if (string.Equals(first, second, StringComparison.Ordinal))
        {
            return new(TextComparisonStatus.Equal, []);
        }

        var left = ReadLines(first, cancellationToken);
        var right = ReadLines(second, cancellationToken);
        var start = 0;
        while (start < left.Count && start < right.Count && left[start] == right[start])
        {
            cancellationToken.ThrowIfCancellationRequested();
            start++;
        }

        var leftEnd = left.Count;
        var rightEnd = right.Count;
        while (leftEnd > start && rightEnd > start && left[leftEnd - 1] == right[rightEnd - 1])
        {
            cancellationToken.ThrowIfCancellationRequested();
            leftEnd--;
            rightEnd--;
        }

        List<TextDifference> differences = [];
        if (leftEnd == start || rightEnd == start)
        {
            var complete = AddLineChanges(left, right, start, start, leftEnd, rightEnd, differences, cancellationToken);
            return Finish(differences, complete);
        }
        if ((long)(leftEnd - start) * (rightEnd - start) > MaxLinePairs)
        {
            return new(TextComparisonStatus.TooManyLinePairs, []);
        }

        // The longest common subsequence keeps later matching lines aligned after an insertion or deletion.
        var matches = FindLineMatches(left, right, start, leftEnd, rightEnd, cancellationToken);
        var leftIndex = start;
        var rightIndex = start;
        var leftGap = start;
        var rightGap = start;
        while (leftIndex < leftEnd || rightIndex < rightEnd)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (leftIndex < leftEnd && rightIndex < rightEnd && left[leftIndex] == right[rightIndex])
            {
                if (!AddLineChanges(left, right, leftGap, rightGap, leftIndex, rightIndex, differences, cancellationToken))
                {
                    return Finish(differences, complete: false);
                }
                leftGap = ++leftIndex;
                rightGap = ++rightIndex;
            }
            else if (rightIndex == rightEnd || (leftIndex < leftEnd &&
                matches[leftIndex + 1 - start, rightIndex - start] >= matches[leftIndex - start, rightIndex + 1 - start]))
            {
                leftIndex++;
            }
            else
            {
                rightIndex++;
            }
        }

        var finished = AddLineChanges(left, right, leftGap, rightGap, leftEnd, rightEnd, differences, cancellationToken);
        return Finish(differences, finished);
    }

    /// <summary>Reads CRLF, LF and CR as line delimiters and keeps any final empty line.</summary>
    private static List<string> ReadLines(string text, CancellationToken cancellationToken)
    {
        List<string> lines = [];
        if (text.Length == 0)
        {
            return lines;
        }
        var start = 0;
        while (start < text.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var lineBreak = text.AsSpan(start).IndexOfAny('\r', '\n');
            if (lineBreak < 0)
            {
                break;
            }
            var end = start + lineBreak;
            lines.Add(text[start..end]);
            start = end + (text[end] == '\r' && end + 1 < text.Length && text[end + 1] == '\n' ? 2 : 1);
        }
        lines.Add(text[start..]);
        return lines;
    }

    /// <summary>Computes suffix match lengths for the bounded unmatched text region.</summary>
    private static int[,] FindLineMatches(List<string> first, List<string> second, int start,
        int firstEnd, int secondEnd, CancellationToken cancellationToken)
    {
        var matches = new int[firstEnd - start + 1, secondEnd - start + 1];
        for (var left = firstEnd - 1; left >= start; left--)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (var right = secondEnd - 1; right >= start; right--)
            {
                var i = left - start;
                var j = right - start;
                matches[i, j] = first[left] == second[right]
                    ? matches[i + 1, j + 1] + 1
                    : Math.Max(matches[i + 1, j], matches[i, j + 1]);
            }
        }
        return matches;
    }

    /// <summary>Pairs removals and additions between matching lines and records their original locations.</summary>
    private static bool AddLineChanges(List<string> first, List<string> second, int left, int right,
        int leftEnd, int rightEnd, List<TextDifference> differences, CancellationToken cancellationToken)
    {
        while (left < leftEnd || right < rightEnd)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (differences.Count == MaxDifferences)
            {
                return false;
            }
            differences.Add(new(
                left < leftEnd ? (left + 1).ToString(CultureInfo.InvariantCulture) : null,
                left < leftEnd ? Preview(first[left++]) : null,
                right < rightEnd ? (right + 1).ToString(CultureInfo.InvariantCulture) : null,
                right < rightEnd ? Preview(second[right++]) : null));
        }
        return true;
    }

    /// <summary>Converts a bounded list of differences into a display status.</summary>
    private static TextComparisonResult Finish(List<TextDifference> differences, bool complete) =>
        new(differences.Count == 0 ? TextComparisonStatus.Equal : TextComparisonStatus.Different, differences, !complete);

    /// <summary>Limits displayed source data while marking line breaks and tabs in previews.</summary>
    private static string Preview(string value) => Limit(value, MaxPreviewLength)
        .Replace("\r", "␍", StringComparison.Ordinal)
        .Replace("\n", "␊", StringComparison.Ordinal)
        .Replace("\t", "⇥", StringComparison.Ordinal);

    /// <summary>Shortens a preview without splitting a UTF-16 surrogate pair.</summary>
    private static string Limit(string text, int limit)
    {
        if (text.Length <= limit)
        {
            return text;
        }
        var end = limit - 1;
        if (end > 0 && char.IsHighSurrogate(text[end - 1]))
        {
            end--;
        }
        return text[..end] + "…";
    }
}
