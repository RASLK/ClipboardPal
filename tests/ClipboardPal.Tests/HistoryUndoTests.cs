using System.Diagnostics;
using System.Globalization;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Core.ViewModels;

namespace ClipboardPal.Tests;

public sealed partial class HistorySafetyTests
{
    /// <summary>Refuse a new recovery entry after primary commit, then recover without resurrecting its old contents.</summary>
    [Fact]
    public async Task HistoryClearRecoveryFailureAfterPrimaryDefersCleanupUntilRetry()
    {
        using var profile = new HistoryFixture();
        var store = new HistoryStore();
        Assert.Empty(await store.LoadAsync());
        var kept = new ClipItem { Text = "kept", IsPinned = true };
        await store.SaveAsync([kept]);
        var primary = AppDataPaths.HistoryFile;
        var recovery = AppDataPaths.HistoryRecoveryFile;
        var marker = AppDataPaths.PendingHistoryClearFile;
        var survivors = await File.ReadAllBytesAsync(primary);
        var image = await profile.WriteOldImageAsync();
        await store.SaveAsync([kept, new ClipItem { Type = ClipItemType.Image, ImagePath = image }]);
        var original = await File.ReadAllBytesAsync(recovery);
        Assert.False(File.Exists(marker));
        try
        {
            await File.WriteAllBytesAsync(primary + ".tmp", survivors);
            await File.WriteAllBytesAsync(recovery + ".tmp", survivors);
            HistoryStore.CommitHistoryClear(primary + ".tmp", primary, recovery, marker, overwritePrimary: true);
            Directory.CreateDirectory(recovery);
            try
            {
                Assert.False(store.TryInstallReviewedRecovery(recovery + ".tmp", recovery));
                Assert.True(Directory.Exists(recovery));
            }
            finally
            {
                Directory.Delete(recovery);
            }
            Assert.Equal(HistoryPersistenceStatus.CleanupPending, store.GetPersistenceDiagnostics().Status);
            Assert.Equal(survivors, await File.ReadAllBytesAsync(primary));
            Assert.Equal(original, await File.ReadAllBytesAsync(marker));
            Assert.True(File.Exists(image));
            var reopened = new HistoryStore();
            var survivor = Assert.Single(await reopened.LoadAsync());
            Assert.Equal(kept.Id, survivor.Id);
            Assert.True(await reopened.SaveAsync([new ClipPersistenceSnapshot(survivor)], [image],
                HistoryWriteMode.Update, CancellationToken.None));
            Assert.Equal(await File.ReadAllBytesAsync(primary), await File.ReadAllBytesAsync(recovery));
            Assert.False(File.Exists(marker));
            Assert.False(File.Exists(image));
        }
        finally
        {
            File.Delete(primary + ".tmp");
            File.Delete(recovery + ".tmp");
            File.Delete(marker);
        }
    }

    /// <summary>Both permanent scopes preserve pins, the other space, unavailable PNG metadata and a current recovery file.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HistoryUndoScopedClearPersistsOnlyTheApprovedCards(bool trash)
    {
        using var profile = new HistoryFixture();
        var store = new HistoryStore();
        Assert.Empty(await store.LoadAsync());
        var missing = store.NewImagePath();
        var shared = await profile.WriteOldImageAsync();
        var pinned = new ClipItem { Type = ClipItemType.Image, ImagePath = shared, IsPinned = true };
        var active = new ClipItem { Type = ClipItemType.Image, ImagePath = shared, IsQueued = true };
        var trashed = new ClipItem { Text = "in trash", IsInTrash = true, TrashedAt = DateTime.Now };
        var hidden = new ClipItem { Type = ClipItemType.Image, ImagePath = missing, IsQueued = true };
        await store.SaveAsync([pinned, active, trashed, hidden]);
        await using var model = await LoadModelAsync(store, new AppSettings { SkipTrash = true });
        model.Space = trash ? PanelSpace.Trash : PanelSpace.History;
        Func<Task<HistoryClearOutcome>>? accept = null;
        Assert.True(model.RequestPanelClear(false, (scope, preview, confirm) =>
        {
            Assert.Equal(trash ? PanelClearScope.Trash : PanelClearScope.Unpinned, scope);
            Assert.Equal(1, preview.Total);
            Assert.Equal(trash ? 0 : 1, preview.Queued);
            accept = confirm;
        }));
        Assert.NotNull(accept);
        Assert.Equal(HistoryClearOutcome.Saved, await accept().WaitAsync(ClearBarrierTimeout));
        Assert.Equal(HistoryClearOutcome.Stale, await accept());
        Assert.False(File.Exists(AppDataPaths.PendingHistoryClearFile));
        Assert.True(File.Exists(shared));
        Assert.Equal(await File.ReadAllBytesAsync(AppDataPaths.HistoryFile), await File.ReadAllBytesAsync(AppDataPaths.HistoryRecoveryFile));
        await File.WriteAllBytesAsync(missing, [1, 2, 3]);
        var persisted = await new HistoryStore().LoadAsync();
        Guid[] expected = [pinned.Id, hidden.Id, trash ? active.Id : trashed.Id];
        Assert.Equal(expected.Order(), persisted.Select(item => item.Id).Order());
        Assert.True(Assert.Single(persisted, item => item.Id == hidden.Id).IsQueued);
    }

