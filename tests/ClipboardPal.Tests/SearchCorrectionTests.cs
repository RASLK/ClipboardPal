using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Core.ViewModels;

namespace ClipboardPal.Tests;

public sealed partial class SearchTests
{
    /// <summary>A full correction budget on image OCR cannot truncate exact results or count excluded entries.</summary>
    [Fact]
    public async Task CorrectionBudgetAppliesOnlyToEligibleCurrentImageOcr()
    {
        var imagePath = new HistoryStore().NewImagePath();
        var start = DateTime.Now;
        var block = new string('a', 16_384);
        var images = Enumerable.Range(0, 257).Select(i => new ClipItem
        {
            Type = ClipItemType.Image, ImagePath = imagePath, CreatedAt = start.AddSeconds(-i),
            OcrText = i == 256 ? "release" : block, SourceApp = i == 256 ? "Selected" : "Other"
        }).ToArray();
        try
        {
            await File.WriteAllBytesAsync(imagePath, [1]);
            await WithSpaceSearchAsync(images, new AppSettings { SuggestSearchCorrections = true },
                async (model, platform, token) =>
                {
                    Assert.Equal(257, model.Items.Count);
                    Assert.Equal(images[^1].Id, model.Items[^1].Id);
                    model.SearchText = "relaese";
                    await PublishCurrentSearchAsync(model, platform, token);
                    Assert.False(model.SearchHasError);
                    Assert.Null(model.Correction);
                    model.SearchText = "release";
                    await PublishCurrentSearchAsync(model, platform, token);
                    Assert.Equal(images[^1].Id, Assert.Single(model.FilteredItems).Id);
                    model.SearchText = "app:Selected relaese";
                    await PublishCurrentSearchAsync(model, platform, token);
                    Assert.Equal("release", model.Correction?.Word);
                    Assert.True(model.AcceptCorrection(model.Correction));
                    await PublishCurrentSearchAsync(model, platform, token);
                    Assert.Equal(images[^1].Id, Assert.Single(model.FilteredItems).Id);
                });
        }
        finally
        {
            HistoryStore.DeleteImage(images[0]);
        }
    }

