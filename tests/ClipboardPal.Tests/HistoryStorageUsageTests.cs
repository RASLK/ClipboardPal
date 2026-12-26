using System.Text.Json;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;

namespace ClipboardPal.Tests;

[Collection("History profile")]
public sealed class HistoryStorageUsageTests
{
    /// <summary>Measures the managed files in each category and leaves profile bytes and transient files intact.</summary>
    [Fact]
    public async Task MeasuresLogicalSizesOfManagedFiles()
    {
        var root = Directory.CreateTempSubdirectory("clipboardpal-usage-");
        try
        {
            var images = root.CreateSubdirectory("images");
            var backups = root.CreateSubdirectory("backups");
            var nested = images.CreateSubdirectory("other");
            var primary = Path.Combine(root.FullName, "history.json");
            byte[] history = [1, 2, 3];
            await File.WriteAllBytesAsync(primary, history);
            await File.WriteAllBytesAsync(Path.Combine(images.FullName, "first.png"), new byte[11]);
            await File.WriteAllBytesAsync(Path.Combine(images.FullName, "second.png"), new byte[12]);
            await File.WriteAllBytesAsync(Path.Combine(images.FullName, "partial.png.tmp"), new byte[110]);
            await File.WriteAllBytesAsync(Path.Combine(nested.FullName, "third.png"), new byte[120]);
            await File.WriteAllBytesAsync(Path.Combine(backups.FullName, "history-last-good.json"), new byte[31]);
            await File.WriteAllBytesAsync(Path.Combine(backups.FullName, "history-damaged-new.json"), new byte[41]);
            await File.WriteAllBytesAsync(Path.Combine(backups.FullName, "history-corrupt-old.json"), new byte[42]);
            await File.WriteAllBytesAsync(Path.Combine(backups.FullName, "settings-corrupt-old.json"), new byte[410]);

            var usage = await HistoryStorageUsage.MeasureAsync(root.FullName);

            Assert.Equal(new HistoryStorageUsage(3, 23, 31, 83), usage);
            Assert.Equal(history, await File.ReadAllBytesAsync(primary));
            Assert.Equal(5, backups.GetFiles().Length + root.GetFiles().Length);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    /// <summary>Distinguishes an empty category from a path occupied by an incompatible file or directory.</summary>
    [Fact]
    public async Task DistinguishesAbsentFilesFromAnIncompleteMeasurement()
    {
        var root = Directory.CreateTempSubdirectory("clipboardpal-usage-");
        try
        {
            Assert.Equal(new HistoryStorageUsage(0, 0, 0, 0), await HistoryStorageUsage.MeasureAsync(root.FullName));
            root.CreateSubdirectory("history.json");
            await File.WriteAllBytesAsync(Path.Combine(root.FullName, "backups"), [1]);

            Assert.Equal(new HistoryStorageUsage(null, 0, null, null), await HistoryStorageUsage.MeasureAsync(root.FullName));
            Assert.Equal(new HistoryStorageUsage(null, null, null, null),
                await HistoryStorageUsage.MeasureAsync(Path.Combine(root.FullName, "absent")));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    /// <summary>Measures the primary and recovery files using the same volume-specific lookup as history loading.</summary>
    [Fact]
    public async Task FixedFilesUseTheVolumeCasingRules()
    {
        var root = Directory.CreateTempSubdirectory("clipboardpal-usage-");
        try
        {
            var backups = root.CreateSubdirectory("backups");
            var primary = Path.Combine(root.FullName, "history.json");
            var recovery = Path.Combine(backups.FullName, "history-last-good.json");
            await File.WriteAllBytesAsync(Path.Combine(root.FullName, "HISTORY.JSON"), new byte[17]);
            await File.WriteAllBytesAsync(Path.Combine(backups.FullName, "HISTORY-LAST-GOOD.JSON"), new byte[29]);

            var measured = await HistoryStorageUsage.MeasureAsync(root.FullName);

            Assert.Equal(new HistoryStorageUsage(File.Exists(primary) ? 17 : 0, 0, File.Exists(recovery) ? 29 : 0, 0), measured);
            await File.WriteAllBytesAsync(primary, new byte[19]);
            await File.WriteAllBytesAsync(recovery, new byte[31]);
            Assert.Equal(new HistoryStorageUsage(19, 0, 31, 0), await HistoryStorageUsage.MeasureAsync(root.FullName));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    /// <summary>Rejects linked files and directories, including a linked profile root.</summary>
    [SymbolicLinksFact]
    public async Task DoesNotMeasureSymbolicLinkTargets()
    {
        var fixture = Directory.CreateTempSubdirectory("clipboardpal-usage-");
        try
        {
            var profile = fixture.CreateSubdirectory("profile");
            var outside = fixture.CreateSubdirectory("outside");
            var images = profile.CreateSubdirectory("images");
            var outsideFile = Path.Combine(outside.FullName, "outside.png");
            await File.WriteAllBytesAsync(outsideFile, new byte[67]);
            await File.WriteAllBytesAsync(Path.Combine(outside.FullName, "history.json"), new byte[71]);
            File.CreateSymbolicLink(Path.Combine(images.FullName, "linked.png"), outsideFile);
            File.CreateSymbolicLink(Path.Combine(profile.FullName, "history.json"), Path.Combine(outside.FullName, "missing.json"));
            Directory.CreateSymbolicLink(Path.Combine(profile.FullName, "backups"), outside.FullName);
            var linkedProfile = Path.Combine(fixture.FullName, "linked-profile");
            Directory.CreateSymbolicLink(linkedProfile, outside.FullName);

            var unknown = new HistoryStorageUsage(null, null, null, null);
            Assert.Equal(unknown, await HistoryStorageUsage.MeasureAsync(profile.FullName));
            Assert.Equal(unknown, await HistoryStorageUsage.MeasureAsync(linkedProfile + Path.DirectorySeparatorChar));
            Assert.Equal(67, new FileInfo(outsideFile).Length);
        }
        finally
        {
            fixture.Delete(recursive: true);
        }
    }

    /// <summary>Honors a cancelled request before attempting to open a profile.</summary>
    [Fact]
    public async Task CancelledMeasurementHasNoResult()
    {
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            HistoryStorageUsage.MeasureAsync("unused-profile", new CancellationToken(canceled: true)));
    }

    /// <summary>Reads the number of hidden entries from the loaded snapshot and clears it when a later load fails.</summary>
    [Fact]
    public async Task HiddenImagesCountIsPublishedOnlyForAReadableSnapshot()
    {
        Assert.Equal(Environment.GetEnvironmentVariable("CLIPBOARDPAL_DATA_DIR"), AppDataPaths.Root);
        var store = new HistoryStore();
        var primary = AppDataPaths.HistoryFile;
        var recovery = Path.Combine(AppDataPaths.BackupsDirectory, "history-last-good.json");
        var oldPrimary = File.Exists(primary) ? await File.ReadAllBytesAsync(primary) : null;
        var oldRecovery = File.Exists(recovery) ? await File.ReadAllBytesAsync(recovery) : null;
        var image = store.NewImagePath();
        try
        {
            var clips = new List<ClipItem>
            {
                new() { Type = ClipItemType.Image, ImagePath = image },
                new() { Text = "synthetic clip" }
            };
            Assert.Null(store.UnavailableImageCountAtLoad);
            await File.WriteAllBytesAsync(primary, JsonSerializer.SerializeToUtf8Bytes(clips, AppJson.HistoryType));
            Assert.Single(await store.LoadAsync());
            Assert.Equal(1, store.UnavailableImageCountAtLoad);

            await File.WriteAllBytesAsync(image, [1]);
            Assert.Equal(1, store.UnavailableImageCountAtLoad);
            Assert.Equal(2, (await store.LoadAsync()).Count);
            Assert.Equal(0, store.UnavailableImageCountAtLoad);

            await File.WriteAllTextAsync(primary, "{");
            await File.WriteAllTextAsync(recovery, "{");
            Assert.Empty(await store.LoadAsync());
            Assert.Null(store.UnavailableImageCountAtLoad);
        }
        finally
        {
            File.Delete(image);
            await RestoreFixtureFileAsync(primary, oldPrimary);
            await RestoreFixtureFileAsync(recovery, oldRecovery);
        }
    }

    /// <summary>Restores a file of the shared test profile to its pre-test state.</summary>
    private static async Task RestoreFixtureFileAsync(string path, byte[]? original)
    {
        if (original is null)
        {
            File.Delete(path);
        }
        else
        {
            await File.WriteAllBytesAsync(path, original);
        }
    }

    private sealed class SymbolicLinksFactAttribute : FactAttribute
    {
        /// <summary>Runs where creating symbolic links needs no special test-machine privileges.</summary>
        public SymbolicLinksFactAttribute()
        {
            if (OperatingSystem.IsWindows())
            {
                Skip = "Creating symbolic links on Windows can require additional privileges.";
            }
        }
    }
}
