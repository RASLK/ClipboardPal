using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;

namespace ClipboardPal.Tests;

public sealed partial class PanelInteractionTests
{
    /// <summary>Exercises the real editor, history flush, panel scope, persisted membership and per-card removal.</summary>
    [Fact]
    public async Task ClipCollectionPanelAddsAndRemovesWithoutDeletingHistory()
    {
        var folder = Directory.CreateTempSubdirectory("clipboardpal-list-panel-");
        try
        {
            var path = Path.Combine(folder.FullName, ClipListStore.FileName);
            var store = new ClipListStore(path);
            var cards = SampleCards(4);
            var localization = new LocalizationService();
            await WithPanelAsync(
                samples: cards,
                test: async (window, model, _, platform, token) =>
            {
                model.SelectIndex(2);
                var selected = Assert.IsType<ClipItem>(model.SelectedClip);
                var pending = window.OpenClipCollectionsAsync();
                var dialog = Assert.IsType<ClipCollectionsWindow>(window.LibraryWindow);
                var create = dialog.FindControl<Button>("NewButton")!;
                await WaitForCollectionControlAsync(create, token);
                Assert.False(File.Exists(path));
                Assert.False(platform.PanelVisible);
                Assert.True(platform.HasLivePasteTarget);
                create.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                dialog.FindControl<TextBox>("CollectionName")!.Text = "Project";
                dialog.FindControl<CheckBox>("IncludeCard")!.IsChecked = true;
                dialog.FindControl<Button>("SaveButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var open = dialog.FindControl<Button>("OpenButton")!;
                await WaitForCollectionControlAsync(open, token);
                open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await pending.WaitAsync(token);
                await model.AwaitSearchAsync(token);
                await SettleLayoutAsync(window);
                Assert.True(platform.PanelVisible);
                Assert.True(SearchBox(window).IsFocused);
                Assert.True(platform.HasLivePasteTarget);
                Assert.Same(selected, Assert.Single(model.FilteredItems));
                Assert.Equal("Project", window.FindControl<TextBlock>("CollectionTitle")!.Text);
                var saved = Assert.Single((await new ClipListStore(path).LoadAsync(token)).Lists);
                Assert.Equal(selected.Id, Assert.Single(saved.ItemIds));
                Assert.Equal(localization["clipList.remove"], model.DeleteTooltip);
                model.DeleteCommand.Execute(selected);
                model.ClearUnpinnedCommand.Execute(null);
                Assert.Equal(4, model.Items.Count);
                Assert.Empty(model.TrashItems);

                var remove = Assert.Single(window.GetVisualDescendants().OfType<Button>(), button =>
                    ReferenceEquals(button.Tag, selected) && Equals(ToolTip.GetTip(button), model.DeleteTooltip));
                remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                while (model.ActiveCollection?.ItemIds.Count != 0)
                {
                    await Task.Delay(5, token);
                }
                Assert.Empty(model.FilteredItems);
                Assert.Empty(Assert.Single((await new ClipListStore(path).LoadAsync(token)).Lists).ItemIds);
                Assert.Equal(4, model.Items.Count);
                Assert.Empty(model.TrashItems);
                await SettleLayoutAsync(window);
                var tab = window.FindControl<Button>("HistoryTab")!;
                var center = tab.TranslatePoint(new Point(tab.Bounds.Width / 2, tab.Bounds.Height / 2), window);
                Assert.NotNull(center);
                window.MouseDown(center.Value, MouseButton.Left);
                window.MouseUp(center.Value, MouseButton.Left);
                Assert.False(model.HasActiveCollection);
                Assert.Equal(4, model.FilteredItems.Count);
                Assert.Equal(localization["tip.delete"], model.DeleteTooltip);
            },
                localization: localization,
                collectionStore: store);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>Resetting a collection's structured filters keeps card removal scoped to its membership.</summary>
    [Fact]
    public async Task ClipCollectionPanelResetFiltersKeepsMembershipRemovalScope()
    {
        var folder = Directory.CreateTempSubdirectory("clipboardpal-reset-collection-");
        try
        {
            var store = new ClipListStore(Path.Combine(folder.FullName, ClipListStore.FileName));
            var cards = SampleCards(3);
            var list = new ClipList(
                Id: Guid.NewGuid(),
                Name: "Synthetic collection",
                Kind: ClipListKind.Collection,
                ItemIds: [cards[0].Id]);
            Assert.Equal(ClipListStatus.Success, (await store.SaveAsync(null, list)).Status);
            await WithPanelAsync(cards, async (window, model, _, _, token) =>
            {
                Assert.True(model.OpenCollection(list));
                model.SearchText = "synthetic";
                model.SearchType = ClipItemType.Image;
                await model.AwaitSearchAsync(token);
                Assert.Empty(model.FilteredItems);

                model.ResetFiltersCommand.Execute(null);
                await model.AwaitSearchAsync(token);
                Assert.Equal(list.Id, model.ActiveCollection?.Id);
                Assert.Equal("synthetic", model.SearchText);
                Assert.Null(model.SearchType);
                var member = Assert.Single(model.FilteredItems);
                Assert.Equal(cards[0].Id, member.Id);
                Assert.Equal(model.Loc["clipList.remove"], model.DeleteTooltip);

                await SettleLayoutAsync(window);
                var remove = Assert.Single(window.GetVisualDescendants().OfType<Button>(), button =>
                    ReferenceEquals(button.Tag, member) && Equals(ToolTip.GetTip(button), model.DeleteTooltip));
                remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                while (model.ActiveCollection?.ItemIds.Count != 0)
                {
                    await Task.Delay(5, token);
                }
                Assert.Empty(Assert.Single((await store.LoadAsync(token)).Lists).ItemIds);
                Assert.Equal(3, model.Items.Count);
                Assert.Empty(model.TrashItems);
            }, collectionStore: store);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>Changing collections invalidates stale snapshots while retaining the other spaces' own search and queue.</summary>
    [Fact]
    public Task CollectionScopeSurvivesSpaceChangesAndTrashRestoration() => WithPanelAsync(
        SampleCards(6), async (_, model, settings, _, token) =>
        {
            settings.SkipTrash = false;
            var first = model.Items[1];
            var second = model.Items[3];
            var third = model.Items[5];
            var project = new ClipList(
                Id: Guid.NewGuid(),
                Name: "Project",
                Kind: ClipListKind.Collection,
                ItemIds: [second.Id, first.Id]);
            var other = new ClipList(
                Id: Guid.NewGuid(),
                Name: "Other",
                Kind: ClipListKind.Collection,
                ItemIds: [third.Id]);
            model.ToggleQueueCommand.Execute(first);
            model.Space = PanelSpace.Queue;
            model.SearchText = "001";
            await model.AwaitSearchAsync(token);
            Assert.True(model.OpenCollection(project));
            Assert.Equal(PanelSpace.History, model.Space);
            Assert.Equal(string.Empty, model.SearchText);
            Assert.Equal([first, second], model.FilteredItems);
            model.SearchText = "003";
            await model.AwaitSearchAsync(token);
            Assert.Same(second, Assert.Single(model.FilteredItems));
            model.Space = PanelSpace.Queue;
            await model.AwaitSearchAsync(token);
            Assert.Equal("001", model.SearchText);
            Assert.Same(first, Assert.Single(model.FilteredItems));
            Assert.False(model.HasActiveCollection);
            model.Space = PanelSpace.History;
            await model.AwaitSearchAsync(token);
            Assert.Same(second, Assert.Single(model.FilteredItems));
            Assert.Equal("003", model.SearchText);
            model.SearchText = "synthetic";
            Assert.True(model.OpenCollection(other));
            await model.AwaitSearchAsync(token);
            Assert.Same(third, Assert.Single(model.FilteredItems));
            model.SearchText = "synthetic";
            await model.AwaitSearchAsync(token);
            Assert.Same(third, Assert.Single(model.FilteredItems));
            model.LeaveCollection();
            model.DeleteCommand.Execute(second);
            Assert.True(second.IsInTrash);
            Assert.True(model.OpenCollection(project));
            Assert.Empty(model.SearchText);
            Assert.Same(first, Assert.Single(model.FilteredItems));
            model.Space = PanelSpace.Trash;
            model.RestoreCommand.Execute(second);
            model.Space = PanelSpace.History;
            Assert.Equal([second, first], model.FilteredItems);
            Assert.True(first.IsQueued);
            Assert.Equal(1, model.QueueCount);

            model.Space = PanelSpace.Queue;
            model.RefreshCollections([other]);
            model.Space = PanelSpace.History;
            Assert.False(model.HasActiveCollection);
            Assert.Equal(6, model.FilteredItems.Count);
        });

    /// <summary>Protects edited membership from stale card actions without allowing a history deletion fallback.</summary>
    [Fact]
    public async Task CollectionScopeConflictPreservesTheCardAndNewerLibrary()
    {
        var folder = Directory.CreateTempSubdirectory("clipboardpal-list-conflict-");
        try
        {
            var store = new ClipListStore(Path.Combine(folder.FullName, ClipListStore.FileName));
            await WithPanelAsync(SampleCards(3), async (_, model, _, _, token) =>
            {
                var old = new ClipList(
                    Id: Guid.NewGuid(),
                    Name: "Initial",
                    Kind: ClipListKind.Collection,
                    ItemIds: [model.Items[0].Id]);
                var newer = old with { Name = "Renamed", ItemIds = [model.Items[0].Id, model.Items[2].Id] };
                Assert.Equal(ClipListStatus.Success, (await store.SaveAsync(null, old, token)).Status);
                Assert.True(model.OpenCollection(old));
                Assert.Equal(ClipListStatus.Success, (await store.SaveAsync(old, newer, token)).Status);
                Assert.False(await model.RemoveCollectionMemberAsync(model.Items[0], store));
                Assert.Same(old, model.ActiveCollection);
                Assert.Equal(3, model.Items.Count);
                Assert.Empty(model.TrashItems);
                var loaded = (await store.LoadAsync(token)).Lists;
                Assert.Equal(newer.ItemIds, Assert.Single(loaded).ItemIds);
                model.RefreshCollections(loaded);
                Assert.Equal("Renamed", model.ActiveCollection?.Name);
                Assert.Equal(2, model.FilteredItems.Count);
                Assert.False(model.OpenCollection(newer with { Kind = ClipListKind.Queue }));
            }, collectionStore: store);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>A button closing a modal on key-down cannot turn a held Enter into a new paste in the owner.</summary>
    /// <param name="button">Dialog control that closes the collection window on Enter</param>
    /// <param name="modifiers">Modifiers applied to the synthetic Enter input</param>
    /// <param name="physical">Main or numeric keypad Enter key used for the input</param>
    [Theory]
    [InlineData("CloseButton", RawInputModifiers.None, PhysicalKey.Enter)]
    [InlineData("OpenButton", RawInputModifiers.Shift, PhysicalKey.NumPadEnter)]
    public async Task ClipCollectionPanelKeepsPhysicalEnterUntilRelease(string button, RawInputModifiers modifiers,
        PhysicalKey physical)
    {
        var cards = SampleCards(2);
        var store = new DelayedCollectionStore(new ClipList(
            Id: Guid.NewGuid(),
            Name: "Project",
            Kind: ClipListKind.Collection,
            ItemIds: [cards[0].Id]));
        await WithPanelAsync(cards, async (window, _, _, platform, token) =>
        {
            var showing = window.OpenClipCollectionsAsync();
            var dialog = Assert.IsType<ClipCollectionsWindow>(window.LibraryWindow);
            await WaitForCollectionControlAsync(dialog.FindControl<Button>("OpenButton")!, token);
            Assert.True(dialog.FindControl<Button>(button)!.Focus());
            dialog.KeyPress(
                key: Key.Enter,
                modifiers: modifiers,
                physicalKey: physical,
                keySymbol: null);
            await showing.WaitAsync(token);
            await SettleLayoutAsync(window);
            Assert.True(SearchBox(window).IsFocused);
            window.KeyPress(
                key: Key.Enter,
                modifiers: modifiers,
                physicalKey: physical,
                keySymbol: null);
            await SettleLayoutAsync(window);
            Assert.Empty(platform.CopiedText);
            Assert.Equal(0, platform.PasteCount);
            window.KeyRelease(
                key: Key.Enter,
                modifiers: modifiers,
                physicalKey: physical,
                keySymbol: null);
            Press(window, Key.Enter, physical);
            await platform.PasteCompleted.WaitAsync(token);
            Assert.Equal(1, platform.PasteCount);
            Assert.Single(platform.CopiedText);
        }, collectionStore: store);
    }

    /// <summary>The palette's physical Enter cannot repeat inside a library or return as a new paste.</summary>
    /// <param name="repeatTarget">Dialog control that receives the repeated Enter, or null to repeat in the owner after dismissal</param>
    [Theory]
    [InlineData("OpenButton")]
    [InlineData("CollectionsList")]
    [InlineData(null)]
    public async Task ClipCollectionPanelTransfersPaletteEnterAcrossBothWindows(string? repeatTarget)
    {
        var cards = SampleCards(2);
        var store = new DelayedCollectionStore(new ClipList(
            Id: Guid.NewGuid(),
            Name: "Project",
            Kind: ClipListKind.Collection,
            ItemIds: [cards[0].Id]));
        await WithPanelAsync(cards, async (window, model, _, platform, token) =>
        {
            Press(
                window: window,
                key: Key.K,
                physicalKey: PhysicalKey.K,
                modifiers: RawInputModifiers.Control);
            window.KeyTextInput(model.Loc["clipList.title"]);
            var results = window.FindControl<ListBox>("PaletteResults")!;
            var command = results.Items.Cast<object>().ToList().FindIndex(entry =>
                string.Equals(entry.ToString()?.Trim(), model.Loc["clipList.title"], StringComparison.Ordinal));
            Assert.True(command >= 0);
            results.SelectedIndex = command;
            window.KeyPress(
                key: Key.Enter,
                modifiers: RawInputModifiers.None,
                physicalKey: PhysicalKey.Enter,
                keySymbol: null);
            var dialog = Assert.IsType<ClipCollectionsWindow>(window.LibraryWindow);
            await WaitForCollectionControlAsync(dialog.FindControl<Button>("OpenButton")!, token);
            if (repeatTarget is not null)
            {
                Assert.True(dialog.FindControl<Control>(repeatTarget)!.Focus());
                dialog.KeyPress(
                    key: Key.Enter,
                    modifiers: RawInputModifiers.None,
                    physicalKey: PhysicalKey.Enter,
                    keySymbol: null);
                dialog.KeyRelease(
                    key: Key.Enter,
                    modifiers: RawInputModifiers.None,
                    physicalKey: PhysicalKey.Enter,
                    keySymbol: null);
                Assert.True(dialog.IsVisible);
                Assert.False(model.HasActiveCollection);
            }
            Press(dialog, Key.Escape, PhysicalKey.Escape);
            while (window.LibraryWindow is not null)
            {
                await Task.Delay(5, token);
            }
            await SettleLayoutAsync(window);
            if (repeatTarget is null)
            {
                Press(window, Key.Enter, PhysicalKey.Enter);
            }
            Assert.Empty(platform.CopiedText);
            Assert.Equal(0, platform.PasteCount);
            Press(window, Key.Enter, PhysicalKey.Enter);
            await platform.PasteCompleted.WaitAsync(token);
            Assert.Equal(1, platform.PasteCount);
            Assert.Single(platform.CopiedText);
        }, collectionStore: store);
    }

    /// <summary>A pending removal must settle before a newly opened library can read or reapply its snapshot.</summary>
    [Fact]
    public Task CollectionScopeWaitsForPriorRemovalBeforeReadingTheLibrary() => WithPanelAsync(
        SampleCards(2), async (_, model, _, _, token) =>
        {
            var item = model.Items[1];
            var prior = new ClipList(
                Id: Guid.NewGuid(),
                Name: "Project",
                Kind: ClipListKind.Collection,
                ItemIds: [item.Id]);
            Assert.True(model.OpenCollection(prior));
            var delayed = new DelayedCollectionStore(prior);
            var removal = model.RemoveCollectionMemberAsync(item, delayed);
            await delayed.Started.Task.WaitAsync(token);
            var library = model.BindCollectionStore(delayed, item);
            var loading = library.LoadAsync(token);
            Assert.False(loading.IsCompleted);
            Assert.Equal(0, delayed.Reads);
            delayed.Release.TrySetResult();
            Assert.True(await removal.WaitAsync(token));
            var result = await loading.WaitAsync(token);
            model.RefreshCollections(result.Lists);
            Assert.Empty(Assert.Single(result.Lists).ItemIds);
            Assert.Empty(model.FilteredItems);
            Assert.Equal(2, model.Items.Count);
        });

    /// <summary>Deferring a close for an in-flight read must keep listening for a change of paste destination.</summary>
    [Fact]
    public async Task ClipCollectionPanelDiscardsPasteTargetDuringDeferredClose()
    {
        var delayed = new DelayedCollectionStore(new ClipList(
            Id: Guid.NewGuid(),
            Name: "Project",
            Kind: ClipListKind.Collection,
            ItemIds: []))
        {
            DelayRead = true
        };
        await WithPanelAsync(SampleCards(2), async (window, _, _, platform, token) =>
        {
            var showing = window.OpenClipCollectionsAsync();
            var dialog = Assert.IsType<ClipCollectionsWindow>(window.LibraryWindow);
            try
            {
                await delayed.Started.Task.WaitAsync(token);
                Assert.True(platform.HasLivePasteTarget);
                dialog.Close();
                Assert.True(dialog.IsVisible);
                var deactivate = typeof(WindowBase).GetMethod("HandleDeactivated",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.NotNull(deactivate);
                deactivate.Invoke(dialog, null);
                Assert.False(platform.HasLivePasteTarget);
            }
            finally
            {
                delayed.Release.TrySetResult();
                await showing.WaitAsync(token);
            }
            Assert.False(dialog.IsVisible);
            Assert.False(platform.HasLivePasteTarget);
            Assert.Equal(0, platform.PasteCount);
        }, collectionStore: delayed);
    }

    /// <summary>Separates starting a file operation from committing it, without touching a profile.</summary>
    /// <param name="initial">List definition returned before a replacement is committed</param>
    private sealed class DelayedCollectionStore(ClipList initial) : IClipListStore
    {
        private ClipList _list = initial;
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Reads { get; private set; }
        internal bool DelayRead { get; init; }

        /// <summary>Optionally simulates an OS read that cannot be interrupted after dispatch.</summary>
        /// <param name="cancellationToken">Caller token ignored by the simulated non-interruptible read</param>
        /// <returns>The successful read and the current list definition</returns>
        public async Task<ClipListResult> LoadAsync(CancellationToken cancellationToken = default)
        {
            Reads++;
            if (DelayRead)
            {
                Started.TrySetResult();
                await Release.Task.WaitAsync(TimeSpan.FromSeconds(10));
            }
            return new ClipListResult(ClipListStatus.Success, [_list]);
        }

        /// <summary>Delays the membership commit until the test has attempted to read the library.</summary>
        /// <param name="expected">List definition the caller observed before attempting the update</param>
        /// <param name="replacement">List definition to publish once the held write is released</param>
        /// <param name="cancellationToken">Cancellation token for the wait before committing</param>
        /// <returns>The successful save and the replacement list definition</returns>
        public async Task<ClipListResult> SaveAsync(ClipList? expected, ClipList replacement,
            CancellationToken cancellationToken = default)
        {
            Assert.Same(_list, expected);
            Started.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            _list = replacement;
            return new ClipListResult(ClipListStatus.Success, [_list]);
        }

        /// <summary>A membership action must never remove a whole definition.</summary>
        /// <param name="expected">List definition supplied by an unexpected deletion</param>
        /// <param name="cancellationToken">Cancellation token supplied by an unexpected deletion</param>
        public Task<ClipListResult> DeleteAsync(ClipList expected, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Unexpected list deletion.");
    }
}
