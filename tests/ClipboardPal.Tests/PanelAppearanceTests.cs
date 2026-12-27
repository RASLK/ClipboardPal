using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Platform;
using SkiaSharp;

namespace ClipboardPal.Tests;

public sealed partial class PanelInteractionTests
{
    /// <summary>Release and reassignment must never show a number that now points to another clip.</summary>
    [Fact]
    public Task QuickSlotBadgesTrackReorderingAndReleaseImmediately() =>
        WithPanelAsync(SampleCards(11), async (window, model, settings, platform, token) =>
        {
            Press(window, Key.End, PhysicalKey.End);
            await SettleLayoutAsync(window);
            var list = window.FindControl<ItemsControl>("ClipsList")!;
            settings.ReducePanelMotion = false;
            platform.ChangeQuickChord(true);
            await SettleLayoutAsync(window);
            var oldTenth = model.FilteredItems[9];
            var nextTenth = model.FilteredItems[8];
            var badge = CardPart<Border>(list.ContainerFromIndex(9)!, "slot-badge");
            Assert.Equal("0", Assert.IsType<TextBlock>(badge.Child).Text);
            await Task.Delay(200, token);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
            Assert.Equal(1, badge.Opacity);
            model.TogglePinCommand.Execute(model.FilteredItems[10]);
            await SettleLayoutAsync(window);
            Assert.Same(nextTenth, model.ItemFromSlot(10));
            Assert.Equal(0, oldTenth.SlotNumber);
            var oldBadge = CardPart<Border>(list.ContainerFromIndex(10)!, "slot-badge");
            var current = CardPart<Border>(list.ContainerFromIndex(9)!, "slot-badge");
            Assert.Equal(0, oldBadge.Opacity);
            Assert.Equal("0", Assert.IsType<TextBlock>(current.Child).Text);
            Assert.Equal(1, current.Opacity);
            platform.ChangeQuickChord(false);
            await SettleLayoutAsync(window);
            Assert.Null(model.ItemFromSlot(10));
            Assert.Equal(0, current.Opacity);
        });

    /// <summary>Exercise real queue clicks, including reversal and a preference change while the check is being drawn.</summary>
    [Fact]
    public Task CardActionsReverseWithoutMovingThePointerTargetOrPasting() =>
        WithPanelAsync(SampleCards(3), async (window, model, settings, platform, _) =>
        {
            var card = CardAt(window, 1);
            var button = CardPart<Button>(card, "queue-toggle");
            var glyph = Assert.IsType<ThemeGlyph>(button.Content);
            var plate = CardPart<Border>(card, "action-tray");
            var preview = card.GetVisualDescendants().OfType<TextBlock>()
                .Single(text => text.Classes.Contains("clip-preview") && text.IsEffectivelyVisible);
            var original = preview.TranslatePoint(default, window)!.Value;
            var point = ActionCenter(window, button);
            var item = model.FilteredItems[1];
            Assert.False(plate.IsHitTestVisible);
            Assert.Null(glyph.Transitions);
            var clock = new HeadlessAnimationClock();
            clock.Attach(window);
            settings.ReducePanelMotion = false;
            window.MouseMove(point);
            await SettleLayoutAsync(window);
            clock.Advance(TimeSpan.FromMilliseconds(50));
            AssertIntermediateStroke(glyph, ThemeGlyph.EngagementProperty);
            Assert.True(plate.Opacity > 0);
            Assert.True(button.IsPointerOver);
            Assert.Equal(0, glyph.Confirmation);
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Assert.True(item.IsQueued);
            await SettleLayoutAsync(window);
            clock.Advance(TimeSpan.FromMilliseconds(50));
            AssertIntermediateStroke(glyph, ThemeGlyph.ConfirmationProperty);
            AssertStationary(point, ActionCenter(window, button));
            AssertStationary(original, preview.TranslatePoint(default, window)!.Value);
            Assert.Equal(1, preview.Opacity);
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Assert.False(item.IsQueued);
            settings.ReducePanelMotion = true;
            await SettleLayoutAsync(window);
            Assert.Null(plate.Transitions);
            Assert.Null(glyph.Transitions);
            Assert.Equal(0, glyph.Confirmation);
            Assert.Equal(1, glyph.Engagement);
            Assert.Equal(1, plate.Opacity);
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Assert.True(item.IsQueued);
            Assert.Equal(1, glyph.Confirmation);
            Assert.Equal(0, platform.PasteCount);
            settings.ReducePanelMotion = false;
            window.MouseMove(new Point(5, 5));
            window.HidePanel();
            Assert.Null(glyph.Transitions);
            Assert.False(glyph.IsAnimating(ThemeGlyph.EngagementProperty));
        });

