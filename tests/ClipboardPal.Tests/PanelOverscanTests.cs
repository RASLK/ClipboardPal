using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace ClipboardPal.Tests;

public sealed partial class PanelInteractionTests
{
    /// <summary>
    /// Alternates card cache lengths on one window and checks identity after clearing and scrolling to both ends
    /// </summary>
    [Fact]
    public Task PanelOverscanKeepsResultsAndScrollTargetsStable()
    {
        var path = Environment.GetEnvironmentVariable("CLIPBOARDPAL_OVERSCAN_DIR");
        var extended = !string.IsNullOrEmpty(path);
        return WithPanelAsync(SampleCards(extended ? 10_000 : 200), async (window, model, _, platform, token) =>
        {
            var cards = window.GetControl<ItemsControl>("ClipsList");
            var list = Assert.Single(cards.GetVisualDescendants().OfType<VirtualizingStackPanel>());
            var configured = list.CacheLength;
            var page = model.FilteredItems.ToArray();
            Assert.True(page.Length > cards.GetRealizedContainers().Count());
            var search = SearchBox(window);
            var samples = new List<string> { "pair,turn,cache,containers,clear_ms,end_ms" };

            for (var pair = 0; pair < (extended ? 101 : 1); pair++)
            {
                for (var turn = 0; turn < 2; turn++)
                {
                    // Reverse the order every pair so one policy cannot repeatedly benefit from a warm tree.
                    window.HidePanel();
                    list.CacheLength = (pair + turn) % 2 == 0 ? 0.10 : configured;
                    window.ShowPanel();
                    await SettleLayoutAsync(window);
                    Assert.Same(list, Assert.Single(cards.GetVisualDescendants().OfType<VirtualizingStackPanel>()));
                    // A cache change affects the next viewport update. Prime both boundaries before measuring.
                    cards.ScrollIntoView(page.Length - 1);
                    await SettleLayoutAsync(window);
                    cards.ScrollIntoView(0);
                    await SettleLayoutAsync(window);
                    window.KeyTextInput("synthetic 001");
                    await model.AwaitSearchAsync(token);
                    await SettleLayoutAsync(window);
                    Assert.Equal("synthetic 001", Assert.Single(model.FilteredItems).Text);
                    search.SelectAll();

                    var started = Stopwatch.GetTimestamp();
                    Press(window, Key.Back, PhysicalKey.Backspace);
                    await model.AwaitSearchAsync(token);
                    await SettleLayoutAsync(window);
                    using var restored = window.CaptureRenderedFrame();
                    var clear = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                    Assert.NotNull(restored);
                    Assert.Equal(page, model.FilteredItems.ToArray());
                    Assert.Same(page[0], cards.ContainerFromIndex(0)?.DataContext);
                    int containers = cards.GetRealizedContainers().Count();

                    started = Stopwatch.GetTimestamp();
                    cards.ScrollIntoView(page.Length - 1);
                    await SettleLayoutAsync(window);
                    using var end = window.CaptureRenderedFrame();
                    var scroll = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                    Assert.NotNull(end);
                    Assert.Same(page[^1], cards.ContainerFromIndex(page.Length - 1)?.DataContext);
                    cards.ScrollIntoView(0);
                    await SettleLayoutAsync(window);
                    Assert.Same(page[0], cards.ContainerFromIndex(0)?.DataContext);
                    Assert.True(search.IsFocused);

                    if (pair > 0)
                    {
                        samples.Add(FormattableString.Invariant(
                            $"{pair},{turn},{list.CacheLength:F2},{containers},{clear:F3},{scroll:F3}"));
                    }
                }
            }

            Assert.Empty(platform.CopiedText);
            Assert.Equal(0, platform.PasteCount);
            if (extended)
            {
                await File.WriteAllLinesAsync(Path.Combine(path!, "overscan.csv"), samples, token);
            }
        }, budget: extended ? TimeSpan.FromMinutes(4) : null);
    }
}
