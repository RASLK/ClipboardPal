using System.Threading.Channels;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Core.ViewModels;

namespace ClipboardPal.Tests;

public sealed partial class SearchTests
{
    /// <summary>Keeps sparse collection order and source exclusions without reserving space for rejected history.</summary>
    [Fact]
    public Task SparseSnapshotSkipsEmptyBatchesAndAllocatesOnlyForVisibleMembers()
    {
        var clips = SparseSearchHistory();
        var settings = new AppSettings
        {
            MaxHistoryItems = clips.Length,
            HideExcludedAppHistory = true,
            ExcludedApps = "excluded editor"
        };
        return WithSpaceSearchAsync(clips, settings, async (model, platform, token) =>
        {
            await PublishCurrentSearchAsync(model, platform, token);
            Assert.Equal(clips.Length, model.Items.Count);
            MainViewModel.SearchTiming? timing = null;
            model.SearchTimingObserver = sample => timing = sample;

            var collection = new ClipList(
                Id: Guid.NewGuid(),
                Name: "Sparse collection",
                Kind: ClipListKind.Collection,
                ItemIds: [clips[4096].Id, clips[2048].Id, clips[513].Id]);
            Assert.True(model.OpenCollection(collection));
            await PublishCurrentSearchAsync(model, platform, token);

            Assert.Equal(new[] { clips[513].Id, clips[4096].Id }, model.FilteredItems.Select(item => item.Id));
            Assert.NotNull(timing);
            Assert.True(timing.CaptureTurns > 1);
            // This measures only synchronous capture work and allows different runtimes and list overhead.
            Assert.InRange(timing.CaptureAllocatedBytes, 1, 32 * 1024);

            timing = null;
            model.SearchText = "pinned:false synthetic needle";
            await PublishCurrentSearchAsync(model, platform, token);
            Assert.NotNull(timing);
            Assert.Equal(0, timing.CaptureTurns);
            Assert.Equal(new[] { clips[513].Id, clips[4096].Id }, model.FilteredItems.Select(item => item.Id));
        });
    }

    /// <summary>Cancels a partially captured page when the panel is hidden and prevents using it in a new scope.</summary>
    [Fact]
    public Task HidingDuringSparseCaptureCancelsWaitersAndDropsThePartialSnapshot()
    {
        var clips = SparseSearchHistory();
        var settings = new AppSettings { MaxHistoryItems = clips.Length };
        return WithSpaceSearchAsync(clips, settings, async (model, platform, token) =>
        {
            var turns = Channel.CreateUnbounded<(Action Action, TaskCompletionSource Done)>();
            platform.DispatchSnapshot = action =>
            {
                var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                Assert.True(turns.Writer.TryWrite((action, done)));
                return done.Task;
            };
            Assert.True(model.OpenCollection(new ClipList(
                Id: Guid.NewGuid(),
                Name: "First collection",
                Kind: ClipListKind.Collection,
                ItemIds: [clips[513].Id])));
            var waiter = model.AwaitSearchAsync(token);
            var first = await turns.Reader.ReadAsync(token);
            first.Action();
            first.Done.SetResult();

            var next = await turns.Reader.ReadAsync(token);
            Assert.False(waiter.IsCompleted);
            model.SuspendSearchForPanelHide();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiter);
            next.Action();
            next.Done.SetResult();
            Assert.Empty(model.FilteredItems);

            platform.DispatchSnapshot = null;
            model.PrepareSearchForPanelOpen(rememberCardPosition: false);
            Assert.True(model.OpenCollection(new ClipList(
                Id: Guid.NewGuid(),
                Name: "Second collection",
                Kind: ClipListKind.Collection,
                ItemIds: [clips[4096].Id])));
            model.SearchText = "pinned:false synthetic needle";
            await PublishCurrentSearchAsync(model, platform, token);
            Assert.False(model.SearchHasError);
            Assert.Equal(clips[4096].Id, Assert.Single(model.FilteredItems).Id);
        });
    }

    /// <summary>Provides matching members across capture turns, a matching excluded member and nonmembers.</summary>
    /// <returns>The 4,100 synthetic clips in descending capture order</returns>
    private static ClipItem[] SparseSearchHistory()
    {
        var captureTime = new DateTime(
            year: 2026,
            month: 1,
            day: 1,
            hour: 12,
            minute: 0,
            second: 0,
            kind: DateTimeKind.Local);
        return Enumerable.Range(0, 4_100).Select(index => new ClipItem
        {
            Type = ClipItemType.Text,
            Text = $"synthetic needle {index}",
            SourceApp = index == 2048 ? "Excluded Editor.EXE" : "Visible Editor",
            CreatedAt = captureTime.AddSeconds(-index)
        }).ToArray();
    }
}
