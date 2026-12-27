using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using SkiaSharp;

namespace ClipboardPal.Tests;

public sealed partial class PanelInteractionTests
{
    /// <summary>Routes caret keys as soon as the user types, even before search results publish.</summary>
    [Fact]
    public Task TypedPanelQueryKeepsCaretNavigationWithoutExplicitEditing() =>
        WithPanelAsync(SampleCards(3), async (window, model, _, platform, token) =>
        {
            const string query = "synthetic 0";
            var search = SearchBox(window);
            window.KeyTextInput(query);
            Assert.True(model.IsSearching);

            Press(window, Key.Left, PhysicalKey.ArrowLeft);
            Assert.Equal(query.Length - 1, search.CaretIndex);
            (await platform.SearchCompletions.Reader.ReadAsync(token))();
            await model.AwaitSearchAsync(token);
            Assert.Equal(3, model.FilteredItems.Count);
            model.SelectIndex(1);

            Press(window, Key.Home, PhysicalKey.Home);
            Assert.Equal(0, search.CaretIndex);
            Press(window, Key.Right, PhysicalKey.ArrowRight);
            Assert.Equal(1, search.CaretIndex);
            Press(window, Key.End, PhysicalKey.End);
            Assert.Equal(query.Length, search.CaretIndex);
            Press(window, Key.Left, PhysicalKey.ArrowLeft);
            Assert.Equal(query.Length - 1, search.CaretIndex);
            Assert.Equal(1, model.SelectedIndex());

            Press(window, Key.Down, PhysicalKey.ArrowDown);
            Assert.Equal(2, model.SelectedIndex());
            Press(window, Key.Up, PhysicalKey.ArrowUp);
            Assert.Equal(1, model.SelectedIndex());
            Assert.Equal(query.Length - 1, search.CaretIndex);
            window.KeyTextInput("0");
            Assert.Equal("synthetic 00", search.Text);
            Assert.Equal(query.Length, search.CaretIndex);
            (await platform.SearchCompletions.Reader.ReadAsync(token))();
            await model.AwaitSearchAsync(token);

            search.SelectAll();
            Press(window, Key.Back, PhysicalKey.Backspace);
            Assert.Empty(search.Text ?? string.Empty);
            while (model.IsSearching)
            {
                (await platform.SearchCompletions.Reader.ReadAsync(token))();
            }
            Press(window, Key.End, PhysicalKey.End);
            Assert.Equal(2, model.SelectedIndex());
            Press(window, Key.Home, PhysicalKey.Home);
            Assert.Equal(0, model.SelectedIndex());
            Assert.Empty(platform.CopiedText);
        }, holdSearchResults: true);

    /// <summary>Checks that explicit search editing preserves caret keys while arrows still select results.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ExplicitSearchKeepsCaretNavigation(bool usePointer) =>
        WithPanelAsync(SampleCards(3), async (window, model, _, platform, token) =>
        {
            var search = SearchBox(window);
            model.SelectIndex(1);
            if (usePointer)
            {
                var point = search.TranslatePoint(new Point(search.Bounds.Width / 2, search.Bounds.Height / 2), window);
                Assert.NotNull(point);
                window.MouseDown(point.Value, MouseButton.Left);
                window.MouseUp(point.Value, MouseButton.Left);
            }
            else
            {
                Press(window, Key.F, PhysicalKey.F, RawInputModifiers.Control);
            }
            Press(window, Key.End, PhysicalKey.End);
            Assert.Equal(1, model.SelectedIndex());

            window.KeyTextInput("synthetic 00");
            await model.AwaitSearchAsync(token);
            await SettleLayoutAsync(window);
            model.SelectIndex(1);
            var queryLength = search.Text!.Length;
            if (!usePointer)
            {
                Press(window, Key.F, PhysicalKey.F, RawInputModifiers.Control);
                Assert.Equal(queryLength, Math.Abs(search.SelectionEnd - search.SelectionStart));
            }

            Press(window, Key.Home, PhysicalKey.Home);
            Assert.Equal(0, search.CaretIndex);
            Press(window, Key.Right, PhysicalKey.ArrowRight);
            Assert.Equal(1, search.CaretIndex);
            Press(window, Key.Left, PhysicalKey.ArrowLeft);
            Assert.Equal(0, search.CaretIndex);
            Press(window, Key.End, PhysicalKey.End);
            Assert.Equal(queryLength, search.CaretIndex);
            Assert.Equal(1, model.SelectedIndex());

            Press(window, Key.Down, PhysicalKey.ArrowDown);
            Assert.Equal(2, model.SelectedIndex());
            Assert.Equal(queryLength, search.CaretIndex);
            Assert.Empty(platform.CopiedText);

            window.HidePanel();
            window.ShowPanel();
            await SettleLayoutAsync(window);
            Press(window, Key.End, PhysicalKey.End);
            Assert.Equal(2, model.SelectedIndex());
        });

