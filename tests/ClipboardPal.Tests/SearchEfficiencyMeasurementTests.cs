using System.Collections;
using System.Collections.Specialized;
using System.Diagnostics;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.ViewModels;

namespace ClipboardPal.Tests;

public sealed partial class SearchTests
{
    /// <summary>Keeps distinct app and link metadata searchable when an explicit title takes precedence.</summary>
    [Fact]
    public Task LiteralSearchRetainsHiddenMetadataHitsAndVisibleHighlights()
    {
        var capturedAt = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Local);
        var visible = new ClipItem
        {
            Type = ClipItemType.Text, Text = "first synthetic card", SourceApp = "Needle Editor", CreatedAt = capturedAt
        };
        var source = new ClipItem
        {
            Type = ClipItemType.Text, Text = "second synthetic card", SourceApp = "Needle Browser",
            Title = "Draft", CreatedAt = capturedAt.AddSeconds(-1)
        };
        var link = new ClipItem
        {
            Type = ClipItemType.Text, Text = "third synthetic card", LinkPreviewTitle = "Needle Article",
            Title = "Draft", CreatedAt = capturedAt.AddSeconds(-2)
        };

        return WithSpaceSearchAsync([visible, source, link], new AppSettings(), async (model, platform, token) =>
        {
            model.SearchText = "needle";
            await PublishCurrentSearchAsync(model, platform, token);
            Assert.Equal(new[] { visible.Id, source.Id, link.Id }, model.FilteredItems.Select(clip => clip.Id));
            var highlights = Assert.IsType<SearchHighlights>(model.Highlights);
            var shown = model.FilteredItems[0];
            Assert.Equal(new SearchHighlightRange(0, 6),
                Assert.Single(highlights.For(shown, SearchHighlightField.Title, shown.DisplayTitle)));
            Assert.All(model.FilteredItems.Skip(1), clip =>
                Assert.Empty(highlights.For(clip, SearchHighlightField.Title, clip.DisplayTitle)));
        });
    }

    /// <summary>Keeps the published range available across a deferred refresh and later buffer reuse.</summary>
    [Fact]
    public Task ClearSearchDoesNotReuseThePublishedRangePayload()
    {
        var capturedAt = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Local);
        var clips = Enumerable.Range(0, 6).Select(index => new ClipItem
        {
            Type = ClipItemType.Text,
            Text = $"synthetic card {index}",
            CreatedAt = capturedAt.AddSeconds(-index)
        }).ToArray();
        var settings = new AppSettings { PopupItemLimit = 4 };

        return WithSpaceSearchAsync(clips, settings, async (model, platform, token) =>
        {
            await PublishCurrentSearchAsync(model, platform, token);
            var firstPage = model.FilteredItems.ToArray();
            IList? added = null;
            Task? wait = null;
            model.FilteredItems.CollectionChanged += (_, change) =>
            {
                if (change.Action == NotifyCollectionChangedAction.Add && added is null)
                {
                    added = change.NewItems;
                    settings.PopupItemLimit = 2;
                    wait = model.AwaitSearchAsync(token);
                    Assert.False(wait.IsCompleted);
                }
            };

            model.SearchText = "no result";
            await PublishCurrentSearchAsync(model, platform, token);
            Assert.Empty(model.FilteredItems);
            model.SearchText = string.Empty;
            Assert.NotNull(wait);
            await wait;
            Assert.NotNull(added);
            Assert.Equal(firstPage.Take(2), model.FilteredItems);
            Assert.Equal(firstPage, added.Cast<ClipItem>());

            settings.PopupItemLimit = clips.Length;
            Assert.Equal(clips.Select(clip => clip.Id), model.FilteredItems.Select(clip => clip.Id));
            Assert.Equal(firstPage, added.Cast<ClipItem>());
        });
    }

    /// <summary>Measures a warm literal query and clearing it on the same synthetic 10,000-card history.</summary>
    /// <param name="pageSize">The limit of the restored unfiltered page</param>
    [Theory]
    [InlineData(200)]
    [InlineData(1000)]
    public Task WarmSearchAndClearMeasurement(int pageSize)
    {
        var directory = Environment.GetEnvironmentVariable("CLIPBOARDPAL_SEARCH_EFFICIENCY_DIR");
        if (string.IsNullOrEmpty(directory))
        {
            return Task.CompletedTask;
        }

        const int historySize = 10_000;
        const int matchIndex = 87;
        const int warmupCount = 64;
        const int sampleCount = 256;
        const string query = "needle";
        var capturedAt = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Local);
        var clips = Enumerable.Range(0, historySize).Select(index => new ClipItem
        {
            Type = ClipItemType.Text,
            Text = index == matchIndex ? $"synthetic {query} {index}" : $"synthetic card {index}",
            SourceApp = "SyntheticEditor.exe",
            CreatedAt = capturedAt.AddSeconds(-index)
        }).ToArray();
        var settings = new AppSettings { MaxHistoryItems = historySize, PopupItemLimit = pageSize };
        var expectedPage = clips.Take(pageSize).Select(clip => clip.Id).ToArray();

        return WithSpaceSearchAsync(clips, settings, async (model, platform, token) =>
        {
            await PublishCurrentSearchAsync(model, platform, token);
            Assert.Equal(historySize, model.Items.Count);
            model.SearchText = query;
            await PublishCurrentSearchAsync(model, platform, token);
            model.SearchText = string.Empty;
            await PublishCurrentSearchAsync(model, platform, token);

            MainViewModel.SearchTiming? timing = null;
            model.SearchTimingObserver = sample => timing = sample;
            var rows = new List<string>(2 * sampleCount + 1)
            {
                "sample,operation,total_ms,match_ms,publish_ms,allocated_bytes"
            };
            for (var index = -warmupCount; index < sampleCount; index++)
            {
                timing = null;
                var beforeSearch = GC.GetTotalAllocatedBytes(precise: true);
                var start = Stopwatch.GetTimestamp();
                model.SearchText = query;
                await PublishCurrentSearchAsync(model, platform, token);
                var searchMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                var searchBytes = GC.GetTotalAllocatedBytes(precise: true) - beforeSearch;
                var search = Assert.IsType<MainViewModel.SearchTiming>(timing);
                Assert.Equal(0, search.CaptureTurns);
                Assert.Equal(clips[matchIndex].Id, Assert.Single(model.FilteredItems).Id);
                Assert.False(model.SearchHasError);

                timing = null;
                var beforeClear = GC.GetAllocatedBytesForCurrentThread();
                start = Stopwatch.GetTimestamp();
                model.SearchText = string.Empty;
                var clearMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                var clearBytes = GC.GetAllocatedBytesForCurrentThread() - beforeClear;
                var clear = Assert.IsType<MainViewModel.SearchTiming>(timing);
                Assert.False(model.IsSearching);
                Assert.Equal(expectedPage, model.FilteredItems.Select(clip => clip.Id));

                if (index >= 0)
                {
                    rows.Add(FormattableString.Invariant(
                        $"{index},search,{searchMs:F6},{search.MatchMs:F6},{search.ApplyMs:F6},{searchBytes}"));
                    rows.Add(FormattableString.Invariant($"{index},clear,{clearMs:F6},0,{clear.ApplyMs:F6},{clearBytes}"));
                }
            }
            await File.WriteAllLinesAsync(Path.Combine(directory, $"search-efficiency-{pageSize}.csv"), rows, token);
        }, fixtureLimit: TimeSpan.FromSeconds(45));
    }
}
