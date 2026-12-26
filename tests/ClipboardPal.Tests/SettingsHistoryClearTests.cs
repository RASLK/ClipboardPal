using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Rendering.Composition;
using Avalonia.VisualTree;
using Avalonia.Interactivity;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Core.ViewModels;

namespace ClipboardPal.Tests;

public sealed partial class PanelInteractionTests
{
    /// <summary>Drive real settings, the owned dialog, persistence and a storage worker from the same headless session.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task HistoryClearReviewsTheWholeProfileAndRejectsLateMeasurements(bool finishBeforeClear) =>
        WithPanelAsync(SampleCards(3), async (_, model, _, platform, token) =>
        {
            var path = Path.Combine(AppDataPaths.Root, $"settings-clear-{Guid.NewGuid():N}.json");
            await using var settings = new SettingsService(path);
            var localization = new LocalizationService();
            var preferences = new SettingsViewModel(settings, model, new ClearStartup(), platform, localization, null!, platform);
            var reading = new TaskCompletionSource<HistoryStorageUsage>(TaskCreationOptions.RunContinuationsAsynchronously);
            var oldUsage = new HistoryStorageUsage(3400, 2450, 2800, 0);
            var calls = 0;
            var owner = new SettingsWindow(preferences, _ =>
            {
                calls++;
                return calls == 1 ? reading.Task : Task.FromResult(new HistoryStorageUsage(0, 0, 0, 0));
            });
            owner.Show();
            try
            {
                owner.GetControl<TabControl>("SettingsTabs").SelectedItem = owner.GetControl<TabItem>("HistoryTab");
                await SettleLayoutAsync(owner);
                var measure = owner.GetControl<Button>("StorageMeasureButton");
                var sizes = owner.GetControl<Grid>("StorageUsageResult");
                var status = owner.GetControl<TextBlock>("HistoryClearStatus");
                var open = owner.GetControl<Button>("ReviewHistoryClearButton");
                Assert.True(open.IsEffectivelyVisible && open.IsEffectivelyEnabled);
                measure.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (finishBeforeClear)
                {
                    reading.SetResult(oldUsage);
                    await WaitForPreviewAsync(() => sizes.IsVisible, token);
                }
                Assert.Equal(1, calls);

                model.SearchText = "synthetic 001";
                await model.AwaitSearchAsync(token);
                Assert.Single(model.FilteredItems);
                var first = await OpenClearDialogAsync(open, token);
                Assert.Equal("3", first.GetControl<TextBlock>("TotalValue").Text);
                model.AddCaptured(new ClipItem { Text = "synthetic later", Hash = "later" });
                await AcceptClearDialogAsync(preferences, first, token);
                Assert.Equal(localization["history.purge.stale"], status.Text);
                Assert.True(status.IsVisible);
                Assert.Equal(4, model.Items.Count);
                Assert.Equal(finishBeforeClear, sizes.IsVisible);
                await model.SaveNowAsync(token);
                Assert.Null(model.HistoryError);
                Assert.Equal(4, (await new HistoryStore().LoadAsync()).Count);

                var second = await OpenClearDialogAsync(open, token);
                Assert.Equal("4", second.GetControl<TextBlock>("TotalValue").Text);
                await AcceptClearDialogAsync(preferences, second, token);
                Assert.Equal(localization["history.purge.done"], status.Text);
                Assert.Empty(model.Items);
                Assert.Empty(model.FilteredItems);
                Assert.Empty(await new HistoryStore().LoadAsync());
                Assert.Empty(platform.CopiedText);
                Assert.False(sizes.IsVisible);
                if (!finishBeforeClear)
                {
                    Assert.False(measure.IsEnabled);
                    reading.SetResult(oldUsage);
                }
                await WaitForPreviewAsync(() => measure.IsEnabled, token);
                Assert.False(sizes.IsVisible);
                measure.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await WaitForPreviewAsync(() => sizes.IsVisible, token);
                Assert.Equal("0 B", owner.GetControl<TextBlock>("StorageHistoryValue").Text);
                Assert.Equal(2, calls);
                localization.SetLanguage(UiLanguage.Russian);
                Assert.Equal(localization["history.purge.done"], status.Text);
            }
            finally
            {
                reading.TrySetResult(oldUsage);
                owner.Close();
            }
        }, budget: TimeSpan.FromSeconds(20));

