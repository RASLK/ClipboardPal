using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.ViewModels;

namespace ClipboardPal.Tests;

public sealed partial class PanelInteractionTests
{
    /// <summary>Switching the flow repeatedly must not accumulate detached cards under the same logical owner.</summary>
    [Fact]
    public Task PanelModeSwitchesKeepOnlyLiveLogicalContainers() =>
        WithPanelAsync(SampleCards(200), async (window, model, settings, _, token) =>
        {
            var cards = window.FindControl<ItemsControl>("ClipsList")!;
            var panel = Assert.IsType<VirtualizingStackPanel>(cards.ItemsPanelRoot);
            var initial = cards.GetLogicalChildren().OfType<ContentPresenter>().Count();
            Assert.NotEmpty(cards.GetRealizedContainers());
            for (var index = 0; index < 12; index++)
            {
                settings.PanelViewMode = (index % 3) switch
                {
                    0 => PanelViewMode.Rows,
                    1 => PanelViewMode.Preview,
                    _ => PanelViewMode.Cards
                };
                await SettleLayoutAsync(window);
                Assert.Same(panel, cards.ItemsPanelRoot);
                var realized = cards.GetRealizedContainers().ToHashSet();
                var presenters = cards.GetLogicalChildren().OfType<ContentPresenter>().ToArray();
                Assert.True(presenters.Length == realized.Count,
                    $"step {index}: {initial} initial, {realized.Count} realized, {presenters.Length} logical");
                Assert.All(presenters, presenter => Assert.Contains(presenter, realized));
                Assert.Same(model.FilteredItems[0], cards.ContainerFromIndex(0)?.DataContext);
                Assert.True(SearchBox(window).IsFocused);
            }
        });