    /// <summary>Check the fast ASCII rejection against the platform comparison for every Russian keyboard letter.</summary>
    [Fact]
    public void RussianKeyboardPrefixesCannotEqualAnAsciiCodeUnit()
    {
        var ascii = new string(Enumerable.Range(0, 128).Select(x => (char)x).ToArray());
        foreach (var letter in Enumerable.Range('А', 'я' - 'А' + 1).Select(c => (char)c).Append('Ё').Append('ё'))
        {
            Assert.False(ascii.Contains(letter.ToString(), StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>Long ASCII fields may precede the matching non-ASCII suffix in the same or another field.</summary>
    [Theory]
    [InlineData("x", "Ч")]
    [InlineData("Ч", "x")]
    [InlineData("`", "Ё")]
    [InlineData("play", "ЗДФН")]
    [InlineData("ПРИВЕТ", "Ghbdtn")]
    public Task CorrectionSearchRetainsLayoutMatchesAfterAnAsciiPrefix(string query, string suffix)
    {
        var prefix = new string('b', 2048);
        var match = new ClipItem { Text = prefix, OcrText = prefix + suffix };
        var other = new ClipItem { Text = prefix + " plane", OcrText = prefix };
        return WithSpaceSearchAsync([match, other], new AppSettings { SuggestSearchCorrections = true },
            async (model, platform, token) =>
            {
                model.SearchText = "ocr:" + query + " " + query;
                await PublishCurrentSearchAsync(model, platform, token);
                Assert.Equal(match.Id, Assert.Single(model.FilteredItems).Id);
                Assert.Null(model.Correction);
            });
    }

    /// <summary>Title fallbacks, previous OCR and titles copied by link enrichment cannot supply local words.</summary>
    [Theory]
    [InlineData(null, "release", "relaese", null)]
    [InlineData("release", "release", "relaese", null)]
    [InlineData("release", "page", "relaese", "release")]
    [InlineData(null, null, "txet", null)]
    [InlineData(null, null, "browesr", null)]
    [InlineData(null, null, "jouranl", null)]
    public Task CorrectionIgnoresGeneratedTitlesAndPriorOcr(string? title, string? preview, string query, string? expected)
    {
        var item = new ClipItem
        {
            Type = ClipItemType.Text, Text = "body", Title = title, LinkPreviewTitle = preview,
            FullImageOcrText = "journal", SourceApp = query == "browesr" ? "browser" : null
        };
        return WithSpaceSearchAsync([item], new AppSettings { SuggestSearchCorrections = true },
            async (model, platform, token) =>
            {
                model.SearchText = query;
                await PublishCurrentSearchAsync(model, platform, token);
                Assert.Empty(model.FilteredItems);
                Assert.Equal(expected, model.Correction?.Word);
            });
    }

    /// <summary>Only a replacement retaining the exact spaces around the free word should be offered.</summary>
    [Fact]
    public Task CorrectionRequiresLiteralOuterWhitespace()
    {
        var item = new ClipItem { Text = "release then\trelease  now" };
        return WithSpaceSearchAsync([item], new AppSettings { SuggestSearchCorrections = true },
            async (model, platform, token) =>
            {
                model.SearchText = " relaese  ";
                await PublishCurrentSearchAsync(model, platform, token);
                Assert.Null(model.Correction);
                model.SearchText = "\trelaese  ";
                await PublishCurrentSearchAsync(model, platform, token);
                Assert.True(model.AcceptCorrection(model.Correction));
                await PublishCurrentSearchAsync(model, platform, token);
                Assert.Equal("\trelease  ", model.SearchText);
                Assert.Equal(item.Id, Assert.Single(model.FilteredItems).Id);
            });
    }

    /// <summary>A corrected search replaces just the free word, preserving a saved literal rule inside a regex profile.</summary>
    [Fact]
    public Task CorrectionRetainsQuotedQualifiersAndSavedModes()
    {
        var settings = new AppSettings { SearchUseRegex = true, SearchCaseSensitive = true, SuggestSearchCorrections = true };
        var match = new ClipItem { Text = "Release now", SourceApp = "Team Docs" };
        var other = new ClipItem { Text = "Release next", SourceApp = "Elsewhere" };
        return WithSpaceSearchAsync([match, other], settings, async (model, platform, token) =>
        {
            var rule = model.CaptureSavedSearch() with
            {
                Text = "app:\"Team Docs\"   relaese   type:text", UseRegex = false, CaseSensitive = false
            };
            Assert.True(model.ApplySavedSearch(rule));
            await PublishCurrentSearchAsync(model, platform, token);
            Assert.Empty(model.FilteredItems);
            Assert.Equal(rule, model.CaptureSavedSearch());
            var suggestion = Assert.IsType<SearchCorrection>(model.Correction);
            Assert.Equal("Release", suggestion.Word);
            Assert.True(model.AcceptCorrection(suggestion));
            Assert.False(model.AcceptCorrection(suggestion));
            await PublishCurrentSearchAsync(model, platform, token);
            Assert.Equal(rule with { Text = "app:\"Team Docs\"   Release   type:text" }, model.CaptureSavedSearch());
            Assert.Equal(match.Id, Assert.Single(model.FilteredItems).Id);
            Assert.NotNull(model.Highlights);
            Assert.True(settings.SearchUseRegex);
            Assert.True(settings.SearchCaseSensitive);
        });
    }

    /// <summary>Excluded sources, filtered-out clips and foreign list members cannot supply a suggestion.</summary>
    [Fact]
    public Task CorrectionUsesOnlyTheActiveSearchScope()
    {
        var settings = new AppSettings
        {
            HideExcludedAppHistory = true, ExcludedApps = "Blocked", SuggestSearchCorrections = true
        };
        var allowed = new ClipItem { Text = "journal", SourceApp = "Allowed" };
        var hidden = new ClipItem { Text = "release", SourceApp = "Blocked" };
        var other = new ClipItem { Text = "project", SourceApp = "Other" };
        var removed = new ClipItem { Text = "archive", IsInTrash = true, TrashedAt = DateTime.Now };
        return WithSpaceSearchAsync([allowed, hidden, other, removed], settings, async (model, platform, token) =>
        {
            foreach (var query in new[] { "releasx", "archivx", "app:Other jouranl", "type:image jouranl", "pinned:true jouranl" })
            {
                model.SearchText = query;
                await PublishCurrentSearchAsync(model, platform, token);
                Assert.Null(model.Correction);
            }
            model.SearchSource = "Other";
            model.SearchText = "jouranl";
            await PublishCurrentSearchAsync(model, platform, token);
            Assert.Null(model.Correction);
            model.SearchSource = null;
            model.SearchPinnedOnly = true;
            await PublishCurrentSearchAsync(model, platform, token);
            Assert.Null(model.Correction);
            model.SearchPinnedOnly = false;
            Assert.True(model.OpenCollection(new ClipList(Guid.NewGuid(), "Group", ClipListKind.Collection, [allowed.Id])));
            model.SearchText = "projecx";
            await PublishCurrentSearchAsync(model, platform, token);
            Assert.Null(model.Correction);
            model.SearchText = "jouranl";
            await PublishCurrentSearchAsync(model, platform, token);
            Assert.Equal("journal", model.Correction?.Word);
            var prior = model.Correction;

            model.Space = PanelSpace.Trash;
            Assert.False(model.AcceptCorrection(prior));
            model.SearchText = "archivx";
            await PublishCurrentSearchAsync(model, platform, token);
            Assert.Equal("archive", model.Correction?.Word);
            model.SuspendSearchForPanelHide();
            Assert.Null(model.Correction);
        });
    }

    /// <summary>Queue order remains authoritative. No nearby word is substituted or pasted implicitly.</summary>
    [Fact]
    public Task CorrectionPreservesBothQueueOrdersAndNeverReplacesAnExactHit()
    {
        var a = new ClipItem { Text = "release alpha", IsQueued = true };
        var b = new ClipItem { Text = "release beta", IsQueued = true };
        var exact = new ClipItem { Text = "relaese" };
        var settings = new AppSettings { SuggestSearchCorrections = true };
        return WithSpaceSearchAsync([a, b, exact], settings, async (model, platform, token) =>
        {
            model.SearchText = "relaese";
            await PublishCurrentSearchAsync(model, platform, token);
            Assert.Equal(exact.Id, Assert.Single(model.FilteredItems).Id);
            Assert.Null(model.Correction);

            model.Space = PanelSpace.Queue;
            await PublishCurrentSearchAsync(model, platform, token);
            var original = model.FilteredItems.Select(c => c.Id).ToArray();
            Assert.Equal(2, original.Length);
            var named = new ClipList(Guid.NewGuid(), "Test", ClipListKind.Queue, original.Reverse().ToArray());
            foreach (var order in new[] { original, named.ItemIds.ToArray() })
            {
                model.SearchText = "relaese";
                await PublishCurrentSearchAsync(model, platform, token);
                Assert.Empty(model.FilteredItems);
                Assert.Null(model.SelectedOrFirst());
                Assert.True(model.AcceptCorrection(model.Correction));
                await PublishCurrentSearchAsync(model, platform, token);
                Assert.Equal(order, model.FilteredItems.Select(c => c.Id));
                if (!model.IsNamedQueueSpace)
                {
                    Assert.True(model.OpenNamedQueue(named));
                    await PublishCurrentSearchAsync(model, platform, token);
                }
            }
        });
    }

    /// <summary>Late results, hidden panels, regexes, short tokens and disabled preferences expose no old correction.</summary>
    [Fact]
    public Task CorrectionIsOptInAndOwnedByTheCurrentGeneration()
    {
        var settings = new AppSettings();
        return WithSpaceSearchAsync([new ClipItem { Text = "project" }], settings, async (model, platform, token) =>
        {
            model.SearchText = "projecx";
            await PublishCurrentSearchAsync(model, platform, token);
            Assert.Null(model.Correction);
            settings.SuggestSearchCorrections = true;
            await PublishCurrentSearchAsync(model, platform, token);
            var old = Assert.IsType<SearchCorrection>(model.Correction);
            model.SearchText = "projecc";
            Assert.Null(model.Correction);
            var delayed = await platform.Posts.Reader.ReadAsync(token);
            model.SearchText = "project";
            delayed();
            await PublishCurrentSearchAsync(model, platform, token);
            Assert.Null(model.Correction);
            Assert.False(model.AcceptCorrection(old));
            Assert.Single(model.FilteredItems);
            foreach (var query in new[] { "projecx extra", "ocr:projecx", "app:projecx", "p", "\\app:projecx" })
            {
                model.SearchText = query;
                await PublishCurrentSearchAsync(model, platform, token);
                Assert.Null(model.Correction);
            }

            model.UseRegex = true;
            model.SearchText = "projecx";
            await PublishCurrentSearchAsync(model, platform, token);
            Assert.Null(model.Correction);
            model.UseRegex = false;
            await PublishCurrentSearchAsync(model, platform, token);
            Assert.False(model.AcceptCorrection(old));
            var current = Assert.IsType<SearchCorrection>(model.Correction);
            settings.SuggestSearchCorrections = false;
            Assert.False(model.AcceptCorrection(current));
            await PublishCurrentSearchAsync(model, platform, token);
            Assert.Null(model.Correction);
        });
    }
}
