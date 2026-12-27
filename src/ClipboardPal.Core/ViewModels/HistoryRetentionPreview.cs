using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;

namespace ClipboardPal.Core.ViewModels;

/// <summary>Shows how many live cards the proposed policy removes and where they go.</summary>
public sealed record HistoryRetentionPreview(int Total, bool SkipTrash);

/// <summary>Freezes the three settings that determine the result of a retention change.</summary>
internal readonly record struct HistoryRetentionPolicy(int Limit, HistoryRetention Period, bool SkipTrash)
{
    /// <summary>Reads the policy currently in use by history.</summary>
    internal static HistoryRetentionPolicy Read(AppSettings settings) =>
        new(settings.MaxHistoryItems, settings.HistoryRetention, settings.SkipTrash);

    /// <summary>Reports whether the proposed limit or duration is more restrictive.</summary>
    internal bool Shortens(HistoryRetentionPolicy current) => Limit < current.Limit || Period < current.Period;
}

/// <summary>Retains the identities approved for one policy change without copying card contents.</summary>
internal sealed record HistoryRetentionSelection(HistoryRetentionPolicy Current, HistoryRetentionPolicy Proposed,
    ClipItem[] Victims, bool BlockedByUnavailableCards)
{
    internal HistoryRetentionPreview Preview => new(Victims.Length, Proposed.SkipTrash);
    internal bool RequiresConfirmation => !BlockedByUnavailableCards && (Proposed.Shortens(Current) || Victims.Length > 0);

    /// <summary>Projects the result of changed age and count rules against a single live history.</summary>
    internal static ClipItem[] Select(IReadOnlyList<ClipItem> items, HistoryRetentionPolicy current,
        HistoryRetentionPolicy proposed, DateTime now)
    {
        ClipItem[] expired = current.Period == proposed.Period
            ? []
            : HistoryRetentionHelper.Expired(items, proposed.Period, now).ToArray();
        var overflow = items.Count - expired.Length - proposed.Limit;
        if (current.Limit == proposed.Limit || overflow <= 0)
        {
            return expired;
        }

        // Expired cards have already freed slots. A card affected by both rules is counted once.
        var expiredCards = expired.ToHashSet();
        var remaining = items.Where(item => !expiredCards.Contains(item));
        return [.. expired, .. OldestUnpinned(remaining, overflow)];
    }

    /// <summary>Selects overflow in age order, breaking ties by taking the last displayed card first.</summary>
    internal static IEnumerable<ClipItem> OldestUnpinned(IEnumerable<ClipItem> items, int overflow) =>
        items.Where(static item => !item.IsPinned).Reverse().OrderBy(static item => item.CreatedAt).Take(overflow);
}

internal enum HistoryRetentionApplyOutcome { Applied, Stale, Blocked, SaveFailed, UnavailableCards }
