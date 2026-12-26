using ClipboardPal.Core.Models;

namespace ClipboardPal.Core.ViewModels;

public sealed partial class MainViewModel
{
    /// <summary>Invalidates visible text even when the new result keeps the same selected card.</summary>
    private void SetHighlights(SearchHighlights? value)
    {
        if (!ReferenceEquals(Highlights, value))
        {
            Highlights = value;
            OnPropertyChanged(nameof(Highlights));
        }
    }

    private sealed partial class SearchPattern
    {
        // Different fields may reference the very same string instance. Match provenance
        // follows the search predicate, never string identity or a coincidentally equal value.
        private enum Evidence { Hidden, Text, Ocr, Title, Url }

        private SearchHighlights? _highlights;
        private Evidence _regexField;
        private SearchHighlightRange _regexRange;
        internal SearchHighlights? Highlights => _highlights is { IsEmpty: false } ? _highlights : null;

        /// <summary>Collects bounded ranges on the search worker for accepted clips only.</summary>
        internal void RecordHighlights(SearchEntry entry)
        {
            if (_highlights is { IsFull: true } ||
                (_regex is not null && (_regexRange.Length == 0 || _regexField is Evidence.Hidden)) ||
                (_text is null && _qualifiers?.AppHighlights.Count is not > 0 && _qualifiers?.OcrHighlights.Count is not > 0))
            {
                return;
            }

            if (_regex is null || _regexField == Evidence.Title)
            {
                RecordField(entry.Item, SearchHighlightField.Title, entry.DisplayTitle, 0, _terms);
            }
            if ((_regex is null || _regexField == (entry.Text is null ? Evidence.Ocr : Evidence.Text)) &&
                (entry.Text ?? entry.OcrText) is { Length: > 0 } body &&
                (_text is not null || (entry.Text is null && _qualifiers?.OcrHighlights.Count > 0)))
            {
                var offset = CardStart(body);
                RecordField(entry.Item, SearchHighlightField.Card, body, offset, _terms);
                if (entry.Text is null && _qualifiers is not null)
                {
                    foreach (var terms in _qualifiers.OcrHighlights)
                    {
                        RecordField(entry.Item, SearchHighlightField.Card, body, offset, terms);
                    }
                }
            }
            if (entry.Type == ClipItemType.Text &&
                (_regex is null || _regexField == (entry.Text is null ? Evidence.Url : Evidence.Text)))
            {
                RecordField(entry.Item, SearchHighlightField.Preview, entry.Text ?? entry.LinkUrl, 0, _terms);
            }
            if (entry.TitleFromApp && _qualifiers is not null)
            {
                foreach (var terms in _qualifiers.AppHighlights)
                {
                    RecordField(entry.Item, SearchHighlightField.Title, entry.DisplayTitle, 0, terms);
                }
            }
        }

        /// <summary>Mirrors leading newline trimming. A regex hit wholly inside the trimmed part is invisible.</summary>
        private int CardStart(string body)
        {
            var limit = _regex is null ? body.Length : _regexRange.Start + _regexRange.Length;
            var offset = 0;
            while (offset < limit && body[offset] is '\r' or '\n')
            {
                _cancellationToken.ThrowIfCancellationRequested();
                var span = body.AsSpan(offset, Math.Min(4096, limit - offset));
                var first = span.IndexOfAnyExcept('\r', '\n');
                if (first >= 0)
                {
                    return offset + first;
                }
                offset += span.Length;
            }
            return offset;
        }

        /// <summary>Maps a real source field to the corresponding card or expanded preview.</summary>
        private void RecordField(ClipItem item, SearchHighlightField field, string? value, int offset,
            (string Variant, StringComparison Comparison)[] terms)
        {
            if (string.IsNullOrEmpty(value) || offset >= value.Length)
            {
                return;
            }
            if (_regex is not null)
            {
                if (_regexRange.Length > 0)
                {
                    (_highlights ??= new()).Add(item, field, value, offset, _regexRange.Start, _regexRange.Length);
                }
                return;
            }

            var length = Math.Min(value.Length - offset, SearchHighlights.MaxCharacters);
            foreach (var (variant, comparison) in terms)
            {
                if (variant.Length == 0 || variant.Length > value.Length - offset)
                {
                    continue;
                }
                // Include enough trailing characters to verify a match crossing the visible edge.
                // Add clips the result back to the prefix and never marks the generated ellipsis.
                var span = value.AsSpan(offset, Math.Min(value.Length - offset, length + variant.Length - 1));
                var index = 0;
                for (var n = 0; n < SearchHighlights.MaxRanges && index < length; n++)
                {
                    var found = span[index..].IndexOf(variant, comparison);
                    if (found < 0 || found >= length - index)
                    {
                        break;
                    }
                    index += found;
                    (_highlights ??= new()).Add(item, field, value, offset, offset + index, variant.Length);
                    index += variant.Length;
                }
            }
        }
    }
}
