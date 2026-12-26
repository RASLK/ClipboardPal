using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Core.ViewModels;

namespace ClipboardPal.Tests;

[Collection("History profile")]
public sealed partial class QueueOrderTests
{
    /// <summary>Restores mixed queue formats, moves cards, and verifies the resulting profile after reopening.</summary>
    [Fact]
    public async Task QueueOrderRoundTripsLegacyTiesAndUnknownFields()
    {
        using var profile = new QueueProfile();
        var staged = DateTime.Today.AddDays(-1).AddHours(12);
        var tiedFirst = TextClip("first tie", staged, staged);
        var tiedSecond = TextClip("second tie", staged.AddHours(1), staged);
        var missingTimestamp = TextClip("legacy without timestamp", staged.AddHours(-2));
        var explicitFirst = TextClip("earlier position tie", staged, staged.AddHours(-1), position: 9);
        var explicitSecond = TextClip("later position tie", staged, staged, position: 9);
        var stagedLater = TextClip("stage later", staged, queued: false);
        var trashed = TextClip("trashed", staged, staged, position: 1);
        trashed.IsInTrash = true;
        trashed.TrashedAt = DateTime.Now;
        var savedItems = new[] { tiedFirst, explicitSecond, tiedSecond, missingTimestamp, explicitFirst, stagedLater, trashed };
        var encoded = Assert.IsType<JsonArray>(JsonSerializer.SerializeToNode(savedItems.ToList(), AppJson.HistoryType));
        Assert.IsType<JsonObject>(encoded[2])["futureItem"] = new JsonArray(4, 9);
        var history = new JsonObject { ["schemaVersion"] = 2, ["futureEnvelope"] = "retained", ["items"] = encoded };
        await File.WriteAllTextAsync(AppDataPaths.HistoryFile, history.ToJsonString());

        await using (var model = await LoadModelAsync())
        {
            var secondTie = Assert.Single(model.Items, item => item.Id == tiedSecond.Id);
            Assert.False(model.CanMoveQueueToFront(secondTie));
            Assert.False(model.MoveQueueToFront(secondTie));

            model.Space = PanelSpace.Queue;
            Assert.Equal(new[] { explicitFirst.Id, explicitSecond.Id, missingTimestamp.Id, tiedFirst.Id, tiedSecond.Id },
                model.FilteredItems.Select(item => item.Id));
            Assert.False(model.CanMoveQueueUp(Assert.Single(model.FilteredItems, item => item.Id == explicitFirst.Id)));
            Assert.False(model.CanMoveQueueDown(secondTie));
            Assert.False(model.MoveQueueDown(secondTie));
            Assert.False(model.MoveQueueUp(null));

            Assert.True(model.MoveQueueToFront(secondTie));
            Assert.True(model.MoveQueueDown(secondTie));
            Assert.Same(secondTie, model.SelectedOrFirst());
            Assert.True(model.MoveQueueUp(secondTie));
            Assert.Same(secondTie, model.SelectedOrFirst());
            Assert.Equal(staged, secondTie.QueuedAt);
            Assert.Equal(tiedSecond.CreatedAt, secondTie.CreatedAt);

            var removed = Assert.Single(model.FilteredItems, item => item.Id == missingTimestamp.Id);
            model.ConsumeFromQueue(removed);
            Assert.False(removed.IsQueued);
            Assert.Null(removed.QueuePosition);
            Assert.Null(removed.QueuedAt);
            Assert.Contains(removed, model.Items);
            Assert.False(model.MoveQueueToFront(removed));
            model.ToggleQueueCommand.Execute(Assert.Single(model.Items, item => item.Id == stagedLater.Id));
            await model.SaveNowAsync();
        }

        using (var json = JsonDocument.Parse(await File.ReadAllTextAsync(AppDataPaths.HistoryFile)))
        {
            var document = json.RootElement;
            Assert.Equal(2, document.GetProperty("schemaVersion").GetInt32());
            Assert.Equal("retained", document.GetProperty("futureEnvelope").GetString());
            var savedTie = Assert.Single(document.GetProperty("items").EnumerateArray(),
                item => item.GetProperty("Id").GetGuid() == tiedSecond.Id);
            Assert.Equal(4, savedTie.GetProperty("futureItem")[0].GetInt32());
        }

        await using var reloaded = await LoadModelAsync();
        reloaded.Space = PanelSpace.Queue;
        Assert.Equal(new[] { tiedSecond.Id, explicitFirst.Id, explicitSecond.Id, tiedFirst.Id, stagedLater.Id },
            reloaded.FilteredItems.Select(item => item.Id));
        Assert.Equal(staged, reloaded.FilteredItems[0].QueuedAt);
        Assert.Equal(savedItems.Length - 1, reloaded.Items.Count);
        Assert.False(Assert.Single(reloaded.TrashItems).IsQueued);
    }

