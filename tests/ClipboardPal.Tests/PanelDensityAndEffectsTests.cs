using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Core.ViewModels;
using ClipboardPal.Platform;

namespace ClipboardPal.Tests;

public sealed partial class PanelInteractionTests
{
    /// <summary>Opens old settings with their original layout and verifies the new settings survive a save and reset.</summary>
    [Fact]
    public async Task PanelDensityAndEffectsPersistAndReset()
    {
        var path = Path.Combine(AppDataPaths.Root, $"appearance-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(path, """{"PanelDock":"top","PanelViewMode":"rows","FuturePreference":4}""");
        await using (var original = new SettingsService(path))
        {
            Assert.False(original.IsReadOnly);
            Assert.Equal(CardDensity.Comfortable, original.Settings.CardDensity);
            Assert.Equal(PanelEffects.Standard, original.Settings.PanelEffects);
            original.Settings.CardDensity = CardDensity.Spacious;
            original.Settings.PanelEffects = PanelEffects.Subtle;
            original.Settings.ReducePanelMotion = true;
            await original.SaveAsync();
        }

        await using var reloaded = new SettingsService(path);
        Assert.False(reloaded.IsReadOnly);
        Assert.Equal(PanelDock.Top, reloaded.Settings.PanelDock);
        Assert.Equal(PanelViewMode.Rows, reloaded.Settings.PanelViewMode);
        Assert.Equal(CardDensity.Spacious, reloaded.Settings.CardDensity);
        Assert.Equal(PanelEffects.Subtle, reloaded.Settings.PanelEffects);
        Assert.True(reloaded.Settings.ReducePanelMotion);
        using var persisted = JsonDocument.Parse(await File.ReadAllBytesAsync(path));
        Assert.Equal(4, persisted.RootElement.GetProperty("FuturePreference").GetInt32());
        reloaded.Settings.ResetToDefaults();
        Assert.Equal(CardDensity.Comfortable, reloaded.Settings.CardDensity);
        Assert.Equal(PanelEffects.Standard, reloaded.Settings.PanelEffects);
    }

    /// <summary>An older app can still read the stored intensity after selecting the new ambient mode.</summary>
    [Fact]
    public async Task PanelEffectsAtmosphericRoundTripsWithLegacyFallback()
    {
        var path = Path.Combine(AppDataPaths.Root, $"atmosphere-{Guid.NewGuid():N}.json");
        await using (var service = new SettingsService(path))
        {
            service.Settings.PanelEffects = PanelEffects.Atmospheric;
            await service.SaveAsync();
        }
        using var persisted = JsonDocument.Parse(await File.ReadAllBytesAsync(path));
        Assert.Equal("standard", persisted.RootElement.GetProperty("PanelEffects").GetString());
        Assert.True(persisted.RootElement.GetProperty("AmbientPanelArtwork").GetBoolean());
        await using var reloaded = new SettingsService(path);
        Assert.False(reloaded.IsReadOnly);
        Assert.Equal(PanelEffects.Atmospheric, reloaded.Settings.PanelEffects);
        reloaded.Settings.ResetToDefaults();
        await reloaded.SaveAsync();
        await using var reset = new SettingsService(path);
        Assert.Equal(PanelEffects.Standard, reset.Settings.PanelEffects);
        foreach (var json in new[]
        {
            """{"PanelEffects":"off","AmbientPanelArtwork":true}""",
            """{"AmbientPanelArtwork":true,"PanelEffects":"off"}"""
        })
        {
            Assert.Equal(PanelEffects.Off, JsonSerializer.Deserialize(json, AppJson.SettingsType)!.PanelEffects);
        }
    }

    /// <summary>Exercises the actual localized appearance controls at minimum settings width.</summary>
    [Fact]
    public Task PanelDensityAndEffectsAreEditableInAppearance() =>
        HeadlessTestHost.For<PanelApplication>().Dispatch<bool>(async () =>
        {
            var path = Path.Combine(AppDataPaths.Root, $"appearance-ui-{Guid.NewGuid():N}.json");
            await using var service = new SettingsService(path);
            var localization = new LocalizationService();
            var platform = new Platform(false);
            var model = new SettingsViewModel(
                settingsService: service,
                main: null!,
                autostart: new InertAutostart(),
                hotkeys: platform,
                l10n: localization,
                updates: null!,
                ocr: platform);
            var window = new SettingsWindow(model);
            try
            {
                window.Show();
                window.Width = window.MinWidth;
                window.FindControl<TabControl>("SettingsTabs")!.SelectedItem = window.FindControl<TabItem>("AppearanceTab");
                await SettleLayoutAsync(window);
                var density = window.FindControl<ComboBox>("CardDensityPicker")!;
                var effects = window.FindControl<ComboBox>("PanelEffectsPicker")!;
                var motion = window.FindControl<ToggleSwitch>("MotionSwitch")!;
                Assert.Equal(CardDensity.Comfortable, density.SelectedValue);
                Assert.Equal(PanelEffects.Standard, effects.SelectedValue);
                density.SetCurrentValue(ComboBox.SelectedIndexProperty, 2);
                effects.SetCurrentValue(ComboBox.SelectedIndexProperty, 1);
                await SettleLayoutAsync(window);
                Assert.Equal(CardDensity.Spacious, service.Settings.CardDensity);
                Assert.Equal(PanelEffects.Subtle, service.Settings.PanelEffects);

                foreach (var language in Enum.GetValues<UiLanguage>())
                {
                    localization.SetLanguage(language);
                    await SettleLayoutAsync(window);
                    Assert.Equal(localization["appearance.density"], AutomationProperties.GetName(density));
                    Assert.Equal(localization["appearance.effects"], AutomationProperties.GetName(effects));
                    Assert.Equal(localization["appearance.density.spacious"], Assert.IsType<ComboBoxItem>(density.SelectedItem).Content);
                    Assert.Equal(localization["appearance.effects.subtle"], Assert.IsType<ComboBoxItem>(effects.SelectedItem).Content);
                    var densityRight = density.TranslatePoint(new Point(density.Bounds.Width, 0), window)!.Value.X;
                    var effectsRight = effects.TranslatePoint(new Point(effects.Bounds.Width, 0), window)!.Value.X;
                    Assert.InRange(densityRight, 1, window.ClientSize.Width);
                    Assert.InRange(effectsRight, 1, window.ClientSize.Width);
                }

                motion.SetCurrentValue(ToggleSwitch.IsCheckedProperty, true);
                await SettleLayoutAsync(window);
                Assert.True(service.Settings.ReducePanelMotion);
                Assert.False(effects.IsEnabled);
                Assert.Equal(PanelEffects.Subtle, effects.SelectedValue);
                motion.SetCurrentValue(ToggleSwitch.IsCheckedProperty, false);
                await SettleLayoutAsync(window);
                Assert.True(effects.IsEnabled);
                service.Settings.ResetToDefaults();
                await SettleLayoutAsync(window);
                Assert.Equal(CardDensity.Comfortable, density.SelectedValue);
                Assert.Equal(PanelEffects.Standard, effects.SelectedValue);
            }
            finally
            {
                window.Close();
            }
            return true;
        }, CancellationToken.None);

    /// <summary>Checks each density independently in all views, panel positions and localized layouts.</summary>
    /// <param name="language">Localization used for all panel views and positions in this case</param>
    [Theory]
    [InlineData(UiLanguage.English)]
    [InlineData(UiLanguage.Russian)]
    [InlineData(UiLanguage.German)]
    [InlineData(UiLanguage.French)]
    [InlineData(UiLanguage.Chinese)]
    [InlineData(UiLanguage.Japanese)]
    public Task PanelDensityKeepsTextCommandsAndSlotsOnEveryDock(UiLanguage language)
    {
        var localization = new LocalizationService();
        localization.SetLanguage(language);
        return WithPanelAsync(
            samples: SampleCards(4),
            test: async (window, model, settings, platform, _) =>
        {
            foreach (var dock in Enum.GetValues<PanelDock>())
            {
                window.HidePanel();
                settings.PanelDock = dock;
                var side = dock is PanelDock.Left or PanelDock.Right;
                window.ShowPanel();
                window.Width = side ? 280 : 480;
                window.Height = side ? 600 : 200;
                await SettleLayoutAsync(window);
                platform.ChangeQuickChord(true);
                var selected = model.FilteredItems[0];
                model.SelectItem(selected);
                foreach (var view in Enum.GetValues<PanelViewMode>())
                {
                    settings.PanelViewMode = view;
                    double previousFootprint = 0;
                    foreach (var density in Enum.GetValues<CardDensity>())
                    {
                        settings.CardDensity = density;
                        await SettleLayoutAsync(window);
                        var card = CardAt(window, 0);
                        var slot = Assert.IsType<Panel>(card.Parent);
                        var queue = CardPart<Button>(card, "queue-toggle");
                        var badge = CardPart<Border>(slot, "slot-badge");
                        var title = CardPart<TextBlock>(card, "preview-title");
                        Assert.Same(selected, model.SelectedClip);
                        Assert.Same(selected, model.ItemFromSlot(1));
                        Assert.Equal("1", Assert.IsType<TextBlock>(badge.Child).Text);
                        Assert.Equal(1, badge.Opacity);
                        Assert.Equal(view == PanelViewMode.Preview, window.FindControl<Border>("PreviewPane")!.IsVisible);

                        var commandOrigin = queue.TranslatePoint(default, card)!.Value;
                        Assert.True(queue.IsEffectivelyVisible && queue.Bounds.Width >= 24 && queue.Bounds.Height >= 24);
                        Assert.InRange(commandOrigin.X + queue.Bounds.Width, 24, card.Bounds.Width + 1);
                        Assert.InRange(commandOrigin.Y + queue.Bounds.Height, 24, card.Bounds.Height + 1);
                        var body = card.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t =>
                            t.Classes.Contains("clip-preview") && t.IsEffectivelyVisible && t.Bounds.Height >= 12);
                        Assert.True(body is not null || title.IsEffectivelyVisible && title.Bounds.Height >= 12);

                        var footprint = !side && view == PanelViewMode.Cards
                            ? slot.Bounds.Width + slot.Margin.Right : slot.Bounds.Height + slot.Margin.Bottom;
                        Assert.True(footprint > previousFootprint, $"{language}/{dock}/{view}/{density}");
                        previousFootprint = footprint;
                    }
                }
                platform.ChangeQuickChord(false);
            }
        },
            localization: localization,
            budget: TimeSpan.FromSeconds(20));
    }

    /// <summary>Follows real navigation, queue presses and preview selection without changing their targets.</summary>
    [Fact]
    public Task PanelEffectsFollowCurrentInputAndStopAtOwnershipBoundaries() =>
        WithPanelAsync(SampleCards(60), async (window, model, settings, platform, _) =>
        {
            var layer = window.FindControl<PanelMotionLayer>("PanelEffectsLayer")!;
            var clock = new PanelFrameClock();
            layer.Clock = clock;
            settings.ReducePanelMotion = false;
            var second = CardAt(window, 1);
            var queue = CardPart<Button>(second, "queue-toggle");
            var origin = ActionCenter(window, queue);
            Press(window, Key.Right, PhysicalKey.ArrowRight);
            await SettleLayoutAsync(window);
            Assert.Equal(PanelMotionKind.Selection, layer.ActiveKind);
            Assert.Equal(model.SelectedClip!.Id, layer.Source);
            Assert.False(layer.IsHitTestVisible);
            AssertStationary(origin, ActionCenter(window, queue));

            for (var index = 0; index < 3; index++)
            {
                clock.Advance(35);
                var right = index % 2 != 0;
                Press(window, right ? Key.Right : Key.Left, right ? PhysicalKey.ArrowRight : PhysicalKey.ArrowLeft);
                await SettleLayoutAsync(window);
                Assert.Equal(model.SelectedClip!.Id, layer.Source);
                Assert.Single(window.FindControl<ItemsControl>("ClipsList")!.GetRealizedContainers(),
                    card => card.DataContext is ClipItem { IsSelected: true });
            }
            Assert.True(layer.IsSimplified);
            clock.Advance(200);
            layer.AdvanceFrame();
            Assert.Null(layer.ActiveKind);

            window.MouseMove(origin);
            window.MouseDown(origin, MouseButton.Left);
            window.MouseUp(origin, MouseButton.Left);
            await SettleLayoutAsync(window);
            Assert.True(model.FilteredItems[1].IsQueued);
            Assert.Equal(PanelMotionKind.Queue, layer.ActiveKind);
            Assert.Equal(model.FilteredItems[1].Id, layer.Source);
            Assert.False(layer.IsSimplified);
            AssertStationary(origin, ActionCenter(window, queue));
            clock.Advance(85);
            layer.AdvanceFrame();
            Assert.True(layer.IsSimplified);
            window.MouseDown(origin, MouseButton.Left);
            window.MouseUp(origin, MouseButton.Left);
            Assert.False(model.FilteredItems[1].IsQueued);
            Assert.Null(layer.ActiveKind);

            settings.PanelViewMode = PanelViewMode.Preview;
            await SettleLayoutAsync(window);
            var reveal = CardPart<Button>(CardAt(window, 1), "clip-reveal");
            var previewTarget = ActionCenter(window, reveal);
            window.MouseMove(previewTarget);
            window.MouseDown(previewTarget, MouseButton.Left);
            window.MouseUp(previewTarget, MouseButton.Left);
            Assert.Same(model.FilteredItems[1], model.SelectedClip);
            Assert.Equal(model.SelectedClip!.Text, window.FindControl<TextBlock>("PreviewText")!.Text);
            await SettleLayoutAsync(window);
            Assert.Equal(PanelMotionKind.Preview, layer.ActiveKind);
            AssertStationary(previewTarget, ActionCenter(window, reveal));
            var scroll = window.FindControl<ScrollViewer>("ClipsScroll")!;
            scroll.Offset = new Vector(0, 1000);
            await SettleLayoutAsync(window);
            Assert.Null(layer.ActiveKind);

            settings.ReducePanelMotion = true;
            Press(window, Key.Home, PhysicalKey.Home);
            await SettleLayoutAsync(window);
            Assert.Null(layer.ActiveKind);
            Assert.Equal(model.FilteredItems[0].Text, window.FindControl<TextBlock>("PreviewText")!.Text);
            Assert.Equal(0, platform.PasteCount);
            settings.ReducePanelMotion = false;
            settings.PanelEffects = PanelEffects.Off;
            Press(window, Key.Down, PhysicalKey.ArrowDown);
            await SettleLayoutAsync(window);
            Assert.Null(layer.ActiveKind);
            Assert.Same(model.FilteredItems[1], model.SelectedClip);

            settings.PanelEffects = PanelEffects.Subtle;
            Press(window, Key.Up, PhysicalKey.ArrowUp);
            await SettleLayoutAsync(window);
            Assert.Equal(PanelMotionKind.Selection | PanelMotionKind.Preview, layer.ActiveKind);
            Assert.True(layer.IsSimplified);
            settings.ReducePanelMotion = true;
            Assert.Null(layer.ActiveKind);
            Assert.Equal(model.SelectedClip!.Text, window.FindControl<TextBlock>("PreviewText")!.Text);
            settings.ReducePanelMotion = false;
            Press(window, Key.Down, PhysicalKey.ArrowDown);
            await SettleLayoutAsync(window);
            Assert.Equal(PanelMotionKind.Selection | PanelMotionKind.Preview, layer.ActiveKind);
            settings.PanelViewMode = PanelViewMode.Cards;
            await SettleLayoutAsync(window);
            Assert.Null(layer.ActiveKind);
            Assert.DoesNotContain("vertical-clips", window.Classes);
            Press(window, Key.Left, PhysicalKey.ArrowLeft);
            await SettleLayoutAsync(window);
            Assert.Equal(PanelMotionKind.Selection, layer.ActiveKind);
            window.HidePanel();
            Assert.Null(layer.ActiveKind);
            Assert.Null(CardPart<Border>(second, "card-light").Transitions);
            settings.PanelDock = PanelDock.Left;
            window.ShowPanel();
            await SettleLayoutAsync(window);
            Assert.Contains("vertical-clips", window.Classes);
        });

    /// <summary>Uses the resolved palette for the selection, contrast and interruption of stale effects.</summary>
    [Fact]
    public Task PanelEffectsUseAllTwelvePalettesIncludingSystem() =>
        WithPanelAsync(SampleCards(3), async (window, model, settings, _, _) =>
        {
            var app = Assert.IsAssignableFrom<App>(Application.Current);
            var layer = window.FindControl<PanelMotionLayer>("PanelEffectsLayer")!;
            layer.Clock = new PanelFrameClock();
            settings.PanelEffects = PanelEffects.Standard;
            settings.ReducePanelMotion = false;
            window.Width = 1280;
            window.RequestedThemeVariant = ThemeVariant.Default;
            foreach (var theme in Enum.GetValues<ThemeKind>())
            {
                app.ApplyTheme(theme);
                await SettleLayoutAsync(window);
                Assert.Equal(app.ActualThemeVariant, window.ActualThemeVariant);
                if (theme == ThemeKind.System)
                {
                    Assert.Equal(ThemeVariant.Default, app.RequestedThemeVariant);
                    Assert.Contains(app.ActualThemeVariant, new[] { ThemeVariant.Light, ThemeVariant.Dark });
                }
                Assert.Null(layer.ActiveKind);
                AssertPanelPaletteContrast(app, window.ActualThemeVariant);
                var art = window.GetControl<ThemeScene>("HeaderArtwork");
                Assert.True(art.IsVisible);
                var frost = CardPart<Avalonia.Controls.Shapes.Path>(CardAt(window, 0), "frost");
                Assert.Equal(theme == ThemeKind.NewYear, frost.IsVisible);
                var search = window.GetControl<Border>("SearchBorder");
                var searchRight = search.TranslatePoint(new Point(search.Bounds.Width, 0), window)!.Value.X;
                Assert.True(art.TranslatePoint(default, window)!.Value.X > searchRight);
                Assert.False(art.IsHitTestVisible);
                model.SelectFirst();
                Press(window, Key.Right, PhysicalKey.ArrowRight);
                await SettleLayoutAsync(window);
                Assert.Equal(PanelMotionKind.Selection, layer.ActiveKind);
                Assert.Equal(model.FilteredItems[1].Id, layer.Source);
                // Force a real resolved-variant change even for aliases of the current system colors.
                app.ApplyTheme(window.ActualThemeVariant == ThemeVariant.Light ? ThemeKind.Dark : ThemeKind.Light);
                Assert.Null(layer.ActiveKind);
            }
        });

    /// <summary>Samples real Skia Headless frames for a reproducible winter-panel GIF with synthetic clipboard entries.</summary>
    [Fact]
    public Task PanelEffectsDocumentationFrames()
    {
        var output = Environment.GetEnvironmentVariable("CLIPBOARDPAL_PANEL_EFFECTS_DIR");
        if (string.IsNullOrWhiteSpace(output))
        {
            return Task.CompletedTask;
        }

        return WithPanelAsync(PanelDocumentationClips(), async (window, model, settings, _, token) =>
        {
            Assert.Empty(Directory.EnumerateFileSystemEntries(output));
            var app = Assert.IsAssignableFrom<App>(Application.Current);
            app.ApplyTheme(ThemeKind.NewYear);
            window.Width = 1280;
            var layer = window.FindControl<PanelMotionLayer>("PanelEffectsLayer")!;
            var clock = new HeadlessAnimationClock();
            clock.Attach(window);
            layer.Clock = clock;
            await SettleCapturedPanelAsync(window, token);
            settings.ReducePanelMotion = false;
            await using var stream = File.Open(Path.Combine(output, "panel-effects.gif"), FileMode.CreateNew, FileAccess.Write);
            using var gif = new AnimatedGif(stream, token);
            var frame = 0;

            await SampleFramesAsync(6);
            var pin = CardPart<Button>(CardAt(window, 1), "pin-toggle");
            window.MouseMove(ActionCenter(window, pin));
            await SampleFramesAsync(8);
            window.MouseMove(new Point(5, 5));
            Press(window, Key.Right, PhysicalKey.ArrowRight);
            await SettleLayoutAsync(window);
            Assert.Equal(PanelMotionKind.Selection, layer.ActiveKind);
            await SampleFramesAsync(16);

            Press(
                window: window,
                key: Key.J,
                physicalKey: PhysicalKey.J,
                modifiers: RawInputModifiers.Control);
            await SettleLayoutAsync(window);
            Assert.True(model.SelectedClip!.IsQueued);
            Assert.Equal(PanelMotionKind.Queue, layer.ActiveKind);
            await SampleFramesAsync(20);

            settings.PanelViewMode = PanelViewMode.Preview;
            await SettleLayoutAsync(window);
            await SampleFramesAsync(10);
            Press(window, Key.Down, PhysicalKey.ArrowDown);
            await SettleLayoutAsync(window);
            Assert.Equal(PanelMotionKind.Selection | PanelMotionKind.Preview, layer.ActiveKind);
            Assert.Equal(model.SelectedClip!.Text, window.FindControl<TextBlock>("PreviewText")!.Text);
            await SampleFramesAsync(21);
            gif.Complete();

            // Advance the actual drawing code by fixed steps, independent of host render speed.
            async Task SampleFramesAsync(int count)
            {
                for (var index = 0; index < count; index++)
                {
                    clock.Advance(TimeSpan.FromMilliseconds(50));
                    layer.AdvanceFrame();
                    await SettleLayoutAsync(window);
                    SaveDocumentationFrame(50);
                }
            }

            void SaveDocumentationFrame(int milliseconds)
            {
                token.ThrowIfCancellationRequested();
                var png = CapturePanelFrame(window);
                using var file = File.Open(Path.Combine(output, $"frame-{frame++:D2}.png"), FileMode.CreateNew, FileAccess.Write);
                file.Write(png);
                gif.AddFrame(png, milliseconds);
            }
        }, budget: TimeSpan.FromSeconds(40));
    }

    /// <summary>Checks readable text and digit pairs on each opaque plate used by the panel.</summary>
    /// <param name="app">Application that supplies the panel brush resources</param>
    /// <param name="theme">Theme variant used to resolve the brush pairs</param>
    private static void AssertPanelPaletteContrast(App app, ThemeVariant theme)
    {
        var plate = new[] { "CardBrush", "CardHoverBrush", "CardSelectedBrush", "FieldBrush" };
        foreach (var backdrop in plate)
        {
            foreach (var foreground in new[] { "TextBrush", "TextMutedBrush", "AccentBrush", "ThemeDetailBrush" })
            {
                AssertContrast(foreground, backdrop);
            }
        }
        AssertContrast("AccentTextBrush", "AccentBrush");

        void AssertContrast(string foreground, string background)
        {
            Assert.True(app.TryGetResource(foreground, theme, out var first));
            Assert.True(app.TryGetResource(background, theme, out var second));
            var a = RelativeLuminance(Assert.IsAssignableFrom<ISolidColorBrush>(first).Color);
            var b = RelativeLuminance(Assert.IsAssignableFrom<ISolidColorBrush>(second).Color);
            Assert.True((Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05) >= 4.5,
                $"{theme}: {foreground} on {background}");
        }
    }

    /// <summary>Converts an sRGB color to relative luminance for the text contrast assertions.</summary>
    /// <param name="color">sRGB color whose red, green and blue channels are converted to linear light</param>
    /// <returns>Linear-light luminance weighted by the red, green and blue contributions</returns>
    private static double RelativeLuminance(Color color)
    {
        static double Linear(byte channel)
        {
            var value = channel / 255.0;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);
    }

    private sealed class PanelFrameClock : TimeProvider
    {
        private long _time;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        /// <summary>Returns the synthetic time used by the production animation tick.</summary>
        /// <returns>Elapsed fixture time in ticks</returns>
        public override long GetTimestamp() => _time;

        /// <summary>Steps frames without starting a separate animation system in the tests.</summary>
        /// <param name="milliseconds">Elapsed milliseconds added to the synthetic animation clock</param>
        internal void Advance(int milliseconds) => _time += TimeSpan.FromMilliseconds(milliseconds).Ticks;
    }

    private sealed class InertAutostart : IAutostartService
    {
        public bool IsEnabled => false;

        /// <summary>Fails if opening the appearance control attempts to mutate native autostart.</summary>
        /// <param name="enabled">Requested native autostart state supplied by an unexpected call</param>
        public void SetEnabled(bool enabled) => throw new InvalidOperationException("The appearance test cannot change autostart.");
    }
}
