using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;

namespace ClipboardPal.Tests;

[Collection("History profile")]
public sealed class HistoryStoreTests
{
    /// <summary>
    /// Saves a stale snapshot while a newly written PNG is not yet archived and checks that its bytes still survive subsequent load
    /// </summary>
    [Fact]
    public async Task StaleSaveCannotDeleteARecentlyWrittenImageBeforeItIsArchived()
    {
        var store = new HistoryStore();
        var olderSnapshot = await store.LoadAsync();
        var png = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAACklEQVR42mMAAQAABQABoIJXOQAAAABJRU5ErkJggg==");
        var clip = new ClipItem
        {
            Type = ClipItemType.Image,
            ImagePath = store.NewImagePath(),
            Hash = HistoryStore.Sha256Hex(png)
        };
        try
        {
            await File.WriteAllBytesAsync(clip.ImagePath, png);
            await store.SaveAsync(olderSnapshot);
            await store.SaveAsync(olderSnapshot.Append(clip));

            var restored = Assert.Single(await new HistoryStore().LoadAsync(), item => item.Id == clip.Id);
            Assert.Equal(clip.ImagePath, restored.ImagePath);
            Assert.Equal(png, await File.ReadAllBytesAsync(restored.ImagePath!));
        }
        finally
        {
            HistoryStore.DeleteImage(clip);
            await store.SaveAsync(olderSnapshot);
        }
    }

    /// <summary>
    /// Checks that a save removes an unreferenced PNG left by an earlier session
    /// </summary>
    [Fact]
    public async Task SaveStillRemovesUnreferencedImagesFromPreviousSessions()
    {
        var store = new HistoryStore();
        var snapshot = await store.LoadAsync();
        var orphan = Path.Combine(store.ImagesDirectory, $"{Guid.NewGuid():N}.png");
        try
        {
            await File.WriteAllBytesAsync(orphan, [1]);

            await store.SaveAsync(snapshot);

            Assert.False(File.Exists(orphan));
        }
        finally
        {
            File.Delete(orphan);
        }
    }
}
