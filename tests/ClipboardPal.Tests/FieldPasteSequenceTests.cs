using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Core.ViewModels;

namespace ClipboardPal.Tests;

[Collection("History profile")]
public sealed class FieldPasteSequenceTests
{
    private const string Editor = "Synthetic Editor";
    private const string Browser = "Synthetic Browser";

    /// <summary>Stopping after a posted field must not restore its consumed position when a tray move is undone.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public Task FieldPasteUndoRespectsThePostedRemovalPolicy(bool remove, bool undoFirst)
    {
        ClipItem[] cards = [Field("first", 0), Field("second", 1)];
        cards[0].IsPinned = cards[1].IsPinned = false;
        var settings = new AppSettings { QueueRemoveAfterPaste = remove, SkipTrash = false };
        return WithQueueAsync(cards, settings, async (model, lists, token) =>
        {
            var step = Assert.IsType<FieldPasteStep>(model.BeginFieldPaste());
            Assert.True(await model.VerifyFieldSourceAsync(step, lists, token));
            model.ClearHistoryUnpinned();
            Assert.Empty(model.Items);
            if (undoFirst)
            {
                Assert.True(model.TryUndoHistoryMove());
            }
            Assert.Equal((FieldPasteStatus.Changed, null), await model.CommitPostedFieldAsync(step, lists));
            if (!undoFirst)
            {
                Assert.True(model.TryUndoHistoryMove());
            }
            Assert.Equal(2, model.Items.Count);
            Assert.Equal((remove ? cards[1..] : cards).Select(item => item.Id), model.FilteredItems.Select(item => item.Id));
        });
    }

    /// <summary>A pinned field already posted is consumed in its own queue even if clearing another card interrupted the series.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public Task FieldPasteClearDuringPostConsumesOnlyTheSentField(bool named, bool fail)
    {
        ClipItem[] cards = [Field("first", 0), Field("second", 1), Field("third", 2)];
        cards[2].IsPinned = false;
        var settings = new AppSettings { QueueRemoveAfterPaste = true, SkipTrash = true };
        return WithQueueAsync(cards, settings, async (model, lists, token) =>
        {
            var source = named ? await CreateQueueAsync(lists, "A", [cards[0].Id, cards[1].Id], token) : null;
            if (source is not null)
            {
                Assert.True(model.OpenNamedQueue(source));
            }
            var step = Assert.IsType<FieldPasteStep>(model.BeginFieldPaste());
            Assert.True(await model.VerifyFieldSourceAsync(step, lists, token));
            Func<Task<HistoryClearOutcome>>? accept = null;
            Assert.True(model.RequestPanelClear(true, (_, _, commit) => accept = commit));
            Assert.NotNull(accept);
            var blocker = AppDataPaths.PendingHistoryClearFile;
            if (fail)
            {
                Directory.CreateDirectory(blocker);
            }
            try
            {
                Assert.Equal(fail ? HistoryClearOutcome.Failed : HistoryClearOutcome.Saved, await accept());
            }
            finally
            {
                if (fail)
                {
                    Directory.Delete(blocker);
                }
            }
            Assert.False(model.MatchesFieldRevision(step));
            Assert.Equal((FieldPasteStatus.Changed, null), await model.CommitPostedFieldAsync(step, lists));
            var survivors = fail ? cards : cards[..2];
            Guid[] expected = named ? [cards[1].Id] : survivors.Skip(1).Select(c => c.Id).ToArray();
            await AssertStoredOrderAsync(lists, source, expected, survivors.Select(c => c.Id), token);
            Assert.Equal(expected, model.FilteredItems.Select(c => c.Id));
        });
    }

