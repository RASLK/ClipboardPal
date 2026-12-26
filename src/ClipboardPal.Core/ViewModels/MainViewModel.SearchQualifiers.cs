using System.Globalization;
using System.Text;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;

namespace ClipboardPal.Core.ViewModels;

public sealed partial class MainViewModel
{
    /// <summary>Prepares literal substring variants using the current case and keyboard-layout rules.</summary>
    private static (string Variant, StringComparison Comparison)[] LiteralSearchTerms(string text, bool caseSensitive) =>
        [.. LayoutText.SearchVariants(text).Select(variant => (variant,
            caseSensitive && string.Equals(variant, text, StringComparison.Ordinal)
                ? StringComparison.Ordinal
                : StringComparison.OrdinalIgnoreCase))];

    /// <summary>Checks whether a field contains any literal variant of the query.</summary>
    private static bool MatchesLiteral(string? value, (string Variant, StringComparison Comparison)[] terms)
    {
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        foreach (var (variant, comparison) in terms)
        {
            // A Russian keyboard alternative cannot start inside an ASCII-only field.
            // Avoid the full Unicode ignore-case scan on long code and OCR fragments.
            if (value.Length >= 64 && variant.Length > 0 &&
                variant[0] is >= 'А' and <= 'я' or 'Ё' or 'ё' && Ascii.IsValid(value))
            {
                continue;
            }
            if (value.Contains(variant, comparison))
            {
                return true;
            }
        }
        return false;
    }

    private enum SearchQualifier
    {
        Type,
        App,
        Pinned,
        Before,
        After,
        Ocr
    }

    private sealed class SearchQualifiers
    {
        private readonly List<Func<SearchEntry, bool>> _conditions = [];
        internal List<(string Variant, StringComparison Comparison)[]> AppHighlights { get; } = [];
        internal List<(string Variant, StringComparison Comparison)[]> OcrHighlights { get; } = [];

        public string? Text { get; }
        public int FreeTokenStart { get; private set; } = -1;

        /// <summary>Extracts complete qualifiers while retaining other text for ordinary substring matching.</summary>
        public SearchQualifiers(string query, bool caseSensitive, CancellationToken cancellationToken)
        {
            var trimmed = query.AsSpan().TrimStart();
            if (trimmed[0] == '\\' && QualifierFromToken(trimmed[1..], out _) is not null)
            {
                // A leading escape before a known qualifier name keeps the whole query literal.
                var escape = query.Length - trimmed.Length;
                Text = query.Remove(escape, 1);
                return;
            }

            StringBuilder? remainder = null;
            var remainderStart = 0;
            var offset = 0;
            while (offset < query.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (char.IsWhiteSpace(query[offset]))
                {
                    offset++;
                    continue;
                }

                var start = offset;
                var quoted = false;
                do
                {
                    if ((offset & 4095) == 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                    }
                    if (query[offset] == '"')
                    {
                        quoted = !quoted;
                    }
                    offset++;
                }
                while (offset < query.Length && (quoted || !char.IsWhiteSpace(query[offset])));

                var token = query.AsSpan(start, offset - start);
                if (quoted || QualifierFromToken(token, out var value) is not { } qualifier ||
                    ParseCondition(qualifier, value, caseSensitive) is not { } condition)
                {
                    // Track the original span. The same word may also occur inside a quoted qualifier.
                    FreeTokenStart = start;
                    continue;
                }
                _conditions.Add(condition);
                remainder ??= new StringBuilder();
                AppendText(remainder, query.AsSpan(remainderStart, start - remainderStart));
                remainderStart = offset;
            }

            if (remainder is null)
            {
                Text = query;
                return;
            }
            AppendText(remainder, query.AsSpan(remainderStart));
            Text = remainder.Length == 0 ? null : remainder.ToString();
        }

        /// <summary>Appends text between qualifiers, preserving whitespace within each fragment.</summary>
        private static void AppendText(StringBuilder remainder, ReadOnlySpan<char> fragment)
        {
            fragment = fragment.Trim();
            if (fragment.IsEmpty)
            {
                return;
            }
            if (remainder.Length != 0)
            {
                remainder.Append(' ');
            }
            remainder.Append(fragment);
        }

