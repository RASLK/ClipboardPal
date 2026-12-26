using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Platform;
using SkiaSharp;

namespace ClipboardPal.Tests;

[Collection("Feedback rendering")]
public sealed class BurstStripViewTests
{
    /// <summary>Selects individual samples and an inclusive range through pointer and keyboard input.</summary>
    [Fact]
    public Task SelectsFramesAndNormalizesRangeAtBothEdges() => WithOpenStripAsync(800, 600, async (window, view, frames, previews) =>
    {
        var loc = new LocalizationService();
        var markedFrames = new List<int>();
        var exports = new List<(int First, int Last, string Format, int Quality)>();
        view.SelectionChanged += markedFrames.Add;
        view.ExportRequested += () => exports.Add((view.FirstIndex, view.LastIndex, view.Format, view.Quality));
        view.Begin(loc, frames, selected: 1, format: "GIF", mp4Available: true, quality: 76, interrupted: false);
        await SettleLayoutAsync(window);
        var strip = view.GetControl<ScrollViewer>("FilmstripScroll");
        var samples = view.GetControl<StackPanel>("FrameStrip").Children.OfType<Button>().ToArray();
        var start = view.GetControl<Button>("StartHereButton");
        var end = view.GetControl<Button>("EndHereButton");
        var reset = view.GetControl<Button>("ResetRangeButton");
        var save = view.GetControl<Button>("ExportButton");
        var preview = view.GetControl<Image>("PreviewImage");
        Assert.Equal(frames.Length, samples.Length);
        Assert.Same(frames[1].Png, frames[2].Png);
        AssertTimeLabel(loc, samples[1], frames[1], 2, frames.Length);
        AssertTimeLabel(loc, samples[2], frames[2], 3, frames.Length);
        Assert.Equal((0, 14), (view.FirstIndex, view.LastIndex));
        var fullRange = view.GetControl<TextBlock>("RangeSummary").Text;

        view.SetPreview(1, previews[1]);
        view.FocusCurrent();
        Press(window, Key.Right, PhysicalKey.ArrowRight);
        Assert.Equal(2, view.SelectedIndex);
        Assert.Equal(AutomationProperties.GetName(samples[2]), view.GetControl<TextBlock>("FrameCaption").Text);
        view.SetPreview(2, previews[2]);
        Assert.Same(previews[2], preview.Source);
        await ClickAsync(window, start);
        Assert.Equal((2, 14), (view.FirstIndex, view.LastIndex));
        Assert.NotEqual(fullRange, view.GetControl<TextBlock>("RangeSummary").Text);

        await ClickAsync(window, samples[1]);
        await ActivateWithSpaceAsync(window, end);
        Assert.Equal((0, 1), (view.FirstIndex, view.LastIndex));

        view.FocusCurrent();
        Press(window, Key.Home, PhysicalKey.Home);
        Press(window, Key.Left, PhysicalKey.ArrowLeft);
        await SettleLayoutAsync(window);
        Assert.Equal(0, view.SelectedIndex);
        Assert.InRange(strip.Offset.X, 0, 3);
        Assert.False(end.IsEffectivelyEnabled);
        AssertHitTarget(window, samples[0]);

        Press(window, Key.End, PhysicalKey.End);
        Press(window, Key.Right, PhysicalKey.ArrowRight);
        await SettleLayoutAsync(window);
        Assert.Equal(14, view.SelectedIndex);
        Assert.True(strip.Offset.X > 0);
        Assert.False(start.IsEffectivelyEnabled);
        AssertHitTarget(window, samples[14]);

        Press(window, Key.Left, PhysicalKey.ArrowLeft);
        Assert.Equal(13, view.SelectedIndex);
        await ActivateWithSpaceAsync(window, start);
        Assert.Equal((13, 14), (view.FirstIndex, view.LastIndex));
        Assert.Equal(new[] { 2, 1, 0, 14, 13 }, markedFrames);
        Assert.Empty(exports);

        view.SetPreview(13, previews[13]);
        await ActivateWithSpaceAsync(window, save);
        Assert.Equal((13, 14, "GIF", 76), Assert.Single(exports));
        await ClickAsync(window, reset);
        Assert.Equal((0, 14), (view.FirstIndex, view.LastIndex));
        Assert.Equal(fullRange, view.GetControl<TextBlock>("RangeSummary").Text);
    });

