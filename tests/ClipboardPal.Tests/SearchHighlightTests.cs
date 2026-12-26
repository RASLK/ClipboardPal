using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Core.ViewModels;

namespace ClipboardPal.Tests;

public sealed partial class SearchTests
{
    /// <summary>Maps case and keyboard-layout matches to the differently trimmed card and preview.</summary>
    [Theory]
    [InlineData("token", false, true)]
    [InlineData("token", true, false)]
    [InlineData("ещлут", true, true)]
    public Task HighlightRangesUseTheEffectiveCaseAndKeyboardLayout(string query, bool caseSensitive, bool matchesUppercase)
    {
        var item = new ClipItem { Type = ClipItemType.Text, Title = "pre TOKEN", Text = "\r\nprefix TOKEN token" };
        var settings = new AppSettings { SearchCaseSensitive = caseSensitive };
        return WithSpaceSearchAsync([item], settings, async (model, platform, token) =>
        {
            model.SearchText = query;
            await PublishCurrentSearchAsync(model, platform, token);

            var clip = Assert.Single(model.FilteredItems);
            Assert.Equal(item.Id, clip.Id);
            var highlights = Assert.IsType<SearchHighlights>(model.Highlights);
            var title = highlights.For(clip, SearchHighlightField.Title, clip.DisplayTitle);
            var card = highlights.For(clip, SearchHighlightField.Card, clip.PreviewText);
            var preview = highlights.For(clip, SearchHighlightField.Preview, clip.Text);
            if (matchesUppercase)
            {
                Assert.Equal(new SearchHighlightRange(4, 5), Assert.Single(title));
                Assert.Equal(new SearchHighlightRange[] { new(7, 5), new(13, 5) }, card);
                Assert.Equal(new SearchHighlightRange[] { new(9, 5), new(15, 5) }, preview);
            }
            else
            {
                Assert.Empty(title);
                Assert.Equal(new SearchHighlightRange(13, 5), Assert.Single(card));
                Assert.Equal(new SearchHighlightRange(15, 5), Assert.Single(preview));
            }
        });
    }

    /// <summary>Colors only the visible app and OCR sources even when other fields contain the same terms.</summary>
    [Fact]
    public async Task QualifierHighlightsFollowTheirVisibleSource()
    {
        var store = new HistoryStore();
        var image = new ClipItem
        {
            Type = ClipItemType.Image, ImagePath = store.NewImagePath(),
            SourceApp = "Sample Browser", OcrText = "\r\nfound MARKER"
        };
        var text = new ClipItem
        {
            Type = ClipItemType.Text, SourceApp = "Sample Browser", Title = "Sample Browser",
            Text = "BROWSER marker", FullImageOcrText = "hidden marker"
        };
        try
        {
            await File.WriteAllBytesAsync(image.ImagePath, [1]);
            await WithSpaceSearchAsync([image, text], new AppSettings(), async (model, platform, token) =>
            {
                model.SearchText = "app:browser ocr:marker";
                await PublishCurrentSearchAsync(model, platform, token);

                Assert.Equal(2, model.FilteredItems.Count);
                var imageClip = Assert.Single(model.FilteredItems, clip => clip.Id == image.Id);
                var textClip = Assert.Single(model.FilteredItems, clip => clip.Id == text.Id);
                var highlights = Assert.IsType<SearchHighlights>(model.Highlights);
                Assert.Equal(new SearchHighlightRange(7, 7),
                    Assert.Single(highlights.For(imageClip, SearchHighlightField.Title, imageClip.DisplayTitle)));
                Assert.Equal(new SearchHighlightRange(6, 6),
                    Assert.Single(highlights.For(imageClip, SearchHighlightField.Card, imageClip.PreviewText)));
                Assert.Empty(highlights.For(imageClip, SearchHighlightField.Preview, imageClip.OcrText));
                Assert.Empty(highlights.For(textClip, SearchHighlightField.Title, textClip.DisplayTitle));
                Assert.Empty(highlights.For(textClip, SearchHighlightField.Card, textClip.PreviewText));
                Assert.Empty(highlights.For(textClip, SearchHighlightField.Preview, textClip.Text));

                model.SearchText = "app:sample app:browser app:brow app:ple ocr:marker";
                await PublishCurrentSearchAsync(model, platform, token);
                var combined = Assert.IsType<SearchHighlights>(model.Highlights);
                Assert.Equal(new SearchHighlightRange(6, 6),
                    Assert.Single(combined.For(imageClip, SearchHighlightField.Card, imageClip.PreviewText)));
                Assert.Empty(combined.For(textClip, SearchHighlightField.Title, textClip.DisplayTitle));
            });
        }
        finally
        {
            HistoryStore.DeleteImage(image);
        }
    }

