using System.Buffers;
using System.Globalization;
using System.Text;

namespace ClipboardPal.Core.ViewModels;

/// <summary>Looks for one spelling edit in the eligible fields of a single search.</summary>
internal sealed class SpellingSuggestion
{
    private const int MinQueryLetters = 4;
    private const int MaxQueryLetters = 32;
    // A single letter may carry arbitrarily many marks. Bound the text passed to the UI too.
    private const int MaxWordCharacters = 128;
    private const int MaxFieldCharacters = 16_384;
    private const int MaxSearchCharacters = 4 * 1024 * 1024;
    private const int CancellationInterval = 256;

    private readonly string _query;
    private readonly string _leadingSpace;
    private readonly string _trailingSpace;
    private readonly int[] _queryOffsets;
    private readonly StringComparison _comparison;
    private readonly CancellationToken _cancellationToken;
    private int _remainingCharacters = MaxSearchCharacters;

    /// <summary>Stores the query and its letter boundaries for reuse across fields.</summary>
    private SpellingSuggestion(string original, string query, int[] queryOffsets, bool caseSensitive,
        CancellationToken cancellationToken)
    {
        _query = query;
        var start = original.Length - original.AsSpan().TrimStart().Length;
        _leadingSpace = original[..start];
        _trailingSpace = original[(start + query.Length)..];
        _queryOffsets = queryOffsets;
        _comparison = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        _cancellationToken = cancellationToken;
    }

    /// <summary>Whether this search has used its shared field input budget.</summary>
    internal bool Exhausted => _remainingCharacters == 0;
    internal int WordLength => _query.Length;

    /// <summary>Prepares a single query word with four to thirty-two Unicode letters.</summary>
    internal static SpellingSuggestion? Create(string? queryWord, bool caseSensitive, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrEmpty(queryWord) || queryWord.Length > MaxWordCharacters)
        {
            return null;
        }

        var original = queryWord;
        queryWord = original.Trim();
        var nextCancellationCheck = 0;
        var (end, _, isWord) = ReadToken(queryWord, 0, cancellationToken, ref nextCancellationCheck);
        if (!isWord || end != queryWord.Length)
        {
            return null;
        }

