using Avalonia.Headless;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Core.ViewModels;

namespace ClipboardPal.Tests;

public sealed partial class PanelInteractionTests
{
    /// <summary>Keeps excluded and filtered slots in place and applies membership edits only to the named queue.</summary>
    [Fact]
    public async Task NamedQueueEditsPreserveHiddenSlotsDefaultQueueAndHistory()
    {
        var folder = Directory.CreateTempSubdirectory("clipboardpal-named-queue-");
        try
        {
            var path = Path.Combine(folder.FullName, ClipListStore.FileName);
            var store = new ClipListStore(path);
            var cards = SampleCards(5);
            cards[0].Text = "matching first";
            cards[1].Text = "matching excluded";
            cards[1].SourceApp = "Synthetic Excluded Editor";
            cards[3].Text = "matching last";

            await WithPanelAsync(cards, async (_, model, settings, _, token) =>
            {
                settings.HideExcludedAppHistory = true;
                settings.ExcludedApps = cards[1].SourceApp!;
                var first = model.Items.Single(item => item.Id == cards[0].Id);
                var last = model.Items.Single(item => item.Id == cards[3].Id);
                var defaultOnly = model.Items.Single(item => item.Id == cards[4].Id);
                model.ToggleQueueCommand.Execute(last);
                model.ToggleQueueCommand.Execute(defaultOnly);
                model.ToggleQueueCommand.Execute(first);
                ClipItem[] defaultOrder = [last, defaultOnly, first];
                var defaultPositions = defaultOrder.Select(item => item.QueuePosition).ToArray();

                var queue = new ClipList(
                    Id: Guid.NewGuid(),
                    Name: "A",
                    Kind: ClipListKind.Queue,
                    ItemIds: [last.Id, cards[1].Id, cards[2].Id, first.Id]);
                var otherQueue = new ClipList(
                    Id: Guid.NewGuid(),
                    Name: "B",
                    Kind: ClipListKind.Queue,
                    ItemIds: [first.Id, last.Id]);
                Assert.Equal(ClipListStatus.Success, (await store.SaveAsync(null, queue, token)).Status);
                Assert.Equal(ClipListStatus.Success, (await store.SaveAsync(null, otherQueue, token)).Status);

                Assert.True(model.OpenNamedQueue(queue));
                await model.AwaitSearchAsync(token);
                Assert.Equal(new[] { last.Id, cards[2].Id, first.Id }, model.FilteredItems.Select(item => item.Id));
                model.SearchText = "matching";
                await model.AwaitSearchAsync(token);
                Assert.Equal([last, first], model.FilteredItems);

                Assert.True(await model.MoveNamedQueueAsync(first, 0, store));
                await model.AwaitSearchAsync(token);
                Assert.Equal([first, last], model.FilteredItems);
                Assert.Equal(new[] { first.Id, cards[1].Id, cards[2].Id, last.Id }, model.NamedQueue?.ItemIds);
                Assert.True(await model.RemoveNamedQueueMemberAsync(last, store));
                await model.AwaitSearchAsync(token);
                Assert.Same(first, Assert.Single(model.FilteredItems));
                Assert.False(model.NamedQueueNeedsReload);

                model.DeleteCommand.Execute(first);
                Assert.True(first.IsQueued);
                model.ToggleQueueCommand.Execute(first);
                Assert.True(first.IsQueued);
                model.ClearUnpinnedCommand.Execute(null);
                await model.AwaitSearchAsync(token);
                Assert.Same(first, Assert.Single(model.FilteredItems));
                Assert.Equal(cards.Select(item => item.Id), model.Items.Select(item => item.Id));
                Assert.Empty(model.TrashItems);

                var saved = await new ClipListStore(path).LoadAsync(token);
                Assert.Equal(ClipListStatus.Success, saved.Status);
                Assert.Equal(new[] { first.Id, cards[1].Id, cards[2].Id },
                    Assert.Single(saved.Lists, list => list.Id == queue.Id).ItemIds);
                Assert.Equal(otherQueue.ItemIds, Assert.Single(saved.Lists, list => list.Id == otherQueue.Id).ItemIds);

                model.LeaveNamedQueue();
                model.SearchText = string.Empty;
                await model.AwaitSearchAsync(token);
                Assert.Equal(PanelSpace.Queue, model.Space);
                Assert.False(model.IsNamedQueueSpace);
                Assert.Equal(defaultOrder, model.FilteredItems);
                Assert.Equal(defaultPositions, model.FilteredItems.Select(item => item.QueuePosition));
            }, collectionStore: store);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>Retains the named queue across tabs and reopening, and applies a saved queue search to the default queue.</summary>
    [Fact]
    public Task NamedQueueSurvivesTabsAndReopeningUntilASavedQueueSearchApplies() => WithPanelAsync(
        SampleCards(3), async (window, model, _, _, token) =>
        {
            var defaultClip = model.Items[0];
            var first = model.Items[1];
            var second = model.Items[2];
            model.ToggleQueueCommand.Execute(defaultClip);
            var queue = new ClipList(
                Id: Guid.NewGuid(),
                Name: "A",
                Kind: ClipListKind.Queue,
                ItemIds: [second.Id, first.Id]);

            Assert.True(model.OpenNamedQueue(queue));
            model.SetSpaceCommand.Execute(PanelSpace.History);
            await model.AwaitSearchAsync(token);
            Assert.False(model.IsNamedQueueSpace);
            Assert.Equal(3, model.FilteredItems.Count);
            model.SetSpaceCommand.Execute(PanelSpace.Queue);
            await model.AwaitSearchAsync(token);
            Assert.True(model.IsNamedQueueSpace);
            Assert.Equal(queue.Id, model.NamedQueue?.Id);
            Assert.Equal([second, first], model.FilteredItems);

            model.SearchText = "001";
            await model.AwaitSearchAsync(token);
            Assert.Same(first, Assert.Single(model.FilteredItems));
            window.HidePanel();
            window.ShowPanel();
            await model.AwaitSearchAsync(token);
            Assert.True(model.IsNamedQueueSpace);
            Assert.Equal(queue.Id, model.NamedQueue?.Id);
            Assert.Empty(model.SearchText);
            Assert.Equal([second, first], model.FilteredItems);

            var savedSearch = new SavedSearchCriteria(
                Space: PanelSpace.Queue,
                Text: "000",
                Source: null,
                Type: null,
                TodayOnly: false,
                PinnedOnly: false,
                UseRegex: false,
                CaseSensitive: false);
            Assert.True(model.ApplySavedSearch(savedSearch));
            await model.AwaitSearchAsync(token);
            Assert.Equal(PanelSpace.Queue, model.Space);
            Assert.False(model.IsNamedQueueSpace);
            Assert.Equal("000", model.SearchText);
            Assert.Same(defaultClip, Assert.Single(model.FilteredItems));
        });

    /// <summary>Cancels a named queue's pending search and rejects a late result after switching queues.</summary>
    [Fact]
    public Task SwitchingNamedQueuesCancelsTheOutgoingSearch() => WithPanelAsync(
        SampleCards(3), async (_, model, _, platform, token) =>
        {
            var shared = model.Items[0];
            var onlyInA = model.Items[1];
            var onlyInB = model.Items[2];
            var queueA = new ClipList(
                Id: Guid.NewGuid(),
                Name: "A",
                Kind: ClipListKind.Queue,
                ItemIds: [shared.Id, onlyInA.Id]);
            var queueB = new ClipList(
                Id: Guid.NewGuid(),
                Name: "B",
                Kind: ClipListKind.Queue,
                ItemIds: [onlyInB.Id, shared.Id]);

            Assert.True(model.OpenNamedQueue(queueA));
            model.SearchText = "001";
            var pendingSearch = model.AwaitSearchAsync();
            var publishA = await platform.SearchCompletions.Reader.ReadAsync(token);
            Assert.True(model.IsSearching);

            Assert.True(model.OpenNamedQueue(queueB));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pendingSearch.WaitAsync(token));
            Assert.True(pendingSearch.IsCanceled);
            Assert.Empty(model.SearchText);
            await model.AwaitSearchAsync(token);
            publishA();

            Assert.Equal(queueB.Id, model.NamedQueue?.Id);
            Assert.Equal([onlyInB, shared], model.FilteredItems);
        }, holdSearchResults: true);

    /// <summary>Updates the active queue's cards and count when startup replaces the empty history.</summary>
    [Fact]
    public async Task NamedQueueOpenedDuringStartupPublishesCardsWhenHistoryLoads()
    {
        var session = HeadlessTestHost.For<PanelApplication>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await DispatchPanelScenarioAsync(session, timeout, async () =>
        {
            using var releaseWrite = new ManualResetEventSlim();
            var writeStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var cards = SampleCards(3);
            var queue = new ClipList(
                Id: Guid.NewGuid(),
                Name: "A",
                Kind: ClipListKind.Queue,
                ItemIds: [cards[2].Id, cards[0].Id]);
            var store = new HistoryStore();
            var write = store.SaveAsync(WaitForRelease(), timeout.Token);
            MainViewModel? model = null;
            try
            {
                await writeStarted.Task.WaitAsync(timeout.Token);
                var platform = new Platform(holdSearchResults: false);
                model = new MainViewModel(
                    store: store,
                    settings: new AppSettings(),
                    queue: new ClipQueueService(),
                    linkPreview: platform,
                    ocr: platform,
                    sound: platform,
                    tray: platform,
                    dispatcher: platform,
                    l10n: new LocalizationService());

                Assert.False(model.HistoryLoaded.IsCompleted);
                Assert.True(model.OpenNamedQueue(queue));
                Assert.Equal(0, model.QueueCount);
                Assert.Empty(model.FilteredItems);
                int? publishedCount = null;
                model.PropertyChanged += (sender, args) =>
                {
                    if (args.PropertyName == nameof(MainViewModel.QueueCount) && sender is MainViewModel panel)
                    {
                        publishedCount = panel.QueueCount;
                    }
                };

                releaseWrite.Set();
                await model.HistoryLoaded.WaitAsync(timeout.Token);
                Assert.True(model.IsNamedQueueSpace);
                Assert.Equal(queue.Id, model.NamedQueue?.Id);
                Assert.Equal(2, model.QueueCount);
                Assert.Equal(2, publishedCount);
                Assert.Equal(queue.ItemIds, model.FilteredItems.Select(item => item.Id));
            }
            finally
            {
                releaseWrite.Set();
                try
                {
                    await write;
                }
                finally
                {
                    if (model is not null)
                    {
                        await model.DisposeAsync();
                    }
                }
            }
            return true;

            // SaveAsync enumerates this snapshot while holding the history gate.
            IEnumerable<ClipItem> WaitForRelease()
            {
                writeStarted.TrySetResult();
                releaseWrite.Wait(timeout.Token);
                foreach (var card in cards)
                {
                    yield return card;
                }
            }
        });
    }
}
