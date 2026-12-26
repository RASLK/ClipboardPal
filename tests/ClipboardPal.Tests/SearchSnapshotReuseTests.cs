using System.Collections.Specialized;
using ClipboardPal.Core.Models;

namespace ClipboardPal.Tests;

public sealed partial class SearchTests
{
    /// <summary>A nested query publishes its own results and keeps the existing waiters pending through the worker turn.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task SearchEditDuringPublicationWaitsForTheReplacementWorker(bool duringRemoval)
    {
        var settings = new AppSettings { PopupItemLimit = 21 };
        var clips = Enumerable.Range(0, 21).Select(index => new ClipItem
        {
            Type = ClipItemType.Text,
            Text = $"item {index}"
        }).ToArray();
        return WithSpaceSearchAsync(clips, settings, async (model, platform, token) =>
        {
            Task? wait = null;
            model.FilteredItems.CollectionChanged += (_, change) =>
            {
                if (duringRemoval && change.Action == NotifyCollectionChangedAction.Remove)
                {
                    EditOnce();
                }
            };
            model.PropertyChanged += (_, change) =>
            {
                if (!duringRemoval && change.PropertyName == nameof(model.IsEmpty))
                {
                    EditOnce();
                }
            };

            /// <summary>Checks an observer subscribing before the outer binding notification returns.</summary>
            void EditOnce()
            {
                if (wait is null)
                {
                    model.SearchText = "item 16";
                    model.RefreshFilter();
                    wait = model.AwaitSearchAsync(token);
                }
            }

            settings.PopupItemLimit = 20;
            Assert.NotNull(wait);
            Assert.False(wait.IsCompleted);
            Assert.True(model.IsSearching);
            await PublishCurrentSearchAsync(model, platform, token);
            await wait;
            Assert.Equal("item 16", Assert.Single(model.FilteredItems).Text);
            Assert.False(model.IsSearching);
        });
    }

    /// <summary>A card losing focus can commit a title while the view is still processing its removal.</summary>
    [Fact]
    public Task SearchRefreshInsideRemovalDoesNotReenterTheView()
    {
        var settings = new AppSettings { PopupItemLimit = 21 };
        var clips = Enumerable.Range(0, 21).Select(index => new ClipItem
        {
            Type = ClipItemType.Text,
            Text = $"item {index}"
        }).ToArray();
        return WithSpaceSearchAsync(clips, settings, (model, _, _) =>
        {
            var expected = model.FilteredItems.Take(20).ToArray();
            var notifications = 0;
            model.FilteredItems.CollectionChanged += (_, change) =>
            {
                if (++notifications == 1 && change.Action == NotifyCollectionChangedAction.Remove)
                {
                    Assert.Single(change.OldItems!.Cast<ClipItem>()).Title = "committed on focus loss";
                }
            };
            settings.PopupItemLimit = 20;
            Assert.Equal(expected, model.FilteredItems);
            Assert.Equal(1, notifications);
            Assert.False(model.IsSearching);
            return Task.CompletedTask;
        });
    }