    /// <summary>Changes visible positions while preserving filtered cards, excluded apps, and cards beyond the display limit.</summary>
    [Fact]
    public async Task QueueOrderPreservesHiddenSlotsAndTheSelectedCard()
    {
        using var profile = new QueueProfile();
        var now = DateTime.Now;
        var excluded = TextClip("match excluded", now, position: 0);
        excluded.SourceApp = "Hidden.exe";
        var first = TextClip("match first", now, position: 5);
        var filtered = TextClip("between visible cards", now, position: 10);
        var middle = TextClip("match middle", now, position: 15);
        var selected = TextClip("match selected", now, position: 20);
        var beyondLimit = TextClip("match not on page", now, position: 25);
        var store = new HistoryStore();
        await store.LoadAsync();
        await store.SaveAsync([excluded, first, filtered, middle, selected, beyondLimit]);

        var settings = new AppSettings { PopupItemLimit = 3, HideExcludedAppHistory = true, ExcludedApps = "Hidden" };
        var platform = new QueuePlatform();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var model = await LoadModelAsync(settings, platform);
        model.Space = PanelSpace.Queue;
        model.SearchText = "match";
        Assert.False(model.CanMoveQueueUp(model.FilteredItems[1]));
        await PublishQueueSearchAsync(model, platform, timeout.Token);
        Assert.Equal(new[] { first.Id, middle.Id, selected.Id }, model.FilteredItems.Select(item => item.Id));
        var moved = model.FilteredItems[2];
        var omitted = Assert.Single(model.Items, item => item.Id == beyondLimit.Id);
        Assert.False(model.CanMoveQueueDown(moved));
        Assert.False(model.MoveQueueDown(moved));
        Assert.False(model.MoveQueueUp(omitted));

        Assert.True(model.MoveQueueToFront(moved));
        await PublishQueueSearchAsync(model, platform, timeout.Token);
        Assert.Equal(new[] { selected.Id, first.Id, middle.Id }, model.FilteredItems.Select(item => item.Id));
        Assert.Same(moved, model.SelectedOrFirst());
        Assert.False(model.MoveQueueToFront(moved));
        Assert.True(model.MoveQueueDown(moved));
        await PublishQueueSearchAsync(model, platform, timeout.Token);
        Assert.Same(moved, model.SelectedOrFirst());

        model.SearchText = string.Empty;
        settings.PopupItemLimit = 20;
        settings.HideExcludedAppHistory = false;
        Assert.Equal(new[] { excluded.Id, first.Id, filtered.Id, selected.Id, middle.Id, beyondLimit.Id },
            model.FilteredItems.Select(item => item.Id));
    }

    /// <summary>Keeps the saved slot of an unavailable image so it can return to the queue when its file returns.</summary>
    [Fact]
    public async Task QueueOrderKeepsTheGapForAnUnavailableImage()
    {
        using var profile = new QueueProfile();
        var store = new HistoryStore();
        await store.LoadAsync();
        var now = DateTime.Now;
        var first = TextClip("first", now, position: 10);
        var image = QueuedImage(store, now, position: 20);
        Assert.NotNull(image.ImagePath);
        var last = TextClip("last", now, position: 30);
        try
        {
            await File.WriteAllBytesAsync(image.ImagePath, [1, 2, 3]);
            await store.SaveAsync([first, image, last]);
            File.Delete(image.ImagePath);

            await using (var model = await LoadModelAsync())
            {
                model.Space = PanelSpace.Queue;
                Assert.Equal(new[] { first.Id, last.Id }, model.FilteredItems.Select(item => item.Id));
                Assert.True(model.MoveQueueUp(model.FilteredItems[1]));
                await model.SaveNowAsync();
            }

            await File.WriteAllBytesAsync(image.ImagePath, [1, 2, 3]);
            await using var reloaded = await LoadModelAsync();
            reloaded.Space = PanelSpace.Queue;
            Assert.Equal(new[] { last.Id, image.Id, first.Id }, reloaded.FilteredItems.Select(item => item.Id));
        }
        finally
        {
            HistoryStore.DeleteImage(image);
        }
    }

