using System.Buffers.Binary;
using System.Text.Json;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;

namespace ClipboardPal.Tests;

public sealed partial class HistoryArchiveTests
{
    private string ListsFile => Path.Combine(Source, ClipListStore.FileName);
    private string RestoredListsFile => Path.Combine(Restored, ClipListStore.FileName);

    /// <summary>Keeps version 1 for profiles without list definitions and restores without a sidecar.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProfileWithoutListsExportsAsVersionOne(bool hasEmptySidecar)
    {
        Directory.CreateDirectory(Source);
        if (hasEmptySidecar)
        {
            await File.WriteAllBytesAsync(ListsFile, ClipListStore.Encode([]));
        }

        await HistoryArchive.ExportAsync(Source, Archive);
        Assert.Equal(1, (await File.ReadAllBytesAsync(Archive))[8]);
        await HistoryArchive.RestoreAsync(Archive, Restored);
        Assert.False(File.Exists(RestoredListsFile));
        AssertNoStaging();
    }

    /// <summary>Restores version 1 framing produced without the current exporter.</summary>
    [Fact]
    public async Task LegacyArchiveRestoresWithoutLists()
    {
        await using (var stream = File.Create(Archive))
        {
            await stream.WriteAsync("CPALHIST\x01"u8.ToArray());
            await AppendRecordAsync(stream, "[]"u8.ToArray());
        }

        Assert.Equal(new HistoryArchiveSummary(0, 0), await HistoryArchive.RestoreAsync(Archive, Restored));
        Assert.Equal("[]", await File.ReadAllTextAsync(Path.Combine(Restored, "history.json")));
        Assert.False(File.Exists(RestoredListsFile));
        AssertNoStaging();
    }

    /// <summary>Preserves both list kinds, ordered memberships, named empty lists, trash, and exact valid sidecar bytes.</summary>
    [Fact]
    public async Task VersionTwoRoundTripsListMetadataAndPictures()
    {
        Directory.CreateDirectory(Images);
        var image = new ClipItem { Type = ClipItemType.Image, ImagePath = Path.Combine(Images, "picture.png") };
        var trash = new ClipItem { Text = "synthetic trash", IsInTrash = true, TrashedAt = DateTime.UtcNow };
        await File.WriteAllBytesAsync(image.ImagePath!, FirstPng);
        await WriteClipsAsync(image, trash);
        ClipList[] lists =
        [
            new(Guid.NewGuid(), "Reference", ClipListKind.Collection, [image.Id]),
            new(Guid.NewGuid(), "Review", ClipListKind.Queue, [trash.Id, image.Id]),
            new(Guid.NewGuid(), "Later", ClipListKind.Collection, [])
        ];
        byte[] sourceLists = [.. " \n"u8, .. ClipListStore.Encode(lists), .. "\n"u8];
        await File.WriteAllBytesAsync(ListsFile, sourceLists);

        Assert.Equal(new HistoryArchiveSummary(2, 1), await HistoryArchive.ExportAsync(Source, Archive));
        var archive = await File.ReadAllBytesAsync(Archive);
        Assert.Equal(2, archive[8]);
        Assert.Equal(sourceLists, await File.ReadAllBytesAsync(ListsFile));
        Directory.Move(Source, Path.Combine(_fixture.FullName, "previous-location"));

        Assert.Equal(new HistoryArchiveSummary(2, 1), await HistoryArchive.RestoreAsync(Archive, Restored));
        Assert.Equal(sourceLists, await File.ReadAllBytesAsync(RestoredListsFile));
        Assert.Equal(FirstPng, await File.ReadAllBytesAsync(Path.Combine(Restored, "images", "000000.png")));
        var repeat = Archive + ".repeat";
        await HistoryArchive.ExportAsync(Restored, repeat);
        Assert.Equal(archive, await File.ReadAllBytesAsync(repeat));
        AssertNoStaging();
    }

