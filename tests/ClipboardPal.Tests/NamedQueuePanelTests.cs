using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Core.ViewModels;

namespace ClipboardPal.Tests;

public sealed partial class PanelInteractionTests
{
    /// <summary>Keeps all three tab hit targets and usable query input beside a long list name in every locale.</summary>
    [Theory]
    [InlineData(360)]
    [InlineData(440)]
    [InlineData(480)]
    [InlineData(580)]
    [InlineData(660)]
    [InlineData(680)]
    [InlineData(900)]
    [InlineData(1080)]
    [InlineData(360, 200)]
    [InlineData(320, 200)]
    [InlineData(480, 200)]
    [InlineData(680, 260)]
    [InlineData(360, 360)]
    [InlineData(320, 550, true)]
    public Task NamedQueueHeaderFitsLocalizedTabs(int width, int height = 316, bool side = false)
    {
        var localization = new LocalizationService();
        var samples = SampleCards(200);
        samples[0].IsQueued = true;
        return WithPanelAsync(samples, async (window, model, settings, _, token) =>
        {
            if (side)
            {
                window.HidePanel();
                settings.PanelDock = PanelDock.Left;
                window.ShowPanel();
            }
            window.Width = width;
            window.Height = height;
            var queue = new ClipList(Guid.NewGuid(), new string('W', ClipListStore.MaxNameLength),
                ClipListKind.Queue, model.Items.Select(clip => clip.Id).ToArray());
            Assert.True(model.OpenNamedQueue(queue));
            model.SearchText = "synthetic 00";
            await model.AwaitSearchAsync(token);
            model.SelectFirst();
            var cards = window.FindControl<ItemsControl>("ClipsList")!;
            var switcher = window.FindControl<Border>("SpaceSwitcher")!;
            var tabs = window.FindControl<Panel>("SpaceSwitcherTabs")!.Children;
            var actions = window.FindControl<StackPanel>("HeaderActions")!;
            var search = SearchBox(window);
            var searchBorder = window.FindControl<Border>("SearchBorder")!;
            foreach (var language in Enum.GetValues<UiLanguage>())
            {
                localization.SetLanguage(language);
                await model.AwaitSearchAsync(token);
                foreach (var paused in new[] { true, false })
                {
                    window.TogglePause();
                    Assert.Equal(paused, settings.Privacy.IsPaused);
                    await SettleLayoutAsync(window);
                    var folder = Environment.GetEnvironmentVariable("CLIPBOARDPAL_WORKFLOW_CAPTURE_DIR");
                    if (paused && !string.IsNullOrEmpty(folder))
                    {
                        await SettleCapturedPanelAsync(window, token);
                        File.WriteAllBytes(Path.Combine(folder, $"tabs-{width}-{height}-{language}.png"), CapturePanelFrame(window));
                    }
                    var area = new Rect(switcher.TranslatePoint(default, window)!.Value, switcher.Bounds.Size);
                    var tools = new Rect(actions.TranslatePoint(default, window)!.Value, actions.Bounds.Size);
                    var field = new Rect(searchBorder.TranslatePoint(default, window)!.Value, searchBorder.Bounds.Size);
                    Assert.False(area.Intersects(tools), $"{width} {language}: {area} overlaps {tools}");
                    Assert.False(field.Intersects(area) || field.Intersects(tools), $"{width} {language}: {field} overlaps {area} or {tools}");
                    Assert.True(search.Bounds.Width >= 64, $"{width} {language}: text input width {search.Bounds.Width}");
                    var count = Assert.Single(new[] { "CountLabel", "InlineCount" }
                        .Select(name => window.FindControl<TextBlock>(name)!), label => label.IsEffectivelyVisible);
                    Assert.Equal("10 / 200", count.Text);
                    Assert.Equal(3, tabs.Count);
                    foreach (var tab in tabs)
                    {
                        var bounds = new Rect(tab.TranslatePoint(default, window)!.Value, tab.Bounds.Size);
                        Assert.True(bounds.Left >= area.Left && bounds.Right <= area.Right &&
                            bounds.Left >= 0 && bounds.Right <= window.Bounds.Width && bounds.Width >= 36,
                            $"{width} {language}: tab {bounds} outside {area}");
                    }
                    Assert.True(window.FindControl<TextBlock>("QueueTitle")!.Bounds.Width >= 24,
                        $"{width} {language}: title unusable");
                    AssertSelectedCardVisible(window, cards, 0);
                }
            }
            model.Space = PanelSpace.History;
            await model.AwaitSearchAsync(token);
            await SettleLayoutAsync(window);
            var badge = window.FindControl<Panel>("QueueCountSlot")!.GetVisualDescendants().OfType<TextBlock>().Single();
            Assert.True(badge.IsEffectivelyVisible);
            Assert.Equal("1", badge.Text);
            Assert.Equal(1, model.QueueCount);
        }, localization: localization);
    }

