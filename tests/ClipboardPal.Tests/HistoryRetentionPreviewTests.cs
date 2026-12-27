using System.Globalization;
using System.Text;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Core.ViewModels;

namespace ClipboardPal.Tests;

public sealed partial class HistorySafetyTests
{
    /// <summary>A same-sized eviction with different cards requires a fresh review after a pin changes.</summary>
    [Fact]
    public async Task HistoryRetentionRejectsTheSameCountWhenTheVictimChanged()
    {
        using var profile = new HistoryFixture();
        var store = new HistoryStore();
        var oldest = new ClipItem { Text = "oldest fixture", CreatedAt = DateTime.Now.AddMinutes(-2) };
        var next = new ClipItem { Text = "next fixture", CreatedAt = DateTime.Now.AddMinutes(-1) };
        var newest = new ClipItem { Text = "newest fixture" };
        await store.SaveAsync([newest, oldest, next]);
        var settings = new AppSettings { MaxHistoryItems = 10, SkipTrash = false };
        await using var model = await LoadModelAsync(store, settings);
        var proposed = new HistoryRetentionPolicy(2, HistoryRetention.Forever, SkipTrash: false);

        var reviewed = Assert.IsType<HistoryRetentionSelection>(await model.PreviewHistoryRetentionAsync(proposed, default));
        Assert.Equal(oldest.Id, Assert.Single(reviewed.Victims).Id);
        model.TogglePinCommand.Execute(Assert.Single(model.Items, item => item.Id == oldest.Id));
        var updated = Assert.IsType<HistoryRetentionSelection>(await model.PreviewHistoryRetentionAsync(proposed, default));
        Assert.Equal(reviewed.Preview, updated.Preview);
        Assert.Equal(next.Id, Assert.Single(updated.Victims).Id);

        Assert.Equal(HistoryRetentionApplyOutcome.Stale, await model.ApplyReviewedHistoryRetentionAsync(reviewed, default));
        Assert.Equal(10, settings.MaxHistoryItems);
        Assert.Equal(3, model.Items.Count);
        Assert.Empty(model.TrashItems);

        Assert.Equal(HistoryRetentionApplyOutcome.Applied, await model.ApplyReviewedHistoryRetentionAsync(updated, default));
        Assert.Equal(2, settings.MaxHistoryItems);
        Assert.Equal(next.Id, Assert.Single(model.TrashItems).Id);
    }

    /// <summary>Refuses a policy whose source write was overtaken by a history edit even when the victim stays the same.</summary>
    [Fact]
    public async Task HistoryRetentionWaitsForTheOrderedWriterAndRejectsAnOvertakenSourceRevision()
    {
        using var profile = new HistoryFixture();
        var store = new HistoryStore();
        var victim = new ClipItem { Text = "expired fixture", CreatedAt = DateTime.Now.AddDays(-2) };
        var survivor = new ClipItem { Text = "recent fixture" };
        await store.SaveAsync([victim, survivor]);
        var settings = new AppSettings { HistoryRetention = HistoryRetention.Forever, SkipTrash = true };
        await using var model = await LoadModelAsync(store, settings);
        using var timeout = new CancellationTokenSource(ClearBarrierTimeout);
        var proposed = HistoryRetentionPolicy.Read(settings) with { Period = HistoryRetention.Day };
        var reviewed = Assert.IsType<HistoryRetentionSelection>(await model.PreviewHistoryRetentionAsync(proposed, timeout.Token));

        await WithPausedHistoryWriteAsync(store, victim, async release =>
        {
            var apply = model.ApplyReviewedHistoryRetentionAsync(reviewed, timeout.Token);
            Assert.False(apply.IsCompleted);
            Assert.Equal(HistoryRetention.Forever, settings.HistoryRetention);
            model.TogglePinCommand.Execute(Assert.Single(model.Items, item => item.Id == survivor.Id));
            var current = Assert.IsType<HistoryRetentionSelection>(await model.PreviewHistoryRetentionAsync(proposed, timeout.Token));
            Assert.Same(Assert.Single(reviewed.Victims), Assert.Single(current.Victims));

            release();
            Assert.Equal(HistoryRetentionApplyOutcome.Stale, await apply.WaitAsync(timeout.Token));
        }, second: survivor);

        Assert.Equal(HistoryRetention.Forever, settings.HistoryRetention);
        Assert.Equal(2, model.Items.Count);
    }

