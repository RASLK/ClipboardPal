using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Layout;
using Avalonia.Styling;
using Avalonia.VisualTree;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;

namespace ClipboardPal.Tests;

public sealed partial class PanelInteractionTests
{
    /// <summary>Keeps older settings readable and persists the new enum through the real profile serializer.</summary>
    [Fact]
    public void PanelModeSettingsRoundTripAndReset()
    {
        var old = JsonSerializer.Deserialize("""{"PanelDock":"top","RestoredTrashReviewUntilUtc":"2026-09-10T09:00:00Z"}""",
            AppJson.SettingsType)!;
        Assert.Equal(PanelDock.Top, old.PanelDock);
        Assert.Equal(PanelViewMode.Cards, old.PanelViewMode);
        Assert.NotNull(old.RestoredTrashReviewUntilUtc);
        Assert.True(old.HighlightSearchMatches);
        old.HighlightSearchMatches = false;

        foreach (var mode in Enum.GetValues<PanelViewMode>())
        {
            old.PanelViewMode = mode;
            var stored = JsonSerializer.Serialize(old, AppJson.SettingsType);
            var loaded = JsonSerializer.Deserialize(stored, AppJson.SettingsType)!;
            Assert.Equal(mode, loaded.PanelViewMode);
            Assert.False(loaded.HighlightSearchMatches);
            Assert.Equal(old.RestoredTrashReviewUntilUtc, loaded.RestoredTrashReviewUntilUtc);
        }

        old.ResetToDefaults();
        Assert.Equal(PanelViewMode.Cards, old.PanelViewMode);
        Assert.True(old.HighlightSearchMatches);
    }

    /// <summary>Changes modes while inspecting a distant clip and checks that every view remains virtualized.</summary>
    [Theory]
    [InlineData(PanelDock.Top, 360, 200, true)]
    [InlineData(PanelDock.Bottom, 480, 200, true)]
    [InlineData(PanelDock.Bottom, 1280, 296, true)]
    [InlineData(PanelDock.Left, 360, 600, false)]
    [InlineData(PanelDock.Right, 480, 600, false)]
    public Task PanelModeSwitchRetainsSelectionAndScroll(PanelDock dock, int width, int height, bool beside) =>
        WithPanelAsync(SampleCards(200), async (window, model, settings, platform, _) =>
        {
            window.HidePanel();
            settings.PanelDock = dock;
            window.ShowPanel();
            window.Width = width;
            window.Height = height;
            await SettleLayoutAsync(window);
            var side = dock is PanelDock.Left or PanelDock.Right;
            var items = window.FindControl<ItemsControl>("ClipsList")!;
            var scroll = window.FindControl<ScrollViewer>("ClipsScroll")!;
            var preview = window.FindControl<Border>("PreviewPane")!;
            const int index = 80;
            model.SelectIndex(index);
            items.ScrollIntoView(index);
            await SettleLayoutAsync(window);
            var selected = model.FilteredItems[index];

            foreach (var mode in new[] { PanelViewMode.Rows, PanelViewMode.Preview, PanelViewMode.Cards })
            {
                settings.PanelViewMode = mode;
                await SettleLayoutAsync(window);
                var vertical = side || mode != PanelViewMode.Cards;
                Assert.Equal(vertical ? Orientation.Vertical : Orientation.Horizontal,
                    Assert.IsType<VirtualizingStackPanel>(items.ItemsPanelRoot).Orientation);
                Assert.True((vertical ? scroll.Offset.Y : scroll.Offset.X) > 0);
                Assert.Same(selected, model.SelectedClip);
                Assert.NotNull(items.ContainerFromIndex(index));
                AssertVirtualized(items);
                Assert.Equal(mode == PanelViewMode.Preview, preview.IsVisible);
                if (preview.IsVisible)
                {
                    Assert.Equal(beside ? 1 : 0, Grid.GetColumn(preview));
                    Assert.Equal(beside ? 0 : 1, Grid.GetRow(preview));
                    Assert.True(preview.Bounds.Width > 100);
                    Assert.True(preview.Bounds.Height > 40);
                    Assert.Equal(selected.Text, window.FindControl<TextBlock>("PreviewText")!.Text);
                    var textScroll = window.FindControl<ScrollViewer>("PreviewTextScroll")!;
                    Assert.True(textScroll.Viewport.Height >= 25, $"Preview viewport is {textScroll.Viewport.Height} DIP high.");
                }
            }

            Assert.Empty(platform.CopiedText);
            Assert.Equal(0, platform.PasteCount);
        });

