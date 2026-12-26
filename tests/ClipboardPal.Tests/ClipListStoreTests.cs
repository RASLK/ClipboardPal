using System.Text;
using ClipboardPal.Core.Services;

namespace ClipboardPal.Tests;

public sealed class ClipListStoreTests : IDisposable
{
    private readonly DirectoryInfo _fixture = Directory.CreateTempSubdirectory("clipboardpal-list-tests-");
    private string ListPath => Path.Combine(_fixture.FullName, ClipListStore.FileName);

    /// <summary>Keeps list membership and queue order independent of the history file.</summary>
    [Fact]
    public async Task PersistsBothKindsWithoutWritingHistory()
    {
        var path = Path.Combine(_fixture.FullName, "history.json");
        var history = Encoding.UTF8.GetBytes("""{"items":[]}""");
        await File.WriteAllBytesAsync(path, history);
        var store = new ClipListStore(ListPath);
        var missing = await store.LoadAsync();
        Assert.Equal(ClipListStatus.Success, missing.Status);
        Assert.Empty(missing.Lists);
        Assert.False(File.Exists(ListPath));

        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var collection = new ClipList(Guid.NewGuid(), "Examples", ClipListKind.Collection, [first, second]);
        var queue = new ClipList(Guid.NewGuid(), "Review", ClipListKind.Queue, [second, first]);
        var changes = await Task.WhenAll(store.SaveAsync(null, collection), new ClipListStore(ListPath).SaveAsync(null, queue));
        Assert.All(changes, result => Assert.Equal(ClipListStatus.Success, result.Status));

        var restarted = new ClipListStore(ListPath);
        var result = await restarted.LoadAsync();
        Assert.Equal(ClipListStatus.Success, result.Status);
        Assert.Equal(collection.ItemIds, Assert.Single(result.Lists, list => list.Kind == ClipListKind.Collection).ItemIds);
        Assert.Equal(queue.ItemIds, Assert.Single(result.Lists, list => list.Kind == ClipListKind.Queue).ItemIds);
        Assert.Equal(history, await File.ReadAllBytesAsync(path));
        Assert.Equal(ClipListStatus.DuplicateName, (await restarted.SaveAsync(null,
            queue with { Id = Guid.NewGuid(), Name = "EXAMPLES" })).Status);
        Assert.Equal(ClipListStatus.Conflict, (await restarted.SaveAsync(null, collection with { Name = "Renamed" })).Status);
    }

    /// <summary>Compares membership by value and rejects stale updates and deletes from competing callers.</summary>
    [Fact]
    public async Task UpdatesRequireTheSameOrderedDefinition()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var initial = new ClipList(Guid.NewGuid(), "Review", ClipListKind.Queue, [first, second]);
        var store = new ClipListStore(ListPath);
        Assert.Equal(ClipListStatus.Success, (await store.SaveAsync(null, initial)).Status);

        var independent = new ClipListStore(ListPath);
        var reversed = initial with { ItemIds = new[] { second, first } };
        var shorter = initial with { ItemIds = new[] { first } };
        var results = await Task.WhenAll(store.SaveAsync(initial, reversed), independent.SaveAsync(initial, shorter));
        Assert.Single(results, result => result.Status == ClipListStatus.Success);
        Assert.Single(results, result => result.Status == ClipListStatus.Conflict);
        var saved = Assert.Single((await independent.LoadAsync()).Lists);
        Assert.Equal(ClipListStatus.Conflict, (await store.DeleteAsync(initial)).Status);

