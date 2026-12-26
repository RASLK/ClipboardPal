using System.Text;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;

namespace ClipboardPal.Tests;

public sealed class SavedSearchStoreTests
{
    /// <summary>Keeps independent writers' definitions and rejects stale deletes and duplicate names.</summary>
    [Fact]
    public async Task SavedSearchRoundTripsCriteriaWithoutCreatingAFileOnRead()
    {
        var directory = Directory.CreateTempSubdirectory("clipboardpal-collections-");
        try
        {
            var path = Path.Combine(directory.FullName, "saved-searches.json");
            var store = new SavedSearchStore(path);
            var entry = new SavedSearchEntry("Example", new SavedSearchCriteria(PanelSpace.Queue, "^alpha", "Synthetic Editor",
                ClipItemType.Text, true, true, true, true));
            var second = entry with { Name = "Second", Criteria = entry.Criteria with { Space = PanelSpace.Trash, Source = null } };
            Assert.Empty((await store.LoadAsync()).Entries);
            Assert.False(File.Exists(path));

            var results = await Task.WhenAll(store.SaveAsync(entry), new SavedSearchStore(path).SaveAsync(second));
            Assert.All(results, result => Assert.Equal(SavedSearchStatus.Success, result.Status));
            var restarted = new SavedSearchStore(path);
            Assert.Equal(new[] { entry, second }, (await restarted.LoadAsync()).Entries.OrderBy(rule => rule.Name));
            Assert.Equal(SavedSearchStatus.DuplicateName, (await restarted.SaveAsync(entry with { Name = "EXAMPLE" })).Status);
            Assert.Equal(SavedSearchStatus.Conflict,
                (await restarted.DeleteAsync(entry with { Criteria = entry.Criteria with { PinnedOnly = false } })).Status);
            Assert.Equal(SavedSearchStatus.Success, (await restarted.DeleteAsync(entry)).Status);
            Assert.Equal(second, Assert.Single((await restarted.LoadAsync()).Entries));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>Leaves malformed, unsupported and oversized saved collection bytes untouched.</summary>
    [Theory]
    [InlineData("null")]
    [InlineData("{\"Version\":2,\"Entries\":[]}")]
    [InlineData("{\"Version\":1,\"Entries\":[],\"Entries\":[]}")]
    [InlineData("{\"Version\":1,\"Entries\":[{\"Name\":\"Incomplete\"}]}")]
    [InlineData("")]
    public async Task SavedSearchRejectsAnUnreadableLibraryWithoutReplacingIt(string raw)
    {
        var directory = Directory.CreateTempSubdirectory("clipboardpal-collections-");
        try
        {
            var path = Path.Combine(directory.FullName, "saved-searches.json");
            byte[] baseline = string.IsNullOrEmpty(raw) ? new byte[600 * 1024] : Encoding.UTF8.GetBytes(raw);
            await File.WriteAllBytesAsync(path, baseline);
            var store = new SavedSearchStore(path);
            var entry = new SavedSearchEntry("Sample", new SavedSearchCriteria(PanelSpace.History, "alpha", null, null,
                false, false, false, false));
            Assert.Equal(SavedSearchStatus.Unavailable, (await store.LoadAsync()).Status);
            Assert.Equal(SavedSearchStatus.Unavailable, (await store.SaveAsync(entry)).Status);
            Assert.Equal(SavedSearchStatus.Unavailable, (await store.DeleteAsync(entry)).Status);
            Assert.Equal(baseline, await File.ReadAllBytesAsync(path));
            Assert.Single(directory.GetFiles());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>Rejects invalid expressions before writing and observes cancellation before changing the library.</summary>
    [Fact]
    public async Task SavedSearchRejectsAnInvalidRegexAndHonorsCancellation()
    {
        var directory = Directory.CreateTempSubdirectory("clipboardpal-collections-");
        try
        {
            var path = Path.Combine(directory.FullName, "saved-searches.json");
            var store = new SavedSearchStore(path);
            var invalid = new SavedSearchEntry("Example", new SavedSearchCriteria(PanelSpace.History, "(", null, null,
                false, false, true, false));
            Assert.Equal(SavedSearchStatus.InvalidRule, (await store.SaveAsync(invalid)).Status);
            var valid = invalid with { Criteria = invalid.Criteria with { Text = "^(example)$" } };
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.SaveAsync(valid, new CancellationToken(true)));
            Assert.False(File.Exists(path));
            Assert.Empty(directory.GetFiles());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