    /// <summary>Runs anchors and lookaround against the full source before mapping the match to the card.</summary>
    [Fact]
    public Task RegexHighlightsPreserveAnchorsAndLookaroundOnTheOriginalText()
    {
        var item = new ClipItem { Type = ClipItemType.Text, Text = "\r\nitem item" };
        return WithSpaceSearchAsync([item], new AppSettings { SearchUseRegex = true }, async (model, platform, token) =>
        {
            model.SearchText = @"\Aitem";
            await PublishCurrentSearchAsync(model, platform, token);
            Assert.False(model.SearchHasError);
            Assert.Empty(model.FilteredItems);

            model.SearchText = @"(?<=\A\r\n)item(?= item\z)";
            await PublishCurrentSearchAsync(model, platform, token);

            var clip = Assert.Single(model.FilteredItems);
            var highlights = Assert.IsType<SearchHighlights>(model.Highlights);
            Assert.Equal(new SearchHighlightRange(0, 4),
                Assert.Single(highlights.For(clip, SearchHighlightField.Card, clip.PreviewText)));
            Assert.Equal(new SearchHighlightRange(2, 4),
                Assert.Single(highlights.For(clip, SearchHighlightField.Preview, clip.Text)));
        });
    }

    /// <summary>Keeps only the first regex match in the first logical source even when two fields share a string.</summary>
    [Fact]
    public Task RegexHighlightsUseTheFirstMatchInTheFirstMatchingSource()
    {
        var item = new ClipItem { Type = ClipItemType.Text, Text = "item item" };
        return WithSpaceSearchAsync([item], new AppSettings { SearchUseRegex = true }, async (model, platform, token) =>
        {
            var clip = Assert.Single(model.FilteredItems);
            clip.Title = clip.Text;
            Assert.Same(clip.Text, clip.DisplayTitle);

            model.SearchText = "item";
            await PublishCurrentSearchAsync(model, platform, token);

            Assert.Same(clip, Assert.Single(model.FilteredItems));
            var highlights = Assert.IsType<SearchHighlights>(model.Highlights);
            Assert.Equal(new SearchHighlightRange(0, 4),
                Assert.Single(highlights.For(clip, SearchHighlightField.Card, clip.PreviewText)));
            Assert.Equal(new SearchHighlightRange(0, 4),
                Assert.Single(highlights.For(clip, SearchHighlightField.Preview, clip.Text)));
            Assert.Empty(highlights.For(clip, SearchHighlightField.Title, clip.DisplayTitle));
        });
    }

    /// <summary>Accepts a zero-width regex match without coloring text or looking for later nonempty matches.</summary>
    [Theory]
    [InlineData("(?=item)")]
    [InlineData("(?=item)|item")]
    public Task AZeroWidthFirstRegexMatchHasNoHighlight(string query)
    {
        var item = new ClipItem { Type = ClipItemType.Text, Text = "item item" };
        return WithSpaceSearchAsync([item], new AppSettings { SearchUseRegex = true }, async (model, platform, token) =>
        {
            model.SearchText = query;
            await PublishCurrentSearchAsync(model, platform, token);

            Assert.False(model.SearchHasError);
            var clip = Assert.Single(model.FilteredItems);
            Assert.Empty(model.Highlights?.For(clip, SearchHighlightField.Card, clip.PreviewText) ?? []);
            Assert.Empty(model.Highlights?.For(clip, SearchHighlightField.Preview, clip.Text) ?? []);
        });
    }

