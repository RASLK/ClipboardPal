using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;

namespace ClipboardPal.Core.ViewModels;

/// <summary>Counts only, suitable for an owned confirmation dialog without disclosing any clipboard data.</summary>
public sealed record HistoryClearPreview(int Active, int Trash, int Unavailable, int Pinned, int Queued)
{
    /// <summary>Pins and staged cards are subsets of the three disjoint storage groups.</summary>
    public int Total => Active + Trash + Unavailable;
}

/// <summary>Distinguishes a rejected or stale request from a committed clear with unfinished file cleanup.</summary>
public enum HistoryClearOutcome { Blocked, Stale, Failed, CleanupPending, Saved }

/// <summary>Private consent for one projection of the current profile. No text, application names or paths are retained.</summary>
internal sealed class HistoryClearSelection
{
    /// <summary>
    /// Captures the fields that can invalidate a pending clear confirmation
    /// </summary>
    /// <param name="Id">Local identity of the clip</param>
    /// <param name="Captured">Time of the latest capture or duplicate refresh</param>
    /// <param name="Trashed">Time of removal to Trash for a discarded clip</param>
    /// <param name="Kind">Stored content type</param>
    /// <param name="Pinned">Whether the clip contributes to the pin count</param>
    /// <param name="Queued">Whether the clip is staged for pasting</param>
    private readonly record struct Entry(Guid Id, DateTime Captured, DateTime? Trashed, ClipItemType Kind, bool Pinned, bool Queued)
    {
        /// <summary>Include recaptures of an existing duplicate even when its ID stays the same.</summary>
        internal static Entry From(ClipItem item) =>
            new(item.Id, item.CreatedAt, item.TrashedAt, item.Type, item.IsPinned, ClipQueueService.IsStaged(item));
    }

    private readonly Entry[] _entries;
    internal HistoryClearPreview Preview { get; }

    /// <summary>Freeze all three spaces in the same dispatcher turn, including retained missing-image records.</summary>
    internal HistoryClearSelection(IReadOnlyList<ClipItem> active, IReadOnlyList<ClipItem> trash,
        IReadOnlyList<ClipItem> unavailable)
    {
        _entries = new Entry[active.Count + trash.Count + unavailable.Count];
        int pinned = 0, queued = 0, offset = 0;
        Add(active);
        Add(trash);
        Add(unavailable);
        Preview = new HistoryClearPreview(active.Count, trash.Count, unavailable.Count, pinned, queued);

        // Only scalar fields enter the snapshot. Its positional boundaries preserve each card's membership.
        void Add(IReadOnlyList<ClipItem> items)
        {
            for (var index = 0; index < items.Count; index++)
            {
                var entry = Entry.From(items[index]);
                _entries[offset++] = entry;
                if (entry.Pinned)
                {
                    pinned++;
                }
                if (entry.Queued)
                {
                    queued++;
                }
            }
        }
    }

    /// <summary>Recheck identities and effects, including replacements with unchanged counts, before any write starts.</summary>
    internal bool Matches(IReadOnlyList<ClipItem> active, IReadOnlyList<ClipItem> trash,
        IReadOnlyList<ClipItem> unavailable) =>
        active.Count == Preview.Active && trash.Count == Preview.Trash && unavailable.Count == Preview.Unavailable &&
        MatchesSegment(active, 0) && MatchesSegment(trash, active.Count) &&
        MatchesSegment(unavailable, active.Count + trash.Count);

    /// <summary>Compare without allocating a second copy of the user's history on confirmation.</summary>
    private bool MatchesSegment(IReadOnlyList<ClipItem> items, int offset)
    {
        for (var index = 0; index < items.Count; index++)
        {
            if (_entries[offset + index] != Entry.From(items[index]))
            {
                return false;
            }
        }
        return true;
    }
}
