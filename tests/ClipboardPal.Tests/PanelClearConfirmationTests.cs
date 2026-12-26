using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Rendering.Composition;
using Avalonia.VisualTree;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Core.ViewModels;

namespace ClipboardPal.Tests;

public sealed partial class PanelInteractionTests
{
    /// <summary>A failed write cannot be reported as a successful tray clear, even with no visible history panel.</summary>
    [Fact]
    public Task PanelClearConfirmationShowsAStorageFailureWithoutLosingCards() =>
        WithPanelAsync(PanelClearSamples(), async (window, model, _, platform, token) =>
        {
            window.HidePanel();
            var before = model.Items.ToArray();
            var primary = await File.ReadAllBytesAsync(AppDataPaths.HistoryFile, token);
            var recovery = await File.ReadAllBytesAsync(AppDataPaths.HistoryRecoveryFile, token);
            var blocker = AppDataPaths.HistoryFile + ".tmp";
            Directory.CreateDirectory(blocker);
            try
            {
                var previews = new List<HistoryClearWindow>();
                using var observer = ObservePanelClearPreviews(previews);
                window.RequestPanelClear(fromTray: true);
                var preview = Assert.Single(previews);
                await SettleLayoutAsync(preview);
                ClickPanelClearAction(preview, "ConfirmButton");
                var status = preview.GetControl<TextBlock>("ClearStatus");
                while (preview.IsVisible && (!status.IsVisible || status.Text == model.Loc["history.purge.busy"]))
                {
                    await Task.Delay(10, token);
                }
                Assert.True(preview.IsVisible);
                Assert.False(preview.GetControl<Button>("ConfirmButton").IsEnabled);
                Assert.Equal(model.Loc["history.purge.failed"], status.Text);
                Assert.Equal(before, model.Items);
                Assert.Single(model.TrashItems);
                Assert.Equal(primary, await File.ReadAllBytesAsync(AppDataPaths.HistoryFile, token));
                Assert.Equal(recovery, await File.ReadAllBytesAsync(AppDataPaths.HistoryRecoveryFile, token));
                preview.Close();
                Assert.False(window.IsPanelOnScreen);
                Assert.Empty(platform.CopiedText);
            }
            finally
            {
                Directory.Delete(blocker);
            }
        });

    /// <summary>Confirms exactly the unpinned history through the options menu, including results hidden by search.</summary>
    [Fact]
    public Task PanelClearConfirmationReviewsUnpinnedHistoryOutsideTheSearch() =>
        WithPanelAsync(PanelClearSamples(), async (window, model, settings, platform, token) =>
        {
            settings.SkipTrash = true;
            model.ToggleQueueCommand.Execute(model.Items.Single(item => item.Text == "synthetic 002"));
            model.SearchText = "synthetic 001";
            await model.AwaitSearchAsync(token);
            await SettleLayoutAsync(window);
            Assert.Single(model.FilteredItems);

            var previews = new List<HistoryClearWindow>();
            using var observer = ObservePanelClearPreviews(previews);
            await SelectPanelClearOptionAsync(window, model, usePointer: true);
            var preview = Assert.Single(previews);
            await SettleLayoutAsync(preview);

            Assert.Equal(model.Loc["history.panelClear.unpinned.title"], preview.Title);
            Assert.Equal("2", preview.GetControl<TextBlock>("TotalValue").Text);
            Assert.Equal("1", preview.GetControl<TextBlock>("QueuedValue").Text);
            Assert.True(preview.GetControl<TextBlock>("QueuedLabel").IsEffectivelyVisible);
            Assert.False(preview.GetControl<Grid>("FullHistoryCounts").IsVisible);
            Assert.True(preview.GetControl<Button>("CancelButton").IsFocused);
            Assert.False(preview.GetControl<Button>("ConfirmButton").IsDefault);
            Assert.Equal(3, model.Items.Count);
            Assert.Single(model.TrashItems);

            await ConfirmPanelClearAsync(preview);
            Assert.False(preview.IsVisible);
            Assert.True(Assert.Single(model.Items).IsPinned);
            Assert.Single(model.TrashItems);
            Assert.Equal(0, model.QueueCount);
            Assert.Empty(platform.CopiedText);
            Assert.Equal(0, platform.PasteCount);

            window.RequestPanelClear(fromTray: true);
            Assert.Single(previews);
        });