        /// <summary>Identifies a recognized qualifier name and returns the raw value after its colon.</summary>
        private static SearchQualifier? QualifierFromToken(ReadOnlySpan<char> token, out ReadOnlySpan<char> value)
        {
            value = default;
            var colon = token.IndexOf(':');
            if (colon < 1)
            {
                return null;
            }

            value = token[(colon + 1)..];
            var key = token[..colon];
            if (key.Equals("type", StringComparison.OrdinalIgnoreCase)) return SearchQualifier.Type;
            if (key.Equals("app", StringComparison.OrdinalIgnoreCase)) return SearchQualifier.App;
            if (key.Equals("pinned", StringComparison.OrdinalIgnoreCase)) return SearchQualifier.Pinned;
            if (key.Equals("before", StringComparison.OrdinalIgnoreCase)) return SearchQualifier.Before;
            if (key.Equals("after", StringComparison.OrdinalIgnoreCase)) return SearchQualifier.After;
            if (key.Equals("ocr", StringComparison.OrdinalIgnoreCase)) return SearchQualifier.Ocr;
            return null;
        }

        /// <summary>Creates a condition for a valid qualifier value or leaves the entire token as plain text.</summary>
        private Func<SearchEntry, bool>? ParseCondition(SearchQualifier qualifier, ReadOnlySpan<char> value,
            bool caseSensitive)
        {
            if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
            {
                value = value[1..^1];
            }
            if (value.IsWhiteSpace() || value.Contains('"'))
            {
                return null;
            }

            switch (qualifier)
            {
                case SearchQualifier.Type:
                    if (value.Equals("image", StringComparison.OrdinalIgnoreCase))
                    {
                        return static entry => entry.Type == ClipItemType.Image;
                    }
                    if (value.Equals("link", StringComparison.OrdinalIgnoreCase))
                    {
                        return static entry => entry.Type == ClipItemType.Text && HasLink(entry);
                    }
                    if (value.Equals("text", StringComparison.OrdinalIgnoreCase))
                    {
                        return static entry => entry.Type == ClipItemType.Text && !HasLink(entry);
                    }
                    return null;
                case SearchQualifier.Pinned:
                    return bool.TryParse(value, out var pinned) ? entry => entry.IsPinned == pinned : null;
                case SearchQualifier.Before:
                case SearchQualifier.After:
                    if (!DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None,
                            out var date))
                    {
                        return null;
                    }
                    return qualifier == SearchQualifier.Before
                        ? entry => DateOnly.FromDateTime(entry.CreatedAt) < date
                        : entry => DateOnly.FromDateTime(entry.CreatedAt) > date;
                case SearchQualifier.App:
                case SearchQualifier.Ocr:
                    var terms = LiteralSearchTerms(value.ToString(), caseSensitive);
                    // Bound presentation work independently. Repeated application filters
                    // cannot exhaust the OCR budget, and all filters still affect membership.
                    var highlights = qualifier == SearchQualifier.App ? AppHighlights : OcrHighlights;
                    if (highlights.Count < SearchHighlights.MaxRanges &&
                        !highlights.Any(existing => existing.AsSpan().SequenceEqual(terms)))
                    {
                        highlights.Add(terms);
                    }
                    return qualifier == SearchQualifier.App
                        ? entry => MatchesLiteral(entry.SourceApp, terms)
                        : entry => MatchesLiteral(entry.OcrText, terms) || MatchesLiteral(entry.FullImageOcrText, terms);
                default:
                    return null;
            }
        }

        /// <summary>Checks either stored link metadata or older text that has not been enriched.</summary>
        private static bool HasLink(SearchEntry entry) => !string.IsNullOrWhiteSpace(entry.LinkUrl) ||
            UrlDetector.FirstUrl(entry.Text) is not null;

        /// <summary>Requires every recognized qualifier to match the captured clip fields.</summary>
        public bool Matches(SearchEntry entry)
        {
            foreach (var condition in _conditions)
            {
                if (!condition(entry))
                {
                    return false;
                }
            }
            return true;
        }
    }
}
