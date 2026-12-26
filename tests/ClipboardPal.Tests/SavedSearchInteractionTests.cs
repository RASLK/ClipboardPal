using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;

namespace ClipboardPal.Tests;

public sealed partial class PanelInteractionTests
{
    /// <summary>Holding Escape closes only the modal. Switching applications while it is open invalidates the paste target.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task SavedSearchDialogPreservesOnlyAnUninterruptedPasteTarget(bool leaveApp) =>
        WithPanelAsync(SampleCards(2), async (window, _, _, platform, token) =>
        {
            var directory = Directory.CreateTempSubdirectory("clipboardpal-modal-target-");
            try
            {
                var store = new SavedSearchStore(Path.Combine(directory.FullName, "saved-searches.json"));
                Assert.True(platform.HasLivePasteTarget);
                var completion = window.OpenSavedSearchesAsync(store);
                var editor = ActiveCollections(window);
                await SettleLayoutAsync(window);
                Assert.True(platform.HasLivePasteTarget);
                if (leaveApp)
                {
                    // HeadlessWindowImpl does not deactivate the previous window when a second one opens.
                    // Send the platform event directly and require invalidation before any reactivation.
                    Assert.True(editor.IsActive);
                    var deactivate = typeof(WindowBase).GetMethod("HandleDeactivated", BindingFlags.Instance | BindingFlags.NonPublic);
                    Assert.NotNull(deactivate);
                    deactivate.Invoke(editor, null);
                    Assert.False(editor.IsActive);
                    Assert.False(platform.HasLivePasteTarget);
                    window.ShowPanel();
                    await SettleLayoutAsync(window);
                    Assert.True(editor.IsActive);
                    Assert.False(platform.HasLivePasteTarget);
                }
                editor.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                editor.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                Assert.True(editor.IsVisible);
                editor.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                Assert.False(editor.IsVisible);
                await completion.WaitAsync(TimeSpan.FromSeconds(2), token);
                Assert.True(window.IsPanelOnScreen);
                Assert.Equal(!leaveApp, platform.HasLivePasteTarget);
                Assert.Equal(0, platform.PasteCount);
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        });

    /// <summary>Keeps hotkeys out of the editor and applies a picked collection without changing the prior space's query.</summary>
    [Fact]
    public Task SavedSearchDialogOwnsInputUntilApplyOrPanelHide() => WithPanelAsync(
        [new ClipItem { Type = ClipItemType.Text, Text = "queued sample", IsQueued = true }],
        async (window, model, settings, platform, token) =>
        {
            var directory = Directory.CreateTempSubdirectory("clipboardpal-collections-ui-");
            try
            {
                settings.HidePopupOnOutsideClick = true;
                model.SearchText = "prior history query";
                await model.AwaitSearchAsync(token);
                var store = new SavedSearchStore(Path.Combine(directory.FullName, "saved-searches.json"));
                var criteria = new SavedSearchCriteria(PanelSpace.Queue, "queued", null, ClipItemType.Text,
                    false, false, false, false);
                Assert.Equal(SavedSearchStatus.Success,
                    (await store.SaveAsync(new SavedSearchEntry("Queued samples", criteria), token)).Status);

                var enterKeys = HeldKeys<PhysicalKey>(window, "_heldEnterKeys");
                var shortcuts = HeldKeys<Key>(window, "_heldPanelShortcuts");
                enterKeys.Add(PhysicalKey.Enter);
                shortcuts.Add(Key.K);
                var completion = window.OpenSavedSearchesAsync(store);
                var editor = ActiveCollections(window);
                Assert.True(window.IsPanelOnScreen);
                Assert.False(platform.PanelVisible);
                Assert.Empty(enterKeys);
                Assert.Empty(shortcuts);
                var saved = CollectionControl<ComboBox>(editor, "SavedChoice");
                await WaitForCollectionControlAsync(saved, token);
                saved.SelectedIndex = 0;
                Assert.Contains("Queue", CollectionControl<TextBlock>(editor, "SavedConditions").Text);
                ClickCollectionControl(editor, "ApplyButton");
                await completion.WaitAsync(token);
                await model.AwaitSearchAsync(token);
                Assert.True(platform.PanelVisible);
                Assert.Equal(criteria, model.CaptureSavedSearch());
                Assert.Single(model.FilteredItems);
                model.Space = PanelSpace.History;
                Assert.Equal("prior history query", model.SearchText);
                await model.AwaitSearchAsync(token);

                completion = window.OpenSavedSearchesAsync(store);
                Assert.False(platform.PanelVisible);
                window.HidePanel();
                await completion.WaitAsync(token);
                Assert.False(platform.PanelVisible);
                Assert.False(window.IsPanelOnScreen);
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        });

    /// <summary>Leaves a canceled draft private and deletes a collection only after explicit confirmation.</summary>
    [Fact]
    public Task SavedSearchDialogSavesAndDeletesOnlyOnConfirmation() => WithPanelAsync(
        [new ClipItem { Type = ClipItemType.Text, Text = "filtered card body" }],
        async (window, model, _, platform, token) =>
        {
            var directory = Directory.CreateTempSubdirectory("clipboardpal-collections-ui-");
            try
            {
                model.SearchText = "filtered";
                await model.AwaitSearchAsync(token);
                var path = Path.Combine(directory.FullName, "saved-searches.json");
                var store = new SavedSearchStore(path);
                var completion = window.OpenSavedSearchesAsync(store);
                var editor = ActiveCollections(window);
                var name = CollectionControl<TextBox>(editor, "RuleName");
                await WaitForCollectionControlAsync(name, token);
                name.Text = "Canceled draft";
                ClickCollectionControl(editor, "CloseButton");
                await completion.WaitAsync(token);
                Assert.False(File.Exists(path));

                completion = window.OpenSavedSearchesAsync(store);
                editor = ActiveCollections(window);
                name = CollectionControl<TextBox>(editor, "RuleName");
                await WaitForCollectionControlAsync(name, token);
                name.Text = "Save me";
                ClickCollectionControl(editor, "SaveButton");
                await WaitForCollectionControlAsync(CollectionControl<Button>(editor, "ApplyButton"), token);
                var entry = Assert.Single((await store.LoadAsync(token)).Entries);
                Assert.Equal("filtered", entry.Criteria.Text);
                Assert.DoesNotContain("filtered card body", await File.ReadAllTextAsync(path, token));

                ClickCollectionControl(editor, "DeleteButton");
                ClickCollectionControl(editor, "CancelDeleteButton");
                Assert.Single((await store.LoadAsync(token)).Entries);
                ClickCollectionControl(editor, "DeleteButton");
                ClickCollectionControl(editor, "ConfirmDeleteButton");
                await WaitForCollectionControlAsync(name, token);
                Assert.Empty((await store.LoadAsync(token)).Entries);
                ClickCollectionControl(editor, "CloseButton");
                await completion.WaitAsync(token);
                Assert.Single(model.Items);
                Assert.Empty(platform.CopiedText);
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        });

    /// <summary>Reads the active child dialog from the panel without opening another window.</summary>
    private static SavedSearchWindow ActiveCollections(MainWindow window) =>
        Assert.IsType<SavedSearchWindow>(window.LibraryWindow);

    /// <summary>Retrieves a panel key latch to simulate a missing key release during modal activation.</summary>
    private static HashSet<T> HeldKeys<T>(MainWindow window, string name) =>
        Assert.IsType<HashSet<T>>(typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(window));

    /// <summary>Locates a named collection control in the headless dialog.</summary>
    private static T CollectionControl<T>(SavedSearchWindow editor, string name) where T : Control =>
        Assert.IsType<T>(editor.FindControl<T>(name));

    /// <summary>Raises the same routed click used by the dialog's real button.</summary>
    private static void ClickCollectionControl(SavedSearchWindow editor, string name) =>
        CollectionControl<Button>(editor, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    /// <summary>Waits for an operation to finish without sleeping on the headless dispatcher.</summary>
    private static async Task WaitForCollectionControlAsync(Control control, CancellationToken token)
    {
        if (control.IsEnabled)
        {
            return;
        }
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler<AvaloniaPropertyChangedEventArgs> changed = (_, _) =>
        {
            if (control.IsEnabled)
            {
                ready.TrySetResult();
            }
        };
        control.PropertyChanged += changed;
        try
        {
            await ready.Task.WaitAsync(token);
        }
        finally
        {
            control.PropertyChanged -= changed;
        }
    }
}