    /// <summary>Checks that trash requires separate confirmation even when ordinary removal is reversible.</summary>
    [Fact]
    public Task PanelClearConfirmationCanCancelAndReopenTrash() =>
        WithPanelAsync(PanelClearSamples(), async (window, model, settings, platform, _) =>
        {
            settings.SkipTrash = false;
            model.SetSpaceCommand.Execute(PanelSpace.Trash);
            var previews = new List<HistoryClearWindow>();
            using var observer = ObservePanelClearPreviews(previews);

            await SelectPanelClearOptionAsync(window, model);
            var first = Assert.Single(previews);
            await SettleLayoutAsync(first);
            Assert.Equal(model.Loc["history.panelClear.trash.title"], first.Title);
            Assert.Equal("1", first.GetControl<TextBlock>("TotalValue").Text);
            Assert.False(first.GetControl<TextBlock>("QueuedLabel").IsEffectivelyVisible);
            ClickPanelClearAction(first, "CancelButton");
            Assert.False(first.IsVisible);
            Assert.Single(model.TrashItems);

            window.ShowPanel();
            await SettleLayoutAsync(window);
            // Opening a different panel session may reset the selected tab.
            model.SetSpaceCommand.Execute(PanelSpace.Trash);
            await SelectPanelClearOptionAsync(window, model);
            var second = previews[1];
            await SettleLayoutAsync(second);
            await ConfirmPanelClearAsync(second);
            Assert.False(second.IsVisible);
            Assert.Empty(model.TrashItems);
            Assert.Equal(3, model.Items.Count);
            Assert.Empty(platform.CopiedText);
        });

    /// <summary>Rejects an old preview after another copy and keeps the reason available after repeated requests.</summary>
    [Fact]
    public Task PanelClearConfirmationRejectsNewCopyAndRepeat() =>
        WithPanelAsync(SampleCards(2), async (window, model, settings, platform, _) =>
        {
            settings.SkipTrash = true;
            var previews = new List<HistoryClearWindow>();
            using var observer = ObservePanelClearPreviews(previews);

            window.RequestPanelClear(fromTray: false);
            var first = Assert.Single(previews);
            await SettleLayoutAsync(first);
            window.RequestPanelClear(fromTray: true);
            Assert.Single(previews);
            model.AddCaptured(new ClipItem { Text = "synthetic later", Hash = "synthetic-later" });
            ClickPanelClearAction(first, "ConfirmButton");

            var status = first.GetControl<TextBlock>("ClearStatus");
            Assert.True(first.IsVisible);
            Assert.True(status.IsVisible);
            Assert.Equal(model.Loc["history.panelClear.stale"], status.Text);
            var disabled = first.GetControl<Button>("ConfirmButton");
            Assert.False(disabled.IsEnabled);
            disabled.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(3, model.Items.Count);

            first.Close();
            window.RequestPanelClear(fromTray: true);
            var renewed = previews[1];
            Assert.Equal("3", renewed.GetControl<TextBlock>("TotalValue").Text);
            renewed.Close();
            Assert.Equal(3, model.Items.Count);
            Assert.Empty(platform.CopiedText);
        });

    /// <summary>Uses the tray route while the panel is hidden and last showed the trash.</summary>
    [Fact]
    public Task PanelClearConfirmationFromTrayLeavesThePanelHidden() =>
        WithPanelAsync(PanelClearSamples(), async (window, model, settings, platform, _) =>
        {
            settings.SkipTrash = true;
            model.SetSpaceCommand.Execute(PanelSpace.Trash);
            window.HidePanel();
            var previews = new List<HistoryClearWindow>();
            using var observer = ObservePanelClearPreviews(previews);

            window.RequestPanelClear(fromTray: true);
            var preview = Assert.Single(previews);
            await SettleLayoutAsync(preview);
            Assert.Equal(model.Loc["history.panelClear.unpinned.title"], preview.Title);
            Assert.Null(preview.Owner);
            Assert.True(preview.ShowInTaskbar);
            Assert.False(preview.Topmost);
            Assert.False(window.IsPanelOnScreen);

            // Escape closes this top level on key-down. Its native host no longer accepts a release.
            preview.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.False(preview.IsVisible);
            Assert.False(window.IsPanelOnScreen);
            Assert.Equal(3, model.Items.Count);
            Assert.Single(model.TrashItems);

            window.RequestPanelClear(fromTray: true);
            var accepted = previews[1];
            await SettleLayoutAsync(accepted);
            await ConfirmPanelClearAsync(accepted);
            Assert.False(accepted.IsVisible);
            Assert.False(window.IsPanelOnScreen);
            Assert.True(Assert.Single(model.Items).IsPinned);
            Assert.Single(model.TrashItems);
            Assert.Empty(platform.CopiedText);
        });