    /// <summary>Checks the active header control and rules out a second stripe on top of the selected card.</summary>
    private static void AssertCardSelection(Border card, bool selected)
    {
        var borders = card.GetVisualDescendants().OfType<Border>().ToArray();
        Assert.DoesNotContain(borders, border => border.Classes.Contains("selection-mark"));
        var indicator = Assert.Single(borders, border =>
            border.Classes.Contains("card-select-indicator") && border.IsEffectivelyVisible);
        Assert.False(indicator.IsHitTestVisible);
        var dot = Assert.IsType<Avalonia.Controls.Shapes.Ellipse>(indicator.Child);
        Assert.Equal(selected, dot.IsVisible);
        if (selected)
        {
            Assert.Equal(card.BorderBrush, dot.Fill);
            Assert.Equal(card.BorderBrush, indicator.BorderBrush);
        }
    }

    /// <summary>Selection and focus light the current clip only. Recycling must not carry a previous clip's check.</summary>
    [Fact]
    public Task CardFocusAndPinStayWithTheClipAcrossVirtualization() =>
        WithPanelAsync(SampleCards(200), async (window, model, settings, platform, _) =>
        {
            var first = CardAt(window, 0);
            var pin = CardPart<Button>(first, "pin-toggle");
            var point = ActionCenter(window, pin);
            Assert.True(pin.Focus(NavigationMethod.Tab));
            await SettleLayoutAsync(window);
            AssertStationary(point, ActionCenter(window, pin));
            Assert.Equal(1, Assert.IsType<ThemeGlyph>(pin.Content).Engagement);
            var clip = model.FilteredItems[0];
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            await SettleLayoutAsync(window);
            Assert.True(clip.IsPinned);
            Assert.Equal(1, Assert.IsType<ThemeGlyph>(CardPart<Button>(CardAt(window, 0), "pin-toggle").Content).Confirmation);
            SearchBox(window).Focus();
            var clock = new HeadlessAnimationClock();
            clock.Attach(window);
            settings.ReducePanelMotion = false;
            Press(window, Key.Right, PhysicalKey.ArrowRight);
            await SettleLayoutAsync(window);
            var selected = CardAt(window, 1);
            Assert.True(Application.Current!.TryGetResource("AccentBrush", window.ActualThemeVariant, out var accent));
            Assert.Equal(accent, selected.BorderBrush);
            Assert.NotEqual(accent, first.BorderBrush);
            AssertCardSelection(first, false);
            AssertCardSelection(selected, true);
            var kind = selected.GetVisualDescendants().OfType<ThemeGlyph>().Single(g => g.Role == GlyphRole.ClipText);
            clock.Advance(TimeSpan.FromMilliseconds(50));
            AssertIntermediateStroke(kind, ThemeGlyph.EngagementProperty);
            Press(window, Key.Left, PhysicalKey.ArrowLeft);
            await SettleLayoutAsync(window);
            Assert.Equal(accent, first.BorderBrush);
            Assert.NotEqual(accent, selected.BorderBrush);
            AssertCardSelection(first, true);
            AssertCardSelection(selected, false);
            Press(window, Key.End, PhysicalKey.End);
            await SettleLayoutAsync(window);
            var last = CardAt(window, model.FilteredItems.Count - 1);
            Assert.Equal(0, Assert.IsType<ThemeGlyph>(CardPart<Button>(last, "pin-toggle").Content).Confirmation);
            Assert.True(SearchBox(window).IsFocused);
            Assert.Equal(0, platform.PasteCount);
        });