    /// <summary>The approved subset remains in view until commit. New and repeated captures survive either outcome.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HistoryUndoScopedClearOwnsTheWriteAndLeavesLaterCopies(bool block)
    {
        using var profile = new HistoryFixture();
        var store = new HistoryStore();
        var cards = OrderedHistory(2);
        cards[0].IsPinned = true;
        await store.SaveAsync(cards);
        await using var model = await LoadModelAsync(store, new AppSettings { SkipTrash = true, SaveDuplicates = false });
        var pinned = model.Items[0];
        var target = model.Items[1];
        var later = new ClipItem { Text = "later", Hash = "later" };
        var duplicate = new ClipItem { Text = target.Text, Hash = target.Hash };
        Func<Task<HistoryClearOutcome>>? accept = null;
        Assert.True(model.RequestPanelClear(true, (_, _, commit) => accept = commit));
        Assert.NotNull(accept);
        var marker = AppDataPaths.PendingHistoryClearFile;
        try
        {
            if (block)
            {
                Directory.CreateDirectory(marker);
            }
            await WithPausedHistoryWriteAsync(store, cards[0], async release =>
            {
                var writing = accept();
                Assert.False(writing.IsCompleted);
                Assert.Contains(target, model.Items);
                Assert.True(model.IsPendingHistoryRemoval(target));
                Assert.False(model.IsPendingHistoryRemoval(pinned));
                Assert.False(await model.ClearAllHistoryAsync().WaitAsync(ClearBarrierTimeout));
                Assert.False(model.RequestPanelClear(true, (_, _, _) => Assert.Fail("Writer is occupied.")));
                model.AddCaptured(duplicate);
                model.AddCaptured(later);
                release();
                Assert.Equal(block ? HistoryClearOutcome.Failed : HistoryClearOutcome.Saved,
                    await writing.WaitAsync(ClearBarrierTimeout));
            }, cards[1]);
        }
        finally
        {
            if (block)
            {
                Directory.Delete(marker);
            }
        }
        Assert.False(model.IsPendingHistoryRemoval(target));
        Assert.Same(pinned, Assert.Single(model.Items, item => item.IsPinned));
        Assert.Same(block ? target : duplicate, Assert.Single(model.Items, item => item.Hash == target.Hash));
        Assert.Contains(later, model.Items);
        await model.DisposeAsync();
        var current = await new HistoryStore().LoadAsync();
        Assert.Equal(model.Items.Select(item => item.Id).Order(), current.Select(item => item.Id).Order());
    }

    /// <summary>A tray action must refresh the visible trash as well as the history tab.</summary>
    [Fact]
    public async Task HistoryUndoReflectsTrayChangesInTheOpenTrash()
    {
        using var profile = new HistoryFixture();
        var store = new HistoryStore();
        var cards = OrderedHistory(3);
        cards[0].IsPinned = true;
        await store.SaveAsync(cards);
        await using var model = await LoadModelAsync(store, new AppSettings { SkipTrash = false });
        model.Space = PanelSpace.Trash;
        Assert.True(model.RequestPanelClear(true, (_, _, _) => Assert.Fail("This action is reversible.")));
        Assert.Equal(cards.Skip(1).Select(c => c.Id), model.FilteredItems.Select(c => c.Id));
        Assert.True(model.TryUndoHistoryMove());
        Assert.Empty(model.FilteredItems);
        Assert.Equal(3, model.Items.Count);
    }