    /// <summary>Refusing a top-level window must not crash the tray callback, delete history or block a new request.</summary>
    [Fact]
    public Task PanelClearConfirmationRecoversAfterShowFailure() =>
        WithPanelAsync(SampleCards(2), (window, model, _, platform, _) =>
        {
            window.HidePanel();
            var previews = new List<HistoryClearWindow>();
            using var observer = ObservePanelClearPreviews(previews);
            using (Window.WindowOpenedEvent.AddClassHandler<HistoryClearWindow>((_, _) =>
                throw new InvalidOperationException("Synthetic failure while opening the desktop window.")))
            {
                window.RequestPanelClear(fromTray: true);
            }
            Assert.Equal(model.Loc["history.purge.blocked"], platform.FeedbackCaption);
            var failed = Assert.Single(previews);
            Assert.False(failed.IsVisible);
            failed.GetControl<Button>("ConfirmButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(2, model.Items.Count);
            window.RequestPanelClear(fromTray: true);
            Assert.True(previews[1].IsVisible);
            previews[1].Close();
            Assert.False(window.IsPanelOnScreen);
            return Task.CompletedTask;
        });

    /// <summary>Revokes consent at shutdown, before the model or any late click can apply it.</summary>
    [Fact]
    public Task PanelClearConfirmationClosesAtShutdown() =>
        WithPanelAsync(SampleCards(2), async (window, model, settings, _, _) =>
        {
            settings.SkipTrash = true;
            var previews = new List<HistoryClearWindow>();
            using var observer = ObservePanelClearPreviews(previews);
            window.RequestPanelClear(fromTray: true);
            var preview = Assert.Single(previews);
            await window.StopClipActionsAsync();
            Assert.False(preview.IsVisible);
            preview.GetControl<Button>("ConfirmButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.RequestPanelClear(fromTray: true);
            Assert.Single(previews);
            Assert.Equal(2, model.Items.Count);
        });

    /// <summary>Verifies the two prompts and the tray label have distinct translations in all supported languages.</summary>
    [Fact]
    public Task PanelClearConfirmationLocalizesBothScopes() =>
        WithPanelAsync(PanelClearSamples(), (_, _, _, _, _) =>
        {
            var localization = new LocalizationService();
            var loc = new LocView(localization);
            var keys = new[]
            {
                "tray.clear", "history.panelClear.unpinned.title", "history.panelClear.unpinned.consequence",
                "history.panelClear.unpinned.confirm", "history.panelClear.trash.title",
                "history.panelClear.trash.consequence", "history.panelClear.trash.confirm",
                "history.panelClear.retained", "history.panelClear.stale"
            };
            foreach (var key in keys)
            {
                var translations = new HashSet<string>();
                foreach (var language in Enum.GetValues<UiLanguage>())
                {
                    localization.SetLanguage(language);
                    Assert.False(string.IsNullOrWhiteSpace(loc[key]));
                    Assert.NotEqual(key, loc[key]);
                    Assert.True(translations.Add(loc[key]));
                }
            }
            return Task.CompletedTask;
        });

    /// <summary>Provides two unpinned cards, one pinned card and one trashed card.</summary>
    private static ClipItem[] PanelClearSamples()
    {
        var samples = SampleCards(4);
        samples[0].IsPinned = true;
        samples[3].IsInTrash = true;
        samples[3].TrashedAt = DateTime.Now;
        return samples;
    }

    /// <summary>Observes the same window opening event that the Settings integration uses.</summary>
    private static IDisposable ObservePanelClearPreviews(List<HistoryClearWindow> previews) =>
        Window.WindowOpenedEvent.AddClassHandler<HistoryClearWindow>((window, _) => previews.Add(window));

    /// <summary>Activates the clear command through the actual options list and its own input route.</summary>
    private static async Task SelectPanelClearOptionAsync(MainWindow window, MainViewModel model, bool usePointer = false)
    {
        var popup = await OpenPanelMenuAsync(window, "OptionsButton");
        var menu = Assert.IsAssignableFrom<Control>(popup.Child);
        var option = Assert.Single(menu.GetVisualDescendants().OfType<MenuItem>(),
            item => Equals(item.Header, model.ClearTooltip));
        var host = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(option));
        var invoked = 0;
        option.Click += (_, _) => invoked++;
        if (usePointer)
        {
            host.UpdateLayout();
            await ElementComposition.GetElementVisual(host)!.Compositor.RequestCommitAsync().WaitAsync(TimeSpan.FromSeconds(3));
            var point = option.TranslatePoint(new Point(option.Bounds.Width / 2, option.Bounds.Height / 2), host);
            Assert.NotNull(point);
            Assert.True(option.IsEffectivelyEnabled);
            var hit = host.InputHitTest(point.Value) as Visual;
            Assert.True(hit == option || hit?.FindAncestorOfType<MenuItem>() == option,
                $"Hit {string.Join('/', hit?.GetSelfAndVisualAncestors().Take(8).Select(c => c.GetType().Name) ?? [])}, target {point.Value}, client {host.ClientSize}, option {option.Bounds}, visible {option.IsEffectivelyVisible}.");
            host.MouseMove(point.Value);
            host.MouseDown(point.Value, MouseButton.Left);
            host.MouseUp(point.Value, MouseButton.Left);
        }
        else
        {
            Assert.True(option.Focus(NavigationMethod.Directional));
            Press(host, Key.Enter, PhysicalKey.Enter);
        }
        await SettleLayoutAsync(window);
        Assert.Equal(1, invoked);
        Assert.False(popup.IsOpen);
    }

    /// <summary>Successful confirmation closes only after the history writer has committed the surviving snapshot.</summary>
    private static async Task ConfirmPanelClearAsync(HistoryClearWindow window)
    {
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.Closed += (_, _) => closed.TrySetResult();
        ClickPanelClearAction(window, "ConfirmButton");
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    /// <summary>Clicks an arranged action through Avalonia Headless rather than invoking the callback directly.</summary>
    private static void ClickPanelClearAction(Window preview, string name)
    {
        ClickPanelButton(preview, preview.GetControl<Button>(name));
    }
}
