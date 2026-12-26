using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using ClipboardPal.Core.Models;

namespace ClipboardPal.Tests;

public sealed partial class PanelInteractionTests
{
    /// <summary>A popup advertising a combination must not turn into a single-card paste while open.</summary>
    [Fact]
    public Task RetiredMarksDismissOptionsBuiltForAnOlderSelection() =>
        WithPanelAsync(SampleCards(2), async (window, model, settings, platform, _) =>
        {
            settings.SkipTrash = false;
            var marked = model.Items[0];
            var survivor = model.Items[1];
            model.SelectItem(marked);
            Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
            Assert.True(marked.IsMarked);
            model.SelectItem(survivor);
            var popup = await OpenPanelMenuAsync(window, "OptionsButton");
            model.DeleteCommand.Execute(marked);
            await SettleLayoutAsync(window);
            Assert.False(popup.IsOpen);
            Assert.Empty(platform.CopiedText);
            Assert.Equal(0, platform.PasteCount);
            Assert.Same(survivor, model.SelectedClip);
            Assert.True(model.TryUndoHistoryMove());
        });

    /// <summary>Pressing Enter after deleting a marked card pastes the survivor and leaves the trash move undoable.</summary>
    [Fact]
    public Task RetiredMarksDoNotInterceptEnterAfterDeletingACard() =>
        WithPanelAsync(SampleCards(2), async (window, model, settings, platform, token) =>
        {
            settings.SkipTrash = false;
            await CaptureLayout.ResizeAsync(window, 360, 420, token);
            var deleted = model.Items[0];
            var survivor = model.Items[1];
            model.SelectItem(deleted);
            Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
            Assert.True(deleted.IsMarked);

            var button = Assert.Single(CardAt(window, 0).GetVisualDescendants().OfType<Button>(),
                control => control.Content is ThemeGlyph { Role: GlyphRole.Delete });
            ClickPanelButton(window, button);
            await SettleCapturedPanelAsync(window, token);
            Assert.Same(deleted, Assert.Single(model.TrashItems));
            Assert.Equal(model.Loc["toast.undo"], model.ToastActionText);

            Assert.True(SearchBox(window).Focus());
            model.SelectItem(survivor);
            Press(window, Key.Enter, PhysicalKey.Enter);
            Assert.Equal(model.Loc["toast.undo"], model.ToastActionText);
            await platform.PasteCompleted.WaitAsync(TimeSpan.FromSeconds(2), token);
            Assert.Equal(survivor.Text, Assert.Single(platform.CopiedText));
            Assert.Equal(1, platform.PasteCount);
            Assert.False(deleted.IsMarked);
            Assert.False(window.GetControl<TextBlock>("MarkedCount").IsVisible);

            ClickPanelButton(window, window.GetControl<Button>("PanelNoticeAction"));
            Assert.Empty(model.TrashItems);
            Assert.Same(deleted, model.Items[0]);
            Assert.False(deleted.IsMarked);
        });

    /// <summary>A bulk history reset removes only retired marks, including marks hidden by the current query.</summary>
    [Fact]
    public Task RetiredMarksArePrunedByBulkClearWithoutLosingPinnedMarks()
    {
        var samples = SampleCards(3);
        samples[0].IsPinned = true;
        return WithPanelAsync(samples, async (window, model, settings, _, token) =>
        {
            settings.SkipTrash = false;
            var pinned = model.Items[0];
            var unpinned = model.Items[1];
            model.SelectItem(unpinned);
            Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
            model.SelectItem(pinned);
            Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
            model.SearchText = pinned.Text!;
            await model.AwaitSearchAsync(token);
            Assert.Same(pinned, Assert.Single(model.FilteredItems));
            Assert.True(unpinned.IsMarked && pinned.IsMarked);

            window.RequestPanelClear(fromTray: false);
            Assert.Same(pinned, Assert.Single(model.Items));
            Assert.Equal(2, model.TrashItems.Count);
            Assert.False(unpinned.IsMarked);
            Assert.True(pinned.IsMarked);
            Assert.Equal("1", window.GetControl<TextBlock>("MarkedCount").Text);

            window.HidePanel();
            Assert.False(pinned.IsMarked);
        });
    }

    /// <summary>Removing staging preserves marks on live history until the user switches tabs.</summary>
    [Fact]
    public Task RetiredMarksDistinguishQueueRemovalFromHistoryDeletion() =>
        WithPanelAsync(SampleCards(2), async (window, model, _, platform, token) =>
        {
            var staged = model.Items[0];
            model.ToggleQueueCommand.Execute(staged);
            model.Space = PanelSpace.Queue;
            await model.AwaitSearchAsync(token);
            Assert.Same(staged, Assert.Single(model.FilteredItems));
            model.SelectItem(staged);
            Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
            Assert.True(staged.IsMarked);

            model.DeleteCommand.Execute(staged);
            Assert.Equal(0, model.QueueCount);
            Assert.Contains(staged, model.Items);
            Assert.True(staged.IsMarked);
            model.Space = PanelSpace.History;
            Assert.False(staged.IsMarked);
            Assert.Empty(platform.CopiedText);
        });
}