    /// <summary>Restores independent default and named queue positions, including a trashed clip's saved references.</summary>
    [Fact]
    public async Task VersionTwoRestoresIndependentQueueOrdersAndTrashMemberships()
    {
        Directory.CreateDirectory(Source);
        var first = new ClipItem { Text = "synthetic first", IsQueued = true, QueuePosition = 11 };
        var second = new ClipItem { Text = "synthetic second", IsQueued = true, QueuePosition = 4 };
        var trash = new ClipItem { Text = "synthetic trash", IsInTrash = true, TrashedAt = DateTime.UtcNow };
        await WriteClipsAsync(first, second, trash);
        ClipList[] lists =
        [
            new(Guid.NewGuid(), "A", ClipListKind.Queue, [first.Id, trash.Id, second.Id]),
            new(Guid.NewGuid(), "B", ClipListKind.Queue, [trash.Id, second.Id, first.Id]),
            new(Guid.NewGuid(), "Reference", ClipListKind.Collection, [trash.Id, first.Id])
        ];
        await File.WriteAllBytesAsync(ListsFile, ClipListStore.Encode(lists));

        Assert.Equal(new HistoryArchiveSummary(3, 0), await HistoryArchive.ExportAsync(Source, Archive));
        Assert.Equal(2, (await File.ReadAllBytesAsync(Archive))[8]);
        Directory.Move(Source, Path.Combine(_fixture.FullName, "previous-location"));
        Assert.Equal(new HistoryArchiveSummary(3, 0), await HistoryArchive.RestoreAsync(Archive, Restored));

        var history = HistoryStore.Parse(await File.ReadAllBytesAsync(Path.Combine(Restored, "history.json")));
        var restoredTrash = Assert.Single(history.Items, item => item.IsInTrash);
        Assert.Equal(trash.Id, restoredTrash.Id);
        var defaultQueue = new ClipQueueService();
        defaultQueue.Restore(ClipQueueService.InStoredOrder(history.Items));
        Assert.Equal(new[] { second.Id, first.Id }, defaultQueue.Items.Select(item => item.Id));
        Assert.Equal(new long?[] { 4, 11 }, defaultQueue.Items.Select(item => item.QueuePosition));

        var restored = await new ClipListStore(RestoredListsFile).LoadAsync();
        Assert.Equal(ClipListStatus.Success, restored.Status);
        Assert.Equal(lists.Select(list => (list.Id, list.Name, list.Kind)),
            restored.Lists.Select(list => (list.Id, list.Name, list.Kind)));
        Assert.Equal(new[] { first.Id, restoredTrash.Id, second.Id }, restored.Lists[0].ItemIds);
        Assert.Equal(new[] { restoredTrash.Id, second.Id, first.Id }, restored.Lists[1].ItemIds);
        Assert.Equal(new[] { restoredTrash.Id, first.Id }, restored.Lists[2].ItemIds);
        AssertNoStaging();
    }

    /// <summary>Omits stale memberships in the archive and keeps list definitions and surviving IDs in order.</summary>
    [Fact]
    public async Task StaleMembershipsAreRemovedOnlyFromTheArchive()
    {
        Directory.CreateDirectory(Source);
        var first = new ClipItem { Text = "synthetic first" };
        var last = new ClipItem { Text = "synthetic last", IsInTrash = true, TrashedAt = DateTime.UtcNow };
        var missing = Guid.NewGuid();
        await WriteClipsAsync(first, last);
        ClipList[] lists =
        [
            new(Guid.NewGuid(), "Review", ClipListKind.Queue, [last.Id, missing, first.Id]),
            new(Guid.NewGuid(), "Later", ClipListKind.Collection, [missing])
        ];
        var sourceLists = ClipListStore.Encode(lists);
        await File.WriteAllBytesAsync(ListsFile, sourceLists);

        var result = await HistoryArchive.ExportAsync(Source, Archive);
        Assert.Equal(2, result.OmittedMembershipCount);
        Assert.Equal(sourceLists, await File.ReadAllBytesAsync(ListsFile));
        await HistoryArchive.RestoreAsync(Archive, Restored);
        var restored = ClipListStore.Decode(await File.ReadAllBytesAsync(RestoredListsFile));
        Assert.Equal(lists.Select(list => (list.Id, list.Name, list.Kind)),
            restored.Select(list => (list.Id, list.Name, list.Kind)));
        Assert.Equal(new[] { last.Id, first.Id }, restored[0].ItemIds);
        Assert.Empty(restored[1].ItemIds);
        AssertNoStaging();
    }

    /// <summary>Distinguishes a new profile with an empty list from missing primary history with saved memberships.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissingPrimaryIsOnlyAllowedWithoutMemberships(bool hasMemberships)
    {
        Directory.CreateDirectory(Source);
        var original = ClipListStore.Encode(
            [new ClipList(Guid.NewGuid(), "Later", ClipListKind.Collection, hasMemberships ? [Guid.NewGuid()] : [])]);
        await File.WriteAllBytesAsync(ListsFile, original);

        if (hasMemberships)
        {
            await Assert.ThrowsAsync<IOException>(() => HistoryArchive.ExportAsync(Source, Archive));
            Assert.False(File.Exists(Archive));
        }
        else
        {
            await HistoryArchive.ExportAsync(Source, Archive);
            await HistoryArchive.RestoreAsync(Archive, Restored);
            Assert.Equal(original, await File.ReadAllBytesAsync(RestoredListsFile));
        }
        Assert.Equal(original, await File.ReadAllBytesAsync(ListsFile));
        AssertNoStaging();
    }

    /// <summary>Rejects corrupt list metadata and missing pictures without publishing an incomplete archive.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InvalidProfileListsOrMissingPictureStopExport(bool missingPicture)
    {
        Directory.CreateDirectory(Images);
        var image = new ClipItem { Type = ClipItemType.Image, ImagePath = Path.Combine(Images, "picture.png") };
        await WriteClipsAsync(image);
        var lists = missingPicture
            ? ClipListStore.Encode([new ClipList(Guid.NewGuid(), "Later", ClipListKind.Collection, [image.Id])])
            : "{}"u8.ToArray();
        await File.WriteAllBytesAsync(ListsFile, lists);
        if (!missingPicture)
        {
            await File.WriteAllBytesAsync(image.ImagePath!, FirstPng);
        }

        var error = await Record.ExceptionAsync(() => HistoryArchive.ExportAsync(Source, Archive));
        Assert.True(error is IOException or InvalidDataException);
        Assert.Equal(lists, await File.ReadAllBytesAsync(ListsFile));
        Assert.False(File.Exists(Archive));
        AssertNoStaging();
    }

