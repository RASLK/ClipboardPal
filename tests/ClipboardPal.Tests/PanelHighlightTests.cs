using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Core.ViewModels;
using SkiaSharp;

namespace ClipboardPal.Tests;

public sealed partial class PanelInteractionTests
{
    /// <summary>Checks actual rendered pixels while the same selected clip survives edits and layout changes.</summary>
    [Theory]
    [InlineData(PanelViewMode.Cards, ThemeKind.Light)]
    [InlineData(PanelViewMode.Rows, ThemeKind.Dark)]
    [InlineData(PanelViewMode.Preview, ThemeKind.NewYear)]
    public Task HighlightedPanelRetainsSelectionAndRepaints(PanelViewMode mode, ThemeKind theme) =>
        WithPanelAsync([new ClipItem { Title = "Alpha and Beta", Text = "\r\nAlpha and Beta" }],
            async (window, model, settings, platform, token) =>
            {
                var app = Assert.IsAssignableFrom<App>(Application.Current);
                app.ApplyTheme(theme);
                window.RequestedThemeVariant = theme == ThemeKind.Light ? ThemeVariant.Light : ThemeVariant.Dark;
                settings.PanelViewMode = mode;
                var item = Assert.Single(model.FilteredItems);
                model.SelectItem(item);
                model.SearchText = "Alpha";
                await model.AwaitSearchAsync(token);
                await SettleCapturedPanelAsync(window, token);
                var fields = window.GetVisualDescendants().OfType<SearchHitTextBlock>()
                    .Where(block => block.IsEffectivelyVisible && ReferenceEquals(block.HighlightClip, item))
                    .ToArray();
                var body = Assert.Single(fields, block => block.Field == SearchHighlightField.Card);
                Assert.Contains(fields, block => block.Field == SearchHighlightField.Title);
                if (mode == PanelViewMode.Preview)
                {
                    Assert.Contains(fields, block => block.Field == SearchHighlightField.Preview);
                }
                var bounds = body.Bounds;
                foreach (var block in fields)
                {
                    Assert.Same(model.Highlights, block.Highlights);
                    Assert.NotNull(block.HitBrush);
                    Assert.NotEmpty(HighlightPixels(block));
                }
                var first = HighlightPixels(body);
                model.SearchText = "Beta";
                await model.AwaitSearchAsync(token);
                await SettleCapturedPanelAsync(window, token);
                Assert.Same(item, model.SelectedClip);
                Assert.Same(item, body.HighlightClip);
                Assert.Equal(bounds, body.Bounds);
                var next = HighlightPixels(body);
                Assert.NotEmpty(next);
                Assert.True(first.Max(p => p.X) < next.Min(p => p.X));
                if (mode == PanelViewMode.Preview)
                {
                    var preview = window.FindControl<SearchHitTextBlock>("PreviewText")!;
                    Assert.Same(item, preview.HighlightClip);
                    Assert.Same(model.Highlights, preview.Highlights);
                    Assert.Equal(12, Assert.Single(preview.Highlights!.For(item, preview.Field, preview.Text)).Start);
                }
                model.SearchText = string.Empty;
                await model.AwaitSearchAsync(token);
                await SettleLayoutAsync(window);
                Assert.Null(body.Highlights);
                Assert.Empty(HighlightPixels(body));
                Assert.Equal(bounds, body.Bounds);
                Assert.Empty(platform.CopiedText);
                window.HidePanel();
                Assert.Null(window.FindControl<SearchHitTextBlock>("PreviewText")!.HighlightClip);
            });

    /// <summary>Exercises fallback scripts and a right-to-left run inside a left-to-right text field.</summary>
    [Theory]
    [InlineData("Первый", "второй", false)]
    [InlineData("検索", "履歴", false)]
    [InlineData("记录", "查找", false)]
    [InlineData("שלום", "עולם", true)]
    public Task HighlightPositionsFollowVisualRunOrder(string first, string last, bool reversed) =>
        WithPanelAsync([new ClipItem { Text = $"Test  {first}    {last}  end" }],
            async (window, model, _, _, token) =>
            {
                var clip = Assert.Single(model.FilteredItems);
                var block = new SearchHitTextBlock
                {
                    Text = clip.Text,
                    Field = SearchHighlightField.Card,
                    HighlightClip = clip,
                    HitBrush = Brushes.Blue,
                    Foreground = Brushes.Black,
                    FontSize = 16
                };
                var size = new Size(460, 38);
                block.Measure(size);
                block.Arrange(new Rect(size));

                /// <summary>Compares the real layout against the next search on the same source object.</summary>
                async Task<List<PixelPoint>> PixelsForAsync(string term)
                {
                    model.SearchText = term;
                    await model.AwaitSearchAsync(token);
                    await SettleLayoutAsync(window);
                    Assert.Same(clip, Assert.Single(model.FilteredItems));
                    block.Highlights = model.Highlights;
                    var pixels = HighlightPixels(block);
                    Assert.NotEmpty(pixels);
                    return pixels;
                }

                var a = await PixelsForAsync(first);
                var b = await PixelsForAsync(last);
                var left = reversed ? b : a;
                var right = reversed ? a : b;
                Assert.True(left.Max(p => p.X) < right.Min(p => p.X));
            });

