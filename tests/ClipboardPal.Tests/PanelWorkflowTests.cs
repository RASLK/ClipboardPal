using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;

namespace ClipboardPal.Tests;

public sealed partial class PanelInteractionTests
{
    /// <summary>A pending search may block paste but must not swallow a keyboard-confirmed layout change.</summary>
    [Fact]
    public Task PaletteLayoutRemainsAvailableWhileResultsArePending() =>
        WithPanelAsync(SampleCards(3), async (window, model, settings, platform, token) =>
        {
            window.KeyTextInput("synthetic 002");
            var publish = await platform.SearchCompletions.Reader.ReadAsync(token);
            Assert.True(model.IsSearching);
            Press(window, Key.K, PhysicalKey.K, RawInputModifiers.Control);
            window.KeyTextInput(model.Loc["panel.command.layout"]);
            Press(window, Key.Enter, PhysicalKey.Enter);
            Assert.Equal(PanelViewMode.Rows, settings.PanelViewMode);
            Assert.True(SearchBox(window).IsFocused);
            publish();
            await model.AwaitSearchAsync(token);
            Assert.Equal("synthetic 002", Assert.Single(model.FilteredItems).Text);
            Assert.Equal(0, platform.PasteCount);
        }, holdSearchResults: true);

    /// <summary>A globally assigned chord cannot change the layout or hide the action itself in the palette.</summary>
    [Fact]
    public Task ReservedLayoutKeysDoNotAdvertiseOrExecuteTheGlobalGesture() =>
        WithPanelAsync(SampleCards(3), async (window, model, settings, platform, _) =>
        {
            settings.Hotkey = new HotkeySpec { Meta = false, Ctrl = true, Shift = false, KeyName = "L" };
            settings.ScreenshotHotkey = new HotkeySpec { Meta = true, Shift = false, KeyName = "L" };
            settings.ScreenshotHotkeyEnabled = true;
            Press(window, Key.L, PhysicalKey.L, RawInputModifiers.Control);
            Press(window, Key.L, PhysicalKey.L, RawInputModifiers.Meta);
            Assert.Equal(PanelViewMode.Cards, settings.PanelViewMode);
            Press(window, Key.K, PhysicalKey.K, RawInputModifiers.Control);
            window.KeyTextInput(model.Loc["panel.command.layout"]);
            var list = window.FindControl<ListBox>("PaletteResults")!;
            var action = Assert.IsType<PaletteEntry>(Assert.Single(list.Items));
            Assert.False(action.HasGesture);
            Assert.Equal(model.Loc["panel.command.layout"], action.ToString());
            Press(window, Key.Enter, PhysicalKey.Enter);
            await SettleLayoutAsync(window);
            Assert.Equal(PanelViewMode.Rows, settings.PanelViewMode);
            Assert.Equal(0, platform.PasteCount);
        });

    /// <summary>Reorders through real key bindings without consuming the selected card or starting a paste.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task QueueKeysMoveTheCardAndRetainItsSelection(bool filtered) =>
        WithPanelAsync(SampleCards(14), async (window, model, _, platform, token) =>
        {
            foreach (var clip in model.Items.ToArray())
            {
                model.ToggleQueueCommand.Execute(clip);
            }
            model.Space = PanelSpace.Queue;
            if (filtered)
                model.SearchText = "synthetic";
            await model.AwaitSearchAsync(token);
            await SettleLayoutAsync(window);
            model.SelectIndex(model.FilteredItems.Count - 2);
            Press(window, Key.Down, PhysicalKey.ArrowDown);
            var card = model.FilteredItems.Last();
            Assert.True(card.IsSelected);
            foreach (var (key, physical, index) in new[]
            {
                (Key.Up, PhysicalKey.ArrowUp, 12),
                (Key.Home, PhysicalKey.Home, 0),
                (Key.Down, PhysicalKey.ArrowDown, 1)
            })
            {
                Press(window, key, physical, RawInputModifiers.Alt);
                await model.AwaitSearchAsync(token);
                await SettleLayoutAsync(window);
                Assert.Same(card, model.FilteredItems[index]);
                Assert.True(card.IsSelected);
                AssertSelectedCardVisible(window, window.FindControl<ItemsControl>("ClipsList")!, index);
            }
            Assert.Empty(platform.CopiedText);
            Assert.Equal(0, platform.PasteCount);
        });

    /// <summary>Exposes comparison only for exactly two valid marks, independently from the search selection.</summary>
    [Fact]
    public Task PaletteRespectsComparisonEligibility() =>
        WithPanelAsync(SampleCards(3), async (window, model, _, platform, token) =>
        {
            var results = window.FindControl<ListBox>("PaletteResults")!;
            for (var index = 0; index < 3; index++)
            {
                model.SelectItem(model.FilteredItems[index]);
                Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
                Press(window, Key.K, PhysicalKey.K, RawInputModifiers.Control);
                await SettleLayoutAsync(window);
                window.KeyTextInput(model.Loc["panel.command.compare"]);
                Assert.Equal(index == 1 ? 1 : 0, results.Items.Count);
                Press(window, Key.Escape, PhysicalKey.Escape);
                Assert.True(SearchBox(window).IsFocused);
                Assert.Equal(index + 1, model.Items.Count(item => item.IsMarked));
            }
            Assert.Empty(platform.CopiedText);
        });