    /// <summary>Keeps a hidden image outside a shortened policy until reload can include it in the reviewed cards.</summary>
    [Fact]
    public async Task HistoryRetentionBlocksShorteningUntilMissingImagesCanBeReviewedAfterReload()
    {
        using var profile = new HistoryFixture();
        var imagePath = await profile.WriteOldImageAsync();
        File.Delete(imagePath);
        var image = new ClipItem
        {
            Type = ClipItemType.Image, ImagePath = imagePath, OcrText = "synthetic image fixture",
            CreatedAt = DateTime.Now.AddDays(-2)
        };
        var visible = new ClipItem { Text = "recent fixture" };
        var store = new HistoryStore();
        await store.SaveAsync([visible, image]);
        var settings = new AppSettings { MaxHistoryItems = 300, HistoryRetention = HistoryRetention.Forever, SkipTrash = true };

        await using (var model = await LoadModelAsync(store, settings))
        {
            Assert.Equal(visible.Id, Assert.Single(model.Items).Id);
            Assert.Equal(1, model.UnavailableImageCountAtLoad);
            var current = HistoryRetentionPolicy.Read(settings);
            var shortened = current with { Period = HistoryRetention.Day };
            var blocked = Assert.IsType<HistoryRetentionSelection>(await model.PreviewHistoryRetentionAsync(shortened, default));
            Assert.True(blocked.BlockedByUnavailableCards);
            Assert.False(blocked.RequiresConfirmation);
            Assert.Equal(HistoryRetentionApplyOutcome.UnavailableCards,
                await model.ApplyReviewedHistoryRetentionAsync(blocked, default));
            Assert.Equal(HistoryRetention.Forever, settings.HistoryRetention);

            var increased = current with { Limit = 500 };
            var allowed = Assert.IsType<HistoryRetentionSelection>(await model.PreviewHistoryRetentionAsync(increased, default));
            Assert.False(allowed.BlockedByUnavailableCards);
            Assert.Equal(HistoryRetentionApplyOutcome.Applied, await model.ApplyReviewedHistoryRetentionAsync(allowed, default));
            Assert.Equal(500, settings.MaxHistoryItems);

            await profile.WriteOldImageAsync();
            var beforeReload = Assert.IsType<HistoryRetentionSelection>(await model.PreviewHistoryRetentionAsync(
                increased with { Period = HistoryRetention.Day }, default));
            Assert.True(beforeReload.BlockedByUnavailableCards);
        }

        var reopenedStore = new HistoryStore();
        await using var reloaded = await LoadModelAsync(reopenedStore, settings);
        Assert.Contains(reloaded.Items, item => item.Id == image.Id);
        var proposed = HistoryRetentionPolicy.Read(settings) with { Period = HistoryRetention.Day };
        var reviewed = Assert.IsType<HistoryRetentionSelection>(await reloaded.PreviewHistoryRetentionAsync(proposed, default));
        Assert.False(reviewed.BlockedByUnavailableCards);
        Assert.Equal(image.Id, Assert.Single(reviewed.Victims).Id);

        File.Delete(imagePath);
        await reopenedStore.LoadAsync();
        Assert.Equal(HistoryRetentionApplyOutcome.UnavailableCards,
            await reloaded.ApplyReviewedHistoryRetentionAsync(reviewed, default));
        Assert.Equal(HistoryRetention.Forever, settings.HistoryRetention);
    }
}

public sealed class HistoryRetentionPreviewTests
{
    /// <summary>Preserves the age boundary and uses display tail order when timestamps tie.</summary>
    [Fact]
    public void RetentionPreviewCountsPinsInTheLimitAndKeepsTheCutoffInclusive()
    {
        var now = new DateTime(2026, 12, 27, 12, 0, 0);
        var pin = new ClipItem { IsPinned = true, CreatedAt = now.AddDays(-8) };
        var firstAtCutoff = new ClipItem { CreatedAt = now.AddDays(-7) };
        var lastAtCutoff = new ClipItem { CreatedAt = firstAtCutoff.CreatedAt };
        var expired = new ClipItem { CreatedAt = firstAtCutoff.CreatedAt.AddTicks(-1) };
        ClipItem[] items = [pin, firstAtCutoff, lastAtCutoff, expired];
        var current = new HistoryRetentionPolicy(5, HistoryRetention.Forever, SkipTrash: false);
        var timeOnly = current with { Period = HistoryRetention.Week };
        var combined = timeOnly with { Limit = 2 };

        Assert.Equal(new[] { expired }, HistoryRetentionSelection.Select(items, current, timeOnly, now));
        Assert.Equal(new[] { expired, lastAtCutoff }, HistoryRetentionSelection.Select(items, current, combined, now));
    }

    /// <summary>Checks that both localized consequences include the reviewed count exactly once.</summary>
    [Theory]
    [InlineData(UiLanguage.English)]
    [InlineData(UiLanguage.Russian)]
    [InlineData(UiLanguage.German)]
    [InlineData(UiLanguage.French)]
    [InlineData(UiLanguage.Chinese)]
    [InlineData(UiLanguage.Japanese)]
    public void RetentionPreviewUsesOneCountInBothLocalizedConsequences(UiLanguage language)
    {
        var localization = new LocalizationService();
        localization.SetLanguage(language);
        foreach (var key in new[] { "history.retention.delete", "history.retention.trash" })
        {
            var template = CompositeFormat.Parse(localization[key]);
            Assert.Equal(1, template.MinimumArgumentCount);
            Assert.Equal(2, string.Format(CultureInfo.InvariantCulture, template, 357).Split("357").Length);
        }
    }
}