    /// <summary>Consecutive tray clears may interrupt one post, but a newly started series owns its own receipt.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task FieldPasteRepeatedClearsPreserveOnlyTheCurrentPostedReceipt(bool restart)
    {
        ClipItem[] cards = [Field("first", 0), Field("second", 1), Field("third", 2)];
        cards[2].IsPinned = false;
        var settings = new AppSettings { QueueRemoveAfterPaste = true, SkipTrash = false };
        return WithQueueAsync(cards, settings, async (model, lists, token) =>
        {
            var first = Assert.IsType<FieldPasteStep>(model.BeginFieldPaste());
            Assert.True(await model.VerifyFieldSourceAsync(first, lists, token));
            model.ClearHistoryUnpinned();
            var current = restart ? Assert.IsType<FieldPasteStep>(model.BeginFieldPaste()) : first;
            model.AddCaptured(new ClipItem { Text = "fourth", Hash = "fourth" });
            model.ClearHistoryUnpinned();
            Assert.Equal(2, model.TrashItems.Count);
            if (restart)
            {
                Assert.Equal((FieldPasteStatus.Changed, null), await model.CommitPostedFieldAsync(first, lists));
                Assert.True(current.Item.IsQueued);
            }
            Assert.Equal((FieldPasteStatus.Changed, null), await model.CommitPostedFieldAsync(current, lists));
            Assert.Equal(cards[1].Id, Assert.Single(model.FilteredItems).Id);
            Assert.Equal((FieldPasteStatus.Changed, null), await model.CommitPostedFieldAsync(current, lists));
            Assert.Equal(cards[1].Id, Assert.Single(model.FilteredItems).Id);
        });
    }

    /// <summary>A late receipt for an interrupted field cannot consume a new user decision about that field.</summary>
    [Theory]
    [InlineData("restage")]
    [InlineData("tab")]
    [InlineData("option")]
    public Task FieldPasteUndoDoesNotReviveObsoleteConsent(string change)
    {
        ClipItem[] cards = [Field("first", 0), Field("second", 1)];
        cards[0].IsPinned = cards[1].IsPinned = false;
        var settings = new AppSettings { QueueRemoveAfterPaste = true, SkipTrash = false };
        return WithQueueAsync(cards, settings, async (model, lists, _) =>
        {
            var step = Assert.IsType<FieldPasteStep>(model.BeginFieldPaste());
            model.ClearHistoryUnpinned();
            Assert.True(model.TryUndoHistoryMove());
            switch (change)
            {
                case "restage":
                    model.ToggleQueueCommand.Execute(step.Item);
                    model.ToggleQueueCommand.Execute(step.Item);
                    break;
                case "tab":
                    model.Space = PanelSpace.History;
                    model.Space = PanelSpace.Queue;
                    break;
                case "option":
                    settings.QueueRemoveAfterPaste = false;
                    settings.QueueRemoveAfterPaste = true;
                    break;
                default: throw new ArgumentOutOfRangeException(nameof(change));
            }
            Assert.Equal((FieldPasteStatus.Changed, null), await model.CommitPostedFieldAsync(step, lists));
            Assert.True(step.Item.IsQueued);
            Assert.Equal(2, model.QueueCount);
        });
    }

