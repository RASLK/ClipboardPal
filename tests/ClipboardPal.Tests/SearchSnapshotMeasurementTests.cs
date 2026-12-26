using System.Diagnostics;
using System.Globalization;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Core.ViewModels;

namespace ClipboardPal.Tests;

public sealed partial class SearchTests
{
    /// <summary>Measures cold model searches against the same history at different snapshot densities.</summary>
    /// <param name="scope">Snapshot case selecting full history, collection membership, or excluded sources</param>
    [Theory]
    [InlineData("history")]
    [InlineData("collection")]
    [InlineData("excluded")]
    public Task ColdSearchSnapshotMeasurement(string scope)
    {
        var directory = Environment.GetEnvironmentVariable("CLIPBOARDPAL_SNAPSHOT_SAMPLE_DIR");
        if (string.IsNullOrEmpty(directory))
        {
            return Task.CompletedTask;
        }

        const int historySize = 10_000;
        const int warmupCount = 8;
        const int sampleCount = 64;
        var captureTime = new DateTime(
            year: 2026,
            month: 1,
            day: 1,
            hour: 12,
            minute: 0,
            second: 0,
            kind: DateTimeKind.Local);
        var clips = Enumerable.Range(0, historySize).Select(index => new ClipItem
        {
            Type = ClipItemType.Text,
            Text = index % 777 == 0 ? $"synthetic needle {index}" : $"synthetic card {index}",
            SourceApp = "SyntheticEditor.exe",
            CreatedAt = captureTime.AddSeconds(-index)
        }).ToArray();
        var settings = new AppSettings
        {
            MaxHistoryItems = historySize,
            HideExcludedAppHistory = scope == "excluded",
            ExcludedApps = "syntheticeditor"
        };
        var members = clips.Where((_, index) => index % 777 == 0 && index % 2 == 0).ToArray();
        var expected = scope switch
        {
            "history" => clips.Where((_, index) => index % 777 == 0).Select(clip => clip.Id).ToArray(),
            "collection" => members.Select(clip => clip.Id).ToArray(),
            _ => Array.Empty<Guid>()
        };

        return WithSpaceSearchAsync(
            items: clips,
            settings: settings,
            scenario: async (model, platform, token) =>
        {
            await PublishCurrentSearchAsync(model, platform, token);
            Assert.Equal(historySize, model.Items.Count);
            if (scope == "collection")
            {
                var ids = members.Reverse().Select(clip => clip.Id).ToArray();
                Assert.True(model.OpenCollection(new ClipList(
                    Id: Guid.NewGuid(),
                    Name: "Synthetic collection",
                    Kind: ClipListKind.Collection,
                    ItemIds: ids)));
                await PublishCurrentSearchAsync(model, platform, token);
            }

            model.SearchText = "synthetic needle";
            await PublishCurrentSearchAsync(model, platform, token);
            Assert.Equal(expected, model.FilteredItems.Select(clip => clip.Id));

            MainViewModel.SearchTiming? timing = null;
            model.SearchTimingObserver = sample => timing = sample;
            var rows = new List<string>(sampleCount + 1)
            {
                "sample,total_ms,debounce_ms,worker_queue_ms,prepare_ms,capture_ms,capture_queue_ms,capture_read_ms," +
                "capture_turns,match_ms,publish_queue_ms,publish_ms,capture_allocated_bytes,total_allocated_bytes"
            };
            for (var index = -warmupCount; index < sampleCount; index++)
            {
                timing = null;
                var allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
                var start = Stopwatch.GetTimestamp();
                model.RefreshFilter();
                await PublishCurrentSearchAsync(model, platform, token);
                var totalMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                var allocated = GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore;

                Assert.NotNull(timing);
                Assert.True(timing.CaptureTurns > 1);
                Assert.False(model.SearchHasError);
                Assert.Equal(expected, model.FilteredItems.Select(clip => clip.Id));
                if (index >= 0)
                {
                    rows.Add(string.Create(CultureInfo.InvariantCulture,
                        $"{index},{totalMs:F6},{timing.DelayMs:F6},{timing.WorkerQueueMs:F6},{timing.PrepareMs:F6},{timing.CaptureMs:F6},{timing.CaptureQueueMs:F6},{timing.CaptureReadMs:F6},{timing.CaptureTurns},{timing.MatchMs:F6},{timing.ApplyQueueMs:F6},{timing.ApplyMs:F6},{timing.CaptureAllocatedBytes},{allocated}"));
                }
            }

            await File.WriteAllLinesAsync(Path.Combine(directory, $"snapshot-{scope}.csv"), rows, token);
        },
            fixtureLimit: TimeSpan.FromSeconds(45));
    }
}
