using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Core.ViewModels;

namespace ClipboardPal.Tests;

public sealed partial class HistorySafetyTests
{
    private static readonly TimeSpan ClearBarrierTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Describes the history change made after a clear preview.</summary>
    public enum ClearInterveningChange { Capture, Replacement, Pin, Duplicate }

    /// <summary>Counts the full history and removes the reviewed cards, PNGs, and managed recovery copy.</summary>
    [Fact]
    public async Task ReviewedClearIncludesTrashAndUnavailableCardsRegardlessOfPanelFilters()
    {
        using var profile = new HistoryFixture();
        var store = new HistoryStore();
        var active = new ClipItem { Text = "pinned and queued", IsPinned = true, IsQueued = true };
        var trashed = new ClipItem { Text = "in trash", IsInTrash = true, TrashedAt = DateTime.Now };
        // Establish an empty primary before adding legacy files to the synthetic profile.
        Assert.Empty(await store.LoadAsync());
        var visibleImagePath = await profile.WriteOldImageAsync();
        var unavailableImagePath = store.NewImagePath();
        var visibleImage = new ClipItem { Type = ClipItemType.Image, ImagePath = visibleImagePath, OcrText = "visible" };
        var unavailableImage = new ClipItem
        {
            Type = ClipItemType.Image, ImagePath = unavailableImagePath, OcrText = "unavailable", IsPinned = true, IsQueued = true
        };
        await store.SaveAsync([active, trashed, visibleImage, unavailableImage]);
        var originalRecovery = await File.ReadAllBytesAsync(AppDataPaths.HistoryRecoveryFile);
        var damagedArchive = Path.Combine(AppDataPaths.BackupsDirectory, $"history-damaged-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(damagedArchive, "synthetic damaged archive");

        try
        {
            await using var model = await LoadModelAsync(store);
            var namedQueue = new ClipList(Guid.NewGuid(), "Named queue", ClipListKind.Queue, [visibleImage.Id]);
            Assert.True(model.OpenNamedQueue(namedQueue));
            model.SearchPinnedOnly = true;
            await model.AwaitSearchAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Empty(model.FilteredItems);

            var selection = Assert.IsType<HistoryClearSelection>(await model.PreviewHistoryClearAsync(CancellationToken.None));

            Assert.Equal(new HistoryClearPreview(Active: 2, Trash: 1, Unavailable: 1, Pinned: 2, Queued: 2), selection.Preview);
            Assert.Equal(4, selection.Preview.Total);
            Assert.Equal(originalRecovery, await File.ReadAllBytesAsync(AppDataPaths.HistoryFile));
            Assert.Equal(originalRecovery, await File.ReadAllBytesAsync(AppDataPaths.HistoryRecoveryFile));
            Assert.True(File.Exists(visibleImagePath));

            // A PNG may become accessible again while confirmation is open.
            await File.WriteAllBytesAsync(unavailableImagePath, [1, 2, 3]);
            Assert.Equal(HistoryClearOutcome.Saved, await model.ClearReviewedHistoryAsync(selection, CancellationToken.None));

            model.LeaveNamedQueue();
            Assert.Empty(model.Items);
            Assert.Empty(model.TrashItems);
            Assert.Equal(0, model.QueueCount);
            var reopened = new HistoryStore();
            Assert.Empty(await reopened.LoadAsync());
            Assert.Equal(0, reopened.UnavailableImageCountAtLoad);
            Assert.False(File.Exists(AppDataPaths.HistoryRecoveryFile));
            Assert.False(File.Exists(visibleImagePath));
            Assert.False(File.Exists(unavailableImagePath));
            Assert.Equal("synthetic damaged archive", await File.ReadAllTextAsync(damagedArchive));
        }
        finally
        {
            File.Delete(unavailableImagePath);
        }
    }

    /// <summary>Rejects prior consent after capture, replacement, pinning, or duplicate refresh and preserves both files.</summary>
    /// <param name="change">History change submitted while confirmation is open.</param>
    [Theory]
    [InlineData(ClearInterveningChange.Capture)]
    [InlineData(ClearInterveningChange.Replacement)]
    [InlineData(ClearInterveningChange.Pin)]
    [InlineData(ClearInterveningChange.Duplicate)]
    public async Task HistoryChangeAfterPreviewPreservesCurrentHistoryAndRecovery(ClearInterveningChange change)
    {
        using var profile = new HistoryFixture();
        var store = new HistoryStore();
        // Establish an empty primary before adding legacy files to the synthetic profile.
        Assert.Empty(await store.LoadAsync());
        var imagePath = await profile.WriteOldImageAsync();
        var image = new ClipItem { Type = ClipItemType.Image, ImagePath = imagePath, OcrText = "synthetic PNG" };
        var original = new ClipItem { Text = "old capture", Hash = "old", CreatedAt = DateTime.Now.AddDays(-1) };
        var later = new ClipItem { Text = "new capture", Hash = "new" };
        await store.SaveAsync([image, original]);
        await using var model = await LoadModelAsync(store, new AppSettings
        {
            ClipboardMonitoringEnabled = true, SkipTrash = true, SaveDuplicates = false
        });
        var reviewed = Assert.IsType<HistoryClearSelection>(await model.PreviewHistoryClearAsync(CancellationToken.None));
        var existing = Assert.Single(model.Items, item => item.Id == original.Id);

        switch (change)
        {
            case ClearInterveningChange.Capture:
                model.AddCaptured(later);
                break;
            case ClearInterveningChange.Replacement:
                model.DeleteCommand.Execute(existing);
                model.AddCaptured(later);
                break;
            case ClearInterveningChange.Pin:
                model.TogglePinCommand.Execute(existing);
                break;
            case ClearInterveningChange.Duplicate:
                model.AddCaptured(new ClipItem { Text = original.Text, Hash = original.Hash });
                Assert.True(existing.CreatedAt > original.CreatedAt);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(change));
        }

        // Ordinary background saving may persist these edits while the dialog is open.
        await model.SaveNowAsync();
        var primary = await File.ReadAllBytesAsync(AppDataPaths.HistoryFile);
        var recovery = await File.ReadAllBytesAsync(AppDataPaths.HistoryRecoveryFile);
        var current = Assert.IsType<HistoryClearSelection>(await model.PreviewHistoryClearAsync(CancellationToken.None));
        Assert.Equal(change == ClearInterveningChange.Capture ? 3 : 2, current.Preview.Total);
        if (change is ClearInterveningChange.Replacement or ClearInterveningChange.Duplicate)
        {
            Assert.Equal(reviewed.Preview, current.Preview);
        }

        Assert.Equal(HistoryClearOutcome.Stale, await model.ClearReviewedHistoryAsync(reviewed, CancellationToken.None));

        Assert.Equal(current.Preview.Total, model.Items.Count);
        Assert.Equal(primary, await File.ReadAllBytesAsync(AppDataPaths.HistoryFile));
        Assert.Equal(recovery, await File.ReadAllBytesAsync(AppDataPaths.HistoryRecoveryFile));
        Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(imagePath));
        var persisted = await new HistoryStore().LoadAsync();
        Guid[] expectedIds = change switch
        {
            ClearInterveningChange.Capture => [image.Id, original.Id, later.Id],
            ClearInterveningChange.Replacement => [image.Id, later.Id],
            _ => [image.Id, original.Id]
        };
        Assert.Equal(expectedIds.Order(), persisted.Select(item => item.Id).Order());
        if (change == ClearInterveningChange.Pin)
        {
            Assert.True(Assert.Single(persisted, item => item.Id == original.Id).IsPinned);
        }
    }

    /// <summary>Leaves the reviewed cards and both files intact when confirmation is cancelled before submission.</summary>
    [Fact]
    public async Task CancelledConfirmationDoesNotStartAClear()
    {
        using var profile = new HistoryFixture();
        var store = new HistoryStore();
        var clip = new ClipItem { Text = "keep this clip", IsQueued = true };
        await store.SaveAsync([clip]);
        await using var model = await LoadModelAsync(store);
        var selection = Assert.IsType<HistoryClearSelection>(await model.PreviewHistoryClearAsync(CancellationToken.None));
        var primary = await File.ReadAllBytesAsync(AppDataPaths.HistoryFile);
        var recovery = await File.ReadAllBytesAsync(AppDataPaths.HistoryRecoveryFile);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            model.ClearReviewedHistoryAsync(selection, new CancellationToken(canceled: true)));

        Assert.Equal(clip.Id, Assert.Single(model.Items).Id);
        Assert.Equal(1, model.QueueCount);
        Assert.Equal(primary, await File.ReadAllBytesAsync(AppDataPaths.HistoryFile));
        Assert.Equal(recovery, await File.ReadAllBytesAsync(AppDataPaths.HistoryRecoveryFile));
        Assert.Equal(clip.Id, Assert.Single(await new HistoryStore().LoadAsync()).Id);
    }

    /// <summary>Keeps the reviewed history and recovery copy if a write fails before commit.</summary>
    [Fact]
    public async Task FailedConfirmationKeepsTheReviewedHistory()
    {
        using var profile = new HistoryFixture();
        var store = new HistoryStore();
        // Establish an empty primary before adding legacy files to the synthetic profile.
        Assert.Empty(await store.LoadAsync());
        var imagePath = await profile.WriteOldImageAsync();
        var clip = new ClipItem { Type = ClipItemType.Image, ImagePath = imagePath, OcrText = "synthetic PNG" };
        await store.SaveAsync([clip]);
        await using var model = await LoadModelAsync(store);
        var selection = Assert.IsType<HistoryClearSelection>(await model.PreviewHistoryClearAsync(CancellationToken.None));
        var recovery = await File.ReadAllBytesAsync(AppDataPaths.HistoryRecoveryFile);
        var blocker = AppDataPaths.HistoryFile + ".tmp";
        Directory.CreateDirectory(blocker);
        try
        {
            Assert.Equal(HistoryClearOutcome.Failed, await model.ClearReviewedHistoryAsync(selection, CancellationToken.None));

            Assert.Equal(clip.Id, Assert.Single(model.Items).Id);
            Assert.Equal(clip.Id, Assert.Single(await new HistoryStore().LoadAsync()).Id);
            Assert.Equal(recovery, await File.ReadAllBytesAsync(AppDataPaths.HistoryRecoveryFile));
            Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(imagePath));
        }
        finally
        {
            Directory.Delete(blocker);
        }
    }

    /// <summary>Blocks preview and confirmation when the primary is unreadable, including in recovery mode.</summary>
    /// <param name="hasRecovery">Whether the last good copy can still be displayed.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadOnlyHistoryCannotBePreviewedForClearOrCleared(bool hasRecovery)
    {
        using var profile = new HistoryFixture();
        var store = new HistoryStore();
        var clip = new ClipItem { Text = "last good clip" };
        await store.SaveAsync([clip]);
        HistoryClearSelection oldSelection;
        await using (var original = await LoadModelAsync(store))
        {
            oldSelection = Assert.IsType<HistoryClearSelection>(await original.PreviewHistoryClearAsync(CancellationToken.None));
        }
        var recovery = await File.ReadAllBytesAsync(AppDataPaths.HistoryRecoveryFile);
        if (!hasRecovery)
        {
            File.Delete(AppDataPaths.HistoryRecoveryFile);
        }
        await File.WriteAllTextAsync(AppDataPaths.HistoryFile, "{");
        await using var model = await LoadModelAsync(new HistoryStore());

        Assert.Null(await model.PreviewHistoryClearAsync(CancellationToken.None));
        Assert.Equal(HistoryClearOutcome.Blocked, await model.ClearReviewedHistoryAsync(oldSelection, CancellationToken.None));

        Assert.Equal("{", await File.ReadAllTextAsync(AppDataPaths.HistoryFile));
        if (hasRecovery)
        {
            Assert.Equal(clip.Id, Assert.Single(model.Items).Id);
            Assert.Equal(recovery, await File.ReadAllBytesAsync(AppDataPaths.HistoryRecoveryFile));
        }
        else
        {
            Assert.Empty(model.Items);
            Assert.False(File.Exists(AppDataPaths.HistoryRecoveryFile));
        }
    }

    /// <summary>Blocks a second confirmation while the first is waiting for the storage gate.</summary>
    [Fact]
    public async Task SecondConfirmationCannotJoinAnInFlightClear()
    {
        using var profile = new HistoryFixture();
        var store = new HistoryStore();
        var clip = new ClipItem { Text = "one reviewed clip" };
        await store.SaveAsync([clip]);
        await using var model = await LoadModelAsync(store);
        var firstSelection = Assert.IsType<HistoryClearSelection>(await model.PreviewHistoryClearAsync(CancellationToken.None));
        var secondSelection = Assert.IsType<HistoryClearSelection>(await model.PreviewHistoryClearAsync(CancellationToken.None));
        await WithPausedHistoryWriteAsync(store, clip, async releaseWrite =>
        {
            var firstClear = model.ClearReviewedHistoryAsync(firstSelection, CancellationToken.None);
            Assert.False(firstClear.IsCompleted);

            Assert.Null(await model.PreviewHistoryClearAsync(CancellationToken.None).WaitAsync(ClearBarrierTimeout));
            Assert.Equal(HistoryClearOutcome.Blocked,
                await model.ClearReviewedHistoryAsync(secondSelection, CancellationToken.None).WaitAsync(ClearBarrierTimeout));

            releaseWrite();
            Assert.Equal(HistoryClearOutcome.Saved, await firstClear.WaitAsync(ClearBarrierTimeout));
            Assert.Empty(await new HistoryStore().LoadAsync());
        });
    }

    /// <summary>Persists a recapture as a fresh card when the previous matching card belongs to an admitted clear.</summary>
    [Fact]
    public async Task RecaptureDuringClearSurvivesWithoutInheritingTheReviewedCardState()
    {
        using var profile = new HistoryFixture();
        var store = new HistoryStore();
        var reviewed = new ClipItem { Text = "first capture", Hash = "first", IsPinned = true, IsQueued = true };
        var newClip = new ClipItem { Text = "second capture", Hash = "second" };
        var recaptured = new ClipItem { Text = reviewed.Text, Hash = reviewed.Hash };
        await store.SaveAsync([reviewed]);
        await using var model = await LoadModelAsync(store, new AppSettings { ClipboardMonitoringEnabled = true, SaveDuplicates = false });
        var selection = Assert.IsType<HistoryClearSelection>(await model.PreviewHistoryClearAsync(CancellationToken.None));
        await WithPausedHistoryWriteAsync(store, reviewed, async releaseWrite =>
        {
            var clear = model.ClearReviewedHistoryAsync(selection, CancellationToken.None);
            Assert.False(clear.IsCompleted);
            model.AddCaptured(newClip);
            model.AddCaptured(recaptured);

            releaseWrite();
            Assert.Equal(HistoryClearOutcome.Saved, await clear.WaitAsync(ClearBarrierTimeout));
        });

        Assert.Equal(2, model.Items.Count);
        Assert.Equal(recaptured.Id, Assert.Single(model.Items, item => item.Hash == reviewed.Hash).Id);
        Assert.Equal(0, model.QueueCount);
        await model.DisposeAsync();

        var persisted = await new HistoryStore().LoadAsync();
        Assert.Equal(2, persisted.Count);
        Assert.Contains(persisted, item => item.Id == newClip.Id);
        var savedRecapture = Assert.Single(persisted, item => item.Hash == reviewed.Hash);
        Assert.Equal(recaptured.Id, savedRecapture.Id);
        Assert.False(savedRecapture.IsPinned);
        Assert.False(savedRecapture.IsQueued);
    }

    /// <summary>Shutdown must still retire a current-session PNG deleted after the clear snapshot was submitted.</summary>
    [Fact]
    public async Task HistoryClearCannotAcknowledgeADeletionOutsideItsSnapshot()
    {
        using var profile = new HistoryFixture();
        var store = new HistoryStore();
        var reviewed = new ClipItem { Text = "reviewed", Hash = "reviewed" };
        await store.SaveAsync([reviewed]);
        await using var model = await LoadModelAsync(store, new AppSettings { SkipTrash = true });
        var imagePath = store.NewImagePath();
        try
        {
            await WithPausedHistoryWriteAsync(store, reviewed, async release =>
            {
                var clear = model.ClearAllHistoryAsync();
                Assert.False(clear.IsCompleted);
                await File.WriteAllBytesAsync(imagePath, [1, 2, 3]);
                var later = new ClipItem
                {
                    Type = ClipItemType.Image, Hash = "later", ImagePath = imagePath, OcrStatus = OcrStatus.NoText
                };
                model.AddCaptured(later);
                Assert.Contains(later, model.Items);
                model.DeleteCommand.Execute(later);
                Assert.DoesNotContain(later, model.Items);
                Assert.True(File.Exists(imagePath));
                release();
                Assert.True(await clear.WaitAsync(ClearBarrierTimeout));
            });
            Assert.Empty(model.Items);
            Assert.Empty(model.TrashItems);
            await model.DisposeAsync();
            Assert.False(File.Exists(imagePath));
            Assert.Empty(await new HistoryStore().LoadAsync());
        }
        finally
        {
            File.Delete(imagePath);
        }
    }

    /// <summary>A hidden page keeps a later capture and the user's selection while a reviewed clear commits.</summary>
    [Fact]
    public async Task HistoryClearPreservesTheHiddenPageOfLaterCaptures()
    {
        using var profile = new HistoryFixture();
        var store = new HistoryStore();
        var previous = new ClipItem { Text = "previous", Hash = "previous" };
        await store.SaveAsync([previous]);
        await using var model = await LoadModelAsync(store);
        var review = Assert.IsType<HistoryClearSelection>(await model.PreviewHistoryClearAsync(CancellationToken.None));
        await WithPausedHistoryWriteAsync(store, previous, async release =>
        {
            var clearing = model.ClearReviewedHistoryAsync(review, CancellationToken.None);
            Assert.False(clearing.IsCompleted);
            var selected = new ClipItem { Text = "later", Hash = "later" };
            model.AddCaptured(selected);
            model.AddCaptured(new ClipItem { Text = "next", Hash = "next" });
            await model.AwaitSearchAsync().WaitAsync(ClearBarrierTimeout);
            model.SelectItem(selected);
            model.SuspendSearchForPanelHide();
            Assert.Same(selected, model.SelectedClip);
            release();
            Assert.Equal(HistoryClearOutcome.Saved, await clearing.WaitAsync(ClearBarrierTimeout));
            Assert.Equal(2, model.Items.Count);
            Assert.Equal(model.Items.ToArray(), model.FilteredItems);
            Assert.Same(selected, model.SelectedClip);
            model.PrepareSearchForPanelOpen(false);
            await model.AwaitSearchAsync().WaitAsync(ClearBarrierTimeout);
            Assert.Same(selected, model.SelectedClip);
        });
    }

    /// <summary>A pinned card already approved for removal cannot evict a new copy during the disk write.</summary>
    [Fact]
    public async Task HistoryClearDoesNotEvictALaterCaptureAtThePinLimit()
    {
        using var profile = new HistoryFixture();
        var store = new HistoryStore();
        var pinned = new ClipItem { Text = "pinned", Hash = "pinned", IsPinned = true };
        var incoming = new ClipItem { Text = "later", Hash = "later" };
        await store.SaveAsync([pinned]);
        await using var model = await LoadModelAsync(store, new AppSettings
        {
            MaxHistoryItems = 1, ClipboardMonitoringEnabled = true, SkipTrash = true
        });
        await WithPausedHistoryWriteAsync(store, pinned, async release =>
        {
            var clearing = model.ClearAllHistoryAsync();
            model.AddCaptured(incoming);
            Assert.Contains(incoming, model.Items);
            model.ToggleQueueCommand.Execute(incoming);
            release();
            Assert.True(await clearing.WaitAsync(ClearBarrierTimeout));
        });
        await model.DisposeAsync();
        var saved = Assert.Single(await new HistoryStore().LoadAsync());
        Assert.Equal(incoming.Id, saved.Id);
        Assert.True(saved.IsQueued);
    }

    /// <summary>Cancelled deletion must merge a delayed duplicate into its still-pinned original.</summary>
    [Fact]
    public async Task HistoryClearCancellationReplaysACaptureThroughNormalDeduplication()
    {
        using var profile = new HistoryFixture();
        var store = new HistoryStore();
        var pinned = new ClipItem { Text = "repeat", Hash = "repeat", IsPinned = true, CreatedAt = DateTime.Now.AddDays(-1) };
        await store.SaveAsync([pinned]);
        await using var model = await LoadModelAsync(store, new AppSettings { SaveDuplicates = false });
        await WithPausedHistoryWriteAsync(store, pinned, async release =>
        {
            using var cancel = new CancellationTokenSource();
            var clearing = model.ClearAllHistoryAsync(cancel.Token);
            Assert.False(clearing.IsCompleted);
            model.AddCaptured(new ClipItem { Text = pinned.Text, Hash = pinned.Hash });
            cancel.Cancel();
            release();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => clearing.WaitAsync(ClearBarrierTimeout));
        });
        var remaining = Assert.Single(model.Items);
        Assert.Equal(pinned.Id, remaining.Id);
        Assert.True(remaining.IsPinned);
        Assert.True(remaining.CreatedAt > pinned.CreatedAt);
        await model.DisposeAsync();
        Assert.Equal(pinned.Id, Assert.Single(await new HistoryStore().LoadAsync()).Id);
    }

    /// <summary>A delayed duplicate must keep its place before a newer capture, even if clearing is cancelled.</summary>
    [Theory]
    [InlineData(true, true, 1)]
    [InlineData(true, false, 1)]
    [InlineData(true, true, 2)]
    [InlineData(false, true, 2)]
    [InlineData(false, false, 2)]
    public async Task HistoryClearKeepsTheNewestCaptureAndItsQuickSlot(bool cancelClear, bool newestFirst, int capacity)
    {
        using var profile = new HistoryFixture();
        var store = new HistoryStore();
        var start = DateTime.Now.AddMinutes(-2);
        var reviewed = new ClipItem { Text = "first", Hash = "first", CreatedAt = start };
        var repeated = new ClipItem { Text = "first", Hash = "first", CreatedAt = start.AddSeconds(1) };
        var last = new ClipItem { Text = "last", Hash = "last", CreatedAt = start.AddSeconds(2) };
        await store.SaveAsync([reviewed]);
        var settings = new AppSettings
        {
            SaveDuplicates = false, MaxHistoryItems = capacity, SkipTrash = true, MoveRecentToTop = newestFirst
        };
        await using var model = await LoadModelAsync(store, settings);
        await WithPausedHistoryWriteAsync(store, reviewed, async release =>
        {
            using var cancel = new CancellationTokenSource();
            var clear = model.ClearAllHistoryAsync(cancel.Token);
            Assert.False(clear.IsCompleted);
            model.AddCaptured(repeated);
            model.AddCaptured(last);
            if (cancelClear)
            {
                cancel.Cancel();
            }
            release();
            if (cancelClear)
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => clear.WaitAsync(ClearBarrierTimeout));
            }
            else
            {
                Assert.True(await clear.WaitAsync(ClearBarrierTimeout));
            }
        });

        var firstId = cancelClear ? reviewed.Id : repeated.Id;
        Guid[] byTime = capacity == 1 ? [last.Id] : [last.Id, firstId];
        var displayOrder = newestFirst ? byTime : byTime.Reverse().ToArray();
        Assert.Equal(displayOrder, model.Items.Select(item => item.Id));
        await model.AwaitSearchAsync().WaitAsync(ClearBarrierTimeout);
        model.SetQuickSelectActive(true);
        Assert.Equal(displayOrder[0], model.ItemFromSlot(1)?.Id);
        Assert.Empty(model.TrashItems);
        await model.DisposeAsync();
        // The panel always starts in descending capture order, even when new cards normally append.
        await using var reopened = await LoadModelAsync(new HistoryStore(), settings);
        Assert.Equal(byTime, reopened.Items.Select(item => item.Id));
        await reopened.AwaitSearchAsync().WaitAsync(ClearBarrierTimeout);
        reopened.SetQuickSelectActive(true);
        Assert.Equal(last.Id, reopened.ItemFromSlot(1)?.Id);
    }

    /// <summary>A later unpin is an explicit panel move and must survive cancellation in front of two captures.</summary>
    [Fact]
    public async Task HistoryClearCancellationPreservesLaterUnpin()
    {
        using var profile = new HistoryFixture();
        var store = new HistoryStore();
        var reviewed = new ClipItem { Text = "first", Hash = "first", CreatedAt = DateTime.Now.AddDays(-1) };
        var moved = new ClipItem { Text = "moved", Hash = "moved", CreatedAt = DateTime.Now.AddDays(-2), IsPinned = true };
        var latest = new ClipItem { Text = "latest", Hash = "latest" };
        await store.SaveAsync([reviewed, moved]);
        await using var model = await LoadModelAsync(store);
        await WithPausedHistoryWriteAsync(store, reviewed, async release =>
        {
            using var cancel = new CancellationTokenSource();
            var clear = model.ClearAllHistoryAsync(cancel.Token);
            Assert.False(clear.IsCompleted);
            model.AddCaptured(new ClipItem { Text = reviewed.Text, Hash = reviewed.Hash, CreatedAt = latest.CreatedAt.AddSeconds(-1) });
            model.AddCaptured(latest);
            model.TogglePinCommand.Execute(Assert.Single(model.Items, item => item.Id == moved.Id));
            cancel.Cancel();
            release();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => clear.WaitAsync(ClearBarrierTimeout));
        }, moved);

        await model.AwaitSearchAsync().WaitAsync(ClearBarrierTimeout);
        model.SetQuickSelectActive(true);
        Assert.Equal(moved.Id, model.ItemFromSlot(1)?.Id);
        Assert.Equal(latest.Id, model.ItemFromSlot(2)?.Id);
        Assert.Equal(reviewed.Id, model.ItemFromSlot(3)?.Id);
    }

    /// <summary>Runs a clear scenario while a preceding write holds the history gate.</summary>
    /// <param name="store">Store whose write holds the history gate.</param>
    /// <param name="clip">The existing clip to write without changing the saved history.</param>
    /// <param name="exercise">The scenario, with a callback that releases the preceding write.</param>
    /// <param name="second">A second already persisted card when testing an intervening panel move.</param>
    private static async Task WithPausedHistoryWriteAsync(HistoryStore store, ClipItem clip, Func<Action, Task> exercise,
        ClipItem? second = null)
    {
        using var releaseWrite = new ManualResetEventSlim();
        var writing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var barrier = store.SaveAsync(PauseSave());
        try
        {
            await writing.Task.WaitAsync(ClearBarrierTimeout);
            await exercise(releaseWrite.Set);
        }
        finally
        {
            releaseWrite.Set();
            await barrier;
        }

        /// <summary>Holds the storage gate until the scenario releases the preceding write.</summary>
        IEnumerable<ClipItem> PauseSave()
        {
            writing.SetResult();
            if (!releaseWrite.Wait(ClearBarrierTimeout))
            {
                throw new TimeoutException("The test did not release the history gate.");
            }
            yield return clip;
            if (second is not null)
            {
                yield return second;
            }
        }
    }

    /// <summary>Commits the empty history when image cleanup fails and retries the unavailable card's recovered PNG.</summary>
    [Fact]
    public async Task CleanupPendingRetainsUnavailableImagePathForRetry()
    {
        using var profile = new HistoryFixture();
        var store = new HistoryStore();
        var imagePath = store.NewImagePath();
        await store.SaveAsync([new ClipItem { Type = ClipItemType.Image, ImagePath = imagePath, OcrText = "synthetic PNG" }]);

        try
        {
            await using var model = await LoadModelAsync(store);
            var selection = Assert.IsType<HistoryClearSelection>(await model.PreviewHistoryClearAsync(CancellationToken.None));
            Assert.Equal(new HistoryClearPreview(Active: 0, Trash: 0, Unavailable: 1, Pinned: 0, Queued: 0), selection.Preview);
            await File.WriteAllBytesAsync(imagePath, [1, 2, 3]);

            using (new ClearCleanupObstruction(imagePath))
            {
                Assert.Equal(HistoryClearOutcome.CleanupPending,
                    await model.ClearReviewedHistoryAsync(selection, CancellationToken.None));
                var reopened = new HistoryStore();
                Assert.Empty(await reopened.LoadAsync());
                Assert.Equal(0, reopened.UnavailableImageCountAtLoad);
            }

            await model.SaveNowAsync();

            Assert.False(File.Exists(imagePath));
            Assert.Empty(await new HistoryStore().LoadAsync());
        }
        finally
        {
            File.Delete(imagePath);
        }
    }

    private sealed class ClearCleanupObstruction : IDisposable
    {
        private readonly FileStream? _fileLock;
        private readonly string? _movedImagesDirectory;

        /// <summary>Obstructs removal on Windows or image directory enumeration on POSIX.</summary>
        /// <param name="imagePath">The recovered synthetic PNG to block from deletion on Windows.</param>
        public ClearCleanupObstruction(string imagePath)
        {
            if (OperatingSystem.IsWindows())
            {
                _fileLock = File.Open(imagePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                return;
            }

            var directory = AppDataPaths.ImagesDirectory;
            _movedImagesDirectory = directory + ".clear-obstruction";
            Directory.Move(directory, _movedImagesDirectory);
            try
            {
                Directory.CreateSymbolicLink(directory, directory);
            }
            catch
            {
                Directory.Move(_movedImagesDirectory, directory);
                throw;
            }
        }

        /// <summary>Releases the Windows file handle or replaces the POSIX link with the original directory.</summary>
        public void Dispose()
        {
            _fileLock?.Dispose();
            if (_movedImagesDirectory is not null)
            {
                File.Delete(AppDataPaths.ImagesDirectory);
                Directory.Move(_movedImagesDirectory, AppDataPaths.ImagesDirectory);
            }
        }
    }
}