    /// <summary>Keeps the original two visible fields when reopening clears the filters and changes the visible page.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public Task FieldSequenceRetainsTheOriginalVisibleIdsAfterReopening(bool named, bool remove)
    {
        var wrongText = Field("unrelated", 0);
        var wrongSource = Field("address wrong source", 1, source: Browser);
        var wrongPin = Field("address unpinned", 2);
        wrongPin.IsPinned = false;
        var wrongDay = Field("address yesterday", 3);
        wrongDay.CreatedAt = wrongDay.CreatedAt.AddDays(-1);
        var first = Field("address first", 4);
        var second = Field("address second", 5);
        var beyondPage = Field("address third", 6);
        ClipItem[] cards = [wrongText, wrongSource, wrongPin, wrongDay, first, second, beyondPage];
        var originalIds = cards.Select(card => card.Id).ToArray();
        var settings = new AppSettings { PopupItemLimit = 2, QueueRemoveAfterPaste = remove };

        return WithQueueAsync(cards, settings, async (model, lists, token) =>
        {
            ClipList? source = named ? await CreateQueueAsync(lists, "A", originalIds, token) : null;
            if (source is not null)
            {
                Assert.True(model.OpenNamedQueue(source));
            }
            model.SearchSource = Editor;
            await model.AwaitSearchAsync(token);
            model.SearchPinnedOnly = true;
            await model.AwaitSearchAsync(token);
            model.SearchTodayOnly = true;
            await model.AwaitSearchAsync(token);
            model.SearchText = "address";
            await model.AwaitSearchAsync(token);
            Assert.Equal(new[] { first.Id, second.Id }, model.FilteredItems.Select(card => card.Id));
            model.SelectIndex(1);
            Assert.Equal(second.Id, model.SelectedClip?.Id);

            var step = Assert.IsType<FieldPasteStep>(model.BeginFieldPaste());
            Assert.Equal((1, 2, first.Id, first.Text), (step.Number, step.Total, step.Item.Id, step.Text));
            Assert.True(await model.VerifyFieldSourceAsync(step, lists, token));
            // Preview and source verification have no authority to consume a field.
            await AssertStoredOrderAsync(lists, source, originalIds, originalIds, token);

            model.SuspendSearchForPanelHide();
            Assert.Null(model.BeginFieldPaste());
            var (status, next) = await model.CommitPostedFieldAsync(step, lists);
            Assert.Equal(FieldPasteStatus.Next, status);
            var nextStep = Assert.IsType<FieldPasteStep>(next);
            var afterFirst = remove ? originalIds.Where(id => id != first.Id).ToArray() : originalIds;
            await AssertStoredOrderAsync(lists, source, afterFirst, originalIds, token);

            model.PrepareSearchForPanelOpen(rememberCardPosition: false);
            await model.AwaitSearchAsync(token);
            Assert.Equal(new[] { wrongText.Id, wrongSource.Id }, model.FilteredItems.Select(card => card.Id));
            Assert.Equal((2, 2, second.Id, second.Text), (nextStep.Number, nextStep.Total, nextStep.Item.Id, nextStep.Text));
            Assert.Same(Assert.Single(model.Items, card => card.Id == second.Id), nextStep.Item);
            Assert.DoesNotContain(model.FilteredItems, card => card.Id == nextStep.Item.Id);
            Assert.True(await model.VerifyFieldSourceAsync(nextStep, lists, token));

            Assert.Equal((FieldPasteStatus.Complete, null), await model.CommitPostedFieldAsync(nextStep, lists));
            var remaining = remove ? afterFirst.Where(id => id != second.Id).ToArray() : afterFirst;
            await AssertStoredOrderAsync(lists, source, remaining, originalIds, token);
            Assert.Empty(model.TrashItems);
            Assert.Equal(originalIds.Order(), model.Items.Select(card => card.Id).Order());
        });
    }

    /// <summary>Refuses a draft, whitespace or an embedded NUL among otherwise eligible fields.</summary>
    [Theory]
    [InlineData("  ", false)]
    [InlineData("first\0tail", false)]
    [InlineData("first", true)]
    public Task IneligibleVisibleCardPreventsStartingTheSequence(string text, bool editing) =>
        WithQueueAsync([Field(text, 0), Field("second", 1)], new AppSettings(), (model, _, _) =>
        {
            Assert.Equal(2, model.FilteredItems.Count);
            if (editing)
            {
                model.FilteredItems[0].BeginEdit();
            }
            Assert.Null(model.BeginFieldPaste());
            return Task.CompletedTask;
        });