    /// <summary>A missing or closed settings owner cannot authorize erasure, even if a stale dialog returns true.</summary>
    [Fact]
    public Task HistoryClearRejectsMissingAndDetachedPresenters() =>
        WithPanelAsync(SampleCards(2), async (_, model, _, platform, token) =>
        {
            await using var settings = new SettingsService(Path.Combine(AppDataPaths.Root, $"settings-closed-{Guid.NewGuid():N}.json"));
            var preferences = new SettingsViewModel(settings, model, new ClearStartup(), platform, new LocalizationService(),
                null!, platform);
            await preferences.ClearAllHistoryCommand.ExecuteAsync(null).WaitAsync(token);
            Assert.Equal(2, model.Items.Count);
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            preferences.ConfirmHistoryClearAsync = preview =>
            {
                Assert.Equal(2, preview.Total);
                entered.SetResult();
                return result.Task;
            };
            var pending = preferences.ClearAllHistoryCommand.ExecuteAsync(null);
            await entered.Task.WaitAsync(token);
            preferences.Detach();
            result.SetResult(true);
            await pending.WaitAsync(token);
            Assert.Equal(2, model.Items.Count);
            Assert.Equal(2, (await new HistoryStore().LoadAsync()).Count);
            Assert.Empty(platform.CopiedText);
        });

    /// <summary>Observe only the owned confirmation opened by the settings command.</summary>
    private static async Task<HistoryClearWindow> OpenClearDialogAsync(Button open, CancellationToken token)
    {
        var shown = new TaskCompletionSource<HistoryClearWindow>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = Window.WindowOpenedEvent.AddClassHandler<HistoryClearWindow>((window, _) => shown.TrySetResult(window));
        var host = Assert.IsType<SettingsWindow>(TopLevel.GetTopLevel(open));
        open.BringIntoView();
        await SettleLayoutAsync(host);
        await ElementComposition.GetElementVisual(host)!.Compositor.RequestCommitAsync().WaitAsync(token);
        var point = open.TranslatePoint(new Point(open.Bounds.Width / 2, open.Bounds.Height / 2), host)!.Value;
        var hit = host.InputHitTest(point) as Visual;
        Assert.Same(open, hit?.GetSelfAndVisualAncestors().OfType<Button>().FirstOrDefault());
        Assert.NotNull(open.Command);
        host.MouseDown(point, MouseButton.Left);
        host.MouseUp(point, MouseButton.Left);
        var dialog = await shown.Task.WaitAsync(TimeSpan.FromSeconds(4), token);
        await SettleLayoutAsync(dialog);
        return dialog;
    }

    /// <summary>Wait until the dialog and all command effects have finished on the settings dispatcher.</summary>
    private static async Task AcceptClearDialogAsync(SettingsViewModel preferences, HistoryClearWindow dialog,
        CancellationToken token)
    {
        var operation = Assert.IsAssignableFrom<Task>(preferences.ClearAllHistoryCommand.ExecutionTask);
        dialog.GetControl<Button>("ConfirmButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await operation.WaitAsync(token);
        Assert.False(dialog.IsVisible);
    }

    /// <summary>Keep settings initialization independent of system login items.</summary>
    private sealed class ClearStartup : IAutostartService
    {
        public bool IsEnabled => false;

        /// <summary>Fail the test if viewing storage attempts to change login behavior.</summary>
        public void SetEnabled(bool enabled) => throw new InvalidOperationException();
    }
}
