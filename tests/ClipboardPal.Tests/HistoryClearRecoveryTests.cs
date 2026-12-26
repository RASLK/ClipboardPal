using ClipboardPal.Core.Services;

namespace ClipboardPal.Tests;

[Collection("History profile")]
public sealed class HistoryClearRecoveryTests
{
    private const string PreviousPrimary = """[{"Text":"synthetic primary"}]""";
    private const string PreviousRecovery = """[{"Text":"synthetic recovery"}]""";

    /// <summary>Restores the last good copy when the filesystem refuses to replace the primary.</summary>
    [Fact]
    public void FailedPrimaryMoveRestoresLastGoodCopy()
    {
        var fixture = Directory.CreateTempSubdirectory("clipboardpal-clear-");
        try
        {
            var primary = fixture.CreateSubdirectory("blocked-primary").FullName;
            var primaryTemp = Path.Combine(fixture.FullName, "history.json.tmp");
            var recovery = Path.Combine(fixture.FullName, "history-last-good.json");
            var staging = recovery + ".clearing";
            File.WriteAllText(primaryTemp, "[]");
            File.WriteAllText(recovery, PreviousRecovery);

            var failure = Record.Exception(() =>
                HistoryStore.CommitHistoryClear(primaryTemp, primary, recovery, staging, overwritePrimary: true));

            Assert.True(failure is IOException or UnauthorizedAccessException);
            Assert.True(Directory.Exists(primary));
            Assert.Equal("[]", File.ReadAllText(primaryTemp));
            Assert.Equal(PreviousRecovery, File.ReadAllText(recovery));
            Assert.False(File.Exists(staging));
        }
        finally
        {
            fixture.Delete(recursive: true);
        }
    }

    /// <summary>Reports a committed clear with pending cleanup and retries after the filesystem obstruction is removed.</summary>
    [Fact]
    public async Task UndeletableStagingEntryReportsCleanupPending()
    {
        using var profile = new HistoryFixture();
        var store = new HistoryStore();
        Assert.Single(await store.LoadAsync());
        File.Delete(AppDataPaths.HistoryRecoveryFile);
        Directory.CreateDirectory(profile.StagedCopy);
        try
        {
            Assert.False(await store.SaveAsync([], [], HistoryWriteMode.ClearAll, CancellationToken.None));

            Assert.Equal(HistoryPersistenceStatus.CleanupPending, store.GetPersistenceDiagnostics().Status);
            Assert.False(File.Exists(AppDataPaths.HistoryRecoveryFile));
            Assert.Empty(await new HistoryStore().LoadAsync());
            Assert.True(Directory.Exists(profile.StagedCopy));
        }
        finally
        {
            Directory.Delete(profile.StagedCopy);
        }

        Assert.True(await store.SaveAsync([], [], HistoryWriteMode.ClearAll, CancellationToken.None));
        Assert.Equal(HistoryPersistenceStatus.Saved, store.GetPersistenceDiagnostics().Status);
        Assert.False(Path.Exists(profile.StagedCopy));
    }

    /// <summary>A pending copy cannot be overwritten by a second request or disappear from storage usage.</summary>
    [Fact]
    public async Task EarlierStagingBlocksReplacementWithoutChangingEitherCopy()
    {
        using var profile = new HistoryFixture();
        var store = new HistoryStore();
        Assert.Single(await store.LoadAsync());
        await File.WriteAllTextAsync(profile.StagedCopy, "earlier");

        await Assert.ThrowsAnyAsync<IOException>(() => store.SaveAsync([], [], HistoryWriteMode.ClearAll, CancellationToken.None));

        Assert.Equal(PreviousPrimary, await File.ReadAllTextAsync(AppDataPaths.HistoryFile));
        Assert.Equal(PreviousRecovery, await File.ReadAllTextAsync(AppDataPaths.HistoryRecoveryFile));
        Assert.Equal("earlier", await File.ReadAllTextAsync(profile.StagedCopy));
        var measured = await HistoryStorageUsage.MeasureAsync(AppDataPaths.Root);
        Assert.Equal(new FileInfo(profile.StagedCopy).Length + new FileInfo(AppDataPaths.HistoryRecoveryFile).Length,
            measured.RecoveryBytes);
    }

    /// <summary>Preserves interrupted clear data across reopen without previewing it or treating a missing primary as fresh.</summary>
    [Fact]
    public async Task InterruptedClearCopyIsPreservedButNeverRestorable()
    {
        using var profile = new HistoryFixture();
        File.Move(AppDataPaths.HistoryRecoveryFile, profile.StagedCopy, overwrite: false);
        File.Delete(AppDataPaths.HistoryFile);

        var store = new HistoryStore();
        var snapshot = await store.LoadWithStatusAsync(CancellationToken.None);
        Assert.Equal(HistoryLoadStatus.Unavailable, snapshot.Status);
        Assert.Empty(snapshot.Items);
        Assert.False(snapshot.CanRestore);
        Assert.False(await store.RestoreAsync(CancellationToken.None));
        await Assert.ThrowsAsync<IOException>(() => store.SaveAsync([]));
        Assert.Equal(PreviousRecovery, await File.ReadAllTextAsync(profile.StagedCopy));

        await File.WriteAllTextAsync(AppDataPaths.HistoryFile, "[]");
        Assert.Empty(await store.LoadAsync());
        Assert.True(await store.SaveAsync([], [], HistoryWriteMode.Update, CancellationToken.None));
        Assert.False(File.Exists(profile.StagedCopy));
        Assert.Empty(await new HistoryStore().LoadAsync());
    }

    private sealed class HistoryFixture : IDisposable
    {
        private readonly byte[]? _primaryBefore;
        private readonly byte[]? _recoveryBefore;

        public string StagedCopy => AppDataPaths.PendingHistoryClearFile;

        /// <summary>Installs synthetic primary and recovery files in the test module's isolated profile.</summary>
        public HistoryFixture()
        {
            AppDataPaths.EnsureCreated();
            Assert.False(Path.Exists(StagedCopy));
            _primaryBefore = ReadExisting(AppDataPaths.HistoryFile);
            _recoveryBefore = ReadExisting(AppDataPaths.HistoryRecoveryFile);
            File.WriteAllText(AppDataPaths.HistoryFile, PreviousPrimary);
            File.WriteAllText(AppDataPaths.HistoryRecoveryFile, PreviousRecovery);
        }

        /// <summary>Removes the fixture's staged copy and returns the shared synthetic profile files.</summary>
        public void Dispose()
        {
            if (File.Exists(StagedCopy))
            {
                File.Delete(StagedCopy);
            }
            RestoreFile(AppDataPaths.HistoryFile, _primaryBefore);
            RestoreFile(AppDataPaths.HistoryRecoveryFile, _recoveryBefore);
        }

        /// <summary>Copies the existing test fixture bytes when the file is present.</summary>
        private static byte[]? ReadExisting(string path) => File.Exists(path) ? File.ReadAllBytes(path) : null;

        /// <summary>Restores the buffered test fixture when it existed before the scenario.</summary>
        private static void RestoreFile(string path, byte[]? contents)
        {
            if (contents is null)
            {
                File.Delete(path);
            }
            else
            {
                File.WriteAllBytes(path, contents);
            }
        }
    }
}
