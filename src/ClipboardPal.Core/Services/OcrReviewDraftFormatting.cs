using System.Text.RegularExpressions;

namespace ClipboardPal.Core.Services;

/// <summary>Local formatting choices for already recognized text.</summary>
public enum OcrReviewDraftMode { Text, Code, Columns, Numbers }

/// <summary>Prepares a candidate without mutating the OCR result or the current draft.</summary>
public static class OcrReviewDraftFormatting
{
    private static readonly Regex LineBreak = new("(\r\n|[\r\n])");
    private static readonly Regex ColumnGap = new(@"(?<=\S) {2,}(?=\S)");
    private static readonly Regex Number = new(@"^[+\-−]?\p{Nd}+(?:[.,]\p{Nd}+)?$", RegexOptions.NonBacktracking);

    /// <summary>Formats the draft conservatively, preserving every original line separator.</summary>
    public static string Preview(string draft, OcrReviewDraftMode mode)
    {
        if (mode == OcrReviewDraftMode.Code)
        {
            return draft;
        }

        // Captured separators occupy odd indexes. Only the line contents are candidates for editing.
        var parts = LineBreak.Split(draft);
        if (mode == OcrReviewDraftMode.Columns && !HasConsistentColumns(parts))
        {
            return draft;
        }
        for (var index = 0; index < parts.Length; index += 2)
        {
            var line = parts[index];
            parts[index] = mode switch
            {
                OcrReviewDraftMode.Text => line.TrimEnd(' ', '\t'),
                OcrReviewDraftMode.Columns => ColumnGap.Replace(line, "\t"),
                OcrReviewDraftMode.Numbers => TrimNumericLine(line),
                _ => throw new ArgumentOutOfRangeException(nameof(mode))
            };
        }
        return string.Concat(parts);
    }

    /// <summary>Requires two or more nonblank rows with a matching number of explicit gaps.</summary>
    private static bool HasConsistentColumns(string[] parts)
    {
        var columnGaps = 0;
        var rows = 0;
        for (var index = 0; index < parts.Length; index += 2)
        {
            var line = parts[index];
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }
            // Existing tabs already encode separators. Mixed separators are ambiguous.
            if (line.Contains('\t'))
            {
                return false;
            }
            var gaps = ColumnGap.Count(line);
            if (gaps == 0 || (rows > 0 && gaps != columnGaps))
            {
                return false;
            }
            columnGaps = gaps;
            rows++;
        }
        return rows >= 2;
    }

    /// <summary>Trims the outside of an already recognizable number without parsing its value.</summary>
    private static string TrimNumericLine(string line)
    {
        var trimmed = line.Trim(' ', '\t');
        return Number.IsMatch(trimmed) ? trimmed : line;
    }
}