    /// <summary>Drives the palette, queue manager, keyboard reorder, card removal and return to the default queue.</summary>
    [Fact]
    public Task NamedQueuePanelOpensReordersRemovesAndReturnsToDefault() =>
        WithNamedQueuesAsync(async (window, model, _, platform, library, token) =>
        {
            Press(window, Key.K, PhysicalKey.K, RawInputModifiers.Control);
            window.KeyTextInput(model.Loc["clipList.queue.title"]);
            var palette = window.FindControl<ListBox>("PaletteResults")!;
            Assert.Single(palette.Items.Cast<object>());
            Press(window, Key.Enter, PhysicalKey.Enter);
            var editor = Assert.IsType<ClipCollectionsWindow>(window.LibraryWindow);
            var open = editor.FindControl<Button>("OpenButton")!;
            await WaitForCollectionControlAsync(open, token);
            editor.FindControl<ListBox>("CollectionsList")!.SelectedItem =
                editor.LoadedLists!.Single(l => l.Id == library.A.Id);
            open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            while (window.LibraryWindow is not null)
            {
                await Task.Delay(5, token);
            }
            await model.AwaitSearchAsync(token);
            await SettleLayoutAsync(window);
            Assert.True(SearchBox(window).IsFocused);
            Assert.True(platform.HasLivePasteTarget);
            Assert.Equal(library.A.Name, window.FindControl<TextBlock>("QueueTitle")!.Text);
            Assert.Equal(library.A.ItemIds, model.FilteredItems.Select(i => i.Id));
            Assert.Equal(2, model.QueueCount);
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(), b =>
                b.Classes.Contains("queue-toggle") && b.IsEffectivelyVisible);
            var moved = model.FilteredItems[1];
            model.SelectItem(moved);
            Press(window, Key.Up, PhysicalKey.ArrowUp, RawInputModifiers.Alt);
            while (model.NamedQueueBusy)
            {
                await Task.Delay(5, token);
            }
            await model.AwaitSearchAsync(token);
            await SettleLayoutAsync(window);
            Assert.Same(moved, model.FilteredItems[0]);
            Assert.Same(moved, model.SelectedClip);
            Assert.Equal(library.A.ItemIds.Reverse(), (await library.ReadAAsync(token)).ItemIds);
            var remove = Assert.Single(window.GetVisualDescendants().OfType<Button>(), b =>
                ReferenceEquals(b.Tag, moved) && b.IsEffectivelyVisible && Equals(ToolTip.GetTip(b), model.DeleteTooltip));
            remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            while (model.NamedQueueBusy)
            {
                await Task.Delay(5, token);
            }
            await model.AwaitSearchAsync(token);
            Assert.Equal(library.A.ItemIds[0], Assert.Single(model.FilteredItems).Id);
            Assert.Equal(library.A.ItemIds[0], Assert.Single((await library.ReadAAsync(token)).ItemIds));
            Assert.Equal(3, model.Items.Count);
            var tab = window.FindControl<Button>("QueueTab")!;
            var center = tab.TranslatePoint(new Point(tab.Bounds.Width / 2, tab.Bounds.Height / 2), window);
            Assert.NotNull(center);
            window.MouseDown(center.Value, MouseButton.Left);
            window.MouseUp(center.Value, MouseButton.Left);
            Assert.Null(model.NamedQueue);
            Assert.Equal(library.A.ItemIds[0], Assert.Single(model.FilteredItems).Id);
            Assert.Empty(platform.CopiedText);
        });

    /// <summary>After an asynchronous search, selection follows a clip moved away from the first slot.</summary>
    [Fact]
    public Task NamedQueueDownKeepsTheMovedClipSelectedUnderSearch() =>
        WithNamedQueuesAsync(async (window, model, _, platform, library, token) =>
        {
            Assert.True(model.OpenNamedQueue(library.A));
            window.KeyTextInput("synthetic");
            await model.AwaitSearchAsync(token);
            await SettleLayoutAsync(window);
            Assert.Equal("synthetic", model.SearchText);
            var moved = model.FilteredItems[0];
            model.SelectItem(moved);
            Press(window, Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.Alt);
            while (model.NamedQueueBusy)
            {
                await Task.Delay(5, token);
            }
            await model.AwaitSearchAsync(token);
            await SettleLayoutAsync(window);
            Assert.Equal(library.A.ItemIds.Reverse(), (await library.ReadAAsync(token)).ItemIds);
            Assert.Same(moved, model.FilteredItems[1]);
            Assert.Same(moved, model.SelectedClip);
            Assert.Equal("synthetic", model.SearchText);
            Assert.True(SearchBox(window).IsFocused);
            Assert.Empty(platform.CopiedText);
        });

    /// <summary>Consumes only the chosen list when the same clip belongs to three queues.</summary>
    [Theory]
    [InlineData(PasteResult.Posted, true, true)]
    [InlineData(PasteResult.Posted, true, false)]
    [InlineData(PasteResult.Posted, false, false)]
    [InlineData(PasteResult.ManualPaste, true, false)]
    [InlineData(PasteResult.Rejected, true, true)]
    public Task NamedQueueAdvanceRequiresPostedEventAndPreference(PasteResult result, bool consume, bool hide) =>
        WithNamedQueuesAsync(async (window, model, settings, platform, library, token) =>
        {
            settings.QueueRemoveAfterPaste = consume;
            settings.HidePopupAfterPaste = hide;
            platform.DispatchResult = result;
            Assert.True(model.OpenNamedQueue(library.A));
            var shared = model.FilteredItems[0];
            model.SelectItem(shared);
            Press(window, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Shift);
            await platform.PasteCompleted.WaitAsync(token);
            while (model.NamedQueueBusy)
            {
                await Task.Delay(5, token);
            }
            if (hide)
            {
                window.ShowPanel();
                await SettleLayoutAsync(window);
            }
            var expected = result == PasteResult.Posted && consume ? library.A.ItemIds.Skip(1) : library.A.ItemIds;
            Assert.Equal(expected, (await library.ReadAAsync(token)).ItemIds);
            Assert.Equal(expected, model.FilteredItems.Select(i => i.Id));
            Assert.Equal(library.B.ItemIds, (await library.ReadBAsync(token)).ItemIds);
            Assert.True(shared.IsQueued);
            Assert.Single(platform.CopiedText);
            Assert.Equal(result == PasteResult.Posted ? 1 : 0, platform.PasteCount);
            Assert.Empty(model.TrashItems);
        });

    /// <summary>Distinguishes revocation before posting from an acknowledgement received after switching lists.</summary>
    [Theory]
    [InlineData(PasteResult.Posted)]
    [InlineData(PasteResult.Rejected)]
    public Task NamedQueueLateReceiptCanOnlyChangeTheOriginalList(PasteResult receipt) =>
        WithNamedQueuesAsync(async (window, model, settings, platform, library, token) =>
        {
            settings.QueueRemoveAfterPaste = true;
            platform.PendingPaste = new TaskCompletionSource<PasteResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            Assert.True(model.OpenNamedQueue(library.A));
            model.SelectIndex(0);
            Press(window, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Shift);
            await platform.PasteCompleted.WaitAsync(token);
            Assert.True(platform.PendingPasteIsCurrent!());
            Assert.True(model.OpenNamedQueue(library.B));
            Assert.False(platform.PendingPasteIsCurrent!());
            Assert.True(platform.PasteToken.IsCancellationRequested);
            platform.PendingPaste.SetResult(receipt);
            await SettleLayoutAsync(window);
            while (model.NamedQueueBusy)
            {
                await Task.Delay(5, token);
            }
            var expectedA = receipt == PasteResult.Posted ? library.A.ItemIds.Skip(1) : library.A.ItemIds;
            Assert.Equal(expectedA, (await library.ReadAAsync(token)).ItemIds);
            Assert.Equal(library.B.ItemIds, (await library.ReadBAsync(token)).ItemIds);
            Assert.Equal(library.B.Id, model.NamedQueue?.Id);
            Assert.Equal(library.B.ItemIds, model.FilteredItems.Select(item => item.Id));
            Assert.True(model.Items.Single(i => i.Id == library.A.ItemIds[0]).IsQueued);
            Assert.Single(platform.CopiedText);
        });

    /// <summary>A conflicting save blocks another paste and opens the latest definition for explicit review.</summary>
    [Fact]
    public Task NamedQueueConflictRequiresReviewAndNeverRetriesThePaste() =>
        WithNamedQueuesAsync(async (window, model, settings, platform, library, token) =>
        {
            settings.QueueRemoveAfterPaste = true;
            settings.HidePopupAfterPaste = true;
            Assert.True(model.OpenNamedQueue(library.A));
            var newer = library.A with { Name = "Updated", ItemIds = library.A.ItemIds.Reverse().ToArray() };
            Assert.Equal(ClipListStatus.Success, (await library.Store.SaveAsync(library.A, newer, token)).Status);
            Press(window, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Shift);
            await platform.PasteCompleted.WaitAsync(token);
            while (model.NamedQueueBusy)
            {
                await Task.Delay(5, token);
            }
            window.ShowPanel();
            await SettleLayoutAsync(window);
            Assert.True(model.NamedQueueNeedsReload);
            Assert.True(window.FindControl<Border>("NamedQueueAlert")!.IsEffectivelyVisible);
            Press(window, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Shift);
            Assert.Single(platform.CopiedText);
            Assert.Equal(1, platform.PasteCount);
            Assert.Equal(newer.ItemIds, (await library.ReadAAsync(token)).ItemIds);
            window.FindControl<Button>("ReviewQueueButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var editor = Assert.IsType<ClipCollectionsWindow>(window.LibraryWindow);
            var open = editor.FindControl<Button>("OpenButton")!;
            await WaitForCollectionControlAsync(open, token);
            open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            while (window.LibraryWindow is not null)
            {
                await Task.Delay(5, token);
            }
            Assert.False(model.NamedQueueNeedsReload);
            Assert.Equal("Updated", model.QueueTitle);
            Assert.Equal(newer.ItemIds, model.FilteredItems.Select(i => i.Id));
            Assert.Single(platform.CopiedText);
        });

    /// <summary>Creates an isolated library with a shared default clip and distinct secondary members.</summary>
    private static async Task WithNamedQueuesAsync(
        Func<MainWindow, MainViewModel, AppSettings, Platform, QueueLibrary, CancellationToken, Task> check)
    {
        var folder = Directory.CreateTempSubdirectory("clipboardpal-queue-panel-");
        try
        {
            var store = new ClipListStore(Path.Combine(folder.FullName, ClipListStore.FileName));
            var cards = SampleCards(3);
            cards[0].IsQueued = true;
            var a = new ClipList(Guid.NewGuid(), "First queue", ClipListKind.Queue, [cards[0].Id, cards[1].Id]);
            var b = new ClipList(Guid.NewGuid(), "Second queue", ClipListKind.Queue, [cards[2].Id, cards[0].Id]);
            Assert.Equal(ClipListStatus.Success, (await store.SaveAsync(null, a)).Status);
            Assert.Equal(ClipListStatus.Success, (await store.SaveAsync(null, b)).Status);
            var library = new QueueLibrary(store, a, b);
            await WithPanelAsync(cards, (window, model, settings, platform, token) =>
            {
                settings.PermissionAccessibility = true;
                return check(window, model, settings, platform, library, token);
            }, collectionStore: store);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>Reopens the file for every assertion instead of relying on the panel's cached revision.</summary>
    private sealed record QueueLibrary(IClipListStore Store, ClipList A, ClipList B)
    {
        /// <summary>Reads the stored order of the original queue.</summary>
        internal async Task<ClipList> ReadAAsync(CancellationToken token) =>
            (await Store.LoadAsync(token)).Lists.Single(l => l.Id == A.Id);

        /// <summary>Reads the stored order of the alternate queue.</summary>
        internal async Task<ClipList> ReadBAsync(CancellationToken token) =>
            (await Store.LoadAsync(token)).Lists.Single(l => l.Id == B.Id);
    }
}