    /// <summary>Clearing an apparently empty queue after a deletion must not revive its previous members on undo.</summary>
    [Fact]
    public async Task HistoryUndoRespectsExplicitlyClearedEmptyQueue()
    {
        using var profile = new HistoryFixture();
        var store = new HistoryStore();
        await store.SaveAsync(OrderedHistory(1));
        await using var model = await LoadModelAsync(store, new AppSettings { SkipTrash = false });
        model.ToggleQueueCommand.Execute(model.Items[0]);
        model.ClearHistoryUnpinned();
        model.Space = PanelSpace.Queue;
        Assert.True(model.RequestPanelClear(false, (_, _, _) => Assert.Fail("Only staging is cleared.")));
        Assert.True(model.TryUndoHistoryMove());
        Assert.False(Assert.Single(model.Items).IsQueued);
        Assert.Empty(model.FilteredItems);
        Assert.Equal(0, model.QueueCount);
    }

    /// <summary>Authorization covers the requested space, policy and current identities, and is consumed on rejection.</summary>
    [Theory]
    [InlineData("stage")]
    [InlineData("pin")]
    [InlineData("tab")]
    [InlineData("policy")]
    [InlineData("replacement")]
    public async Task HistoryUndoRejectsChangedPermanentTarget(string change)
    {
        using var profile = new HistoryFixture();
        var store = new HistoryStore();
        await store.SaveAsync(OrderedHistory(2));
        var settings = new AppSettings { SkipTrash = true, MaxHistoryItems = 2 };
        await using var model = await LoadModelAsync(store, settings);
        Func<Task<HistoryClearOutcome>>? commit = null;
        Assert.True(model.RequestPanelClear(false, (scope, preview, confirm) =>
        {
            Assert.Equal(PanelClearScope.Unpinned, scope);
            Assert.Equal(2, preview.Active);
            commit = confirm;
        }));
        Assert.NotNull(commit);
        var card = model.Items[0];
        switch (change)
        {
            case "stage": model.ToggleQueueCommand.Execute(card); break;
            case "pin": model.TogglePinCommand.Execute(card); break;
            case "tab": model.Space = PanelSpace.Trash; break;
            case "policy": settings.SkipTrash = false; break;
            case "replacement": model.AddCaptured(new ClipItem { Text = "later", Hash = "later" }); break;
            default: throw new ArgumentOutOfRangeException(nameof(change));
        }
        Assert.Equal(HistoryClearOutcome.Stale, await commit());
        Assert.Equal(2, model.Items.Count);
        Assert.Empty(model.TrashItems);
        settings.SkipTrash = true;
        model.Space = PanelSpace.History;
        Assert.Equal(HistoryClearOutcome.Stale, await commit());
        Assert.Equal(2, model.Items.Count);
    }

    /// <summary>Restores the original visible order, quick slots and staging while respecting a newer selection.</summary>
    [Fact]
    public async Task HistoryUndoPreservesQuickSlotsAndTheIndependentQueue()
    {
        using var profile = new HistoryFixture();
        var store = new HistoryStore();
        var cards = OrderedHistory(4);
        cards[0].IsPinned = true;
        cards[0].IsQueued = cards[1].IsQueued = cards[3].IsQueued = true;
        cards[3].QueuePosition = 1;
        cards[0].QueuePosition = 2;
        cards[1].QueuePosition = 4;
        await store.SaveAsync(cards);
        await using var model = await LoadModelAsync(store, new AppSettings { SkipTrash = false });
        var original = model.Items.ToArray();
        model.SetQuickSelectActive(true);
        model.SelectItem(original[1]);
        model.ClearHistoryUnpinned();
        Assert.Same(original[0], Assert.Single(model.Items));
        Assert.Equal(1, model.QueueCount);
        model.SelectItem(original[0]);
        Assert.True(model.HasToast);
        model.ToastActionCommand.Execute(null);

        Assert.Equal(original, model.Items);
        Assert.Same(original[0], Assert.Single(model.Items, item => item.IsSelected));
        Assert.Same(original[1], model.ItemFromSlot(2));
        Assert.Empty(model.TrashItems);
        Assert.False(model.HasToast);
        model.Space = PanelSpace.Queue;
        Guid[] queueOrder = [cards[3].Id, cards[0].Id, cards[1].Id];
        Assert.Equal(queueOrder, model.FilteredItems.Select(item => item.Id));
        await model.DisposeAsync();
        await using var reopened = await LoadModelAsync(new HistoryStore());
        reopened.Space = PanelSpace.Queue;
        Assert.Equal(queueOrder, reopened.FilteredItems.Select(item => item.Id));
    }

