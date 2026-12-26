using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;

namespace ClipboardPal.Core.ViewModels;

/// <summary>A preview of one text field in a fixed, in-memory projection of a queue.</summary>
public sealed class FieldPasteStep
{
    private readonly (ClipItem Item, string Text)[] _fields;

    /// <summary>Keeps the selected order even if reopening the panel resets its query or pagination.</summary>
    internal FieldPasteStep((ClipItem Item, string Text)[] fields, int index, long revision, ClipList? source, bool remove)
    {
        _fields = fields;
        Number = index + 1;
        Revision = revision;
        Source = source;
        Remove = remove;
        StagedAt = Item.QueuedAt;
    }

    public int Number { get; }
    public int Total => _fields.Length;
    public ClipItem Item => _fields[Number - 1].Item;
    public string Text => _fields[Number - 1].Text;
    internal long Revision { get; }
    internal ClipList? Source { get; }
    internal bool Remove { get; }
    internal DateTime? StagedAt { get; }

    /// <summary>Creates a distinct confirmation identity for the next field, if any.</summary>
    internal FieldPasteStep? Next(long revision, ClipList? source) =>
        Number < Total ? new FieldPasteStep(_fields, Number, revision, source, Remove) : null;
}

/// <summary>Distinguishes durable queue progression from an uncertain update after an irreversible native post.</summary>
public enum FieldPasteStatus { Next, Complete, Changed, SaveFailed }

public sealed partial class MainViewModel
{
    private long _fieldQueueRevision;
    private long _fieldBeforeClear = -1;

    /// <summary>Stop unposted work while retaining the identity of the one field that could already be posted.</summary>
    private void InterruptFieldForClear()
    {
        var previous = Interlocked.Increment(ref _fieldQueueRevision) - 1;
        // A second clear is not a new paste. Keep the pre-clear revision until its receipt or a new series.
        Interlocked.CompareExchange(ref _fieldBeforeClear, previous, -1);
    }

    /// <summary>A user change of space, list or privacy policy also revokes any interrupted clear receipt.</summary>
    private void InvalidateFieldContext()
    {
        _fieldBeforeClear = -1;
        Interlocked.Increment(ref _fieldQueueRevision);
    }

    /// <summary>Allows a native worker to reject a stale queue without reading any UI collection.</summary>
    public bool MatchesFieldRevision(FieldPasteStep step) =>
        step.Revision == Interlocked.Read(ref _fieldQueueRevision) && !step.Item.IsInTrash &&
        ReferenceEquals(step.Item.Text, step.Text);

    /// <summary>Captures exactly the visible text cards. Never skip an image or quietly paste a hidden page.</summary>
    public FieldPasteStep? BeginFieldPaste()
    {
        if (!IsQueueSpace || IsSearching || _searchStopped || _searchSuspended || NamedQueueBusy ||
            _activeClear is { IsCompleted: false } ||
            NamedQueueNeedsReload || FilteredItems.Count < 2)
        {
            return null;
        }
        var fields = new (ClipItem Item, string Text)[FilteredItems.Count];
        for (var index = 0; index < fields.Length; index++)
        {
            var item = FilteredItems[index];
            if (item.Type != ClipItemType.Text || string.IsNullOrWhiteSpace(item.Text) ||
                item.Text.Contains('\0') || item.IsEditing || !IsVisibleInSearch(item))
            {
                return null;
            }
            fields[index] = (item, item.Text);
        }
        _fieldBeforeClear = -1;
        return new FieldPasteStep(fields, 0, _fieldQueueRevision, NamedQueue, _settings.QueueRemoveAfterPaste);
    }

    /// <summary>Validates the captured value in its original queue independently of transient search results.</summary>
    public bool IsFieldCurrent(FieldPasteStep step) =>
        !_searchStopped && _activeClear is not { IsCompleted: false } && IsQueueSpace &&
        !NamedQueueBusy && !NamedQueueNeedsReload &&
        MatchesFieldRevision(step) && ReferenceEquals(step.Source, NamedQueue) &&
        step.Remove == _settings.QueueRemoveAfterPaste && step.Item.Type == ClipItemType.Text &&
        !step.Item.IsEditing && IsVisibleInSearch(step.Item) &&
        (step.Source is null ? step.Item.IsQueued : Items.Contains(step.Item) && step.Source.ItemIds.Contains(step.Item.Id));

    /// <summary>Checks an independently editable named definition before touching the system clipboard.</summary>
    public async Task<bool> VerifyFieldSourceAsync(FieldPasteStep step, IClipListStore store, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!IsFieldCurrent(step))
        {
            return false;
        }
        if (step.Source is not { } expected)
        {
            return _queue.Contains(step.Item);
        }