    /// <summary>Ignore only floating-point roundoff when mapping through the visual tree.</summary>
    private static void AssertStationary(Point expected, Point actual)
    {
        Assert.Equal(expected.X, actual.X, 6);
        Assert.Equal(expected.Y, actual.Y, 6);
    }

    /// <summary>Use the actual button bounds so the check also catches accidental layout shifts during feedback.</summary>
    private static Point ActionCenter(Window window, Button button) =>
        button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;

    /// <summary>Requires a partially drawn glyph after advancing the actual transition.</summary>
    private static void AssertIntermediateStroke(ThemeGlyph glyph, StyledProperty<double> property)
    {
        var value = glyph.GetValue(property);
        Assert.True(value is > 0 and < 1, $"{glyph.Role} did not animate {property.Name}; observed value {value}.");
    }

    /// <summary>Checks that keyboard selection and pointer hover independently reveal the card commands.</summary>
    [Fact]
    public Task CardActionsAndSelectionFollowInputWithReducedMotion() =>
        WithPanelAsync(SampleCards(3), async (window, _, settings, _, _) =>
        {
            var first = CardAt(window, 0);
            var second = CardAt(window, 1);
            var light = CardPart<Border>(second, "card-light");
            var firstActions = CardPart<StackPanel>(first, "card-actions");
            var secondActions = CardPart<StackPanel>(second, "card-actions");
            AssertCardSelection(first, true);
            AssertCardSelection(second, false);
            Assert.Null(light.Transitions);
            Assert.False(light.IsHitTestVisible);

            Press(window, Key.Right, PhysicalKey.ArrowRight);
            await SettleLayoutAsync(window);
            Assert.True(SearchBox(window).IsFocused);
            AssertCardSelection(first, false);
            AssertCardSelection(second, true);
            Assert.Equal(1, secondActions.Opacity);
            Assert.True(firstActions.Opacity < 1);

            window.MouseMove(first.TranslatePoint(new Point(8, 40), window)!.Value);
            await SettleLayoutAsync(window);
            Assert.Equal(1, firstActions.Opacity);
            AssertCardSelection(first, false);
            AssertCardSelection(second, true);

            settings.ReducePanelMotion = false;
            Assert.NotNull(light.Transitions);
            window.HidePanel();
            Assert.Null(light.Transitions);
        });

    /// <summary>Checks the working clip area and search focus at the supported minimum horizontal height.</summary>
    [Fact]
    public Task CompactHistoryKeepsItsPreviewAndControlsReachable() =>
        WithPanelAsync(SampleCards(3), async (window, _, settings, _, _) =>
        {
            window.HidePanel();
            settings.PanelHeight = 200;
            window.ShowPanel();
            await SettleLayoutAsync(window);
            var card = CardAt(window, 0);
            var preview = card.GetVisualDescendants().OfType<TextBlock>()
                .Single(item => item.Classes.Contains("clip-preview") && item.IsEffectivelyVisible);
            Assert.True(preview.Bounds.Height >= 16);
            Assert.True(SearchBox(window).IsFocused);
            Assert.False(window.FindControl<WrapPanel>("HintBar")!.IsVisible);
        });

    /// <summary>Checks that clip labels and minute templates are available in all panel languages.</summary>
    [Theory]
    [InlineData(UiLanguage.English, "Image", "7 min ago")]
    [InlineData(UiLanguage.Russian, "Изображение", "7 мин назад")]
    [InlineData(UiLanguage.German, "Bild", "vor 7 Min.")]
    [InlineData(UiLanguage.French, "Image", "il y a 7 min")]
    [InlineData(UiLanguage.Chinese, "图片", "7 分钟前")]
    [InlineData(UiLanguage.Japanese, "画像", "7 分前")]
    public void PanelLabelsAndRelativeTimeFollowTheSelectedLanguage(UiLanguage language, string image, string minutes)
    {
        var localization = new LocalizationService();
        localization.SetLanguage(language);
        Assert.Equal(image, localization["type.image"]);
        Assert.Equal(minutes, string.Format(localization["time.min"], 7));
    }

