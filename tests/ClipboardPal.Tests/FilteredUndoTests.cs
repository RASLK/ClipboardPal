using ClipboardPal.Core.Models;
using ClipboardPal.Core.ViewModels;

namespace ClipboardPal.Tests;

public sealed partial class SearchTests
{
    /// <summary>Restores the second match as the Enter target, even if a capture supersedes the pending search.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task FilteredUndoRestoresThePreviousEnterTarget(bool captureDuringSearch) =>
        WithFilteredUndoAsync(async (model, platform, token, first, second) =>
        {
            Assert.True(model.TryUndoHistoryMove());
            Assert.True(model.IsSearching);
            if (captureDuringSearch)
            {
                var obsolete = await platform.Posts.Reader.ReadAsync(token);
                var capture = new ClipItem { Type = ClipItemType.Text, Text = "candidate capture", Hash = "capture" };
                model.AddCaptured(capture);
                Assert.Contains(capture, model.Items);
                obsolete();
                Assert.True(model.IsSearching);
            }

            await PublishCurrentSearchAsync(model, platform, token);
            Assert.Equal(captureDuringSearch ? 3 : 2, model.FilteredItems.Count);
            Assert.Contains(first, model.FilteredItems);
            Assert.Same(second, model.SelectedClip);
            Assert.Same(second, model.SelectedOrFirst());
        });

    /// <summary>Gives a new selection, changed query, tab, or panel session priority over the pending restoration.</summary>
    [Theory]
    [InlineData("selection before undo")]
    [InlineData("selection after undo")]
    [InlineData("query")]
    [InlineData("clear query")]
    [InlineData("tab")]
    [InlineData("hide")]
    public Task FilteredUndoYieldsToNewPanelState(string action) =>
        WithFilteredUndoAsync(async (model, platform, token, first, second) =>
        {
            if (action == "selection before undo")
            {
                model.SelectItem(first);
            }
            Assert.True(model.TryUndoHistoryMove());
            switch (action)
            {
                case "selection after undo":
                    model.SelectItem(first);
                    break;
                case "query":
                    model.SearchText = "candidate ";
                    break;
                case "clear query":
                    model.SearchText = string.Empty;
                    model.SearchText = "candidate";
                    break;
                case "tab":
                    model.Space = PanelSpace.Trash;
                    model.Space = PanelSpace.History;
                    break;
                case "hide":
                    model.SuspendSearchForPanelHide();
                    model.PrepareSearchForPanelOpen(rememberCardPosition: false);
                    model.SearchText = "candidate";
                    break;
            }

            await PublishCurrentSearchAsync(model, platform, token);
            Assert.Equal(new[] { first, second }, model.FilteredItems);
            Assert.Equal(action.StartsWith("selection", StringComparison.Ordinal) ? first : null, model.SelectedClip);
            Assert.Same(first, model.SelectedOrFirst());
        });

    /// <summary>Starts each scenario with a filtered history after deleting its selected second match.</summary>
    private static Task WithFilteredUndoAsync(
        Func<MainViewModel, DeferredSearchPlatform, CancellationToken, ClipItem, ClipItem, Task> scenario)
    {
        var first = new ClipItem { Type = ClipItemType.Text, Text = "candidate first", CreatedAt = DateTime.Now };
        var second = new ClipItem { Type = ClipItemType.Text, Text = "candidate second", CreatedAt = first.CreatedAt.AddSeconds(-1) };
        return WithSpaceSearchAsync([first, second], new AppSettings { SkipTrash = false }, async (model, platform, token) =>
        {
            model.SearchText = "candidate";
            await PublishCurrentSearchAsync(model, platform, token);
            Assert.Equal(new[] { first.Id, second.Id }, model.FilteredItems.Select(item => item.Id));
            var visibleFirst = model.FilteredItems[0];
            var visibleSecond = model.FilteredItems[1];
            model.SelectItem(visibleSecond);
            model.DeleteCommand.Execute(visibleSecond);
            await PublishCurrentSearchAsync(model, platform, token);
            Assert.Same(visibleFirst, Assert.Single(model.FilteredItems));
            Assert.Null(model.SelectedClip);
            await scenario(model, platform, token, visibleFirst, visibleSecond);
        });
    }
}
