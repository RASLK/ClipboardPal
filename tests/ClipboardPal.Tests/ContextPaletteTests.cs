using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Core.ViewModels;

namespace ClipboardPal.Tests;

public sealed partial class PanelInteractionTests
{
    /// <summary>A late capture replacing the only visible card cannot rearm a selected clipboard command.</summary>
    /// <param name="paste">Whether the stale command under test requests a paste instead of a copy</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ContextPaletteLateCaptureRequiresReselectionBeforeCopyOrPaste(bool paste) =>
        WithPanelAsync(SampleCards(1), async (window, model, settings, platform, token) =>
        {
            const string replacement = "replacement synthetic card";
            settings.PopupItemLimit = 1;
            settings.MoveRecentToTop = true;
            var old = Assert.Single(model.FilteredItems);
            Assert.NotEqual(replacement, old.Text);
            Press(
                window: window,
                key: Key.K,
                physicalKey: PhysicalKey.K,
                modifiers: RawInputModifiers.Control);
            var results = window.GetControl<ListBox>("PaletteResults");
            var run = window.GetControl<Button>("PaletteRun");
            var caption = model.Loc[paste ? "hint.paste" : "panel.command.copy"];
            window.GetControl<TextBox>("PaletteQuery").Text = caption;
            results.SelectedItem = Assert.Single(results.Items.OfType<PaletteEntry>(), entry => entry.Caption == caption);
            Assert.True(run.IsEnabled);

            model.AddCaptured(new ClipItem { Text = replacement, Hash = HistoryStore.Sha256Text(replacement), CreatedAt = DateTime.Now });
            await model.AwaitSearchAsync(token);
            await SettleLayoutAsync(window);
            Assert.Equal(replacement, Assert.Single(model.FilteredItems).Text);
            Press(window, Key.Enter, PhysicalKey.Enter);
            await SettleLayoutAsync(window);
            Assert.Equal(0, platform.PasteCount);
            Assert.Empty(platform.CopiedText);
            Assert.True(window.GetControl<Border>("CommandPalette").IsVisible);
            Assert.Equal(-1, results.SelectedIndex);
            Assert.False(run.IsEnabled);

            results.SelectedItem = Assert.Single(results.Items.OfType<PaletteEntry>(), entry => entry.Caption == caption);
            Assert.True(run.IsEnabled);
            Press(window, Key.Enter, PhysicalKey.Enter);
            await WaitForContextPaletteAsync(() => platform.CopiedText.Count == 1 && platform.PasteCount == (paste ? 1 : 0), token);
            Assert.Equal(replacement, Assert.Single(platform.CopiedText));
        });

