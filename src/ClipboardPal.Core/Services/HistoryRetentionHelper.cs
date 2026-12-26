using ClipboardPal.Core.Models;

namespace ClipboardPal.Core.Services;

public static class HistoryRetentionHelper
{
    /// <summary>
    /// Calculates the earliest creation time allowed by the selected retention period
    /// </summary>
    /// <param name="retention">The user's time-based retention setting</param>
    /// <param name="now">The time from which the retention period is counted back</param>
    /// <returns>The boundary before which a clip may expire, or null if no age limit applies</returns>
    public static DateTime? Cutoff(HistoryRetention retention, DateTime now) => retention switch
    {
        HistoryRetention.Day => now.AddDays(-1),
        HistoryRetention.Week => now.AddDays(-7),
        HistoryRetention.Month => now.AddMonths(-1),
        HistoryRetention.ThreeMonths => now.AddMonths(-3),
        HistoryRetention.SixMonths => now.AddMonths(-6),
        HistoryRetention.Year => now.AddYears(-1),
        _ => null
    };

    /// <summary>
    /// Selects older clips eligible for retention cleanup while preserving pins and existing trash
    /// </summary>
    /// <param name="items">The history snapshot to examine</param>
    /// <param name="retention">The retention period applied to that snapshot</param>
    /// <param name="now">The reference time for determining the cutoff</param>
    /// <returns>Live, unpinned clips strictly older than the cutoff, in input order</returns>
    public static IEnumerable<ClipItem> Expired(IEnumerable<ClipItem> items, HistoryRetention retention, DateTime now)
    {
        var cutoff = Cutoff(retention, now);
        if (cutoff is null) yield break;
        foreach (var item in items)
        {
            if (!item.IsPinned && item.CreatedAt < cutoff.Value && !item.IsInTrash)
                yield return item;
        }
    }
}