    /// <summary>Keeps the full first line of link and OCR excerpts inside the compact row.</summary>
    [Fact]
    public Task PanelModeRowsShowUnclippedLinkAndOcrExcerpts() =>
        WithPanelAsync(PanelDocumentationClips(), async (window, _, settings, _, _) =>
        {
            settings.PanelViewMode = PanelViewMode.Rows;
            window.Width = 1280;
            await SettleLayoutAsync(window);
            foreach (var (index, cssClass, expected) in new[]
            {
                (1, "side-ocr", "Pine Ridge"),
                (2, "clip-preview", "https://parks.example/trails/pine-ridge")
            })
            {
                var summary = CardPart<Panel>(CardAt(window, index), "clip-row-summary");
                var excerpt = Assert.Single(summary.GetVisualDescendants().OfType<TextBlock>(),
                    block => block.IsEffectivelyVisible && block.Classes.Contains(cssClass));
                Assert.Equal(expected, excerpt.Text);
                var position = excerpt.TranslatePoint(default, summary)!.Value;
                Assert.True(excerpt.Bounds.Height >= excerpt.LineHeight);
                Assert.InRange(position.Y + excerpt.Bounds.Height, excerpt.LineHeight, summary.Bounds.Height + 1);
            }
        });

    /// <summary>Uses the pointer to preview a row, then checks that its existing rename, queue and slot actions still work.</summary>
    [Fact]
    public Task PanelModePreviewSelectionKeepsRowCommands() =>
        WithPanelAsync(SampleCards(6), async (window, model, settings, platform, token) =>
        {
            settings.PanelViewMode = PanelViewMode.Preview;
            settings.QuickSlotAction = ClipAction.Copy;
            await SettleLayoutAsync(window);

            var card = CardAt(window, 1);
            var reveal = CardPart<Button>(card, "clip-reveal");
            var point = ActionCenter(window, reveal);
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Assert.Equal(1, model.SelectedIndex());
            Assert.Equal("synthetic 001", window.FindControl<TextBlock>("PreviewText")!.Text);
            Assert.Empty(platform.CopiedText);

            Press(window, Key.F2, PhysicalKey.F2);
            await SettleLayoutAsync(window);
            var editor = Assert.IsType<TextBox>(window.FocusManager?.GetFocusedElement());
            Assert.Same(model.SelectedClip, editor.DataContext);
            window.KeyTextInput("Updated fixture title");
            Press(window, Key.Enter, PhysicalKey.Enter);
            await SettleLayoutAsync(window);
            Assert.Equal("Updated fixture title", window.FindControl<TextBlock>("PreviewTitle")!.Text);
            Press(window, Key.J, PhysicalKey.J, RawInputModifiers.Control);
            await SettleLayoutAsync(window);
            Assert.True(model.FilteredItems[1].IsQueued);

            platform.ChangeQuickChord(true);
            await SettleLayoutAsync(window);
            var container = window.FindControl<ItemsControl>("ClipsList")!.ContainerFromIndex(1)!;
            Assert.Contains("on", CardPart<Border>(container, "slot-badge").Classes);
            var slot = model.FilteredItems[1].SlotNumber;
            platform.PressQuickSlot(slot);
            await WaitForPreviewAsync(() => platform.CopiedText.Count == 1, token);
            Assert.Equal("synthetic 001", Assert.Single(platform.CopiedText));
            Assert.Equal(0, platform.PasteCount);
        });

    /// <summary>Allows typing immediately after a view shortcut removes the previously focused row control.</summary>
    [Theory]
    [InlineData(PanelViewMode.Cards, PanelViewMode.Rows, "pin-toggle", RawInputModifiers.Control)]
    [InlineData(PanelViewMode.Preview, PanelViewMode.Cards, "clip-reveal", RawInputModifiers.Meta)]
    public Task PanelModeShortcutRestoresSearchFocusFromCardButton(
        PanelViewMode initial, PanelViewMode next, string buttonClass, RawInputModifiers modifier) =>
        WithPanelAsync(SampleCards(3), async (window, model, settings, platform, token) =>
        {
            settings.PanelViewMode = initial;
            await SettleLayoutAsync(window);
            var button = CardPart<Button>(CardAt(window, 0), buttonClass);
            Assert.True(button.Focus(NavigationMethod.Tab));
            Assert.True(button.IsFocused);

            Press(window, Key.L, PhysicalKey.L, modifier);
            Assert.Equal(next, settings.PanelViewMode);
            Assert.True(SearchBox(window).IsFocused);

            window.KeyTextInput("synthetic 002");
            await model.AwaitSearchAsync(token);
            await SettleLayoutAsync(window);
            Assert.True(SearchBox(window).IsFocused);
            Assert.Equal("synthetic 002", SearchBox(window).Text);
            Assert.Equal("synthetic 002", Assert.Single(model.FilteredItems).Text);
            Assert.Empty(platform.CopiedText);
        });

    /// <summary>Clears the old preview during search and displays only the newly published matching clip.</summary>
    [Fact]
    public Task PanelModePreviewTracksSearchPublication() =>
        WithPanelAsync(SampleCards(3), async (window, model, settings, platform, token) =>
        {
            settings.PanelViewMode = PanelViewMode.Preview;
            var preview = window.FindControl<Border>("PreviewPane")!;
            var text = window.FindControl<TextBlock>("PreviewText")!;
            Assert.Equal("synthetic 000", text.Text);

            window.KeyTextInput("synthetic 002");
            Assert.True(model.IsSearching);
            Assert.False(preview.IsVisible);
            Assert.Null(text.Text);
            var publish = await platform.SearchCompletions.Reader.ReadAsync(token);
            publish();
            await SettleLayoutAsync(window);
            Assert.True(preview.IsVisible);
            Assert.Equal("synthetic 002", text.Text);
        }, holdSearchResults: true);