    /// <summary>Rejects malformed list framing and internally checksummed list data with invalid relationships.</summary>
    [Theory]
    [InlineData("size")]
    [InlineData("checksum")]
    [InlineData("json")]
    [InlineData("empty")]
    [InlineData("missing-clip")]
    [InlineData("duplicate-membership")]
    public async Task InvalidVersionTwoListRecordStopsRestore(string failure)
    {
        var clip = new ClipItem { Text = "synthetic history" };
        var itemId = failure == "missing-clip" ? Guid.NewGuid() : clip.Id;
        var list = new ClipList(Guid.NewGuid(), "Later", ClipListKind.Queue, [itemId]);
        var payload = failure switch
        {
            "json" => "{}"u8.ToArray(),
            "empty" => ClipListStore.Encode([]),
            "duplicate-membership" => JsonSerializer.SerializeToUtf8Bytes(new
            {
                Version = 1,
                Lists = new[] { new { list.Id, list.Name, Kind = "Queue", ItemIds = new[] { itemId, itemId } } }
            }),
            _ => ClipListStore.Encode([list])
        };
        var history = JsonSerializer.SerializeToUtf8Bytes(new List<ClipItem> { clip }, AppJson.HistoryType);
        await using (var stream = File.Create(Archive))
        {
            await stream.WriteAsync("CPALHIST\x02"u8.ToArray());
            await AppendRecordAsync(stream, history);
            await AppendRecordAsync(stream, payload);
        }
        var bytes = await File.ReadAllBytesAsync(Archive);
        if (failure == "size")
        {
            const int recordOverhead = sizeof(int) + 32;
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(9 + history.Length + recordOverhead),
                ClipListStore.MaxFileLength + 1);
        }
        else if (failure == "checksum")
        {
            bytes[^1] ^= 0x80;
        }
        await File.WriteAllBytesAsync(Archive, bytes);

        await Assert.ThrowsAsync<InvalidDataException>(() => HistoryArchive.RestoreAsync(Archive, Restored));
        Assert.False(Directory.Exists(Restored));
        AssertNoStaging();
    }

    /// <summary>Detects addition, removal, or replacement of list metadata during export.</summary>
    [Theory]
    [InlineData("added")]
    [InlineData("removed")]
    [InlineData("replaced")]
    public async Task ChangingProfileListsDuringExportDiscardsStage(string change)
    {
        Directory.CreateDirectory(Images);
        var image = new ClipItem { Type = ClipItemType.Image, ImagePath = Path.Combine(Images, "picture.png") };
        await WriteClipsAsync(image);
        await File.WriteAllBytesAsync(image.ImagePath!, FirstPng);
        var list = new ClipList(Guid.NewGuid(), "Before", ClipListKind.Collection, [image.Id]);
        if (change != "added")
        {
            await File.WriteAllBytesAsync(ListsFile, ClipListStore.Encode([list]));
        }

        await Assert.ThrowsAsync<IOException>(() => HistoryArchive.ExportAsync(Source, Archive, validateImage: (_, _) =>
        {
            if (change == "removed")
            {
                File.Delete(ListsFile);
            }
            else
            {
                File.WriteAllBytes(ListsFile, ClipListStore.Encode([list with { Name = "After" }]));
            }
        }));
        Assert.False(File.Exists(Archive));
        AssertNoStaging();
    }

    /// <summary>Removes unpublished version 2 staging files when an image validation callback cancels the transfer.</summary>
    [Fact]
    public async Task CancellationDiscardsVersionTwoStages()
    {
        Directory.CreateDirectory(Images);
        var image = new ClipItem { Type = ClipItemType.Image, ImagePath = Path.Combine(Images, "picture.png") };
        await WriteClipsAsync(image);
        await File.WriteAllBytesAsync(image.ImagePath!, FirstPng);
        await File.WriteAllBytesAsync(ListsFile,
            ClipListStore.Encode([new ClipList(Guid.NewGuid(), "Later", ClipListKind.Collection, [image.Id])]));

        using var exportCancellation = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => HistoryArchive.ExportAsync(
            Source, Archive, exportCancellation.Token, (_, _) => exportCancellation.Cancel()));
        Assert.False(File.Exists(Archive));
        AssertNoStaging();

        await HistoryArchive.ExportAsync(Source, Archive);
        using var restoreCancellation = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => HistoryArchive.RestoreAsync(
            Archive, Restored, restoreCancellation.Token, (_, _) => restoreCancellation.Cancel()));
        Assert.False(Directory.Exists(Restored));
        AssertNoStaging();
    }

    /// <summary>Writes synthetic clips in the normal history schema.</summary>
    private Task WriteClipsAsync(params ClipItem[] clips) =>
        File.WriteAllBytesAsync(HistoryFile, JsonSerializer.SerializeToUtf8Bytes(clips.ToList(), AppJson.HistoryType));
}
