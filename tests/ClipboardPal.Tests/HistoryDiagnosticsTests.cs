using System.Text.Json;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Core.ViewModels;
using ClipboardPal.Platform;

namespace ClipboardPal.Tests;

[Collection("History profile")]
public sealed class HistoryDiagnosticsTests
{
    /// <summary>Keeps the last successful save time after a write failure and excludes clip data from the report.</summary>
    [Fact]
    public async Task FailedWritePreservesTheLastSuccessfulSave()
    {
        using var fixture = new HistoryFixture();
        const string clipText = "synthetic-private-clipboard-value";
        await File.WriteAllTextAsync(AppDataPaths.HistoryFile, $$"""[{"Text":"{{clipText}}"}]""");
        var store = new HistoryStore();
        Assert.Equal(HistoryPersistenceStatus.NotLoaded, store.GetPersistenceDiagnostics().Status);
        var clips = await store.LoadAsync();
        Assert.Equal(new HistoryPersistenceDiagnostics(HistoryPersistenceStatus.Ready, null), store.GetPersistenceDiagnostics());

        await store.SaveAsync(clips);
        var saved = store.GetPersistenceDiagnostics();
        Assert.Equal(HistoryPersistenceStatus.Saved, saved.Status);
        var saveAge = Assert.IsType<TimeSpan>(saved.LastSuccessfulSaveAge);
        var blocker = AppDataPaths.HistoryFile + ".tmp";
        Directory.CreateDirectory(blocker);
        try
        {
            var failure = await Record.ExceptionAsync(() => store.SaveAsync(clips));
            Assert.True(failure is IOException or UnauthorizedAccessException);
            var failed = store.GetPersistenceDiagnostics();
            Assert.Equal(HistoryPersistenceStatus.WriteFailed, failed.Status);
            Assert.True(failed.LastSuccessfulSaveAge >= saveAge);

            using var diagnostics = new AppDiagnostics();
            diagnostics.SetHistorySource(store.GetPersistenceDiagnostics);
            using var stream = new MemoryStream();
            diagnostics.WriteReport(stream);
            using var report = JsonDocument.Parse(stream.ToArray());
            var root = report.RootElement;
            Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
            Assert.True(root.TryGetProperty("ui", out _));
            Assert.True(root.TryGetProperty("hotkeys", out _));
            Assert.True(root.TryGetProperty("ocr", out _));
            Assert.False(root.TryGetProperty("recentEvents", out _));
            var history = root.GetProperty("history");
            Assert.Equal(2, history.EnumerateObject().Count());
            Assert.Equal("WriteFailed", history.GetProperty("status").GetString());
            Assert.True(history.GetProperty("lastSuccessfulSaveSecondsAgo").GetInt64() >= 0);
            Assert.DoesNotContain(clipText, root.GetRawText(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(blocker);
        }
    }

    /// <summary>Reports unreadable history or a read-only recovery preview while blocking an export flush in both cases.</summary>
    [Theory]
    [InlineData(false, HistoryPersistenceStatus.LoadFailed)]
    [InlineData(true, HistoryPersistenceStatus.RecoveryPreview)]
    public async Task UnreadablePrimaryRemainsDistinctFromAnUnsuccessfulWrite(bool readableRecovery, HistoryPersistenceStatus expected)
    {
        using var fixture = new HistoryFixture();
        await File.WriteAllTextAsync(AppDataPaths.HistoryFile, "{");
        await File.WriteAllTextAsync(fixture.Recovery, readableRecovery ? "[]" : "{");
        var store = new HistoryStore();
        await using var model = CreatePanelModel(store);

        Assert.False(await model.FlushForExportAsync(CancellationToken.None));

        Assert.Equal(new HistoryPersistenceDiagnostics(expected, null), store.GetPersistenceDiagnostics());
        Assert.Equal("{", await File.ReadAllTextAsync(AppDataPaths.HistoryFile));
    }

    /// <summary>Reports a saved snapshot and permits export when post-commit image cleanup cannot complete.</summary>
    [Fact]
    public async Task ExportFlushAcceptsACompletedWriteWithIncompleteImageCleanup()
    {
        using var fixture = new HistoryFixture();
        await File.WriteAllTextAsync(AppDataPaths.HistoryFile, """[{"Text":"synthetic clip"}]""");
        var store = new HistoryStore();
        using var obstruction = new CleanupObstruction();
        await using var model = CreatePanelModel(store);

        Assert.True(await model.FlushForExportAsync(CancellationToken.None));

        var reading = store.GetPersistenceDiagnostics();
        Assert.Equal(HistoryPersistenceStatus.CleanupPending, reading.Status);
        Assert.NotNull(reading.LastSuccessfulSaveAge);
        await using var persisted = File.OpenRead(AppDataPaths.HistoryFile);
        Assert.Equal("synthetic clip", Assert.Single((await JsonSerializer.DeserializeAsync(persisted, AppJson.HistoryType))!).Text);
    }

    /// <summary>Creates a panel model for local text fixtures without activating native services.</summary>
    private static MainViewModel CreatePanelModel(HistoryStore store)
    {
        var ui = new PanelStandIn();
        return new MainViewModel(store, new AppSettings(), new ClipQueueService(), null!, null!, null!, ui, ui, new LocalizationService());
    }

    private sealed class PanelStandIn : ITrayFeedbackService, IUiDispatcher
    {
        /// <summary>Leaves the system tray unused in a local persistence test.</summary>
        public void SetVisible(bool visible) { }

        /// <summary>Leaves the system tray unused in a local persistence test.</summary>
        public void AnimateCopy() { }

        /// <summary>Allows the fixture to run panel callbacks inline.</summary>
        public bool CheckAccess() => true;

        /// <summary>Delivers an inline callback for the fixture's single panel.</summary>
        public void Post(Action action) => action();

        /// <summary>Delivers an inline callback and returns its completion.</summary>
        public Task InvokeAsync(Action action)
        {
            action();
            return Task.CompletedTask;
        }
    }

    private sealed class HistoryFixture : IDisposable
    {
        private readonly byte[]? _primaryBefore;
        private readonly byte[]? _recoveryBefore;
        private readonly int _previewLengthBefore = ClipItem.GlobalPreviewLength;
        public string Recovery { get; }

        /// <summary>Preserves the synthetic profile files before the test replaces them.</summary>
        public HistoryFixture()
        {
            Assert.Equal(Environment.GetEnvironmentVariable("CLIPBOARDPAL_DATA_DIR"), AppDataPaths.Root);
            AppDataPaths.EnsureCreated();
            Recovery = Path.Combine(AppDataPaths.BackupsDirectory, "history-last-good.json");
            _primaryBefore = File.Exists(AppDataPaths.HistoryFile) ? File.ReadAllBytes(AppDataPaths.HistoryFile) : null;
            _recoveryBefore = File.Exists(Recovery) ? File.ReadAllBytes(Recovery) : null;
        }

        /// <summary>Restores the shared test profile and process-wide clip preview preference.</summary>
        public void Dispose()
        {
            Restore(AppDataPaths.HistoryFile, _primaryBefore);
            Restore(Recovery, _recoveryBefore);
            ClipItem.GlobalPreviewLength = _previewLengthBefore;
        }

        /// <summary>Restores an optional synthetic profile file.</summary>
        private static void Restore(string path, byte[]? original)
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

    private sealed class CleanupObstruction : IDisposable
    {
        private readonly string _path;
        private readonly FileStream? _fileLock;

        /// <summary>Obstructs only image cleanup in the test profile using a Windows sharing conflict or a POSIX link loop.</summary>
        public CleanupObstruction()
        {
            if (OperatingSystem.IsWindows())
            {
                _path = Path.Combine(AppDataPaths.ImagesDirectory, "history-diagnostics-orphan.png");
                File.WriteAllBytes(_path, [1]);
                _fileLock = File.Open(_path, FileMode.Open, FileAccess.Read, FileShare.Read);
                return;
            }

            _path = AppDataPaths.ImagesDirectory + ".history-diagnostics";
            Directory.Move(AppDataPaths.ImagesDirectory, _path);
            try
            {
                Directory.CreateSymbolicLink(AppDataPaths.ImagesDirectory, AppDataPaths.ImagesDirectory);
            }
            catch
            {
                Directory.Move(_path, AppDataPaths.ImagesDirectory);
                throw;
            }
        }

        /// <summary>Releases the obstruction and puts the synthetic image location back.</summary>
        public void Dispose()
        {
            if (_fileLock is { } fileLock)
            {
                fileLock.Dispose();
                File.Delete(_path);
                return;
            }

            // Unlink the entry itself. Directory.Delete tries to treat a self-link as a directory on macOS.
            File.Delete(AppDataPaths.ImagesDirectory);
            Directory.Move(_path, AppDataPaths.ImagesDirectory);
        }
    }
}