    /// <summary>Permanent deletion during the undo interval cannot be reversed by a stale action or a restore command.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HistoryUndoNeverResurrectsAPermanentlyDeletedCard(bool useUndo)
    {
        using var profile = new HistoryFixture();
        var store = new HistoryStore();
        var cards = OrderedHistory(2);
        await store.SaveAsync(cards);
        await using var model = await LoadModelAsync(store, new AppSettings { SkipTrash = false });
        var deleted = model.Items[0];
        model.ClearHistoryUnpinned();
        model.Space = PanelSpace.Trash;
        model.DeleteCommand.Execute(deleted);
        Assert.DoesNotContain(deleted, model.TrashItems);
        await model.SaveNowAsync();
        if (useUndo)
        {
            model.ToastActionCommand.Execute(null);
            Assert.Equal(cards[1].Id, Assert.Single(model.Items).Id);
        }
        else
        {
            model.RestoreCommand.Execute(deleted);
        }
        Assert.False(deleted.IsInTrash);
        Assert.DoesNotContain(deleted, model.Items);
        Assert.DoesNotContain(deleted, model.TrashItems);
        await model.DisposeAsync();
        Assert.Equal(cards[1].Id, Assert.Single(await new HistoryStore().LoadAsync()).Id);
    }

    /// <summary>A duplicate history click must not become a permanent trash command.</summary>
    [Fact]
    public async Task HistoryUndoIgnoresARepeatDeleteInTheOriginalSpace()
    {
        using var profile = new HistoryFixture();
        var store = new HistoryStore();
        await store.SaveAsync(OrderedHistory(1));
        await using var model = await LoadModelAsync(store, new AppSettings { SkipTrash = false });
        var item = Assert.Single(model.Items);
        model.DeleteCommand.Execute(item);
        model.DeleteCommand.Execute(item);
        Assert.Same(item, Assert.Single(model.TrashItems));
        Assert.Empty(model.Items);
        Assert.True(model.HasToast);
        model.ToastActionCommand.Execute(null);
        Assert.Same(item, Assert.Single(model.Items));
        Assert.Empty(model.TrashItems);
    }

    /// <summary>A fresh copy and the user's newer selection take precedence over a returning card.</summary>
    [Theory]
    [InlineData(true, false, 3)]
    [InlineData(false, false, 3)]
    [InlineData(true, true, 3)]
    [InlineData(true, false, 1)]
    public async Task HistoryUndoHonorsALaterSelectionAndCapacity(bool newestFirst, bool duplicate, int capacity)
    {
        using var profile = new HistoryFixture();
        var store = new HistoryStore();
        var initial = OrderedHistory(1)[0];
        await store.SaveAsync([initial]);
        await using var model = await LoadModelAsync(store, new AppSettings
        {
            SkipTrash = false, MoveRecentToTop = newestFirst, SaveDuplicates = false, MaxHistoryItems = capacity
        });
        var removed = Assert.Single(model.Items);
        model.SelectItem(removed);
        model.ClearHistoryUnpinned();
        var next = new ClipItem
        {
            Text = duplicate ? initial.Text : "later",
            Hash = duplicate ? initial.Hash : "later"
        };
        model.AddCaptured(next);
        model.SelectItem(next);
        Assert.True(model.TryUndoHistoryMove());
        Assert.False(model.TryUndoHistoryMove());
        Assert.Same(next, model.SelectedClip);
        Assert.Same(next, Assert.Single(model.Items, item => item.IsSelected));
        Assert.False(removed.IsSelected);
        if (duplicate || capacity == 1)
        {
            Assert.Same(next, Assert.Single(model.Items));
            Assert.Same(removed, Assert.Single(model.TrashItems));
            Assert.True(model.HasToast);
            Assert.Null(model.ToastActionText);
        }
        else
        {
            Assert.Empty(model.TrashItems);
            Assert.Same(removed, model.Items[newestFirst ? 1 : 0]);
        }
    }