    /// <summary>A stale action cannot open a draft for a different card, and only explicit copy publishes.</summary>
    [Fact]
    public Task ContextPaletteUsesCurrentCardAndCopiesOnlyFromTheDraft()
    {
        const string input = "https://example.test/a?utm_source=sample&item=12";
        const string clean = "https://example.test/a?item=12";
        var cards = SampleCards(2);
        cards[0].Text = """{"test":1}""";
        cards[1].Text = input;
        return WithPanelAsync(cards, async (window, model, _, platform, token) =>
        {
            var json = model.Items.Single(item => item.Id == cards[0].Id);
            var link = model.Items.Single(item => item.Id == cards[1].Id);
            model.SelectItem(json);
            await OpenContextPaletteAsync(window, model.Loc["tools.action.FormatJson"], token);
            model.SelectItem(link);
            window.GetControl<Button>("PaletteRun").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Null(window.ToolsEditor);
            Assert.True(window.GetControl<Border>("CommandPalette").IsVisible);

            window.GetControl<TextBox>("PaletteQuery").Text = model.Loc["tools.action.RemoveUrlTracking"];
            await WaitForContextPaletteAsync(() => window.GetControl<ListBox>("PaletteResults").Items.Count == 1, token);
            Press(window, Key.Enter, PhysicalKey.Enter);
            var tools = Assert.IsType<TextToolsWindow>(window.ToolsEditor);
            var editor = tools.GetControl<TextBox>("Editor");
            var undo = tools.GetControl<Button>("UndoActionButton");
            await WaitForContextPaletteAsync(() => undo.IsEnabled, token);
            Assert.False(window.IsPanelOnScreen);
            Assert.Equal(clean, editor.Text);
            Assert.Empty(platform.CopiedText);
            Assert.Equal(input, link.Text);

            undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(input, editor.Text);
            editor.Text = "reviewed draft";
            tools.GetControl<Button>("CopyButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitForContextPaletteAsync(() => window.ToolsEditor is null, token);
            Assert.Equal("reviewed draft", Assert.Single(platform.CopiedText));
            Assert.Equal(input, link.Text);
            Assert.Equal(cards[0].Text, json.Text);
            Assert.Equal(0, platform.PasteCount);
        });
    }

    /// <summary>A format-shaped value that cannot be emitted remains intact in an editable draft after failure.</summary>
    [Fact]
    public Task ContextPaletteFailedTransformationKeepsTheOriginalDraft()
    {
        const string malformed = """{"value":"\ud800"}""";
        var cards = SampleCards(1);
        cards[0].Text = malformed;
        return WithPanelAsync(cards, async (window, model, _, platform, token) =>
        {
            await OpenContextPaletteAsync(window, model.Loc["tools.action.FormatJson"], token);
            Press(window, Key.Enter, PhysicalKey.Enter);
            var tools = Assert.IsType<TextToolsWindow>(window.ToolsEditor);
            await WaitForContextPaletteAsync(() => tools.GetControl<TextBlock>("Message").Text == model.Loc["tools.invalid"], token);
            var editor = tools.GetControl<TextBox>("Editor");
            Assert.False(editor.IsReadOnly);
            Assert.Equal(malformed, editor.Text);
            Assert.False(tools.GetControl<Button>("UndoActionButton").IsEnabled);
            Assert.Equal(malformed, Assert.Single(model.Items).Text);
            tools.KeyPress(
                key: Key.Escape,
                modifiers: RawInputModifiers.None,
                physicalKey: PhysicalKey.Escape,
                keySymbol: null);
            Assert.Null(window.ToolsEditor);
            Assert.Empty(platform.CopiedText);
        });
    }

    /// <summary>OCR updates refresh the current context and an exclusion immediately prevents using the old action.</summary>
    [Fact]
    public async Task ContextPaletteUpdatesOcrAndRejectsAnExcludedCard()
    {
        using var cards = new ComparisonCards(withOcr: true);
        await WithPanelAsync(cards.Items, async (window, model, settings, platform, token) =>
        {
            var image = model.Items.Single(item => item.Id == cards.Items[0].Id);
            model.SelectItem(image);
            Press(
                window: window,
                key: Key.K,
                physicalKey: PhysicalKey.K,
                modifiers: RawInputModifiers.Control);
            var results = window.GetControl<ListBox>("PaletteResults");
            window.GetControl<TextBox>("PaletteQuery").Text = model.Loc["tools.action.HexToRgb"];
            Assert.Empty(results.Items);
            image.OcrText = "#aabbcc";
            await WaitForContextPaletteAsync(() => results.Items.Count == 1, token);

            settings.ExcludedApps = image.SourceApp!;
            settings.HideExcludedAppHistory = true;
            window.GetControl<Button>("PaletteRun").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Null(window.ToolsEditor);
            await WaitForContextPaletteAsync(() => results.Items.Count == 0, token);
            Assert.Empty(platform.CopiedText);
        });
    }

    /// <summary>A named workspace can replace a pending search without receiving any of its late results.</summary>
    /// <param name="kind">Whether the workspace is a manual collection or a named queue</param>
    [Theory]
    [InlineData(ClipListKind.Collection)]
    [InlineData(ClipListKind.Queue)]
    public async Task ContextPaletteWorkspaceCancelsTheOutgoingSearch(ClipListKind kind)
    {
        var folder = Directory.CreateTempSubdirectory("clipboardpal-workspace-search-");
        try
        {
            var store = new ClipListStore(Path.Combine(folder.FullName, ClipListStore.FileName));
            var cards = SampleCards(3);
            var group = new ClipList(
                Id: Guid.NewGuid(),
                Name: "Synthetic release ideas",
                Kind: kind,
                ItemIds: [cards[2].Id]);
            Assert.Equal(ClipListStatus.Success, (await store.SaveAsync(null, group)).Status);
            await WithPanelAsync(
                samples: cards,
                test: async (window, model, _, platform, token) =>
            {
                model.SearchText = "synthetic 001";
                var previous = model.AwaitSearchAsync();
                var publish = await platform.SearchCompletions.Reader.ReadAsync(token);
                Assert.True(model.IsSearching);
                await SwitchContextWorkspaceAsync(
                    window: window,
                    model: model,
                    list: group,
                    token: token);
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => previous.WaitAsync(token));
                publish();
                Assert.Equal(group.ItemIds, model.FilteredItems.Select(item => item.Id));
                Assert.Empty(platform.CopiedText);
            },
                holdSearchResults: true,
                collectionStore: store);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>A pending library read cannot switch the workspace after the palette session has been hidden.</summary>
    [Fact]
    public Task ContextPaletteWorkspaceReadCannotApplyAfterPanelHide()
    {
        var cards = SampleCards(2);
        var list = new ClipList(
            Id: Guid.NewGuid(),
            Name: "Synthetic delayed queue",
            Kind: ClipListKind.Queue,
            ItemIds: [cards[1].Id]);
        var store = new DelayedWorkspaceRead(list);
        return WithPanelAsync(cards, async (window, model, _, platform, token) =>
        {
            try
            {
                await OpenContextPaletteAsync(window, list.Name, token);
                Press(window, Key.Enter, PhysicalKey.Enter);
                await store.ConfirmStarted.Task.WaitAsync(token);
                window.HidePanel();
                window.ShowPanel();
                await SettleLayoutAsync(window);
                Assert.False(window.GetControl<Border>("CommandPalette").IsVisible);
                Assert.True(model.IsHistorySpace);
                store.ReleaseConfirmation.TrySetResult();
                await store.ConfirmFinished.Task.WaitAsync(token);
                await SettleLayoutAsync(window);
                Assert.True(model.IsHistorySpace);
                Assert.Null(model.NamedQueue);
                Assert.Empty(platform.CopiedText);
                await SwitchContextWorkspaceAsync(
                    window: window,
                    model: model,
                    list: list,
                    token: token);
            }
            finally
            {
                store.ReleaseConfirmation.TrySetResult();
            }
        }, collectionStore: store);
    }

    /// <summary>A deleted definition found during confirmation never becomes the active workspace.</summary>
    [Fact]
    public async Task ContextPaletteWorkspaceRejectsADeletedDefinition()
    {
        var folder = Directory.CreateTempSubdirectory("clipboardpal-workspace-delete-");
        try
        {
            var store = new ClipListStore(Path.Combine(folder.FullName, ClipListStore.FileName));
            var cards = SampleCards(2);
            var list = new ClipList(
                Id: Guid.NewGuid(),
                Name: "Synthetic removed queue",
                Kind: ClipListKind.Queue,
                ItemIds: [cards[1].Id]);
            Assert.Equal(ClipListStatus.Success, (await store.SaveAsync(null, list)).Status);
            await WithPanelAsync(cards, async (window, model, _, platform, token) =>
            {
                await OpenContextPaletteAsync(window, list.Name, token);
                Assert.Equal(ClipListStatus.Success, (await store.DeleteAsync(list, token)).Status);
                Press(window, Key.Enter, PhysicalKey.Enter);
                await WaitForContextPaletteAsync(() => !window.GetControl<Border>("CommandPalette").IsVisible, token);
                Assert.Equal(model.Loc["context.workspace.removed"], model.ToastMessage);
                Assert.True(model.IsHistorySpace);
                Assert.Null(model.NamedQueue);
                Assert.Empty(platform.CopiedText);
            }, collectionStore: store);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>Restores each workspace's inputs and reads the saved queue order in a fresh model.</summary>
    [Fact]
    public async Task ContextPaletteWorkspacesRetainTheirOwnStateAndReadTheLibraryOnReopen()
    {
        var folder = Directory.CreateTempSubdirectory("clipboardpal-workspace-state-");
        try
        {
            var path = Path.Combine(folder.FullName, ClipListStore.FileName);
            var store = new ClipListStore(path);
            var cards = SampleCards(4);
            cards[1].IsPinned = true;
            var group = new ClipList(
                Id: Guid.NewGuid(),
                Name: "Synthetic collection",
                Kind: ClipListKind.Collection,
                ItemIds: [cards[0].Id, cards[1].Id]);
            var queue = new ClipList(
                Id: Guid.NewGuid(),
                Name: "Synthetic queue",
                Kind: ClipListKind.Queue,
                ItemIds: [cards[0].Id, cards[1].Id]);
            var otherQueue = new ClipList(
                Id: Guid.NewGuid(),
                Name: "Synthetic alternate",
                Kind: ClipListKind.Queue,
                ItemIds: [cards[2].Id]);
            foreach (var list in new[] { group, queue, otherQueue })
            {
                Assert.Equal(ClipListStatus.Success, (await store.SaveAsync(null, list)).Status);
            }

            await WithPanelAsync(cards, async (window, model, settings, platform, token) =>
            {
                settings.RememberCardPosition = true;
                model.SearchText = "000";
                await model.AwaitSearchAsync(token);
                await SwitchContextWorkspaceAsync(
                    window: window,
                    model: model,
                    list: group,
                    token: token);
                Assert.Empty(model.SearchText);
                model.SearchText = "001";
                model.SearchPinnedOnly = true;
                await model.AwaitSearchAsync(token);

                await SwitchContextWorkspaceAsync(
                    window: window,
                    model: model,
                    list: queue,
                    token: token);
                Assert.Empty(model.SearchText);
                Assert.False(model.SearchPinnedOnly);
                model.SearchText = "synthetic";
                await model.AwaitSearchAsync(token);
                Assert.True(await model.MoveNamedQueueAsync(model.FilteredItems[1], 0, store));
                await model.AwaitSearchAsync(token);
                Assert.Equal([cards[1].Id, cards[0].Id], model.FilteredItems.Select(item => item.Id));

                await SwitchContextWorkspaceAsync(
                    window: window,
                    model: model,
                    list: otherQueue,
                    token: token);
                Assert.Empty(model.SearchText);
                await SwitchContextWorkspaceAsync(
                    window: window,
                    model: model,
                    list: queue,
                    token: token);
                Assert.Equal("synthetic", model.SearchText);
                Assert.Equal([cards[1].Id, cards[0].Id], model.FilteredItems.Select(item => item.Id));

                await OpenContextPaletteAsync(window, model.Loc["tab.history"], token);
                var current = string.Format(model.Loc["context.current"], string.Format(model.Loc["context.queue"], queue.Name));
                Assert.Equal(current, window.GetControl<TextBlock>("PaletteWorkspace").Text);
                Press(window, Key.Enter, PhysicalKey.Enter);
                await model.AwaitSearchAsync(token);
                Assert.True(model.IsHistorySpace);
                Assert.False(model.HasActiveCollection);
                Assert.Equal("000", model.SearchText);
                Assert.False(model.SearchPinnedOnly);

                await SwitchContextWorkspaceAsync(
                    window: window,
                    model: model,
                    list: group,
                    token: token);
                Assert.Equal("001", model.SearchText);
                Assert.True(model.SearchPinnedOnly);
                Assert.Equal(cards[1].Id, Assert.Single(model.FilteredItems).Id);
                window.HidePanel();
                window.ShowPanel();
                await model.AwaitSearchAsync(token);
                Assert.Equal(group.Id, model.ActiveCollection?.Id);
                Assert.Empty(model.SearchText);
                Assert.True(model.SearchPinnedOnly);

                Assert.Empty(platform.CopiedText);
                Assert.Equal(0, platform.PasteCount);
            }, collectionStore: store);

            await WithPanelAsync(cards, async (window, model, _, platform, token) =>
            {
                Assert.Null(model.NamedQueue);
                Assert.Null(model.ActiveCollection);
                await SwitchContextWorkspaceAsync(
                    window: window,
                    model: model,
                    list: queue,
                    token: token);
                Assert.Empty(model.SearchText);
                Assert.Equal([cards[1].Id, cards[0].Id], model.FilteredItems.Select(item => item.Id));
                Assert.Empty(platform.CopiedText);
            }, collectionStore: new ClipListStore(path));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>Opens a named workspace using the same palette query and confirmation a user sees.</summary>
    /// <param name="window">Panel that opens and confirms the palette entry</param>
    /// <param name="model">Model whose active collection or named queue is observed</param>
    /// <param name="list">Workspace selected by its displayed name</param>
    /// <param name="token">Cancellation token for palette readiness and search completion</param>
    private static async Task SwitchContextWorkspaceAsync(MainWindow window, MainViewModel model, ClipList list,
        CancellationToken token)
    {
        await OpenContextPaletteAsync(window, list.Name, token);
        Press(window, Key.Enter, PhysicalKey.Enter);
        await WaitForContextPaletteAsync(() => list.Kind == ClipListKind.Collection ? model.ActiveCollection?.Id == list.Id :
            model.IsNamedQueueSpace && model.NamedQueueId == list.Id, token);
        await model.AwaitSearchAsync(token);
    }

    /// <summary>Opens the palette and waits for the selected contextual row or list name to appear.</summary>
    /// <param name="window">Panel that owns the command palette</param>
    /// <param name="filter">Query that narrows the palette to one result</param>
    /// <param name="token">Cancellation token for the result wait</param>
    private static async Task OpenContextPaletteAsync(MainWindow window, string filter, CancellationToken token)
    {
        Press(
            window: window,
            key: Key.K,
            physicalKey: PhysicalKey.K,
            modifiers: RawInputModifiers.Control);
        window.GetControl<TextBox>("PaletteQuery").Text = filter;
        await WaitForContextPaletteAsync(() => window.GetControl<ListBox>("PaletteResults").Items.Count == 1, token);
    }

    /// <summary>Lets dispatched search, draft and library work finish within the test session deadline.</summary>
    /// <param name="ready">Condition that indicates the dispatched work has finished</param>
    /// <param name="token">Cancellation token bounding the polling loop</param>
    private static async Task WaitForContextPaletteAsync(Func<bool> ready, CancellationToken token)
    {
        while (!ready())
        {
            await Task.Delay(10, token);
        }
    }

    /// <summary>Holds only the confirmation read and can return its result even after cancellation.</summary>
    /// <param name="list">Workspace definition served by the fake store</param>
    private sealed class DelayedWorkspaceRead(ClipList list) : IClipListStore
    {
        private int _reads;
        public TaskCompletionSource ConfirmStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseConfirmation { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ConfirmFinished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <inheritdoc />
        public async Task<ClipListResult> LoadAsync(CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _reads) == 2)
            {
                ConfirmStarted.TrySetResult();
                await ReleaseConfirmation.Task;
                ConfirmFinished.TrySetResult();
            }
            return new ClipListResult(ClipListStatus.Success, [list]);
        }

        /// <inheritdoc />
        public Task<ClipListResult> SaveAsync(ClipList? expected, ClipList replacement, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The palette must only read the library.");

        /// <inheritdoc />
        public Task<ClipListResult> DeleteAsync(ClipList expected, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The palette must only read the library.");
    }
}
