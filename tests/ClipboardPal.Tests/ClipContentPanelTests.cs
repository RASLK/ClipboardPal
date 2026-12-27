using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.VisualTree;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Core.ViewModels;

namespace ClipboardPal.Tests;

public sealed partial class PanelInteractionTests
{
    /// <summary>Preview must immediately describe the first capture just like its recycled card header.</summary>
    [Theory]
    [InlineData("https://example.test/guide", "type.link")]
    [InlineData("dotnet build", "type.code")]
    [InlineData("#Fa3", "type.color")]
    [InlineData("plain", "type.text")]
    public Task ClipContentFirstCaptureHasOneKindAcrossThePanel(string text, string typeKey) =>
        WithPanelAsync([], async (window, model, settings, platform, token) =>
        {
            settings.PanelViewMode = PanelViewMode.Preview;
            settings.FetchLinkPreview = false;
            settings.ClipboardMonitoringEnabled = true;
            await SettleLayoutAsync(window);
            var clip = new ClipItem { Type = ClipItemType.Text, Text = text, Hash = "synthetic-first" };
            model.AddCaptured(clip);
            await model.AwaitSearchAsync(token);
            await SettleLayoutAsync(window);
            Assert.Same(clip, Assert.Single(model.FilteredItems));
            var label = model.Loc[typeKey];
            Assert.Equal(text, window.GetControl<TextBlock>("PreviewText").Text);
            Assert.Equal(label, window.GetControl<TextBlock>("PreviewType").Text);
            Assert.Empty(platform.CopiedText);
        });

    /// <summary>Admission must never turn a supplied metadata URL into a preview request.</summary>
    [Fact]
    public Task ClipContentOnlyDetectedUrlsCanRequestOptedInMetadata() =>
        WithPanelAsync([], async (window, model, settings, platform, _) =>
        {
            var requests = new List<string>();
            platform.PreviewRequested = requests.Add;
            settings.ClipboardMonitoringEnabled = true;
            settings.FetchLinkPreview = false;
            model.AddCaptured(new ClipItem { Text = "https://example.test/disabled", Hash = "disabled" });
            Assert.Empty(requests);
            settings.FetchLinkPreview = true;
            model.AddCaptured(new ClipItem { Text = "plain", LinkUrl = "https://example.test/ignored", Hash = "ignored" });
            Assert.Empty(requests);
            model.AddCaptured(new ClipItem { Text = "See https://example.test/detected.", Hash = "detected" });
            await SettleLayoutAsync(window);
            Assert.Equal("https://example.test/detected", Assert.Single(requests));
            Assert.Equal(3, model.Items.Count);
        });

    /// <summary>One header changes role even when two recycled cards share their source text.</summary>
    [Fact]
    public Task ClipContentOneHeaderFollowsReusedTextLinkAndImage() =>
        WithPanelAsync([new ClipItem { Text = "#abc" }], async (window, _, _, _, _) =>
        {
            var content = Assert.Single(window.GetVisualDescendants().OfType<ClipContentPanel>());
            var button = Assert.Single(content.GetVisualDescendants().OfType<Button>(),
                item => item.Classes.Contains("clip-kind-select"));
            var glyph = Assert.Single(button.GetVisualDescendants().OfType<ThemeGlyph>());
            var label = Assert.Single(button.GetVisualDescendants().OfType<TextBlock>(),
                item => item.Classes.Contains("type-label"));
            Assert.Equal(GlyphRole.ClipColor, glyph.Role);
            Assert.NotNull(content.SwatchBrush);
            var original = content.DataContext;
            foreach (var (clip, role, name) in new[]
            {
                (new ClipItem { Text = "#abc", LinkUrl = "https://example.test" }, GlyphRole.ClipLink, "Link"),
                (new ClipItem { Text = "#abc", Type = ClipItemType.Image }, GlyphRole.ClipImage, "Image"),
                (new ClipItem { Text = "dotnet test" }, GlyphRole.ClipCode, "Code"),
                (new ClipItem { Text = "plain" }, GlyphRole.ClipText, "Text")
            })
            {
                content.DataContext = clip;
                await SettleLayoutAsync(window);
                Assert.Equal(role, glyph.Role);
                Assert.Equal(name, label.Text);
                Assert.Null(content.SwatchBrush);
            }
            content.DataContext = original;
            await SettleLayoutAsync(window);
            Assert.Equal(GlyphRole.ClipColor, glyph.Role);
            Assert.NotNull(content.SwatchBrush);
        });

