namespace ClipboardPal.Core.Services;

/// <summary>Identifies how a manually managed list is used in the panel.</summary>
public enum ClipListKind
{
    Collection,
    Queue
}

/// <summary>Names an ordered set of history item identifiers in the current profile.</summary>
public sealed record ClipList(Guid Id, string Name, ClipListKind Kind, IReadOnlyList<Guid> ItemIds);

/// <summary>Describes a list operation without exposing paths or user-defined names.</summary>
public enum ClipListStatus
{
    Success,
    Unavailable,
    Conflict,
    Invalid,
    Full,
    DuplicateName
}

/// <summary>Returns the current lists after a successful operation or the reason it could not complete.</summary>
public sealed record ClipListResult(ClipListStatus Status, IReadOnlyList<ClipList> Lists);

/// <summary>Manages list definitions independently of history and clipboard data.</summary>
public interface IClipListStore
{
    /// <summary>Reads the current lists without creating a file.</summary>
    Task<ClipListResult> LoadAsync(CancellationToken cancellationToken = default);

    /// <summary>Creates a list when the expected value is null, or updates a list whose contents still match.</summary>
    Task<ClipListResult> SaveAsync(ClipList? expected, ClipList replacement, CancellationToken cancellationToken = default);

    /// <summary>Deletes a list whose contents still match, leaving all referenced history items intact.</summary>
    Task<ClipListResult> DeleteAsync(ClipList expected, CancellationToken cancellationToken = default);
}
