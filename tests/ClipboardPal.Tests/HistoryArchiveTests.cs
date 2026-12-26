using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;

namespace ClipboardPal.Tests;

public sealed partial class HistoryArchiveTests : IDisposable
{
    private static readonly byte[] FirstPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAACklEQVR42mMAAQAABQABoIJXOQAAAABJRU5ErkJggg==");
    private static readonly byte[] SecondPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGMQMgn7DwAClAGcHVtGXwAAAABJRU5ErkJggg==");

    private readonly DirectoryInfo _fixture = Directory.CreateTempSubdirectory("clipboardpal-archive-tests-");
    private string Source => Path.Combine(_fixture.FullName, "source-profile");
    private string Images => Path.Combine(Source, "images");
    private string HistoryFile => Path.Combine(Source, "history.json");
    private string Archive => Path.Combine(_fixture.FullName, "copy.clipboardpal");
    private string Restored => Path.Combine(_fixture.FullName, "restored-profile");

    /// <summary>Restores an older envelope, all referenced PNGs, and clip state after the original is removed.</summary>
    [Fact]
    public async Task RoundTripPreservesHistoryAndRebasesSharedImages()
    {
        Directory.CreateDirectory(Images);
        var firstImage = Path.Combine(Images, "first.png");
        var secondImage = Path.Combine(Images, "second.png");
        await File.WriteAllBytesAsync(firstImage, FirstPng);
        await File.WriteAllBytesAsync(secondImage, SecondPng);
        await File.WriteAllBytesAsync(Path.Combine(Images, "unreferenced.png"), FirstPng);
        await File.WriteAllTextAsync(Path.Combine(Source, "settings.json"), """
            {"ClipboardMonitoringEnabled":true,"FetchLinkPreview":true,"ExcludedApps":"different-profile"}
            """);
        var json = $$"""
            {
              "schemaVersion":2,"futureEnvelope":{"tag":1},"Items":[
                {"Id":"11111111-1111-1111-1111-111111111111","Type":"text","Text":"example","IsQueued":true,"QueuePosition":1},
                {"Id":"22222222-2222-2222-2222-222222222222","Type":"image","ImagePath":{{JsonSerializer.Serialize(firstImage)}},
                 "Hash":"{{Convert.ToHexString(SHA256.HashData(FirstPng)).ToLowerInvariant()}}",
                 "OcrText":"recognized", "FullImageOcrText":"full picture", "IsQueued":true,"QueuePosition":0,"IsPinned":true,"futureItem":[2,3]},
                {"Id":"33333333-3333-3333-3333-333333333333","Type":1,"ImagePath":{{JsonSerializer.Serialize(secondImage)}},
                 "Hash":"earlier-fingerprint-format","IsInTrash":true,"TrashedAt":"2021-01-15T12:00:00Z"},
                {"Id":"44444444-4444-4444-4444-444444444444","Type":1,"ImagePath":{{JsonSerializer.Serialize(firstImage)}}}
              ]
            }
            """;
        await File.WriteAllTextAsync(HistoryFile, json, Encoding.Unicode);
        var original = await File.ReadAllBytesAsync(HistoryFile);

        Assert.Equal(new HistoryArchiveSummary(4, 2), await HistoryArchive.ExportAsync(Source, Archive));
        Assert.Equal(original, await File.ReadAllBytesAsync(HistoryFile));
        Assert.DoesNotContain("source-profile", Encoding.UTF8.GetString(await File.ReadAllBytesAsync(Archive)));
        Directory.Move(Source, Path.Combine(_fixture.FullName, "previous-location"));

        Assert.Equal(new HistoryArchiveSummary(4, 2), await HistoryArchive.RestoreAsync(Archive, Restored));
        using var document = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Restored, "history.json")));
        var root = document.RootElement;
        Assert.Equal(2, root.GetProperty("schemaVersion").GetInt32());
        Assert.Equal(1, root.GetProperty("futureEnvelope").GetProperty("tag").GetInt32());
        var items = root.GetProperty("Items");
        Assert.Equal(3, items[1].GetProperty("futureItem")[1].GetInt32());
        var history = items.Deserialize(AppJson.HistoryType)!;
        Assert.Equal(new[] { '1', '2', '3', '4' }, history.Select(item => item.Id.ToString()[0]));
        Assert.Equal("example", history[0].Text);
        Assert.Equal(new long?[] { 1, 0, null, null }, history.Select(item => item.QueuePosition));
        Assert.True(history[0].IsQueued);
        Assert.True(history[1].IsPinned);
        Assert.Equal("recognized", history[1].OcrText);
        Assert.Equal("full picture", history[1].FullImageOcrText);
        Assert.True(history[2].IsInTrash);
        Assert.Equal(new DateTime(2021, 1, 15, 12, 0, 0, DateTimeKind.Utc), history[2].TrashedAt);
        Assert.Equal("earlier-fingerprint-format", history[2].Hash);
        Assert.Equal(history[1].ImagePath, history[3].ImagePath);
        Assert.Equal(Path.Combine(Restored, "images", "000000.png"), history[1].ImagePath);
        Assert.Equal(FirstPng, await File.ReadAllBytesAsync(history[1].ImagePath!));
        Assert.Equal(SecondPng, await File.ReadAllBytesAsync(history[2].ImagePath!));
        Assert.Equal(2, Directory.GetFiles(Path.Combine(Restored, "images")).Length);
        var settings = await ReadRestoredSettingsAsync();
        Assert.False(settings.ClipboardMonitoringEnabled);
        Assert.False(settings.FetchLinkPreview);
        Assert.False(settings.SkipTrash);
        Assert.Empty(settings.ExcludedApps);
        Assert.Equal(DateTime.MaxValue, settings.RestoredTrashReviewUntilUtc);
        AssertNoStaging();
    }

    /// <summary>Distinguishes a new profile from one whose primary is missing while recovery data survives.</summary>
    [Fact]
    public async Task EmptyProfileRoundTripsButMissingPrimaryWithRecoveryFails()
    {
        Directory.CreateDirectory(Source);
        Assert.Equal(new HistoryArchiveSummary(0, 0), await HistoryArchive.ExportAsync(Source, Archive));
        Assert.Equal(new HistoryArchiveSummary(0, 0), await HistoryArchive.RestoreAsync(Archive, Restored));
        Assert.Equal("[]", await File.ReadAllTextAsync(Path.Combine(Restored, "history.json")));
        Assert.Null((await ReadRestoredSettingsAsync()).RestoredTrashReviewUntilUtc);

        var recovery = Path.Combine(Directory.CreateDirectory(Path.Combine(Source, "backups")).FullName, "history-last-good.json");
        await File.WriteAllTextAsync(recovery, "[]");
        var secondArchive = Archive + ".new";
        await Assert.ThrowsAsync<IOException>(() => HistoryArchive.ExportAsync(Source, secondArchive));
        Assert.False(File.Exists(secondArchive));
        Assert.Equal("[]", await File.ReadAllTextAsync(recovery));
        AssertNoStaging();
    }

    /// <summary>Keeps capacity for the restored active set and subsequent captures above the ordinary profile default.</summary>
    [Fact]
    public async Task RestoredProfileHasCapacityAboveTheOrdinaryDefault()
    {
        Directory.CreateDirectory(Source);
        var original = Enumerable.Range(0, 501).Select(index => new ClipItem { Text = $"example {index}" }).ToList();
        await File.WriteAllTextAsync(HistoryFile, JsonSerializer.Serialize(original, AppJson.HistoryType));

        await HistoryArchive.ExportAsync(Source, Archive);
        Assert.Equal(new HistoryArchiveSummary(501, 0), await HistoryArchive.RestoreAsync(Archive, Restored));

        var settings = await ReadRestoredSettingsAsync();
        Assert.True(settings.MaxHistoryItems > original.Count);
        Assert.Equal(HistoryRetention.Forever, settings.HistoryRetention);
        Assert.False(settings.SkipTrash);
        var restored = JsonSerializer.Deserialize(await File.ReadAllTextAsync(Path.Combine(Restored, "history.json")),
            AppJson.HistoryType);
        Assert.Equal(original.Select(item => item.Id), restored!.Select(item => item.Id));
        AssertNoStaging();
    }

    /// <summary>Rejects missing, external and malformed PNGs without publishing a partial export.</summary>
    [Theory]
    [InlineData("missing")]
    [InlineData("external")]
    [InlineData("bad-header")]
    public async Task ImageFailureLeavesNoArchiveOrStage(string failure)
    {
        Directory.CreateDirectory(Images);
        var first = Path.Combine(Images, "first.png");
        await File.WriteAllBytesAsync(first, FirstPng);
        var second = Path.Combine(failure == "external" ? _fixture.FullName : Images, "second.png");
        if (failure != "missing")
        {
            await File.WriteAllBytesAsync(second, failure == "bad-header" ? new byte[FirstPng.Length] : SecondPng);
        }
        await WriteHistoryAsync(first, second);
        var before = await File.ReadAllBytesAsync(HistoryFile);

        var error = await Record.ExceptionAsync(() => HistoryArchive.ExportAsync(Source, Archive));

        Assert.True(error is IOException or InvalidDataException);
        Assert.Equal(before, await File.ReadAllBytesAsync(HistoryFile));
        Assert.Equal(FirstPng, await File.ReadAllBytesAsync(first));
        Assert.False(File.Exists(Archive));
        AssertNoStaging();
    }

    /// <summary>Checks PNG framing and historical byte equality independently of the archive's own checksum.</summary>
    [Theory]
    [InlineData("header-only")]
    [InlineData("missing-end")]
    [InlineData("crc")]
    [InlineData("chunk-size")]
    [InlineData("changed-image")]
    public async Task ExportAndRestoreRejectBrokenOrReplacedPng(string failure)
    {
        var png = FirstPng.ToArray();
        var firstHash = Convert.ToHexString(SHA256.HashData(png));
        switch (failure)
        {
            case "header-only": png = png[..33]; break;
            case "missing-end": png = [.. png[..33], .. PngChunk("tEXt"u8, "Sample\0value"u8), .. png[33..^12]]; break;
            case "crc": png[^13] ^= 0x80; break;
            case "chunk-size": BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(33), uint.MaxValue); break;
            case "changed-image": png = SecondPng; break;
        }
        Directory.CreateDirectory(Images);
        var source = Path.Combine(Images, "first.png");
        await File.WriteAllBytesAsync(source, png);
        var clip = new ClipItem
        {
            Type = ClipItemType.Image,
            Hash = failure == "changed-image" ? firstHash : string.Empty,
            ImagePath = source
        };
        var primary = JsonSerializer.Serialize(new List<ClipItem> { clip }, AppJson.HistoryType);
        await File.WriteAllTextAsync(HistoryFile, primary);

        await Assert.ThrowsAsync<InvalidDataException>(() => HistoryArchive.ExportAsync(Source, Archive));
        Assert.False(File.Exists(Archive));
        Assert.Equal(primary, await File.ReadAllTextAsync(HistoryFile));
        Assert.Equal(png, await File.ReadAllBytesAsync(source));
        AssertNoStaging();

        clip.ImagePath = "images/000000.png";
        await WriteSingleImageArchiveAsync(clip, png);
        await Assert.ThrowsAsync<InvalidDataException>(() => HistoryArchive.RestoreAsync(Archive, Restored));
        Assert.False(Directory.Exists(Restored));
        AssertNoStaging();
    }

    /// <summary>Rejects correct checksums around a valid empty zlib stream with no scanline for the declared pixel.</summary>
    [Fact]
    public async Task DesktopTransferDecodesPixelsBeforePublishingEitherDestination()
    {
        using var valid = new MemoryStream(FirstPng, writable: false);
        SettingsWindow.VerifyImagePixels(valid, CancellationToken.None);
        Assert.True(valid.CanRead);
        byte[] emptyZlib = [0x78, 0x9c, 3, 0, 0, 0, 0, 1];
        byte[] broken = [.. FirstPng[..33], .. PngChunk("IDAT"u8, emptyZlib), .. FirstPng[^12..]];
        Directory.CreateDirectory(Images);
        var image = Path.Combine(Images, "broken.png");
        await File.WriteAllBytesAsync(image, broken);
        await WriteHistoryAsync(image);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            HistoryArchive.ExportAsync(Source, Archive, default, SettingsWindow.VerifyImagePixels));
        Assert.False(File.Exists(Archive));
        var clip = new ClipItem { Type = ClipItemType.Image, ImagePath = "images/000000.png" };
        await WriteSingleImageArchiveAsync(clip, broken);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            HistoryArchive.RestoreAsync(Archive, Restored, default, SettingsWindow.VerifyImagePixels));
        Assert.False(Directory.Exists(Restored));
        AssertNoStaging();
    }

    /// <summary>Preserves a real PNG whose IDAT is split and whose ancillary chunk crosses a transfer-buffer boundary.</summary>
    [Fact]
    public async Task FragmentedPngRoundTripsWithoutChangingItsBytes()
    {
        var ancillary = new byte[70_000];
        "Sample\0"u8.CopyTo(ancillary);
        ancillary.AsSpan(7).Fill((byte)'a');
        var png = new byte[][]
        {
            FirstPng[..33],
            PngChunk("tEXt"u8, ancillary),
            PngChunk("IDAT"u8, FirstPng.AsSpan(41, 2)),
            PngChunk("IDAT"u8, FirstPng.AsSpan(43, 8)),
            FirstPng[^12..]
        }.SelectMany(part => part).ToArray();
        Directory.CreateDirectory(Images);
        var source = Path.Combine(Images, "split.png");
        await File.WriteAllBytesAsync(source, png);
        await WriteHistoryAsync(source);

        await HistoryArchive.ExportAsync(Source, Archive);
        await HistoryArchive.RestoreAsync(Archive, Restored);

        Assert.Equal(png, await File.ReadAllBytesAsync(Path.Combine(Restored, "images", "000000.png")));
        var repeat = Archive + ".repeat";
        Assert.Equal(new HistoryArchiveSummary(1, 1), await HistoryArchive.ExportAsync(Restored, repeat));
        Assert.Equal(await File.ReadAllBytesAsync(Archive), await File.ReadAllBytesAsync(repeat));
        AssertNoStaging();
    }

    /// <summary>Rejects absolute path expansion beyond the size a later export can read.</summary>
    [Fact]
    public async Task RepeatedReferencesCannotExpandRestoredHistoryAboveTheReadLimit()
    {
        var parent = _fixture.FullName;
        for (var level = 0; level < 7; level++)
        {
            parent = Path.Combine(parent, new string('p', 100));
        }
        Directory.CreateDirectory(parent);
        var destination = Path.Combine(parent, "restored");
        using var portable = new MemoryStream();
        using (var json = new Utf8JsonWriter(portable))
        {
            json.WriteStartArray();
            for (var index = 0; index < 90_000; index++)
            {
                json.WriteStartObject();
                json.WriteString(nameof(ClipItem.Id), Guid.NewGuid());
                json.WriteString(nameof(ClipItem.Type), "image");
                json.WriteString(nameof(ClipItem.ImagePath), "images/000000.png");
                json.WriteEndObject();
            }
            json.WriteEndArray();
        }
        await using (var stream = File.Create(Archive))
        {
            await stream.WriteAsync("CPALHIST\x01"u8.ToArray());
            await AppendRecordAsync(stream, portable.ToArray());
            await AppendRecordAsync(stream, FirstPng);
        }

        await Assert.ThrowsAsync<InvalidDataException>(() => HistoryArchive.RestoreAsync(Archive, destination));
        Assert.False(Directory.Exists(destination));
        Assert.Empty(Directory.EnumerateFileSystemEntries(parent));
    }

    /// <summary>Checks that additional image validation has a read-only stream and can prevent publication.</summary>
    [Fact]
    public async Task ImageValidatorRejectionAbortsBothOperations()
    {
        Directory.CreateDirectory(Images);
        var source = Path.Combine(Images, "first.png");
        await File.WriteAllBytesAsync(source, FirstPng);
        await WriteHistoryAsync(source);

        await Assert.ThrowsAsync<InvalidDataException>(() => HistoryArchive.ExportAsync(Source, Archive,
            validateImage: RejectPng));
        Assert.False(File.Exists(Archive));
        AssertNoStaging();

        await HistoryArchive.ExportAsync(Source, Archive);
        await Assert.ThrowsAsync<InvalidDataException>(() => HistoryArchive.RestoreAsync(Archive, Restored,
            validateImage: RejectPng));
        Assert.False(Directory.Exists(Restored));
        Assert.Equal(FirstPng, await File.ReadAllBytesAsync(source));
        AssertNoStaging();

        // Simulate a decoder rejecting a structurally valid PNG before publication.
        static void RejectPng(Stream stream, CancellationToken cancellationToken)
        {
            Assert.False(stream.CanWrite);
            Assert.Equal(0, stream.Position);
            Assert.Equal(FirstPng.Length, stream.Length);
            Assert.Equal(137, stream.ReadByte());
            cancellationToken.ThrowIfCancellationRequested();
            throw new InvalidDataException("Synthetic image validation failure.");
        }
    }

    /// <summary>Refuses symlinked history, clip lists, and pictures even when their targets have valid data.</summary>
    [SymbolicLinksTheory]
    [InlineData("image")]
    [InlineData("images")]
    [InlineData("primary")]
    [InlineData("lists")]
    public async Task ExportDoesNotFollowLinks(string linkedEntry)
    {
        Directory.CreateDirectory(Source);
        var original = Directory.CreateDirectory(Path.Combine(_fixture.FullName, "outside")).FullName;
        var image = Path.Combine(Images, "picture.png");
        var outsideImage = Path.Combine(original, "picture.png");
        await File.WriteAllBytesAsync(outsideImage, FirstPng);
        if (linkedEntry == "image")
        {
            Directory.CreateDirectory(Images);
            File.CreateSymbolicLink(image, outsideImage);
        }
        else if (linkedEntry == "images")
        {
            Directory.CreateSymbolicLink(Images, original);
        }
        await WriteHistoryAsync(image);
        if (linkedEntry == "primary")
        {
            var outsideHistory = Path.Combine(original, "history.json");
            File.Move(HistoryFile, outsideHistory);
            File.CreateSymbolicLink(HistoryFile, outsideHistory);
        }
        else if (linkedEntry == "lists")
        {
            Directory.CreateDirectory(Images);
            await File.WriteAllBytesAsync(image, FirstPng);
            var outsideLists = Path.Combine(original, ClipListStore.FileName);
            await File.WriteAllBytesAsync(outsideLists,
                ClipListStore.Encode([new ClipList(Guid.NewGuid(), "Later", ClipListKind.Collection, [])]));
            File.CreateSymbolicLink(ListsFile, outsideLists);
        }

        await Assert.ThrowsAsync<IOException>(() => HistoryArchive.ExportAsync(Source, Archive));
        Assert.Equal(FirstPng, await File.ReadAllBytesAsync(outsideImage));
        Assert.False(File.Exists(Archive));
        AssertNoStaging();
    }

    /// <summary>Rejects broken data, incorrect checksums, and unsupported or oversized framing.</summary>
    [Theory]
    [InlineData("truncated")]
    [InlineData("digest")]
    [InlineData("trailing")]
    [InlineData("version")]
    [InlineData("oversized")]
    public async Task RestoreRejectsCorruptArchiveAndDiscardsStage(string failure)
    {
        Directory.CreateDirectory(Images);
        var image = Path.Combine(Images, "first.png");
        await File.WriteAllBytesAsync(image, FirstPng);
        await WriteHistoryAsync(image);
        await HistoryArchive.ExportAsync(Source, Archive);
        var bytes = await File.ReadAllBytesAsync(Archive);
        switch (failure)
        {
            case "truncated": bytes = bytes[..^1]; break;
            case "digest": bytes[^1] ^= 0x80; break;
            case "trailing": bytes = [.. bytes, 42]; break;
            case "version": bytes[8] = 3; break;
            case "oversized": BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(9), int.MaxValue); break;
        }
        await File.WriteAllBytesAsync(Archive, bytes);

        await Assert.ThrowsAsync<InvalidDataException>(() => HistoryArchive.RestoreAsync(Archive, Restored));
        Assert.False(Directory.Exists(Restored));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(Archive));
        AssertNoStaging();
    }

    /// <summary>Rejects untrusted image references even when all written checksums are internally consistent.</summary>
    [Theory]
    [InlineData("images/../../outside.png")]
    [InlineData("/outside.png")]
    [InlineData("C:/outside.png")]
    [InlineData("images/000001.png")]
    public async Task RestoreNeverUsesPathsTakenFromTheArchive(string reference)
    {
        await WriteSingleImageArchiveAsync(new ClipItem { Type = ClipItemType.Image, ImagePath = reference }, FirstPng);

        await Assert.ThrowsAsync<InvalidDataException>(() => HistoryArchive.RestoreAsync(Archive, Restored));
        Assert.False(Directory.Exists(Restored));
        Assert.False(File.Exists(Path.Combine(_fixture.FullName, "outside.png")));
        AssertNoStaging();
    }

    /// <summary>Never replaces an existing archive or any profile at the chosen destination.</summary>
    [Fact]
    public async Task ExistingDestinationsAndCancellationAreSafe()
    {
        Directory.CreateDirectory(Source);
        await WriteHistoryAsync();
        await HistoryArchive.ExportAsync(Source, Archive);
        var archiveBefore = await File.ReadAllBytesAsync(Archive);
        await Assert.ThrowsAsync<IOException>(() => HistoryArchive.ExportAsync(Source, Archive));
        Assert.Equal(archiveBefore, await File.ReadAllBytesAsync(Archive));

        Directory.CreateDirectory(Restored);
        await Assert.ThrowsAsync<IOException>(() => HistoryArchive.RestoreAsync(Archive, Restored));
        var originalFile = Path.Combine(Restored, "history.json");
        await File.WriteAllTextAsync(originalFile, "original profile");
        await Assert.ThrowsAsync<IOException>(() => HistoryArchive.RestoreAsync(Archive, Restored));
        Assert.Equal("original profile", await File.ReadAllTextAsync(originalFile));

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var canceledArchive = Archive + ".canceled";
        var canceledProfile = Restored + "-canceled";
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            HistoryArchive.ExportAsync(Source, canceledArchive, cancellation.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            HistoryArchive.RestoreAsync(Archive, canceledProfile, cancellation.Token));
        Assert.False(File.Exists(canceledArchive));
        Assert.False(Directory.Exists(canceledProfile));
        AssertNoStaging();
    }

    /// <summary>Builds a synthetic primary history with exactly the supplied picture references.</summary>
    private Task WriteHistoryAsync(params string[] images) => File.WriteAllTextAsync(HistoryFile,
        JsonSerializer.Serialize(images.Select(image => new ClipItem { Type = ClipItemType.Image, ImagePath = image }).ToList(),
            AppJson.HistoryType));

    /// <summary>Reads generated preferences using the same JSON context as a newly opened profile.</summary>
    private async Task<AppSettings> ReadRestoredSettingsAsync() => JsonSerializer.Deserialize(
        await File.ReadAllBytesAsync(Path.Combine(Restored, "settings.json")), AppJson.SettingsType)!;

    /// <summary>Produces a PNG chunk with an independent bit-by-bit implementation of the format's checksum.</summary>
    private static byte[] PngChunk(ReadOnlySpan<byte> tag, ReadOnlySpan<byte> data)
    {
        var chunk = new byte[12 + data.Length];
        BinaryPrimitives.WriteInt32BigEndian(chunk, data.Length);
        tag.CopyTo(chunk.AsSpan(4));
        data.CopyTo(chunk.AsSpan(8));
        var crc = uint.MaxValue;
        foreach (var value in chunk.AsSpan(4, 4 + data.Length))
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) == 0 ? crc >> 1 : (crc >> 1) ^ 0xedb88320;
            }
        }
        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(8 + data.Length), ~crc);
        return chunk;
    }

    /// <summary>Builds a complete container for a deliberately chosen image and clip fixture.</summary>
    private async Task WriteSingleImageArchiveAsync(ClipItem clip, byte[] png)
    {
        await using var stream = File.Create(Archive);
        await stream.WriteAsync("CPALHIST\x01"u8.ToArray());
        await AppendRecordAsync(stream, JsonSerializer.SerializeToUtf8Bytes(new List<ClipItem> { clip }, AppJson.HistoryType));
        await AppendRecordAsync(stream, png);
    }

    /// <summary>Builds a valid frame around a payload devised independently of the exporter.</summary>
    private static async Task AppendRecordAsync(Stream stream, byte[] payload)
    {
        var length = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(length, payload.Length);
        await stream.WriteAsync(length);
        await stream.WriteAsync(payload);
        await stream.WriteAsync(SHA256.HashData(payload));
    }

    /// <summary>Checks that publication or rollback removed every sibling staging entry.</summary>
    private void AssertNoStaging() => Assert.Empty(_fixture.EnumerateFileSystemInfos(".clipboardpal-*.tmp"));

    /// <summary>Removes the isolated fixture and its synthetic content.</summary>
    public void Dispose() => _fixture.Delete(recursive: true);

    private sealed class SymbolicLinksTheoryAttribute : TheoryAttribute
    {
        /// <summary>Runs where creating symbolic links needs no special test-machine privileges.</summary>
        public SymbolicLinksTheoryAttribute()
        {
            if (OperatingSystem.IsWindows())
            {
                Skip = "Creating symbolic links on Windows can require additional privileges.";
            }
        }
    }
}
