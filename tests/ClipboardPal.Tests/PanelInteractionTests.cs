using System.Runtime.ExceptionServices;
using System.Threading.Channels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Core.ViewModels;
using ClipboardPal.Platform;

namespace ClipboardPal.Tests;

[Collection("Feedback rendering")]
public sealed partial class PanelInteractionTests
{
    private const int CardCount = 200;

    /// <summary>Exercise visibility and opacity hiding so reusable panels cannot keep an invisible scene running.</summary>
    [Fact]
    public Task PanelTrimStopsUntilTheNextVisibleSession() =>
        WithPanelAsync(SampleCards(4), async (window, _, settings, _, token) =>
        {
            var app = Assert.IsAssignableFrom<App>(Application.Current);
            app.ApplyTheme(ThemeKind.NewYear);
            var trim = window.FindControl<ThemeScene>("PanelTrim")!;
            // The common fixture starts with reduced motion, including theme decorations.
            Assert.False(trim.IsPlaying);
            settings.ReducePanelMotion = false;
            Assert.True(trim.IsPlaying);
            Assert.False(trim.IsHitTestVisible);
            window.Opacity = 0;
            Assert.False(trim.IsPlaying);
            window.Opacity = 1;
            Assert.True(trim.IsPlaying);
            foreach (var dock in Enum.GetValues<PanelDock>())
            {
                window.HidePanel();
                Assert.False(trim.IsPlaying);
                await SettleLayoutAsync(window);
                settings.PanelDock = dock;
                window.ShowPanel();
                await SettleLayoutAsync(window);
                Assert.True(trim.IsPlaying);
                Assert.True(SearchBox(window).IsFocused);
            }
            app.ReduceMotion = true;
            Assert.False(trim.IsPlaying);
            Assert.Equal(ThemeKind.NewYear, trim.Palette);
        });

    /// <summary>Running OCR remains legible without a looping animation after reducing motion or hiding the panel.</summary>
    [Fact]
    public Task OcrPulseOnlyRunsInAVisiblePanelWithMotionEnabled() =>
        WithPanelAsync(SampleCards(1), async (window, model, settings, _, token) =>
        {
            // Exercise the real card template without starting a recognition job or reading a desktop file.
            model.FilteredItems[0] = new ClipItem { Type = ClipItemType.Image, OcrStatus = OcrStatus.Running };
            await SettleLayoutAsync(window);
            var badge = Assert.Single(window.GetVisualDescendants().OfType<Button>(),
                button => button.Classes.Contains("ocr-badge") && button.IsEffectivelyVisible);
            Assert.Contains("running", badge.Classes);
            // The first animation frame has full opacity. Wait for a visible change or a bounded timeout.
            async Task WaitForPulseAsync()
            {
                for (var i = 0; i < 15; i++)
                {
                    await Task.Delay(45, token);
                    using var frame = window.CaptureRenderedFrame();
                    if (badge.Opacity < .995)
                    {
                        return;
                    }
                }
                Assert.Fail("The OCR badge did not pulse during the first half-cycle.");
            }

            Assert.False(badge.IsAnimating(Visual.OpacityProperty));
            settings.ReducePanelMotion = false;
            await WaitForPulseAsync();
            settings.ReducePanelMotion = true;
            await SettleLayoutAsync(window);
            Assert.False(badge.IsAnimating(Visual.OpacityProperty));
            Assert.Equal(1, badge.Opacity);
            settings.ReducePanelMotion = false;
            await WaitForPulseAsync();
            window.HidePanel();
            await SettleLayoutAsync(window);
            Assert.False(badge.IsAnimating(Visual.OpacityProperty));
            Assert.Equal(1, badge.Opacity);
        });

    /// <summary>A held press must retain the original card hit area even at the edge of a wide side panel.</summary>
    [Fact]
    public Task CardFeedbackKeepsThePressedEdgeClickable() =>
        WithPanelAsync(SampleCards(2), async (window, model, settings, platform, token) =>
        {
            window.HidePanel();
            settings.ReducePanelMotion = false;
            settings.PanelDock = PanelDock.Left;
            window.ShowPanel();
            await SettleLayoutAsync(window);
            await Task.Delay(170, token);
            var container = window.FindControl<ItemsControl>("ClipsList")!.ContainerFromIndex(0)!;
            var card = Assert.Single(container.GetVisualDescendants().OfType<Border>(),
                border => border.Classes.Contains("clip-card"));
            var edge = card.TranslatePoint(new Point(1, card.Bounds.Height / 2), window)!.Value;
            window.MouseDown(edge, MouseButton.Left, RawInputModifiers.Control);
            Assert.Contains("pressed", card.Classes);
            await Task.Delay(160, token);
            window.MouseUp(edge, MouseButton.Left, RawInputModifiers.Control);
            Assert.True(model.FilteredItems[0].IsMarked);
            Assert.Equal(0, platform.PasteCount);
        });

    /// <summary>
    /// Shows and hides a headless panel, then checks that reopening restores keyboard focus and permits one paste
    /// </summary>
    [Fact]
    public Task ToggleReleasesThePanelAndReopeningStillAllowsPaste() =>
        WithPanelAsync(SampleCards(1), async (window, _, settings, platform, token) =>
        {
            settings.HidePopupAfterPaste = true;
            window.TogglePanel();
            Assert.False(window.IsPanelOnScreen);
            Assert.False(platform.PanelVisible);
            Assert.False(window.IsVisible);
            if (OperatingSystem.IsMacOS())
            {
                Assert.Equal(1, platform.FocusRestorations);
            }
            // HeadlessWindowImpl posts Deactivated at Input priority. Wait for the
            // previous window to lose focus before simulating a new user activation.
            await Dispatcher.UIThread.InvokeAsync(() => Assert.False(window.IsActive), DispatcherPriority.Background);

            window.TogglePanel();
            await SettleLayoutAsync(window);
            Assert.True(window.IsVisible);
            Assert.True(window.IsActive);
            Assert.True(platform.PanelVisible);
            Assert.True(SearchBox(window).IsFocused);

            Press(window, Key.Enter, PhysicalKey.Enter);
            await platform.PasteCompleted.WaitAsync(TimeSpan.FromSeconds(2), token);
            Assert.Equal("synthetic 000", Assert.Single(platform.CopiedText));
            Assert.Equal(1, platform.PasteCount);
            Assert.False(window.IsPanelOnScreen);
            Assert.Equal(OperatingSystem.IsMacOS() ? 1 : 0, platform.FocusRestorations);
        });