    /// <summary>Rejects a preview from A after switching to B and back even when both lists share the first clip.</summary>
    [Fact]
    public Task ReturningToTheSameNamedQueueDoesNotReviveTheOldPreview()
    {
        ClipItem[] cards = [Field("shared", 0), Field("only in A", 1), Field("only in B", 2)];
        return WithQueueAsync(cards, new AppSettings { QueueRemoveAfterPaste = true }, async (model, lists, token) =>
        {
            var queueA = await CreateQueueAsync(lists, "A", [cards[0].Id, cards[1].Id], token);
            var queueB = await CreateQueueAsync(lists, "B", [cards[0].Id, cards[2].Id], token);
            Assert.True(model.OpenNamedQueue(queueA));
            var obsolete = Assert.IsType<FieldPasteStep>(model.BeginFieldPaste());
            Assert.True(await model.VerifyFieldSourceAsync(obsolete, lists, token));

            Assert.True(model.OpenNamedQueue(queueB));
            Assert.True(model.OpenNamedQueue(queueA));

            Assert.False(model.MatchesFieldRevision(obsolete));
            Assert.False(await model.VerifyFieldSourceAsync(obsolete, lists, token));
            Assert.Equal((FieldPasteStatus.Changed, null), await model.CommitPostedFieldAsync(obsolete, lists));
            var fresh = Assert.IsType<FieldPasteStep>(model.BeginFieldPaste());
            Assert.Equal(obsolete.Item.Id, fresh.Item.Id);
            Assert.True(await model.VerifyFieldSourceAsync(fresh, lists, token));
            await AssertStoredOrderAsync(lists, queueA, queueA.ItemIds, cards.Select(card => card.Id), token);
            await AssertStoredOrderAsync(lists, queueB, queueB.ItemIds, cards.Select(card => card.Id), token);
        });
    }

    /// <summary>Stops a previously verified field when its text, visibility or removal option changes.</summary>
    [Theory]
    [InlineData("text")]
    [InlineData("excluded")]
    [InlineData("remove")]
    public Task AChangedFieldCannotConsumeMembership(string change)
    {
        ClipItem[] cards = [Field("first", 0), Field("second", 1, source: Browser)];
        var settings = new AppSettings { QueueRemoveAfterPaste = true, HideExcludedAppHistory = true };
        return WithQueueAsync(cards, settings, async (model, lists, token) =>
        {
            var step = Assert.IsType<FieldPasteStep>(model.BeginFieldPaste());
            Assert.True(await model.VerifyFieldSourceAsync(step, lists, token));

            switch (change)
            {
                case "text":
                    step.Item.Text = "changed";
                    Assert.False(model.MatchesFieldRevision(step));
                    break;
                case "excluded":
                    settings.ExcludedApps = Editor;
                    Assert.Equal(cards[1].Id, Assert.Single(model.FilteredItems).Id);
                    break;
                case "remove":
                    settings.QueueRemoveAfterPaste = false;
                    break;
            }

            Assert.Equal("first", step.Text);
            Assert.False(model.IsFieldCurrent(step));
            Assert.False(await model.VerifyFieldSourceAsync(step, lists, token));
            Assert.Equal((FieldPasteStatus.Changed, null), await model.CommitPostedFieldAsync(step, lists));
            Assert.All(model.Items, card => Assert.True(card.IsQueued));
            var originalIds = cards.Select(card => card.Id).ToArray();
            await AssertStoredOrderAsync(lists, null, originalIds, originalIds, token);
        });
    }

    /// <summary>Keeps the posted field consumed but stops before showing a later field whose original text changed.</summary>
    [Fact]
    public Task EditingTheNextFieldStopsProgressionAfterConsumingOnlyThePostedField()
    {
        ClipItem[] cards = [Field("first", 0), Field("second", 1)];
        return WithQueueAsync(cards, new AppSettings { QueueRemoveAfterPaste = true }, async (model, lists, token) =>
        {
            var step = Assert.IsType<FieldPasteStep>(model.BeginFieldPaste());
            Assert.True(await model.VerifyFieldSourceAsync(step, lists, token));
            model.FilteredItems[1].Text = "changed second";

            Assert.Equal((FieldPasteStatus.Changed, null), await model.CommitPostedFieldAsync(step, lists));
            await AssertStoredOrderAsync(lists, null, [cards[1].Id], cards.Select(card => card.Id), token);
            Assert.Equal(cards[1].Id, Assert.Single(model.FilteredItems).Id);
        });
    }

