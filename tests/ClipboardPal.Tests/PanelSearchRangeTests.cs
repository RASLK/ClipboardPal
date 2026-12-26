using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using ClipboardPal.Core.Models;

namespace ClipboardPal.Tests;

public sealed partial class PanelInteractionTests
{
    /// <summary>A pending click may retain its clip only while that same panel session can still receive a double-click.</summary>
    [Fact]
    public Task HiddenPanelRetiresTheLastGestureBeforePermanentHistoryRemoval() =>
        WithPanelAsync(SampleCards(1), async (window, model, settings, platform, token) =>
        {
            settings.SkipTrash = true;
            settings.DoubleClickEnabled = true;
            settings.DoubleClickAction = ClipAction.PasteAsPlainText;
            var card = CardAt(window, 0);
            var center = card.TranslatePoint(new Point(14, 36), window)!.Value;
            window.MouseDown(center, MouseButton.Left);
            window.MouseUp(center, MouseButton.Left);
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
            var previous = typeof(MainWindow).GetField("_lastActivated", flags)!;
            var deferred = typeof(MainWindow).GetField("_deferredSingleClick", flags)!;
            Assert.Same(Assert.Single(model.FilteredItems), previous.GetValue(window));
            var pending = Assert.IsAssignableFrom<Task>(deferred.GetValue(window));
            window.HidePanel();
            model.ClearHistoryUnpinned();
            await pending.WaitAsync(token);
            Assert.Empty(model.Items);
            Assert.Empty(model.TrashItems);
            Assert.Empty(model.FilteredItems);
            Assert.Null(previous.GetValue(window));
            Assert.Null(deferred.GetValue(window));
            Assert.Empty(platform.CopiedText);
            Assert.Equal(0, platform.PasteCount);
        });

    /// <summary>Clearing a middle match restores the neighboring cards and their action bindings when scrolled into view.</summary>
    [Fact]
    public Task ClearingMiddleMatchBindsCardsOnBothSidesWhenScrolled() =>
        WithPanelAsync(SampleCards(200), async (window, model, _, _, token) =>
        {
            const int matchIndex = 100;
            var page = model.FilteredItems.ToArray();
            var cards = window.FindControl<ItemsControl>("ClipsList")!;

            window.KeyTextInput("synthetic 100");
            await model.AwaitSearchAsync(token);
            await SettleLayoutAsync(window);
            Assert.Same(page[matchIndex], Assert.Single(model.FilteredItems));
            Assert.Same(page[matchIndex], CardAt(window, 0).Tag);

            SearchBox(window).SelectAll();
            Press(window, Key.Back, PhysicalKey.Backspace);
            await model.AwaitSearchAsync(token);
            await SettleLayoutAsync(window);
            Assert.Empty(model.SearchText);
            Assert.Equal(page, model.FilteredItems);

            foreach (var index in new[] { 0, matchIndex - 1, matchIndex, matchIndex + 1 })
            {
                cards.ScrollIntoView(index);
                await SettleLayoutAsync(window);
                var card = CardAt(window, index);
                Assert.Same(page[index], card.DataContext);
                Assert.Same(page[index], card.Tag);
                Assert.Same(page[index], CardPart<Button>(card, "clip-reveal").Tag);
            }

            Assert.True(SearchBox(window).IsFocused);
            AssertVirtualized(cards);
        });

    /// <summary>A capture that evicts a focused title editor leaves surviving card containers consistent after the title refresh.</summary>
    [Fact]
    public Task CaptureEvictingTheFocusedTitleEditorKeepsSurvivorContainersConsistent()
    {
        const int pageSize = 20;
        const string draft = "renamed before capture";
        return WithPanelAsync(SampleCards(pageSize), async (window, model, settings, _, token) =>
        {
            settings.PopupItemLimit = pageSize;
            settings.MoveRecentToTop = true;
            var cards = window.FindControl<ItemsControl>("ClipsList")!;
            var page = model.FilteredItems.ToArray();
            Assert.Equal(pageSize, page.Length);
            var survivor = page[^2];
            var originalTitle = survivor.Title;
            var evicted = page[^1];

            Press(window, Key.End, PhysicalKey.End);
            await SettleLayoutAsync(window);
            Press(window, Key.F2, PhysicalKey.F2);
            await SettleLayoutAsync(window);
            var editor = Assert.IsType<TextBox>(window.FocusManager?.GetFocusedElement());
            Assert.Same(evicted, editor.DataContext);
            window.KeyTextInput(draft);
            Assert.True(editor.IsFocused);
            Assert.Equal(draft, evicted.DraftTitle);

            var captured = new ClipItem
            {
                Type = ClipItemType.Text, Text = "incoming synthetic capture", Hash = "incoming-synthetic-capture",
                Title = "incoming title"
            };
            model.AddCaptured(captured);
            await model.AwaitSearchAsync(token);
            await SettleLayoutAsync(window);
            AssertUpdatedPage();

            model.RefreshFilter();
            await model.AwaitSearchAsync(token);
            await SettleLayoutAsync(window);
            AssertUpdatedPage();

            /// <summary>Verifies the focused draft stayed with its own clip and that realized presenters agree with both trees.</summary>
            void AssertUpdatedPage()
            {
                Assert.Equal(page.Prepend(captured).Take(pageSize), model.FilteredItems);
                Assert.False(editor.IsAttachedToVisualTree());
                Assert.False(evicted.IsEditing);
                Assert.Null(evicted.DraftTitle);
                Assert.Equal(draft, evicted.Title);
                Assert.Equal(originalTitle, survivor.Title);
                Assert.Equal("incoming title", captured.Title);
                Assert.All(model.FilteredItems, clip =>
                {
                    Assert.False(clip.IsEditing);
                    Assert.Null(clip.DraftTitle);
                });

                var container = Assert.IsAssignableFrom<ContentPresenter>(cards.ContainerFromIndex(pageSize - 1));
                Assert.Same(survivor, container.DataContext);
                Assert.Same(survivor, CardAt(window, pageSize - 1).Tag);

                var realized = cards.GetRealizedContainers().ToHashSet();
                var logical = cards.GetLogicalChildren().OfType<ContentPresenter>().ToArray();
                var visual = cards.ItemsPanelRoot!.GetVisualChildren().OfType<ContentPresenter>()
                    .Where(presenter => presenter.IsVisible).ToArray();
                Assert.Equal(realized.Count, logical.Length);
                Assert.Equal(realized.Count, visual.Length);
                Assert.True(realized.SetEquals(logical));
                Assert.True(realized.SetEquals(visual));
                Assert.Contains(container, realized);
            }
        });
    }
}