    /// <summary>
    /// Checks that keyboard navigation fully reveals the selected virtualized card after dock and theme changes
    /// </summary>
    /// <param name="horizontalDock">Dock setting for the horizontally flowing panel</param>
    /// <param name="verticalDock">Dock setting for the vertically flowing panel</param>
    /// <param name="lightTheme">Whether to verify the light theme instead of the dark theme</param>
    [Theory]
    [InlineData(PanelDock.Bottom, PanelDock.Left, false)]
    [InlineData(PanelDock.Top, PanelDock.Right, true)]
    public Task NavigationKeepsSelectedCardVisibleAcrossDockChanges(
        PanelDock horizontalDock, PanelDock verticalDock, bool lightTheme) =>
        WithPanelAsync(SampleCards(CardCount), async (window, model, settings, _, _) =>
        {
            var theme = lightTheme ? ThemeVariant.Light : ThemeVariant.Dark;
            window.RequestedThemeVariant = theme;

            foreach (var dock in new[] { horizontalDock, verticalDock, horizontalDock })
            {
                window.HidePanel();
                settings.PanelDock = dock;
                window.ShowPanel();
                var vertical = dock == verticalDock;
                if (!vertical)
                {
                    window.Width = 1800;
                }
                await SettleLayoutAsync(window);

                Assert.Equal(theme, window.ActualThemeVariant);
                if (!vertical)
                {
                    Assert.Equal(1800, window.Bounds.Width);
                }
                Assert.Equal(CardCount, model.FilteredItems.Count);
                Assert.True(SearchBox(window).IsFocused);
                var items = window.FindControl<ItemsControl>("ClipsList")!;
                var panel = Assert.IsType<VirtualizingStackPanel>(items.ItemsPanelRoot);
                Assert.Equal(vertical ? Orientation.Vertical : Orientation.Horizontal, panel.Orientation);
                AssertVirtualized(items);

                Press(window, Key.End, PhysicalKey.End);
                await SettleLayoutAsync(window);
                Assert.Equal(CardCount - 1, model.SelectedIndex());
                AssertSelectedCardVisible(window, items, CardCount - 1);
                AssertVirtualized(items);

                Press(window, vertical ? Key.Up : Key.Left, vertical ? PhysicalKey.ArrowUp : PhysicalKey.ArrowLeft);
                await SettleLayoutAsync(window);
                Assert.Equal(CardCount - 2, model.SelectedIndex());
                AssertSelectedCardVisible(window, items, CardCount - 2);

                Press(window, Key.Home, PhysicalKey.Home);
                await SettleLayoutAsync(window);
                Assert.Equal(0, model.SelectedIndex());
                AssertSelectedCardVisible(window, items, 0);
                AssertVirtualized(items);
            }
        });

    /// <summary>
    /// Presses Enter while search results are held and checks that only the matching card is copied and pasted when they publish
    /// </summary>
    [Fact]
    public Task SearchTextImmediatelyFollowedByEnterPastesOnlyTheMatchingCard() =>
        WithPanelAsync(SampleCards(3), async (window, model, _, platform, token) =>
        {
            window.KeyTextInput("synthetic 002");
            Assert.True(model.IsSearching);
            Press(window, Key.Enter, PhysicalKey.Enter);
            Assert.Empty(platform.CopiedText);
            Assert.Equal(0, platform.PasteCount);

            var complete = await platform.SearchCompletions.Reader.ReadAsync(token);
            complete();
            await platform.PasteCompleted.WaitAsync(token);

            Assert.Equal("synthetic 002", Assert.Single(model.FilteredItems).Text);
            Assert.Equal("synthetic 002", Assert.Single(platform.CopiedText));
            Assert.Equal(1, platform.PasteCount);
        }, holdSearchResults: true);

    /// <summary>
    /// Checks that Enter uses the matching query result before the recency update moves that card to the top
    /// </summary>
    [Fact]
    public Task EnterPastesTheSearchResultWhenRecentlyUsedCardsMoveToTheTop() =>
        WithPanelAsync(SampleCards(3), async (window, model, settings, platform, token) =>
        {
            settings.MoveRecentToTop = true;
            Assert.Equal("synthetic 000", model.Items[0].Text);

            window.KeyTextInput("synthetic 002");
            Assert.True(model.IsSearching);
            Press(window, Key.Enter, PhysicalKey.Enter);
            Assert.Empty(platform.CopiedText);

            var complete = await platform.SearchCompletions.Reader.ReadAsync(token);
            complete();
            await platform.PasteCompleted.WaitAsync(token);

            Assert.Equal("synthetic 002", Assert.Single(platform.CopiedText));
            Assert.Equal(1, platform.PasteCount);
            Assert.Equal("synthetic 002", model.Items[0].Text);
        }, holdSearchResults: true);

    /// <summary>
    /// Changes the query without another physical key and checks that the original deferred Enter cannot paste the replacement result
    /// </summary>
    [Fact]
    public Task ReplacingSearchTextCancelsEnterWhileTheFirstResultWaitsToPublish() =>
        WithPanelAsync(SampleCards(3), async (window, model, _, platform, token) =>
        {
            window.KeyTextInput("synthetic 001");
            var obsolete = await platform.SearchCompletions.Reader.ReadAsync(token);
            Press(window, Key.Enter, PhysicalKey.Enter);

            // Text input can change without another physical key, for example through an IME.
            SearchBox(window).SelectAll();
            window.KeyTextInput("synthetic 002");
            var latest = await platform.SearchCompletions.Reader.ReadAsync(token);
            obsolete();
            Assert.True(model.IsSearching);
            Assert.Empty(platform.CopiedText);
            latest();
            await SettleLayoutAsync(window);

            Assert.Equal("synthetic 002", Assert.Single(model.FilteredItems).Text);
            Assert.Empty(platform.CopiedText);
            Assert.Equal(0, platform.PasteCount);

            Press(window, Key.Enter, PhysicalKey.Enter);
            await SettleLayoutAsync(window);
            Assert.Equal("synthetic 002", Assert.Single(platform.CopiedText));
            Assert.Equal(1, platform.PasteCount);
        }, holdSearchResults: true);