    /// <summary>Rejects an external list reorder before posting and requests review when a later commit conflicts.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ExternalNamedQueueEditSurvivesVerificationOrAConflictingCommit(bool afterVerification)
    {
        ClipItem[] cards = [Field("first", 0), Field("second", 1), Field("third", 2)];
        var originalIds = cards.Select(card => card.Id).ToArray();
        return WithQueueAsync(cards, new AppSettings { QueueRemoveAfterPaste = true }, async (model, lists, token) =>
        {
            var queue = await CreateQueueAsync(lists, "A", originalIds, token);
            Assert.True(model.OpenNamedQueue(queue));
            var step = Assert.IsType<FieldPasteStep>(model.BeginFieldPaste());
            if (afterVerification)
            {
                Assert.True(await model.VerifyFieldSourceAsync(step, lists, token));
            }

            var changed = queue with { ItemIds = [cards[0].Id, cards[2].Id, cards[1].Id] };
            Assert.Equal(ClipListStatus.Success, (await lists.SaveAsync(queue, changed, token)).Status);
            if (afterVerification)
            {
                Assert.Equal((FieldPasteStatus.SaveFailed, null), await model.CommitPostedFieldAsync(step, lists));
            }
            else
            {
                Assert.False(await model.VerifyFieldSourceAsync(step, lists, token));
            }
            Assert.True(model.NamedQueueNeedsReload);
            Assert.False(model.MatchesFieldRevision(step));
            Assert.Null(model.BeginFieldPaste());
            Assert.Equal(originalIds, model.NamedQueue?.ItemIds);
            await AssertStoredOrderAsync(lists, queue, changed.ItemIds, originalIds, token);
            Assert.Empty(model.TrashItems);

            var reloaded = await lists.LoadAsync(token);
            model.RefreshNamedQueue(reloaded.Lists);
            Assert.False(model.NamedQueueNeedsReload);
            Assert.Equal(changed.ItemIds, model.FilteredItems.Select(card => card.Id));
        });
    }

    /// <summary>Stops an unconfirmed main-queue commit while preserving the newest primary and recovery file.</summary>
    [Fact]
    public Task UnconfirmedDefaultQueueWriteLeavesNewerHistoryIntact()
    {
        ClipItem[] cards = [Field("first", 0), Field("second", 1)];
        return WithQueueAsync(cards, new AppSettings { QueueRemoveAfterPaste = true }, async (model, lists, token) =>
        {
            var step = Assert.IsType<FieldPasteStep>(model.BeginFieldPaste());
            Assert.True(await model.VerifyFieldSourceAsync(step, lists, token));
            var external = new ClipItem { Type = ClipItemType.Text, Text = "external record" };
            await new HistoryStore().SaveAsync([.. cards, external], token);
            var primary = await File.ReadAllBytesAsync(AppDataPaths.HistoryFile, token);
            var recovery = await File.ReadAllBytesAsync(AppDataPaths.HistoryRecoveryFile, token);

            Assert.Equal((FieldPasteStatus.SaveFailed, null), await model.CommitPostedFieldAsync(step, lists));

            Assert.True(model.CanRetryHistorySave);
            Assert.Equal(primary, await File.ReadAllBytesAsync(AppDataPaths.HistoryFile, token));
            Assert.Equal(recovery, await File.ReadAllBytesAsync(AppDataPaths.HistoryRecoveryFile, token));
            var saved = await new HistoryStore().LoadAsync(token);
            Assert.Equal(cards.Select(card => card.Id), saved.Where(card => card.IsQueued).Select(card => card.Id));
            Assert.Equal(external.Text, Assert.Single(saved, card => card.Id == external.Id).Text);
            Assert.Contains(model.Items, card => card.Id == step.Item.Id && card.Text == step.Text);
            Assert.Empty(model.TrashItems);
        });
    }

