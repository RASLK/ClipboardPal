using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using ClipboardPal.Core.Models;
using SkiaSharp;

namespace ClipboardPal.Tests;

public sealed partial class PanelInteractionTests
{
    /// <summary>Winter lights use only spare space. They resume on show and never tick behind another surface.</summary>
    [Fact]
    public Task PanelMotionReservesSpaceForWinterOnlyWhileVisible() =>
        WithPanelAsync(SampleCards(4), async (window, model, settings, _, _) =>
        {
            var app = Assert.IsAssignableFrom<App>(Application.Current);
            var strand = window.GetControl<ThemeScene>("HeaderArtwork");
            var village = window.GetControl<ThemeScene>("LegendScene");
            var legend = window.GetControl<WrapPanel>("HintBar");
            settings.ReducePanelMotion = false;
            window.Width = 1280;
            await SettleLayoutAsync(window);
            Assert.False(strand.IsPlaying);
            Assert.False(village.IsPlaying);
            app.ApplyTheme(ThemeKind.NewYear);
            await SettleLayoutAsync(window);
            Assert.True(strand.IsPlaying);
            Assert.True(village.IsPlaying);
            Assert.False(strand.IsHitTestVisible);
            Assert.False(village.IsHitTestVisible);
            Assert.True(village.TranslatePoint(new Point(village.Bounds.Width, 0), window)!.Value.X <
                legend.TranslatePoint(default, window)!.Value.X);
            var search = window.GetControl<Border>("SearchBorder");
            var tabs = window.GetControl<Border>("SpaceSwitcher");
            Assert.True(strand.TranslatePoint(new Point(strand.Bounds.Width, 0), window)!.Value.X <
                tabs.TranslatePoint(default, window)!.Value.X);
            Assert.True(strand.TranslatePoint(default, window)!.Value.X >
                search.TranslatePoint(new Point(search.Bounds.Width, 0), window)!.Value.X);
            settings.SkipTrash = false;
            model.DeleteCommand.Execute(model.FilteredItems[1]);
            await SettleLayoutAsync(window);
            Assert.True(model.HasToast);
            Assert.Equal(0, village.Opacity);
            Assert.False(village.IsPlaying);
            model.DismissToastCommand.Execute(null);
            await SettleLayoutAsync(window);
            Assert.True(village.IsPlaying);
            // Headless does not deliver a native blur when a second test window opens.
            var deactivate = typeof(WindowBase).GetMethod("HandleDeactivated", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(deactivate);
            deactivate.Invoke(window, null);
            Assert.True(window.IsVisible);
            Assert.False(window.IsActive);
            Assert.False(strand.IsPlaying);
            window.Activate();
            await SettleLayoutAsync(window);
            Assert.True(window.IsActive);
            Assert.True(strand.IsPlaying);
            foreach (var level in new[] { PanelEffects.Off, PanelEffects.Subtle })
            {
                settings.PanelEffects = level;
                Assert.False(strand.IsPlaying);
                Assert.False(village.IsPlaying);
                Assert.True(strand.IsVisible);
            }
            settings.PanelEffects = PanelEffects.Standard;
            Assert.True(strand.IsPlaying);
            window.Width = 960;
            await SettleLayoutAsync(window);
            Assert.False(strand.IsPlaying);
            Assert.False(strand.IsVisible);
            window.HidePanel();
            settings.PanelDock = PanelDock.Left;
            window.ShowPanel();
            await SettleLayoutAsync(window);
            Assert.True(strand.IsPlaying);
            Assert.True(strand.TranslatePoint(new Point(0, strand.Bounds.Height), window)!.Value.Y <
                search.TranslatePoint(default, window)!.Value.Y);
            Press(window, Key.K, PhysicalKey.K, RawInputModifiers.Control);
            await SettleLayoutAsync(window);
            Assert.True(window.GetControl<Border>("CommandPalette").IsVisible);
            Assert.False(strand.IsPlaying);
            Press(window, Key.Escape, PhysicalKey.Escape);
            await SettleLayoutAsync(window);
            Assert.True(strand.IsPlaying);
            app.ApplyTheme(ThemeKind.Dark);
            Assert.False(strand.IsPlaying);
            app.ApplyTheme(ThemeKind.NewYear);
            await SettleLayoutAsync(window);
            Assert.True(strand.IsPlaying);
            window.HidePanel();
            Assert.False(strand.IsPlaying);
            Assert.False(village.IsPlaying);
        });

    /// <summary>Opening from a different edge must use the current dock, including the first subsequent show.</summary>
    [Fact]
    public Task PanelMotionEntersFromTheNewDockAfterAHiddenChange() =>
        WithPanelAsync(SampleCards(3), async (window, _, settings, _, _) =>
        {
            var border = window.GetControl<Border>("PanelBorder");
            var clock = new HeadlessAnimationClock();
            clock.Attach(window);
            settings.ReducePanelMotion = false;
            foreach (var dock in new[] { PanelDock.Left, PanelDock.Top, PanelDock.Right, PanelDock.Bottom })
            {
                window.HidePanel();
                settings.PanelDock = dock;
                window.ShowPanel();
                await SettleLayoutAsync(window);
                clock.Advance(TimeSpan.FromMilliseconds(50));
                var pose = border.RenderTransform!.Value;
                Assert.Equal(dock switch { PanelDock.Left => -1, PanelDock.Right => 1, _ => 0 }, Math.Sign(pose.M31));
                Assert.Equal(dock switch { PanelDock.Top => -1, PanelDock.Bottom => 1, _ => 0 }, Math.Sign(pose.M32));
                clock.Advance(TimeSpan.FromMilliseconds(180));
                Assert.True(border.RenderTransform.Value.IsIdentity);
            }
            settings.ReducePanelMotion = true;
            window.HidePanel();
            window.ShowPanel();
            Assert.True(border.RenderTransform!.Value.IsIdentity);
        });

    /// <summary>Hover reveals the card surface behind the clip without moving actions or obscuring the text.</summary>
    [Fact]
    public Task PanelMotionHoverLightsTheCardWithoutMovingButtons() =>
        WithPanelAsync(SampleCards(3), async (window, _, settings, _, _) =>
        {
            var card = CardAt(window, 1);
            var light = CardPart<Border>(card, "card-light");
            var pin = CardPart<Button>(card, "pin-toggle");
            var origin = ActionCenter(window, pin);
            var clock = new HeadlessAnimationClock();
            clock.Attach(window);
            Assert.False(light.IsHitTestVisible);
            Assert.Equal(0, light.Opacity);
            settings.ReducePanelMotion = false;
            window.MouseMove(origin);
            await SettleLayoutAsync(window);
            clock.Advance(TimeSpan.FromMilliseconds(90));
            Assert.InRange(light.Opacity, .1, .9);
            Assert.True(light.RenderTransform!.Value.M11 is > 0 and < 1);
            AssertStationary(origin, ActionCenter(window, pin));
            Assert.True(pin.IsPointerOver);
            settings.ReducePanelMotion = true;
            Assert.Equal(1, light.Opacity);
            Assert.Null(light.Transitions);
            window.MouseMove(new Point(4, 4));
            await SettleLayoutAsync(window);
            Assert.Equal(0, light.Opacity);
        });

    /// <summary>A travelling snowflake must not cover the middle of other cards or the labels in the header.</summary>
    [Fact]
    public Task PanelMotionKeepsQueueTrailBetweenCardsAndTabs() =>
        WithPanelAsync(SampleCards(6), async (window, _, settings, _, _) =>
        {
            var app = Assert.IsAssignableFrom<App>(Application.Current);
            app.ApplyTheme(ThemeKind.NewYear);
            window.Width = 1280;
            await SettleLayoutAsync(window);
            var layer = window.GetControl<PanelMotionLayer>("PanelEffectsLayer");
            var clock = new PanelFrameClock();
            layer.Clock = clock;
            settings.ReducePanelMotion = false;
            Press(window, Key.J, PhysicalKey.J, RawInputModifiers.Control);
            await SettleLayoutAsync(window);
            var heading = window.GetControl<Border>("SearchBorder");
            var rowStart = (int)heading.TranslatePoint(new Point(0, heading.Bounds.Height - 3), layer)!.Value.Y;
            var rowEnd = (int)CardAt(window, 1).TranslatePoint(default, layer)!.Value.Y;
            var left = (int)CardAt(window, 1).TranslatePoint(default, layer)!.Value.X;
            var right = (int)CardAt(window, 3).TranslatePoint(default, layer)!.Value.X;
            var crossed = false;
            for (var i = 0; i < 7; i++)
            {
                clock.Advance(40);
                layer.AdvanceFrame();
                using var frame = RenderMotionLayer(layer);
                for (var y = 0; y < frame.Height; y++)
                {
                    for (var x = left; x < right; x++)
                    {
                        if (frame.GetPixel(x, y).Alpha > 64)
                        {
                            Assert.InRange(y, rowStart, rowEnd);
                            crossed = true;
                        }
                    }
                }
            }
            Assert.True(crossed);
        });

    /// <summary>The first visible row can contain text right up to the clip edge after partial scrolling.</summary>
    [Theory]
    [InlineData(PanelDock.Left)]
    [InlineData(PanelDock.Right)]
    public Task PanelMotionKeepsQueueFeedbackOffScrolledSideCards(PanelDock dock) =>
        WithPanelAsync(SampleCards(20), async (window, model, settings, _, _) =>
        {
            window.HidePanel();
            settings.PanelDock = dock;
            Assert.IsAssignableFrom<App>(Application.Current).ApplyTheme(ThemeKind.NewYear);
            window.ShowPanel();
            window.Height = 720;
            await SettleLayoutAsync(window);
            model.SelectItem(model.FilteredItems[1]);
            var scroll = window.GetControl<ScrollViewer>("ClipsScroll");
            scroll.Offset = new Vector(0, 60);
            await SettleLayoutAsync(window);
            var viewport = scroll.GetVisualDescendants().OfType<ScrollContentPresenter>().First();
            var first = CardAt(window, 0);
            Assert.InRange(first.TranslatePoint(default, viewport)!.Value.Y, 1 - first.Bounds.Height, -1);
            var layer = window.GetControl<PanelMotionLayer>("PanelEffectsLayer");
            var clock = new PanelFrameClock();
            layer.Clock = clock;
            settings.ReducePanelMotion = false;
            Press(window, Key.J, PhysicalKey.J, RawInputModifiers.Control);
            await SettleLayoutAsync(window);
            Assert.Equal(PanelMotionKind.Queue, layer.ActiveKind);
            var tab = window.GetControl<Button>("QueueTab");
            for (var i = 0; i < 4; i++)
            {
                clock.Advance(40);
                layer.AdvanceFrame();
            }
            using var live = RenderMotionLayer(layer);
            layer.Stop();
            using var rest = RenderMotionLayer(layer);
            Assert.Equal(0, ChangedPixels(live, rest, viewport, layer, new Rect(0, 0, viewport.Bounds.Width, 12)));
            Assert.True(ChangedPixels(live, rest, tab, layer, new Rect(tab.Bounds.Size)) > 8);
        });

    /// <summary>A late first tick may simplify the transfer, but the queue still needs to acknowledge the addition.</summary>
    [Fact]
    public Task PanelMotionKeepsQueueReceiptAfterALateFirstFrame() =>
        WithPanelAsync(SampleCards(4), async (window, model, settings, _, _) =>
        {
            var layer = window.GetControl<PanelMotionLayer>("PanelEffectsLayer");
            var clock = new PanelFrameClock();
            layer.Clock = clock;
            settings.ReducePanelMotion = false;
            Press(window, Key.J, PhysicalKey.J, RawInputModifiers.Control);
            await SettleLayoutAsync(window);
            Assert.True(model.SelectedClip!.IsQueued);
            Assert.Equal(PanelMotionKind.Queue, layer.ActiveKind);
            clock.Advance(190);
            layer.AdvanceFrame();
            Assert.True(layer.IsSimplified);
            Assert.Equal(PanelMotionKind.Queue, layer.ActiveKind);
            await SettleLayoutAsync(window);
            using var live = RenderMotionLayer(layer);
            clock.Advance(300);
            layer.AdvanceFrame();
            Assert.Null(layer.ActiveKind);
            await SettleLayoutAsync(window);
            using var final = RenderMotionLayer(layer);
            var tab = window.GetControl<Button>("QueueTab");
            Assert.True(ChangedPixels(live, final, tab, layer, new Rect(tab.Bounds.Size)) > 60);
        });

    /// <summary>The selection pulse follows the whole frame without a moving bar across its interior.</summary>
    [Fact]
    public Task PanelMotionRendersAReadableSelectionAtMidpoint() =>
        WithPanelAsync(SampleCards(4), async (window, _, settings, _, _) =>
        {
            var clock = new PanelFrameClock();
            var layer = window.GetControl<PanelMotionLayer>("PanelEffectsLayer");
            layer.Clock = clock;
            settings.ReducePanelMotion = false;
            Press(window, Key.Right, PhysicalKey.ArrowRight);
            await SettleLayoutAsync(window);
            var card = CardAt(window, 1);
            for (var i = 0; i < 5; i++)
            {
                clock.Advance(30);
                layer.AdvanceFrame();
            }
            Assert.False(layer.IsSimplified);
            await SettleLayoutAsync(window);
            using var midpoint = RenderMotionLayer(layer);
            layer.Stop();
            await SettleLayoutAsync(window);
            using var rest = RenderMotionLayer(layer);
            var bounds = new Rect(card.Bounds.Size);
            var top = new Rect(12, 0, bounds.Width - 24, 2);
            var bottom = new Rect(12, bounds.Height - 2, bounds.Width - 24, 2);
            Assert.True(ChangedPixels(midpoint, rest, card, layer, top) >= 80);
            Assert.True(ChangedPixels(midpoint, rest, card, layer, bottom) >= 80);
            // Inspect the old traveling bar's path, including translucent edges, away from rounded corners.
            var horizontal = new Rect(14, 3, bounds.Width - 28, bounds.Height - 6);
            var vertical = new Rect(3, 14, bounds.Width - 6, bounds.Height - 28);
            Assert.Equal(0, ChangedPixels(midpoint, rest, card, layer, horizontal, minimumAlpha: 1));
            Assert.Equal(0, ChangedPixels(midpoint, rest, card, layer, vertical, minimumAlpha: 1));
        });

    /// <summary>The preview's inner text can scroll without moving the decorated frame or the selected card.</summary>
    [Fact]
    public Task PanelMotionSurvivesScrollingInsidePreviewOnly()
    {
        var clips = SampleCards(35);
        clips[1].Text = string.Concat(Enumerable.Repeat("A long preview line\n", 120));
        return WithPanelAsync(clips, async (window, _, settings, _, _) =>
        {
            var layer = window.GetControl<PanelMotionLayer>("PanelEffectsLayer");
            layer.Clock = new PanelFrameClock();
            settings.PanelViewMode = PanelViewMode.Preview;
            await SettleLayoutAsync(window);
            settings.ReducePanelMotion = false;
            Press(window, Key.Down, PhysicalKey.ArrowDown);
            await SettleLayoutAsync(window);
            var cue = PanelMotionKind.Selection | PanelMotionKind.Preview;
            Assert.Equal(cue, layer.ActiveKind);
            var text = window.GetControl<ScrollViewer>("PreviewTextScroll");
            text.Offset = new Vector(0, 60);
            await SettleLayoutAsync(window);
            Assert.True(text.Offset.Y > 0);
            Assert.Equal(cue, layer.ActiveKind);
            window.GetControl<ScrollViewer>("ClipsScroll").Offset = new Vector(0, 60);
            await SettleLayoutAsync(window);
            Assert.Null(layer.ActiveKind);
        });
    }

    /// <summary>Paints the exact animation time without the compositor returning its previously submitted frame.</summary>
    private static SKBitmap RenderMotionLayer(PanelMotionLayer layer)
    {
        using var target = new RenderTargetBitmap(PixelSize.FromSize(layer.Bounds.Size, 1));
        target.Render(layer);
        using var png = new MemoryStream();
        target.Save(png);
        return SKBitmap.Decode(png.ToArray());
    }

    /// <summary>Compare only the requested control region, excluding the caret, header and unrelated animations.</summary>
    private static int ChangedPixels(SKBitmap a, SKBitmap b, Control target, PanelMotionLayer layer, Rect region, byte minimumAlpha = 128)
    {
        var area = new Rect(target.TranslatePoint(region.Position, layer)!.Value, region.Size);
        var changed = 0;
        for (var y = (int)area.Top; y < (int)area.Bottom; y++)
        {
            for (var x = (int)area.Left; x < (int)area.Right; x++)
            {
                var before = a.GetPixel(x, y);
                var after = b.GetPixel(x, y);
                if (before.Alpha >= minimumAlpha && after.Alpha == 0)
                {
                    changed++;
                }
            }
        }
        return changed;
    }
}
