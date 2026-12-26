using ClipboardPal.Core.Models;

namespace ClipboardPal.Tests;

public sealed partial class SearchTests
{
    /// <summary>Releases a selected expired card from the hidden page in each space.</summary>
    [Theory]
    [InlineData(PanelSpace.History)]
    [InlineData(PanelSpace.Queue)]
    [InlineData(PanelSpace.Trash)]
    public Task HiddenRetentionRemovesExpiredSearchResults(PanelSpace space)
    {
        var inTrash = space == PanelSpace.Trash;
        var inQueue = space == PanelSpace.Queue;
        var now = DateTime.Now;
        var expired = new ClipItem
        {
            Type = ClipItemType.Text, Text = "expired card", CreatedAt = now.AddDays(-40),
            IsInTrash = inTrash, TrashedAt = inTrash ? now.AddDays(-35) : null, IsQueued = inQueue
        };
        var recent = new ClipItem
        {
            Type = ClipItemType.Text, Text = "recent card", CreatedAt = now,
            IsInTrash = inTrash, TrashedAt = inTrash ? now : null, IsQueued = inQueue
        };
        var settings = new AppSettings
        {
            SkipTrash = true,
            RestoredTrashReviewUntilUtc = inTrash ? DateTime.UtcNow.AddHours(1) : null
        };
        return WithSpaceSearchAsync([expired, recent], settings, async (model, platform, token) =>
        {
            model.Space = space;
            model.SearchType = ClipItemType.Text;
            await PublishCurrentSearchAsync(model, platform, token);
            var displayedExpired = Assert.Single(model.FilteredItems, item => item.Id == expired.Id);
            var displayedRecent = Assert.Single(model.FilteredItems, item => item.Id == recent.Id);
            model.SelectItem(displayedExpired);
            model.SuspendSearchForPanelHide();
            Assert.Same(displayedExpired, model.SelectedClip);

            settings.RestoredTrashReviewUntilUtc = null;
            settings.HistoryRetention = HistoryRetention.Day;

            Assert.DoesNotContain(displayedExpired, model.Items);
            Assert.DoesNotContain(displayedExpired, model.TrashItems);
            Assert.Same(displayedRecent, Assert.Single(model.FilteredItems));
            Assert.Null(model.SelectedClip);
            Assert.False(model.IsSearching);

            model.PrepareSearchForPanelOpen(rememberCardPosition: true);
            await PublishCurrentSearchAsync(model, platform, token);
            Assert.Equal<ClipItemType?>(ClipItemType.Text, model.SearchType);
            Assert.Same(displayedRecent, Assert.Single(model.FilteredItems));
        });
    }

    /// <summary>Keeps the selected pinned card after clearing or evicting history and discovers captures on reopening.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task HiddenHistoryRemovalPreservesTheSelectedSurvivorUntilReopening(bool clear)
    {
        var pinned = new ClipItem { Type = ClipItemType.Text, Text = "pinned card", IsPinned = true };
        var unpinned = new ClipItem { Type = ClipItemType.Text, Text = "unpinned card", CreatedAt = DateTime.Now.AddDays(-1) };
        var captured = new ClipItem { Type = ClipItemType.Text, Text = "new card" };
        var settings = new AppSettings { SkipTrash = true, SaveDuplicates = true, MaxHistoryItems = 2 };
        return WithSpaceSearchAsync([pinned, unpinned], settings, async (model, platform, token) =>
        {
            var displayedPinned = Assert.Single(model.FilteredItems, item => item.Id == pinned.Id);
            model.SelectItem(displayedPinned);
            model.SuspendSearchForPanelHide();
            Assert.Equal(2, model.FilteredItems.Count);

            if (clear)
            {
                model.ClearHistoryUnpinned();
            }
            model.AddCaptured(captured);

            Assert.DoesNotContain(model.Items, item => item.Id == unpinned.Id);
            Assert.Same(displayedPinned, Assert.Single(model.FilteredItems));
            Assert.Same(displayedPinned, model.SelectedClip);
            Assert.False(model.IsSearching);

            model.PrepareSearchForPanelOpen(rememberCardPosition: true);
            await PublishCurrentSearchAsync(model, platform, token);
            Assert.Equal(new[] { pinned.Id, captured.Id }, model.FilteredItems.Select(item => item.Id));
            Assert.Same(displayedPinned, model.SelectedClip);
        });
    }

    /// <summary>Applies privacy exclusions to the retained page and preserves the clip in history.</summary>
    [Fact]
    public Task HiddenExclusionsRemoveTheSelectedResultAndReopeningAppliesCurrentSettings()
    {
        var allowed = new ClipItem { Type = ClipItemType.Text, Text = "public card", SourceApp = "Editor" };
        var excluded = new ClipItem { Type = ClipItemType.Text, Text = "private card", SourceApp = "Hidden.exe" };
        var settings = new AppSettings { HideExcludedAppHistory = true };
        return WithSpaceSearchAsync([allowed, excluded], settings, async (model, platform, token) =>
        {
            var displayedExcluded = Assert.Single(model.FilteredItems, item => item.Id == excluded.Id);
            var displayedAllowed = Assert.Single(model.FilteredItems, item => item.Id == allowed.Id);
            model.SelectItem(displayedExcluded);
            model.SuspendSearchForPanelHide();

            settings.ExcludedApps = "Hidden";

            Assert.Contains(displayedExcluded, model.Items);
            Assert.Same(displayedAllowed, Assert.Single(model.FilteredItems));
            Assert.Null(model.SelectedClip);
            Assert.False(model.IsSearching);

            model.PrepareSearchForPanelOpen(rememberCardPosition: true);
            await PublishCurrentSearchAsync(model, platform, token);
            Assert.Same(displayedAllowed, Assert.Single(model.FilteredItems));
        });
    }
}
