using System.Text.Json;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Core.ViewModels;

namespace ClipboardPal.Tests;

[Collection("History profile")]
public sealed class HistorySnapshotTests
{
    /// <summary>Keeps mutations after capture out of both history files while preserving unknown fields and unavailable cards.</summary>
    [Fact]
    public async Task QueuedSaveUsesTheCardValuesFromItsDispatcherTurn()
    {
        Assert.Equal(Environment.GetEnvironmentVariable("CLIPBOARDPAL_DATA_DIR"), AppDataPaths.Root);
        AppDataPaths.EnsureCreated();
        var primary = AppDataPaths.HistoryFile;
        var recovery = Path.Combine(AppDataPaths.BackupsDirectory, "history-last-good.json");
        var previousPrimary = File.Exists(primary) ? await File.ReadAllBytesAsync(primary) : null;
        var previousRecovery = File.Exists(recovery) ? await File.ReadAllBytesAsync(recovery) : null;
        var previousPreviewLength = ClipItem.GlobalPreviewLength;
        try
        {
            await File.WriteAllTextAsync(primary, """
                {"schemaVersion":3,"futureEnvelope":{"value":7},"items":[
                  {"Id":"00000000-0000-0000-0000-000000000001","Type":"text","Text":"first fixture","Hash":"first",
                   "CreatedAt":"2026-01-02T03:04:05","SourceApp":"fixture source","ImagePath":"fixture.png","OcrText":"fixture OCR",
                   "FullImageOcrText":"fixture full OCR","LinkUrl":"https://example.invalid","LinkPreviewTitle":"original title",
                   "LinkPreviewDescription":"fixture description","Title":"fixture title","IsPinned":true,
                   "IsQueued":true,"QueuedAt":"2026-01-02T03:04:06","QueuePosition":0,"futureItem":{"value":11}},
                  {"Id":"00000000-0000-0000-0000-000000000002","Text":"second fixture","IsQueued":true,"QueuePosition":1},
                  {"Id":"00000000-0000-0000-0000-000000000003","Type":"image","IsQueued":true,"QueuePosition":2,
                   "futureImage":{"value":13}},
                  {"Id":"00000000-0000-0000-0000-000000000004","Text":"trash fixture","IsInTrash":true}]}
                """);
            var store = new HistoryStore();
            var barrierItems = await store.LoadAsync();
            var ui = new PanelStandIn();
            await using var model = new MainViewModel(store, new AppSettings(), new ClipQueueService(), null!, null!, null!,
                ui, ui, new LocalizationService());
            Assert.True(await model.FlushForExportAsync(CancellationToken.None));

            var first = model.Items.Single(item => item.Text == "first fixture");
            var second = model.Items.Single(item => item.Text == "second fixture");
            var trashed = Assert.Single(model.TrashItems);
            trashed.TrashedAt = DateTime.Now;
            var expected = JsonSerializer.SerializeToElement(new List<ClipItem> { first, second, trashed }, AppJson.HistoryType);
            using var releaseWrite = new ManualResetEventSlim();
            var barrierEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            // Block the storage gate before the panel queues a second write. No scheduled save observes these plain property setters.
            var barrier = store.SaveAsync(WaitForRelease());
            try
            {
                await barrierEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                var writing = model.FlushForExportAsync(CancellationToken.None);
                Assert.False(writing.IsCompleted);
                first.QueuePosition = 1;
                second.QueuePosition = 0;
                first.LinkPreviewTitle = "later title";
                trashed.TrashedAt = null;

                releaseWrite.Set();
                Assert.True(await writing.WaitAsync(TimeSpan.FromSeconds(5)));

                foreach (var path in new[] { primary, recovery })
                {
                    using var document = JsonDocument.Parse(await File.ReadAllBytesAsync(path));
                    var root = document.RootElement;
                    Assert.Equal(7, root.GetProperty("futureEnvelope").GetProperty("value").GetInt32());
                    var saved = root.GetProperty("items");
                    Assert.Equal(4, saved.GetArrayLength());
                    AssertClipValues(expected[0], saved[0], unknownPropertyCount: 1);
                    AssertClipValues(expected[1], saved[1]);
                    AssertClipValues(expected[2], saved[2]);
                    Assert.Equal(11, saved[0].GetProperty("futureItem").GetProperty("value").GetInt32());
                    Assert.Equal(2L, saved[3].GetProperty("QueuePosition").GetInt64());
                    Assert.Equal(13, saved[3].GetProperty("futureImage").GetProperty("value").GetInt32());

                    var decoded = saved.Deserialize(AppJson.HistoryType)!;
                    var encoded = JsonSerializer.SerializeToElement(decoded, AppJson.HistoryType);
                    for (var index = 0; index < expected.GetArrayLength(); index++)
                    {
                        Assert.True(JsonElement.DeepEquals(expected[index], encoded[index]));
                    }
                }
            }
            finally
            {
                releaseWrite.Set();
                await barrier;
            }

            // Hold the writer while the caller mutates the original history objects.
            IEnumerable<ClipItem> WaitForRelease()
            {
                barrierEntered.SetResult();
                if (!releaseWrite.Wait(TimeSpan.FromSeconds(10)))
                {
                    throw new TimeoutException("The synthetic storage barrier was not released.");
                }
                foreach (var clip in barrierItems)
                {
                    yield return clip;
                }
            }
        }
        finally
        {
            await RestoreFixtureFileAsync(primary, previousPrimary);
            await RestoreFixtureFileAsync(recovery, previousRecovery);
            ClipItem.GlobalPreviewLength = previousPreviewLength;
        }
    }

    /// <summary>Compares every modeled serialized property of a card while allowing its unknown fields.</summary>
    private static void AssertClipValues(JsonElement expected, JsonElement saved, int unknownPropertyCount = 0)
    {
        Assert.Equal(expected.EnumerateObject().Count() + unknownPropertyCount, saved.EnumerateObject().Count());
        foreach (var property in expected.EnumerateObject())
        {
            Assert.True(JsonElement.DeepEquals(property.Value, saved.GetProperty(property.Name)), property.Name);
        }
    }

    /// <summary>Restores an optional file of the synthetic profile.</summary>
    private static async Task RestoreFixtureFileAsync(string path, byte[]? original)
    {
        if (original is null)
        {
            File.Delete(path);
        }
        else
        {
            await File.WriteAllBytesAsync(path, original);
        }
    }

    private sealed class PanelStandIn : ITrayFeedbackService, IUiDispatcher
    {
        /// <summary>Leaves the system tray unused in the test.</summary>
        public void SetVisible(bool visible) { }

        /// <summary>Leaves the system tray unused in the test.</summary>
        public void AnimateCopy() { }

        /// <summary>Lets the fixture run the capture synchronously on the simulated dispatcher.</summary>
        public bool CheckAccess() => true;

        /// <summary>Invokes a callback inline for the simulated dispatcher.</summary>
        public void Post(Action action) => action();

        /// <summary>Invokes a callback inline and returns its completion.</summary>
        public Task InvokeAsync(Action action)
        {
            action();
            return Task.CompletedTask;
        }
    }
}