    /// <summary>
    /// Closes and reopens the panel while search is in flight and checks that the previous Enter cannot affect the new session
    /// </summary>
    [Fact]
    public Task EscapeDiscardsPendingEnterEvenIfSearchFinishesInTheNextPanelSession() =>
        WithPanelAsync(SampleCards(3), async (window, model, _, platform, token) =>
        {
            window.KeyTextInput("synthetic 001");
            var oldResult = await platform.SearchCompletions.Reader.ReadAsync(token);
            Press(window, Key.Enter, PhysicalKey.Enter);
            Press(window, Key.Escape, PhysicalKey.Escape);
            Assert.False(window.IsPanelOnScreen);

            window.ShowPanel();
            Assert.Empty(SearchBox(window).Text ?? string.Empty);
            window.KeyTextInput("synthetic 002");
            var newResult = await platform.SearchCompletions.Reader.ReadAsync(token);
            oldResult();
            newResult();
            await SettleLayoutAsync(window);

            Assert.True(window.IsPanelOnScreen);
            Assert.Equal("synthetic 002", Assert.Single(model.FilteredItems).Text);
            Assert.Empty(platform.CopiedText);
            Assert.Equal(0, platform.PasteCount);

            Press(window, Key.Enter, PhysicalKey.Enter);
            Assert.Equal("synthetic 002", Assert.Single(platform.CopiedText));
            Assert.Equal(1, platform.PasteCount);
        }, holdSearchResults: true);

    /// <summary>
    /// Cycles history, queue, and trash with the keyboard while search retains focus and the clipboard stays untouched
    /// </summary>
    [Fact]
    public Task SpaceShortcutsCycleThroughQueueAndTrashWithSearchFocus() =>
        WithPanelAsync(
            [new ClipItem { Text = "queued sample", IsQueued = true },
             new ClipItem { Text = "trashed sample", IsInTrash = true, TrashedAt = DateTime.Now }],
            (window, model, _, platform, _) =>
            {
                Press(
                    window: window,
                    key: Key.Tab,
                    physicalKey: PhysicalKey.Tab,
                    modifiers: RawInputModifiers.Control);
                Assert.Equal(PanelSpace.Queue, model.Space);
                Assert.Equal("queued sample", Assert.Single(model.FilteredItems).Text);
                Assert.True(SearchBox(window).IsFocused);

                Press(
                    window: window,
                    key: Key.Tab,
                    physicalKey: PhysicalKey.Tab,
                    modifiers: RawInputModifiers.Control);
                Assert.Equal(PanelSpace.Trash, model.Space);
                Assert.Equal("trashed sample", Assert.Single(model.FilteredItems).Text);
                Assert.True(SearchBox(window).IsFocused);

                Press(
                    window: window,
                    key: Key.Tab,
                    physicalKey: PhysicalKey.Tab,
                    modifiers: RawInputModifiers.Control);
                Assert.Equal(PanelSpace.History, model.Space);
                Assert.Equal("queued sample", Assert.Single(model.FilteredItems).Text);
                Assert.True(SearchBox(window).IsFocused);
                Assert.Empty(platform.CopiedText);
                return Task.CompletedTask;
            });