    /// <summary>Appends after an unavailable tail item even when its rank is missing or saturated.</summary>
    [Theory]
    [InlineData(20L)]
    [InlineData(null)]
    [InlineData(long.MaxValue)]
    public async Task QueueOrderAppendsAfterAnUnavailableTail(long? tailPosition)
    {
        using var profile = new QueueProfile();
        var store = new HistoryStore();
        await store.LoadAsync();
        var now = DateTime.Now;
        var first = TextClip("first", now, now, position: 10);
        var missingTail = QueuedImage(store, now, tailPosition);
        var append = TextClip("append", now, queued: false);
        try
        {
            await store.SaveAsync([first, missingTail, append]);
            await using (var model = await LoadModelAsync())
            {
                model.Space = PanelSpace.Queue;
                Assert.Equal(first.Id, Assert.Single(model.FilteredItems).Id);
                model.ToggleQueueCommand.Execute(Assert.Single(model.Items, item => item.Id == append.Id));
                Assert.Equal(new[] { first.Id, append.Id }, model.FilteredItems.Select(item => item.Id));
            }

            await File.WriteAllBytesAsync(missingTail.ImagePath!, [1, 2, 3]);
            await using var reloaded = await LoadModelAsync();
            reloaded.Space = PanelSpace.Queue;
            Assert.Equal(new[] { first.Id, missingTail.Id, append.Id }, reloaded.FilteredItems.Select(item => item.Id));
        }
        finally
        {
            HistoryStore.DeleteImage(missingTail);
        }
    }

    /// <summary>Clears staging from a missing image and keeps the history record available when the image returns.</summary>
    [Fact]
    public async Task QueueOrderClearIncludesUnavailableImageWithoutDeletingIt()
    {
        using var profile = new QueueProfile();
        var store = new HistoryStore();
        await store.LoadAsync();
        var missing = QueuedImage(store, DateTime.Now, position: 20);
        try
        {
            await store.SaveAsync([missing]);
            await using (var model = await LoadModelAsync())
            {
                model.Space = PanelSpace.Queue;
                Assert.Empty(model.FilteredItems);
                Assert.Empty(model.Items);
                model.ClearUnpinnedCommand.Execute(null);
            }

            await File.WriteAllBytesAsync(missing.ImagePath!, [1, 2, 3]);
            await using var reloaded = await LoadModelAsync();
            reloaded.Space = PanelSpace.Queue;
            Assert.Empty(reloaded.FilteredItems);
            var historyItem = Assert.Single(reloaded.Items);
            Assert.Equal(missing.Id, historyItem.Id);
            Assert.False(historyItem.IsQueued);
            Assert.Null(historyItem.QueuePosition);
            Assert.Null(historyItem.QueuedAt);
        }
        finally
        {
            HistoryStore.DeleteImage(missing);
        }
    }

    /// <summary>Appends to a queue with a saturated rank, and removes all queue metadata when clearing it.</summary>
    [Fact]
    public void QueueOrderAppendsAfterTheMaximumRankAndClearsMarkers()
    {
        var queue = new ClipQueueService();
        var earlier = TextClip("earlier", DateTime.Now, position: long.MaxValue);
        var appended = TextClip("append", DateTime.Now, queued: false);
        queue.Restore([earlier]);

        queue.Toggle(appended);
        Assert.Equal(new[] { earlier.Id, appended.Id }, queue.Items.Select(item => item.Id));
        Assert.Equal<long?>(0, earlier.QueuePosition);
        Assert.Equal<long?>(1, appended.QueuePosition);

        queue.Clear();
        Assert.Empty(queue.Items);
        Assert.All(new[] { earlier, appended }, item =>
        {
            Assert.False(item.IsQueued);
            Assert.Null(item.QueuePosition);
            Assert.Null(item.QueuedAt);
        });
    }

    /// <summary>Creates synthetic text for a queued or unqueued history record.</summary>
    private static ClipItem TextClip(string text, DateTime created, DateTime? staged = null, long? position = null,
        bool queued = true) => new()
    {
        Type = ClipItemType.Text, Text = text, CreatedAt = created, IsQueued = queued, QueuedAt = staged, QueuePosition = position
    };

    /// <summary>Creates a queued image record with a profile path that the test can leave unavailable.</summary>
    private static ClipItem QueuedImage(HistoryStore store, DateTime staged, long? position) => new()
    {
        Type = ClipItemType.Image, ImagePath = store.NewImagePath(), OcrText = "indexed fixture", IsQueued = true,
        QueuedAt = staged, QueuePosition = position
    };