    /// <summary>Checks every slot at the maximum UI result limit, with identical membership and order in both modes.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task HighlightPreferenceKeepsAllResultsInOrder(bool regex)
    {
        var items = Enumerable.Range(0, 1000).Select(i => new ClipItem
        {
            Type = ClipItemType.Text, Title = "marker", Text = $"marker {i}"
        }).ToArray();
        var settings = new AppSettings
        {
            PopupItemLimit = items.Length, MaxHistoryItems = items.Length, SearchUseRegex = regex
        };
        return WithSpaceSearchAsync(items, settings, async (model, platform, token) =>
        {
            model.SearchText = regex ? @"\Amarker" : "marker";
            await PublishCurrentSearchAsync(model, platform, token);
            Assert.False(model.SearchHasError);
            Assert.Equal(items.Length, model.FilteredItems.Count);
            var matches = Assert.IsType<SearchHighlights>(model.Highlights);
            var ids = model.FilteredItems.Select(i => i.Id).ToArray();
            foreach (var clip in model.FilteredItems)
            {
                Assert.Single(matches.For(clip, SearchHighlightField.Card, clip.PreviewText));
                Assert.Single(matches.For(clip, SearchHighlightField.Preview, clip.Text));
                Assert.Equal(!regex, matches.For(clip, SearchHighlightField.Title, clip.DisplayTitle).Count == 1);
            }

            settings.HighlightSearchMatches = false;
            await PublishCurrentSearchAsync(model, platform, token);
            Assert.Null(model.Highlights);
            Assert.Equal(ids, model.FilteredItems.Select(i => i.Id));
            settings.HighlightSearchMatches = true;
            await PublishCurrentSearchAsync(model, platform, token);
            Assert.Equal(ids, model.FilteredItems.Select(i => i.Id));
            var last = model.FilteredItems[^1];
            Assert.Single(Assert.IsType<SearchHighlights>(model.Highlights)
                .For(last, SearchHighlightField.Preview, last.Text));
        });
    }

    /// <summary>A pasted query longer than the preview still marks its entire visible portion.</summary>
    [Fact]
    public Task LongLiteralCoversTheVisiblePrefix()
    {
        var text = new string('x', 16_385);
        var item = new ClipItem { Type = ClipItemType.Text, Text = text };
        return WithSpaceSearchAsync([item], new AppSettings(), async (model, platform, token) =>
        {
            model.SearchText = text;
            await PublishCurrentSearchAsync(model, platform, token);
            var clip = Assert.Single(model.FilteredItems);
            var highlights = Assert.IsType<SearchHighlights>(model.Highlights);
            Assert.Equal(new SearchHighlightRange(0, 16_384),
                Assert.Single(highlights.For(clip, SearchHighlightField.Preview, text[..16_384] + "…")));
            Assert.Equal(new SearchHighlightRange(0, clip.PreviewText.Length),
                Assert.Single(highlights.For(clip, SearchHighlightField.Card, clip.PreviewText)));
        });
    }

    /// <summary>Clips literal and regex matches to the real characters in both visible prefixes.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task HighlightRangesStopAtCardAndPreviewTruncation(bool regex)
    {
        const int previewLimit = 16_384;
        var text = "mark" + new string('-', previewLimit - 6) + "marker";
        var item = new ClipItem { Type = ClipItemType.Text, Text = text };
        var settings = new AppSettings { SearchUseRegex = regex, PreviewLength = 2 };
        return WithSpaceSearchAsync([item], settings, async (model, platform, token) =>
        {
            model.SearchText = regex ? @"\Amark" : "mark";
            await PublishCurrentSearchAsync(model, platform, token);

            var clip = Assert.Single(model.FilteredItems);
            Assert.Equal("ma", clip.PreviewText);
            var cardHighlights = Assert.IsType<SearchHighlights>(model.Highlights);
            Assert.Equal(new SearchHighlightRange(0, 2),
                Assert.Single(cardHighlights.For(clip, SearchHighlightField.Card, clip.PreviewText)));

            model.SearchText = regex ? @"marker\z" : "marker";
            await PublishCurrentSearchAsync(model, platform, token);

            Assert.Same(clip, Assert.Single(model.FilteredItems));
            var previewHighlights = Assert.IsType<SearchHighlights>(model.Highlights);
            Assert.Empty(previewHighlights.For(clip, SearchHighlightField.Card, clip.PreviewText));
            Assert.Equal(new SearchHighlightRange(previewLimit - 2, 2),
                Assert.Single(previewHighlights.For(clip, SearchHighlightField.Preview, text[..previewLimit] + "…")));
        });
    }