        var result = await store.LoadAsync(token);
        token.ThrowIfCancellationRequested();
        if (!IsFieldCurrent(step))
        {
            return false;
        }
        var current = result.Lists.FirstOrDefault(list => list.Id == expected.Id);
        if (result.Status == ClipListStatus.Success && current?.Kind == ClipListKind.Queue &&
            current.Name == expected.Name && current.ItemIds.SequenceEqual(expected.ItemIds))
        {
            return true;
        }

        RequireQueueReview();
        return false;
    }

    /// <summary>Advances only after the native event and any requested membership change have both completed.</summary>
    public async Task<(FieldPasteStatus Status, FieldPasteStep? Next)> CommitPostedFieldAsync(
        FieldPasteStep step, IClipListStore store)
    {
        if (!IsFieldCurrent(step))
        {
            // Only a clear that interrupted this exact revision can complete a late receipt. Never advance it.
            if (step.Remove && step.Revision == _fieldBeforeClear)
            {
                var status = await CommitInterruptedFieldAsync(step, store);
                return (status, null);
            }
            return (FieldPasteStatus.Changed, null);
        }

        var revision = step.Revision;
        if (step.Remove)
        {
            var committed = step.Source is { } source
                ? await ConsumeNamedQueueAsync(source, step.Item, store)
                : await CommitDefaultFieldAsync(step.Item);
            if (!committed)
            {
                return (FieldPasteStatus.SaveFailed, null);
            }
            // One change belongs to this post. A second change invalidates the remaining previews.
            revision++;
        }
        else
        {
            // A read-only series has no membership write to catch external edits during dispatch.
            if (step.Source is not null)
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                if (!await VerifyFieldSourceAsync(step, store, deadline.Token))
                {
                    return (FieldPasteStatus.Changed, null);
                }
            }
            // Retire this confirmation even when all memberships stay in place.
            if (Interlocked.CompareExchange(ref _fieldQueueRevision, revision + 1, revision) != revision)
            {
                return (FieldPasteStatus.Changed, null);
            }
            revision++;
        }

        if (revision != _fieldQueueRevision || !IsQueueSpace || NamedQueueId != step.Source?.Id)
        {
            return (FieldPasteStatus.Changed, null);
        }
        var next = step.Next(revision, NamedQueue);
        if (next is null)
        {
            return (FieldPasteStatus.Complete, null);
        }
        return IsFieldCurrent(next) ? (FieldPasteStatus.Next, next) : (FieldPasteStatus.Changed, null);
    }

    /// <summary>Consume only the original staging slot after a clear. An edited or newly staged value belongs to the user.</summary>
    private async Task<FieldPasteStatus> CommitInterruptedFieldAsync(FieldPasteStep step, IClipListStore store)
    {
        if (_activeClear is { IsCompleted: false } clearing)
        {
            try
            {
                await clearing.WaitAsync(TimeSpan.FromSeconds(10));
            }
            catch (OperationCanceledException) when (clearing.IsCanceled)
            {
                // A canceled clear leaves the old membership in place. The post still happened.
            }
            catch (TimeoutException)
            {
                return FieldPasteStatus.SaveFailed;
            }
        }
        if (Interlocked.CompareExchange(ref _fieldBeforeClear, -1, step.Revision) != step.Revision ||
            _searchStopped || !IsQueueSpace || NamedQueueBusy || NamedQueueNeedsReload ||
            !ReferenceEquals(step.Source, NamedQueue) || !_settings.QueueRemoveAfterPaste ||
            !ReferenceEquals(step.Item.Text, step.Text) || step.Item.IsEditing || !IsSearchSourceVisible(step.Item))
        {
            return FieldPasteStatus.Changed;
        }

        if (step.Source is { } source)
        {
            return await ConsumeNamedQueueAsync(source, step.Item, store)
                ? FieldPasteStatus.Changed : FieldPasteStatus.SaveFailed;
        }
        if (step.Item.IsInTrash)
        {
            ConsumePendingQueueSlot(step.Item);
        }
        else if (step.Item.IsQueued && step.Item.QueuedAt == step.StagedAt && !await CommitDefaultFieldAsync(step.Item))
        {
            return FieldPasteStatus.SaveFailed;
        }
        return FieldPasteStatus.Changed;
    }

    /// <summary>Commits the main queue immediately, preserving ordinary save retries if the write was inconclusive.</summary>
    private async Task<bool> CommitDefaultFieldAsync(ClipItem item)
    {
        if (!_queue.Remove(item))
        {
            return false;
        }
        // Like named membership writes, this short commit survives the panel's intentional dismissal.
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var outcome = await WriteLatestHistoryAsync(deadline.Token);
        return outcome is SaveOutcome.Saved or SaveOutcome.CleanupPending;
    }
}