    /// <summary>Blocks both actions until the current preview arrives and rejects late results after a preview error.</summary>
    [Fact]
    public Task PublicationRequiresTheCurrentPreviewAndStopsAfterAnError() => WithOpenStripAsync(800, 600, async (window, view, frames, previews) =>
    {
        var loc = new LocalizationService();
        var used = new List<int>();
        var exported = new List<int>();
        var backs = 0;
        view.UseFrameRequested += () => used.Add(view.SelectedIndex);
        view.ExportRequested += () => exported.Add(view.SelectedIndex);
        view.BackRequested += () => backs++;
        view.Begin(loc, frames, selected: 0, format: "WebP", mp4Available: true, quality: 80, interrupted: false);
        var use = view.GetControl<Button>("UseFrameButton");
        var save = view.GetControl<Button>("ExportButton");
        var preview = view.GetControl<Image>("PreviewImage");
        var status = view.GetControl<TextBlock>("PreviewStatus");
        var samples = view.GetControl<StackPanel>("FrameStrip").Children.OfType<Button>().ToArray();
        view.SetThumbnail(0, previews[0]);
        view.SetThumbnail(1, previews[1]);
        await SettleLayoutAsync(window);
        var firstThumbnail = Assert.Single(samples[0].GetVisualDescendants().OfType<Image>());
        var secondThumbnail = Assert.Single(samples[1].GetVisualDescendants().OfType<Image>());
        Assert.Same(previews[0], firstThumbnail.Source);
        Assert.Same(previews[1], secondThumbnail.Source);

        Assert.Equal(loc["shot.strip.loading"], status.Text);
        await AssertPublicationBlockedAsync(window, use, save);
        view.SetPreview(0, previews[0]);
        Assert.Same(previews[0], preview.Source);
        Assert.True(use.IsEffectivelyEnabled && save.IsEffectivelyEnabled);

        await ClickAsync(window, samples[1]);
        view.SetPreview(0, previews[0]);
        Assert.NotSame(previews[0], preview.Source);
        Assert.Equal(loc["shot.strip.loading"], status.Text);
        await AssertPublicationBlockedAsync(window, use, save);
        Assert.Empty(used);
        Assert.Empty(exported);

        view.SetPreview(1, previews[1]);
        Assert.Same(previews[1], preview.Source);
        await ClickAsync(window, use);
        await ClickAsync(window, save);
        Assert.Equal(1, Assert.Single(used));
        Assert.Equal(1, Assert.Single(exported));

        view.SetError();
        view.SetPreview(1, previews[1]);
        Assert.Null(preview.Source);
        Assert.Equal(loc["shot.strip.error"], status.Text);
        Assert.True(status.IsEffectivelyVisible);
        await AssertPublicationBlockedAsync(window, use, save);
        Assert.Single(used);
        Assert.Single(exported);
        await ClickAsync(window, view.GetControl<Button>("BackButton"));
        Assert.Equal(1, backs);

        view.End();
        Assert.Null(preview.Source);
        Assert.Null(firstThumbnail.Source);
        Assert.Null(secondThumbnail.Source);
        Assert.Empty(view.GetControl<StackPanel>("FrameStrip").Children);
        view.Begin(loc, frames, selected: 2, format: "GIF", mp4Available: true, quality: 80, interrupted: false);
        view.SetPreview(2, previews[2]);
        Assert.True(use.IsEffectivelyEnabled && save.IsEffectivelyEnabled);
        Assert.Same(previews[2], preview.Source);
    });

    /// <summary>Keeps a lone completed sample usable without offering an animation.</summary>
    [Fact]
    public Task AOneFrameStripCanUseTheStillButCannotExportAnAnimation() => WithOpenStripAsync(800, 600, async (window, view, frames, previews) =>
    {
        var loc = new LocalizationService();
        var used = 0;
        var exported = 0;
        view.UseFrameRequested += () => used++;
        view.ExportRequested += () => exported++;
        view.Begin(loc, frames[..1], selected: 0, format: "GIF", mp4Available: true, quality: 76, interrupted: true);
        view.SetPreview(0, previews[0]);
        var save = view.GetControl<Button>("ExportButton");
        Assert.False(save.IsEffectivelyEnabled);
        Assert.False(view.GetControl<Button>("StartHereButton").IsEffectivelyEnabled);
        Assert.False(view.GetControl<Button>("EndHereButton").IsEffectivelyEnabled);
        Assert.Equal(loc["shot.strip.oneFrame"], view.GetControl<TextBlock>("RangeSummary").Text);

        await ClickDisabledAsync(window, save);
        await ClickAsync(window, view.GetControl<Button>("UseFrameButton"));
        Assert.Equal(0, exported);
        Assert.Equal(1, used);
    });

