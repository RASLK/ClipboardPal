using System.Text;
using System.Text.Json;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Core.ViewModels;

namespace ClipboardPal.Tests;

[Collection("History profile")]
public sealed partial class HistorySafetyTests
{
    /// <summary>
    /// Attempts a save after a rejected load and checks that both the raw history and prior image bytes survive
    /// </summary>
    /// <param name="raw">Malformed or unsupported history fixture</param>
    [Theory]
    [InlineData("{")]
    [InlineData("{\"schemaVersion\":999,\"items\":[]}")]
    [InlineData("{\"schemaVersion\":1,\"items\":null}")]
    [InlineData("[null]")]
    [InlineData("[{\"Type\":999}]")]
    public async Task UntrustedHistoryCannotBeReplacedOrSweepPreviousImages(string raw)
    {
        using var profile = new HistoryFixture();
        var image = await profile.WriteOldImageAsync();
        await File.WriteAllTextAsync(AppDataPaths.HistoryFile, raw);
        var store = new HistoryStore();

        await IgnoreLoadFailureAsync(store);
        await Record.ExceptionAsync(() => store.SaveAsync([new ClipItem { Text = "new capture" }]));

        Assert.Equal(raw, await File.ReadAllTextAsync(AppDataPaths.HistoryFile));
        Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(image));
    }

    /// <summary>
    /// Checks that a startup read failure blocks later writes even after the history path becomes writable
    /// </summary>
    [Fact]
    public async Task FailedStartupDoesNotPermitSavingIfTheFileLaterBecomesWritable()
    {
        using var profile = new HistoryFixture();
        var image = await profile.WriteOldImageAsync();
        const string raw = "[{\"Text\":\"only saved copy\"}]";
        Directory.CreateDirectory(AppDataPaths.HistoryFile);
        var store = new HistoryStore();
        await IgnoreLoadFailureAsync(store);
        Directory.Delete(AppDataPaths.HistoryFile);
        await File.WriteAllTextAsync(AppDataPaths.HistoryFile, raw);

        await Record.ExceptionAsync(() => store.SaveAsync([new ClipItem { Text = "new capture" }]));

        Assert.Equal(raw, await File.ReadAllTextAsync(AppDataPaths.HistoryFile));
        Assert.True(File.Exists(image));
    }

    /// <summary>
    /// Checks that invalidly encoded bytes are recognized as unreadable and preserved during a competing save
    /// </summary>
    [Fact]
    public async Task InvalidEncodingCannotSilentlyReplacePartOfTheOriginalText()
    {
        using var profile = new HistoryFixture();
        byte[] raw = [.. Encoding.UTF8.GetBytes("[{\"Text\":\""), 0xff, .. Encoding.UTF8.GetBytes("\"}]")];
        await File.WriteAllBytesAsync(AppDataPaths.HistoryFile, raw);
        var store = new HistoryStore();

        await IgnoreLoadFailureAsync(store);
        await Record.ExceptionAsync(() => store.SaveAsync([]));

        Assert.Equal(raw, await File.ReadAllBytesAsync(AppDataPaths.HistoryFile));
    }

    /// <summary>
    /// Changes clip text and verifies that unrecognized envelope and item fields round-trip with it
    /// </summary>
    [Fact]
    public async Task ValidEnvelopeAndItemFieldsSurviveAHistoryEdit()
    {
        using var profile = new HistoryFixture();
        await File.WriteAllTextAsync(AppDataPaths.HistoryFile, """
            {"schemaVersion":2,"metadata":{"origin":"previous build"},"items":[
                {"id":"0427ebce-5c53-40e6-a821-fb8b2f3ddf23","text":"unchanged","custom":[1,2]},
                {"text":"legacy item without id","custom":[3,4]}]}
            """);
        var store = new HistoryStore();
        var clips = await store.LoadAsync();
        clips[0].Text = "first edit";
        await store.SaveAsync(clips.Reverse());
        clips[0].Text = "edited";
        await store.SaveAsync(clips.Reverse());

        using var json = JsonDocument.Parse(await File.ReadAllTextAsync(AppDataPaths.HistoryFile));
        var root = json.RootElement;
        Assert.Equal(2, root.GetProperty("schemaVersion").GetInt32());
        Assert.Equal("previous build", root.GetProperty("metadata").GetProperty("origin").GetString());
        Assert.Equal(3, root.GetProperty("items")[0].GetProperty("custom")[0].GetInt32());
        Assert.Equal(1, root.GetProperty("items")[1].GetProperty("custom")[0].GetInt32());
        Assert.Equal("edited", Assert.Single(await store.LoadAsync(), clip => clip.Id == clips[0].Id).Text);
    }

    /// <summary>
    /// Removes a known primary after loading it and checks that the in-memory session cannot recreate it or sweep a prior image
    /// </summary>
    [Fact]
    public async Task ADisappearingPrimaryCannotBeRecreatedFromTheInMemorySession()
    {
        using var profile = new HistoryFixture();
        var image = await profile.WriteOldImageAsync();
        await File.WriteAllTextAsync(AppDataPaths.HistoryFile, "[{\"Text\":\"only saved copy\"}]");
        var store = new HistoryStore();
        Assert.Single(await store.LoadAsync());
        File.Delete(AppDataPaths.HistoryFile);

        await Assert.ThrowsAsync<IOException>(() => store.SaveAsync([]));

        Assert.False(File.Exists(AppDataPaths.HistoryFile));
        Assert.True(File.Exists(image));
    }

    /// <summary>
    /// Replaces the primary externally and checks that stale save and clear attempts preserve the replacement, recovery snapshot, and current view
    /// </summary>
    /// <param name="afterOwnSave">Whether the session saves successfully before the external replacement</param>
    /// <param name="clear">Whether to exercise clear or an ordinary save</param>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task ExternalValidHistorySurvivesSavingAndClearingAStaleSession(bool afterOwnSave, bool clear)
    {
        using var profile = new HistoryFixture();
        var store = new HistoryStore();
        var old = new ClipItem { Text = "previous clip" };
        await store.SaveAsync([old]);
        await using var model = await LoadModelAsync(store);
        if (afterOwnSave)
        {
            Assert.Single(model.Items).Text = "changed by this session";
            await model.SaveNowAsync();
            Assert.Equal("changed by this session", Assert.Single(await new HistoryStore().LoadAsync()).Text);
        }
        var recoveryFile = Path.Combine(AppDataPaths.BackupsDirectory, "history-last-good.json");
        var previousRecovery = await File.ReadAllBytesAsync(recoveryFile);
        var externalImage = await profile.WriteOldImageAsync();
        var foreign = new ClipItem { Type = ClipItemType.Image, ImagePath = externalImage, OcrText = "external clip" };
        var external = JsonSerializer.SerializeToUtf8Bytes([foreign], AppJson.HistoryType);
        await File.WriteAllBytesAsync(AppDataPaths.HistoryFile, external);

        if (clear)
            await model.ClearAllHistoryAsync();
        else
        {
            await model.SaveNowAsync();
            await model.SaveNowAsync();
        }

        Assert.Equal(external, await File.ReadAllBytesAsync(AppDataPaths.HistoryFile));
        Assert.Equal(previousRecovery, await File.ReadAllBytesAsync(recoveryFile));
        Assert.True(File.Exists(externalImage));
        Assert.Equal(old.Id, Assert.Single(model.Items).Id);
        Assert.NotNull(model.HistoryError);
    }

    /// <summary>
    /// Replaces the primary during enumeration and checks that a commit revalidates the file before writing
    /// </summary>
    [Fact]
    public async Task CommitRechecksThePrimaryAfterEnumeratingTheSnapshot()
    {
        using var profile = new HistoryFixture();
        var store = new HistoryStore();
        await store.SaveAsync([new ClipItem { Text = "previous clip" }]);
        var loaded = await store.LoadAsync();
        var image = await profile.WriteOldImageAsync();
        var foreign = new ClipItem { Type = ClipItemType.Image, ImagePath = image, OcrText = "external clip" };
        var external = JsonSerializer.SerializeToUtf8Bytes([foreign], AppJson.HistoryType);
        // Replace the primary from inside the iterator to mutate it between the initial check and commit
        IEnumerable<ClipItem> DelayedSnapshot()
        {
            File.WriteAllBytes(AppDataPaths.HistoryFile, external);
            foreach (var item in loaded)
                yield return item;
        }

        await Record.ExceptionAsync(() => store.SaveAsync(DelayedSnapshot()));

        Assert.Equal(external, await File.ReadAllBytesAsync(AppDataPaths.HistoryFile));
        Assert.True(File.Exists(image));
    }

    /// <summary>
    /// Edits history with the same length and modification time to check that the store compares content
    /// </summary>
    [Fact]
    public async Task SameLengthAndTimestampCannotHideChangedHistoryBytes()
    {
        using var profile = new HistoryFixture();
        var path = AppDataPaths.HistoryFile;
        await File.WriteAllTextAsync(path, "[{\"Text\":\"old value\"}]");
        var store = new HistoryStore();
        var snapshot = await store.LoadAsync();
        var writtenAt = File.GetLastWriteTimeUtc(path);
        var size = new FileInfo(path).Length;
        const string replacement = "[{\"Text\":\"new value\"}]";
        await File.WriteAllTextAsync(path, replacement);
        File.SetLastWriteTimeUtc(path, writtenAt);
        Assert.Equal(size, new FileInfo(path).Length);
        Assert.Equal(writtenAt, File.GetLastWriteTimeUtc(path));

        await Assert.ThrowsAsync<IOException>(() => store.SaveAsync(snapshot));

        Assert.Equal(replacement, await File.ReadAllTextAsync(path));
    }

    /// <summary>
    /// Blocks the recovery snapshot update and checks that retry can still identify and save the primary committed by this session
    /// </summary>
    [Fact]
    public async Task BackupUpdateFailureDoesNotMakeOurCommittedPrimaryLookLikeAnExternalEdit()
    {
        using var profile = new HistoryFixture();
        var store = new HistoryStore();
        await store.SaveAsync([new ClipItem { Text = "previous clip" }]);
        var recoveryFile = Path.Combine(AppDataPaths.BackupsDirectory, "history-last-good.json");
        File.Delete(recoveryFile);
        Directory.CreateDirectory(recoveryFile);
        var current = new ClipItem { Text = "new clip" };
        try
        {
            var failure = await Record.ExceptionAsync(() => store.SaveAsync([current]));
            Assert.True(failure is IOException or UnauthorizedAccessException);
            Assert.Equal(current.Id, Assert.Single(await new HistoryStore().LoadAsync()).Id);
        }
        finally
        {
            Directory.Delete(recoveryFile);
        }

        await store.SaveAsync([current]);

        Assert.Equal(current.Id, Assert.Single(await new HistoryStore().LoadAsync()).Id);
        Assert.Equal(await File.ReadAllBytesAsync(AppDataPaths.HistoryFile), await File.ReadAllBytesAsync(recoveryFile));
    }

    /// <summary>
    /// Checks that old PNGs prevent a missing legacy history file from being treated as an empty fresh profile
    /// </summary>
    [Fact]
    public async Task MissingLegacyHistoryWithOlderImagesIsNotAFreshProfile()
    {
        using var profile = new HistoryFixture();
        var image = await profile.WriteOldImageAsync();
        var store = new HistoryStore();

        Assert.Empty(await store.LoadAsync());
        await Assert.ThrowsAsync<IOException>(() => store.SaveAsync([]));

        Assert.False(File.Exists(AppDataPaths.HistoryFile));
        Assert.True(File.Exists(image));
    }

    /// <summary>
    /// Checks that a missing PNG hides its item temporarily and a save preserves the reference for recovery
    /// </summary>
    [Fact]
    public async Task TemporarilyMissingPngStaysHiddenWithoutLosingItsHistory()
    {
        using var profile = new HistoryFixture();
        var store = new HistoryStore();
        var image = store.NewImagePath();
        try
        {
            var clip = new ClipItem { Type = ClipItemType.Image, ImagePath = image, OcrText = "synthetic sample" };
            await store.SaveAsync([clip]);
            Assert.Empty(await store.LoadAsync());

            var text = new ClipItem { Text = "new capture" };
            await store.SaveAsync([text]);
            Assert.Equal(text.Id, Assert.Single(await new HistoryStore().LoadAsync()).Id);
            await File.WriteAllBytesAsync(image, [1, 2, 3]);

            var restored = await new HistoryStore().LoadAsync();
            Assert.Equal(clip.Id, Assert.Single(restored, item => item.Type == ClipItemType.Image).Id);
        }
        finally
        {
            File.Delete(image);
        }
    }

    /// <summary>
    /// Corrupts the primary and checks that the last good copy can still be read without allowing an automatic overwrite
    /// </summary>
    [Fact]
    public async Task LastValidCopyRemainsReadableWhenPrimaryIsCorrupted()
    {
        using var profile = new HistoryFixture();
        var store = new HistoryStore();
        await store.LoadAsync();
        var image = await profile.WriteOldImageAsync();
        var clip = new ClipItem { Type = ClipItemType.Image, ImagePath = image, OcrText = "synthetic sample" };
        await store.SaveAsync([clip]);
        await File.WriteAllTextAsync(AppDataPaths.HistoryFile, "broken");

        var recovered = new HistoryStore();
        Assert.Equal(clip.Id, Assert.Single(await recovered.LoadAsync()).Id);
        await Record.ExceptionAsync(() => recovered.SaveAsync([]));

        Assert.Equal("broken", await File.ReadAllTextAsync(AppDataPaths.HistoryFile));
        Assert.True(File.Exists(image));
    }

    /// <summary>
    /// Forces a clear write failure and verifies that the view and persisted history still expose the previous image
    /// </summary>
    [Fact]
    public async Task WriteFailureLeavesHistoryAndImagesVisibleWhenClearFails()
    {
        using var profile = new HistoryFixture();
        var store = new HistoryStore();
        await store.LoadAsync();
        var image = await profile.WriteOldImageAsync();
        var clip = new ClipItem { Type = ClipItemType.Image, ImagePath = image, OcrText = "synthetic sample" };
        await store.SaveAsync([clip]);
        await using var model = await LoadModelAsync(store);

        var blocker = AppDataPaths.HistoryFile + ".tmp";
        Directory.CreateDirectory(blocker);
        try
        {
            await model.ClearAllHistoryAsync();

            Assert.Equal(clip.Id, Assert.Single(model.Items).Id);
            Assert.Equal(clip.Id, Assert.Single(await store.LoadAsync()).Id);
            Assert.True(File.Exists(image));
        }
        finally
        {
            Directory.Delete(blocker);
        }
    }

    /// <summary>
    /// Explicitly confirms recovery and checks the last-good bytes, original damage archive, and image are handled according to the primary state
    /// </summary>
    /// <param name="missing">Whether the primary is absent instead of damaged</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConfirmedRecoveryRestoresLastCopyAndPreservesAnyDamagedOriginal(bool missing)
    {
        using var profile = new HistoryFixture();
        var store = new HistoryStore();
        await store.LoadAsync();
        var image = await profile.WriteOldImageAsync();
        var clip = new ClipItem { Type = ClipItemType.Image, ImagePath = image, OcrText = "synthetic sample" };
        await store.SaveAsync([clip]);
        var saved = await File.ReadAllBytesAsync(AppDataPaths.HistoryFile);
        byte[] damaged = [0xef, 0xbb, 0xbf, (byte)'{'];
        if (missing)
            File.Delete(AppDataPaths.HistoryFile);
        else
            await File.WriteAllBytesAsync(AppDataPaths.HistoryFile, damaged);

        await using var model = await LoadModelAsync(new HistoryStore());
        Assert.True(model.CanRestoreHistory);
        Assert.Equal(clip.Id, Assert.Single(model.Items).Id);
        Assert.False(await model.ClearAllHistoryAsync());
        Assert.True(await model.RestoreHistoryAsync());

        Assert.False(model.CanRestoreHistory);
        Assert.Null(model.HistoryError);
        Assert.Equal(saved, await File.ReadAllBytesAsync(AppDataPaths.HistoryFile));
        Assert.True(File.Exists(image));
        if (missing)
            Assert.Empty(profile.NewDamagedCopies);
        else
            Assert.Equal(damaged, await File.ReadAllBytesAsync(Assert.Single(profile.NewDamagedCopies)));
    }

    /// <summary>
    /// Changes the primary after a recovery preview and checks that confirmation preserves the newer file
    /// </summary>
    [Fact]
    public async Task PreviewCannotRestoreOverNewPrimaryContents()
    {
        using var profile = new HistoryFixture();
        await new HistoryStore().SaveAsync([new ClipItem { Text = "recovery copy" }]);
        await File.WriteAllTextAsync(AppDataPaths.HistoryFile, "{");
        await using var model = await LoadModelAsync(new HistoryStore());
        Assert.True(model.CanRestoreHistory);
        var previewMessage = model.HistoryError;
        const string changed = "[{\"Text\":\"fixed outside the app\"}]";
        await File.WriteAllTextAsync(AppDataPaths.HistoryFile, changed);

        Assert.False(await model.RestoreHistoryAsync());

        Assert.NotEqual(previewMessage, model.HistoryError);
        Assert.Equal(changed, await File.ReadAllTextAsync(AppDataPaths.HistoryFile));
        Assert.Empty(profile.NewDamagedCopies);
    }

    /// <summary>
    /// Checks that a readable backup permits a preview but neither clear nor restore when the primary format or path is unsupported
    /// </summary>
    /// <param name="inaccessible">Whether to use an inaccessible primary path instead of a future format</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ValidCopyDoesNotAuthorizeChangingAnUnsupportedOrInaccessiblePrimary(bool inaccessible)
    {
        using var profile = new HistoryFixture();
        var recovery = new ClipItem { Text = "safe preview" };
        await new HistoryStore().SaveAsync([recovery]);
        const string future = "{\"schemaVersion\":999,\"items\":[]}";
        if (inaccessible)
        {
            File.Delete(AppDataPaths.HistoryFile);
            Directory.CreateDirectory(AppDataPaths.HistoryFile);
        }
        else
        {
            await File.WriteAllTextAsync(AppDataPaths.HistoryFile, future);
        }

        await using var model = await LoadModelAsync(new HistoryStore());
        Assert.Equal(recovery.Id, Assert.Single(model.Items).Id);
        Assert.False(model.CanRestoreHistory);
        Assert.False(await model.RestoreHistoryAsync());
        Assert.False(await model.ClearAllHistoryAsync());
        if (inaccessible)
            Assert.True(Directory.Exists(AppDataPaths.HistoryFile));
        else
            Assert.Equal(future, await File.ReadAllTextAsync(AppDataPaths.HistoryFile));
    }

    /// <summary>
    /// Checks that a successful clear removes a current-session PNG and leaves no previous data recoverable from the managed copy
    /// </summary>
    [Fact]
    public async Task SuccessfulClearErasesLastGoodCopyAndRetiresCurrentSessionImage()
    {
        using var profile = new HistoryFixture();
        var store = new HistoryStore();
        var image = store.NewImagePath();
        try
        {
            await File.WriteAllBytesAsync(image, [1, 2, 3]);
            await store.SaveAsync([new ClipItem { Type = ClipItemType.Image, ImagePath = image, OcrText = "sample" }]);
            await using var model = await LoadModelAsync(store);

            Assert.True(await model.ClearAllHistoryAsync());

            Assert.Empty(model.Items);
            Assert.False(File.Exists(image));
            Assert.Empty(await new HistoryStore().LoadAsync());
            File.Delete(AppDataPaths.HistoryFile);
            Assert.Empty(await new HistoryStore().LoadAsync());
        }
        finally
        {
            File.Delete(image);
        }
    }

    /// <summary>
    /// Clears a large history and verifies one reset notification each for active items, trash, and queue state
    /// </summary>
    [Fact]
    public async Task BulkClearResetsCollectionsAndQueueOnce()
    {
        using var profile = new HistoryFixture();
        var store = new HistoryStore();
        var initial = Enumerable.Range(0, 10_000).Select(i => new ClipItem
        {
            Text = $"synthetic clip {i}",
            IsInTrash = i % 2 == 0,
            TrashedAt = i % 2 == 0 ? DateTime.Now : null,
            IsQueued = i % 2 != 0
        });
        await store.SaveAsync(initial);
        await using var model = await LoadModelAsync(store);
        Assert.Equal(5_000, model.Items.Count);
        Assert.Equal(5_000, model.TrashItems.Count);
        Assert.Equal(5_000, model.QueueCount);

        var itemChanges = 0;
        var trashChanges = 0;
        var queueChanges = 0;
        model.Items.CollectionChanged += (_, _) => itemChanges++;
        model.TrashItems.CollectionChanged += (_, _) => trashChanges++;
        model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(model.QueueCount))
                queueChanges++;
        };

        Assert.True(await model.ClearAllHistoryAsync());

        Assert.Empty(model.Items);
        Assert.Empty(model.TrashItems);
        Assert.Empty(model.FilteredItems);
        Assert.Equal(0, model.QueueCount);
        Assert.Equal(1, itemChanges);
        Assert.Equal(1, trashChanges);
        Assert.Equal(1, queueChanges);
    }

    /// <summary>
    /// Captures and queues a new clip during a delayed save and checks that it survives clear and is persisted
    /// </summary>
    [Fact]
    public async Task AClipCapturedAndQueuedDuringClearRemainsAvailable()
    {
        using var profile = new HistoryFixture();
        var store = new HistoryStore();
        var old = new ClipItem { Text = "previous clip", Hash = "old", IsQueued = true };
        var newClip = new ClipItem { Text = "new clip", Hash = "new" };
        await store.SaveAsync([old]);
        await using var model = await LoadModelAsync(store, new AppSettings { ClipboardMonitoringEnabled = true });
        using var releaseWrite = new ManualResetEventSlim();
        var writing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // Hold snapshot enumeration until the fixture has submitted the concurrent clear and capture
        IEnumerable<ClipItem> PauseSave()
        {
            writing.SetResult();
            if (!releaseWrite.Wait(TimeSpan.FromSeconds(5)))
                throw new TimeoutException();
            yield return old;
        }

        var barrier = store.SaveAsync(PauseSave());
        try
        {
            await writing.Task.WaitAsync(TimeSpan.FromSeconds(3));
            var clear = model.ClearAllHistoryAsync();
            Assert.False(clear.IsCompleted);
            model.AddCaptured(newClip);
            model.ToggleQueueCommand.Execute(newClip);
            var closing = model.DisposeAsync().AsTask();

            releaseWrite.Set();
            Assert.True(await clear.WaitAsync(TimeSpan.FromSeconds(3)));
            await closing.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Same(newClip, Assert.Single(model.Items));
            Assert.Equal(1, model.QueueCount);
            var persisted = Assert.Single(await new HistoryStore().LoadAsync());
            Assert.Equal(newClip.Id, persisted.Id);
            Assert.True(persisted.IsQueued);
        }
        finally
        {
            releaseWrite.Set();
            await barrier;
        }
    }

    /// <summary>
    /// Closes the model with a pending deletion and checks that the saved history and retired PNG both reflect it
    /// </summary>
    [Fact]
    public async Task ClosingFlushesPendingDeletionAndRetiresCurrentSessionPng()
    {
        using var profile = new HistoryFixture();
        var store = new HistoryStore();
        var image = store.NewImagePath();
        try
        {
            await File.WriteAllBytesAsync(image, [1, 2, 3]);
            await store.SaveAsync([new ClipItem { Type = ClipItemType.Image, ImagePath = image, OcrText = "sample" }]);
            await using var model = await LoadModelAsync(store, new AppSettings { SkipTrash = true });
            model.DeleteCommand.Execute(Assert.Single(model.Items));
            Assert.True(File.Exists(image));

            await model.DisposeAsync();

            Assert.Empty(await new HistoryStore().LoadAsync());
            Assert.False(File.Exists(image));
        }
        finally
        {
            File.Delete(image);
        }
    }

    /// <summary>
    /// Checks that a failed write preserves a retired image and retry saves the latest in-memory snapshot before deleting it
    /// </summary>
    [Fact]
    public async Task RetrySavesLatestSnapshotAndKeepsRetiredImageUntilAWriteSucceeds()
    {
        using var profile = new HistoryFixture();
        var store = new HistoryStore();
        var image = store.NewImagePath();
        var blocker = AppDataPaths.HistoryFile + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(image, [1, 2, 3]);
            var old = new ClipItem { Type = ClipItemType.Image, ImagePath = image, OcrText = "sample" };
            var first = new ClipItem { Text = "capture one", Hash = "one" };
            var latest = new ClipItem { Text = "capture two", Hash = "two" };
            await store.SaveAsync([old]);
            await using var model = await LoadModelAsync(store, new AppSettings
            {
                SkipTrash = true,
                ClipboardMonitoringEnabled = true
            });
            Directory.CreateDirectory(blocker);
            model.DeleteCommand.Execute(Assert.Single(model.Items));
            model.AddCaptured(first);
            await model.SaveNowAsync();

            Assert.True(model.CanRetryHistorySave);
            Assert.NotNull(model.HistoryError);
            Assert.Equal(old.Id, Assert.Single(await new HistoryStore().LoadAsync()).Id);
            Assert.True(File.Exists(image));

            model.DeleteCommand.Execute(first);
            model.AddCaptured(latest);
            Directory.Delete(blocker);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (model.CanRetryHistorySave)
                await Task.Delay(20, timeout.Token);

            Assert.Null(model.HistoryError);
            Assert.Equal(latest.Id, Assert.Single(await new HistoryStore().LoadAsync()).Id);
            Assert.False(File.Exists(image));
        }
        finally
        {
            if (Directory.Exists(blocker))
                Directory.Delete(blocker);
            File.Delete(image);
        }
    }

    /// <summary>
    /// Starts the view model and waits for profile loading to finish
    /// </summary>
    /// <param name="store">History store rooted in the test profile</param>
    /// <param name="settings">Optional settings for the persistence scenario</param>
    private static async Task<MainViewModel> LoadModelAsync(HistoryStore store, AppSettings? settings = null)
    {
        var standIn = new PlatformStandIn();
        var model = new MainViewModel(store, settings ?? new AppSettings(), new ClipQueueService(),
            standIn, standIn, standIn, standIn, standIn, new LocalizationService());
        var historyLoaded = typeof(MainViewModel).GetProperty("HistoryLoaded",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        await Assert.IsAssignableFrom<Task>(historyLoaded?.GetValue(model)).WaitAsync(TimeSpan.FromSeconds(5));
        return model;
    }

    /// <summary>
    /// Observes and discards a startup exception so the fixture can assert subsequent write protection
    /// </summary>
    /// <param name="store">Store pointed at the deliberately unreadable fixture</param>
    private static async Task IgnoreLoadFailureAsync(HistoryStore store) =>
        await Record.ExceptionAsync(() => store.LoadAsync());

    private sealed class HistoryFixture : IDisposable
    {
        private readonly string _savedFile = AppDataPaths.HistoryFile + ".fixture";
        private readonly string _recoveryFile = Path.Combine(AppDataPaths.BackupsDirectory, "history-last-good.json");
        private readonly string _image = Path.Combine(AppDataPaths.ImagesDirectory, $"fixture-{Guid.NewGuid():N}.png");
        private readonly HashSet<string> _oldDamagedCopies;

        public IEnumerable<string> NewDamagedCopies => Directory.GetFiles(AppDataPaths.BackupsDirectory, "history-damaged-*.json")
            .Where(file => !_oldDamagedCopies.Contains(file));

        /// <summary>
        /// Clears the way for synthetic history by temporarily moving existing fixture files aside
        /// </summary>
        public HistoryFixture()
        {
            AppDataPaths.EnsureCreated();
            _oldDamagedCopies = Directory.GetFiles(AppDataPaths.BackupsDirectory, "history-damaged-*.json").ToHashSet();
            if (File.Exists(AppDataPaths.HistoryFile))
                File.Move(AppDataPaths.HistoryFile, _savedFile);
            if (File.Exists(_recoveryFile))
                File.Move(_recoveryFile, _recoveryFile + ".fixture");
        }

        /// <summary>
        /// Writes arbitrary bytes to an old image path as a sentinel for unwanted image cleanup
        /// </summary>
        public async Task<string> WriteOldImageAsync()
        {
            await File.WriteAllBytesAsync(_image, [1, 2, 3]);
            return _image;
        }

        /// <summary>
        /// Removes test history and damaged copies created by the fixture and restores the original profile files
        /// </summary>
        public void Dispose()
        {
            if (Directory.Exists(AppDataPaths.HistoryFile))
                Directory.Delete(AppDataPaths.HistoryFile);
            File.Delete(AppDataPaths.HistoryFile);
            File.Delete(_recoveryFile);
            File.Delete(_image);
            foreach (var copy in NewDamagedCopies)
                File.Delete(copy);
            if (File.Exists(_savedFile))
                File.Move(_savedFile, AppDataPaths.HistoryFile);
            if (File.Exists(_recoveryFile + ".fixture"))
                File.Move(_recoveryFile + ".fixture", _recoveryFile);
        }
    }

    private sealed class PlatformStandIn : IOcrService, ISoundService, ITrayFeedbackService, IUiDispatcher, ILinkPreviewService
    {
        /// <summary>
        /// Rejects OCR because tested image fixtures already carry their recognized text
        /// </summary>
        /// <param name="path">Image path supplied by an unexpected caller</param>
        /// <param name="token">Cancellation token supplied by an unexpected caller</param>
        public Task<OcrResult> RecognizeAsync(string path, CancellationToken token = default) =>
            throw new InvalidOperationException("The image already has recognized text.");
        /// <summary>
        /// Rejects readiness checks outside the persistence scenario
        /// </summary>
        /// <param name="token">Cancellation token supplied by an unexpected probe</param>
        public Task<IReadOnlyList<OcrEngineStatus>> ProbeAsync(CancellationToken token = default) =>
            throw new InvalidOperationException("The test does not probe OCR engines.");
        /// <summary>
        /// Rejects external preview requests in tests that exercise only local persistence
        /// </summary>
        /// <param name="url">URL supplied by an unexpected request</param>
        /// <param name="token">Cancellation token supplied by an unexpected request</param>
        public Task<LinkPreview?> FetchAsync(string url, CancellationToken token = default) =>
            throw new InvalidOperationException("The test does not fetch link previews.");
        /// <summary>
        /// Does not play a sound when the model reports a copy
        /// </summary>
        /// <param name="kind">Requested feedback sound</param>
        public void PlayCopySound(CopySoundKind kind) { }
        /// <summary>
        /// Ignores tray visibility while exercising persistence
        /// </summary>
        /// <param name="visible">Requested icon visibility</param>
        public void SetVisible(bool visible) { }
        /// <summary>
        /// Absorbs copy animation without instantiating a tray
        /// </summary>
        public void AnimateCopy() { }
        /// <summary>
        /// Reports UI access so history dispatch needs no actual window
        /// </summary>
        public bool CheckAccess() => true;
        /// <summary>
        /// Delivers posted work synchronously for deterministic state assertions
        /// </summary>
        /// <param name="action">Callback submitted by the view model</param>
        public void Post(Action action) => action();
        /// <summary>
        /// Runs dispatcher work on the caller's thread and completes immediately
        /// </summary>
        /// <param name="action">Action submitted by the view model</param>
        public Task InvokeAsync(Action action)
        {
            action();
            return Task.CompletedTask;
        }
    }
}