    /// <summary>Keeps the selected card on reopen even when clearing search expands the result list.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ReopeningClearsSearchAndPreservesTheSelectedCard(bool retainPinnedFilter)
    {
        var items = new[] { "unrelated first", "common first", "unrelated third", "common second" }
            .Select((title, index) => new ClipItem
            {
                Text = title, CreatedAt = DateTime.Now.AddMinutes(-index), IsPinned = true
            }).ToArray();
        return WithPanelAsync(items, async (window, model, settings, _, token) =>
        {
            settings.RememberCardPosition = true;
            settings.SelectLastOnOpen = true;
            model.SearchPinnedOnly = retainPinnedFilter;
            await model.AwaitSearchAsync(token);
            model.SelectIndex(0);

            window.KeyTextInput("common");
            await model.AwaitSearchAsync(token);
            Assert.Equal(2, model.FilteredItems.Count);
            Press(window, Key.Down, PhysicalKey.ArrowDown);
            var selected = model.FilteredItems[1];
            Assert.True(selected.IsSelected);
            Assert.Equal("common second", selected.Text);

            window.HidePanel();
            window.ShowPanel();
            await model.AwaitSearchAsync(token);
            await SettleLayoutAsync(window);

            Assert.Empty(model.SearchText);
            Assert.Equal(retainPinnedFilter, model.SearchPinnedOnly);
            Assert.Equal(4, model.FilteredItems.Count);
            Assert.Same(selected, Assert.Single(model.FilteredItems, item => item.IsSelected));
            AssertSelectedCardVisible(window, window.FindControl<ItemsControl>("ClipsList")!, model.SelectedIndex());
        });
    }

    /// <summary>Keeps the search field and visible command menu usable in a narrow horizontal panel.</summary>
    [Theory]
    [InlineData(PanelDock.Top)]
    [InlineData(PanelDock.Bottom)]
    public Task NarrowHorizontalPanelKeepsSearchAndCommandsWithinTheWindow(PanelDock dock) =>
        WithPanelAsync(SampleCards(3), async (window, model, settings, _, token) =>
        {
            settings.PanelDock = dock;
            window.HidePanel();
            window.ShowPanel();
            window.Width = 480;
            window.Height = 200;
            await SettleLayoutAsync(window);

            Assert.Equal(480, window.Bounds.Width);
            var search = SearchBox(window);
            var options = window.FindControl<Button>("OptionsButton")!;
            Assert.True(search.Bounds.Width >= 120);
            var searchPosition = search.TranslatePoint(default, window);
            var optionsPosition = options.TranslatePoint(default, window);
            Assert.NotNull(searchPosition);
            Assert.NotNull(optionsPosition);
            Assert.InRange(optionsPosition.Value.X + options.Bounds.Width, 0, window.Bounds.Width);
            Assert.True(searchPosition.Value.Y + search.Bounds.Height < optionsPosition.Value.Y);

            window.KeyTextInput("synthetic 001");
            await model.AwaitSearchAsync(token);
            Assert.Equal("synthetic 001", Assert.Single(model.FilteredItems).Text);
            var popup = await OpenPanelMenuAsync(window, "OptionsButton");
            Assert.True(popup.IsOpen);
        });