    /// <summary>Caps each field independently and returns the first sixteen disjoint ranges in order.</summary>
    [Fact]
    public Task LiteralHighlightsAreLimitedToSixteenRangesPerField()
    {
        var text = string.Join(" ", Enumerable.Repeat("x", 20));
        var item = new ClipItem { Type = ClipItemType.Text, Title = text, Text = text };
        return WithSpaceSearchAsync([item], new AppSettings(), async (model, platform, token) =>
        {
            model.SearchText = "x";
            await PublishCurrentSearchAsync(model, platform, token);

            var clip = Assert.Single(model.FilteredItems);
            var highlights = Assert.IsType<SearchHighlights>(model.Highlights);
            var expected = Enumerable.Range(0, 16).Select(index => new SearchHighlightRange(index * 2, 1));
            Assert.Equal(expected, highlights.For(clip, SearchHighlightField.Title, clip.DisplayTitle));
            Assert.Equal(expected, highlights.For(clip, SearchHighlightField.Card, clip.PreviewText));
            Assert.Equal(expected, highlights.For(clip, SearchHighlightField.Preview, clip.Text));
        });
    }

    /// <summary>Refreshes highlights for the selected card and blocks a hidden panel's queued completion.</summary>
    [Fact]
    public Task HighlightGenerationChangesEvenWhenTheSelectedCardStaysTheSame()
    {
        var item = new ClipItem { Type = ClipItemType.Text, Text = "first second" };
        return WithSpaceSearchAsync([item], new AppSettings(), async (model, platform, token) =>
        {
            model.SearchText = "first";
            await PublishCurrentSearchAsync(model, platform, token);

            var clip = Assert.Single(model.FilteredItems);
            model.SelectItem(clip);
            var first = Assert.IsType<SearchHighlights>(model.Highlights);
            Assert.Equal(new SearchHighlightRange(0, 5),
                Assert.Single(first.For(clip, SearchHighlightField.Card, clip.PreviewText)));

            model.SearchText = "second";
            Assert.Null(model.Highlights);
            await PublishCurrentSearchAsync(model, platform, token);

            Assert.Same(clip, model.SelectedClip);
            var second = Assert.IsType<SearchHighlights>(model.Highlights);
            Assert.Equal(new SearchHighlightRange(6, 6),
                Assert.Single(second.For(clip, SearchHighlightField.Card, clip.PreviewText)));

            model.SearchText = string.Empty;
            await PublishCurrentSearchAsync(model, platform, token);
            Assert.Null(model.Highlights);
            Assert.Same(clip, Assert.Single(model.FilteredItems));

            model.SearchText = "first";
            await PublishCurrentSearchAsync(model, platform, token);
            Assert.NotNull(model.Highlights);

            model.SuspendSearchForPanelHide();
            Assert.Null(model.Highlights);
            Assert.Same(clip, Assert.Single(model.FilteredItems));

            model.PrepareSearchForPanelOpen(rememberCardPosition: false);
            model.SearchText = "second";
            var pending = await platform.Posts.Reader.ReadAsync(token);
            model.SuspendSearchForPanelHide();
            pending();

            Assert.Same(clip, Assert.Single(model.FilteredItems));
            Assert.Null(model.Highlights);
        });
    }

    /// <summary>Rejects recycled clips and mismatched displayed text even when the previous result ID is reused.</summary>
    [Fact]
    public Task HighlightRangesRequireTheCapturedClipAndDisplayedText()
    {
        var item = new ClipItem { Type = ClipItemType.Text, Text = "find this" };
        return WithSpaceSearchAsync([item], new AppSettings(), async (model, platform, token) =>
        {
            model.SearchText = "find";
            await PublishCurrentSearchAsync(model, platform, token);

            var clip = Assert.Single(model.FilteredItems);
            var highlights = Assert.IsType<SearchHighlights>(model.Highlights);
            Assert.Equal(new SearchHighlightRange(0, 4),
                Assert.Single(highlights.For(clip, SearchHighlightField.Card, clip.PreviewText)));

            var recycled = new ClipItem { Id = clip.Id, Type = ClipItemType.Text, Text = clip.Text };
            Assert.Empty(highlights.For(recycled, SearchHighlightField.Card, recycled.PreviewText));
            Assert.Empty(highlights.For(clip, SearchHighlightField.Card, "lost this"));
        });
    }
}
