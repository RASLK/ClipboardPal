using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;

namespace ClipboardPal.Core.ViewModels;

/// <summary>Separates an accepted in-memory change from its storage receipt.</summary>
public enum ClipImportResult { Saved, AlreadyPresent, Unavailable, Full, Expired, SaveUnconfirmed }

public sealed partial class MainViewModel
{
    /// <summary>
    /// Imports a reviewed text on the dispatcher. Do not fetch link previews, use the clipboard, trust
    /// foreign clip IDs or evict an existing item as a side effect of a transfer.
    /// </summary>
    /// <param name="message">Reviewed transfer containing the proposed text and transfer metadata</param>
    /// <param name="token">Cancellation token for the import and history flush</param>
    /// <returns>The import outcome, including whether the text was already present and whether storage confirmed a save</returns>
    public async Task<ClipImportResult> ImportSharedTextAsync(SharedText message, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!HistoryLoaded.IsCompletedSuccessfully || _cts.IsCancellationRequested ||
            _historyLoadStatus != HistoryLoadStatus.Ready || _activeClear is { IsCompleted: false } ||
            !_settings.ClipboardMonitoringEnabled || _settings.Privacy.IsPaused ||
            !ClipExchange.CanShare(message.Text) || message.TransferId == Guid.Empty)
        {
            return ClipImportResult.Unavailable;
        }
        if (!ClipExchange.IsCurrent(message, DateTimeOffset.UtcNow))
        {
            return ClipImportResult.Expired;
        }

        // Match literal text even when the clipboard is configured to retain duplicate captures.
        // An existing card keeps its metadata, staging, position, and Trash membership.
        var existing = Items.FirstOrDefault(SameText);
        if (existing is not null || TrashItems.Any(SameText))
        {
            if (existing is not null && HasUnsavedHistory && !await FlushForExportAsync(token))
            {
                return ClipImportResult.SaveUnconfirmed;
            }
            return ClipImportResult.AlreadyPresent;
        }
        if (Items.Count >= _settings.MaxHistoryItems)
        {
            return ClipImportResult.Full;
        }

        var item = new ClipItem
        {
            Type = ClipItemType.Text,
            Text = message.Text,
            Hash = HistoryStore.Sha256Text(message.Text)
        };
        Attach(item);
        Items.Insert(_settings.MoveRecentToTop ? FirstUnpinnedIndex() : Items.Count, item);
        ScheduleSave();
        return await FlushForExportAsync(token) && Items.Contains(item) && !IsPendingHistoryRemoval(item)
            ? ClipImportResult.Saved : ClipImportResult.SaveUnconfirmed;

        /// <summary>Checks exact content independently of older or missing hashes.</summary>
        bool SameText(ClipItem candidate) => candidate.Type == ClipItemType.Text && candidate.Text == message.Text;
    }
}