    /// <summary>Creates a fresh panel model and waits for the isolated profile to load.</summary>
    private static async Task<MainViewModel> LoadModelAsync(AppSettings? settings = null, QueuePlatform? platform = null)
    {
        platform ??= new QueuePlatform();
        var model = new MainViewModel(new HistoryStore(), settings ?? new AppSettings(), new ClipQueueService(),
            platform, platform, platform, platform, platform, new LocalizationService());
        var historyLoaded = typeof(MainViewModel).GetProperty("HistoryLoaded", BindingFlags.Instance | BindingFlags.NonPublic);
        await Assert.IsAssignableFrom<Task>(historyLoaded?.GetValue(model)).WaitAsync(TimeSpan.FromSeconds(5));
        return model;
    }

    /// <summary>Releases dispatcher callbacks until the current queue projection is published.</summary>
    private static async Task PublishQueueSearchAsync(MainViewModel model, QueuePlatform platform, CancellationToken token)
    {
        while (model.IsSearching)
        {
            (await platform.Posts.Reader.ReadAsync(token))();
        }
    }

    private sealed class QueueProfile : IDisposable
    {
        private readonly string _recovery = Path.Combine(AppDataPaths.BackupsDirectory, "history-last-good.json");
        private readonly byte[]? _originalPrimary;
        private readonly byte[]? _originalRecovery;

        /// <summary>Reserves the shared test profile and captures its prior synthetic history.</summary>
        public QueueProfile()
        {
            Assert.Equal(Environment.GetEnvironmentVariable("CLIPBOARDPAL_DATA_DIR"), AppDataPaths.Root);
            AppDataPaths.EnsureCreated();
            _originalPrimary = ReadTestFile(AppDataPaths.HistoryFile);
            _originalRecovery = ReadTestFile(_recovery);
            File.Delete(AppDataPaths.HistoryFile);
            File.Delete(_recovery);
        }

        /// <summary>Restores both profile files after all model instances have finished.</summary>
        public void Dispose()
        {
            RestoreTestFile(AppDataPaths.HistoryFile, _originalPrimary);
            RestoreTestFile(_recovery, _originalRecovery);
        }

        /// <summary>Reads an existing fixture file or returns null for an absent file.</summary>
        private static byte[]? ReadTestFile(string path) => File.Exists(path) ? File.ReadAllBytes(path) : null;

        /// <summary>Restores the prior fixture file contents or removes a file created by the scenario.</summary>
        private static void RestoreTestFile(string path, byte[]? original)
        {
            if (original is null)
            {
                File.Delete(path);
            }
            else
            {
                File.WriteAllBytes(path, original);
            }
        }
    }

    private sealed class QueuePlatform : IOcrService, ISoundService, ITrayFeedbackService, IUiDispatcher, ILinkPreviewService
    {
        public Channel<Action> Posts { get; } = Channel.CreateUnbounded<Action>();

        /// <summary>Rejects OCR requests because synthetic queued images already contain recognized text.</summary>
        public Task<OcrResult> RecognizeAsync(string path, CancellationToken token = default) =>
            throw new InvalidOperationException("Queue ordering does not start recognition.");

        /// <summary>Rejects readiness probes so the queue fixture cannot start external services.</summary>
        public Task<IReadOnlyList<OcrEngineStatus>> ProbeAsync(CancellationToken token = default) =>
            throw new InvalidOperationException("Queue ordering does not probe recognition.");

        /// <summary>Rejects link preview requests to keep the queue fixture offline.</summary>
        public Task<LinkPreview?> FetchAsync(string url, CancellationToken token = default) =>
            throw new InvalidOperationException("Queue ordering does not fetch link previews.");

        /// <summary>Accepts sound feedback without accessing an audio device.</summary>
        public void PlayCopySound(CopySoundKind kind) { }

        /// <summary>Accepts tray settings without creating a native icon.</summary>
        public void SetVisible(bool visible) { }

        /// <summary>Accepts animation requests without creating a native icon.</summary>
        public void AnimateCopy() { }

        /// <summary>Allows the fixture to read model state without a desktop dispatcher.</summary>
        public bool CheckAccess() => true;

        /// <summary>Holds result callbacks until the test releases them.</summary>
        public void Post(Action action) => Posts.Writer.TryWrite(action);

        /// <summary>Executes a snapshot callback without a desktop dispatcher.</summary>
        public Task InvokeAsync(Action action)
        {
            action();
            return Task.CompletedTask;
        }
    }
}
