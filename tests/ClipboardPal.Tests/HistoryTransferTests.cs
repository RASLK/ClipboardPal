using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Core.ViewModels;

namespace ClipboardPal.Tests;

public sealed partial class SettingsStorageUsageTests
{
    /// <summary>Keeps shutdown pending until a cancelled writer finishes its staging cleanup.</summary>
    [Fact]
    public async Task HistoryTransferQuitWaitsForStagingCleanupAndRejectsLateStarts()
    {
        var transfers = new HistoryTransferLifetime();
        using var request = new CancellationTokenSource();
        var cleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var released = false;
        var pending = transfers.RunAsync(request, async token =>
        {
            try
            {
                await Task.Delay(Timeout.Infinite, token);
                return default;
            }
            finally
            {
                await cleanup.Task;
                released = true;
            }
        });
        var quit = transfers.StopAsync();
        Assert.True(request.IsCancellationRequested);
        Assert.False(quit.IsCompleted);
        cleanup.SetResult();
        await quit.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(released);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        using var late = new CancellationTokenSource();
        await Assert.ThrowsAsync<InvalidOperationException>(() => transfers.RunAsync(late,
            _ => Task.FromResult(new HistoryArchiveSummary())));
    }

    /// <summary>Drives both commands through the actual settings view with an isolated disk fixture and fake local picker.</summary>
    [Fact]
    public async Task HistoryTransferSettingsFlushBeforeExportAndLeaveTheActiveProfileIntact()
    {
        var session = HeadlessTestHost.For<PanelInteractionTests.PanelApplication>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await session.Dispatch(async () =>
        {
            Assert.Equal(Environment.GetEnvironmentVariable("CLIPBOARDPAL_DATA_DIR"), AppDataPaths.Root);
            var original = File.Exists(AppDataPaths.SettingsFile) ? await File.ReadAllBytesAsync(AppDataPaths.SettingsFile) : null;
            var fixture = Directory.CreateTempSubdirectory("clipboardpal-transfer-ui-");
            try
            {
                var root = fixture.CreateSubdirectory("current").FullName;
                var restored = Path.Combine(fixture.FullName, "restored");
                var archive = Path.Combine(fixture.FullName, "copy.clipboardpal");
                await using var settings = new SettingsService();
                settings.Settings.MaxHistoryItems = 105_000;
                var loc = new LocalizationService();
                var platform = new SettingsPlatform();
                var model = new SettingsViewModel(settings, null!, platform, platform, loc, null!, null!);
                var window = new SettingsWindow(model)
                {
                    ChooseTransferPaths = (restore, _) => Task.FromResult<SettingsWindow.HistoryTransferPaths?>(
                        new(restore ? restored : root, archive)),
                    FlushHistoryForArchive = _ => Task.FromResult(false)
                };
                window.Show();
                try
                {
                    var tabs = window.FindControl<TabControl>("SettingsTabs")!;
                    tabs.SelectedItem = window.FindControl<TabItem>("HistoryTab")!;
                    await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                    Assert.Equal(105_000, settings.Settings.MaxHistoryItems);
                    var export = window.FindControl<Button>("ArchiveExport")!;
                    var restore = window.FindControl<Button>("ArchiveRestore")!;
                    var status = window.FindControl<TextBlock>("ArchiveStatus")!;
                    export.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.False(File.Exists(archive));
                    Assert.Equal(loc["archive.flushFailed"], status.Text);
                    var current = Path.Combine(root, "history.json");
                    window.FlushHistoryForArchive = async token =>
                    {
                        await File.WriteAllTextAsync(current, """[{"Type":"text","Text":"sample"}]""", token);
                        return true;
                    };
                    export.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await WaitUntilAsync(() => export.IsEnabled, timeout.Token);
                    Assert.True(File.Exists(archive));
                    Assert.Equal(string.Format(loc["archive.exported"], "copy.clipboardpal", 1, 0), status.Text);
                    var before = await File.ReadAllBytesAsync(current);
                    restore.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await WaitUntilAsync(() => restore.IsEnabled, timeout.Token);
                    Assert.Equal(string.Format(loc["archive.restored"], "restored", 1, 0), status.Text);
                    Assert.Equal(before, await File.ReadAllBytesAsync(current));
                    var saved = await File.ReadAllBytesAsync(Path.Combine(restored, "history.json"));
                    restore.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await WaitUntilAsync(() => restore.IsEnabled, timeout.Token);
                    Assert.Equal(loc["archive.restoreFailed"], status.Text);
                    Assert.Equal(saved, await File.ReadAllBytesAsync(Path.Combine(restored, "history.json")));
                }
                finally
                {
                    window.Close();
                }
            }
            finally
            {
                fixture.Delete(true);
                if (original is null)
                    File.Delete(AppDataPaths.SettingsFile);
                else
                    await File.WriteAllBytesAsync(AppDataPaths.SettingsFile, original);
            }
            return true;
        }, timeout.Token);
    }
}