        var expected = saved with { ItemIds = saved.ItemIds.ToArray() };
        var edited = expected with { Name = "REVIEW" };
        Assert.Equal(ClipListStatus.Success, (await independent.SaveAsync(expected, edited)).Status);
        Assert.Equal(ClipListStatus.Conflict, (await store.DeleteAsync(expected)).Status);
        Assert.Equal(ClipListStatus.Success, (await independent.DeleteAsync(edited)).Status);
        Assert.Empty((await store.LoadAsync()).Lists);
        Assert.Single(_fixture.GetFiles());
    }

    /// <summary>Detaches mutable input arrays before scheduling a write.</summary>
    [Fact]
    public async Task CapturesMembershipAtSubmission()
    {
        var first = Guid.NewGuid();
        var members = new[] { first };
        var store = new ClipListStore(ListPath);
        var pending = store.SaveAsync(null, new ClipList(Guid.NewGuid(), "Examples", ClipListKind.Collection, members));
        members[0] = Guid.Empty;

        var result = await pending;
        Assert.Equal(ClipListStatus.Success, result.Status);
        Assert.Equal(first, Assert.Single(Assert.Single(result.Lists).ItemIds));
        Assert.Equal(first, Assert.Single(Assert.Single((await store.LoadAsync()).Lists).ItemIds));
    }

    /// <summary>Rejects corrupt, ambiguous and newer files and preserves their exact bytes.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{\"Version\":2,\"Lists\":[]}")]
    [InlineData("{\"Version\":1,\"Lists\":[],\"Extra\":true}")]
    [InlineData("{\"Version\":1,\"Lists\":[],\"Lists\":[]}")]
    [InlineData("{\"Version\":1,\"Lists\":null}")]
    [InlineData("{\"Version\":1,\"Lists\":[null]}")]
    [InlineData("{\"Version\":1,\"Lists\":[{\"Id\":\"95202731-1637-44b3-bfaf-9b6972bcccce\",\"Name\":\"Review\",\"Kind\":1,\"ItemIds\":[]}]}")]
    [InlineData("{\"Version\":1,\"Lists\":[{\"Id\":\"95202731-1637-44b3-bfaf-9b6972bcccce\",\"Name\":\"Review\",\"Kind\":\"FutureKind\",\"ItemIds\":[]}]}")]
    [InlineData("{\"Version\":1,\"Lists\":[{\"Id\":\"95202731-1637-44b3-bfaf-9b6972bcccce\",\"Name\":\"Review\",\"Kind\":\"Queue\",\"ItemIds\":[],\"Extra\":true}]}")]
    [InlineData("{\"Version\":1,\"Lists\":[{\"Id\":\"95202731-1637-44b3-bfaf-9b6972bcccce\",\"Name\":\"Review\",\"Kind\":\"Queue\"}]}")]
    public async Task PreservesUnreadableLists(string json) =>
        await AssertUnavailableAsync(Encoding.UTF8.GetBytes(json));

    /// <summary>Rejects oversized content and invalid byte sequences.</summary>
    [Fact]
    public async Task RejectsByteLimitAndMalformedUtf8()
    {
        await AssertUnavailableAsync(new byte[ClipListStore.MaxFileLength + 1]);
        await AssertUnavailableAsync([0xC0, 0x80]);
    }

    /// <summary>Rejects invalid names, empty identities and duplicate members without a write.</summary>
    [Fact]
    public async Task RejectsInvalidDefinitionsAndValidatesNames()
    {
        var store = new ClipListStore(ListPath);
        var id = Guid.NewGuid();
        var entry = new ClipList(Guid.NewGuid(), "Examples", ClipListKind.Collection, [id]);
        var invalid = new[]
        {
            entry with { Name = "" },
            entry with { Name = " Leading" },
            entry with { Name = "Control\u0001" },
            entry with { Name = "\uD800" },
            entry with { Name = new string('a', ClipListStore.MaxNameLength + 1) },
            entry with { Id = Guid.Empty },
            entry with { Kind = (ClipListKind)42 },
            entry with { ItemIds = new[] { Guid.Empty } },
            entry with { ItemIds = new[] { id, id } },
            entry with { ItemIds = null! }
        };
        foreach (var list in invalid)
        {
            Assert.Equal(ClipListStatus.Invalid, (await store.SaveAsync(null, list)).Status);
            Assert.Throws<InvalidDataException>(() => ClipListStore.Encode([list]));
        }
        Assert.True(ClipListStore.IsValidName(new string('a', ClipListStore.MaxNameLength)));
        Assert.True(ClipListStore.IsValidName("Примеры 🗂"));
        Assert.Empty(_fixture.GetFiles());
    }

    /// <summary>Enforces count limits and validates the whole portable representation.</summary>
    [Fact]
    public async Task StoreAndCodecRejectDuplicateListsAndCapacityOverflow()
    {
        var list = new ClipList(Guid.NewGuid(), "Examples", ClipListKind.Collection, []);
        Assert.Throws<InvalidDataException>(() => ClipListStore.Encode([list, list with { Name = "Other" }]));
        Assert.Throws<InvalidDataException>(() => ClipListStore.Encode([list, list with { Id = Guid.NewGuid(), Name = "EXAMPLES" }]));
        var lists = Enumerable.Range(1, 128).Select(index => list with { Id = Guid.NewGuid(), Name = $"List {index}" }).ToArray();
        var bytes = ClipListStore.Encode(lists);
        Assert.Equal(lists.Select(entry => entry.Id), ClipListStore.Decode(bytes).Select(entry => entry.Id));
        await File.WriteAllBytesAsync(ListPath, bytes);
        var store = new ClipListStore(ListPath);
        Assert.Equal(ClipListStatus.Full, (await store.SaveAsync(null, list)).Status);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(ListPath));
        Assert.Throws<InvalidDataException>(() => ClipListStore.Encode([.. lists, list]));
    }

    /// <summary>Never follows a linked list file or replaces a dangling link.</summary>
    [Fact]
    public async Task RejectsExistingAndDanglingLinks()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        var target = Path.Combine(_fixture.FullName, "target.json");
        File.CreateSymbolicLink(ListPath, target);
        var store = new ClipListStore(ListPath);
        var entry = new ClipList(Guid.NewGuid(), "Examples", ClipListKind.Collection, []);
        Assert.Equal(ClipListStatus.Unavailable, (await store.LoadAsync()).Status);
        Assert.Equal(ClipListStatus.Unavailable, (await store.SaveAsync(null, entry)).Status);
        Assert.False(File.Exists(target));

        var bytes = ClipListStore.Encode([entry]);
        await File.WriteAllBytesAsync(target, bytes);
        Assert.Equal(ClipListStatus.Unavailable, (await store.LoadAsync()).Status);
        Assert.Equal(ClipListStatus.Unavailable, (await store.DeleteAsync(entry)).Status);
        Assert.NotNull(new FileInfo(ListPath).LinkTarget);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(target));
    }

    /// <summary>Honors a canceled call before staging or replacing a definition.</summary>
    [Fact]
    public async Task CanceledCallsLeaveTheFileUntouched()
    {
        var entry = new ClipList(Guid.NewGuid(), "Examples", ClipListKind.Collection, []);
        var bytes = ClipListStore.Encode([entry]);
        await File.WriteAllBytesAsync(ListPath, bytes);
        var store = new ClipListStore(ListPath);
        var canceled = new CancellationToken(canceled: true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.LoadAsync(canceled));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.SaveAsync(entry, entry with { Name = "Other" }, canceled));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.DeleteAsync(entry, canceled));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(ListPath));
        Assert.Single(_fixture.GetFiles());
    }

    /// <summary>Checks that all store operations preserve bytes that the decoder cannot safely interpret.</summary>
    private async Task AssertUnavailableAsync(byte[] bytes)
    {
        await File.WriteAllBytesAsync(ListPath, bytes);
        Assert.Throws<InvalidDataException>(() => ClipListStore.Decode(bytes));
        var store = new ClipListStore(ListPath);
        var entry = new ClipList(Guid.NewGuid(), "Examples", ClipListKind.Collection, []);
        Assert.Equal(ClipListStatus.Unavailable, (await store.LoadAsync()).Status);
        Assert.Equal(ClipListStatus.Unavailable, (await store.SaveAsync(null, entry)).Status);
        Assert.Equal(ClipListStatus.Unavailable, (await store.DeleteAsync(entry)).Status);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(ListPath));
        Assert.Single(_fixture.GetFiles());
    }

    /// <summary>Removes the isolated fixture.</summary>
    public void Dispose() => _fixture.Delete(recursive: true);
}