    /// <summary>A view can replay each contiguous insertion when clearing a query restores the first page.</summary>
    /// <param name="matchIndex">Index of the sole match in the history, or -1 for no match.</param>
    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(100)]
    [InlineData(199)]
    [InlineData(200)]
    public Task SuccessiveAddedRangesRestoreTheFirstPage(int matchIndex)
    {
        const int pageSize = 200;
        var start = DateTime.Now;
        var clips = Enumerable.Range(0, pageSize + 10).Select(index => new ClipItem
        {
            Type = ClipItemType.Text,
            Text = index == matchIndex ? "unique match" : $"synthetic clip {index}",
            CreatedAt = start.AddSeconds(-index)
        }).ToArray();
        return WithSpaceSearchAsync(clips, new AppSettings { PopupItemLimit = pageSize }, async (model, platform, token) =>
        {
            var firstPage = model.FilteredItems.ToArray();
            Assert.Equal(clips.Take(pageSize).Select(item => item.Id), firstPage.Select(item => item.Id));

            model.SearchText = "unique match";
            await PublishCurrentSearchAsync(model, platform, token);
            var replay = model.FilteredItems.ToList();
            if (matchIndex < 0)
            {
                Assert.Empty(replay);
            }
            else
            {
                Assert.Same(model.Items[matchIndex], Assert.Single(replay));
            }

            var expected = new List<(NotifyCollectionChangedAction Action, int Index, int Count)>();
            if (matchIndex >= 0 && matchIndex < pageSize)
            {
                if (matchIndex > 0)
                {
                    expected.Add((NotifyCollectionChangedAction.Add, 0, matchIndex));
                }
                if (matchIndex < pageSize - 1)
                {
                    expected.Add((NotifyCollectionChangedAction.Add, matchIndex + 1, pageSize - matchIndex - 1));
                }
            }
            else
            {
                if (matchIndex >= pageSize)
                {
                    expected.Add((NotifyCollectionChangedAction.Remove, 0, 1));
                }
                expected.Add((NotifyCollectionChangedAction.Add, 0, pageSize));
            }

            var changes = new List<(NotifyCollectionChangedAction Action, int Index, int Count)>();
            model.FilteredItems.CollectionChanged += (_, change) =>
            {
                if (change.Action == NotifyCollectionChangedAction.Remove)
                {
                    var removed = change.OldItems!.Cast<ClipItem>().ToArray();
                    Assert.Equal(replay.GetRange(change.OldStartingIndex, removed.Length), removed);
                    replay.RemoveRange(change.OldStartingIndex, removed.Length);
                    changes.Add((change.Action, change.OldStartingIndex, removed.Length));
                }
                else
                {
                    Assert.Equal(NotifyCollectionChangedAction.Add, change.Action);
                    var added = change.NewItems!.Cast<ClipItem>().ToArray();
                    Assert.Equal(firstPage.Skip(change.NewStartingIndex).Take(added.Length), added);
                    replay.InsertRange(change.NewStartingIndex, added);
                    changes.Add((change.Action, change.NewStartingIndex, added.Length));
                }
                Assert.Equal(replay, model.FilteredItems);
            };

            model.SearchText = string.Empty;
            await PublishCurrentSearchAsync(model, platform, token);
            Assert.Equal(expected, changes);
            Assert.Equal(firstPage, replay);
        });
    }

    /// <summary>A view can replay noncontiguous removals without discarding retained rows or guessing their indices.</summary>
    [Fact]
    public Task SuccessiveRemovedRangesDescribeEveryIntermediateList()
    {
        var excluded = new[] { 0, 1, 3, 5, 6, 7, 11, 12 };
        var start = DateTime.Now;
        var clips = Enumerable.Range(0, 13).Select(i => new ClipItem
        {
            Type = ClipItemType.Text,
            Text = excluded.Contains(i) ? $"skip {i}" : $"keep {i}",
            CreatedAt = start.AddSeconds(-i)
        }).ToArray();
        return WithSpaceSearchAsync(clips, new AppSettings(), async (model, platform, token) =>
        {
            var replay = model.FilteredItems.ToList();
            var survivors = replay.Where(item => item.Text!.StartsWith("keep", StringComparison.Ordinal)).ToArray();
            var counts = new List<int>();
            model.FilteredItems.CollectionChanged += (_, change) =>
            {
                Assert.Equal(NotifyCollectionChangedAction.Remove, change.Action);
                var removed = change.OldItems!.Cast<ClipItem>().ToArray();
                Assert.Equal(replay.GetRange(change.OldStartingIndex, removed.Length), removed);
                replay.RemoveRange(change.OldStartingIndex, removed.Length);
                Assert.Equal(replay, model.FilteredItems);
                counts.Add(removed.Length);
            };
            model.SearchText = "keep";
            await PublishCurrentSearchAsync(model, platform, token);
            Assert.Equal(survivors, replay);
            Assert.Equal(new[] { 2, 3, 1, 2 }, counts);
        });
    }

    /// <summary>Verifies that query edits avoid dispatcher capture until a panel reopen or item refresh invalidates the snapshot.</summary>
    /// <param name="reopen">Whether to invalidate the snapshot by reopening the panel.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task QueryEditReusesSnapshotUntilItIsInvalidated(bool reopen)
    {
        var first = new ClipItem { Type = ClipItemType.Text, Text = "candidate first" };
        var second = new ClipItem { Type = ClipItemType.Text, Text = "candidate second" };
        return WithSpaceSearchAsync([first, second], new AppSettings(), async (model, platform, token) =>
        {
            model.SearchText = "candidate";
            await PublishCurrentSearchAsync(model, platform, token);
            Assert.Equal(2, model.FilteredItems.Count);

            platform.FailNextSnapshot();
            model.SearchText = "candidate first";
            await PublishCurrentSearchAsync(model, platform, token);
            Assert.False(model.SearchHasError);
            Assert.Equal(first.Id, Assert.Single(model.FilteredItems).Id);

            if (reopen)
            {
                model.SuspendSearchForPanelHide();
                model.PrepareSearchForPanelOpen(rememberCardPosition: false);
                model.SearchText = "candidate second";
            }
            else
            {
                model.RefreshFilter();
            }

            await PublishCurrentSearchAsync(model, platform, token);
            Assert.True(model.SearchHasError);
            Assert.Empty(model.FilteredItems);

            model.SearchText = "second";
            await PublishCurrentSearchAsync(model, platform, token);
            Assert.False(model.SearchHasError);
            Assert.Equal(second.Id, Assert.Single(model.FilteredItems).Id);
        });
    }
}