public sealed partial class QueueOrderTests
{
    /// <summary>Exercises the app's initial retention, a new capture, save, reopen and normal retention after review.</summary>
    [Fact]
    public async Task HistoryTransferFirstCapturePreservesRestoredClipsAndOldTrash()
    {
        using var profile = new QueueProfile();
        var fixture = Directory.CreateTempSubdirectory("clipboardpal-transfer-load-");
        try
        {
            var root = fixture.CreateSubdirectory("active").FullName;
            var restored = Path.Combine(fixture.FullName, "new");
            var archive = Path.Combine(fixture.FullName, "saved.clipboardpal");
            var clips = Enumerable.Range(0, 301).Select(index =>
                TextClip($"sample {index}", DateTime.Today.AddMinutes(-index), queued: false)).ToList();
            var deleted = TextClip("old trash", DateTime.Today.AddDays(-105), queued: false);
            deleted.IsInTrash = true;
            deleted.TrashedAt = DateTime.Today.AddDays(-99);
            clips.Add(deleted);
            await File.WriteAllTextAsync(Path.Combine(root, "history.json"), JsonSerializer.Serialize(clips, AppJson.HistoryType));
            await HistoryArchive.ExportAsync(root, archive);
            await HistoryArchive.RestoreAsync(archive, restored);
            // The test module fixes the local data root at process startup. This text-only fixture has no path references.
            File.Copy(Path.Combine(restored, "history.json"), AppDataPaths.HistoryFile);
            var settings = JsonSerializer.Deserialize(await File.ReadAllBytesAsync(Path.Combine(restored, "settings.json")),
                AppJson.SettingsType)!;
            Assert.False(settings.ClipboardMonitoringEnabled);
            Assert.Equal(DateTime.MaxValue, settings.RestoredTrashReviewUntilUtc);
            DateTime? end;
            await using (var model = await LoadModelAsync(settings))
            {
                end = settings.RestoredTrashReviewUntilUtc;
                Assert.InRange(end!.Value, DateTime.UtcNow.AddDays(29), DateTime.UtcNow.AddDays(31));
                Assert.Equal(deleted.TrashedAt, Assert.Single(model.TrashItems).TrashedAt);
                settings.ClipboardMonitoringEnabled = true;
                var added = TextClip("new capture", DateTime.Now, queued: false);
                added.Hash = HistoryStore.Sha256Text(added.Text!);
                model.AddCaptured(added);
                Assert.Equal(302, model.Items.Count);
            }
            await using (var reopened = await LoadModelAsync(settings))
            {
                Assert.Equal(end, settings.RestoredTrashReviewUntilUtc);
                Assert.Equal(deleted.Id, Assert.Single(reopened.TrashItems).Id);
                Assert.Empty(clips.Take(301).Select(clip => clip.Id).Except(reopened.Items.Select(clip => clip.Id)));
            }
            settings.RestoredTrashReviewUntilUtc = DateTime.UtcNow.AddMinutes(-1);
            await using var expired = await LoadModelAsync(settings);
            Assert.Empty(expired.TrashItems);
            Assert.Equal(302, expired.Items.Count);
        }
        finally
        {
            fixture.Delete(true);
        }
    }
}