    /// <summary>All five picture actions and a complete localized age must fit together, even during hover.</summary>
    [Theory]
    [InlineData(UiLanguage.English)]
    [InlineData(UiLanguage.Russian)]
    [InlineData(UiLanguage.German)]
    [InlineData(UiLanguage.French)]
    [InlineData(UiLanguage.Chinese)]
    [InlineData(UiLanguage.Japanese)]
    public async Task PictureAgeFitsBesideAllActions(UiLanguage language)
    {
        var loc = new LocalizationService();
        loc.SetLanguage(language);
        var previous = RelativeTimeConverter.Localize;
        try
        {
            RelativeTimeConverter.Localize = key => loc[key];
            var clips = PanelDocumentationClips();
            clips[1].CreatedAt = DateTime.Now.AddMinutes(-42);
            await WithPanelAsync([clips[1]], async (window, _, settings, _, _) =>
            {
                var card = CardAt(window, 0);
                var actions = CardPart<StackPanel>(card, "card-actions");
                var age = CardPart<TextBlock>(card, "clip-age");
                Assert.Equal(5, actions.Children.Count(c => c.IsEffectivelyVisible));
                settings.ReducePanelMotion = false;
                window.MouseMove(ActionCenter(window, CardPart<Button>(card, "pin-toggle")));
                await SettleLayoutAsync(window);
                Assert.Equal(string.Format(loc["time.min.short"], 42), age.Text);
                Assert.Equal(string.Format(loc["time.min"], 42), ToolTip.GetTip(age));
                Assert.False(Assert.Single(age.TextLayout.TextLines).HasCollapsed);
                Assert.True(age.TranslatePoint(default, window)!.Value.X + age.TextLayout.Width <=
                            actions.TranslatePoint(default, window)!.Value.X);
            }, localization: loc);
        }
        finally
        {
            RelativeTimeConverter.Localize = previous;
        }
    }

