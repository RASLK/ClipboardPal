using System.Security.Cryptography;
using System.Text;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;

namespace ClipboardPal.Tests;

public sealed partial class HistoryArchiveTests
{
    private const string FixturePassword = "Synthetic backup input 端末";

    /// <summary>Restores an encrypted version 2 payload across frame boundaries with ordered queues and decoded images.</summary>
    [Fact]
    public async Task ProtectedRoundTripPreservesQueuesImagesAndPrivateStage()
    {
        Directory.CreateDirectory(Images);
        var text = new ClipItem { Text = new string('a', 130_000), IsQueued = true, QueuePosition = 3 };
        var image = new ClipItem
        {
            Type = ClipItemType.Image, ImagePath = Path.Combine(Images, "original.png"),
            IsQueued = true, QueuePosition = 1, OcrText = "synthetic recognized text"
        };
        var trash = new ClipItem { Text = "synthetic trash", IsInTrash = true, TrashedAt = DateTime.UtcNow };
        await File.WriteAllBytesAsync(image.ImagePath, FirstPng);
        await WriteClipsAsync(text, image, trash);
        var lists = ClipListStore.Encode([
            new ClipList(
                Id: Guid.NewGuid(),
                Name: "Queue",
                Kind: ClipListKind.Queue,
                ItemIds: [trash.Id, text.Id, image.Id]),
            new ClipList(
                Id: Guid.NewGuid(),
                Name: "Collection",
                Kind: ClipListKind.Collection,
                ItemIds: [image.Id, text.Id])]);
        await File.WriteAllBytesAsync(ListsFile, lists);

        var summary = new HistoryArchiveSummary(3, 1);
        Assert.Equal(summary, await HistoryArchive.ExportProtectedAsync(
            profileRoot: Source,
            archivePath: Archive,
            password: FixturePassword,
            validateImage: SettingsWindow.VerifyImagePixels));
        var envelope = await File.ReadAllBytesAsync(Archive);
        Assert.Equal(3, envelope[8]);
        Assert.DoesNotContain(image.OcrText!, Encoding.UTF8.GetString(envelope));
        Assert.DoesNotContain(FixturePassword, Encoding.UTF8.GetString(envelope));
        Assert.True(await HistoryArchive.IsPasswordProtectedAsync(Archive));
        Assert.Throws<InvalidDataException>(() => PasswordProtection.Unprotect(envelope, FixturePassword));
        await Assert.ThrowsAsync<InvalidDataException>(() => HistoryArchive.RestoreAsync(Archive, Restored));
        await Assert.ThrowsAnyAsync<CryptographicException>(() =>
            HistoryArchive.RestoreProtectedAsync(Archive, Restored, "other synthetic input"));
        Assert.False(Directory.Exists(Restored));
        AssertNoStaging();

        Assert.Equal(summary, await HistoryArchive.RestoreProtectedAsync(
            archivePath: Archive,
            newProfileRoot: Restored,
            password: FixturePassword,
            validateImage: SettingsWindow.VerifyImagePixels));
        var items = HistoryStore.Parse(await File.ReadAllBytesAsync(Path.Combine(Restored, "history.json"))).Items;
        Assert.Equal(new[] { image.Id, text.Id }, ClipQueueService.InStoredOrder(items).Select(item => item.Id));
        Assert.Equal(text.Text, items[0].Text);
        Assert.Equal(image.OcrText, items[1].OcrText);
        Assert.Equal(trash.TrashedAt, items[2].TrashedAt);
        Assert.Equal(lists, await File.ReadAllBytesAsync(RestoredListsFile));
        Assert.Equal(FirstPng, await File.ReadAllBytesAsync(Path.Combine(Restored, "images", "000000.png")));
        Assert.False((await ReadRestoredSettingsAsync()).ClipboardMonitoringEnabled);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
                File.GetUnixFileMode(Restored));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite,
                File.GetUnixFileMode(Path.Combine(Restored, "history.json")));
        }
        await Assert.ThrowsAsync<IOException>(() => HistoryArchive.RestoreProtectedAsync(Archive, Restored, FixturePassword));
        Assert.Equal(summary, await HistoryArchive.RestoreProtectedAsync(Archive, Restored + "-reopened", FixturePassword));
        Assert.Equal(envelope, await File.ReadAllBytesAsync(Archive));
        AssertNoStaging();
    }

    /// <summary>Rejects changed framing and block order before the destination is published.</summary>
    /// <param name="mutation">Envelope corruption applied before attempting restore</param>
    [Theory]
    [InlineData("salt")]
    [InlineData("swap")]
    [InlineData("truncate")]
    [InlineData("append")]
    [InlineData("last tag")]
    public async Task ProtectedRestoreRejectsChangedEnvelope(string mutation)
    {
        Directory.CreateDirectory(Source);
        await WriteClipsAsync(new ClipItem { Text = new string('x', 160_000) });
        await HistoryArchive.ExportProtectedAsync(Source, Archive, FixturePassword);
        var bytes = await File.ReadAllBytesAsync(Archive);
        switch (mutation)
        {
            case "salt":
                bytes[9] ^= 0x80;
                break;
            case "swap":
                const int start = 25;
                const int frame = 64 * 1024 + 16;
                var first = bytes.AsSpan(start, frame).ToArray();
                bytes.AsSpan(start + frame, frame).CopyTo(bytes.AsSpan(start));
                first.CopyTo(bytes.AsSpan(start + frame));
                break;
            case "truncate":
                bytes = bytes[..^1];
                break;
            case "append":
                bytes = [.. bytes, 0];
                break;
            default:
                bytes[^1] ^= 0x40;
                break;
        }
        await File.WriteAllBytesAsync(Archive, bytes);

        var error = await Record.ExceptionAsync(() => HistoryArchive.RestoreProtectedAsync(Archive, Restored, FixturePassword));
        Assert.True(error is CryptographicException or InvalidDataException or EndOfStreamException);
        Assert.False(Directory.Exists(Restored));
        AssertNoStaging();
    }

    /// <summary>Requires the empty terminal tag even when the last plaintext block is exactly full.</summary>
    [Fact]
    public async Task ProtectedRestoreAuthenticatesAnEmptyTerminalFrame()
    {
        const int block = 64 * 1024;
        Directory.CreateDirectory(Source);
        var clip = new ClipItem { Text = "synthetic" };
        await WriteClipsAsync(clip);
        var legacy = Archive + ".legacy";
        await HistoryArchive.ExportAsync(Source, legacy);
        clip.Text += new string('x', block - (int)new FileInfo(legacy).Length);
        await WriteClipsAsync(clip);
        await HistoryArchive.ExportProtectedAsync(Source, Archive, FixturePassword);
        var bytes = await File.ReadAllBytesAsync(Archive);
        Assert.Equal(25 + block + 16 + 16, bytes.Length);
        Assert.Equal(new HistoryArchiveSummary(1, 0),
            await HistoryArchive.RestoreProtectedAsync(Archive, Restored + "-valid", FixturePassword));

        bytes[^1] ^= 1;
        await File.WriteAllBytesAsync(Archive, bytes);
        await Assert.ThrowsAnyAsync<CryptographicException>(() =>
            HistoryArchive.RestoreProtectedAsync(Archive, Restored, FixturePassword));
        Assert.False(Directory.Exists(Restored));
        AssertNoStaging();
    }

    /// <summary>Cancellation during pixel checks discards output stages and leaves the archive available for retry.</summary>
    [Fact]
    public async Task ProtectedCancellationDiscardsArchiveAndRestoredProfileStages()
    {
        Directory.CreateDirectory(Images);
        var path = Path.Combine(Images, "original.png");
        await File.WriteAllBytesAsync(path, FirstPng);
        await WriteClipsAsync(new ClipItem { Type = ClipItemType.Image, ImagePath = path });
        using var exportCancel = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            HistoryArchive.ExportProtectedAsync(
                profileRoot: Source,
                archivePath: Archive,
                password: FixturePassword,
                cancellationToken: exportCancel.Token,
                validateImage: (_, _) =>
            {
                Assert.Single(_fixture.EnumerateFiles(".clipboardpal-*.tmp"));
                exportCancel.Cancel();
            }));
        Assert.False(File.Exists(Archive));
        AssertNoStaging();

        await HistoryArchive.ExportProtectedAsync(Source, Archive, FixturePassword);
        using var restoreCancel = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            HistoryArchive.RestoreProtectedAsync(
                archivePath: Archive,
                newProfileRoot: Restored,
                password: FixturePassword,
                cancellationToken: restoreCancel.Token,
                validateImage: (_, _) => restoreCancel.Cancel()));
        Assert.False(Directory.Exists(Restored));
        AssertNoStaging();
        Assert.Equal(new HistoryArchiveSummary(1, 1),
            await HistoryArchive.RestoreProtectedAsync(Archive, Restored, FixturePassword));
    }

    /// <summary>Rejects a downgraded or replaced input and a path with no parent directory.</summary>
    [Fact]
    public async Task ProtectedRestoreRefusesPlaintextAndUnavailableDestinations()
    {
        Directory.CreateDirectory(Source);
        await HistoryArchive.ExportAsync(Source, Archive);
        Assert.False(await HistoryArchive.IsPasswordProtectedAsync(Archive));
        await Assert.ThrowsAsync<InvalidDataException>(() => HistoryArchive.RestoreProtectedAsync(Archive, Restored, FixturePassword));
        var protectedFile = Archive + ".protected";
        await HistoryArchive.ExportProtectedAsync(Source, protectedFile, FixturePassword);
        await Assert.ThrowsAsync<IOException>(() =>
            HistoryArchive.RestoreProtectedAsync(protectedFile, Path.Combine(Restored, "missing-parent"), FixturePassword));
        Assert.False(Directory.Exists(Restored));
        AssertNoStaging();
    }
}