    /// <summary>Runs a Core scenario against the test history profile and a private list file.</summary>
    private static async Task WithQueueAsync(ClipItem[] cards, AppSettings settings,
        Func<MainViewModel, ClipListStore, CancellationToken, Task> scenario)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var store = new HistoryStore();
        var original = await store.LoadAsync(timeout.Token);
        var folder = Directory.CreateTempSubdirectory("clipboardpal-field-sequence-");
        try
        {
            await store.SaveAsync(cards, timeout.Token);
            var platform = new CorePlatform();
            var lists = new ClipListStore(Path.Combine(folder.FullName, ClipListStore.FileName));
            await using var model = new MainViewModel(store, settings, new ClipQueueService(),
                platform, platform, platform, platform, platform, new LocalizationService());
            await model.HistoryLoaded.WaitAsync(timeout.Token);
            model.Space = PanelSpace.Queue;
            await model.AwaitSearchAsync(timeout.Token);
            await scenario(model, lists, timeout.Token);
        }
        finally
        {
            try
            {
                await new HistoryStore().SaveAsync(original);
            }
            finally
            {
                folder.Delete(recursive: true);
            }
        }
    }

    /// <summary>Builds a text card with an explicit position in the restored main queue.</summary>
    private static ClipItem Field(string text, long position, string source = Editor) => new()
    {
        Type = ClipItemType.Text,
        Text = text,
        SourceApp = source,
        IsPinned = true,
        IsQueued = true,
        QueuePosition = position
    };

    /// <summary>Creates a named queue in the fixture's local list store.</summary>
    private static async Task<ClipList> CreateQueueAsync(ClipListStore store, string name, IReadOnlyList<Guid> ids,
        CancellationToken token)
    {
        var queue = new ClipList(Guid.NewGuid(), name, ClipListKind.Queue, ids);
        Assert.Equal(ClipListStatus.Success, (await store.SaveAsync(null, queue, token)).Status);
        return queue;
    }

    /// <summary>Reads the persisted files and checks queue order and retained history IDs.</summary>
    private static async Task AssertStoredOrderAsync(ClipListStore lists, ClipList? source, IReadOnlyList<Guid> order,
        IEnumerable<Guid> historyIds, CancellationToken token)
    {
        var expectedHistory = historyIds.ToArray();
        var history = await new HistoryStore().LoadAsync(token);
        Assert.Equal(expectedHistory.Order(), history.Select(card => card.Id).Order());
        var mainOrder = source is null ? order : expectedHistory;
        Assert.Equal(mainOrder, history.Where(card => card.IsQueued).OrderBy(card => card.QueuePosition).Select(card => card.Id));
        if (source is not null)
        {
            var result = await lists.LoadAsync(token);
            Assert.Equal(ClipListStatus.Success, result.Status);
            Assert.Equal(order, Assert.Single(result.Lists, list => list.Id == source.Id).ItemIds);
        }
    }

    private sealed class CorePlatform : IOcrService, ISoundService, ITrayFeedbackService, IUiDispatcher, ILinkPreviewService
    {
        /// <summary>Rejects recognition since all fixtures are text.</summary>
        public Task<OcrResult> RecognizeAsync(string path, CancellationToken token = default) =>
            throw new InvalidOperationException("Text fixtures do not use OCR.");

        /// <summary>Rejects probing since the test exercises only local queue state.</summary>
        public Task<IReadOnlyList<OcrEngineStatus>> ProbeAsync(CancellationToken token = default) =>
            throw new InvalidOperationException("Queue fixtures do not probe OCR engines.");

        /// <summary>Rejects network requests.</summary>
        public Task<LinkPreview?> FetchAsync(string url, CancellationToken token = default) =>
            throw new InvalidOperationException("Queue fixtures do not fetch previews.");

        /// <summary>Absorbs feedback without an audio device.</summary>
        public void PlayCopySound(CopySoundKind kind) { }

        /// <summary>Accepts the tray preference without native resources.</summary>
        public void SetVisible(bool visible) { }

        /// <summary>Absorbs tray animation requests.</summary>
        public void AnimateCopy() { }

        /// <summary>Runs view-model dispatch work in the fixture.</summary>
        public bool CheckAccess() => true;

        /// <summary>Publishes the search result immediately when the worker posts it.</summary>
        public void Post(Action action) => action();

        /// <summary>Executes a requested dispatcher action inline.</summary>
        public Task InvokeAsync(Action action)
        {
            action();
            return Task.CompletedTask;
        }
    }
}
