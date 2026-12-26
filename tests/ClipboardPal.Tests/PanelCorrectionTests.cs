using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;

namespace ClipboardPal.Tests;

public sealed partial class PanelInteractionTests
{
    /// <summary>Only the correction button changes the query. Neither Enter on empty results nor acceptance pastes.</summary>
    [Theory]
    [InlineData(320, 200, false)]
    [InlineData(480, 316, true)]
    [InlineData(1080, 316, false)]
    public Task CorrectionButtonRunsAnotherSearchWithoutPasting(int width, int height, bool keyboard)
    {
        var samples = SampleCards(2);
        samples[0].Text = "Release checklist";
        return WithPanelAsync(samples, async (window, model, settings, platform, token) =>
        {
            window.Width = width;
            window.Height = height;
            settings.SuggestSearchCorrections = true;
            await SettleLayoutAsync(window);
            var button = window.FindControl<Button>("CorrectionButton")!;
            window.KeyTextInput("relaese");
            await model.AwaitSearchAsync(token);
            await SettleLayoutAsync(window);
            Assert.True(button.IsEffectivelyVisible);
            Assert.Empty(model.FilteredItems);
            Assert.Contains("Release", AutomationProperties.GetName(button));
            var origin = button.TranslatePoint(default, window)!.Value;
            Assert.True(origin.X >= 0 && origin.Y >= 0);
            Assert.True(origin.X + button.Bounds.Width <= window.Bounds.Width);
            Assert.True(origin.Y + button.Bounds.Height <= window.Bounds.Height);
            Press(window, Key.Enter, PhysicalKey.Enter);
            await SettleLayoutAsync(window);
            Assert.Equal("relaese", model.SearchText);
            Assert.True(window.IsPanelOnScreen);
            if (keyboard)
            {
                Assert.True(button.Focus(NavigationMethod.Tab));
                Press(window, Key.Enter, PhysicalKey.Enter);
            }
            else
            {
                var center = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
                window.MouseMove(center);
                window.MouseDown(center, MouseButton.Left);
                window.MouseUp(center, MouseButton.Left);
            }
            await model.AwaitSearchAsync(token);
            await SettleLayoutAsync(window);
            Assert.Equal("Release", model.SearchText);
            Assert.Equal("Release", SearchBox(window).Text);
            Assert.Equal("Release".Length, SearchBox(window).CaretIndex);
            Assert.True(SearchBox(window).IsFocused);
            Assert.False(button.IsEffectivelyVisible);
            Assert.Equal(samples[0].Id, Assert.Single(model.FilteredItems).Id);
            Assert.NotNull(model.Highlights);
            Assert.True(window.IsPanelOnScreen);
            Press(window, Key.Left, PhysicalKey.ArrowLeft);
            Assert.Equal("Releas".Length, SearchBox(window).CaretIndex);
            window.KeyTextInput("X");
            await model.AwaitSearchAsync(token);
            Assert.Equal("ReleasXe", model.SearchText);
            Assert.Empty(platform.CopiedText);
            Assert.Equal(0, platform.PasteCount);
        });
    }

    /// <summary>Measures misses with and without suggestions and checks a correction available only on the last card.</summary>
    [Fact]
    public Task CorrectionSearchTimingOnSyntheticHistory()
    {
        var folder = Environment.GetEnvironmentVariable("CLIPBOARDPAL_CORRECTION_SAMPLE_DIR");
        var extended = !string.IsNullOrEmpty(folder);
        var samples = SampleCards(extended ? 10_000 : 35);
        samples[^1].Text = "release";
        var recognized = new string('a', 1024);
        var original = new string('b', 1024) + " mark";
        foreach (var clip in samples)
        {
            clip.OcrText = recognized;
            clip.FullImageOcrText = original;
        }
        return WithPanelAsync(samples, async (window, model, settings, platform, token) =>
        {
            Assert.Equal(samples.Length, model.Items.Count);
            Assert.Equal(samples[^1].Id, model.Items[^1].Id);
            Assert.All(model.Items, clip => Assert.Equal(original, clip.FullImageOcrText));
            var results = new List<string> { "scenario,enabled,count,p50_ms,p95_ms,max_ms" };
            foreach (var (scenario, query) in new[]
            {
                ("short", "x"), ("missing", "zzzzzzzz"), ("last", "releasx"),
                ("ocr_excludes", "ocr:absent releasx"), ("ocr_includes", "ocr:mark releasx")
            })
            {
                List<double>[] elapsed = [[], []];
                for (var pair = 0; pair < (extended ? 100 : 1); pair++)
                {
                    for (var turn = 0; turn < 2; turn++)
                    {
                        var enabled = (pair + turn) % 2;
                        window.HidePanel();
                        settings.SuggestSearchCorrections = enabled == 1;
                        window.ShowPanel();
                        await SettleLayoutAsync(window);
                        Assert.True(SearchBox(window).IsFocused);
                        Assert.Equal(string.Empty, model.SearchText);
                        var start = Stopwatch.GetTimestamp();
                        window.KeyTextInput(query);
                        await model.AwaitSearchAsync(token);
                        await SettleLayoutAsync(window);
                        using var frame = window.CaptureRenderedFrame();
                        elapsed[enabled].Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                        Assert.NotNull(frame);
                        Assert.Empty(model.FilteredItems);
                        var expected = enabled == 1 && scenario is "last" or "ocr_includes" ? "release" : null;
                        Assert.Equal(expected, model.Correction?.Word);
                        Assert.Equal(expected is not null, window.FindControl<Button>("CorrectionButton")!.IsEffectivelyVisible);
                    }
                }
                results.Add(PanelLatency(scenario + ",0", elapsed[0]));
                results.Add(PanelLatency(scenario + ",1", elapsed[1]));
            }
            Assert.Empty(platform.CopiedText);
            Assert.Equal(0, platform.PasteCount);
            if (extended)
            {
                await File.WriteAllLinesAsync(Path.Combine(folder!, "corrections.csv"), results, token);
            }
        }, budget: extended ? TimeSpan.FromMinutes(3) : null);
    }
}