    /// <summary>Restores a single pin and its original placement while keeping later staging decisions intact.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HistoryUndoRestoresADeletedPinAndRespectsLaterQueueEdits(bool editQueue)
    {
        using var profile = new HistoryFixture();
        var store = new HistoryStore();
        var cards = OrderedHistory(4);
        cards[0].IsPinned = cards[1].IsPinned = true;
        cards[1].IsQueued = cards[3].IsQueued = true;
        cards[1].QueuePosition = 3;
        cards[3].QueuePosition = 4;
        cards[1].QueuedAt = DateTime.Now.AddHours(-1);
        await store.SaveAsync(cards);
        await using var model = await LoadModelAsync(store, new AppSettings { SkipTrash = false });
        var original = model.Items.ToArray();
        model.DeleteCommand.Execute(original[1]);
        Assert.False(original[1].IsPinned);
        Assert.Equal(1, model.QueueCount);
        if (editQueue)
        {
            model.ToggleQueueCommand.Execute(original[2]);
        }
        Assert.True(model.TryUndoHistoryMove());
        Assert.Equal(original, model.Items);
        Assert.True(original[1].IsPinned);
        model.Space = PanelSpace.Queue;
        if (editQueue)
        {
            Assert.Equal(new[] { original[3], original[2] }, model.FilteredItems);
            Assert.False(original[1].IsQueued);
            Assert.Null(original[1].QueuedAt);
            Assert.True(model.HasToast);
        }
        else
        {
            Assert.Equal(new[] { original[1], original[3] }, model.FilteredItems);
            Assert.Equal(cards[1].QueuedAt, original[1].QueuedAt);
        }
    }

    /// <summary>Checks exact event counts on the production collections and keeps previously hidden results private.</summary>
    [Fact]
    public async Task HistoryUndoUsesOneSourceNotificationPerBatch()
    {
        using var profile = new HistoryFixture();
        var store = new HistoryStore();
        var cards = OrderedHistory(10_000);
        cards[0].IsPinned = true;
        foreach (var card in cards.Where((_, index) => index % 20 == 0))
        {
            card.IsQueued = true;
        }
        await store.SaveAsync(cards);
        await using var model = await LoadModelAsync(store, new AppSettings { SkipTrash = false, MaxHistoryItems = cards.Length });
        var source = model.Items;
        var bin = model.TrashItems;
        var activeEvents = 0;
        var trashEvents = 0;
        var stageEvents = 0;
        source.CollectionChanged += (_, _) => activeEvents++;
        bin.CollectionChanged += (_, _) => trashEvents++;
        model.PropertyChanged += (_, change) => stageEvents += change.PropertyName == nameof(model.QueueCount) ? 1 : 0;
        model.SelectItem(source[0]);
        model.SuspendSearchForPanelHide();

        model.ClearHistoryUnpinned();

        Assert.Equal((1, 1, 1), (activeEvents, trashEvents, stageEvents));
        Assert.Same(Assert.Single(source), Assert.Single(model.FilteredItems));
        Assert.Same(source[0], model.SelectedClip);
        Assert.True(model.TryUndoHistoryMove());
        Assert.Equal((2, 2, 2), (activeEvents, trashEvents, stageEvents));
        Assert.Single(model.FilteredItems);
        Assert.Same(source, model.Items);
        Assert.Same(bin, model.TrashItems);
        Assert.Equal(cards.Select(item => item.Id), source.Select(item => item.Id));
        Assert.Empty(bin);
        Assert.Equal(500, model.QueueCount);
        model.PrepareSearchForPanelOpen(false);
        await model.AwaitSearchAsync().WaitAsync(ClearBarrierTimeout);
        Assert.Equal(200, model.FilteredItems.Count);
    }