    /// <summary>Captures optional documentation assets from a real Avalonia render with a synthetic profile.</summary>
    [Fact]
    public async Task CapturePanelDocumentation()
    {
        var output = Environment.GetEnvironmentVariable("CLIPBOARDPAL_PANEL_CAPTURE_DIR");
        if (string.IsNullOrEmpty(output))
        {
            return;
        }

        var localization = new LocalizationService();
        await WithPanelAsync(PanelDocumentationClips(), async (window, model, settings, platform, token) =>
        {
            var app = Assert.IsAssignableFrom<App>(Application.Current);
            var previousTimes = RelativeTimeConverter.Localize;
            try
            {
                app.ApplyTheme(ThemeKind.NewYear);
                window.RequestedThemeVariant = App.NewYearTheme;
                window.Width = 1280;
                await SettleCapturedPanelAsync(window, token);
                Assert.Equal(App.NewYearTheme, window.ActualThemeVariant);
                var thumbnail = CardAt(window, 1).GetVisualDescendants().OfType<ClipThumbnail>().Single();
                for (int attempt = 0; thumbnail.Source is null && attempt < 20; attempt++)
                {
                    await Task.Delay(20, token);
                }
                Assert.NotNull(thumbnail.Source);

                var types = Enumerable.Range(0, 3).Select(index => CardAt(window, index).GetVisualDescendants()
                    .OfType<TextBlock>().Single(label => label.Classes.Contains("type-label") && label.IsEffectivelyVisible).Text);
                Assert.Equal(new[] { "Text", "Image", "Link" }, types);
                File.WriteAllBytes(Path.Combine(output, "panel-winter.png"), CapturePanelFrame(window));

                app.ApplyTheme(ThemeKind.Light);
                window.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
                await SettleCapturedPanelAsync(window, token);
                File.WriteAllBytes(Path.Combine(output, "panel.png"), CapturePanelFrame(window));

                app.ApplyTheme(ThemeKind.NewYear);
                window.RequestedThemeVariant = App.NewYearTheme;
                RelativeTimeConverter.Localize = key => localization[key];
                localization.SetLanguage(UiLanguage.Russian);
                settings.ReducePanelMotion = false;
                await SettleCapturedPanelAsync(window, token);

                using var buffer = new MemoryStream();
                using (var animation = new AnimatedWebP(buffer, quality: 92))
                {
                    animation.AddFrame(CapturePanelFrame(window), 850);
                    Press(window, Key.Right, PhysicalKey.ArrowRight);
                    await AddPanelFramesAsync(animation, window, token);
                    animation.AddFrame(CapturePanelFrame(window), 700);
                    Press(window, Key.Right, PhysicalKey.ArrowRight);
                    await AddPanelFramesAsync(animation, window, token);
                    animation.AddFrame(CapturePanelFrame(window), 650);
                    platform.ChangeQuickChord(true);
                    await AddPanelFramesAsync(animation, window, token);
                    animation.AddFrame(CapturePanelFrame(window), 1050);
                    platform.ChangeQuickChord(false);
                    await AddPanelFramesAsync(animation, window, token);
                    animation.Complete();
                }
                File.WriteAllBytes(Path.Combine(output, "panel-interaction.ru.webp"), buffer.ToArray());

                // Keep the queue example in sync with the current selection styling and real command targets.
                Press(window, Key.Home, PhysicalKey.Home);
                await SettleCapturedPanelAsync(window, token);
                var card = CardAt(window, 0);
                AssertCardSelection(card, true);
                var clip = Assert.IsType<ClipItem>(card.Tag);
                Assert.False(clip.IsQueued);
                var point = ActionCenter(window, CardPart<Button>(card, "queue-toggle"));
                using var queueFile = File.Open(Path.Combine(output, "card-actions.ru.webp"), FileMode.CreateNew);
                using var queueDemo = new AnimatedWebP(queueFile, quality: 92);
                queueDemo.AddFrame(CapturePanelFrame(window), 650);
                window.MouseMove(point);
                await AddPanelFramesAsync(queueDemo, window, token);
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                await SettleLayoutAsync(window);
                Assert.True(clip.IsQueued);
                Assert.Same(clip, model.SelectedClip);
                await AddPanelFramesAsync(queueDemo, window, token);
                window.MouseMove(new Point(5, 5));
                await AddPanelFramesAsync(queueDemo, window, token);
                queueDemo.AddFrame(CapturePanelFrame(window), 900);
                queueDemo.Complete();
            }
            finally
            {
                RelativeTimeConverter.Localize = previousTimes;
            }
        }, localization: localization);
    }

    /// <summary>Reads one realized card without forcing the panel to create offscreen visuals.</summary>
    private static Border CardAt(MainWindow window, int index) =>
        CardPart<Border>(window.FindControl<ItemsControl>("ClipsList")!.ContainerFromIndex(index)!, "clip-card");

    /// <summary>Finds one styled part inside its visual owner.</summary>
    private static T CardPart<T>(Control owner, string styleClass) where T : Control =>
        Assert.Single(owner.GetVisualDescendants().OfType<T>(), item => item.Classes.Contains(styleClass));

    /// <summary>Waits for the compositor to pick up layout and resources after a window or theme change.</summary>
    private static async Task SettleCapturedPanelAsync(Window window, CancellationToken token)
    {
        await SettleLayoutAsync(window);
        using var previousFrame = window.CaptureRenderedFrame();
        await Task.Delay(60, token);
        await SettleLayoutAsync(window);
    }

    /// <summary>Returns the PNG produced by the headless Skia compositor for the current layout.</summary>
    private static byte[] CapturePanelFrame(Window window)
    {
        using var rendered = window.CaptureRenderedFrame();
        Assert.NotNull(rendered);
        using var png = new MemoryStream();
        rendered.Save(png);
        return png.ToArray();
    }