    /// <summary>Copies using either primary modifier, with no paste or queue consumption.</summary>
    [Theory]
    [InlineData(RawInputModifiers.Control)]
    [InlineData(RawInputModifiers.Meta)]
    public Task CopyChordCopiesTheQueuedClipWithoutPasting(RawInputModifiers modifier) =>
        WithPanelAsync(SampleCards(2), async (window, model, settings, platform, token) =>
        {
            settings.QueueRemoveAfterPaste = true;
            var item = model.Items[1];
            model.SelectItem(item);
            Press(window, Key.J, PhysicalKey.J, modifier);
            Assert.True(item.IsQueued);
            Press(window, Key.P, PhysicalKey.P, modifier);
            Assert.True(item.IsPinned);
            model.Space = PanelSpace.Queue;
            await model.AwaitSearchAsync(token);
            Assert.Same(item, Assert.Single(model.FilteredItems));

            Press(window, Key.Enter, PhysicalKey.Enter, modifier);
            await SettleLayoutAsync(window);
            Assert.Equal(item.Text, Assert.Single(platform.CopiedText));
            Assert.Equal(0, platform.PasteCount);
            Assert.True(item.IsQueued);
        });

    /// <summary>Ignores a repeating Enter after the original copy modifier has been released.</summary>
    [Fact]
    public Task RepeatingEnterAfterCopyDoesNotBecomePaste() =>
        WithPanelAsync(SampleCards(3), async (window, _, _, platform, _) =>
        {
            window.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null);
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await SettleLayoutAsync(window);

            Assert.Equal("synthetic 000", Assert.Single(platform.CopiedText));
            Assert.Equal(0, platform.PasteCount);
            Press(window, Key.Enter, PhysicalKey.Enter);
            Assert.Equal(2, platform.CopiedText.Count);
            Assert.Equal(1, platform.PasteCount);
        });

    /// <summary>Counts each Enter key independently and suppresses repeat until that same key is released.</summary>
    [Fact]
    public Task RegularAndKeypadEnterHaveIndependentPressesAndReleases() =>
        WithPanelAsync(SampleCards(3), async (window, _, _, platform, _) =>
        {
            window.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null);
            window.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.NumPadEnter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.NumPadEnter, null);
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await SettleLayoutAsync(window);

            Assert.Equal(new[] { "synthetic 000", "synthetic 000" }, platform.CopiedText);
            Assert.Equal(0, platform.PasteCount);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Press(window, Key.Enter, PhysicalKey.NumPadEnter);
            Assert.Equal(1, platform.PasteCount);
        });

    /// <summary>Leaves the panel, queue and clipboard untouched when paste modifiers fail to release in time.</summary>
    [HookModifierPasteFact]
    public Task HeldModifiersAbortTextPasteBeforePublicationOnWindowsAndLinux() =>
        WithPanelAsync(SampleCards(2), async (window, model, settings, platform, token) =>
        {
            settings.HidePopupAfterPaste = true;
            var item = model.Items[1];
            var originalTime = item.CreatedAt;
            model.ToggleQueueCommand.Execute(item);
            model.Space = PanelSpace.Queue;
            await model.AwaitSearchAsync(token);
            platform.AnyModifierDown = true;
            Press(window, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Shift);
            Assert.Empty(platform.CopiedText);

            for (var attempt = 0; attempt < 75 && !model.HasToast; attempt++)
                await Task.Delay(20, token);
            Assert.Equal(model.Loc["panel.command.releaseModifiers"], model.ToastMessage);
            Assert.True(window.IsPanelOnScreen);
            Assert.Empty(platform.CopiedText);
            Assert.Equal(0, platform.PasteCount);
            Assert.True(item.IsQueued);
            Assert.Equal(originalTime, item.CreatedAt);

            platform.AnyModifierDown = false;
            Press(window, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Shift);
            await platform.PasteCompleted.WaitAsync(token);
            Assert.Equal(item.Text, Assert.Single(platform.CopiedText));
        });

    private sealed class HookModifierPasteFactAttribute : FactAttribute
    {
        /// <summary>Skips the hook-based modifier fixture where native HID flags govern paste.</summary>
        public HookModifierPasteFactAttribute()
        {
            if (OperatingSystem.IsMacOS())
                Skip = "The macOS paste service uses native HID flags.";
        }
    }

    /// <summary>Uses the chosen text payload once, leaves the clip untouched, and consumes the queue entry only after paste.</summary>
    [Theory]
    [InlineData(false, "Example & words")]
    [InlineData(true, "Code <123>")]
    public async Task ShiftEnterPastesOnlyTextAndConsumesQueueAfterPosting(bool image, string expected)
    {
        var clip = image
            ? PanelCommandImage(expected)
            : new ClipItem { Text = "<p>Example &amp; words</p>" };
        clip.IsQueued = true;
        try
        {
            await WithPanelAsync([clip], async (window, model, settings, platform, token) =>
            {
                settings.QueueRemoveAfterPaste = true;
                model.Space = PanelSpace.Queue;
                await model.AwaitSearchAsync(token);
                var item = Assert.Single(model.FilteredItems);

                Press(window, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Shift);
                await platform.PasteCompleted.WaitAsync(token);
                await SettleLayoutAsync(window);
                Assert.Equal(expected, Assert.Single(platform.CopiedText));
                Assert.Equal(1, platform.PasteCount);
                Assert.False(item.IsQueued);
                Assert.Equal(clip.Text, item.Text);
                Assert.Equal(clip.OcrText, item.OcrText);
            });
        }
        finally
        {
            HistoryStore.DeleteImage(clip);
        }
    }

    /// <summary>Reports absent OCR and rejects Enter auto-repeat even if Shift is released first.</summary>
    [Fact]
    public async Task MissingOcrConsumesTheGestureAndDoesNotRunOrdinaryPasteOnRepeat()
    {
        var image = PanelCommandImage(string.Empty);
        try
        {
            await WithPanelAsync([image], async (window, model, _, platform, _) =>
            {
                Assert.True(Assert.Single(model.FilteredItems).IsImage);
                window.KeyPress(Key.Enter, RawInputModifiers.Shift, PhysicalKey.Enter, null);
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                await SettleLayoutAsync(window);

                Assert.Equal(model.Loc["panel.command.noOcr"], model.ToastMessage);
                Assert.Empty(platform.CopiedText);
                Assert.Equal(0, platform.PasteCount);
            });
        }
        finally
        {
            HistoryStore.DeleteImage(image);
        }
    }

    /// <summary>Creates a visible image clip in the isolated test profile with controlled OCR text.</summary>
    private static ClipItem PanelCommandImage(string recognized)
    {
        Assert.Equal(Environment.GetEnvironmentVariable("CLIPBOARDPAL_DATA_DIR"), AppDataPaths.Root);
        var path = new HistoryStore().NewImagePath();
        using var bitmap = new SKBitmap(2, 2);
        bitmap.Erase(SKColors.White);
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path, png.ToArray());
        return new ClipItem { Type = ClipItemType.Image, ImagePath = path, OcrText = recognized };
    }

    /// <summary>Lets Avalonia's active IME preedit own Enter and navigation, even before search text changes.</summary>
    [Fact]
    public Task ActiveCompositionLeavesTheSelectedCardAndClipboardAlone() =>
        WithPanelAsync(SampleCards(3), async (window, model, _, platform, _) =>
        {
            model.SelectIndex(1);
            var editor = SearchBox(window).GetVisualDescendants().OfType<TextPresenter>().Single();
            editor.PreeditText = "かな";
            Press(window, Key.Up, PhysicalKey.ArrowUp);
            Press(window, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Shift);
            Press(window, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Control);
            Press(window, Key.Enter, PhysicalKey.Enter);
            await SettleLayoutAsync(window);
            Assert.Equal(1, model.SelectedIndex());
            Assert.Empty(platform.CopiedText);
            Assert.Equal(0, platform.PasteCount);

            editor.PreeditText = null;
            Press(window, Key.Enter, PhysicalKey.Enter);
            Assert.Equal("synthetic 001", Assert.Single(platform.CopiedText));
            Assert.Equal(1, platform.PasteCount);
        });

    /// <summary>Protects trash from modified Enter while retaining its normal explicit restore action.</summary>
    [Fact]
    public Task TrashAcceptsOnlyTheOrdinaryRestoreGesture() =>
        WithPanelAsync([new ClipItem { Text = "trashed fixture", IsInTrash = true, TrashedAt = DateTime.Now }],
            async (window, model, _, platform, token) =>
            {
                model.Space = PanelSpace.Trash;
                await model.AwaitSearchAsync(token);
                var trashed = Assert.Single(model.FilteredItems);
                Press(window, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Shift);
                Press(window, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Control);
                Press(window, Key.J, PhysicalKey.J, RawInputModifiers.Control);
                Press(window, Key.P, PhysicalKey.P, RawInputModifiers.Control);
                Assert.True(trashed.IsInTrash);
                Assert.False(trashed.IsQueued);
                Assert.False(trashed.IsPinned);

                Press(window, Key.Enter, PhysicalKey.Enter);
                Assert.False(trashed.IsInTrash);
                Assert.Empty(platform.CopiedText);
                Assert.Equal(0, platform.PasteCount);
            });

    /// <summary>Discards both a pending ordinary paste and modified Enter while results are still unpublished.</summary>
    [Fact]
    public Task ModifiedEnterCannotApplyToStaleSearchResults() =>
        WithPanelAsync(SampleCards(3), async (window, model, _, platform, token) =>
        {
            window.KeyTextInput("synthetic 002");
            var publish = await platform.SearchCompletions.Reader.ReadAsync(token);
            Assert.True(model.IsSearching);
            Press(window, Key.Enter, PhysicalKey.Enter);
            Press(window, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Shift);
            publish();
            await SettleLayoutAsync(window);
            Assert.Empty(platform.CopiedText);
            Assert.Equal(0, platform.PasteCount);

            Press(window, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Control);
            Assert.Equal("synthetic 002", Assert.Single(platform.CopiedText));
            Assert.Equal(0, platform.PasteCount);
        }, holdSearchResults: true);

    /// <summary>Prevents modified Enter from bypassing the open menu even if focus is back in search.</summary>
    [Fact]
    public Task OpenMenuOwnsModifiedEnter() =>
        WithPanelAsync(SampleCards(3), async (window, _, _, platform, _) =>
        {
            var popup = await OpenPanelMenuAsync(window, "OptionsButton");
            Assert.True(SearchBox(window).Focus());
            Press(window, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Shift);
            Press(window, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Control);
            Assert.True(popup.IsOpen);
            Assert.Empty(platform.CopiedText);
            Assert.Equal(0, platform.PasteCount);
        });

    /// <summary>Invokes the visible copy command through the menu and checks that no paste is posted.</summary>
    [Fact]
    public Task OptionsMenuRunsTheSharedCopyCommand() =>
        WithPanelAsync(SampleCards(3), async (window, model, _, platform, _) =>
        {
            var popup = await OpenPanelMenuAsync(window, "OptionsButton");
            var menu = Assert.IsAssignableFrom<Control>(popup.Child);
            var copy = Assert.Single(menu.GetVisualDescendants().OfType<MenuItem>(), item =>
                item.Header is string header && header.StartsWith(model.Loc["panel.command.copy"], StringComparison.Ordinal));
            Assert.True(copy.Focus());
            Press(Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(copy)), Key.Enter, PhysicalKey.Enter);
            await SettleLayoutAsync(window);
            Assert.False(popup.IsOpen);
            Assert.Equal("synthetic 000", Assert.Single(platform.CopiedText));
            Assert.Equal(0, platform.PasteCount);
        });

    /// <summary>Activates the same copy command from the filtered palette without rewriting the history query.</summary>
    [Fact]
    public Task PaletteFiltersCommandsAndOwnsEnterUntilItCloses() =>
        WithPanelAsync(SampleCards(3), async (window, model, _, platform, token) =>
        {
            window.KeyTextInput("synthetic 001");
            await model.AwaitSearchAsync(token);
            Press(window, Key.K, PhysicalKey.K, RawInputModifiers.Control);
            await SettleLayoutAsync(window);
            var query = window.FindControl<TextBox>("PaletteQuery")!;
            var results = window.FindControl<ListBox>("PaletteResults")!;
            Assert.True(query.IsFocused);

            window.KeyTextInput("unavailable fixture command");
            Assert.Empty(results.Items);
            Press(window, Key.Enter, PhysicalKey.Enter);
            Assert.True(query.IsFocused);
            Assert.Empty(platform.CopiedText);

            query.SelectAll();
            window.KeyTextInput(model.Loc["panel.command.copy"]);
            Assert.Single(results.Items);
            Press(window, Key.Enter, PhysicalKey.Enter);
            await SettleLayoutAsync(window);
            Assert.True(SearchBox(window).IsFocused);
            Assert.Equal("synthetic 001", model.SearchText);
            Assert.Equal("synthetic 001", Assert.Single(platform.CopiedText));
            Assert.Equal(0, platform.PasteCount);
        });
}
