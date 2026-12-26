using System.Threading.Channels;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Core.ViewModels;

namespace ClipboardPal.Tests;

[Collection("History profile")]
public sealed partial class SearchTests
{
    /// <summary>
    /// Holds two search completions and checks that publishing an obsolete one neither replaces results nor releases the current query waiter
    /// </summary>
    [Fact]
    public async Task ObsoleteCompletionCannotPublishOrReleaseWaitersForTheLatestQuery()
    {
        var store = new HistoryStore();
        var original = await store.LoadAsync();
        var first = new ClipItem { Type = ClipItemType.Text, Text = "first candidate" };
        var latest = new ClipItem { Type = ClipItemType.Text, Text = "latest candidate" };
        var platform = new DeferredSearchPlatform();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await store.SaveAsync([first, latest]);
            await using var model = await LoadModelAsync(
                store: store,
                settings: new AppSettings(),
                platform: platform,
                cancellationToken: timeout.Token);

            model.SearchText = "first";
            var oldResult = await platform.Posts.Reader.ReadAsync(timeout.Token);
            var waiter = model.AwaitSearchAsync(timeout.Token);
            Assert.True(model.IsSearching);

            model.SearchText = "latest";
            var latestResult = await platform.Posts.Reader.ReadAsync(timeout.Token);
            oldResult();

            Assert.True(model.IsSearching);
            Assert.False(waiter.IsCompleted);
            Assert.Equal(2, model.FilteredItems.Count);
            latestResult();
            await waiter;

            Assert.False(model.IsSearching);
            Assert.Equal(latest.Id, Assert.Single(model.FilteredItems).Id);
        }
        finally
        {
            await store.SaveAsync(original);
        }
    }

    /// <summary>
    /// Disposes the model with a search completion awaiting dispatch and checks that the waiter is canceled
    /// </summary>
    [Fact]
    public async Task DisposingWithAResultWaitingToPublishCancelsSearchWaiters()
    {
        var store = new HistoryStore();
        var original = await store.LoadAsync();
        var platform = new DeferredSearchPlatform();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await store.SaveAsync([new ClipItem { Type = ClipItemType.Text, Text = "first candidate" }]);
            await using var model = await LoadModelAsync(
                store: store,
                settings: new AppSettings(),
                platform: platform,
                cancellationToken: timeout.Token);

            model.SearchText = "no matches";
            var staleResult = await platform.Posts.Reader.ReadAsync(timeout.Token);
            var waiter = model.AwaitSearchAsync();
            await model.DisposeAsync();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiter.WaitAsync(TimeSpan.FromSeconds(2)));
            staleResult();
            Assert.False(model.IsSearching);
            Assert.Single(model.FilteredItems);
        }
        finally
        {
            await store.SaveAsync(original);
        }
    }

    /// <summary>
    /// Injects one dispatcher failure during snapshot creation and checks that the next query recovers
    /// </summary>
    [Fact]
    public async Task SearchReportsAnUnexpectedSnapshotFailureAndAcceptsTheNextQuery()
    {
        var store = new HistoryStore();
        var original = await store.LoadAsync();
        var platform = new DeferredSearchPlatform();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            var item = new ClipItem { Type = ClipItemType.Text, Text = "searchable candidate" };
            await store.SaveAsync([item]);
            await using var model = await LoadModelAsync(
                store: store,
                settings: new AppSettings(),
                platform: platform,
                cancellationToken: timeout.Token);

            platform.FailNextSnapshot();
            model.SearchText = "searchable";
            (await platform.Posts.Reader.ReadAsync(timeout.Token))();
            Assert.True(model.SearchHasError);
            Assert.False(model.IsSearching);
            Assert.Empty(model.FilteredItems);

            model.SearchText = "candidate";
            (await platform.Posts.Reader.ReadAsync(timeout.Token))();
            Assert.False(model.SearchHasError);
            Assert.Equal(item.Id, Assert.Single(model.FilteredItems).Id);
        }
        finally
        {
            await store.SaveAsync(original);
        }
    }

    /// <summary>
    /// Edits a queued card's title and checks that the queue search removes and reintroduces the relevant result
    /// </summary>
    [Fact]
    public async Task SearchInAShortQueueUpdatesWhenAQueuedTitleChanges()
    {
        var store = new HistoryStore();
        var original = await store.LoadAsync();
        var unqueued = new ClipItem { Type = ClipItemType.Text, Text = "revised card" };
        var queued = new ClipItem { Type = ClipItemType.Text, Text = "sample", Title = "draft", IsQueued = true };
        var platform = new DeferredSearchPlatform();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await store.SaveAsync([unqueued, queued]);
            await using var model = await LoadModelAsync(
                store: store,
                settings: new AppSettings(),
                platform: platform,
                cancellationToken: timeout.Token);
            model.Space = PanelSpace.Queue;
            var queuedCard = Assert.Single(model.FilteredItems);
            Assert.Equal(queued.Id, queuedCard.Id);

            model.SearchText = "revised";
            (await platform.Posts.Reader.ReadAsync(timeout.Token))();
            Assert.Empty(model.FilteredItems);

            queuedCard.Title = "revised title";
            (await platform.Posts.Reader.ReadAsync(timeout.Token))();
            Assert.Equal(queued.Id, Assert.Single(model.FilteredItems).Id);
        }
        finally
        {
            await store.SaveAsync(original);
        }
    }

    /// <summary>
    /// Uses an older card without promoting it and checks that the Today filter still includes it
    /// </summary>
    [Fact]
    public async Task EnablingTodayIncludesACardUsedWithoutChangingItsPosition()
    {
        var store = new HistoryStore();
        var original = await store.LoadAsync();
        var older = new ClipItem { Type = ClipItemType.Text, Text = "archive sample", CreatedAt = DateTime.Today.AddDays(-1) };
        var platform = new DeferredSearchPlatform();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await store.SaveAsync([older]);
            await using var model = await LoadModelAsync(
                store: store,
                settings: new AppSettings { MoveRecentToTop = false },
                platform: platform,
                cancellationToken: timeout.Token);

            model.SearchText = "archive";
            (await platform.Posts.Reader.ReadAsync(timeout.Token))();
            var card = Assert.Single(model.FilteredItems);
            model.MarkUsed(card);

            model.SearchTodayOnly = true;
            (await platform.Posts.Reader.ReadAsync(timeout.Token))();
            Assert.Equal(older.Id, Assert.Single(model.FilteredItems).Id);
        }
        finally
        {
            await store.SaveAsync(original);
        }
    }

    /// <summary>A real per-field timeout discards partial results and leaves the next query usable.</summary>
    [Fact]
    public Task SingleExpensiveMatchCannotPublishPartialResults()
    {
        var first = new ClipItem { Type = ClipItemType.Text, Text = "aaa" };
        var second = new ClipItem { Type = ClipItemType.Text, Text = new string('a', 128) + "!" };
        return WithSpaceSearchAsync([first, second], new AppSettings { SearchUseRegex = true },
            async (model, platform, token) =>
            {
                model.SearchText = "^(a+)+$";
                await PublishCurrentSearchAsync(model, platform, token);
                Assert.True(model.SearchHasError);
                Assert.Empty(model.FilteredItems);
                model.SearchText = "^aaa$";
                await PublishCurrentSearchAsync(model, platform, token);
                Assert.False(model.SearchHasError);
                Assert.Equal(first.Id, Assert.Single(model.FilteredItems).Id);
            });
    }

    /// <summary>Compares a short queue with a history scan that exceeds the aggregate budget.</summary>
    [Fact]
    public async Task RegexCanExhaustItsOverallBudgetEvenWhenOneCardFitsItsOwnTimeout()
    {
        var store = new HistoryStore();
        var original = await store.LoadAsync();
        const string input = "aaaa!";
        var clock = new MatchClock();
        var cards = Enumerable.Range(0, 750).Select(index => new ClipItem
        {
            Type = ClipItemType.Text, Text = input, IsQueued = index == 0
        }).ToArray();
        var platform = new DeferredSearchPlatform();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await store.SaveAsync(cards);
            var settings = new AppSettings { SearchUseRegex = true };
            await using var model = await LoadModelAsync(
                store: store,
                settings: settings,
                platform: platform,
                cancellationToken: timeout.Token,
                clock: clock);
            model.Space = PanelSpace.Queue;
            model.SearchText = "^(a+)+$";
            (await platform.Posts.Reader.ReadAsync(timeout.Token))();
            Assert.False(model.SearchHasError);
            Assert.Empty(model.FilteredItems);

            model.Space = PanelSpace.History;
            Assert.Empty(model.SearchText);
            var before = clock.Steps;
            model.SearchText = "^(a+)+$";
            (await platform.Posts.Reader.ReadAsync(timeout.Token))();
            Assert.True(model.SearchHasError);
            Assert.Empty(model.FilteredItems);
            // One start timestamp plus 200 field checks at five milliseconds each.
            Assert.Equal(201, clock.Steps - before);
        }
        finally
        {
            await store.SaveAsync(original);
        }
    }

    /// <summary>
    /// Combines source, clip type, pin state, and date filters and checks that both OCR fields remain searchable and refresh after edits
    /// </summary>
    [Fact]
    public async Task SearchCombinesSourceTypePinnedAndTodayAndKeepsBothOcrFieldsSearchable()
    {
        var store = new HistoryStore();
        var original = await store.LoadAsync();
        var today = DateTime.Today.AddHours(12);
        var older = new ClipItem { Type = ClipItemType.Text, Text = "hello", SourceApp = "Browser", CreatedAt = today.AddDays(-1), IsPinned = true };
        var otherApp = new ClipItem { Type = ClipItemType.Text, Text = "hello", SourceApp = "Editor", CreatedAt = today, IsPinned = true };
        var unpinned = new ClipItem { Type = ClipItemType.Text, Text = "hello", SourceApp = "BROWSER", CreatedAt = today };
        var hidden = new ClipItem { Type = ClipItemType.Text, Text = "hello", SourceApp = "Hidden.exe", CreatedAt = today, IsPinned = true };
        var text = new ClipItem { Type = ClipItemType.Text, Text = "hello", SourceApp = "Browser", CreatedAt = today, IsPinned = true };
        var image = new ClipItem
        {
            Type = ClipItemType.Image, ImagePath = store.NewImagePath(), OcrText = "chosen fragment",
            FullImageOcrText = "full image", SourceApp = "Browser", CreatedAt = today, IsPinned = true
        };
        var platform = new DeferredSearchPlatform();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await File.WriteAllBytesAsync(image.ImagePath, [1], timeout.Token);
            await store.SaveAsync([older, otherApp, unpinned, hidden, text, image]);
            var settings = new AppSettings { HideExcludedAppHistory = true, ExcludedApps = "Hidden" };
            await using var model = await LoadModelAsync(
                store: store,
                settings: settings,
                platform: platform,
                cancellationToken: timeout.Token);
            Assert.Equal(new[] { "BROWSER", "EDITOR" }, model.GetSearchSources().Select(source => source.ToUpperInvariant()));

            model.SearchType = ClipItemType.Text;
            await PublishAsync();
            model.SearchSource = "browser";
            await PublishAsync();
            model.SearchPinnedOnly = true;
            await PublishAsync();
            model.SearchTodayOnly = true;
            await PublishAsync();
            model.SearchText = "руддщ";
            await PublishAsync();
            Assert.Equal(text.Id, Assert.Single(model.FilteredItems).Id);

            model.SearchType = ClipItemType.Image;
            await PublishAsync();
            Assert.Empty(model.FilteredItems);
            model.SearchText = "fragment";
            await PublishAsync();
            Assert.Equal(image.Id, Assert.Single(model.FilteredItems).Id);
            model.SearchText = "full image";
            await PublishAsync();
            Assert.Equal(image.Id, Assert.Single(model.FilteredItems).Id);

            var loadedImage = Assert.Single(model.FilteredItems);
            loadedImage.FullImageOcrText = "updated index";
            await PublishAsync();
            Assert.Empty(model.FilteredItems);
            model.SearchText = "updated index";
            await PublishAsync();
            Assert.Equal(image.Id, Assert.Single(model.FilteredItems).Id);

            // Release the next posted search completion and check that the model finished publishing the query
            async Task PublishAsync()
            {
                var result = await platform.Posts.Reader.ReadAsync(timeout.Token);
                result();
                Assert.False(model.IsSearching);
            }
        }
        finally
        {
            await store.SaveAsync(original);
            HistoryStore.DeleteImage(image);
        }
    }

    /// <summary>
    /// Checks that a million-character query produces one layout-folded alternative of the same length and keeps the original string
    /// </summary>
    [Fact]
    public void SearchVariantsFoldLongPastedText()
    {
        var query = new string('f', 1_000_000);

        var variants = LayoutText.SearchVariants(query);

        Assert.Equal(2, variants.Count);
        Assert.Same(query, variants[0]);
        Assert.Equal(query.Length, variants[1].Length);
        Assert.DoesNotContain(variants[1], character => character != 'а');
    }

    /// <summary>
    /// Creates a view model and waits for history to load before beginning search
    /// </summary>
    /// <param name="store">Store containing the isolated test history</param>
    /// <param name="settings">Settings that control search and history</param>
    /// <param name="platform">Fake that can delay completion and inject snapshot faults</param>
    /// <param name="cancellationToken">Token bounding the startup wait</param>
    /// <param name="clock">Optional monotonic time source for the aggregate regex budget.</param>
    /// <returns>The initialized model after its history has loaded</returns>
    private static async Task<MainViewModel> LoadModelAsync(HistoryStore store, AppSettings settings,
        DeferredSearchPlatform platform, CancellationToken cancellationToken, TimeProvider? clock = null)
    {
        var model = new MainViewModel(
            store: store,
            settings: settings,
            queue: new ClipQueueService(),
            linkPreview: platform,
            ocr: platform,
            sound: platform,
            tray: platform,
            dispatcher: platform,
            l10n: new LocalizationService()) { RegexClock = clock ?? TimeProvider.System };
        await model.HistoryLoaded.WaitAsync(cancellationToken);
        return model;
    }

    /// <summary>Simulates bounded individual matches without depending on CPU load or regex engine optimizations.</summary>
    private sealed class MatchClock : TimeProvider
    {
        private int _steps;
        public int Steps => Volatile.Read(ref _steps);
        public override long TimestampFrequency => 1_000;

        /// <summary>Charges each nonempty field five milliseconds of the query budget.</summary>
        /// <returns>The advanced timestamp in milliseconds</returns>
        public override long GetTimestamp() => 5L * Interlocked.Increment(ref _steps);
    }

    private sealed class DeferredSearchPlatform : IOcrService, ISoundService, ITrayFeedbackService, IUiDispatcher, ILinkPreviewService
    {
        private int _failSnapshot;

        public Channel<Action> Posts { get; } = Channel.CreateUnbounded<Action>();
        public Func<Action, Task>? DispatchSnapshot { get; set; }

        /// <summary>
        /// Arms a single dispatcher invocation failure to simulate an unsuccessful search snapshot
        /// </summary>
        public void FailNextSnapshot() => Interlocked.Exchange(ref _failSnapshot, 1);

        /// <summary>
        /// Rejects recognition so OCR search is tested against fields already stored on clips
        /// </summary>
        /// <param name="path">Path supplied by an unexpected call</param>
        /// <param name="token">Cancellation token supplied by an unexpected call</param>
        public Task<OcrResult> RecognizeAsync(string path, CancellationToken token = default) =>
            throw new InvalidOperationException("Search uses stored OCR text.");
        /// <summary>
        /// Rejects OCR readiness checks outside the search path
        /// </summary>
        /// <param name="token">Cancellation token supplied by an unexpected call</param>
        public Task<IReadOnlyList<OcrEngineStatus>> ProbeAsync(CancellationToken token = default) =>
            throw new InvalidOperationException("Search does not probe OCR engines.");
        /// <summary>
        /// Rejects preview requests so the search fixture remains offline
        /// </summary>
        /// <param name="url">URL supplied by an unexpected call</param>
        /// <param name="token">Cancellation token supplied by an unexpected call</param>
        public Task<LinkPreview?> FetchAsync(string url, CancellationToken token = default) =>
            throw new InvalidOperationException("Search does not fetch link previews.");
        /// <summary>
        /// Ignores copy sound requests while exercising search
        /// </summary>
        /// <param name="kind">Requested feedback sound</param>
        public void PlayCopySound(CopySoundKind kind) { }
        /// <summary>
        /// Ignores tray visibility while exercising search
        /// </summary>
        /// <param name="visible">Requested icon visibility</param>
        public void SetVisible(bool visible) { }
        /// <summary>
        /// Accepts copy animation requests without a tray instance
        /// </summary>
        public void AnimateCopy() { }
        /// <summary>
        /// Treats the test caller as the UI thread
        /// </summary>
        /// <returns>True for every test caller</returns>
        public bool CheckAccess() => true;
        /// <summary>
        /// Holds callbacks in a channel so the test controls their completion order
        /// </summary>
        /// <param name="action">Work posted by the view model</param>
        public void Post(Action action) => Posts.Writer.TryWrite(action);

        /// <summary>Lets a test hold search snapshot turns without delaying other UI work.</summary>
        /// <param name="action">Snapshot action routed through the optional test-controlled dispatcher</param>
        public Task InvokeBackgroundAsync(Action action) => DispatchSnapshot?.Invoke(action) ?? InvokeAsync(action);

        /// <summary>
        /// Executes dispatch work inline unless the one-shot snapshot fault has been armed
        /// </summary>
        /// <param name="action">Action to run on the simulated UI thread</param>
        public Task InvokeAsync(Action action)
        {
            if (Interlocked.Exchange(ref _failSnapshot, 0) != 0)
            {
                return Task.FromException(new InvalidOperationException("Synthetic snapshot failure"));
            }
            action();
            return Task.CompletedTask;
        }
    }
}