    /// <summary>Exercises the palette on every dock and checks both keyboard and pointer dismissal.</summary>
    [Theory]
    [InlineData(PanelDock.Top, UiLanguage.German)]
    [InlineData(PanelDock.Bottom, UiLanguage.French)]
    [InlineData(PanelDock.Left, UiLanguage.Japanese)]
    [InlineData(PanelDock.Right, UiLanguage.Chinese)]
    [InlineData(PanelDock.Bottom, UiLanguage.Russian)]
    [InlineData(PanelDock.Top, UiLanguage.English)]
    public async Task PaletteIsReachableOnAllDocks(PanelDock dock, UiLanguage language)
    {
        var loc = new LocalizationService();
        loc.SetLanguage(language);
        await WithPanelAsync(SampleCards(4), async (window, model, settings, platform, token) =>
        {
            settings.PanelDock = dock;
            window.HidePanel();
            window.ShowPanel();
            var vertical = dock is PanelDock.Left or PanelDock.Right;
            window.Width = vertical ? 360 : 480;
            window.Height = vertical ? 540 : 200;
            await SettleLayoutAsync(window);
            Press(window, Key.K, PhysicalKey.K, RawInputModifiers.Control);
            await SettleLayoutAsync(window);
            var results = window.FindControl<ListBox>("PaletteResults")!;
            Assert.True(results.Bounds.Height >= 30);
            Assert.True(results.Items.Count >= 6);
            Assert.True(window.FindControl<TextBox>("PaletteQuery")!.IsFocused);
            foreach (var name in new[] { "PaletteRun", "PaletteClose" })
            {
                var button = window.FindControl<Button>(name)!;
                var origin = button.TranslatePoint(default, window)!.Value;
                Assert.InRange(origin.Y, 0, window.Height - button.Bounds.Height);
                Assert.InRange(origin.X, 0, window.Width - button.Bounds.Width);
            }
            for (var index = 1; index < results.Items.Count; index++)
            {
                Press(window, Key.Down, PhysicalKey.ArrowDown);
                await SettleLayoutAsync(window);
                Assert.Equal(index, results.SelectedIndex);
            }
            var last = Assert.IsType<ListBoxItem>(results.ContainerFromIndex(results.SelectedIndex));
            var position = last.TranslatePoint(default, results)!.Value;
            Assert.InRange(position.Y, -1, results.Bounds.Height - last.Bounds.Height + 1);
            Press(window, Key.Escape, PhysicalKey.Escape);
            Assert.True(SearchBox(window).IsFocused);
            window.Width = 1080;
            await SettleLayoutAsync(window);
            Press(window, Key.K, PhysicalKey.K, RawInputModifiers.Control);
            await SettleLayoutAsync(window);
            var palette = window.FindControl<Border>("CommandPalette")!;
            var point = palette.TranslatePoint(new Point(2, palette.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            await SettleLayoutAsync(window);
            Assert.False(palette.IsVisible);
            Assert.True(window.IsPanelOnScreen);
            Assert.Empty(platform.CopiedText);
            Assert.Equal(0, platform.PasteCount);
        }, localization: loc);
    }

    /// <summary>Captures optional documentation from the actual panel with synthetic history and no native windows.</summary>
    [Fact]
    public async Task RenderWorkflowDocumentation()
    {
        var output = Environment.GetEnvironmentVariable("CLIPBOARDPAL_WORKFLOW_CAPTURE_DIR");
        if (string.IsNullOrEmpty(output))
        {
            return;
        }

        var loc = new LocalizationService();
        await WithPanelAsync(PanelDocumentationClips(), async (window, _, settings, platform, token) =>
        {
            var app = Assert.IsAssignableFrom<App>(Application.Current);
            var previousTimes = RelativeTimeConverter.Localize;
            try
            {
                RelativeTimeConverter.Localize = key => loc[key];
                loc.SetLanguage(UiLanguage.Russian);
                app.ApplyTheme(ThemeKind.NewYear);
                window.RequestedThemeVariant = App.NewYearTheme;
                window.Width = 1140;
                await SettleCapturedPanelAsync(window, token);
                Press(window, Key.K, PhysicalKey.K, RawInputModifiers.Control);
                await SettleCapturedPanelAsync(window, token);
                File.WriteAllBytes(Path.Combine(output, "commands.ru.png"), CapturePanelFrame(window));
                Press(window, Key.Escape, PhysicalKey.Escape);
                app.ApplyTheme(ThemeKind.Light);
                window.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
                window.Width = 480;
                window.Height = 200;
                await SettleCapturedPanelAsync(window, token);
                Press(window, Key.K, PhysicalKey.K, RawInputModifiers.Control);
                await SettleCapturedPanelAsync(window, token);
                File.WriteAllBytes(Path.Combine(output, "compact.ru.png"), CapturePanelFrame(window));
                Assert.Empty(platform.CopiedText);
            }
            finally
            {
                RelativeTimeConverter.Localize = previousTimes;
            }
        }, localization: loc);
    }
}
