using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;

namespace ClipboardPal.Tests;

public sealed partial class SearchTests
{
    /// <summary>Reapplying a rule must rebuild time-sensitive results even when its stored criteria are unchanged.</summary>
    [Fact]
    public Task SavedSearchReappliesTodayAfterTheCardLeavesTheDay()
    {
        var item = new ClipItem { Type = ClipItemType.Text, Text = "synthetic", CreatedAt = DateTime.Now };
        return WithSpaceSearchAsync([item], new AppSettings(), async (model, platform, token) =>
        {
            var today = new SavedSearchCriteria(PanelSpace.History, "", null, null, true, false, false, false);
            Assert.True(model.ApplySavedSearch(today));
            await PublishCurrentSearchAsync(model, platform, token);
            var match = Assert.Single(model.FilteredItems);
            match.CreatedAt = DateTime.Today.AddDays(-1);
            Assert.True(model.ApplySavedSearch(today));
            await PublishCurrentSearchAsync(model, platform, token);
            Assert.Empty(model.FilteredItems);
        });
    }

    /// <summary>Applies a collection to its space, includes future cards and preserves global search settings.</summary>
    [Fact]
    public Task SavedSearchMatchesNewCardsAndDoesNotMutateGlobalRegexOrCasePreferences()
    {
        var matching = new ClipItem { Type = ClipItemType.Text, Text = "Alpha1", SourceApp = "Editor", IsQueued = true };
        var caseMismatch = new ClipItem { Type = ClipItemType.Text, Text = "alpha2", SourceApp = "Editor", IsQueued = true };
        var capturedLater = new ClipItem { Type = ClipItemType.Text, Text = "Alpha9", SourceApp = "Editor", Hash = "synthetic future" };
        var settings = new AppSettings();
        return WithSpaceSearchAsync([matching, caseMismatch], settings, async (model, platform, token) =>
        {
            model.SearchText = "initial history term";
            await PublishCurrentSearchAsync(model, platform, token);
            var rule = new SavedSearchCriteria(PanelSpace.Queue, "^Alpha[0-9]+$", "Editor", ClipItemType.Text,
                false, false, true, true);
            Assert.True(model.ApplySavedSearch(rule));
            await PublishCurrentSearchAsync(model, platform, token);
            Assert.Equal(rule, model.CaptureSavedSearch());
            Assert.Equal(matching.Id, Assert.Single(model.FilteredItems).Id);
            Assert.False(settings.SearchUseRegex);
            Assert.False(settings.SearchCaseSensitive);

            model.AddCaptured(capturedLater);
            model.ToggleQueueCommand.Execute(capturedLater);
            await PublishCurrentSearchAsync(model, platform, token);
            Assert.Contains(model.FilteredItems, item => item.Id == capturedLater.Id);

            model.Space = PanelSpace.History;
            Assert.Equal("initial history term", model.SearchText);
            Assert.False(model.UseRegex);
            await PublishCurrentSearchAsync(model, platform, token);
            model.Space = PanelSpace.Queue;
            Assert.Equal(rule, model.CaptureSavedSearch());
            await PublishCurrentSearchAsync(model, platform, token);

            model.SearchText = "alpha";
            Assert.False(model.UseRegex);
            Assert.False(model.CaptureSavedSearch().CaseSensitive);
            await PublishCurrentSearchAsync(model, platform, token);
            Assert.Contains(model.FilteredItems, item => item.Id == caseMismatch.Id);
        });
    }

    /// <summary>Clears overrides when filters are reset or a matching preference explicitly changes.</summary>
    [Fact]
    public Task SavedSearchResetsMatchingModesInTheCurrentAndOtherSpaces()
    {
        var card = new ClipItem { Type = ClipItemType.Text, Text = "Alpha", IsQueued = true };
        var settings = new AppSettings();
        return WithSpaceSearchAsync([card], settings, async (model, platform, token) =>
        {
            var rule = new SavedSearchCriteria(PanelSpace.Queue, "^Alpha$", null, null, false, false, true, true);
            Assert.True(model.ApplySavedSearch(rule));
            await PublishCurrentSearchAsync(model, platform, token);
            model.ResetFiltersCommand.Execute(null);
            Assert.Equal(rule.Text, model.SearchText);
            Assert.False(model.UseRegex);
            Assert.False(model.CaptureSavedSearch().CaseSensitive);
            await PublishCurrentSearchAsync(model, platform, token);

            Assert.True(model.ApplySavedSearch(rule));
            await PublishCurrentSearchAsync(model, platform, token);
            model.Space = PanelSpace.History;
            settings.SearchCaseSensitive = true;
            settings.SearchCaseSensitive = false;
            model.Space = PanelSpace.Queue;
            Assert.True(model.UseRegex);
            Assert.False(model.CaptureSavedSearch().CaseSensitive);
            await PublishCurrentSearchAsync(model, platform, token);

            model.UseRegex = false;
            Assert.False(model.UseRegex);
            Assert.False(settings.SearchUseRegex);
            await PublishCurrentSearchAsync(model, platform, token);
        });
    }
}
