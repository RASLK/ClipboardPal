using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Core.ViewModels;

namespace ClipboardPal.Tests;

public sealed partial class PanelInteractionTests
{
    /// <summary>Changes both real controls, checks both dispositions, and exercises cancel and confirm.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task CombinedRetentionDraftReviewsEachAffectedCardOnce(bool skipTrash)
    {
        var samples = SampleCards(54);
        samples[0].IsPinned = true;
        samples[0].CreatedAt = samples[52].CreatedAt = samples[53].CreatedAt = DateTime.Now.AddDays(-2);
        var existingTrash = new ClipItem { Text = "existing trash fixture", IsInTrash = true, TrashedAt = DateTime.Now };
        return WithRetentionSettingsAsync([.. samples, existingTrash], skipTrash, async (preferences, model, localization, path, token) =>
        {
            var owner = new SettingsWindow(preferences);
            owner.Show();
            try
            {
                owner.GetControl<TabControl>("SettingsTabs").SelectedItem = owner.GetControl<TabItem>("HistoryTab");
                await SettleLayoutAsync(owner);
                var limit = owner.GetControl<NumericUpDown>("HistoryLimitInput");
                var period = owner.GetControl<ComboBox>("HistoryRetentionInput");
                var review = owner.GetControl<Button>("ReviewHistoryRetentionButton");

                limit.SetCurrentValue(NumericUpDown.ValueProperty, (decimal?)50m);
                period.SelectedIndex = (int)HistoryRetention.Day;
                Assert.True(review.IsVisible);
                Assert.Equal(54, model.Items.Count);
                Assert.Equal(300, preferences.Settings.MaxHistoryItems);
                Assert.Equal(HistoryRetention.Forever, preferences.Settings.HistoryRetention);
                Assert.Equal(HistoryRetention.Day, preferences.HistoryRetentionDraft);
                Assert.Equal(50, preferences.HistoryLimitDraft);

                var dialog = await OpenRetentionReviewAsync(review, token);
                var messageKey = skipTrash ? "history.retention.delete" : "history.retention.trash";
                Assert.Contains(dialog.GetVisualDescendants().OfType<TextBlock>(),
                    text => text.Text == string.Format(localization[messageKey], 4));
                await CompleteRetentionReviewAsync(preferences, dialog, localization["dialog.cancel"], token);
                Assert.Equal(54, model.Items.Count);
                Assert.Equal<decimal?>(300m, limit.Value);
                Assert.Equal((int)HistoryRetention.Forever, period.SelectedIndex);

                limit.SetCurrentValue(NumericUpDown.ValueProperty, (decimal?)50m);
                period.SelectedIndex = (int)HistoryRetention.Day;
                dialog = await OpenRetentionReviewAsync(review, token);
                await CompleteRetentionReviewAsync(preferences, dialog, localization["history.retention.apply"], token);

                Assert.Equal(50, preferences.Settings.MaxHistoryItems);
                Assert.Equal(HistoryRetention.Day, preferences.Settings.HistoryRetention);
                Assert.Equal(50, model.Items.Count);
                Assert.Contains(model.Items, item => item.Id == samples[0].Id);
                var victims = samples.Skip(50).Select(item => item.Id).ToHashSet();
                Assert.DoesNotContain(model.Items, item => victims.Contains(item.Id));
                Assert.Equal(skipTrash ? 1 : 5, model.TrashItems.Count);
                Assert.Contains(model.TrashItems, item => item.Id == existingTrash.Id);

                await preferences.SaveAsync().WaitAsync(token);
                await model.SaveNowAsync(token);
                await using var reloaded = new SettingsService(path);
                Assert.Equal(50, reloaded.Settings.MaxHistoryItems);
                Assert.Equal(HistoryRetention.Day, reloaded.Settings.HistoryRetention);
                var persisted = await new HistoryStore().LoadAsync(token);
                Assert.Equal(skipTrash ? 51 : 55, persisted.Count);
            }
            finally
            {
                owner.Close();
            }
        });
    }

    /// <summary>Requires distinct consent before a reset lowers the cap and restores permanent deletion.</summary>
    [Fact]
    public Task ResetDefaultsReviewsTheNewLimitAndDispositionBeforeChangingSettings() =>
        WithRetentionSettingsAsync(SampleCards(302), skipTrash: false, async (preferences, model, _, _, token) =>
        {
            preferences.Settings.MaxHistoryItems = 310;
            preferences.ConfirmAsync = (_, _) => Task.FromResult(true);
            var promptCount = 0;
            preferences.ConfirmHistoryRetentionAsync = preview =>
            {
                Assert.Equal(new HistoryRetentionPreview(2, SkipTrash: true), preview);
                return Task.FromResult(++promptCount == 2);
            };

            await preferences.ResetDefaultsCommand.ExecuteAsync(null).WaitAsync(token);
            Assert.Equal(1, promptCount);
            Assert.Equal(302, model.Items.Count);
            Assert.Equal(310, preferences.Settings.MaxHistoryItems);
            Assert.False(preferences.Settings.SkipTrash);

            await preferences.ResetDefaultsCommand.ExecuteAsync(null).WaitAsync(token);
            Assert.Equal(2, promptCount);
            Assert.Equal(300, preferences.Settings.MaxHistoryItems);
            Assert.True(preferences.Settings.SkipTrash);
            Assert.Equal(300, model.Items.Count);
            Assert.Empty(model.TrashItems);
        });