    /// <summary>Releases image content on hide or reselection and rejects a superseded decode.</summary>
    [Fact]
    public Task PanelModeImagePreviewUsesOnlyCurrentVisibleSelection() =>
        WithPanelAsync(PanelDocumentationClips(), async (window, model, settings, _, token) =>
        {
            settings.PanelViewMode = PanelViewMode.Preview;
            var preview = window.FindControl<Border>("PreviewPane")!;
            var image = window.FindControl<Image>("PreviewImage")!;
            var text = window.FindControl<TextBlock>("PreviewText")!;
            await SettleLayoutAsync(window);
            model.SelectIndex(1);
            await WaitForPreviewAsync(() => image.Source is not null, token);
            Assert.True(image.IsVisible);
            window.Width = 480;
            window.Height = 200;
            await SettleLayoutAsync(window);
            Assert.True(image.Bounds.Height >= 28, $"Image preview is {image.Bounds.Height} DIP high.");

            model.SelectIndex(0);
            Assert.Null(image.Source);
            Assert.Equal(model.FilteredItems[0].Text, text.Text);
            model.SelectIndex(1);
            model.SelectIndex(0);
            await SettleCapturedPanelAsync(window, token);
            Assert.Null(image.Source);
            Assert.Equal(model.FilteredItems[0].Text, text.Text);

            model.SelectIndex(1);
            window.HidePanel();
            await Task.Delay(60, token);
            await SettleLayoutAsync(window);
            Assert.False(preview.IsVisible);
            Assert.Null(image.Source);
            Assert.Null(text.Text);
        });

    /// <summary>Exports opt-in captures of the actual panel and its synthetic content.</summary>
    [Fact]
    public async Task RenderPanelModeDocumentation()
    {
        var output = Environment.GetEnvironmentVariable("CLIPBOARDPAL_WORKFLOW_CAPTURE_DIR");
        if (string.IsNullOrEmpty(output))
        {
            return;
        }

        var localization = new LocalizationService();
        localization.SetLanguage(UiLanguage.Russian);
        var previousTimes = RelativeTimeConverter.Localize;
        try
        {
            RelativeTimeConverter.Localize = key => localization[key];
            await WithPanelAsync(PanelDocumentationClips(), async (window, model, settings, platform, token) =>
            {
                var app = Assert.IsAssignableFrom<App>(Application.Current);
                window.Width = 1280;
                app.ApplyTheme(ThemeKind.Light);
                window.RequestedThemeVariant = ThemeVariant.Light;
                settings.PanelViewMode = PanelViewMode.Rows;
                await SettleCapturedPanelAsync(window, token);
                File.WriteAllBytes(Path.Combine(output, "panel-rows.ru.png"), CapturePanelFrame(window));

                app.ApplyTheme(ThemeKind.Dark);
                window.RequestedThemeVariant = ThemeVariant.Dark;
                settings.PanelViewMode = PanelViewMode.Preview;
                await SettleCapturedPanelAsync(window, token);
                File.WriteAllBytes(Path.Combine(output, "panel-preview.ru.png"), CapturePanelFrame(window));

                window.Width = 480;
                window.Height = 200;
                await SettleCapturedPanelAsync(window, token);
                File.WriteAllBytes(Path.Combine(output, "panel-preview-compact.ru.png"), CapturePanelFrame(window));

                window.HidePanel();
                settings.PanelDock = PanelDock.Right;
                window.ShowPanel();
                window.Width = 360;
                window.Height = 600;
                app.ApplyTheme(ThemeKind.Dusk);
                window.RequestedThemeVariant = App.DuskTheme;
                await SettleLayoutAsync(window);
                model.SelectIndex(1);
                var image = window.FindControl<Image>("PreviewImage")!;
                await WaitForPreviewAsync(() => image.Source is not null, token);
                await SettleCapturedPanelAsync(window, token);
                File.WriteAllBytes(Path.Combine(output, "panel-preview-image.ru.png"), CapturePanelFrame(window));
                Assert.Empty(platform.CopiedText);
            }, localization: localization);
        }
        finally
        {
            RelativeTimeConverter.Localize = previousTimes;
        }
    }

    /// <summary>Waits for the local decoder or clipboard fixture without using native input or external resources.</summary>
    private static async Task WaitForPreviewAsync(Func<bool> ready, CancellationToken token)
    {
        for (var attempt = 0; !ready() && attempt < 50; attempt++)
        {
            await Task.Delay(20, token);
        }

        Assert.True(ready());
    }
}