    /// <summary>Places the swatch and source text inside the visible card in each supported layout.</summary>
    [Theory]
    [InlineData(PanelViewMode.Cards, PanelDock.Bottom)]
    [InlineData(PanelViewMode.Cards, PanelDock.Left)]
    [InlineData(PanelViewMode.Rows, PanelDock.Left)]
    [InlineData(PanelViewMode.Preview, PanelDock.Left)]
    public Task ClipContentPreviewsRespectCardGeometry(PanelViewMode mode, PanelDock dock) =>
        WithPanelAsync(
            [new ClipItem { Text = "#D89C74", SourceApp = "Palette" },
             new ClipItem { Text = "dotnet test\n-c Release", SourceApp = "Terminal" }],
            async (window, _, settings, _, _) =>
            {
                window.HidePanel();
                settings.PanelDock = dock;
                settings.PanelViewMode = mode;
                window.ShowPanel();
                await SettleLayoutAsync(window);
                var panels = window.GetVisualDescendants().OfType<ClipContentPanel>().ToArray();
                var color = Assert.Single(panels, panel => panel.Classes.Contains("color"));
                var code = Assert.Single(panels, panel => panel.Classes.Contains("code"));
                var swatch = Assert.Single(color.GetVisualDescendants().OfType<Border>(),
                    border => border.Classes.Contains("color-swatch"));
                var hex = CardPreview(color);
                var snippet = CardPreview(code);
                Assert.True(swatch.IsEffectivelyVisible);
                Assert.Equal(Color.FromRgb(216, 156, 116), Assert.IsType<ImmutableSolidColorBrush>(swatch.Background).Color);
                Assert.True(swatch.Bounds.Height >= 16);
                Assert.True(swatch.TranslatePoint(new Point(swatch.Bounds.Width, 0), hex)!.Value.X <= 0);
                Assert.Equal("#D89C74", hex.Text);
                Assert.Equal("dotnet test\n-c Release", snippet.Text);
                Assert.Contains("Menlo", snippet.FontFamily.ToString(), StringComparison.Ordinal);
                Assert.Null(code.SwatchBrush);
                AssertPositiveArea(snippet);

                foreach (var panel in panels)
                {
                    var footer = Assert.Single(panel.GetVisualDescendants().OfType<StackPanel>(),
                        stack => stack.Classes.Contains("card-actions"));
                    foreach (var button in footer.Children.OfType<Button>().Where(button => button.IsEffectivelyVisible))
                    {
                        AssertPositiveArea(button);
                        var center = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), panel);
                        Assert.True(new Rect(panel.Bounds.Size).Contains(center!.Value));
                    }
                }
            });

    /// <summary>Checks localized labels, active highlights and the separate selection and paste hit targets.</summary>
    [Fact]
    public Task ClipContentHeadingSelectsWithoutChangingWhatTheBodyPastes()
    {
        var localization = new LocalizationService();
        return WithPanelAsync(
            [new ClipItem { Text = "#aF0", SourceApp = "Palette" },
             new ClipItem { Text = "dotnet test\n-c Release", SourceApp = "Terminal" }],
            async (window, model, _, platform, token) =>
            {
                var panels = window.GetVisualDescendants().OfType<ClipContentPanel>().ToArray();
                var color = Assert.Single(panels, panel => panel.Classes.Contains("color"));
                var code = Assert.Single(panels, panel => panel.Classes.Contains("code"));
                var label = Assert.Single(code.GetVisualDescendants().OfType<TextBlock>(),
                    block => block.Classes.Contains("plain-kind-label"));
                Assert.Equal("Code", label.Text);
                localization.SetLanguage(UiLanguage.Russian);
                await SettleLayoutAsync(window);
                Assert.Equal("Код", label.Text);
                var badge = Assert.Single(color.GetVisualDescendants().OfType<Button>(),
                    button => button.Classes.Contains("clip-kind-select"));
                Assert.Equal("Выбрать карточку без вставки", ToolTip.GetTip(badge));

                model.SelectItem(Assert.Single(model.FilteredItems, item => item.Text == "dotnet test\n-c Release"));
                Click(badge);
                Assert.Equal("#aF0", model.SelectedClip?.Text);
                Assert.Empty(platform.CopiedText);
                Assert.Equal(0, platform.PasteCount);

                model.SearchText = "aF0";
                await model.AwaitSearchAsync(token);
                await SettleLayoutAsync(window);
                var panel = Assert.Single(window.GetVisualDescendants().OfType<ClipContentPanel>(), item => item.IsEffectivelyVisible);
                var hex = CardPreview(panel);
                Assert.NotEmpty(HighlightPixels(hex));
                Click(hex);
                await platform.PasteCompleted.WaitAsync(TimeSpan.FromSeconds(2), token);
                Assert.Equal("#aF0", Assert.Single(platform.CopiedText));

                /// <summary>Sends pointer input to the center of the actual rendered control.</summary>
                void Click(Control control)
                {
                    var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window);
                    window.MouseDown(point!.Value, MouseButton.Left);
                    window.MouseUp(point.Value, MouseButton.Left);
                }
            }, localization: localization);
    }

    /// <summary>Returns the actual search-aware body control used by a text card.</summary>
    private static SearchHitTextBlock CardPreview(ClipContentPanel panel) =>
        Assert.Single(panel.GetVisualDescendants().OfType<SearchHitTextBlock>(),
            block => block.Field == SearchHighlightField.Card && block.IsEffectivelyVisible);

    /// <summary>Checks that layout leaves a control a nonempty target.</summary>
    private static void AssertPositiveArea(Control control)
    {
        Assert.True(control.Bounds.Width > 0);
        Assert.True(control.Bounds.Height > 0);
    }
}
