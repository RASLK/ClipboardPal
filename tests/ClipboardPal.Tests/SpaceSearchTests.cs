using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Core.ViewModels;

namespace ClipboardPal.Tests;

public sealed partial class SearchTests
{
    /// <summary>Restores each space's search inputs and limits each reset to its active space.</summary>
    [Fact]
    public Task SwitchingSpacesRestoresEachQueryAndKeepsResetsLocal()
    {
        var history = new ClipItem { Type = ClipItemType.Text, Text = "archive", SourceApp = "Editor", IsPinned = true };
        var queued = new ClipItem { Type = ClipItemType.Text, Text = "stage", SourceApp = "Browser", IsQueued = true };
        var trashed = new ClipItem { Type = ClipItemType.Text, Text = "discarded", IsInTrash = true, TrashedAt = DateTime.Now };
        return WithSpaceSearchAsync([history, queued, trashed], new AppSettings(), async (model, platform, token) =>
        {
            model.SearchText = "archive";
            model.SearchSource = "Editor";
            model.SearchType = ClipItemType.Text;
            model.SearchTodayOnly = true;
            model.SearchPinnedOnly = true;
            await PublishCurrentSearchAsync(model, platform, token);
            Assert.Equal(history.Id, Assert.Single(model.FilteredItems).Id);

            model.Space = PanelSpace.Queue;
            Assert.Empty(model.SearchText);
            Assert.False(model.HasFilters);
            model.SearchText = "stage";
            model.SearchSource = "Browser";
            await PublishCurrentSearchAsync(model, platform, token);
            Assert.Equal(queued.Id, Assert.Single(model.FilteredItems).Id);

            model.Space = PanelSpace.Trash;
            Assert.False(model.HasQuery);
            model.SearchText = "discarded";
            await PublishCurrentSearchAsync(model, platform, token);
            Assert.Equal(trashed.Id, Assert.Single(model.FilteredItems).Id);
            model.ClearSearchCommand.Execute(null);
            Assert.False(model.HasQuery);

            model.Space = PanelSpace.Queue;
            Assert.Equal("stage", model.SearchText);
            Assert.Equal("Browser", model.SearchSource);
            model.ResetFiltersCommand.Execute(null);
            Assert.False(model.HasFilters);
            Assert.Equal("stage", model.SearchText);
            await PublishCurrentSearchAsync(model, platform, token);

            model.Space = PanelSpace.History;
            Assert.Equal("archive", model.SearchText);
            Assert.Equal("Editor", model.SearchSource);
            Assert.Equal<ClipItemType?>(ClipItemType.Text, model.SearchType);
            Assert.True(model.SearchTodayOnly);
            Assert.True(model.SearchPinnedOnly);
            await PublishCurrentSearchAsync(model, platform, token);
            Assert.Equal(history.Id, Assert.Single(model.FilteredItems).Id);
        });
    }