    /// <summary>A new transition through trash supersedes an older bulk undo and is never applied twice.</summary>
    [Fact]
    public async Task HistoryUndoCannotReplayAnEarlierMoveAfterManualRestore()
    {
        using var profile = new HistoryFixture();
        var store = new HistoryStore();
        await store.SaveAsync(OrderedHistory(2));
        await using var model = await LoadModelAsync(store, new AppSettings { SkipTrash = false });
        var item = model.Items[1];
        model.ClearHistoryUnpinned();
        model.RestoreCommand.Execute(item);
        model.DeleteCommand.Execute(item);
        Assert.True(model.TryUndoHistoryMove());
        Assert.False(model.TryUndoHistoryMove());
        Assert.Same(item, Assert.Single(model.Items));
        Assert.NotSame(item, Assert.Single(model.TrashItems));
    }

    /// <summary>Measures command completion on an unfiltered panel, including search and queue notifications.</summary>
    [Fact]
    public async Task HistoryUndoBulkMeasurement()
    {
        var root = Environment.GetEnvironmentVariable("CLIPBOARDPAL_HISTORY_SAMPLE_DIR");
        if (string.IsNullOrEmpty(root))
        {
            return;
        }

        using var profile = new HistoryFixture();
        var store = new HistoryStore();
        var destination = Path.Combine(root, "history-actions.csv");
        await using var file = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        await using var writer = new StreamWriter(file) { AutoFlush = true };
        await writer.WriteLineAsync("size,iteration,clear_us,undo_us,clear_bytes,undo_bytes,history_events,trash_events,queue_events");
        foreach (var size in new[] { 200, 2000 })
        {
            for (var iteration = 0; iteration < 6; iteration++)
            {
                var cards = OrderedHistory(size);
                for (var index = 0; index < size; index++)
                {
                    cards[index].IsPinned = index % 20 == 0;
                    cards[index].IsQueued = index % 5 == 0;
                }
                await store.SaveAsync(cards);
                await using var model = await LoadModelAsync(store,
                    new AppSettings { SkipTrash = false, MaxHistoryItems = size, PopupItemLimit = 200 });
                var active = 0;
                var trash = 0;
                var queue = 0;
                model.Items.CollectionChanged += (_, _) => active++;
                model.TrashItems.CollectionChanged += (_, _) => trash++;
                model.PropertyChanged += (_, change) => queue += change.PropertyName == nameof(model.QueueCount) ? 1 : 0;
                var start = Stopwatch.GetTimestamp();
                var bytes = GC.GetAllocatedBytesForCurrentThread();
                model.ClearHistoryUnpinned();
                var middle = Stopwatch.GetTimestamp();
                var cleared = GC.GetAllocatedBytesForCurrentThread();
                model.ToastActionCommand.Execute(null);
                var finish = Stopwatch.GetTimestamp();
                var restored = GC.GetAllocatedBytesForCurrentThread();
                Assert.Empty(model.TrashItems);
                Assert.Equal(size, model.Items.Count);
                var clearTime = Stopwatch.GetElapsedTime(start, middle).TotalMicroseconds;
                var undoTime = Stopwatch.GetElapsedTime(middle, finish).TotalMicroseconds;
                await writer.WriteLineAsync(string.Create(CultureInfo.InvariantCulture,
                    $"{size},{iteration},{clearTime:F1},{undoTime:F1},{cleared - bytes},{restored - cleared},{active},{trash},{queue}"));
            }
        }
    }

    /// <summary>Creates synthetic cards with explicit capture times independent of the test clock resolution.</summary>
    private static ClipItem[] OrderedHistory(int length)
    {
        var now = DateTime.Now;
        return Enumerable.Range(0, length).Select(index => new ClipItem
        {
            Type = ClipItemType.Text, Text = $"synthetic {index}", Hash = $"synthetic-{index}", CreatedAt = now.AddSeconds(-index)
        }).ToArray();
    }
}