    /// <summary>
    /// Checks that Enter and Escape are handled by an open menu even when focus has already returned to the window
    /// </summary>
    /// <param name="buttonName">Button whose menu is opened</param>
    [Theory]
    [InlineData("FilterButton")]
    [InlineData("OptionsButton")]
    public Task OpenMenuPreventsPanelEnterAndEscapeFromActingOnCards(string buttonName) =>
        WithPanelAsync(SampleCards(3), async (window, _, _, platform, _) =>
        {
            var popup = await OpenPanelMenuAsync(window, buttonName);
            var menu = Assert.IsAssignableFrom<Control>(popup.Child);
            var menuItem = menu.GetVisualDescendants().OfType<MenuItem>().First(item => item.IsVisible && item.IsEnabled);
            Assert.True(menuItem.Focus());
            var popupRoot = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(menuItem));
            Press(popupRoot, Key.Escape, PhysicalKey.Escape);
            Assert.False(popup.IsOpen);
            Assert.True(window.IsPanelOnScreen);

            // Exercise the window route even when focus has returned before the popup closes.
            var fallbackPopup = await OpenPanelMenuAsync(window, buttonName);
            Assert.True(SearchBox(window).Focus());
            Assert.True(window.IsActive);
            Assert.True(fallbackPopup.IsOpen);
            Press(window, Key.Enter, PhysicalKey.Enter);
            Assert.Empty(platform.CopiedText);
            Assert.Equal(0, platform.PasteCount);

            Press(window, Key.Escape, PhysicalKey.Escape);
            Assert.False(fallbackPopup.IsOpen);
            Assert.True(window.IsPanelOnScreen);
            Assert.Empty(platform.CopiedText);
            Assert.Equal(0, platform.PasteCount);
        });

    /// <summary>
    /// Activates the pinned-only filter from its popup with Enter and checks that it does not copy or paste a card
    /// </summary>
    [Fact]
    public Task EnterOnPinnedFilterChangesResultsWithoutCopyingOrPasting() =>
        WithPanelAsync(
            [new ClipItem { Text = "pinned sample", IsPinned = true }, new ClipItem { Text = "unpinned sample" }],
            async (window, model, _, platform, token) =>
            {
                Assert.Equal(2, model.FilteredItems.Count);
                var popup = await OpenPanelMenuAsync(window, "FilterButton");
                var menu = Assert.IsAssignableFrom<Control>(popup.Child);
                var filter = Assert.Single(menu.GetVisualDescendants().OfType<MenuItem>(),
                    item => Equals(item.Header, model.Loc["filters.pinned"]));
                Assert.True(filter.Focus());
                var popupRoot = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(filter));

                Press(popupRoot, Key.Enter, PhysicalKey.Enter);
                await model.AwaitSearchAsync(token);
                await SettleLayoutAsync(window);

                Assert.True(model.SearchPinnedOnly);
                Assert.Equal("pinned sample", Assert.Single(model.FilteredItems).Text);
                Assert.False(popup.IsOpen);
                Assert.True(window.IsPanelOnScreen);
                Assert.Empty(platform.CopiedText);
                Assert.Equal(0, platform.PasteCount);
            });

    /// <summary>
    /// Simulates a quick slot with automatic paste disabled and checks that releasing the chord clears its badge
    /// </summary>
    [Fact]
    public Task QuickSlotCopiesTheNumberedCardAndReleasesItsBadge() =>
        WithPanelAsync(SampleCards(3), async (window, model, settings, platform, _) =>
        {
            settings.QuickSlotAction = ClipAction.Copy;
            platform.ChangeQuickChord(true);
            await SettleLayoutAsync(window);
            Assert.Equal(2, model.FilteredItems[1].SlotNumber);
            var items = window.FindControl<ItemsControl>("ClipsList")!;
            var container = items.ContainerFromIndex(1);
            Assert.NotNull(container);
            var badge = Assert.Single(container.GetVisualDescendants().OfType<Border>(),
                border => border.Classes.Contains("slot-badge"));
            Assert.Contains("on", badge.Classes);
            Assert.Equal("2", Assert.IsType<TextBlock>(badge.Child).Text);

            platform.PressQuickSlot(2);
            Assert.Equal(1, model.SelectedIndex());
            Assert.Equal("synthetic 001", Assert.Single(platform.CopiedText));
            Assert.Equal(0, platform.PasteCount);

            platform.ChangeQuickChord(false);
            await SettleLayoutAsync(window);
            Assert.All(model.FilteredItems, item => Assert.Equal(0, item.SlotNumber));
            Assert.DoesNotContain("on", badge.Classes);
        });

    /// <summary>
    /// Changes search while a quick-mode candidate is selected and checks that only an explicit new cycle rearms commit
    /// </summary>
    [Fact]
    public Task ChangingSearchRequiresAQuickModeCycleBeforeAnotherCommit() =>
        WithPanelAsync(SampleCards(3), async (window, model, settings, platform, token) =>
        {
            settings.QuickModeEnabled = true;
            window.CycleOrReactivate();
            var previouslySelected = Assert.IsType<ClipItem>(model.QuickModeCurrent());

            window.KeyTextInput("synthetic 000");
            var complete = await platform.SearchCompletions.Reader.ReadAsync(token);
            complete();
            await SettleLayoutAsync(window);
            Assert.Same(previouslySelected, Assert.Single(model.FilteredItems));
            Assert.Same(previouslySelected, model.SelectedOrFirst());
            // The global commit callback needs a QuickModeCurrent candidate, even with a visible first card.
            Assert.Null(model.QuickModeCurrent());
            Assert.Empty(platform.CopiedText);
            Assert.Equal(0, platform.PasteCount);

            window.CycleOrReactivate();
            var current = Assert.IsType<ClipItem>(model.QuickModeCurrent());
            window.CommitClip(current);
            Assert.Equal("synthetic 000", Assert.Single(platform.CopiedText));
            Assert.Equal(1, platform.PasteCount);
        }, holdSearchResults: true);

    /// <summary>
    /// Marks two cards and checks that Escape clears both marks without dismissing the panel or writing the clipboard
    /// </summary>
    [Fact]
    public Task EscapeClearsMultipleMarkedCardsWithoutCopyingOrPasting() =>
        WithPanelAsync(SampleCards(3), (window, model, _, platform, _) =>
        {
            Press(
                window: window,
                key: Key.Space,
                physicalKey: PhysicalKey.Space,
                modifiers: RawInputModifiers.Control);
            Press(window, Key.Right, PhysicalKey.ArrowRight);
            Press(
                window: window,
                key: Key.Space,
                physicalKey: PhysicalKey.Space,
                modifiers: RawInputModifiers.Control);
            Assert.Equal(new[] { "synthetic 000", "synthetic 001" },
                model.FilteredItems.Where(item => item.IsMarked).Select(item => item.Text));
            var count = window.FindControl<TextBlock>("MarkedCount")!;
            Assert.True(count.IsVisible);
            Assert.Equal("2", count.Text);

            Press(window, Key.Escape, PhysicalKey.Escape);
            Assert.True(window.IsPanelOnScreen);
            Assert.False(count.IsVisible);
            Assert.DoesNotContain(model.FilteredItems, item => item.IsMarked);
            Assert.Empty(platform.CopiedText);
            Assert.Equal(0, platform.PasteCount);
            return Task.CompletedTask;
        });

    /// <summary>
    /// Toggles pause in the headless panel and checks the indicator and capture generation without changing stored monitoring
    /// </summary>
    [Fact]
    public Task PauseShortcutBlocksCaptureUntilResumedWithoutDisablingMonitoring() =>
        WithPanelAsync(SampleCards(1), (window, _, settings, platform, _) =>
        {
            const RawInputModifiers pauseChord = RawInputModifiers.Control | RawInputModifiers.Shift;
            var indicator = window.FindControl<TextBlock>("PauseIndicator")!;
            var generation = Assert.IsType<long>(settings.Privacy.CaptureGeneration);
            Assert.False(indicator.IsVisible);

            try
            {
                Press(
                    window: window,
                    key: Key.P,
                    physicalKey: PhysicalKey.P,
                    modifiers: pauseChord);
                Assert.True(settings.ClipboardMonitoringEnabled);
                Assert.True(settings.Privacy.IsPaused);
                Assert.Null(settings.Privacy.CaptureGeneration);
                Assert.True(indicator.IsVisible);
                Assert.False(string.IsNullOrWhiteSpace(indicator.Text));

                Press(
                    window: window,
                    key: Key.P,
                    physicalKey: PhysicalKey.P,
                    modifiers: pauseChord);
                Assert.True(settings.ClipboardMonitoringEnabled);
                Assert.False(settings.Privacy.IsPaused);
                Assert.NotEqual(generation, settings.Privacy.CaptureGeneration);
                Assert.False(indicator.IsVisible);
                Assert.Empty(platform.CopiedText);
                Assert.Equal(0, platform.PasteCount);
            }
            finally
            {
                settings.Privacy.Resume();
            }

            return Task.CompletedTask;
        });

    /// <summary>
    /// Starts rename on a virtualized card and checks that Escape restores the original title and search focus
    /// </summary>
    [Fact]
    public Task EscapeCancelsInlineRenameWithoutDismissingThePanel() =>
        WithPanelAsync(SampleCards(CardCount), async (window, model, _, platform, _) =>
        {
            Press(window, Key.End, PhysicalKey.End);
            await SettleLayoutAsync(window);
            var item = model.FilteredItems[^1];
            Assert.Same(item, model.SelectedOrFirst());

            Press(window, Key.F2, PhysicalKey.F2);
            await SettleLayoutAsync(window);
            var editor = Assert.IsType<TextBox>(window.FocusManager?.GetFocusedElement());
            Assert.True(item.IsEditing);
            Assert.Same(item, editor.DataContext);

            window.KeyTextInput("unsaved rename");
            Assert.Equal("unsaved rename", editor.Text);
            Press(window, Key.Escape, PhysicalKey.Escape);

            Assert.False(item.IsEditing);
            Assert.Equal("original title", item.Title);
            Assert.True(window.IsPanelOnScreen);
            Assert.True(SearchBox(window).IsFocused);
            Assert.Empty(platform.CopiedText);
        });

    /// <summary>
    /// Checks that typing in rename does not start a search and that only Enter saves the edited title
    /// </summary>
    [Fact]
    public Task RenamingASearchResultKeepsTheEditorFocusedAndCommitsOnlyOnEnter() =>
        WithPanelAsync(SampleCards(3), async (window, model, _, platform, token) =>
        {
            window.KeyTextInput("synthetic 001");
            await model.AwaitSearchAsync(token);
            await SettleLayoutAsync(window);
            var item = Assert.Single(model.FilteredItems);

            Press(window, Key.F2, PhysicalKey.F2);
            await SettleLayoutAsync(window);
            var editor = Assert.IsType<TextBox>(window.FocusManager?.GetFocusedElement());
            Assert.Same(item, editor.DataContext);
            window.KeyTextInput("cancelled ");
            window.KeyTextInput("title");
            Assert.False(model.IsSearching);
            Assert.True(editor.IsFocused);
            Assert.Equal("cancelled title", editor.Text);
            Assert.Equal("original title", item.Title);

            Press(window, Key.Escape, PhysicalKey.Escape);
            Assert.False(item.IsEditing);
            Assert.Equal("original title", item.Title);
            Assert.True(window.IsPanelOnScreen);
            Assert.True(SearchBox(window).IsFocused);

            Press(window, Key.F2, PhysicalKey.F2);
            await SettleLayoutAsync(window);
            window.KeyTextInput("committed ");
            window.KeyTextInput("title");
            Press(window, Key.Enter, PhysicalKey.Enter);
            await model.AwaitSearchAsync(token);
            await SettleLayoutAsync(window);

            Assert.False(item.IsEditing);
            Assert.Equal("committed title", item.Title);
            Assert.Same(item, Assert.Single(model.FilteredItems));
            Assert.True(SearchBox(window).IsFocused);
            Assert.Empty(platform.CopiedText);
            Assert.Equal(0, platform.PasteCount);
        });

    /// <summary>
    /// Builds synthetic clips with identical titles and distinct timestamps for deterministic navigation
    /// </summary>
    /// <param name="count">Number of cards to seed</param>
    /// <returns>The requested number of cards, ordered from newest to oldest</returns>
    private static ClipItem[] SampleCards(int count)
    {
        var now = DateTime.Now;
        return Enumerable.Range(0, count).Select(index => new ClipItem
        {
            Text = $"synthetic {index:D3}", Title = "original title", CreatedAt = now.AddSeconds(-index)
        }).ToArray();
    }

    /// <summary>
    /// Runs a panel scenario with fixture history, a headless window, and a bounded lifetime
    /// </summary>
    /// <param name="samples">Synthetic items persisted before the model opens</param>
    /// <param name="test">Assertions that run with the panel active</param>
    /// <param name="holdSearchResults">Whether results must be published explicitly by the scenario</param>
    /// <param name="localization">Optional language service controlled by the scenario</param>
    /// <param name="budget">Explicit time limit for the opt-in endurance fixture.</param>
    /// <param name="collectionStore">Optional isolated library for collection workflows.</param>
    /// <param name="fieldIdleTimeout">Short deadline for testing release of hidden field sessions.</param>
    /// <param name="loadComparison">Optional decoder for deterministic delayed image comparisons.</param>
    /// <param name="panelDiagnostics">Optional monitor to observe real panel transitions and deadlines.</param>
    /// <param name="readRegionImage">Optional fixture-controlled file read for the region picker.</param>
    /// <param name="clipActionTimeout">Optional shorter deadline for a noncooperative clipboard write.</param>
    private static async Task WithPanelAsync(ClipItem[] samples,
        Func<MainWindow, MainViewModel, AppSettings, Platform, CancellationToken, Task> test,
        bool holdSearchResults = false,
        LocalizationService? localization = null, TimeSpan? budget = null, IClipListStore? collectionStore = null,
        TimeSpan? fieldIdleTimeout = null, Func<string, string, CancellationToken, Task<ImageComparisonOutput>>? loadComparison = null,
        AppDiagnostics? panelDiagnostics = null, Func<string, CancellationToken, Task<byte[]>>? readRegionImage = null,
        TimeSpan? clipActionTimeout = null)
    {
        localization ??= new LocalizationService();
        var session = HeadlessTestHost.For<PanelApplication>();
        using var timeout = new CancellationTokenSource(budget ?? TimeSpan.FromSeconds(10));
        await DispatchPanelScenarioAsync(session, timeout, async () =>
        {
            var store = new HistoryStore();
            await store.SaveAsync(samples, timeout.Token);

            var settings = new AppSettings
            {
                OpenAtPointer = false, ReducePanelMotion = true, MoveRecentToTop = false,
                HidePopupAfterCopy = false, HidePopupAfterPaste = false, HidePopupOnOutsideClick = false
            };
            var platform = new Platform(holdSearchResults);
            await using var model = new MainViewModel(
                store: store,
                settings: settings,
                queue: new ClipQueueService(),
                linkPreview: platform,
                ocr: platform,
                sound: platform,
                tray: platform,
                dispatcher: platform,
                l10n: localization);
            await model.HistoryLoaded.WaitAsync(timeout.Token);

            var regionOcr = new RegionOcrService(
                ocr: platform,
                clipboard: platform,
                store: store,
                main: model,
                dispatcher: platform,
                l10n: localization,
                feedback: platform);
            var window = new MainWindow(
                viewModel: model,
                settings: settings,
                clipboard: platform,
                hotkeys: platform,
                paste: platform,
                openSettings: () => throw new InvalidOperationException("The panel test does not open settings."),
                regionOcr: regionOcr,
                l10n: localization,
                feedback: platform)
            {
                LoadComparison = loadComparison ?? ImageComparisonLoader.LoadAsync,
                PanelDiagnostics = panelDiagnostics,
                ReadRegionImageAsync = readRegionImage ?? File.ReadAllBytesAsync,
                ClipActionTimeout = clipActionTimeout ?? TimeSpan.FromSeconds(10),
                FieldPasteIdleTimeout = fieldIdleTimeout ?? TimeSpan.FromMinutes(2),
                CollectionStore = collectionStore ?? new ClipListStore(),
                ReadClipboardRevision = () => platform.CopiedText.Count + platform.RevisionOffset
            };
            window.AttachHotkeys(platform);
            try
            {
                window.ShowPanel();
                await SettleLayoutAsync(window);
                Assert.True(window.IsActive);
                Assert.True(SearchBox(window).IsFocused);
                await test(window, model, settings, platform, timeout.Token);
            }
            finally
            {
                window.Close();
            }

            return true;
        });
    }

    /// <summary>Drains fixture-owned writes before restoring the profile, including when a posted UI operation fails.</summary>
    /// <param name="session">Assembly dispatcher configured for the panel application</param>
    /// <param name="timeout">Scenario cancellation source used by outstanding UI waits</param>
    /// <param name="scenario">Operation that owns the window and asynchronously disposes its model</param>
    private static async Task DispatchPanelScenarioAsync(HeadlessTestHost session, CancellationTokenSource timeout,
        Func<Task<bool>> scenario)
    {
        using var history = new TestHistory();
        await session.Dispatch<bool>(async () =>
        {
            // Let the test callback reach its asynchronous finally blocks before propagating a dispatcher fault.
            ExceptionDispatchInfo? failure = null;
            void OnFailure(object? sender, DispatcherUnhandledExceptionEventArgs args)
            {
                args.Handled = true;
                failure ??= ExceptionDispatchInfo.Capture(args.Exception);
                timeout.Cancel();
            }

            var dispatcher = Dispatcher.UIThread;
            dispatcher.UnhandledException += OnFailure;
            try
            {
                return await scenario();
            }
            finally
            {
                dispatcher.UnhandledException -= OnFailure;
                failure?.Throw();
            }
        }, CancellationToken.None);
    }

    /// <summary>
    /// Finds the named search field used for keyboard and focus assertions
    /// </summary>
    /// <param name="window">Panel whose search control is needed</param>
    /// <returns>The panel's named search text box</returns>
    private static TextBox SearchBox(MainWindow window) => window.FindControl<TextBox>("SearchBox")!;

    /// <summary>
    /// Clicks a menu button and checks that its open popup owns the focused control
    /// </summary>
    /// <param name="window">Panel receiving the synthetic pointer input</param>
    /// <param name="buttonName">Name of the button that owns the popup</param>
    /// <returns>The focused control's containing popup after verifying its placement target</returns>
    private static async Task<Popup> OpenPanelMenuAsync(MainWindow window, string buttonName)
    {
        var button = window.FindControl<Button>(buttonName)!;
        var center = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window);
        Assert.NotNull(center);
        window.MouseDown(center.Value, MouseButton.Left);
        window.MouseUp(center.Value, MouseButton.Left);
        await SettleLayoutAsync(window);
        var focused = Assert.IsAssignableFrom<Control>(window.FocusManager?.GetFocusedElement());
        var popup = focused.FindLogicalAncestorOfType<Popup>();
        Assert.NotNull(popup);
        Assert.Same(button, popup.PlacementTarget);
        Assert.True(popup.IsOpen);
        return popup;
    }

    /// <summary>
    /// Sends a complete key press and release through the headless input route
    /// </summary>
    /// <param name="window">Top level receiving both events</param>
    /// <param name="key">Logical key delivered to the control</param>
    /// <param name="physicalKey">Physical key position sent with the event</param>
    /// <param name="modifiers">Modifiers held throughout the keystroke</param>
    private static void Press(TopLevel window, Key key, PhysicalKey physicalKey,
        RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(
            key: key,
            modifiers: modifiers,
            physicalKey: physicalKey,
            keySymbol: null);
        window.KeyRelease(
            key: key,
            modifiers: modifiers,
            physicalKey: physicalKey,
            keySymbol: null);
    }

    /// <summary>
    /// Waits through earlier dispatcher work before updating layout for geometry checks
    /// </summary>
    /// <param name="window">Window to lay out after pending input and focus changes</param>
    private static async Task SettleLayoutAsync(Window window) =>
        await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);

    /// <summary>
    /// Checks that no more than 29 item containers were realized
    /// </summary>
    /// <param name="items">Items control whose realized containers are counted</param>
    private static void AssertVirtualized(ItemsControl items) =>
        Assert.InRange(items.GetRealizedContainers().Count(), 1, 29);

    /// <summary>
    /// Checks that the selected card is realized and fully inside the scroll viewport with one point of layout tolerance
    /// </summary>
    /// <param name="window">Panel containing the scroll viewport</param>
    /// <param name="items">Items control that owns the card container</param>
    /// <param name="index">Index expected to have selected styling</param>
    private static void AssertSelectedCardVisible(MainWindow window, ItemsControl items, int index)
    {
        var container = items.ContainerFromIndex(index);
        Assert.NotNull(container);
        var card = Assert.Single(container.GetVisualDescendants().OfType<Border>(),
            border => border.Classes.Contains("clip-card"));
        Assert.Contains("selected", card.Classes);
        var scroll = window.FindControl<ScrollViewer>("ClipsScroll")!;
        var viewport = scroll.GetVisualDescendants().OfType<ScrollContentPresenter>().First();
        var position = card.TranslatePoint(default, viewport);
        Assert.NotNull(position);
        Assert.True(card.Bounds.Width > 0 && card.Bounds.Height > 0);
        Assert.InRange(position.Value.X, -1, viewport.Bounds.Width - card.Bounds.Width + 1);
        Assert.InRange(position.Value.Y, -1, viewport.Bounds.Height - card.Bounds.Height + 1);
    }

    public sealed class PanelApplication : App
    {
        // Initialize loads the actual styles. The test owns services and the window lifetime.
        /// <summary>
        /// Leaves window and service startup to the fixture after Avalonia initialization
        /// </summary>
        public override void OnFrameworkInitializationCompleted() { }
    }

    private sealed class TestHistory : IDisposable
    {
        private readonly string _primary = AppDataPaths.HistoryFile;
        private readonly string _recovery = Path.Combine(AppDataPaths.BackupsDirectory, "history-last-good.json");
        private readonly byte[]? _originalPrimary;
        private readonly byte[]? _originalRecovery;
        private readonly int _originalPreviewLength = ClipItem.GlobalPreviewLength;

        /// <summary>
        /// Saves any existing test profile history and removes both primary and recovery files before seeding cards
        /// </summary>
        public TestHistory()
        {
            Assert.Equal(Environment.GetEnvironmentVariable("CLIPBOARDPAL_DATA_DIR"), AppDataPaths.Root);
            AppDataPaths.EnsureCreated();
            _originalPrimary = ReadIfPresent(_primary);
            _originalRecovery = ReadIfPresent(_recovery);
            File.Delete(_primary);
            File.Delete(_recovery);
        }

        /// <summary>
        /// Restores the fixture profile files and the process-wide preview length
        /// </summary>
        public void Dispose()
        {
            Restore(_primary, _originalPrimary);
            Restore(_recovery, _originalRecovery);
            ClipItem.GlobalPreviewLength = _originalPreviewLength;
        }

        /// <summary>
        /// Returns the original file bytes when a path exists so fixture setup can restore it later
        /// </summary>
        /// <param name="path">Path in the isolated test profile</param>
        /// <returns>The original bytes if the file exists, otherwise null</returns>
        private static byte[]? ReadIfPresent(string path) => File.Exists(path) ? File.ReadAllBytes(path) : null;

        /// <summary>
        /// Restores a saved test file or removes it if it was absent before the test
        /// </summary>
        /// <param name="path">Fixture profile path to restore</param>
        /// <param name="content">Original bytes, or null if no file existed</param>
        private static void Restore(string path, byte[]? content)
        {
            if (content is null)
            {
                File.Delete(path);
            }
            else
            {
                File.WriteAllBytes(path, content);
            }
        }
    }

    /// <summary>
    /// Models clipboard and input without native services while routing callbacks through the Avalonia dispatcher
    /// </summary>
    /// <param name="holdSearchResults">Whether search publication is held in the channel until the test releases it</param>
    private sealed class Platform(bool holdSearchResults) : IClipboardWatcher, IGlobalHotkeyService,
        IPasteService, ILinkPreviewService, IOcrService, ISoundService, ITrayFeedbackService, IUiDispatcher, IFeedbackOverlay
    {
        private readonly AvaloniaUiDispatcher _dispatcher = new(Dispatcher.UIThread);
        private PasteTarget? _target;
        public bool HasLivePasteTarget => _target is { Disposed: false };
        private readonly TaskCompletionSource _pasteCompleted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Channel<Action> SearchCompletions { get; } = Channel.CreateUnbounded<Action>();
        public List<string> CopiedText { get; } = [];
        public Task PasteCompleted => _pasteCompleted.Task;
        public int PasteCount { get; private set; }
        public int DestinationWindow { get; set; } = 1;
        public int DestinationField { get; set; } = 1;
        public bool CanIdentifyWindow { get; set; } = true;
        public int LiveFieldIdentities { get; private set; }
        public List<int> DispatchedFields { get; } = [];
        public TaskCompletionSource<long>? PendingText { get; set; }
        public PasteResult DispatchResult { get; set; } = PasteResult.Posted;
        public long RevisionOffset { get; set; }
        public bool UnknownRevision { get; set; }
        public TaskCompletionSource<PasteResult>? PendingPaste { get; set; }
        public Func<bool>? PendingPasteIsCurrent { get; private set; }
        public CancellationToken PasteToken { get; private set; }
        public string? FeedbackCaption { get; private set; }
        public int FocusRestorations { get; private set; }
        public bool IsInstalled { get; set; } = true;
        public bool PanelVisible { get; set; }
        public bool AnyModifierDown { get; set; }
        public long InputSequence => 0;

        public event Action<int>? QuickSlotPressed;
        public event Action<bool>? QuickChordChanged;
        public event Action<ClipItem>? ItemCaptured { add { } remove { } }
        public event Action? HotkeyPressed { add { } remove { } }
        public event Action? ScreenshotHotkeyPressed { add { } remove { } }
        public event Action? QuickModeCycle { add { } remove { } }
        public event Action? QuickModeCommit { add { } remove { } }
        public event Action<int, int>? MousePressed;

        /// <summary>Simulates a global press which can arrive before Avalonia tears down its popup.</summary>
        public void ClickOutside() => MousePressed?.Invoke(-5000, -5000);

        /// <summary>
        /// Raises a simulated quick-chord state change
        /// </summary>
        /// <param name="active">Whether the slot chord is held</param>
        public void ChangeQuickChord(bool active) => QuickChordChanged?.Invoke(active);
        /// <summary>
        /// Raises the numbered-slot event without a native keyboard hook
        /// </summary>
        /// <param name="slot">One-based index of the selected card</param>
        public void PressQuickSlot(int slot) => QuickSlotPressed?.Invoke(slot);

        /// <summary>
        /// Records a noncanceled text copy and uses the entry count as its fake clipboard revision
        /// </summary>
        /// <param name="text">Payload that would reach the clipboard</param>
        /// <param name="cancellationToken">Cancellation token checked before recording</param>
        /// <returns>The injected revision, the current write count as a revision, or the unknown revision marker</returns>
        public Task<long> SetTextAsync(string text, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CopiedText.Add(text);
            return PendingText?.Task ?? Task.FromResult(UnknownRevision ? ClipboardRevision.Unknown : (long)CopiedText.Count);
        }

        /// <summary>
        /// Creates a fresh fake paste target for the current panel activation
        /// </summary>
        /// <param name="panelWindow">Panel window handle unused by the fake</param>
        /// <returns>The new fake target for the configured destination window and field</returns>
        public IPasteTarget CaptureForegroundTarget(nint panelWindow = default) =>
            _target = new PasteTarget(this, DestinationWindow, DestinationField);

        /// <summary>
        /// Counts a paste only when the target is live and automatic paste is enabled
        /// </summary>
        /// <param name="target">Target captured when the panel opened</param>
        /// <param name="automaticPasteEnabled">Whether native dispatch would be enabled</param>
        /// <param name="isCurrent">Native request predicate not evaluated by the fake</param>
        /// <param name="cancellationToken">Cancellation token checked before dispatch</param>
        /// <returns>The configured dispatch outcome or injected completion, or rejection when the target or automatic paste is unavailable</returns>
        public Task<PasteResult> PasteToAsync(IPasteTarget? target, bool automaticPasteEnabled,
            Func<bool> isCurrent, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // The native predicate reads the OS clipboard revision. This target only records dispatches.
            if (_target is not { Disposed: false } || !ReferenceEquals(target, _target) || !automaticPasteEnabled)
            {
                return Task.FromResult(PasteResult.Rejected);
            }
            DispatchedFields.Add(_target.Field);
            PasteToken = cancellationToken;
            if (PendingPaste is { } pending)
            {
                PendingPasteIsCurrent = isCurrent;
                _pasteCompleted.TrySetResult();
                return pending.Task;
            }
            if (DispatchResult == PasteResult.Posted)
            {
                PasteCount++;
            }
            _pasteCompleted.TrySetResult();
            return Task.FromResult(DispatchResult);
        }

        /// <summary>
        /// Queues a completion for explicit test release or posts normally to the Avalonia dispatcher
        /// </summary>
        /// <param name="action">Work posted by the view model</param>
        public void Post(Action action)
        {
            if (holdSearchResults)
            {
                SearchCompletions.Writer.TryWrite(action);
            }
            else
            {
                _dispatcher.Post(action);
            }
        }

        /// <summary>
        /// Runs work using the panel's normal Avalonia dispatcher
        /// </summary>
        /// <param name="action">Action to dispatch on the UI thread</param>
        public Task InvokeAsync(Action action) => _dispatcher.InvokeAsync(action);
        /// <summary>
        /// Runs work with the real dispatcher background priority
        /// </summary>
        /// <param name="action">Action to schedule after higher-priority UI work</param>
        public Task InvokeBackgroundAsync(Action action) => _dispatcher.InvokeBackgroundAsync(action);
        /// <summary>
        /// Reports UI access according to the actual headless dispatcher
        /// </summary>
        /// <returns>True when the current thread can access the headless dispatcher</returns>
        public bool CheckAccess() => _dispatcher.CheckAccess();
        /// <summary>
        /// Completes without cleanup because the adapter owns no native resources
        /// </summary>
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        /// <summary>
        /// Fails if a panel interaction unexpectedly starts shortcut capture
        /// </summary>
        /// <param name="onCaptured">Completion callback supplied by an unexpected caller</param>
        public void BeginCapture(Action<HotkeySpec?> onCaptured) => throw new NotSupportedException();
        /// <summary>
        /// Absorbs shortcut capture shutdown without a native hook
        /// </summary>
        public void EndCapture() { }
        /// <summary>
        /// Compares two hotkey specs by value in the input fake
        /// </summary>
        /// <param name="first">First hotkey spec</param>
        /// <param name="second">Second hotkey spec</param>
        /// <returns>True when the two specs compare equal</returns>
        public bool AreEquivalent(HotkeySpec first, HotkeySpec second) => first == second;
        /// <summary>
        /// Does not poll physical keys in simulated panel interactions
        /// </summary>
        public void RecheckChord() { }
        /// <summary>
        /// Ignores clipboard watcher suppression because captured items are supplied by fixtures
        /// </summary>
        /// <param name="duration">Requested suppression interval</param>
        public void SuppressFor(TimeSpan duration) { }
        /// <summary>
        /// Rejects image publication in panel tests that exercise text clipboard actions
        /// </summary>
        /// <param name="pngBytes">PNG payload supplied by an unexpected caller</param>
        /// <param name="cancellationToken">Cancellation token supplied by an unexpected caller</param>
        public Task<long> SetImageAsync(byte[] pngBytes, CancellationToken cancellationToken) => throw new NotSupportedException();
        /// <summary>
        /// Checks that focus restoration uses the current undisposed fake target and counts the attempt
        /// </summary>
        /// <param name="target">Target associated with this panel session</param>
        public void RestoreFocus(IPasteTarget? target)
        {
            Assert.False(Assert.IsType<PasteTarget>(target).Disposed);
            Assert.Same(_target, target);
            FocusRestorations++;
        }
        /// <summary>
        /// Rejects native recognition in headless panel tests that use stored clips
        /// </summary>
        /// <param name="path">Image path supplied by an unexpected request</param>
        /// <param name="token">Cancellation token supplied by an unexpected request</param>
        public Task<OcrResult> RecognizeAsync(string path, CancellationToken token) => throw new NotSupportedException();
        /// <summary>
        /// Rejects OCR probing so the panel fixture never discovers native engines
        /// </summary>
        /// <param name="token">Cancellation token supplied by an unexpected probe</param>
        public Task<IReadOnlyList<OcrEngineStatus>> ProbeAsync(CancellationToken token) => throw new NotSupportedException();
        public Action<string>? PreviewRequested { get; set; }

        /// <summary>
        /// Records the attempted destination for an interested fixture, then rejects all network access
        /// </summary>
        /// <param name="url">URL supplied by an unexpected request</param>
        /// <param name="token">Cancellation token supplied by an unexpected request</param>
        public Task<LinkPreview?> FetchAsync(string url, CancellationToken token)
        {
            PreviewRequested?.Invoke(url);
            throw new NotSupportedException();
        }

        /// <summary>
        /// Ignores audio feedback in the headless session
        /// </summary>
        /// <param name="kind">Requested sound kind</param>
        public void PlayCopySound(CopySoundKind kind) { }
        /// <summary>
        /// Absorbs tray visibility changes without creating an icon
        /// </summary>
        /// <param name="visible">Requested tray icon state</param>
        public void SetVisible(bool visible) { }
        /// <summary>
        /// Absorbs tray animation requests in headless tests
        /// </summary>
        public void AnimateCopy() { }
        /// <summary>
        /// Accepts feedback without opening a native overlay
        /// </summary>
        /// <param name="kind">Requested feedback kind</param>
        /// <param name="anchor">Optional desktop anchor for the requested feedback</param>
        /// <param name="caption">Optional feedback text</param>
        public void Flash(FeedbackKind kind, ScreenPoint? anchor, string? caption) => FeedbackCaption = caption;
        /// <summary>
        /// Rejects pending status because the panel fixture never starts interactive OCR
        /// </summary>
        /// <param name="anchor">Optional progress overlay anchor</param>
        /// <param name="caption">Progress caption supplied by an unexpected caller</param>
        public IDisposable ShowWhileWaiting(ScreenPoint? anchor, string caption) => throw new NotSupportedException();
        /// <summary>
        /// Rejects capture suspension because the headless panel fixture never captures the desktop
        /// </summary>
        public IDisposable SuspendForCapture() => throw new NotSupportedException();

        /// <summary>
        /// Tracks a simulated foreground window independently of a single paste target
        /// </summary>
        /// <param name="owner">Fixture platform that counts live identities</param>
        /// <param name="window">Simulated foreground window identifier</param>
        private sealed class FakeWindowIdentity(Platform owner, int window) : IPasteWindowIdentity
        {
            private bool _disposed;

            /// <summary>Accepts a different field within the original foreground window.</summary>
            /// <param name="target">Current paste target to compare against the original window</param>
            /// <returns>True when the identity and paste target are live and refer to the same simulated window</returns>
            public bool Matches(IPasteTarget? target) =>
                !_disposed && target is PasteTarget { Disposed: false } candidate && candidate.Window == window;

            /// <summary>Tracks the lifetime of the identity independently of the immediate paste target.</summary>
            public void Dispose()
            {
                if (!_disposed)
                {
                    _disposed = true;
                    owner.LiveFieldIdentities--;
                }
            }
        }

        /// <summary>
        /// Captures the simulated window and field used by a panel paste
        /// </summary>
        /// <param name="owner">Fixture platform that creates and tracks window identities</param>
        /// <param name="window">Captured simulated window identifier</param>
        /// <param name="field">Captured simulated field identifier</param>
        private sealed class PasteTarget(Platform owner, int window, int field) : IPasteTarget, IPasteWindowSource
        {
            public int Window { get; } = window;
            public int Field { get; } = field;

            /// <summary>Creates a counted identity only for a live target with a verifiable window.</summary>
            /// <returns>A new counted window identity, or null when the target is disposed or the window cannot be identified</returns>
            public IPasteWindowIdentity? CaptureWindowIdentity()
            {
                if (Disposed || !owner.CanIdentifyWindow)
                {
                    return null;
                }
                owner.LiveFieldIdentities++;
                return new FakeWindowIdentity(owner, Window);
            }

            public bool Disposed { get; private set; }
            /// <summary>
            /// Marks the fake target invalid so subsequent paste attempts are rejected
            /// </summary>
            public void Dispose() => Disposed = true;
        }
    }
}