    /// <summary>Ensures a hidden suffix never colors an ellipsis and wrapped ranges stay inside the text box.</summary>
    [Fact]
    public Task HighlightPixelsRespectTrimmingWrappingAndPadding() =>
        WithPanelAsync([new ClipItem { Text = "A long sentence with several words followed by a final sample" }],
            async (window, model, _, _, token) =>
            {
                var item = Assert.Single(model.FilteredItems);
                model.SearchText = "sample";
                await model.AwaitSearchAsync(token);
                await SettleLayoutAsync(window);
                var block = new SearchHitTextBlock
                {
                    Text = item.Text,
                    Field = SearchHighlightField.Card,
                    Highlights = model.Highlights,
                    HighlightClip = item,
                    HitBrush = Brushes.Blue,
                    Foreground = Brushes.Black,
                    Padding = new Thickness(4.5, 6, 8, 9),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    TextWrapping = TextWrapping.NoWrap,
                    FontSize = 14
                };
                var size = new Size(138, 155);
                block.Measure(size);
                block.Arrange(new Rect(size));
                Assert.NotNull(block.Highlights);
                Assert.Empty(HighlightPixels(block));
                block.TextWrapping = TextWrapping.Wrap;
                block.Measure(size);
                block.Arrange(new Rect(size));
                var marked = HighlightPixels(block);
                Assert.NotEmpty(marked);
                Assert.All(marked, p =>
                {
                    Assert.InRange(p.X, 4, 129);
                    Assert.InRange(p.Y, 24, 145);
                });
            });

    /// <summary>Compares the real Skia output of a block with its identical layout and the highlight brush removed.</summary>
    private static List<PixelPoint> HighlightPixels(SearchHitTextBlock block)
    {
        var brush = block.HitBrush;
        using var on = RenderSearchField(block);
        try
        {
            block.SetCurrentValue(SearchHitTextBlock.HitBrushProperty, null);
            using var off = RenderSearchField(block);
            var pixels = new List<PixelPoint>();
            for (var y = 0; y < on.Height; y++)
            {
                for (var x = 0; x < on.Width; x++)
                {
                    if (on.GetPixel(x, y) != off.GetPixel(x, y))
                    {
                        pixels.Add(new PixelPoint(x, y));
                    }
                }
            }
            return pixels;
        }
        finally
        {
            block.SetCurrentValue(SearchHitTextBlock.HitBrushProperty, brush);
        }
    }

    /// <summary>Renders only the control, excluding background motion and the search caret from comparisons.</summary>
    private static SKBitmap RenderSearchField(Control field)
    {
        var size = new PixelSize((int)Math.Ceiling(field.Bounds.Width), (int)Math.Ceiling(field.Bounds.Height));
        using var target = new RenderTargetBitmap(size);
        target.Render(field);
        using var stream = new MemoryStream();
        target.Save(stream);
        return SKBitmap.Decode(stream.ToArray());
    }

    /// <summary>Saves a synthetic example of the selected queue and the current search when requested.</summary>
    [Fact]
    public async Task RenderNamedQueueAndSearchDocumentation()
    {
        var folder = Environment.GetEnvironmentVariable("CLIPBOARDPAL_WORKFLOW_CAPTURE_DIR");
        if (string.IsNullOrEmpty(folder))
        {
            return;
        }

        var localization = new LocalizationService();
        localization.SetLanguage(UiLanguage.Russian);
        ClipItem[] cards =
        [
            new() { Title = "Release checklist", Text = "Run the release tests\nVerify the installer\nPublish the notes", SourceApp = "Notes" },
            new() { Title = "Build command", Text = "dotnet build -c Release", SourceApp = "Terminal" },
            new() { Title = "Release notes", Text = "The new release supports named queues and highlights search results.", SourceApp = "Editor" }
        ];
        var previousTimes = RelativeTimeConverter.Localize;
        try
        {
            RelativeTimeConverter.Localize = key => localization[key];
            await WithPanelAsync(cards, async (window, model, settings, _, token) =>
            {
                window.Width = 1180;
                window.Height = 316;
                var app = Assert.IsAssignableFrom<App>(Application.Current);
                app.ApplyTheme(ThemeKind.Dark);
                window.RequestedThemeVariant = ThemeVariant.Dark;
                settings.PanelViewMode = PanelViewMode.Preview;
                var ordered = new ClipList(Guid.NewGuid(), "Build", ClipListKind.Queue, cards.Select(c => c.Id).ToArray());
                Assert.True(model.OpenNamedQueue(ordered));
                model.SearchText = "release";
                await model.AwaitSearchAsync(token);
                model.SelectIndex(0);
                await SettleCapturedPanelAsync(window, token);
                Assert.Equal(3, model.FilteredItems.Count);
                File.WriteAllBytes(Path.Combine(folder, "queue-search.ru.png"), CapturePanelFrame(window));
            }, localization: localization);
        }
        finally
        {
            RelativeTimeConverter.Localize = previousTimes;
        }
    }
}
