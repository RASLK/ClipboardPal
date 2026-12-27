using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Core.ViewModels;
using ClipboardPal.Platform;
using SkiaSharp;
using Ellipse = Avalonia.Controls.Shapes.Ellipse;

namespace ClipboardPal.Tests;

[Collection("Feedback rendering")]
public sealed class SettingsInteractionTests
{
    /// <summary>Checks format exclusivity, disabled saved choices and quality hints without launching any codec.</summary>
    /// <param name="configured">Whether the fixture exposes a configured MP4 executable</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RecordingChoicesFollowExplicitConfigurationAndSurviveRestart(bool configured)
    {
        const string variable = "CLIPBOARDPAL_FFMPEG";
        var previous = Environment.GetEnvironmentVariable(variable);
        try
        {
            Environment.SetEnvironmentVariable(variable, configured ? Path.Combine(AppDataPaths.Root, "fake-ffmpeg.exe") : null);
            await WithSettingsAsync(async (window, service, text, token) =>
            {
                var options = new[] { "RecordWebPOption", "RecordGifOption", "RecordMp4Option" }
                    .Select(name => window.FindControl<RadioButton>(name)!).ToArray();
                var quality = window.FindControl<TextBlock>("ScreenshotQualityHint")!;
                window.FindControl<TabControl>("SettingsTabs")!.SelectedItem = window.FindControl<TabItem>("CaptureTab");
                window.Width = window.MinWidth;
                await SettleAsync(window);
                Assert.Equal(configured, options[2].IsEnabled);
                Assert.Same(options[0], Assert.Single(options, option => option.IsChecked == true));
                await SelectRadioAsync(window, "RecordGifOption");
                if (configured)
                {
                    await SelectRadioAsync(window, "RecordMp4Option");
                }
                else
                {
                    // A previously selected codec may be unavailable on this machine.
                    service.Settings.RecordMp4 = true;
                }
                await SettleAsync(window);
                Assert.True(service.Settings.RecordMp4);
                Assert.False(service.Settings.RecordGif);
                Assert.Same(options[2], Assert.Single(options, option => option.IsChecked == true));
                await service.SaveAsync(token);
                await using (var reloaded = new SettingsService())
                {
                    Assert.True(reloaded.Settings.RecordMp4);
                    Assert.False(reloaded.Settings.RecordGif);
                }
                foreach (var language in Enum.GetValues<UiLanguage>())
                {
                    text.SetLanguage(language);
                    await SettleAsync(window);
                    Assert.Equal(text["settings.capture.mp4.quality.png"], quality.Text);
                    Assert.All(options, option => Assert.True(option.Bounds.Width > 0));
                    Assert.True(options[0].Bounds.Right <= options[1].Bounds.Left);
                    Assert.True(options[1].Bounds.Right <= options[2].Bounds.Left);
                }
                await SelectRadioAsync(window, "RecordWebPOption");
                Assert.False(service.Settings.RecordMp4);
                Assert.False(service.Settings.RecordGif);
                Assert.Same(options[0], Assert.Single(options, option => option.IsChecked == true));
            });
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, previous);
        }
    }

    /// <summary>A format picked in the screenshot editor updates settings and reaches disk without an explicit save.</summary>
    [Fact]
    public async Task EditorFormatFlowsThroughTheSharedProfileAndReopens()
    {
        var directory = Directory.CreateTempSubdirectory("clipboardpal-editor-settings-");
        var path = Path.Combine(directory.FullName, "settings.json");
        try
        {
            await WithSettingsAsync(async (window, service, text, token) =>
            {
                await service.SaveAsync(token);
                var original = await File.ReadAllBytesAsync(path, token);
                Assert.False(Assert.IsType<AppSettings>(JsonSerializer.Deserialize(original, AppJson.SettingsType)).RecordGif);

                var editor = new ScreenshotOverlayWindow(
                    screenCapture: null!,
                    l10n: text,
                    saveService: null!,
                    settings: service.Settings,
                    feedback: null!);
                editor.FindControl<RadioButton>("RecordGif")!.IsChecked = true;
                await SettleAsync(window);
                Assert.True(Assert.IsType<SettingsViewModel>(window.DataContext).RecordGif);

                // A metadata query leaves no open destination stream that could block Windows replacement.
                var expectedLength = JsonSerializer.SerializeToUtf8Bytes(service.Settings, AppJson.SettingsType).Length;
                Assert.NotEqual(original.Length, expectedLength);
                while (new FileInfo(path).Length != expectedLength)
                {
                    await Task.Delay(50, token);
                }
                Assert.True(window.IsVisible);
                await using var reloaded = new SettingsService(path);
                Assert.False(reloaded.IsReadOnly);
                Assert.True(reloaded.Settings.RecordGif);
                var next = new ScreenshotOverlayWindow(
                    screenCapture: null!,
                    l10n: text,
                    saveService: null!,
                    settings: reloaded.Settings,
                    feedback: null!);
                Assert.True(next.FindControl<RadioButton>("RecordGif")!.IsChecked);
                Assert.Contains("GIF", next.FindControl<TextBlock>("RecordTime")!.Text);
            }, isolatedSettingsPath: path);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>Closing a settings editor releases a pending OCR probe and ignores an obsolete response.</summary>
    [Fact]
    public Task CloseCancelsEngineChecksAndDiscardsLateStatus() =>
        WithSettingsAsync(async (window, _, _, token) =>
        {
            var model = Assert.IsType<SettingsViewModel>(window.DataContext);
            var probe = model.CheckOcrEnginesCommand.ExecuteAsync(null);
            Assert.True(model.IsCheckingOcrEngines);
            window.Close();
            await probe.WaitAsync(token);
            Assert.False(model.IsCheckingOcrEngines);
            Assert.False(model.HasCheckedOcrEngines);
            Assert.Empty(model.OcrEngines);
        });

    /// <summary>Selection blends only the old and new row surfaces while the marker follows immediately.</summary>
    [Fact]
    public Task HighlightFollowsNavigationAndReducedMotionSkipsTransitions()
    {
        var clock = new HeadlessAnimationClock();
        return WithSettingsAsync(async (window, settings, localization, _) =>
        {
            var tabs = window.FindControl<TabControl>("SettingsTabs")!;
            var appearance = window.FindControl<TabItem>("AppearanceTab")!;
            var rows = tabs.Items.Cast<TabItem>().ToArray();
            var surfaces = rows.Select(row => CategoryPart(row, "CategorySurface")).ToArray();
            var markers = rows.Select(row => CategoryPart(row, "CategoryMarker")).ToArray();
            var bounds = rows.Select(row => row.Bounds).ToArray();
            Assert.All(markers.Concat(surfaces), part => Assert.False(part.IsHitTestVisible));

            tabs.SelectedIndex = 5;
            await SettleAsync(window);
            Assert.Same(markers[5], Assert.Single(markers, part => part.IsVisible));
            clock.Advance(TimeSpan.FromMilliseconds(70));
            Assert.InRange(SurfaceAlpha(surfaces[0]), 1, 254);
            Assert.InRange(SurfaceAlpha(surfaces[5]), 1, 254);
            Assert.Equal(0, SurfaceAlpha(surfaces[3]));

            // Reverse before the surface transfer ends and jump over untouched rows.
            foreach (var index in new[] { 0, 4 })
            {
                tabs.SelectedIndex = index;
                await SettleAsync(window);
                clock.Advance(TimeSpan.FromMilliseconds(70));
                Assert.Same(markers[index], Assert.Single(markers, part => part.IsVisible));
                Assert.Equal(0, SurfaceAlpha(surfaces[3]));
                Assert.Equal(bounds, rows.Select(row => row.Bounds).ToArray());
            }
            settings.Settings.ReducePanelMotion = true;
            await SettleAsync(window);
            Assert.All(surfaces, surface => Assert.Null(surface.Transitions));
            Assert.Same(surfaces[4], Assert.Single(surfaces, surface => SurfaceAlpha(surface) > 0));
            Assert.Equal(255, SurfaceAlpha(surfaces[4]));
            tabs.SelectedItem = appearance;
            await SettleAsync(window);
            var chosen = window.FindControl<RadioButton>("ThemeSystemOption")!.GetVisualDescendants()
                .OfType<Border>().Single(b => b.Name == "Chosen");
            Assert.Null(chosen.Transitions);
            Assert.True(CategoryPart(appearance, "CategoryMarker").IsVisible);

            settings.Settings.ReducePanelMotion = false;
            await SettleAsync(window);
            Assert.All(surfaces, surface => Assert.NotNull(surface.Transitions));
            Assert.NotNull(chosen.Transitions);
            var search = window.FindControl<TextBox>("SettingsSearchBox")!;
            search.Text = localization["panel.reduced"];
            await SettleAsync(window);
            Assert.True(CategoryPart(appearance, "CategoryMarker").IsEffectivelyVisible);
            Assert.All(surfaces, surface => Assert.Null(surface.Transitions));
            search.Text = "no matching setting 82795";
            await SettleAsync(window);
            Assert.All(markers, marker => Assert.False(marker.IsEffectivelyVisible));
            search.Text = string.Empty;
            await SettleAsync(window);
            Assert.True(CategoryPart(appearance, "CategoryMarker").IsEffectivelyVisible);
            Assert.Equal(255, SurfaceAlpha(CategoryPart(appearance, "CategorySurface")));
            Assert.All(surfaces, surface => Assert.NotNull(surface.Transitions));
        }, clock);
    }

    /// <summary>Hover blends in place and the same edge remains clickable before that blend finishes.</summary>
    [Fact]
    public Task CategoryHoverBlendsWithoutMovingThePointerTarget()
    {
        var clock = new HeadlessAnimationClock();
        return WithSettingsAsync(async (window, settings, _, _) =>
        {
            var tab = window.FindControl<TabItem>("CaptureTab")!;
            var sibling = window.FindControl<TabItem>("AppearanceTab")!;
            var surface = CategoryPart(tab, "CategorySurface");
            var siblingSurface = CategoryPart(sibling, "CategorySurface");
            var bounds = tab.Bounds;
            var edge = tab.TranslatePoint(new Point(bounds.Width - 2, bounds.Height / 2), window)!.Value;
            var siblingEdge = sibling.TranslatePoint(new Point(2, sibling.Bounds.Height / 2), window)!.Value;

            window.MouseMove(edge);
            clock.Advance(TimeSpan.FromMilliseconds(65));
            Assert.True(tab.IsPointerOver);
            Assert.InRange(SurfaceAlpha(surface), 1, 254);
            Assert.False(CategoryPart(tab, "CategoryMarker").IsVisible);
            Assert.Equal(0, SurfaceAlpha(siblingSurface));

            window.MouseMove(siblingEdge);
            clock.Advance(TimeSpan.FromMilliseconds(65));
            Assert.InRange(SurfaceAlpha(surface), 1, 254);
            Assert.InRange(SurfaceAlpha(siblingSurface), 1, 254);
            window.MouseMove(edge);
            window.MouseDown(edge, MouseButton.Left);
            window.MouseUp(edge, MouseButton.Left);
            await SettleAsync(window);
            Assert.True(tab.IsSelected);
            Assert.True(CategoryPart(tab, "CategoryMarker").IsEffectivelyVisible);
            Assert.Equal(bounds, tab.Bounds);

            settings.Settings.ReducePanelMotion = true;
            window.MouseMove(siblingEdge);
            await SettleAsync(window);
            Assert.Equal(255, SurfaceAlpha(siblingSurface));
            window.MouseMove(edge);
            await SettleAsync(window);
            Assert.Equal(0, SurfaceAlpha(siblingSurface));
            Assert.Equal(255, SurfaceAlpha(surface));
        }, clock);
    }

    /// <summary>The section accent and tint animate independently of layout and stay settled during filtering.</summary>
    [Fact]
    public Task SectionAccentRespondsToNavigationWithoutShiftingThePage()
    {
        var clock = new HeadlessAnimationClock();
        return WithSettingsAsync(async (window, settings, localization, _) =>
        {
            var tabs = window.FindControl<TabControl>("SettingsTabs")!;
            var appearance = window.FindControl<TabItem>("AppearanceTab")!;
            var capture = window.FindControl<TabItem>("CaptureTab")!;
            var accent = window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "SettingsSectionAccent");
            var tint = window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "SettingsSectionTint");
            var presenter = accent.GetVisualParent()!.GetVisualChildren().OfType<ContentPresenter>().Single();
            var accentBounds = accent.Bounds;
            var pageBounds = presenter.Bounds;
            Assert.False(accent.IsHitTestVisible);
            Assert.False(tint.IsHitTestVisible);
            Assert.Equal(0, tint.Opacity);

            tabs.SelectedItem = capture;
            Assert.Contains("section-arrival", tabs.Classes);
            await SettleAsync(window);
            clock.Advance(TimeSpan.FromMilliseconds(50));
            Assert.InRange(accent.RenderTransform?.Value.M11 ?? 1, 0.23, 0.99);
            Assert.InRange(tint.Opacity, 0.08, 0.11);
            var sheet = window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "BackSheet");
            Assert.InRange(sheet.RenderTransform?.Value.M31 ?? 0, 0.01, 42.01);
            Assert.Equal(accentBounds, accent.Bounds);
            Assert.Equal(pageBounds, presenter.Bounds);
            var sample = tint.TranslatePoint(new Point(tint.Bounds.Width / 2, 18), window)!.Value;
            var animatedColor = RenderedColor(window, sample);

            settings.Settings.ReducePanelMotion = true;
            await SettleAsync(window);
            Assert.Equal(1, accent.RenderTransform?.Value.M11 ?? 1, 2);
            Assert.Equal(0, sheet.RenderTransform?.Value.M31 ?? 0, 2);
            Assert.Equal(0, tint.Opacity);
            var settledColor = RenderedColor(window, sample);
            Assert.InRange(
                Math.Abs(animatedColor.Red - settledColor.Red) + Math.Abs(animatedColor.Green - settledColor.Green)
                                                               + Math.Abs(animatedColor.Blue - settledColor.Blue),
                16, 85);
            settings.Settings.ReducePanelMotion = false;
            clock.Advance(TimeSpan.FromMilliseconds(50));
            Assert.Equal(1, accent.RenderTransform?.Value.M11 ?? 1, 2);
            Assert.Equal(0, sheet.RenderTransform?.Value.M31 ?? 0, 2);
            Assert.Equal(0, tint.Opacity);

            var search = window.FindControl<TextBox>("SettingsSearchBox")!;
            search.Text = localization["panel.reduced"];
            await SettleAsync(window);
            Assert.Same(appearance, tabs.SelectedItem);
            Assert.Equal(1, accent.RenderTransform?.Value.M11 ?? 1, 2);
            Assert.Equal(0, tint.Opacity);

            search.Text = "no matching setting 82795";
            await SettleAsync(window);
            Assert.False(accent.IsVisible);
            search.Text = string.Empty;
            await SettleAsync(window);
            Assert.Same(capture, tabs.SelectedItem);
            Assert.True(accent.IsVisible);
            Assert.Equal(1, accent.RenderTransform?.Value.M11 ?? 1, 2);
            Assert.Equal(0, tint.Opacity);

            tabs.SelectedItem = appearance;
            Assert.Contains("section-arrival", tabs.Classes);
            await SettleAsync(window);
            clock.Advance(TimeSpan.FromMilliseconds(50));
            Assert.InRange(accent.RenderTransform?.Value.M11 ?? 1, 0.23, 0.99);
            Assert.InRange(tint.Opacity, 0.08, 0.11);
            search.Text = localization["panel.reduced"];
            await SettleAsync(window);
            Assert.Equal(0, tint.Opacity);
            search.Text = string.Empty;
            await SettleAsync(window);
            tabs.SelectedItem = capture;
            await SettleAsync(window);
            clock.Advance(TimeSpan.FromMilliseconds(450));
            Assert.Equal(1, accent.RenderTransform?.Value.M11 ?? 1, 2);
            Assert.Equal(0, tint.Opacity);
        }, clock);
    }

    /// <summary>Finds the decorative part of a navigation row without looking in the selected page.</summary>
    /// <param name="tab">Navigation row that owns the part</param>
    /// <param name="name">Name of the part in the tab template</param>
    private static Border CategoryPart(TabItem tab, string name) =>
        tab.GetVisualDescendants().OfType<Border>().Single(part => part.Name == name);

    /// <summary>Measures the current alpha channel of the animated navigation background.</summary>
    /// <param name="surface">Decorative background of a navigation row</param>
    private static byte SurfaceAlpha(Border surface) =>
        Assert.IsAssignableFrom<ISolidColorBrush>(surface.Background).Color.A;

    /// <summary>Samples the color painted by Skia at the given point in the window.</summary>
    /// <param name="window">Headless settings window to render</param>
    /// <param name="point">Pixel position in the window</param>
    private static SKColor RenderedColor(Window window, Point point)
    {
        var size = new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height);
        using var target = new RenderTargetBitmap(size);
        target.Render(window);
        using var png = new MemoryStream();
        target.Save(png);
        using var pixels = SKBitmap.Decode(png.ToArray());
        return pixels.GetPixel((int)point.X, (int)point.Y);
    }

    /// <summary>The localized title owns the available width. Decoration is optional and cannot take input.</summary>
    [Fact]
    public Task SectionDeckLeavesRoomForTranslatedTitles() =>
        WithSettingsAsync(async (window, settings, localization, _) =>
        {
            var tabs = window.FindControl<TabControl>("SettingsTabs")!;
            var hidden = false;
            foreach (var language in Enum.GetValues<UiLanguage>())
            {
                settings.Settings.Language = language;
                localization.SetLanguage(language);
                tabs.SelectedIndex = 4;
                window.Width = window.MinWidth;
                await SettleAsync(window);
                var deck = window.GetVisualDescendants().OfType<ContentControl>().Single(c => c.Classes.Contains("section-deck"));
                var art = deck.GetVisualDescendants().OfType<Canvas>().Single(c => c.Name == "Deck");
                var title = window.GetVisualDescendants().OfType<TextBlock>().Single(c => c.Classes.Contains("page-title"));
                Assert.False(deck.IsHitTestVisible);
                Assert.False(deck.Focusable);
                Assert.True(title.Bounds.Right <= deck.Bounds.Left + 1);
                Assert.Equal(deck.Bounds.Width >= 112, art.IsEffectivelyVisible);
                hidden |= !art.IsEffectivelyVisible;
                window.Width = 908;
                await SettleAsync(window);
                Assert.True(art.IsEffectivelyVisible);
                Assert.True(title.Bounds.Right <= deck.Bounds.Left + 1);
            }
            Assert.True(hidden);
            foreach (var tab in tabs.Items.OfType<TabItem>())
            {
                tabs.SelectedItem = tab;
                await SettleAsync(window);
                var stack = window.GetVisualDescendants().OfType<Canvas>().Single(c => c.Name == "Deck");
                Assert.True(stack.IsEffectivelyVisible);
                Assert.Single(stack.GetVisualDescendants().OfType<ThemeGlyph>());
            }
        });

    /// <summary>The switch and dropdown preserve their targets and snap to their current state in reduced motion.</summary>
    [Fact]
    public Task FormIndicatorsRespectMotionPreferenceInPlace() =>
        WithSettingsAsync(async (window, settings, _, _) =>
        {
            var tabs = window.FindControl<TabControl>("SettingsTabs")!;
            var combo = window.GetVisualDescendants().OfType<ComboBox>().Single();
            var arrow = combo.GetVisualDescendants().OfType<PathIcon>().Single(p => p.Name == "DropDownGlyph");
            var toggle = window.GetVisualDescendants().OfType<ToggleSwitch>().First();
            var knobs = toggle.GetVisualDescendants().OfType<Grid>().Single(g => g.Name == "PART_MovingKnobs");
            var knobOn = knobs.Children.OfType<Ellipse>().Single(x => x.Name == "SwitchKnobOn");
            var field = window.FindControl<TextBox>("HotkeyBox")!;
            var fieldBorder = field.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "PART_BorderElement");
            var toggleBounds = toggle.Bounds;
            var comboBounds = combo.Bounds;
            Assert.NotNull(arrow.Transitions);
            Assert.NotNull(knobOn.Transitions);
            Assert.NotNull(knobs.Transitions);
            Assert.NotNull(fieldBorder.Transitions);

            var toggled = toggle.IsChecked != true;
            Assert.True(toggle.Focus());
            window.KeyPress(
                key: Key.Space,
                modifiers: RawInputModifiers.None,
                physicalKey: PhysicalKey.Space,
                keySymbol: null);
            window.KeyRelease(
                key: Key.Space,
                modifiers: RawInputModifiers.None,
                physicalKey: PhysicalKey.Space,
                keySymbol: null);
            Assert.Equal(toggled, toggle.IsChecked);

            combo.IsDropDownOpen = true;
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
            Assert.InRange(arrow.RenderTransform!.Value.M11, -0.99, 1);
            settings.Settings.ReducePanelMotion = true;
            await SettleAsync(window);
            Assert.Null(arrow.Transitions);
            Assert.Null(knobOn.Transitions);
            Assert.Null(knobs.Transitions);
            Assert.Null(fieldBorder.Transitions);
            Assert.Equal(-1, arrow.RenderTransform!.Value.M11, 2);
            Assert.Equal(toggled ? knobs.Bounds.Width : 0, Canvas.GetLeft(knobs), 2);
            Assert.Equal(toggleBounds, toggle.Bounds);
            Assert.Equal(comboBounds, combo.Bounds);
            Assert.Equal(toggled, settings.Settings.ClipboardMonitoringEnabled);

            combo.IsDropDownOpen = false;
            Assert.Equal(1, arrow.RenderTransform!.Value.M11, 2);
            tabs.SelectedItem = window.FindControl<TabItem>("HistoryTab")!;
            await SettleAsync(window);
            var editor = window.FindControl<TextBox>("ExcludedAppsBox")!;
            var editorBorder = editor.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "PART_BorderElement");
            var borderThickness = editorBorder.BorderThickness;
            Assert.True(editor.Focus());
            await SettleAsync(window);
            Assert.True(Application.Current!.TryGetResource("AccentBrush", window.ActualThemeVariant, out var accent));
            Assert.Equal(Assert.IsAssignableFrom<ISolidColorBrush>(accent).Color,
                Assert.IsAssignableFrom<ISolidColorBrush>(editorBorder.BorderBrush).Color);
            Assert.Equal(borderThickness, editorBorder.BorderThickness);
            settings.Settings.ReducePanelMotion = false;
            tabs.SelectedIndex = 0;
            await SettleAsync(window);
            Assert.NotNull(arrow.Transitions);
            Assert.NotNull(knobOn.Transitions);
            Assert.NotNull(knobs.Transitions);
        });

    /// <summary>The window mark settles while the visible landscape and winter lights continue to play.</summary>
    [Fact]
    public Task WinterLightsAndPreviewKeepAnimatingAfterTheEmblemSettles() =>
        WithSettingsAsync(async (window, settings, _, token) =>
        {
            var tabs = window.FindControl<TabControl>("SettingsTabs")!;
            tabs.SelectedItem = window.FindControl<TabItem>("AppearanceTab");
            settings.Settings.Theme = ThemeKind.NewYear;
            await SettleAsync(window);
            var scene = window.FindControl<ThemeScene>("PreviewScene")!;
            var header = window.FindControl<ThemeScene>("HeaderScene")!;
            Assert.True(header.IsPlaying);
            while (header.IsPlaying)
            {
                await Task.Delay(50, token);
            }
            Assert.True(scene.IsPlaying);
            var lights = window.GetControl<ThemeScene>("SettingsGarland");
            Assert.True(lights.IsPlaying);
            header.RefreshPlayback();
            Assert.False(header.IsPlaying);
            settings.Settings.Theme = ThemeKind.Dusk;
            Assert.False(lights.IsPlaying);
            Assert.True(header.IsPlaying);
            window.Close();
            Assert.False(header.IsPlaying);
            Assert.False(scene.IsPlaying);
        });

    /// <summary>Captures optional documentation from the real settings window with a synthetic profile.</summary>
    [Fact]
    public async Task RenderAppearanceCollectionDocumentation()
    {
        var directory = Environment.GetEnvironmentVariable("CLIPBOARDPAL_WORKFLOW_CAPTURE_DIR");
        if (string.IsNullOrEmpty(directory))
        {
            return;
        }
        var frames = new List<(long Timestamp, byte[] Png)>();
        await WithSettingsAsync(async (window, service, text, token) =>
        {
            text.SetLanguage(UiLanguage.Russian);
            // The test runner is the entry assembly. Show the version of the desktop assembly in the fixture.
            var version = Assert.IsType<SettingsViewModel>(window.DataContext).AppVersionFull;
            var caption = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == version);
            caption.Text = $"v{typeof(App).Assembly.GetName().Version!.ToString(3)}";
            service.Settings.ReducePanelMotion = true;
            window.FindControl<TabControl>("SettingsTabs")!.SelectedItem = window.FindControl<TabItem>("AppearanceTab");
            foreach (var theme in new[] { ThemeKind.Aurora, ThemeKind.Paper, ThemeKind.Autumn, ThemeKind.NewYear })
            {
                service.Settings.Theme = theme;
                if (theme == ThemeKind.NewYear)
                {
                    service.Settings.ReducePanelMotion = false;
                }
                await SettleAsync(window);
                AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
                using var capture = window.CaptureRenderedFrame();
                Assert.NotNull(capture);
                capture.Save(Path.Combine(directory, $"appearance-{theme.ToString().ToLowerInvariant()}.ru.png"));
                if (theme == ThemeKind.NewYear)
                {
                    text.SetLanguage(UiLanguage.English);
                    await SettleAsync(window);
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
                    using var english = window.CaptureRenderedFrame();
                    Assert.NotNull(english);
                    english.Save(Path.Combine(directory, "appearance-newyear.png"));
                }
            }
            text.SetLanguage(UiLanguage.Russian);
            service.Settings.ReducePanelMotion = true;
            service.Settings.Theme = ThemeKind.Dusk;
            var tabs = window.GetControl<TabControl>("SettingsTabs");
            var appearance = window.GetControl<TabItem>("AppearanceTab");
            tabs.SelectedIndex = tabs.Items.IndexOf(appearance) + 1;
            await SettleAsync(window);
            service.Settings.ReducePanelMotion = false;
            await SampleAsync(400);
            tabs.SelectedItem = appearance;
            await SampleAsync(700);
            await SelectRadioAsync(window, "ThemeNewYearOption");
            await SampleAsync(1150);
            var button = window.GetControl<Button>("EffectPreviewButton");
            var center = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
            window.MouseMove(center);
            window.MouseDown(center, MouseButton.Left);
            window.MouseUp(center, MouseButton.Left);
            var feedback = window.GetControl<ContentControl>("PreviewFeedback");
            Assert.IsType<FeedbackFlashView>(feedback.Content);
            await SampleAsync(1500);
            Assert.Null(feedback.Content);

            // Sample the real scene and success clocks. Keep encoding off the UI dispatcher.
            async Task SampleAsync(int durationMs)
            {
                var elapsed = Stopwatch.StartNew();
                do
                {
                    await SettleAsync(window);
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
                    using var frame = window.CaptureRenderedFrame();
                    Assert.NotNull(frame);
                    var timestamp = Stopwatch.GetTimestamp();
                    using var png = new MemoryStream();
                    frame.Save(png);
                    frames.Add((timestamp, png.ToArray()));
                    await Task.Delay(Math.Max(1, 50 - (int)Stopwatch.GetElapsedTime(timestamp).TotalMilliseconds), token);
                }
                while (elapsed.ElapsedMilliseconds < durationMs);
            }
        }, budget: TimeSpan.FromSeconds(40));

        using var output = File.Open(Path.Combine(directory, "winter-motion.ru.webp"), FileMode.CreateNew, FileAccess.Write);
        using var animation = new AnimatedWebP(output, quality: 92);
        for (var i = 0; i < frames.Count; i++)
        {
            var duration = i + 1 < frames.Count
                ? (int)Math.Round(Stopwatch.GetElapsedTime(frames[i].Timestamp, frames[i + 1].Timestamp).TotalMilliseconds)
                : 50;
            animation.AddFrame(frames[i].Png, duration);
        }
        animation.Complete();
    }

    /// <summary>Changes palettes on the settings surface, verifies live brushes, and reloads the saved choice.</summary>
    [Fact]
    public Task ThemeSelectionChangesLiveInBothDirectionsAndPersists() =>
        WithSettingsAsync(async (window, settings, _, token) =>
        {
            var tabs = window.FindControl<TabControl>("SettingsTabs")!;
            tabs.SelectedItem = window.FindControl<TabItem>("AppearanceTab");
            var app = Assert.IsAssignableFrom<App>(Application.Current);
            var preview = window.FindControl<Border>("ThemePreview")!;

            var selections = new[]
            {
                ("ThemeNewYearOption", ThemeKind.NewYear, App.NewYearTheme, Color.Parse("#FA142331")),
                ("ThemeDuskOption", ThemeKind.Dusk, App.DuskTheme, Color.Parse("#FA2A232F")),
                ("ThemeGraphiteOption", ThemeKind.Graphite, App.GraphiteTheme, Color.Parse("#FA232528")),
                ("ThemeNordicOption", ThemeKind.Nordic, App.NordicTheme, Color.Parse("#FAE9F1F5")),
                ("ThemeAuroraOption", ThemeKind.Aurora, App.AuroraTheme, Color.Parse("#FA122329")),
                ("ThemeForestOption", ThemeKind.Forest, App.ForestTheme, Color.Parse("#FA202B20")),
                ("ThemePaperOption", ThemeKind.Paper, App.PaperTheme, Color.Parse("#FAF4ECDB")),
                ("ThemeMidnightOption", ThemeKind.Midnight, App.MidnightTheme, Color.Parse("#FA171C34")),
                ("ThemeAutumnOption", ThemeKind.Autumn, App.AutumnTheme, Color.Parse("#FA33251F")),
                ("ThemeLightOption", ThemeKind.Light, ThemeVariant.Light, Color.Parse("#FAF3F4F4")),
                ("ThemeDarkOption", ThemeKind.Dark, ThemeVariant.Dark, Color.Parse("#FA1A1D22")),
                ("ThemeNewYearOption", ThemeKind.NewYear, App.NewYearTheme, Color.Parse("#FA142331"))
            };

            foreach (var (option, theme, variant, panelColor) in selections)
            {
                await SelectRadioAsync(window, option);
                Assert.Equal(theme, settings.Settings.Theme);
                Assert.Equal(variant, window.ActualThemeVariant);
                Assert.Equal(panelColor, Assert.IsAssignableFrom<ISolidColorBrush>(preview.Background).Color);
                var art = window.FindControl<ThemeScene>("PreviewScene")!;
                Assert.Equal(theme, art.Palette);
                Assert.Equal(theme, window.FindControl<ThemeGlyph>("PreviewEmblem")!.Palette);
                Assert.Equal(theme, window.FindControl<ThemeScene>("HeaderScene")!.Palette);
                var optionMark = window.FindControl<RadioButton>(option)!.GetVisualDescendants()
                    .OfType<Border>().Single(b => b.Name == "Chosen");
                var visibleMark = Assert.Single(window.GetVisualDescendants().OfType<Border>(),
                    b => b.Name == "Chosen" && b.Opacity > 0);
                Assert.Same(optionMark, visibleMark);
                var outlined = Assert.Single(window.GetVisualDescendants().OfType<Border>(),
                    b => b.Name == "Swatch" && b.BorderBrush is ISolidColorBrush { Color.A: > 0 });
                Assert.Contains(visibleMark, outlined.GetVisualDescendants());
            }

            await SelectRadioAsync(window, "ThemeSystemOption");
            Assert.Equal(ThemeKind.System, settings.Settings.Theme);
            Assert.Equal(ThemeVariant.Default, app.RequestedThemeVariant);

            await SelectRadioAsync(window, "ThemeNewYearOption");
            await settings.SaveAsync(token);
            await using var reloaded = new SettingsService();
            Assert.Equal(ThemeKind.NewYear, reloaded.Settings.Theme);
        });

    /// <summary>Checks the preview against the same status control used by real saves and its motion lifetime.</summary>
    [Fact]
    public Task DecorativeMotionStopsOnHideAndPreviewUsesTheRealSuccessStatus() =>
        WithSettingsAsync(async (window, settings, localization, token) =>
        {
            // Hold the preview at a known point in its entrance even on a busy runner.
            var clock = new HeadlessAnimationClock();
            window.PreviewClock = clock;
            var tabs = window.FindControl<TabControl>("SettingsTabs")!;
            tabs.SelectedItem = window.FindControl<TabItem>("AppearanceTab");
            await SelectRadioAsync(window, "ThemeNewYearOption");
            var scene = window.FindControl<ThemeScene>("PreviewScene")!;
            var header = window.FindControl<ThemeScene>("HeaderScene")!;
            var lights = window.GetControl<ThemeScene>("SettingsGarland");
            Assert.True(scene.IsPlaying);
            Assert.True(lights.IsPlaying);
            Assert.False(lights.IsHitTestVisible);
            Assert.True(header.IsPlaying);
            Assert.False(scene.IsHitTestVisible);
            var button = window.FindControl<Button>("EffectPreviewButton")!;
            Assert.True(button.Focus());
            window.KeyPress(
                key: Key.Space,
                modifiers: RawInputModifiers.None,
                physicalKey: PhysicalKey.Space,
                keySymbol: null);
            window.KeyRelease(
                key: Key.Space,
                modifiers: RawInputModifiers.None,
                physicalKey: PhysicalKey.Space,
                keySymbol: null);
            await SettleAsync(window);
            var preview = window.FindControl<ContentControl>("PreviewFeedback")!;
            var flash = Assert.IsType<FeedbackFlashView>(preview.Content);
            Assert.Contains("winter", flash.Classes);
            Assert.Contains("success", flash.Classes);
            window.KeyPress(
                key: Key.Space,
                modifiers: RawInputModifiers.None,
                physicalKey: PhysicalKey.Space,
                keySymbol: null);
            window.KeyRelease(
                key: Key.Space,
                modifiers: RawInputModifiers.None,
                physicalKey: PhysicalKey.Space,
                keySymbol: null);
            await SettleAsync(window);
            Assert.Same(flash, preview.Content);
            clock.Advance(TimeSpan.FromMilliseconds(70));
            var motion = window.FindControl<ToggleSwitch>("MotionSwitch")!;
            var peer = ControlAutomationPeer.CreatePeerForElement(motion);
            Assert.Equal(localization["panel.reduced"], peer.GetName());
            Assert.True(motion.Focus());
            window.KeyPress(
                key: Key.Space,
                modifiers: RawInputModifiers.None,
                physicalKey: PhysicalKey.Space,
                keySymbol: null);
            window.KeyRelease(
                key: Key.Space,
                modifiers: RawInputModifiers.None,
                physicalKey: PhysicalKey.Space,
                keySymbol: null);
            await SettleAsync(window);
            Assert.True(settings.Settings.ReducePanelMotion);
            Assert.False(scene.IsPlaying);
            Assert.False(lights.IsPlaying);
            Assert.False(header.IsPlaying);
            Assert.Same(flash, preview.Content);
            Assert.Equal(1, flash.GetControl<Border>("StatusCard").Opacity);
            window.KeyPress(
                key: Key.Space,
                modifiers: RawInputModifiers.None,
                physicalKey: PhysicalKey.Space,
                keySymbol: null);
            window.KeyRelease(
                key: Key.Space,
                modifiers: RawInputModifiers.None,
                physicalKey: PhysicalKey.Space,
                keySymbol: null);
            await SettleAsync(window);
            Assert.False(settings.Settings.ReducePanelMotion);
            Assert.True(scene.IsPlaying);
            tabs.SelectedItem = window.FindControl<TabItem>("CaptureTab");
            await SettleAsync(window);
            Assert.False(scene.IsPlaying);
            Assert.True(header.IsPlaying);
            Assert.True(lights.IsPlaying);
            Dispatcher.UIThread.RunJobs();
            Assert.Null(preview.Content);
            window.Close();
            Assert.False(header.IsPlaying);
            Assert.False(lights.IsPlaying);
            Assert.Null(preview.Content);
        });

    /// <summary>Changing language must not push either picker outside the scroll viewport.</summary>
    [Fact]
    public Task AppearancePickersStayInsideThePreviewWidthAfterLanguageChanges() =>
        WithSettingsAsync(async (window, settings, localization, _) =>
        {
            var tabs = window.GetControl<TabControl>("SettingsTabs");
            tabs.SelectedItem = window.GetControl<TabItem>("AppearanceTab");
            settings.Settings.Theme = ThemeKind.NewYear;
            var preview = window.GetControl<Border>("ThemePreview");
            foreach (var width in new[] { window.Width, window.MinWidth })
            {
                window.Width = width;
                foreach (var language in Enum.GetValues<UiLanguage>().Prepend(UiLanguage.Russian))
                {
                    localization.SetLanguage(language);
                    await SettleAsync(window);
                    var right = preview.TranslatePoint(new Point(preview.Bounds.Width, 0), window)!.Value.X;
                    var viewport = preview.FindAncestorOfType<ScrollContentPresenter>()!;
                    var viewportRight = viewport.TranslatePoint(new Point(viewport.Bounds.Width, 0), window)!.Value.X;
                    Assert.InRange(right, 1, viewportRight - 8);
                    foreach (var name in new[] { "PanelEffectsPicker", "CardDensityPicker" })
                    {
                        var picker = window.GetControl<ComboBox>(name);
                        var end = picker.TranslatePoint(new Point(picker.Bounds.Width, 0), window)!.Value.X;
                        Assert.True(end <= right, $"{language} at {width}: {name} ends at {end}, preview at {right}");
                        var section = picker.FindAncestorOfType<Border>()!;
                        Assert.Equal(right, section.TranslatePoint(new Point(section.Bounds.Width, 0), window)!.Value.X);
                    }
                }
            }
        });

    /// <summary>Keep the sidebar in one scrollable column and each theme usable in the smallest window.</summary>
    [Fact]
    public Task CompactAppearanceKeepsEveryLanguageAndThemeReachable() =>
        WithSettingsAsync(async (window, settings, localization, token) =>
        {
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            var tabs = window.FindControl<TabControl>("SettingsTabs")!;
            var appearance = window.FindControl<TabItem>("AppearanceTab")!;
            tabs.SelectedItem = appearance;
            var scroller = Assert.IsType<ScrollViewer>(appearance.Content);
            var art = window.FindControl<ThemeScene>("PreviewScene")!;
            settings.Settings.Theme = ThemeKind.NewYear;
            foreach (var language in Enum.GetValues<UiLanguage>())
            {
                localization.SetLanguage(language);
                await SettleAsync(window);
                Assert.Single(tabs.Items.OfType<TabItem>().Select(item => item.Bounds.Left).Distinct());
                var options = window.FindControl<UniformGrid>("ThemeChoices")!;
                Assert.Equal(Enum.GetValues<ThemeKind>().Length, options.Children.Count);
                Assert.All(options.Children, option => Assert.True(option.Bounds.Width >= 100));
                Assert.True(scroller.Extent.Width <= scroller.Viewport.Width + 1);
                Assert.True(art.Bounds.Width > 300);
            }
            scroller.ScrollToEnd();
            await SettleAsync(window);
            Assert.False(art.IsPlaying);
            scroller.ScrollToHome();
            await SettleAsync(window);
            Assert.True(art.IsPlaying);
            var search = window.FindControl<TextBox>("SettingsSearchBox")!;
            search.Text = localization["panel.reduced"];
            await SettleAsync(window);
            Assert.False(art.IsPlaying);
            search.Text = string.Empty;
            await SettleAsync(window);
            Assert.True(art.IsPlaying);
        });

    /// <summary>Finds the highlight preference and updates the actual setting in every supported locale.</summary>
    [Fact]
    public Task HighlightPreferenceIsDiscoverableByItsLocalizedName() =>
        WithSettingsAsync(async (window, settings, localization, token) =>
        {
            var search = window.FindControl<TextBox>("SettingsSearchBox")!;
            var toggle = window.FindControl<ToggleSwitch>("HighlightMatchesSwitch")!;
            foreach (var language in Enum.GetValues<UiLanguage>())
            {
                localization.SetLanguage(language);
                await SettleAsync(window);
                search.Text = localization["row.highlightMatches"];
                await SettleAsync(window);
                Assert.True(toggle.IsEffectivelyVisible, language.ToString());
                Assert.Equal(search.Text, Avalonia.Automation.AutomationProperties.GetName(toggle));
                var previous = settings.Settings.HighlightSearchMatches;
                toggle.SetCurrentValue(ToggleButton.IsCheckedProperty, !previous);
                await SettleAsync(window);
                Assert.Equal(!previous, settings.Settings.HighlightSearchMatches);
                search.Text = string.Empty;
                await SettleAsync(window);
            }
        });

    /// <summary>Finds the opt-in spelling suggestion preference and changes it in every supported locale.</summary>
    [Fact]
    public Task CorrectionPreferenceIsDiscoverableByItsLocalizedName() =>
        WithSettingsAsync(async (window, settings, localization, token) =>
        {
            var search = window.FindControl<TextBox>("SettingsSearchBox")!;
            var toggle = window.FindControl<ToggleSwitch>("SuggestCorrectionsSwitch")!;
            Assert.False(settings.Settings.SuggestSearchCorrections);
            Assert.False(toggle.IsChecked);
            foreach (var language in Enum.GetValues<UiLanguage>())
            {
                localization.SetLanguage(language);
                await SettleAsync(window);
                search.Text = localization["row.suggestCorrections"];
                await SettleAsync(window);
                Assert.True(toggle.IsEffectivelyVisible, language.ToString());
                Assert.Equal(search.Text, Avalonia.Automation.AutomationProperties.GetName(toggle));
                var previous = settings.Settings.SuggestSearchCorrections;
                toggle.SetCurrentValue(ToggleButton.IsCheckedProperty, !previous);
                await SettleAsync(window);
                Assert.Equal(!previous, settings.Settings.SuggestSearchCorrections);
                search.Text = string.Empty;
                await SettleAsync(window);
            }
        });

    /// <summary>The localized preview name remains searchable when the illustration replaces its caption.</summary>
    [Fact]
    public Task SearchFindsTheThemePreviewByItsAccessibleName() =>
        WithSettingsAsync(async (window, settings, localization, token) =>
        {
            var search = window.FindControl<TextBox>("SettingsSearchBox")!;
            var appearance = window.FindControl<TabItem>("AppearanceTab")!;
            var preview = window.FindControl<ThemeScene>("PreviewScene")!;
            foreach (var language in Enum.GetValues<UiLanguage>())
            {
                localization.SetLanguage(language);
                await SettleAsync(window);
                search.Text = localization["theme.preview"];
                await SettleAsync(window);
                Assert.True(appearance.IsSelected && preview.IsEffectivelyVisible, language.ToString());
                search.Text = string.Empty;
                await SettleAsync(window);
            }
        });

    /// <summary>Finds offscreen settings by their translated wording and persists capture preferences.</summary>
    [Fact]
    public Task CaptureSettingsCanBeFoundAndEditedWithoutOpeningAnotherScreen() =>
        WithSettingsAsync(async (window, settings, localization, token) =>
        {
            var tabs = window.FindControl<TabControl>("SettingsTabs")!;
            var search = window.FindControl<TextBox>("SettingsSearchBox")!;
            var capture = window.FindControl<TabItem>("CaptureTab")!;
            var quality = window.FindControl<StackPanel>("ScreenshotQualityRow")!;
            var format = window.FindControl<StackPanel>("ScreenshotFormatRow")!;
            var initial = tabs.SelectedItem;
            var export = Assert.IsType<Grid>(quality.Parent);
            tabs.SelectedItem = capture;
            await SettleAsync(window);
            Assert.Equal(2, export.ColumnDefinitions.Count);
            tabs.SelectedItem = initial;
            await SettleAsync(window);

            search.Text = "screenshot quality";
            await SettleAsync(window);
            Assert.Same(capture, tabs.SelectedItem);
            Assert.True(quality.IsVisible);
            Assert.False(format.IsVisible);
            Assert.Single(export.ColumnDefinitions);
            Assert.Equal(0, Grid.GetColumn(quality));

            search.Text = "synthetic no match";
            await SettleAsync(window);
            Assert.True(window.FindControl<TextBlock>("NoMatchesText")!.IsVisible);

            search.Text = string.Empty;
            await SettleAsync(window);
            Assert.Same(initial, tabs.SelectedItem);

            localization.SetLanguage(UiLanguage.German);
            search.Text = "bildqualitat";
            await SettleAsync(window);
            Assert.Same(capture, tabs.SelectedItem);
            Assert.True(quality.IsVisible);
            Assert.False(format.IsVisible);

            search.Text = string.Empty;
            await SettleAsync(window);
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            tabs.SelectedItem = capture;
            await SelectRadioAsync(window, "ScreenshotFrozenOption");
            Assert.Equal(ScreenshotTiming.Frozen, settings.Settings.ScreenshotTiming);
            Assert.Single(export.ColumnDefinitions);
            Assert.Equal(1, Grid.GetRow(quality));
            await SelectRadioAsync(window, "ScreenshotLiveOption");
            Assert.Equal(ScreenshotTiming.Live, settings.Settings.ScreenshotTiming);
            await SelectRadioAsync(window, "ScreenshotFrozenOption");

            var scroll = Assert.IsType<ScrollViewer>(capture.Content);
            var qualityHint = window.FindControl<TextBlock>("ScreenshotQualityHint")!;
            var formats = new[]
            {
                ("ScreenshotPngOption", ScreenshotFormat.Png, "settings.capture.quality.png"),
                ("ScreenshotJpegOption", ScreenshotFormat.Jpeg, "settings.capture.quality.jpeg"),
                ("ScreenshotWebPOption", ScreenshotFormat.WebP, "settings.capture.quality.webp")
            };
            var firstCheck = format.GetVisualDescendants().OfType<Border>().First(b => b.Name == "CaptureCheck");
            Assert.NotNull(firstCheck.Transitions);
            foreach (var (name, value, _) in formats)
            {
                await SelectRadioAsync(window, name);
                AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
                Assert.Equal(value, settings.Settings.ScreenshotFormat);
                var active = window.FindControl<RadioButton>(name)!.GetVisualDescendants().OfType<Border>()
                    .Single(b => b.Name == "CaptureCheck");
                var visible = format.GetVisualDescendants().OfType<Border>().Where(b => b.Name == "CaptureCheck" && b.Opacity > 0);
                Assert.Same(active, Assert.Single(visible));
                Assert.Equal(1, active.Opacity);
            }
            settings.Settings.ReducePanelMotion = true;
            foreach (var (name, value, hint) in formats)
            {
                var option = window.FindControl<RadioButton>(name)!;
                var position = option.TranslatePoint(default, scroll);
                Assert.NotNull(position);
                Assert.InRange(position.Value.X + option.Bounds.Width, 0, scroll.Bounds.Width);
                await SelectRadioAsync(window, name);
                Assert.Equal(value, settings.Settings.ScreenshotFormat);
                Assert.Equal(localization[hint], qualityHint.Text);
                var marks = format.GetVisualDescendants().OfType<Border>().Where(b => b.Name == "CaptureCheck");
                Assert.All(marks, mark => Assert.Null(mark.Transitions));
                Assert.Single(marks, mark => mark.Opacity == 1);
            }
            var qualitySlider = window.FindControl<Slider>("ScreenshotQualitySlider")!;
            qualitySlider.SetCurrentValue(RangeBase.ValueProperty, 71);
            window.FindControl<Slider>("RecordingSecondsSlider")!.SetCurrentValue(RangeBase.ValueProperty, 12);
            await SelectRadioAsync(window, "RecordGifOption");
            Assert.True(settings.Settings.RecordGif);
            Assert.True(qualitySlider.IsVisible);
            Assert.Equal(localization["settings.capture.quality.webp.gif"], qualityHint.Text);
            await SelectRadioAsync(window, "ScreenshotPngOption");
            Assert.False(qualitySlider.IsVisible);
            Assert.Equal(localization["settings.capture.quality.png.gif"], qualityHint.Text);
            await SelectRadioAsync(window, "RecordWebPOption");
            Assert.False(settings.Settings.RecordGif);
            Assert.True(qualitySlider.IsVisible);
            Assert.Equal(localization["settings.capture.quality.png"], qualityHint.Text);
            await SelectRadioAsync(window, "ScreenshotWebPOption");
            await SelectRadioAsync(window, "RecordGifOption");

            var model = Assert.IsType<SettingsViewModel>(window.DataContext);
            var folderLabel = window.FindControl<TextBlock>("ScreenshotFolderLabel")!;
            var askFolder = window.FindControl<Button>("AskForScreenshotFolderButton")!;
            var rememberFolder = window.FindControl<Button>("RememberScreenshotFolderButton")!;
            Assert.False(rememberFolder.IsVisible);
            Assert.Equal(localization["settings.capture.folder.default"], folderLabel.Text);
            var folder = Path.Combine(AppDataPaths.Root, "synthetic capture folder");
            model.SetScreenshotFolder(folder);
            Assert.False(rememberFolder.IsVisible);
            Assert.Equal(folder, folderLabel.Text);
            askFolder.Command!.Execute(null);
            Assert.False(askFolder.IsVisible);
            Assert.True(rememberFolder.IsVisible);
            Assert.True(settings.Settings.AskWhereToSave);
            Assert.Empty(settings.Settings.ScreenshotFolder);
            Assert.Equal(localization["settings.capture.folder.ask"], folderLabel.Text);
            model.SetScreenshotFolder(folder);
            Assert.False(settings.Settings.AskWhereToSave);
            Assert.Equal(folder, folderLabel.Text);
            askFolder.Command!.Execute(null);
            rememberFolder.Command!.Execute(null);
            Assert.False(settings.Settings.AskWhereToSave);
            Assert.Empty(settings.Settings.ScreenshotFolder);
            Assert.False(rememberFolder.IsVisible);
            Assert.Equal(localization["settings.capture.folder.default"], folderLabel.Text);
            askFolder.Command!.Execute(null);

            await settings.SaveAsync(token);
            await using var reloaded = new SettingsService();
            Assert.Equal(ScreenshotTiming.Frozen, reloaded.Settings.ScreenshotTiming);
            Assert.Equal(ScreenshotFormat.WebP, reloaded.Settings.ScreenshotFormat);
            Assert.Equal(71, reloaded.Settings.ScreenshotQuality);
            Assert.Equal(12, reloaded.Settings.RecordingSeconds);
            Assert.True(reloaded.Settings.AskWhereToSave);
            Assert.True(reloaded.Settings.RecordGif);
            Assert.Empty(reloaded.Settings.ScreenshotFolder);
        });

    /// <summary>Loads an older profile and restores the new defaults without discarding its prior custom path.</summary>
    [Fact]
    public void CaptureProfileDefaultsToWebPAndKeepsAnExistingCustomFolder()
    {
        const string olderProfile = """
            {"ScreenshotFolder":"synthetic-folder","RecordingSeconds":16}
            """;
        var settings = Assert.IsType<AppSettings>(JsonSerializer.Deserialize(olderProfile, AppJson.SettingsType));
        Assert.Equal("synthetic-folder", settings.ScreenshotFolder);
        Assert.Equal(16, settings.RecordingSeconds);
        Assert.False(settings.RecordGif);
        Assert.False(settings.RecordMp4);
        Assert.False(settings.AskWhereToSave);

        settings.RecordGif = true;
        settings.RecordMp4 = true;
        Assert.False(settings.RecordGif);
        settings.RecordGif = true;
        Assert.False(settings.RecordMp4);
        settings.RecordMp4 = true;
        settings.AskWhereToSave = true;
        settings.ResetToDefaults();
        Assert.False(settings.RecordGif);
        Assert.False(settings.RecordMp4);
        Assert.False(settings.AskWhereToSave);
        Assert.Empty(settings.ScreenshotFolder);
    }

    /// <summary>Opens the real settings XAML in headless mode with an isolated synthetic settings profile.</summary>
    /// <param name="test">Scenario to run before closing the settings window and flushing the profile.</param>
    /// <param name="animationClock">Optional controlled clock for the window's animations.</param>
    /// <param name="isolatedSettingsPath">Optional unused settings path owned by this scenario.</param>
    /// <param name="budget">Optional render budget for recording the guide with the real scene clocks.</param>
    private static async Task WithSettingsAsync(
        Func<SettingsWindow, SettingsService, LocalizationService, CancellationToken, Task> test,
        HeadlessAnimationClock? animationClock = null, string? isolatedSettingsPath = null, TimeSpan? budget = null)
    {
        var session = HeadlessTestHost.For<PanelInteractionTests.PanelApplication>();
        using var timeout = new CancellationTokenSource(budget ?? TimeSpan.FromSeconds(10));
        // The dispatcher must keep pumping while a timed-out operation closes the window and flushes settings.
        await session.Dispatch<bool>(async () =>
        {
            Assert.Equal(Environment.GetEnvironmentVariable("CLIPBOARDPAL_DATA_DIR"), AppDataPaths.Root);
            var settingsPath = isolatedSettingsPath ?? AppDataPaths.SettingsFile;
            var previous = File.Exists(settingsPath) ? await File.ReadAllBytesAsync(settingsPath) : null;
            try
            {
                var app = Assert.IsAssignableFrom<App>(Application.Current);
                var localization = new LocalizationService();
                var platform = new SettingsPlatform();
                await using var settings = new SettingsService(settingsPath);
                if (isolatedSettingsPath is null)
                {
                    settings.Settings.ResetToDefaults();
                }
                app.ApplyTheme(settings.Settings.Theme);
                app.ReduceMotion = settings.Settings.ReducePanelMotion;
                settings.Settings.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(AppSettings.ReducePanelMotion))
                    {
                        app.ReduceMotion = settings.Settings.ReducePanelMotion;
                    }
                    if (e.PropertyName == nameof(AppSettings.Theme))
                    {
                        app.ApplyTheme(settings.Settings.Theme);
                    }
                };
                // These scenarios only use profile settings. History commands are outside the fixture.
                var model = new SettingsViewModel(
                    settingsService: settings,
                    main: null!,
                    autostart: platform,
                    hotkeys: platform,
                    l10n: localization,
                    updates: platform,
                    ocr: platform);
                var window = new SettingsWindow(model);
                try
                {
                    animationClock?.Attach(window);
                    window.Show();
                    await SettleAsync(window);
                    await test(window, settings, localization, timeout.Token);
                }
                finally
                {
                    if (window.IsVisible)
                    {
                        window.Close();
                    }
                }
            }
            finally
            {
                if (previous is null)
                {
                    File.Delete(settingsPath);
                }
                else
                {
                    await File.WriteAllBytesAsync(settingsPath, previous);
                }
            }

            return true;
        }, CancellationToken.None);
    }

    /// <summary>Selects a radio option using the real keyboard input handler and waits for binding to settle.</summary>
    /// <param name="window">Settings window hosting the option and receiving synthetic keyboard input</param>
    /// <param name="name">Control name of the radio option to select</param>
    private static async Task SelectRadioAsync(SettingsWindow window, string name)
    {
        await SettleAsync(window);
        var radio = window.FindControl<RadioButton>(name)!;
        Assert.True(radio.Focus());
        window.KeyPress(
            key: Key.Space,
            modifiers: RawInputModifiers.None,
            physicalKey: PhysicalKey.Space,
            keySymbol: null);
        window.KeyRelease(
            key: Key.Space,
            modifiers: RawInputModifiers.None,
            physicalKey: PhysicalKey.Space,
            keySymbol: null);
        await SettleAsync(window);
        Assert.True(radio.IsChecked);
    }

    /// <summary>Waits for the dispatcher to deliver bindings and updates the headless layout.</summary>
    /// <param name="window">Headless window whose controls need updated layout</param>
    private static async Task SettleAsync(Window window) =>
        await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);

    private sealed class SettingsPlatform : IAutostartService, IGlobalHotkeyService, IUpdateService, IOcrService
    {
        public bool IsEnabled { get; private set; }
        public bool IsInstalled => false;
        public bool PanelVisible { get; set; }
        public bool AnyModifierDown => false;
        public long InputSequence => 0;

        public event Action? HotkeyPressed { add { } remove { } }
        public event Action? ScreenshotHotkeyPressed { add { } remove { } }
        public event Action<int>? QuickSlotPressed { add { } remove { } }
        public event Action<bool>? QuickChordChanged { add { } remove { } }
        public event Action? QuickModeCycle { add { } remove { } }
        public event Action? QuickModeCommit { add { } remove { } }
        public event Action<int, int>? MousePressed { add { } remove { } }

        /// <summary>Records the login-start value without touching the host.</summary>
        /// <param name="enabled">Login-start preference to record in the fixture</param>
        public void SetEnabled(bool enabled) => IsEnabled = enabled;

        /// <summary>Compares fixture shortcuts without initializing a native keyboard hook.</summary>
        /// <param name="first">Shortcut to compare with the second binding</param>
        /// <param name="second">Shortcut to compare with the first binding</param>
        /// <returns>True if the two shortcut specifications are equal</returns>
        public bool AreEquivalent(HotkeySpec first, HotkeySpec second) => first == second;

        /// <summary>Rejects native keyboard capture in the headless fixture.</summary>
        /// <param name="onCaptured">Callback supplied for a captured shortcut</param>
        public void BeginCapture(Action<HotkeySpec?> onCaptured) => throw new NotSupportedException();

        /// <summary>Leaves keyboard state untouched because the fixture has no native capture.</summary>
        public void EndCapture() { }

        /// <summary>Leaves keyboard state untouched because the fixture has no global hook.</summary>
        public void RecheckChord() { }

        /// <summary>Completes without releasing native resources because the fixture owns none.</summary>
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        /// <summary>Rejects update requests in the headless fixture.</summary>
        /// <param name="cancellationToken">Cancellation token supplied for the update check</param>
        public Task<UpdateCheck> CheckAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        /// <summary>Rejects release installation in the headless fixture.</summary>
        /// <param name="update">Update selected for installation</param>
        /// <param name="progress">Optional observer of installation progress</param>
        /// <param name="cancellationToken">Cancellation token supplied for the requested installation</param>
        public Task InstallAsync(UpdateCheck update, IProgress<int>? progress, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        /// <summary>Rejects opening the release page from the headless fixture.</summary>
        /// <param name="update">Release whose page was requested</param>
        public void OpenReleasePage(UpdateCheck update) => throw new NotSupportedException();

        /// <summary>Rejects starting an OCR backend from the headless fixture.</summary>
        /// <param name="path">Image path supplied for recognition</param>
        /// <param name="cancellationToken">Cancellation token supplied for recognition</param>
        public Task<OcrResult> RecognizeAsync(string path, CancellationToken cancellationToken) => throw new NotSupportedException();

        /// <summary>Emulates a late successful completion after a pending probe was asked to stop.</summary>
        /// <param name="cancellationToken">Cancellation token whose signal releases the late-success fixture</param>
        /// <returns>A ready synthetic OCR engine reported after cancellation</returns>
        public async Task<IReadOnlyList<OcrEngineStatus>> ProbeAsync(CancellationToken cancellationToken)
        {
            var closing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var registration = cancellationToken.Register(() => closing.TrySetResult());
            await closing.Task.WaitAsync(TimeSpan.FromSeconds(3));
            return [new OcrEngineStatus("synthetic", true, null)];
        }
    }
}
