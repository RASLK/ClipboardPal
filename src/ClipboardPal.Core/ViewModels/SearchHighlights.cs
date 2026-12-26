using ClipboardPal.Core.Models;

namespace ClipboardPal.Core.ViewModels;

/// <summary>Identifies the source presentation of a match, including its trimming rules.</summary>
public enum SearchHighlightField
{
    Title,
    Card,
    Preview
}

/// <summary>A nonempty UTF-16 interval in the displayed text.</summary>
public readonly record struct SearchHighlightRange(int Start, int Length);

/// <summary>
/// A bounded result of the worker search. Only the matching generation publishes it.
/// Rendering looks up prepared intervals and never evaluates a regular expression.
/// </summary>
public sealed class SearchHighlights
{
    /// <summary>Maximum UTF-16 prefix shared by preview rendering and the search worker.</summary>
    public const int MaxCharacters = 16_384;
    internal const int MaxRanges = 16;
    // Cover every field of every result at the highest limit available in Settings.
    // A manually edited profile cannot increase this presentation budget.
    private const int MaxFields = 3 * 1_000;
    private readonly Dictionary<(ClipItem, SearchHighlightField), FieldMatches> _fields = [];
    internal bool IsEmpty => _fields.Count == 0;
    internal bool IsFull => _fields.Count >= MaxFields;

    /// <summary>Keeps the captured field alongside its visible prefix offset to reject stale bindings.</summary>
    private sealed record FieldMatches(string Source, int Offset)
    {
        internal List<SearchHighlightRange> Ranges { get; } = [];
    }

    /// <summary>Returns ranges within the current text, excluding generated ellipses and stale or recycled cards.</summary>
    public IReadOnlyList<SearchHighlightRange> For(ClipItem? item, SearchHighlightField field, string? displayed)
    {
        if (item is null || string.IsNullOrEmpty(displayed) ||
            !_fields.TryGetValue((item, field), out var matches))
        {
            return [];
        }

        var source = matches.Source.AsSpan(matches.Offset);
        var length = displayed.Length;
        if (field == SearchHighlightField.Preview && source.Length > MaxCharacters && displayed[^1] == '…')
        {
            length--;
        }
        if (length > source.Length || !source[..length].SequenceEqual(displayed.AsSpan(0, length)))
        {
            return [];
        }
        var ranges = matches.Ranges;
        if (ranges[^1].Start + ranges[^1].Length <= length)
        {
            return ranges;
        }

        var visible = new List<SearchHighlightRange>();
        foreach (var range in ranges)
        {
            if (range.Start >= length)
            {
                break;
            }
            visible.Add(range with { Length = Math.Min(range.Length, length - range.Start) });
        }
        return visible;
    }

    /// <summary>Adds one match, clipping it to the displayed prefix and merging overlapping layout alternatives.</summary>
    internal void Add(ClipItem item, SearchHighlightField field, string source, int offset, int index, int length)
    {
        var start = Math.Max(index - offset, 0);
        var end = Math.Min(index + length - offset, MaxCharacters);
        if (length <= 0 || start >= end)
        {
            return;
        }

        var key = (item, field);
        if (!_fields.TryGetValue(key, out var matches))
        {
            if (IsFull)
            {
                return;
            }
            _fields.Add(key, matches = new FieldMatches(source, offset));
        }

        var ranges = matches.Ranges;
        var pos = 0;
        while (pos < ranges.Count && ranges[pos].Start + ranges[pos].Length < start)
        {
            pos++;
        }
        if (pos == MaxRanges)
        {
            return;
        }
        while (pos < ranges.Count && ranges[pos].Start <= end)
        {
            var adjacent = ranges[pos];
            start = Math.Min(start, adjacent.Start);
            end = Math.Max(end, adjacent.Start + adjacent.Length);
            ranges.RemoveAt(pos);
        }
        ranges.Insert(pos, new SearchHighlightRange(start, end - start));
        if (ranges.Count > MaxRanges)
        {
            ranges.RemoveAt(MaxRanges);
        }
    }
}