    /// <summary>Rejects results, pending Enter waiters and quick-mode targets belonging to the outgoing space.</summary>
    [Fact]
    public Task SwitchingSpacesCancelsAnOutgoingSearchWhileTheIncomingSearchWaits()
    {
        var history = new ClipItem { Type = ClipItemType.Text, Text = "archive" };
        var queued = new ClipItem { Type = ClipItemType.Text, Text = "queue sample", IsQueued = true };
        return WithSpaceSearchAsync([history, queued], new AppSettings(), async (model, platform, token) =>
        {
            model.Space = PanelSpace.Queue;
            model.SearchText = "queue";
            await PublishCurrentSearchAsync(model, platform, token);
            model.QuickModeCycle();
            Assert.Equal(queued.Id, model.QuickModeCurrent()?.Id);

            model.Space = PanelSpace.History;
            model.SearchText = "archive";
            var oldResult = await platform.Posts.Reader.ReadAsync(token);
            var oldWaiter = model.AwaitSearchAsync(token);

            model.Space = PanelSpace.Queue;
            var queueWaiter = model.AwaitSearchAsync(token);
            var queueResult = await platform.Posts.Reader.ReadAsync(token);
            oldResult();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => oldWaiter);
            Assert.False(queueWaiter.IsCompleted);
            Assert.Empty(model.FilteredItems);
            Assert.Null(model.QuickModeCurrent());
            queueResult();
            await queueWaiter;
            Assert.Equal(queued.Id, Assert.Single(model.FilteredItems).Id);
        });
    }

    /// <summary>Clears text in every space at the next opening and retains filters only when requested.</summary>
    /// <param name="rememberPosition">Whether reopening should retain the previous structured filters</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task ReopeningHonorsFilterPreferenceAndRefreshesChangesMadeWhileHidden(bool rememberPosition)
    {
        var old = new ClipItem { Type = ClipItemType.Text, Text = "queue old", IsQueued = true, IsPinned = true };
        var latest = new ClipItem { Type = ClipItemType.Text, Text = "added while hidden", IsPinned = true };
        return WithSpaceSearchAsync([old], new AppSettings(), async (model, platform, token) =>
        {
            model.Space = PanelSpace.Queue;
            model.SearchPinnedOnly = true;
            model.SearchText = "queue";
            await PublishCurrentSearchAsync(model, platform, token);

            model.Space = PanelSpace.History;
            model.SearchType = ClipItemType.Text;
            await PublishCurrentSearchAsync(model, platform, token);
            model.SearchText = "old";
            var oldResult = await platform.Posts.Reader.ReadAsync(token);
            var oldWaiter = model.AwaitSearchAsync(token);
            model.SuspendSearchForPanelHide();
            model.Items.Add(latest);
            oldResult();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => oldWaiter);
            Assert.False(model.IsSearching);

            model.PrepareSearchForPanelOpen(rememberPosition);
            Assert.Empty(model.SearchText);
            Assert.Equal(rememberPosition, model.HasFilters);
            await PublishCurrentSearchAsync(model, platform, token);
            Assert.Contains(model.FilteredItems, item => item.Id == latest.Id);

            model.Space = PanelSpace.Queue;
            Assert.Empty(model.SearchText);
            Assert.Equal(rememberPosition, model.SearchPinnedOnly);
            await PublishCurrentSearchAsync(model, platform, token);
            Assert.Equal(old.Id, Assert.Single(model.FilteredItems).Id);
        });
    }

    /// <summary>Checks qualifier combinations and confirms that unknown or escaped tokens still match plain text.</summary>
    [Fact]
    public async Task SearchQualifiersUseCapturedFieldsAndPreservePlainTextAndRegex()
    {
        var store = new HistoryStore();
        var middle = DateTime.Today.AddDays(-1);
        var image = new ClipItem
        {
            Type = ClipItemType.Image, ImagePath = store.NewImagePath(), OcrText = "chosen fragment",
            FullImageOcrText = "older invoice", SourceApp = "Desktop Browser", CreatedAt = middle, IsPinned = true
        };
        var wrongApp = new ClipItem
        {
            Type = ClipItemType.Image, ImagePath = store.NewImagePath(), OcrText = "chosen fragment",
            FullImageOcrText = "older invoice", SourceApp = "Editor", CreatedAt = middle, IsPinned = true
        };
        var text = new ClipItem { Type = ClipItemType.Text, Text = "type:link before:bad project:42 older invoice", CreatedAt = middle };
        var link = new ClipItem { Type = ClipItemType.Text, Text = "See https://example.invalid/synthetic", CreatedAt = middle };
        var settings = new AppSettings();
        try
        {
            await File.WriteAllBytesAsync(image.ImagePath, [1]);
            await File.WriteAllBytesAsync(wrongApp.ImagePath, [1]);
            await WithSpaceSearchAsync([image, wrongApp, text, link], settings, async (model, platform, token) =>
            {
                var previousDay = FormattableString.Invariant($"{middle.AddDays(-1):yyyy-MM-dd}");
                var middleDay = FormattableString.Invariant($"{middle:yyyy-MM-dd}");
                var nextDay = FormattableString.Invariant($"{middle.AddDays(1):yyyy-MM-dd}");
                await ExpectAsync($"TYPE:image app:\"desktop browser\" pinned:true before:{nextDay} after:{previousDay} ocr:\"older invoice\" fragment", image);
                await ExpectAsync($"type:image app:browser before:{middleDay}", null);
                await ExpectAsync($"type:image app:browser after:{middleDay}", null);
                await ExpectAsync("type:image app:browser ocr:штмщшсу", image);
                await ExpectAsync("type:image app:browser ocr:\"chosen fragment\"", image);
                await ExpectAsync("ocr:\"older invoice\" type:text", null);
                await ExpectAsync("type:link pinned:false", link);
                await ExpectAsync("type:text before:bad project:42", text);
                await ExpectAsync(@"\type:link", text);

                settings.SearchUseRegex = true;
                await ExpectAsync("^type:link", text);

                /// <summary>Publishes a query and verifies its single expected result or empty result.</summary>
                async Task ExpectAsync(string query, ClipItem? expected)
                {
                    model.SearchText = query;
                    await PublishCurrentSearchAsync(model, platform, token);
                    Assert.False(model.SearchHasError);
                    if (expected is null)
                    {
                        Assert.Empty(model.FilteredItems);
                    }
                    else
                    {
                        Assert.Equal(expected.Id, Assert.Single(model.FilteredItems).Id);
                    }
                }
            });
        }
        finally
        {
            HistoryStore.DeleteImage(image);
            HistoryStore.DeleteImage(wrongApp);
        }
    }

    /// <summary>Removes a recently used clip from a date query even when its history position is unchanged.</summary>
    [Fact]
    public Task UsingAClipRefreshesItsDateQualifierWithoutMovingTheCard()
    {
        var old = new ClipItem { Type = ClipItemType.Text, Text = "archive", CreatedAt = DateTime.Today.AddDays(-1) };
        return WithSpaceSearchAsync([old], new AppSettings { MoveRecentToTop = false }, async (model, platform, token) =>
        {
            model.SearchText = FormattableString.Invariant($"before:{DateTime.Today:yyyy-MM-dd}");
            await PublishCurrentSearchAsync(model, platform, token);
            var displayed = Assert.Single(model.FilteredItems);

            model.MarkUsed(displayed);
            await PublishCurrentSearchAsync(model, platform, token);
            Assert.Empty(model.FilteredItems);
            Assert.Same(displayed, Assert.Single(model.Items));
        });
    }

    /// <summary>Runs a search scenario with a synthetic history in the shared isolated profile.</summary>
    /// <param name="items">Synthetic clips stored before the model is loaded</param>
    /// <param name="settings">Settings used to initialize the model</param>
    /// <param name="scenario">Test callback receiving the loaded model, fake dispatcher and fixture cancellation token</param>
    /// <param name="fixtureLimit">Optional fixture timeout replacing the five-second default</param>
    private static async Task WithSpaceSearchAsync(ClipItem[] items, AppSettings settings,
        Func<MainViewModel, DeferredSearchPlatform, CancellationToken, Task> scenario, TimeSpan? fixtureLimit = null)
    {
        var store = new HistoryStore();
        var original = await store.LoadAsync();
        var platform = new DeferredSearchPlatform();
        using var timeout = new CancellationTokenSource(fixtureLimit ?? TimeSpan.FromSeconds(5));
        try
        {
            await store.SaveAsync(items);
            await using var model = await LoadModelAsync(
                store: store,
                settings: settings,
                platform: platform,
                cancellationToken: timeout.Token);
            await scenario(model, platform, timeout.Token);
        }
        finally
        {
            await store.SaveAsync(original);
        }
    }

    /// <summary>Releases dispatcher callbacks until the current search settles.</summary>
    /// <param name="model">Model whose current search must finish</param>
    /// <param name="platform">Fake dispatcher holding pending publication callbacks</param>
    /// <param name="token">Cancellation token bounding the wait for callbacks</param>
    private static async Task PublishCurrentSearchAsync(MainViewModel model, DeferredSearchPlatform platform,
        CancellationToken token)
    {
        while (model.IsSearching)
        {
            (await platform.Posts.Reader.ReadAsync(token))();
        }
    }
}
