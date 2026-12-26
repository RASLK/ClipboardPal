using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;

namespace ClipboardPal.Tests;

[Collection("History profile")]
public sealed class HistoryPersistenceTests
{
    /// <summary>
    /// Blocks the first store's snapshot so a second store must serialize its save and leave the newer clip on disk
    /// </summary>
    [Fact]
    public async Task OverlappingSavesKeepTheNewerSnapshotOnDisk()
    {
        var firstStore = new HistoryStore();
        var secondStore = new HistoryStore();
        var original = await firstStore.LoadAsync();
        var earlier = new ClipItem { Type = ClipItemType.Text, Text = "earlier snapshot" };
        var newer = new ClipItem { Type = ClipItemType.Text, Text = "newer snapshot" };
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseFirst = new ManualResetEventSlim();
        var secondStartedWhileFirstWasBlocked = false;

        // Signal first enumeration and hold the earlier save until the test releases it
        IEnumerable<ClipItem> EarlierSnapshot()
        {
            firstStarted.SetResult();
            if (!releaseFirst.Wait(TimeSpan.FromSeconds(10)))
            {
                throw new TimeoutException();
            }
            yield return earlier;
        }

        // Record whether the second save reaches enumeration before the first is released
        IEnumerable<ClipItem> NewerSnapshot()
        {
            secondStartedWhileFirstWasBlocked = !releaseFirst.IsSet;
            yield return newer;
        }

        var firstSave = Task.Run(() => firstStore.SaveAsync(EarlierSnapshot()));
        Task secondSave = Task.CompletedTask;
        try
        {
            await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            secondSave = secondStore.SaveAsync(NewerSnapshot());
            releaseFirst.Set();
            await Task.WhenAll(firstSave, secondSave).WaitAsync(TimeSpan.FromSeconds(10));

            Assert.False(secondStartedWhileFirstWasBlocked);
            Assert.Equal(newer.Id, Assert.Single(await firstStore.LoadAsync()).Id);
        }
        finally
        {
            releaseFirst.Set();
            await Task.WhenAll(firstSave, secondSave).WaitAsync(TimeSpan.FromSeconds(10));
            await firstStore.SaveAsync(original).WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    /// <summary>
    /// Checks that a canceled load leaves valid history readable and does not create a corrupt-history backup
    /// </summary>
    [Fact]
    public async Task CanceledLoadDoesNotBackUpHealthyHistoryAsCorrupt()
    {
        var store = new HistoryStore();
        var original = await store.LoadAsync();
        var saved = new ClipItem { Type = ClipItemType.Text, Text = "healthy history" };
        var backupsBefore = Directory.GetFiles(AppDataPaths.BackupsDirectory, "history-corrupt-*.json").Order().ToArray();
        try
        {
            await store.SaveAsync([saved]);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.LoadAsync(new CancellationToken(true)));

            Assert.Equal(backupsBefore, Directory.GetFiles(AppDataPaths.BackupsDirectory, "history-corrupt-*.json").Order());
            Assert.Equal(saved.Id, Assert.Single(await store.LoadAsync()).Id);
        }
        finally
        {
            await store.SaveAsync(original);
        }
    }
}