    /// <summary>Applies looser retention without a confirmation when the resulting history has no removals.</summary>
    [Fact]
    public Task ExpandingRetentionWithNoVictimsDoesNotAskForConfirmation() =>
        WithRetentionSettingsAsync(SampleCards(2), skipTrash: false, async (preferences, model, _, _, token) =>
        {
            preferences.Settings.HistoryRetention = HistoryRetention.Day;
            preferences.HistoryLimitDraft = 500;
            preferences.HistoryRetentionDraft = HistoryRetention.Year;
            preferences.ConfirmHistoryRetentionAsync = _ => throw new InvalidOperationException("No cards require approval.");

            await preferences.ApplyRetentionDraftCommand.ExecuteAsync(null).WaitAsync(token);

            Assert.False(preferences.HasRetentionDraft);
            Assert.Equal(500, preferences.Settings.MaxHistoryItems);
            Assert.Equal(HistoryRetention.Year, preferences.Settings.HistoryRetention);
            Assert.Equal(2, model.Items.Count);
            Assert.Empty(model.TrashItems);
        });

    /// <summary>Keeps the stored policy unchanged when the current history cannot be saved before shortening it.</summary>
    [Fact]
    public Task ShorteningRetentionKeepsTheStoredPolicyAfterAHistoryWriteFailure()
    {
        var samples = SampleCards(2);
        samples[0].CreatedAt = samples[1].CreatedAt = DateTime.Now.AddDays(-2);
        return WithRetentionSettingsAsync(samples, skipTrash: true, async (preferences, model, localization, path, token) =>
        {
            var blocker = AppDataPaths.HistoryFile + ".tmp";
            Directory.CreateDirectory(blocker);
            try
            {
                model.TogglePinCommand.Execute(Assert.Single(model.Items, item => item.Id == samples[0].Id));
                preferences.HistoryRetentionDraft = HistoryRetention.Day;
                preferences.ConfirmHistoryRetentionAsync = preview =>
                {
                    Assert.Equal(new HistoryRetentionPreview(1, SkipTrash: true), preview);
                    return Task.FromResult(true);
                };

                await preferences.ApplyRetentionDraftCommand.ExecuteAsync(null).WaitAsync(token);
                await preferences.SaveAsync().WaitAsync(token);

                Assert.Equal(localization["history.retention.saveFailed"], preferences.HistoryRetentionFeedback);
                Assert.Equal(HistoryRetention.Forever, preferences.Settings.HistoryRetention);
                Assert.Equal(2, model.Items.Count);
                Assert.True(preferences.HasRetentionDraft);
                var saved = await new HistoryStore().LoadAsync(token);
                Assert.Equal(2, saved.Count);
                Assert.False(Assert.Single(saved, item => item.Id == samples[0].Id).IsPinned);
                await using var reloaded = new SettingsService(path);
                Assert.Equal(HistoryRetention.Forever, reloaded.Settings.HistoryRetention);
            }
            finally
            {
                Directory.Delete(blocker);
            }

            await preferences.ApplyRetentionDraftCommand.ExecuteAsync(null).WaitAsync(token);
            await preferences.SaveAsync().WaitAsync(token);
            var survivingCard = Assert.Single(await new HistoryStore().LoadAsync(token), item => item.Id == samples[0].Id);
            Assert.True(survivingCard.IsPinned);
            Assert.Equal(HistoryRetention.Day, preferences.Settings.HistoryRetention);
            Assert.Equal(samples[0].Id, Assert.Single(model.Items).Id);
        });
    }

    /// <summary>Starts history and settings on one dispatcher using the same isolated settings instance.</summary>
    private static async Task WithRetentionSettingsAsync(ClipItem[] samples, bool skipTrash,
        Func<SettingsViewModel, MainViewModel, LocalizationService, string, CancellationToken, Task> scenario)
    {
        var session = HeadlessTestHost.For<PanelApplication>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await DispatchPanelScenarioAsync(session, timeout, async () =>
        {
            var path = Path.Combine(AppDataPaths.Root, $"settings-retention-preview-{Guid.NewGuid():N}.json");
            try
            {
                await using var service = new SettingsService(path);
                service.Settings.SkipTrash = skipTrash;
                var store = new HistoryStore();
                await store.SaveAsync(samples, timeout.Token);
                var localization = new LocalizationService();
                var platform = new Platform(false);
                await using var model = new MainViewModel(store, service.Settings, new ClipQueueService(),
                    platform, platform, platform, platform, platform, localization);
                await model.HistoryLoaded.WaitAsync(timeout.Token);
                var preferences = new SettingsViewModel(service, model, new ClearStartup(), platform, localization, null!, platform);
                try
                {
                    await scenario(preferences, model, localization, path, timeout.Token);
                }
                finally
                {
                    preferences.Detach();
                }
            }
            finally
            {
                File.Delete(path);
            }
            return true;
        });
    }

    /// <summary>Submits the settings command and waits for the actual owned confirmation window.</summary>
    private static async Task<Window> OpenRetentionReviewAsync(Button review, CancellationToken token)
    {
        var shown = new TaskCompletionSource<Window>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) => shown.TrySetResult(window));
        Assert.NotNull(review.Command);
        review.Command.Execute(null);
        var dialog = await shown.Task.WaitAsync(token);
        await SettleLayoutAsync(dialog);
        return dialog;
    }

    /// <summary>Chooses one of the visible actions and awaits the corresponding settings operation.</summary>
    private static async Task CompleteRetentionReviewAsync(SettingsViewModel preferences, Window dialog, string action,
        CancellationToken token)
    {
        var operation = Assert.IsAssignableFrom<Task>(preferences.ApplyRetentionDraftCommand.ExecutionTask);
        var button = Assert.Single(dialog.GetVisualDescendants().OfType<Button>(), candidate => Equals(candidate.Content, action));
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await operation.WaitAsync(token);
    }
}
