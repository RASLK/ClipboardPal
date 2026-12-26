using ClipboardPal.Core.Services;

namespace ClipboardPal.Core.ViewModels;

public sealed partial class MainViewModel
{
    /// <summary>Captures the current query, filters, and effective matching modes for explicit saving.</summary>
    public SavedSearchCriteria CaptureSavedSearch() => new(Space, SearchText, SearchSource, SearchType,
        SearchTodayOnly, SearchPinnedOnly, UseRegex, _searchInputs.CaseSensitiveOverride ?? _settings.SearchCaseSensitive);

    /// <summary>Applies a collection to its space without changing the saved application preferences.</summary>
    public bool ApplySavedSearch(SavedSearchCriteria criteria)
    {
        if (_searchStopped || _searchSuspended || !SavedSearchStore.CanSaveCriteria(criteria))
        {
            return false;
        }

        // A saved rule only describes the original queue, never a named definition.
        if (criteria.Space == Models.PanelSpace.Queue)
        {
            LeaveNamedQueue();
        }
        var inputs = new SpaceSearchInputs(criteria.Text, criteria.Source, criteria.Type, criteria.PinnedOnly,
            criteria.TodayOnly, criteria.UseRegex, criteria.CaseSensitive);
        if (Space == criteria.Space)
        {
            // An unchanged rule can cross midnight or outlive a previously captured set of fields.
            _searchSnapshot = null;
            ApplySearchInputs(inputs, refresh: true);
        }
        else
        {
            _searchBySpace[criteria.Space] = inputs;
            Space = criteria.Space;
        }
        return true;
    }

    /// <summary>Lets an explicit preference change replace a saved matching mode in every space.</summary>
    private bool ResetSavedSearchMatchingMode(bool regex)
    {
        foreach (var key in _workspaceSearches.Keys.ToArray())
        {
            var inputs = _workspaceSearches[key];
            _workspaceSearches[key] = regex ? inputs with { RegexOverride = null } : inputs with { CaseSensitiveOverride = null };
        }
        foreach (var space in _searchBySpace.Keys.ToArray())
        {
            var inputs = _searchBySpace[space];
            _searchBySpace[space] = regex ? inputs with { RegexOverride = null } : inputs with { CaseSensitiveOverride = null };
        }

        var current = regex ? _searchInputs with { RegexOverride = null } : _searchInputs with { CaseSensitiveOverride = null };
        if (current == _searchInputs)
        {
            return false;
        }
        ApplySearchInputs(current);
        return true;
    }
}