    /// <summary>Keeps still selection available over the animation limit and explains an oversized preview separately.</summary>
    [Fact]
    public Task SizeLimitsBlockOnlyTheUnavailableActions() => WithOpenStripAsync(800, 600, async (window, view, frames, previews) =>
    {
        var loc = new LocalizationService();
        var used = new List<int>();
        var exported = 0;
        view.UseFrameRequested += () => used.Add(view.SelectedIndex);
        view.ExportRequested += () => exported++;
        view.Begin(loc, frames, selected: 1, format: "GIF", mp4Available: true, quality: 76, interrupted: false);
        view.SetPreview(1, previews[1]);
        var save = view.GetControl<Button>("ExportButton");
        var use = view.GetControl<Button>("UseFrameButton");
        var exportStatus = view.GetControl<TextBlock>("ExportStatus");
        var previewStatus = view.GetControl<TextBlock>("PreviewStatus");
        var image = view.GetControl<Image>("PreviewImage");

        Assert.True(save.IsEffectivelyEnabled);
        view.SetStillOnly();
        Assert.False(save.IsEffectivelyEnabled);
        Assert.True(exportStatus.IsEffectivelyVisible);
        Assert.Equal(loc["shot.strip.stillOnly"], exportStatus.Text);
        await ClickDisabledAsync(window, save);

        view.FocusCurrent();
        Press(window, Key.Right, PhysicalKey.ArrowRight);
        Assert.Equal(2, view.SelectedIndex);
        await AssertPublicationBlockedAsync(window, use, save);
        view.SetPreview(2, previews[2]);
        Assert.Same(previews[2], image.Source);
        Assert.False(save.IsEffectivelyEnabled);
        await ClickAsync(window, use);
        Assert.Equal(2, Assert.Single(used));

        view.SetError(tooLarge: true);
        view.SetPreview(2, previews[2]);
        Assert.Null(image.Source);
        Assert.False(exportStatus.IsEffectivelyVisible);
        Assert.True(previewStatus.IsEffectivelyVisible);
        Assert.Equal(loc["shot.strip.tooLarge"], previewStatus.Text);
        await AssertPublicationBlockedAsync(window, use, save);
        Assert.Single(used);
        Assert.Equal(0, exported);

        view.Begin(loc, frames, selected: 0, format: "GIF", mp4Available: true, quality: 76, interrupted: false);
        view.SetPreview(0, previews[0]);
        Assert.True(use.IsEffectivelyEnabled && save.IsEffectivelyEnabled);
        Assert.False(exportStatus.IsEffectivelyVisible || previewStatus.IsEffectivelyVisible);
    });

    /// <summary>Padding an odd size can block MP4 while GIF and WebP remain available without silent substitution.</summary>
    [Fact]
    public Task PaddedMp4LimitKeepsAnimationAndStillAvailable() => WithOpenStripAsync(800, 600, async (window, view, frames, previews) =>
    {
        var loc = new LocalizationService();
        view.Begin(loc, frames, 0, "MP4", true, 80, false);
        view.SetMp4SizeLimit();
        view.SetPreview(0, previews[0]);
        Assert.Equal("MP4", view.Format);
        Assert.False(view.GetControl<Button>("ExportButton").IsEffectivelyEnabled);
        Assert.True(view.GetControl<Button>("UseFrameButton").IsEffectivelyEnabled);
        Assert.Equal(loc["shot.strip.mp4Size"], view.GetControl<TextBlock>("Mp4Hint").Text);
        await ClickAsync(window, view.GetControl<Button>("GifButton"));
        Assert.True(view.GetControl<Button>("ExportButton").IsEffectivelyEnabled);
        Assert.False(view.GetControl<Button>("Mp4Button").IsEffectivelyEnabled);
    });

