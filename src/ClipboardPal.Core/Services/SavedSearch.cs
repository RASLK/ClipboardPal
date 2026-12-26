using System.Text.Json.Serialization;
using ClipboardPal.Core.Models;

namespace ClipboardPal.Core.Services;

/// <summary>Defines a live search over one space without storing any matching cards.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SavedSearchCriteria(PanelSpace Space, string Text, string? Source, ClipItemType? Type,
    bool TodayOnly, bool PinnedOnly, bool UseRegex, bool CaseSensitive)
{
    [JsonIgnore]
    public bool HasConditions => !string.IsNullOrWhiteSpace(Text) || !string.IsNullOrWhiteSpace(Source) ||
        Type.HasValue || TodayOnly || PinnedOnly;
}

/// <summary>Names a set of search conditions in the user's collection library.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SavedSearchEntry(string Name, SavedSearchCriteria Criteria)
{
    /// <summary>Shows only the collection name in the list of collections.</summary>
    public override string ToString() => Name;
}

/// <summary>Reports a library operation without returning file details or user search text in the status.</summary>
public enum SavedSearchStatus
{
    Success,
    Unavailable,
    Conflict,
    DuplicateName,
    InvalidRule,
    Full
}

/// <summary>Provides the library after a successful operation or a status to display in the editor.</summary>
public sealed record SavedSearchResult(SavedSearchStatus Status, IReadOnlyList<SavedSearchEntry> Entries);

/// <summary>Provides asynchronous access to explicitly saved search criteria.</summary>
public interface ISavedSearchStore
{
    /// <summary>Reads collections without creating a library.</summary>
    Task<SavedSearchResult> LoadAsync(CancellationToken cancellationToken = default);

    /// <summary>Creates a named collection if that name is available.</summary>
    Task<SavedSearchResult> SaveAsync(SavedSearchEntry entry, CancellationToken cancellationToken = default);

    /// <summary>Deletes an unchanged definition without touching matching history items.</summary>
    Task<SavedSearchResult> DeleteAsync(SavedSearchEntry entry, CancellationToken cancellationToken = default);
}
