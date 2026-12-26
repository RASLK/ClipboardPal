using System.Collections;

namespace ClipboardPal.Core.ViewModels;

/// <summary>A single possible correction, valid only for the search generation that produced it.</summary>
public sealed class SearchCorrection
{
    /// <summary>Keeps the user-entered qualifiers and whitespace intact around the corrected word.</summary>
    internal SearchCorrection(string word, string query, int start, int length)
    {
        Word = word;
        Query = string.Concat(query.AsSpan(0, start), word, query.AsSpan(start + length));
    }

    public string Word { get; }
    internal string Query { get; }
}

public sealed partial class MainViewModel
{
    public SearchCorrection? Correction { get; private set; }
    public bool HasCorrection => Correction is not null;
    public string? CorrectionLabel => Correction is { } current
        ? string.Format(_l10n["panel.suggestCorrection"], current.Word)
        : null;

    /// <summary>Changes only the query after an explicit choice, keeping saved matching modes and list scope.</summary>
    public bool AcceptCorrection(SearchCorrection? suggestion)
    {
        if (suggestion is null || !ReferenceEquals(Correction, suggestion) || !IsEmpty ||
            _searchStopped || _searchSuspended || !_settings.SuggestSearchCorrections)
        {
            return false;
        }

        ApplySearchInputs(_searchInputs with { Text = suggestion.Query }, immediate: true);
        return true;
    }

    /// <summary>Withdraws an obsolete choice as soon as the query or the snapshot changes.</summary>
    private void SetCorrection(SearchCorrection? value)
    {
        if (ReferenceEquals(Correction, value))
        {
            return;
        }

        Correction = value;
        OnPropertyChanged(nameof(Correction));
        OnPropertyChanged(nameof(HasCorrection));
        OnPropertyChanged(nameof(CorrectionLabel));
    }

    private sealed partial class SearchPattern
    {
        /// <summary>Skips allocating a candidate set for regexes, short tokens and disabled profiles.</summary>
        internal SpellingSuggestion? PrepareCorrection(SearchCriteria criteria) =>
            criteria.SuggestCorrections && _qualifiers is { FreeTokenStart: >= 0 }
                ? SpellingSuggestion.Create(_text, criteria.CaseSensitive, _cancellationToken)
                : null;

        /// <summary>Offers the first spelling in display order, never changing which clips can be pasted.</summary>
        internal SearchCorrection? FindCorrection(List<List<SearchEntry>> snapshot, string query,
            SpellingSuggestion spelling, BitArray candidates)
        {
            if (_qualifiers is not { FreeTokenStart: >= 0 } parsed || _text is null || !candidates.HasAnySet())
            {
                return null;
            }

            var position = 0;
            foreach (var batch in snapshot)
            {
                foreach (var entry in batch)
                {
                    _cancellationToken.ThrowIfCancellationRequested();
                    if (spelling.Exhausted)
                    {
                        return null;
                    }
                    if (!candidates[position++])
                    {
                        continue;
                    }

                    // Enrichment can also copy the link title into the editable title. Treat
                    // identical values conservatively because the profile stores no provenance.
                    var word = spelling.FindIn(entry.Text ?? entry.OcrText) ??
                        (entry.StoredTitle == entry.LinkPreviewTitle ? null : spelling.FindIn(entry.StoredTitle));
                    if (word is not null)
                    {
                        return new SearchCorrection(word, query, parsed.FreeTokenStart, spelling.WordLength);
                    }
                }
            }

            return null;
        }
    }
}