    /// <summary>Uses the chosen format and quality, and requires an explicit alternative when saved MP4 is unavailable.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task FormatAndQualityRespectMp4Availability(bool mp4Available) => WithOpenStripAsync(800, 600, async (window, view, frames, previews) =>
    {
        var loc = new LocalizationService();
        var formats = new List<string>();
        var requests = new List<(string Format, int Quality)>();
        view.FormatChanged += formats.Add;
        view.ExportRequested += () => requests.Add((view.Format, view.Quality));
        view.Begin(loc, frames, selected: 0, format: "MP4", mp4Available: mp4Available, quality: 73, interrupted: false);
        view.SetPreview(0, previews[0]);
        var webp = view.GetControl<RadioButton>("WebpButton");
        var gif = view.GetControl<RadioButton>("GifButton");
        var mp4 = view.GetControl<RadioButton>("Mp4Button");
        var mp4Hint = view.GetControl<TextBlock>("Mp4Hint");
        var quality = view.GetControl<Slider>("QualitySlider");
        var save = view.GetControl<Button>("ExportButton");

        Assert.Empty(formats);
        Assert.Equal("MP4", view.Format);
        Assert.True(mp4.IsChecked);
        Assert.Equal(mp4Available, mp4.IsEffectivelyEnabled);
        Assert.Equal(mp4Available, save.IsEffectivelyEnabled);
        if (!mp4Available)
        {
            Assert.True(mp4Hint.IsEffectivelyVisible);
            Assert.Equal(loc["shot.strip.mp4Unavailable"], mp4Hint.Text);
            await ClickDisabledAsync(window, save);
            Assert.Empty(requests);
        }

        await ClickAsync(window, webp);
        Assert.True(webp.IsChecked);
        Assert.False(mp4.IsChecked);
        Assert.Equal("WebP", view.Format);
        Assert.True(quality.IsEffectivelyVisible && quality.IsEffectivelyEnabled);
        Assert.Equal(73d, quality.Value);
        await BringIntoViewAsync(window, quality);
        quality.Focus();
        Assert.Same(quality, window.FocusManager?.GetFocusedElement());
        Press(window, Key.Right, PhysicalKey.ArrowRight);
        var adjusted = view.Quality;
        Assert.True(adjusted > 73);
        Assert.Equal(adjusted, (int)quality.Value);
        await ClickAsync(window, save);
        Assert.Equal(("WebP", adjusted), Assert.Single(requests));

        await ClickAsync(window, gif);
        Assert.True(gif.IsChecked);
        Assert.False(webp.IsChecked);
        Assert.False(quality.IsEffectivelyVisible);
        Assert.Equal("GIF", view.Format);
        await ClickAsync(window, webp);
        Assert.Equal(adjusted, view.Quality);
        Assert.Equal((double)adjusted, quality.Value);
        if (mp4Available)
        {
            await ClickAsync(window, mp4);
            Assert.True(mp4.IsChecked);
            Assert.False(webp.IsChecked == true || gif.IsChecked == true);
            Assert.True(quality.IsEffectivelyVisible && quality.IsEffectivelyEnabled);
            Assert.Equal(adjusted, view.Quality);
            Assert.Equal(new[] { "WebP", "GIF", "WebP", "MP4" }, formats);
        }
        else
        {
            Assert.False(mp4.IsEffectivelyEnabled);
            Assert.Equal(new[] { "WebP", "GIF", "WebP" }, formats);
        }
    });

    /// <summary>Keeps the selected range and format available for a new explicit request after a failed save.</summary>
    [Fact]
    public Task AFailedSaveKeepsTheRangeAvailableForRetry() => WithOpenStripAsync(800, 600, async (window, view, frames, previews) =>
    {
        var loc = new LocalizationService();
        var requests = new List<(int First, int Last, string Format, int Quality)>();
        view.ExportRequested += () => requests.Add((view.FirstIndex, view.LastIndex, view.Format, view.Quality));
        view.Begin(loc, frames, selected: 2, format: "WebP", mp4Available: true, quality: 78, interrupted: true);
        view.SetPreview(2, previews[2]);
        await ClickAsync(window, view.GetControl<Button>("StartHereButton"));
        var save = view.GetControl<Button>("ExportButton");
        await ClickAsync(window, save);
        view.SetExportFailure();
        Assert.Equal(loc["shot.strip.exportError"], view.GetControl<TextBlock>("ExportStatus").Text);
        Assert.Same(previews[2], view.GetControl<Image>("PreviewImage").Source);
        Assert.Equal((2, 14, "WebP", 78), Assert.Single(requests));
        await ActivateWithSpaceAsync(window, save);
        Assert.Equal(new[] { (2, 14, "WebP", 78), (2, 14, "WebP", 78) }, requests);
    });

    /// <summary>Checks localized labels, rendered areas and input targets in both strip layouts.</summary>
    [Theory]
    [InlineData(800, 600)]
    [InlineData(420, 380)]
    public Task LocalizedControlsFitAndRemainReachable(int width, int height) => WithOpenStripAsync(width, height, async (window, view, frames, previews) =>
    {
        var loc = new LocalizationService();
        var summaries = new HashSet<string>();
        foreach (var language in Enum.GetValues<UiLanguage>())
        {
            loc.SetLanguage(language);
            var scenario = $"{language} {width}×{height}";
            view.Begin(loc, frames, selected: 2, format: "WebP", mp4Available: true, quality: 74, interrupted: true);
            view.SetPreview(2, previews[2]);
            await SettleLayoutAsync(window);

            var exportLabel = string.Format(CultureInfo.CurrentCulture, loc["shot.strip.save"], "WebP");
            (string Control, string Label)[] commands =
            [
                ("StartHereButton", loc["shot.strip.start"]), ("EndHereButton", loc["shot.strip.end"]),
                ("ResetRangeButton", loc["shot.strip.reset"]), ("GifButton", "GIF"),
                ("WebpButton", "WebP"), ("Mp4Button", "MP4"), ("UseFrameButton", loc["shot.strip.use"]),
                ("ExportButton", exportLabel), ("BackButton", loc["shot.strip.back"])
            ];
            var summary = view.GetControl<TextBlock>("RangeSummary");
            Assert.NotNull(summary.Text);
            Assert.True(summaries.Add(summary.Text), $"{scenario}: the range summary repeated another locale's text.");
            var quality = view.GetControl<Slider>("QualitySlider");
            var image = view.GetControl<Image>("PreviewImage");
            var filmstrip = view.GetControl<ScrollViewer>("FilmstripScroll");
            var contentScroll = view.GetControl<ScrollViewer>("ContentScroll");
            var start = view.GetControl<Button>("StartHereButton");
            Assert.InRange(contentScroll.Extent.Width, 0, contentScroll.Viewport.Width + 1);
            if (contentScroll.Extent.Height > contentScroll.Viewport.Height + 1)
            {
                var startBeforeScroll = BoundsIn(window, start).Top;
                scenario = await ScrollToRangeAndFormatsAsync(window, contentScroll, scenario);
                Assert.True(BoundsIn(window, start).Top < startBeforeScroll, $"{scenario}: scrolling did not move the range button.");
            }

            await ClickAsync(window, start, scenario);
            var buttons = commands.Select(command => view.GetControl<Button>(command.Control)).ToArray();
            AssertNoOverlap(view, [image, filmstrip, summary, quality, view.GetControl<TextBlock>("FrameCaption"),
                view.GetControl<TextBlock>("KeyboardHint"), view.GetControl<TextBlock>("QualityLabel"),
                view.GetControl<TextBlock>("QualityValue"), .. buttons[..6]], scenario);
            AssertNoOverlap(view, [contentScroll, view.GetControl<TextBlock>("StripTitle"),
                view.GetControl<TextBlock>("InterruptedNotice"), .. buttons[6..]], scenario);

            for (var index = 0; index < buttons.Length; index++)
            {
                var button = buttons[index];
                await BringIntoViewAsync(window, button);
                Assert.True(button.IsEffectivelyEnabled, $"{scenario}: {button.Name} is disabled.");
                AssertHitTarget(window, button, scenario);
                AssertRenderedLabel(button, commands[index].Label, scenario);
            }

            view.Begin(loc, frames, selected: 2, format: "WebP", mp4Available: true, quality: 74,
                interrupted: true, askDestination: false);
            view.SetPreview(2, previews[2]);
            await SettleLayoutAsync(window);
            var save = view.GetControl<Button>("ExportButton");
            Assert.EndsWith("…", exportLabel);
            AssertHitTarget(window, save, scenario);
            AssertRenderedLabel(save, exportLabel.TrimEnd('…'), scenario);
            view.End();
        }
    });

    /// <summary>Captures the Russian strip in a dedicated session when a documentation destination is configured.</summary>
    [Theory]
    [InlineData(880, 620, "burst-strip.ru.png")]
    [InlineData(420, 380, "burst-strip-compact.ru.png")]
    public async Task RenderBurstStripDocumentation(int width, int height, string name)
    {
        var directory = Environment.GetEnvironmentVariable("CLIPBOARDPAL_WORKFLOW_CAPTURE_DIR");
        if (string.IsNullOrEmpty(directory))
        {
            return;
        }

        var loc = new LocalizationService();
        loc.SetLanguage(UiLanguage.Russian);
        await WithOpenStripAsync(width, height, async (window, view, frames, previews) =>
        {
            view.Begin(loc, frames[..7], selected: 3, format: "WebP", mp4Available: true, quality: 88, interrupted: false,
                askDestination: false);
            for (var index = 0; index < 7; index++)
            {
                view.SetThumbnail(index, previews[index]);
            }
            view.SetPreview(3, previews[3]);
            await SettleLayoutAsync(window);
            await ClickAsync(window, view.GetControl<Button>("StartHereButton"));
            view.FocusCurrent();
            view.GetControl<ScrollViewer>("ContentScroll").Offset = default;
            await SettleLayoutAsync(window);
            // Capture the enabled full-range button after the shared 120 ms theme transition has settled.
            await Task.Delay(180);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
            using var captured = window.CaptureRenderedFrame();
            Assert.NotNull(captured);
            captured.Save(Path.Combine(directory, name));
        });
    }

    /// <summary>Checks that a tile identifies its capture instant even when its pixels repeat.</summary>
    private static void AssertTimeLabel(LocalizationService loc, Button tile, BurstFrame frame, int position, int total)
    {
        var time = string.Format(CultureInfo.CurrentCulture, loc["shot.burst.elapsed"], frame.Elapsed.TotalSeconds);
        var label = string.Format(CultureInfo.CurrentCulture, loc["shot.strip.frame"], position, total, time);
        Assert.Equal(label, ControlAutomationPeer.CreatePeerForElement(tile).GetName());
    }

    /// <summary>Checks that attempted pointer actions cannot commit a disabled preview.</summary>
    private static async Task AssertPublicationBlockedAsync(Window window, Button use, Button save)
    {
        Assert.False(use.IsEffectivelyEnabled || save.IsEffectivelyEnabled);
        await ClickDisabledAsync(window, use);
        await ClickDisabledAsync(window, save);
    }

    /// <summary>Measures nonoverlap in the arranged content before any manual scrolling.</summary>
    private static void AssertNoOverlap(BurstStripView view, Control[] controls, string scenario)
    {
        var areas = controls.Select(control => BoundsIn(view, control)).ToArray();
        for (var left = 0; left < areas.Length; left++)
        {
            Assert.True(areas[left].Width > 0 && areas[left].Height > 0, $"{scenario}: {controls[left].Name} has no arranged area.");
            for (var right = left + 1; right < areas.Length; right++)
            {
                var intersection = areas[left].Intersect(areas[right]);
                Assert.True(intersection.Width <= 1 || intersection.Height <= 1,
                    $"{scenario}: {controls[left].Name} overlaps {controls[right].Name} at {intersection}.");
            }
        }
    }

    /// <summary>Checks that a reachable point on the visible button resolves through Avalonia hit testing.</summary>
    private static void AssertHitTarget(Window window, Button button, string scenario = "")
    {
        var bounds = BoundsIn(window, button);
        Assert.True(button.IsEffectivelyVisible && bounds.Width >= 24 && bounds.Height >= 22 &&
            bounds.Left >= -1 && bounds.Top >= -1 && bounds.Right <= window.ClientSize.Width + 1 &&
            bounds.Bottom <= window.ClientSize.Height + 1, $"{scenario}: {button.Name} is clipped at {bounds}.");
        foreach (var viewport in button.GetVisualAncestors().OfType<ScrollContentPresenter>())
        {
            var viewportBounds = BoundsIn(window, viewport);
            Assert.True(viewportBounds.Inflate(1).Contains(bounds),
                $"{scenario}: {button.Name} extends outside its viewport {viewportBounds} at {bounds}.");
        }
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
        var hit = window.InputHitTest(bounds.Center) as Visual;
        Assert.True(ReferenceEquals(button, hit?.GetSelfAndVisualAncestors().OfType<Button>().FirstOrDefault()),
            $"{scenario}: input at {bounds.Center} does not reach {button.Name}. Hit path: {DescribeHitPath(hit)}.");
    }

    /// <summary>Shows which visual handled an unexpected hit in the synthetic window.</summary>
    private static string DescribeHitPath(Visual? hit) => hit is null ? "none" : string.Join(" → ",
        hit.GetSelfAndVisualAncestors().Select(visual => visual.Name ?? visual.GetType().Name));

    /// <summary>Scrolls compact content with the wheel until the range and format rows share the viewport.</summary>
    private static async Task<string> ScrollToRangeAndFormatsAsync(Window window, ScrollViewer scroll, string scenario)
    {
        var viewport = BoundsIn(window, scroll);
        var target = new Point(viewport.Center.X, viewport.Top + 8);
        var end = scroll.Extent.Height - scroll.Viewport.Height;
        var offsets = new List<double> { scroll.Offset.Y };
        for (var step = 0; step < 8 && scroll.Offset.Y < end - 1; step++)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
            window.MouseWheel(target, new Vector(0, -1), RawInputModifiers.None);
            await SettleLayoutAsync(window);
            offsets.Add(scroll.Offset.Y);
        }

        var diagnostic = $"{scenario}, wheel offsets [{string.Join(", ", offsets)}] of {end:0.##}";
        Assert.True(scroll.Offset.Y >= end - 1, $"{diagnostic}: wheel input could not reveal the end of the compact content.");
        return diagnostic;
    }

    /// <summary>Verifies that the displayed text occupies the button's own arranged area.</summary>
    private static void AssertRenderedLabel(Button button, string expected, string scenario)
    {
        var label = Assert.Single(button.GetVisualDescendants().OfType<TextBlock>(),
            text => text.IsEffectivelyVisible && text.Text == expected);
        Assert.Equal(expected, ControlAutomationPeer.CreatePeerForElement(button).GetName());
        var position = BoundsIn(button, label).Position;
        Assert.True(position.X >= -1 && position.Y >= -1 && position.X + label.TextLayout.Width <= button.Bounds.Width + 1 &&
            position.Y + label.TextLayout.Height <= button.Bounds.Height + 1,
            $"{scenario}: {button.Name} crops its label '{expected}'.");
    }

    /// <summary>Reads a control's arranged rectangle in the supplied visual's coordinates.</summary>
    private static Rect BoundsIn(Visual relativeTo, Control control)
    {
        var origin = control.TranslatePoint(default, relativeTo);
        Assert.NotNull(origin);
        return new Rect(origin.Value, control.Bounds.Size);
    }

    /// <summary>Checks and clicks a visible button through the headless input route.</summary>
    private static async Task ClickAsync(Window window, Button button, string scenario = "")
    {
        await BringIntoViewAsync(window, button);
        Assert.True(button.IsEffectivelyEnabled);
        AssertHitTarget(window, button, scenario);
        SendClick(window, BoundsIn(window, button).Center);
        await SettleLayoutAsync(window);
    }

    /// <summary>Attempts to click a disabled button after its containing viewport has updated.</summary>
    private static async Task ClickDisabledAsync(Window window, Button button)
    {
        await BringIntoViewAsync(window, button);
        Assert.False(button.IsEffectivelyEnabled);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
        SendClick(window, BoundsIn(window, button).Center);
    }

    /// <summary>Arranges a changed control before requesting scroll and again before using its new position.</summary>
    private static async Task BringIntoViewAsync(Window window, Control control)
    {
        await SettleLayoutAsync(window);
        control.BringIntoView();
        await SettleLayoutAsync(window);
    }

    /// <summary>Sends a complete pointer click to the requested point.</summary>
    private static void SendClick(Window window, Point point)
    {
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }

    /// <summary>Focuses a button and activates it through the real keyboard route.</summary>
    private static async Task ActivateWithSpaceAsync(Window window, Button button)
    {
        await BringIntoViewAsync(window, button);
        button.Focus();
        Assert.Same(button, window.FocusManager?.GetFocusedElement());
        Press(window, Key.Space, PhysicalKey.Space);
        await SettleLayoutAsync(window);
    }

    /// <summary>Sends a complete keystroke through Avalonia's headless input adapter.</summary>
    private static void Press(Window window, Key key, PhysicalKey physicalKey)
    {
        window.KeyPress(key, RawInputModifiers.None, physicalKey, null);
        window.KeyRelease(key, RawInputModifiers.None, physicalKey, null);
    }

    /// <summary>Waits for pending input and layout work before inspecting the rendered view.</summary>
    private static async Task SettleLayoutAsync(Window window) =>
        await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);

    /// <summary>Runs the production view in a headless Skia window and releases images after the view detaches them.</summary>
    private static async Task WithOpenStripAsync(int width, int height, Func<Window, BurstStripView, BurstFrame[], Bitmap[], Task> check)
    {
        var session = HeadlessTestHost.For<PanelInteractionTests.PanelApplication>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await session.Dispatch<bool>(async () =>
        {
            var view = new BurstStripView();
            var window = new Window
            {
                Width = width,
                Height = height,
                SystemDecorations = SystemDecorations.None,
                RequestedThemeVariant = ThemeVariant.Dark,
                Content = view
            };
            var frames = new BurstFrame[15];
            var previews = new List<Bitmap>(frames.Length);
            try
            {
                for (var index = 0; index < frames.Length; index++)
                {
                    var png = index == 2 ? frames[1].Png : DrawSyntheticFrame(index);
                    frames[index] = new BurstFrame(png, TimeSpan.FromMilliseconds(index * 350));
                    using var stream = new MemoryStream(png);
                    previews.Add(new Bitmap(stream));
                }

                window.Show();
                await SettleLayoutAsync(window);
                Assert.InRange(window.ClientSize.Width, width - 1, width + 1);
                Assert.InRange(window.ClientSize.Height, height - 1, height + 1);
                await check(window, view, frames, previews.ToArray());
                return true;
            }
            finally
            {
                view.End();
                window.Close();
                foreach (var preview in previews)
                {
                    preview.Dispose();
                }
            }
        }, timeout.Token);
    }

    /// <summary>Draws a fictional observatory dashboard with a moving graph and a changing level meter.</summary>
    private static byte[] DrawSyntheticFrame(int index)
    {
        using var bitmap = new SKBitmap(640, 360);
        using var canvas = new SKCanvas(bitmap);
        using var paint = new SKPaint { IsAntialias = true };
        using var titleFont = new SKFont(SKTypeface.Default, 25);
        using var labelFont = new SKFont(SKTypeface.Default, 13);
        var mint = SKColor.Parse("#69DBC6");
        canvas.Clear(SKColor.Parse("#121D36"));
        paint.Color = SKColor.Parse("#232F52");
        canvas.DrawRoundRect(new SKRect(28, 91, 612, 330), 18, 18, paint);
        paint.Color = mint;
        canvas.DrawCircle(39, 43, 9, paint);
        paint.Color = SKColors.White;
        canvas.DrawText("Skyline Observatory", 62, 52, SKTextAlign.Left, titleFont, paint);
        paint.Color = SKColor.Parse("#A3BADF");
        canvas.DrawText("TELESCOPE ACTIVITY", 49, 122, SKTextAlign.Left, labelFont, paint);
        canvas.DrawText($"PASS {index + 1:00}", 587, 51, SKTextAlign.Right, labelFont, paint);
        paint.Color = SKColor.Parse("#385075");
        for (var y = 154; y <= 278; y += 31)
        {
            canvas.DrawLine(49, y, 589, y, paint);
        }

        using var path = new SKPath();
        path.MoveTo(49, 240);
        for (var point = 1; point <= 12; point++)
        {
            path.LineTo(49 + point * 45, 237 - point * 4 + 30 * MathF.Sin(point * 0.9f + index * 0.42f));
        }
        paint.Color = mint;
        paint.Style = SKPaintStyle.Stroke;
        paint.StrokeWidth = 4;
        paint.StrokeJoin = SKStrokeJoin.Round;
        canvas.DrawPath(path, paint);
        paint.Style = SKPaintStyle.Fill;
        paint.Color = SKColor.Parse("#FFBF69");
        canvas.DrawRoundRect(new SKRect(49, 301, 110 + index * 30, 308), 3, 3, paint);
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }
}