    /// <summary>Samples the actual selection and quick-slot transitions at their rendered times.</summary>
    private static async Task AddPanelFramesAsync(AnimatedWebP animation, MainWindow window, CancellationToken token)
    {
        for (int frame = 0; frame < 5; frame++)
        {
            await Task.Delay(35, token);
            animation.AddFrame(CapturePanelFrame(window), 45);
        }
    }

    /// <summary>Builds a short mixed history with fictional titles and an illustrative bitmap.</summary>
    private static ClipItem[] PanelDocumentationClips()
    {
        var imagePath = new HistoryStore().NewImagePath();
        using (var bitmap = new SKBitmap(350, 184))
        {
            using var canvas = new SKCanvas(bitmap);
            using var paint = new SKPaint { IsAntialias = true };
            using var sky = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(0, 168),
                [new SKColor(44, 75, 120), new SKColor(175, 194, 212)], null, SKShaderTileMode.Clamp);
            paint.Shader = sky;
            canvas.DrawRect(0, 0, 350, 184, paint);
            paint.Shader = null;
            paint.Color = new SKColor(252, 221, 152);
            canvas.DrawCircle(264, 52, 18, paint);
            canvas.DrawCircle(311, 29, 1.7f, paint);
            canvas.DrawCircle(56, 49, 2.2f, paint);
            canvas.DrawCircle(132, 22, 1.4f, paint);
            paint.Color = new SKColor(104, 132, 162);
            using var ridge = SKPath.ParseSvgPathData("M0 128 L57 77 L83 89 L121 43 L201 121 L234 88 L293 135 L350 101 V184 H0Z");
            canvas.DrawPath(ridge, paint);
            paint.Color = new SKColor(236, 242, 248);
            using var snow = SKPath.ParseSvgPathData("M83 89 L121 43 L151 72 L127 66 L122 79 L111 65Z M0 143 Q135 112 216 160 Q297 173 350 145 V184 H0Z");
            canvas.DrawPath(snow, paint);
            paint.Color = new SKColor(39, 67, 83);
            using var trees = SKPath.ParseSvgPathData("M25 168 L43 121 L61 168Z M58 174 L69 142 L81 174Z M271 175 L290 128 L310 175Z M304 171 L325 115 L348 171Z M173 148 L197 128 L221 149 V167 H173Z");
            canvas.DrawPath(trees, paint);
            paint.Color = new SKColor(252, 210, 135);
            canvas.DrawRect(186, 149, 9, 8, paint);
            canvas.DrawRect(200, 149, 9, 8, paint);
            using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            using var output = File.Create(imagePath);
            data.SaveTo(output);
        }

        var now = DateTime.Now;
        return
        [
            new ClipItem { Title = "Trail notes", Text = "Meet at the trailhead at 08:30.\nBring a thermos and a warm layer.", CreatedAt = now },
            new ClipItem { Title = "Pine Ridge at dusk", Type = ClipItemType.Image, ImagePath = imagePath,
                OcrText = "Pine Ridge", CreatedAt = now.AddMinutes(-4) },
            new ClipItem { Title = "Pine Ridge trail map", Text = "https://parks.example/trails/pine-ridge",
                LinkUrl = "https://parks.example/trails/pine-ridge", IsQueued = true, CreatedAt = now.AddMinutes(-12) },
            new ClipItem { Title = "Release checklist", Text = "Review the new icons\nCheck keyboard focus\nTest the capture flow", CreatedAt = now.AddMinutes(-19) },
            new ClipItem { Title = "Terminal", Text = "dotnet test ClipboardPal.sln\n--configuration Release", CreatedAt = now.AddMinutes(-24) },
            new ClipItem { Title = "Weekend plans", Text = "Hot chocolate\nBookshop on Cedar Street\nPick up film", CreatedAt = now.AddMinutes(-42) }
        ];
    }
}