        Span<int> offsets = stackalloc int[MaxQueryLetters + 1];
        var count = GetLetterOffsets(queryWord, offsets);
        return count >= MinQueryLetters
            ? new SpellingSuggestion(original, queryWord, offsets[..(count + 1)].ToArray(), caseSensitive, cancellationToken)
            : null;
    }

    /// <summary>Returns the first complete word one spelling edit away, preserving its source spelling.</summary>
    internal string? FindIn(string? field)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        if (Exhausted || string.IsNullOrEmpty(field))
        {
            return null;
        }

        var length = Math.Min(Math.Min(field.Length, MaxFieldCharacters), _remainingCharacters);
        _remainingCharacters -= length;
        var prefix = field.AsSpan(0, length);
        var queryCount = _queryOffsets.Length - 1;
        Span<int> offsets = stackalloc int[MaxQueryLetters + 2];
        var nextCancellationCheck = 0;

        for (var start = 0; start < length;)
        {
            var (end, next, isWord) = ReadToken(prefix, start, _cancellationToken, ref nextCancellationCheck);
            // A delimiter inside the prefix or the actual end of the field proves the word is complete.
            if (isWord && end - start >= queryCount - 1 && end - start <= MaxWordCharacters &&
                (end < length || length == field.Length) &&
                prefix[..start].EndsWith(_leadingSpace.AsSpan()) && prefix[end..].StartsWith(_trailingSpace.AsSpan()))
            {
                var word = prefix[start..end];
                var count = GetLetterOffsets(word, offsets);
                if (Math.Abs(count - queryCount) <= 1 &&
                    IsSingleEdit(word, offsets[..(count + 1)]) &&
                    !word.Equals(_query, StringComparison.OrdinalIgnoreCase))
                {
                    _cancellationToken.ThrowIfCancellationRequested();
                    return word.ToString();
                }
            }
            start = next;
        }

        _cancellationToken.ThrowIfCancellationRequested();
        return null;
    }

    /// <summary>Reads a token and its delimiter, keeping adjacent numeric, connector and malformed text together.</summary>
    private static (int End, int Next, bool IsWord) ReadToken(ReadOnlySpan<char> text, int start,
        CancellationToken cancellationToken, ref int nextCancellationCheck)
    {
        var isWord = true;
        var index = start;
        while (index < text.Length)
        {
            if (index >= nextCancellationCheck)
            {
                cancellationToken.ThrowIfCancellationRequested();
                nextCancellationCheck = index + CancellationInterval;
            }

            if (Rune.DecodeFromUtf16(text[index..], out var rune, out var units) != OperationStatus.Done)
            {
                isWord = false;
                index++;
                continue;
            }

            switch (Rune.GetUnicodeCategory(rune))
            {
                case UnicodeCategory.UppercaseLetter:
                case UnicodeCategory.LowercaseLetter:
                case UnicodeCategory.TitlecaseLetter:
                case UnicodeCategory.ModifierLetter:
                case UnicodeCategory.OtherLetter:
                    break;
                case UnicodeCategory.NonSpacingMark:
                case UnicodeCategory.SpacingCombiningMark:
                case UnicodeCategory.EnclosingMark:
                    isWord &= index != start;
                    break;
                case UnicodeCategory.DecimalDigitNumber:
                case UnicodeCategory.LetterNumber:
                case UnicodeCategory.OtherNumber:
                case UnicodeCategory.ConnectorPunctuation:
                case UnicodeCategory.Format:
                    isWord = false;
                    break;
                default:
                    return (index, index + units, isWord && index > start);
            }

            index += units;
        }

        return (index, index, isWord && index > start);
    }

    /// <summary>Records letter boundaries including attached marks, or returns zero if there is no room.</summary>
    private static int GetLetterOffsets(ReadOnlySpan<char> word, Span<int> offsets)
    {
        var count = 0;
        offsets[0] = 0;
        for (var start = 0; start < word.Length;)
        {
            Rune.DecodeFromUtf16(word[start..], out var rune, out _);
            if (Rune.IsLetter(rune) && ++count == offsets.Length)
            {
                return 0;
            }

            // A combining mark can form its own text element. Keep it with the preceding letter.
            start += StringInfo.GetNextTextElementLength(word[start..]);
            offsets[count] = start;
        }

        return count;
    }

    /// <summary>Checks for a single insertion, deletion, substitution or adjacent transposition.</summary>
    private bool IsSingleEdit(ReadOnlySpan<char> word, ReadOnlySpan<int> offsets)
    {
        var query = _query.AsSpan();
        var queryCount = _queryOffsets.Length - 1;
        var wordCount = offsets.Length - 1;
        var index = 0;
        while (index < Math.Min(queryCount, wordCount) &&
               query[_queryOffsets[index].._queryOffsets[index + 1]].Equals(word[offsets[index]..offsets[index + 1]], _comparison))
        {
            index++;
        }

        if (queryCount > wordCount)
        {
            return query[_queryOffsets[index + 1]..].Equals(word[offsets[index]..], _comparison);
        }
        if (queryCount < wordCount)
        {
            return query[_queryOffsets[index]..].Equals(word[offsets[index + 1]..], _comparison);
        }
        if (index == queryCount)
        {
            return false;
        }
        if (query[_queryOffsets[index + 1]..].Equals(word[offsets[index + 1]..], _comparison))
        {
            return true;
        }

        return index + 1 < queryCount &&
               query[_queryOffsets[index].._queryOffsets[index + 1]].Equals(word[offsets[index + 1]..offsets[index + 2]], _comparison) &&
               query[_queryOffsets[index + 1].._queryOffsets[index + 2]].Equals(word[offsets[index]..offsets[index + 1]], _comparison) &&
               query[_queryOffsets[index + 2]..].Equals(word[offsets[index + 2]..], _comparison);
    }
}
