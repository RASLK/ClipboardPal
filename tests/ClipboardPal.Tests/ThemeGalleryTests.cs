using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Core.ViewModels;
using SkiaSharp;

namespace ClipboardPal.Tests;

[Collection("Feedback rendering")]
public sealed class ThemeGalleryTests
{
    /// <summary>Verifies that each artwork fills the tile with distinctive, repeatable imagery.</summary>
    [Fact]
    public void SwatchesHaveDistinctStaticArtworkAndSystemCombinesBothModes()
    {
        var frames = Enum.GetValues<ThemeKind>().ToDictionary(theme => theme, RenderSwatch);
        foreach (var (theme, pixels) in frames)
        {
            Assert.All(pixels, pixel => Assert.Equal(255, pixel.Alpha));
            Assert.True(pixels.Distinct().Count() >= 24, theme.ToString());
            Assert.Equal(pixels, RenderSwatch(theme));
            Assert.DoesNotContain(frames, other => other.Key != theme && pixels.AsSpan().SequenceEqual(other.Value));
        }
        Assert.Equal(frames[ThemeKind.Light][5], frames[ThemeKind.System][5]);
        Assert.Equal(frames[ThemeKind.Dark][^6], frames[ThemeKind.System][^6]);
    }

    /// <summary>Exercises the compact gallery, translated query, and keyboard selection through the real window.</summary>
    [Fact]
    public Task LocalizedSearchFindsOneSelectableTileAtTheMinimumWindowSize() =>
        WithWindowAsync(async (window, settings, localization) =>
        {
            var search = window.GetControl<TextBox>("SettingsSearchBox");
            var tabs = window.GetControl<TabControl>("SettingsTabs");
            var appearance = window.GetControl<TabItem>("AppearanceTab");
            var aurora = window.GetControl<RadioButton>("ThemeAuroraOption");
            var gallery = window.GetControl<UniformGrid>("ThemeChoices");
            var options = gallery.Children.OfType<RadioButton>().ToArray();
            var originalSection = tabs.SelectedItem;

            foreach (var language in Enum.GetValues<UiLanguage>())
            {
                settings.Theme = ThemeKind.System;
                localization.SetLanguage(language);
                tabs.SelectedItem = appearance;
                await SettleAsync(window);
                Assert.Equal(Enum.GetValues<ThemeKind>().Order(), options.Select(option => (ThemeKind)option.Tag!).Order());
                Assert.All(options, option =>
                {
                    var art = Assert.Single(option.GetVisualDescendants().OfType<ThemeSwatch>());
                    Assert.Equal(Assert.IsType<ThemeKind>(option.Tag), art.Palette);
                    Assert.Equal(option.Content, AutomationProperties.GetName(option));
                    Assert.True(art.Bounds.Width > 80 && art.Bounds.Height >= 50, language.ToString());
                    Assert.False(art.IsHitTestVisible);
                    var label = option.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Name == "TileLabel");
                    Assert.DoesNotContain(label.TextLayout.TextLines, line => line.HasCollapsed);
                    if (language == UiLanguage.Russian)
                    {
                        Assert.Single(label.TextLayout.TextLines);
                    }
                });
                var page = Assert.IsType<ScrollViewer>(appearance.Content);
                Assert.True(page.Extent.Width <= page.Viewport.Width + 1, language.ToString());

                tabs.SelectedItem = originalSection;
                Assert.True(search.Focus());
                search.Text = localization["theme.aurora"];
                await SettleAsync(window);
                Assert.Same(appearance, tabs.SelectedItem);
                var hint = window.GetControl<TextBlock>("SearchNavigationHint");
                Assert.True(hint.IsEffectivelyVisible);
                Assert.Equal(localization["settings.search.navigation"], hint.Text);
                Assert.NotEqual("settings.search.navigation", hint.Text);
                Assert.Same(aurora, Assert.Single(options, option => option.IsEffectivelyVisible));
                Press(window, Key.Enter, PhysicalKey.Enter);
                Assert.Same(aurora, window.FocusManager?.GetFocusedElement());
                Assert.Equal(ThemeKind.System, settings.Theme);
                Press(window, Key.Space, PhysicalKey.Space);
                await SettleAsync(window);
                Assert.Equal(ThemeKind.Aurora, settings.Theme);

                Press(window, Key.Escape, PhysicalKey.Escape);
                await SettleAsync(window);
                Assert.Equal(string.Empty, search.Text);
                Assert.Same(originalSection, tabs.SelectedItem);
                Assert.True(search.IsFocused);
            }
        });

    /// <summary>Moves between matching sections, handles an empty query result, and selects tiles with arrow keys.</summary>
    [Fact]
    public Task SettingsNavigationKeepsSearchAndGalleryKeyboardAccessible() =>
        WithWindowAsync(async (window, settings, localization) =>
        {
            var search = window.GetControl<TextBox>("SettingsSearchBox");
            var tabs = window.GetControl<TabControl>("SettingsTabs");
            var originalSection = tabs.SelectedItem;
            Press(window, Key.F, PhysicalKey.F,
                OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control);
            Assert.True(search.IsFocused);
            search.Text = "panel";
            await SettleAsync(window);
            var visible = tabs.Items.OfType<TabItem>().Where(tab => tab.IsVisible).ToArray();
            Assert.True(visible.Length > 1);
            var first = tabs.SelectedItem;
            Press(window, Key.Down, PhysicalKey.ArrowDown);
            Assert.NotSame(first, tabs.SelectedItem);
            Assert.Contains(tabs.SelectedItem, visible);
            Assert.True(search.IsFocused);
            Press(window, Key.Up, PhysicalKey.ArrowUp);
            Assert.Same(first, tabs.SelectedItem);

            search.Text = "synthetic no match 324610";
            await SettleAsync(window);
            Assert.False(tabs.IsVisible);
            var empty = window.GetControl<TextBlock>("NoMatchesText");
            Assert.True(empty.IsEffectivelyVisible);
            Assert.Equal(localization["settings.search.empty"], empty.Text);
            Press(window, Key.Escape, PhysicalKey.Escape);
            await SettleAsync(window);
            Assert.Same(originalSection, tabs.SelectedItem);
            Assert.False(empty.IsEffectivelyVisible);
            Assert.True(search.IsFocused);

            search.Text = "screenshot quality";
            await SettleAsync(window);
            var capture = window.GetControl<TabItem>("CaptureTab");
            Assert.Same(capture, tabs.SelectedItem);
            Press(window, Key.Enter, PhysicalKey.Enter);
            Assert.Same(capture.Content, window.FocusManager?.GetFocusedElement());
            Press(window, Key.Escape, PhysicalKey.Escape);
            await SettleAsync(window);
            Assert.Same(originalSection, tabs.SelectedItem);

            tabs.SelectedItem = window.GetControl<TabItem>("AppearanceTab");
            await SettleAsync(window);
            var system = window.GetControl<RadioButton>("ThemeSystemOption");
            var light = window.GetControl<RadioButton>("ThemeLightOption");
            Assert.True(system.Focus());
            Press(window, Key.Right, PhysicalKey.ArrowRight);
            await SettleAsync(window);
            Assert.True(light.IsFocused);
            Assert.Equal(ThemeKind.Light, settings.Theme);

            var dark = window.GetControl<RadioButton>("ThemeDarkOption");
            dark.BringIntoView();
            await SettleAsync(window);
            var art = Assert.Single(dark.GetVisualDescendants().OfType<ThemeSwatch>());
            var center = art.TranslatePoint(new Point(art.Bounds.Width / 2, art.Bounds.Height / 2), window)!.Value;
            window.MouseDown(center, MouseButton.Left);
            window.MouseUp(center, MouseButton.Left);
            await SettleAsync(window);
            Assert.Equal(ThemeKind.Dark, settings.Theme);
        });

    /// <summary>Renders the shared tile drawing at an actual compact gallery size.</summary>
    private static SKColor[] RenderSwatch(ThemeKind theme)
    {
        using var bitmap = new SKBitmap(124, 56);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear();
        ThemeSwatch.DrawTile(canvas, bitmap.Width, bitmap.Height, theme);
        canvas.Flush();
        return bitmap.Pixels;
    }

    /// <summary>Runs a keyboard gesture through Avalonia's headless input system.</summary>
    private static void Press(Window window, Key key, PhysicalKey physicalKey,
        RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physicalKey, null);
        window.KeyRelease(key, modifiers, physicalKey, null);
    }

    /// <summary>Waits for bindings and layout before reading visibility or arranged bounds.</summary>
    private static async Task SettleAsync(Window window) =>
        await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);

    /// <summary>Runs a settings scenario against a fresh headless window and an isolated profile file.</summary>
    private static async Task WithWindowAsync(Func<SettingsWindow, AppSettings, LocalizationService, Task> test)
    {
        var session = HeadlessTestHost.For<PanelInteractionTests.PanelApplication>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await session.Dispatch<bool>(async () =>
        {
            var directory = Directory.CreateTempSubdirectory("clipboardpal-gallery-test-");
            try
            {
                await using var service = new SettingsService(Path.Combine(directory.FullName, "settings.json"));
                var app = Assert.IsAssignableFrom<App>(Application.Current);
                var localization = new LocalizationService();
                var model = new SettingsViewModel(service, null!, new TestAutostart(), null!, localization, null!, null!);
                app.ApplyTheme(service.Settings.Theme);
                service.Settings.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(AppSettings.Theme))
                    {
                        app.ApplyTheme(service.Settings.Theme);
                    }
                };
                var window = new SettingsWindow(model);
                try
                {
                    window.Width = window.MinWidth;
                    window.Height = window.MinHeight;
                    window.Show();
                    await SettleAsync(window);
                    await test(window, service.Settings, localization);
                }
                finally
                {
                    window.Close();
                }
            }
            finally
            {
                directory.Delete(recursive: true);
            }
            return true;
        }, timeout.Token);
    }

    /// <summary>Reports the autostart state without writing to the host.</summary>
    private sealed class TestAutostart : IAutostartService
    {
        public bool IsEnabled => false;

        /// <summary>Fails if opening the gallery attempts to change login behavior.</summary>
        public void SetEnabled(bool enabled) => throw new InvalidOperationException();
    }
}
