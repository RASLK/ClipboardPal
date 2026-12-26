using System.Reflection;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Core.ViewModels;

namespace ClipboardPal.Tests;

[Collection("History profile")]
public sealed class HistoryEvictionTests
{
    /// <summary>
    /// Delays a save continuation until after clear and checks that flushing cannot repopulate cleared history
    /// </summary>
    [Fact]
    public async Task DelayedSaveContinuationCannotRestoreHistoryAfterClear()
    {
        var store = new HistoryStore();
        var original = await store.LoadAsync();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await store.SaveAsync([TextClip("to be cleared", DateTime.Now)]);
            var dispatcher = new PlatformStandIn();
            await using var model = await LoadModelAsync(store, new AppSettings(), dispatcher: dispatcher);
            Assert.Single(model.Items);
            dispatcher.AfterNextSnapshot = release.Task;
            var earlier = model.SaveNowAsync();
            Assert.False(earlier.IsCompleted);
            await model.ClearAllHistoryAsync();
            release.TrySetResult();
            await earlier.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Empty(await store.LoadAsync());
        }
        finally
        {
            release.TrySetResult();
            await store.SaveAsync(original);
        }
    }

    /// <summary>
    /// Closes the model while startup is still reading history and checks the existing disk snapshot survives
    /// </summary>
    [Fact]
    public async Task ClosingDuringStartupCannotOverwriteExistingHistoryWithAnEmptySnapshot()
    {
        var store = new HistoryStore();
        var original = await store.LoadAsync();
        var saved = TextClip("saved before launch", DateTime.Now);
        try
        {
            await store.SaveAsync([saved]);
            var standIn = new PlatformStandIn();
            var model = new MainViewModel(store, new AppSettings(), new ClipQueueService(),
                standIn, standIn, standIn, standIn, standIn, new LocalizationService());
            await model.DisposeAsync();
            Assert.Equal(saved.Id, Assert.Single(await store.LoadAsync()).Id);
        }
        finally
        {
            await store.SaveAsync(original);
        }
    }

    /// <summary>
    /// Triggers a regex timeout and checks the results stay empty until the user enters a different query
    /// </summary>
    [Fact]
    public async Task TimedOutRegexStopsSearchingUntilTheQueryChanges()
    {
        var store = new HistoryStore();
        var original = await store.LoadAsync();
        try
        {
            await store.SaveAsync([TextClip(new string('a', 1000) + "!", DateTime.Now)]);
            await using var model = await LoadModelAsync(store, new AppSettings { SearchUseRegex = true });
            model.SearchText = "^(a+)+$";
            await model.AwaitSearchAsync().WaitAsync(TimeSpan.FromSeconds(2));
            Assert.True(model.SearchHasError);
            Assert.Empty(model.FilteredItems);
            model.SearchText = "a+!";
            await model.AwaitSearchAsync().WaitAsync(TimeSpan.FromSeconds(2));
            Assert.False(model.SearchHasError);
            Assert.Single(model.FilteredItems);
        }
        finally
        {
            await store.SaveAsync(original);
        }
    }

    /// <summary>
    /// Adds a clip at capacity and checks that the oldest eligible clip is evicted across a reload
    /// </summary>
    /// <param name="moveRecentToTop">Whether recent items are promoted to the top of history</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CaptureAtCapacityKeepsTheNewClipAndEvictsTheOldestUnpinned(bool moveRecentToTop)
    {
        var store = new HistoryStore();
        var originalHistory = await store.LoadAsync();
        var settings = new AppSettings
        {
            ClipboardMonitoringEnabled = true,
            MaxHistoryItems = 50,
            MoveRecentToTop = moveRecentToTop,
            SkipTrash = true
        };
        var started = DateTime.Now.AddMinutes(-2);
        var pinned = TextClip("pinned", started);
        pinned.IsPinned = true;
        var recent = TextClip("used again", started.AddSeconds(1));
        var oldest = TextClip("oldest unpinned", started.AddSeconds(2));
        var newClip = TextClip("new clip", DateTime.Now.AddSeconds(1));

        try
        {
            await store.SaveAsync([]);
            await using (var model = await LoadModelAsync(store, settings))
            {
                model.AddCaptured(pinned);
                model.AddCaptured(recent);
                model.AddCaptured(oldest);
                for (int i = 3; i < 50; i++)
                {
                    model.AddCaptured(TextClip($"filler {i}", started.AddSeconds(i)));
                }

                model.MarkUsed(recent);
                model.AddCaptured(newClip);

                Assert.Equal(50, model.Items.Count);
                Assert.Contains(pinned, model.Items);
                Assert.Contains(recent, model.Items);
                Assert.DoesNotContain(oldest, model.Items);
                Assert.Equal(newClip, moveRecentToTop ? model.Items[1] : model.Items[^1]);
                Assert.Empty(model.TrashItems);
            }

            await using var reloaded = await LoadModelAsync(new HistoryStore(), settings);
            Assert.Equal(50, reloaded.Items.Count);
            Assert.Contains(reloaded.Items, clip => clip.Id == pinned.Id && clip.IsPinned);
            Assert.Contains(reloaded.Items, clip => clip.Id == recent.Id);
            Assert.Contains(reloaded.Items, clip => clip.Id == newClip.Id && clip.Text == newClip.Text);
            Assert.DoesNotContain(reloaded.Items, clip => clip.Id == oldest.Id);
            Assert.Empty(reloaded.TrashItems);
        }
        finally
        {
            await store.SaveAsync(originalHistory);
        }
    }

    /// <summary>
    /// Gives queued clips identical timestamps and checks that eviction moves the tail to trash and removes it from the queue
    /// </summary>
    [Fact]
    public async Task AtEqualDatesTheTailClipMovesToTrashAndLeavesTheQueue()
    {
        var store = new HistoryStore();
        var originalHistory = await store.LoadAsync();
        var settings = new AppSettings
        {
            ClipboardMonitoringEnabled = true,
            MaxHistoryItems = 2,
            MoveRecentToTop = true,
            SkipTrash = false
        };
        var tiedDate = DateTime.Now.AddMinutes(-1);
        var tail = TextClip("tail", tiedDate);
        var other = TextClip("other", tiedDate);
        var newClip = TextClip("new clip", DateTime.Now);
        var queue = new ClipQueueService();

        try
        {
            await store.SaveAsync([]);
            await using (var model = await LoadModelAsync(store, settings, queue))
            {
                model.AddCaptured(tail);
                model.AddCaptured(other);
                model.ToggleQueueCommand.Execute(tail);
                model.ToggleQueueCommand.Execute(other);
                model.AddCaptured(newClip);

                Assert.Equal(new[] { newClip, other }, model.Items);
                Assert.Same(tail, Assert.Single(model.TrashItems));
                Assert.Same(other, Assert.Single(queue.Items));
            }

            var reloadedQueue = new ClipQueueService();
            await using var reloaded = await LoadModelAsync(new HistoryStore(), settings, reloadedQueue);
            Assert.Equal(tail.Id, Assert.Single(reloaded.TrashItems).Id);
            Assert.Equal(other.Id, Assert.Single(reloadedQueue.Items).Id);
        }
        finally
        {
            await store.SaveAsync(originalHistory);
        }
    }

    /// <summary>
    /// Creates a text clip with a fixed timestamp for predictable eviction ordering
    /// </summary>
    /// <param name="text">Synthetic clipboard text</param>
    /// <param name="createdAt">Time used by the eviction policy</param>
    private static ClipItem TextClip(string text, DateTime createdAt) => new()
    {
        Type = ClipItemType.Text,
        Text = text,
        CreatedAt = createdAt,
        Hash = HistoryStore.Sha256Text(text)
    };

    /// <summary>
    /// Creates a model and waits for startup history loading before returning to the test
    /// </summary>
    /// <param name="store">History store for the isolated profile</param>
    /// <param name="settings">Settings controlling history and ordering</param>
    /// <param name="queue">Queue whose items should be restored</param>
    /// <param name="dispatcher">Dispatcher able to hold a save continuation</param>
    private static async Task<MainViewModel> LoadModelAsync(
        HistoryStore store, AppSettings settings, ClipQueueService? queue = null, PlatformStandIn? dispatcher = null)
    {
        var standIn = new PlatformStandIn();
        var model = new MainViewModel(store, settings, queue ?? new ClipQueueService(),
            standIn, standIn, standIn, standIn, dispatcher ?? standIn, new LocalizationService());
        var historyLoaded = typeof(MainViewModel).GetProperty("HistoryLoaded", BindingFlags.Instance | BindingFlags.NonPublic);
        await Assert.IsAssignableFrom<Task>(historyLoaded?.GetValue(model)).WaitAsync(TimeSpan.FromSeconds(5));
        return model;
    }

    private sealed class PlatformStandIn : IOcrService, ISoundService, ITrayFeedbackService, IUiDispatcher, ILinkPreviewService
    {
        /// <summary>
        /// Rejects any OCR call so history-only tests cannot invoke a real engine
        /// </summary>
        /// <param name="path">Path supplied by an unexpected request</param>
        /// <param name="token">Cancellation token supplied by an unexpected request</param>
        public Task<OcrResult> RecognizeAsync(string path, CancellationToken token = default) =>
            throw new InvalidOperationException("Text clips do not need OCR.");
        /// <summary>
        /// Rejects readiness probes that are outside these history tests
        /// </summary>
        /// <param name="token">Cancellation token supplied by an unexpected probe</param>
        public Task<IReadOnlyList<OcrEngineStatus>> ProbeAsync(CancellationToken token = default) =>
            throw new InvalidOperationException("The test does not probe OCR engines.");
        /// <summary>
        /// Rejects any link preview request so history-only tests remain offline
        /// </summary>
        /// <param name="url">URL supplied by an unexpected request</param>
        /// <param name="token">Cancellation token supplied by an unexpected request</param>
        public Task<LinkPreview?> FetchAsync(string url, CancellationToken token = default) =>
            throw new InvalidOperationException("The test does not fetch link previews.");
        /// <summary>
        /// Absorbs copy sound requests without an audio device
        /// </summary>
        /// <param name="kind">Sound requested by the model</param>
        public void PlayCopySound(CopySoundKind kind) { }
        /// <summary>
        /// Accepts tray visibility updates without creating a native icon
        /// </summary>
        /// <param name="visible">Visibility requested by the model</param>
        public void SetVisible(bool visible) { }
        /// <summary>
        /// Absorbs copy animations without a tray icon
        /// </summary>
        public void AnimateCopy() { }
        public Task? AfterNextSnapshot { get; set; }
        /// <summary>
        /// Treats the caller as the UI thread except when the next snapshot continuation is held
        /// </summary>
        public bool CheckAccess() => AfterNextSnapshot is null;
        /// <summary>
        /// Runs a posted callback immediately
        /// </summary>
        /// <param name="action">Callback posted by the model</param>
        public void Post(Action action) => action();

        /// <summary>
        /// Executes dispatch work and consumes a one-time continuation hold after the snapshot is taken
        /// </summary>
        /// <param name="action">Work delegated to the fixture dispatcher</param>
        public Task InvokeAsync(Action action)
        {
            action();
            var continuation = AfterNextSnapshot;
            AfterNextSnapshot = null;
            return continuation ?? Task.CompletedTask;
        }
    }
}