    /// <summary>A press that started on a removed clip cannot activate a replacement at identical coordinates.</summary>
    [Fact]
    public Task RecycledCardDropsAnUnfinishedGestureAndBindsTheNewAction() =>
        WithPanelAsync(SampleCards(2), async (window, model, _, platform, token) =>
        {
            model.SearchText = "synthetic 000";
            await model.AwaitSearchAsync(token);
            await SettleLayoutAsync(window);
            var oldClip = Assert.Single(model.FilteredItems);
            var card = CardAt(window, 0);
            var point = card.TranslatePoint(new Point(14, 36), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            Assert.Contains("pressed", card.Classes);
            model.SearchText = "synthetic 001";
            await model.AwaitSearchAsync(token);
            await SettleLayoutAsync(window);
            var replacement = Assert.Single(model.FilteredItems);
            Assert.NotSame(oldClip, replacement);
            Assert.Same(card, CardAt(window, 0));
            Assert.Same(replacement, card.Tag);
            window.MouseUp(point, MouseButton.Left);
            await SettleLayoutAsync(window);
            Assert.DoesNotContain("pressed", card.Classes);
            Assert.Empty(platform.CopiedText);
            Assert.Equal(0, platform.PasteCount);

            var pin = CardPart<Button>(card, "pin-toggle");
            var target = ActionCenter(window, pin);
            window.MouseDown(target, MouseButton.Left);
            window.MouseUp(target, MouseButton.Left);
            await model.AwaitSearchAsync(token);
            Assert.True(replacement.IsPinned);
            Assert.False(oldClip.IsPinned);
            Assert.Empty(platform.CopiedText);
        });

    /// <summary>Releases both the decoded thumbnail and its source when a picture leaves the virtualized viewport.</summary>
    [Fact]
    public Task RecyclingImageAsTextReleasesThumbnailAndImagePath() =>
        WithPanelAsync(PanelDocumentationClips(), async (window, model, _, _, token) =>
        {
            model.SearchText = "at dusk";
            await model.AwaitSearchAsync(token);
            await SettleLayoutAsync(window);
            Assert.True(Assert.Single(model.FilteredItems).IsImage);
            var original = CardAt(window, 0);
            var image = Assert.Single(original.GetVisualDescendants().OfType<ClipThumbnail>());
            await WaitForPreviewAsync(() => image.Source is not null, token);
            model.SearchText = "release checklist";
            await model.AwaitSearchAsync(token);
            await SettleLayoutAsync(window);
            var text = Assert.Single(model.FilteredItems);
            Assert.False(text.IsImage);
            Assert.Same(original, CardAt(window, 0));
            Assert.Same(text, image.DataContext);
            Assert.Null(image.ThumbnailPath);
            Assert.Null(image.Source);
            Assert.False(image.IsEffectivelyVisible);
        });

    /// <summary>Beginning a rename sets DraftTitle before the dispatcher transfers keyboard focus.</summary>
    [Fact]
    public Task RecyclingBeforeEditorFocusCannotTransferDraftState() =>
        WithPanelAsync(SampleCards(1), async (window, model, _, _, token) =>
        {
            var cards = window.FindControl<ItemsControl>("ClipsList")!;
            var clip = Assert.Single(model.FilteredItems);
            var original = Assert.Single(RealizedParts(cards));
            clip.BeginEdit();
            clip.DraftTitle = "Transient draft";
            Assert.True(SearchBox(window).IsFocused);
            model.SearchText = "absent";
            await model.AwaitSearchAsync(token);
            await SettleLayoutAsync(window);
            Assert.Empty(cards.GetRealizedContainers());
            clip.CancelEdit();
            model.SearchText = string.Empty;
            await model.AwaitSearchAsync(token);
            await SettleLayoutAsync(window);
            var current = Assert.Single(RealizedParts(cards));
            Assert.Same(original.Container, current.Container);
            Assert.NotSame(original.Root, current.Root);
            Assert.Null(clip.DraftTitle);
        });

    /// <summary>Reuses a real offscreen card for a different clip and checks that no old target survives.</summary>
    [Theory]
    [InlineData(PanelViewMode.Cards)]
    [InlineData(PanelViewMode.Rows)]
    [InlineData(PanelViewMode.Preview)]
    public Task RecycledCardsReleasePriorBindingsAndTargetOnlyTheNewClip(PanelViewMode mode) =>
        WithPanelAsync(SampleCards(100), async (window, model, settings, platform, token) =>
        {
            settings.PanelViewMode = mode;
            var cards = window.FindControl<ItemsControl>("ClipsList")!;
            model.SearchText = "synthetic 00";
            await model.AwaitSearchAsync(token);
            await SettleLayoutAsync(window);
            var before = RealizedParts(cards);
            Assert.NotEmpty(before);
            var original = model.FilteredItems.ToArray();
            Assert.All(before, part => Assert.Contains(part.Button.Tag, original.Cast<object>()));

            model.SearchText = "absent";
            await model.AwaitSearchAsync(token);
            await SettleLayoutAsync(window);
            Assert.Empty(model.FilteredItems);
            foreach (var (container, root, button) in before)
            {
                Assert.Null(container.DataContext);
                Assert.Null(Assert.IsAssignableFrom<ContentPresenter>(container).Child);
                Assert.Null(root.DataContext);
                Assert.Null(button.Tag);
                Assert.False(root.IsAttachedToVisualTree());
                Assert.All(root.GetVisualDescendants().OfType<SearchHitTextBlock>(), field =>
                {
                    Assert.Null(field.HighlightClip);
                    Assert.Null(field.Highlights);
                });
            }

            model.SearchText = "synthetic 099";
            await model.AwaitSearchAsync(token);
            await SettleLayoutAsync(window);
            var clip = Assert.Single(model.FilteredItems);
            Assert.DoesNotContain(clip, original);
            var current = Assert.Single(RealizedParts(cards));
            Assert.Contains(before, previous => ReferenceEquals(previous.Root, current.Root) &&
                ReferenceEquals(previous.Container, current.Container) && ReferenceEquals(previous.Button, current.Button));
            Assert.Same(clip, current.Button.Tag);
            Assert.Same(clip, current.Container.DataContext);
            var summary = Assert.Single(current.Root.GetVisualDescendants().OfType<SearchHitTextBlock>(),
                field => field.IsEffectivelyVisible && field.Field == SearchHighlightField.Card);
            Assert.Same(clip, summary.HighlightClip);
            Assert.Equal(clip.Text, summary.Text);
            Assert.Same(model.Highlights, summary.Highlights);
            Assert.NotEmpty(HighlightPixels(summary));
            Assert.Empty(platform.CopiedText);
        });

    /// <summary>A card whose rename editor has handled input cannot transfer its undo history on reuse.</summary>
    [Fact]
    public Task RecycledCardsDiscardEditorsAfterKeyboardInput() =>
        WithPanelAsync(SampleCards(2), async (window, model, _, platform, token) =>
        {
            var cards = window.FindControl<ItemsControl>("ClipsList")!;
            var edited = new List<TextBox>();
            for (var index = 0; index < 2; index++)
            {
                model.SelectIndex(index);
                Press(window, Key.F2, PhysicalKey.F2);
                await SettleLayoutAsync(window);
                var editor = Assert.IsType<TextBox>(window.FocusManager?.GetFocusedElement());
                Assert.Same(model.FilteredItems[index], editor.DataContext);
                edited.Add(editor);
                window.KeyTextInput($"draft {index}");
                Press(window, Key.Escape, PhysicalKey.Escape);
                Assert.True(SearchBox(window).IsFocused);
            }
            model.SearchText = "absent";
            await model.AwaitSearchAsync(token);
            await SettleLayoutAsync(window);
            Assert.Empty(cards.GetRealizedContainers());
            model.SearchText = string.Empty;
            await model.AwaitSearchAsync(token);
            await SettleLayoutAsync(window);
            Assert.Equal(2, cards.GetRealizedContainers().Count());
            foreach (var part in RealizedParts(cards))
            {
                var editor = Assert.Single(part.Root.GetVisualDescendants().OfType<TextBox>());
                Assert.DoesNotContain(editor, edited);
                Assert.False(editor.IsVisible);
                Assert.Equal("original title", Assert.IsType<ClipItem>(editor.DataContext).Title);
            }
            Assert.Empty(platform.CopiedText);
        });
}
