using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Styling;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;

namespace ClipboardPal.Tests;

[Collection("Feedback rendering")]
public sealed class FieldPasteViewTests
{
    /// <summary>Keeps each localized step and outcome usable in compact, side and standard panels.</summary>
    [Theory]
    [InlineData(300, 166)]
    [InlineData(290, 540)]
    [InlineData(680, 260)]
    public Task FieldStepsFitLocalizedPanel(int width, int height) =>
        WithFieldViewAsync(width, height, (window, view) =>
        {
            (UiLanguage Language, string Progress)[] languages =
            [
                (UiLanguage.English, "Field 2 of 12"),
                (UiLanguage.Russian, "Поле 2 из 12"),
                (UiLanguage.German, "Feld 2 von 12"),
                (UiLanguage.French, "Champ 2 sur 12"),
                (UiLanguage.Chinese, "字段 2 / 12"),
                (UiLanguage.Japanese, "項目 2 / 12"),
            ];
            var loc = new LocalizationService();
            var queueName = new string('W', ClipListStore.MaxNameLength);
            const string firstLine = "First line\n";
            var visiblePrefix = firstLine + new string('W', 2047 - firstLine.Length);
            var longValue = visiblePrefix + "\U0001F9EA\nBeyond the preview";

            var title = view.GetControl<TextBlock>("FieldQueueName");
            var value = view.GetControl<TextBlock>("FieldValue");
            var progress = view.GetControl<TextBlock>("FieldProgress");
            var hint = view.GetControl<TextBlock>("FieldHint");
            var notice = view.GetControl<TextBlock>("FieldNotice");
            var scroll = view.GetControl<ScrollViewer>("FieldScroll");
            var confirm = view.GetControl<Button>("FieldConfirm");
            var cancel = view.GetControl<Button>("FieldCancel");

            foreach (var (language, expectedProgress) in languages)
            {
                loc.SetLanguage(language);
                var scenario = $"{language} {width}×{height}";
                view.ShowStep(loc, 2, 12, queueName, longValue, busy: false);
                window.UpdateLayout();

                Assert.Equal(queueName, title.Text);
                Assert.Equal(TextTrimming.CharacterEllipsis, title.TextTrimming);
                Assert.Equal(expectedProgress, progress.Text);
                Assert.Equal(visiblePrefix + "…", value.Text);
                Assert.Equal(loc["field.previewLimit"], view.GetControl<TextBlock>("FieldLimit").Text);
                Assert.True(view.GetControl<TextBlock>("FieldLimit").IsEffectivelyVisible);
                Assert.True(value.IsEffectivelyVisible);
                Assert.False(notice.IsEffectivelyVisible);
                Assert.Equal(loc["field.next"], hint.Text);
                Assert.Equal(loc["field.confirm"], confirm.Content);
                Assert.Equal(loc["dialog.cancel"], cancel.Content);
                Assert.True(confirm.IsEffectivelyEnabled && cancel.IsEffectivelyEnabled, scenario);
                AssertStepBounds(window, title, progress, scroll, hint, cancel, confirm, scenario);
                Assert.True(scroll.Extent.Height > scroll.Viewport.Height + 18, $"{scenario}: long word must wrap and scroll.");
                Assert.InRange(scroll.Extent.Width, 0, scroll.Viewport.Width + 1);
                scroll.Offset = new Vector(0, 24);
                Assert.True(scroll.Offset.Y > 0, scenario);

                view.ShowStep(loc, 2, 12, queueName, longValue, busy: true);
                window.UpdateLayout();
                Assert.Equal(loc["field.sending"], hint.Text);
                Assert.Equal(expectedProgress, progress.Text);
                Assert.False(confirm.IsEffectivelyEnabled || cancel.IsEffectivelyEnabled, scenario);
                AssertStepBounds(window, title, progress, scroll, hint, cancel, confirm, scenario);

                view.ShowNotice(loc, loc["field.savedFailed"]);
                window.UpdateLayout();
                Assert.Equal(loc["field.title"], title.Text);
                Assert.Equal(loc["field.savedFailed"], notice.Text);
                Assert.True(notice.IsEffectivelyVisible);
                Assert.False(confirm.IsEffectivelyVisible || value.IsEffectivelyVisible ||
                    progress.IsEffectivelyVisible || hint.IsEffectivelyVisible, scenario);
                Assert.Null(value.Text);
                Assert.Equal(default(Vector), scroll.Offset);
                Assert.Equal(loc["field.return"], cancel.Content);
                Assert.True(cancel.IsEffectivelyEnabled);
                var noticeArea = AssertVisibleBounds(window, scroll, 120, 26, scenario);
                var returnArea = AssertVisibleBounds(window, cancel, 44, 26, scenario);
                Assert.True(noticeArea.Bottom <= returnArea.Top + 1, $"{scenario}: notice overlaps return control.");

                view.Clear();
                window.UpdateLayout();
                Assert.True(view.IsVisible);
                Assert.False(scroll.IsEffectivelyVisible || cancel.IsEffectivelyVisible, scenario);
                Assert.Null(title.Text);
                Assert.Null(progress.Text);
                Assert.Null(notice.Text);
                Assert.Null(value.Text);
                Assert.Null(cancel.Content);
                Assert.Null(confirm.Content);

                const string finalValue = "Read-only access\nTest environment";
                view.ShowStep(loc, 12, 12, queueName, finalValue, busy: false);
                window.UpdateLayout();
                Assert.Equal(finalValue, value.Text);
                Assert.True(value.IsEffectivelyVisible && confirm.IsEffectivelyVisible && confirm.IsEffectivelyEnabled);
                Assert.False(hint.IsEffectivelyVisible || notice.IsEffectivelyVisible);
            }
        });

    /// <summary>Renders the Russian panel with a fictional access request when documentation output is enabled.</summary>
    [Fact]
    public async Task RenderFieldPasteDocumentation()
    {
        var directory = Environment.GetEnvironmentVariable("CLIPBOARDPAL_WORKFLOW_CAPTURE_DIR");
        if (string.IsNullOrEmpty(directory))
        {
            return;
        }

        var loc = new LocalizationService();
        loc.SetLanguage(UiLanguage.Russian);
        foreach (var (width, height, name) in new[] { (620, 220, "field-paste.ru.png"), (300, 166, "field-paste-compact.ru.png") })
        {
            await WithFieldViewAsync(width, height, (window, view) =>
            {
                const string sampleValue = "Доступ на чтение к отчётам в тестовой среде.\nНужен для проверки перед выпуском.";
                view.ShowStep(loc, 2, 3, "Заявка на доступ", sampleValue, busy: false);
                window.UpdateLayout();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
                using var frame = window.CaptureRenderedFrame();
                Assert.NotNull(frame);
                frame.Save(Path.Combine(directory, name));
            });
        }
    }

    /// <summary>Checks that the controls remain fully inside the window and do not overlap one another.</summary>
    private static void AssertStepBounds(Window window, TextBlock title, TextBlock progress, ScrollViewer preview,
        TextBlock hint, Button cancel, Button confirm, string scenario)
    {
        var titleArea = AssertVisibleBounds(window, title, 45, 15, scenario);
        var progressArea = AssertVisibleBounds(window, progress, 30, 12, scenario);
        var previewArea = AssertVisibleBounds(window, preview, 120, 26, scenario);
        var hintArea = AssertVisibleBounds(window, hint, 120, 12, scenario);
        var cancelArea = AssertVisibleBounds(window, cancel, 44, 26, scenario);
        var confirmArea = AssertVisibleBounds(window, confirm, 44, 26, scenario);
        Assert.True(titleArea.Right <= progressArea.Left + 1, $"{scenario}: queue name overlaps progress.");
        Assert.True(Math.Max(titleArea.Bottom, progressArea.Bottom) <= previewArea.Top + 1, $"{scenario}: header overlaps preview.");
        Assert.True(previewArea.Bottom <= hintArea.Top + 1, $"{scenario}: preview overlaps instructions.");
        Assert.True(hintArea.Bottom <= Math.Min(cancelArea.Top, confirmArea.Top) + 1, $"{scenario}: instructions overlap buttons.");
        Assert.True(cancelArea.Right <= confirmArea.Left + 1, $"{scenario}: buttons overlap.");
    }

    /// <summary>Measures an effectively visible control in the actual arranged headless window.</summary>
    private static Rect AssertVisibleBounds(Window window, Control control, double minWidth, double minHeight, string scenario)
    {
        Assert.True(control.IsEffectivelyVisible, $"{scenario}: {control.Name} is hidden.");
        var position = control.TranslatePoint(default, window);
        Assert.NotNull(position);
        var bounds = new Rect(position.Value, control.Bounds.Size);
        Assert.True(bounds.Width >= minWidth && bounds.Height >= minHeight, $"{scenario}: {control.Name} is too small at {bounds}.");
        Assert.True(bounds.Left >= -1 && bounds.Top >= -1 &&
            bounds.Right <= window.Bounds.Width + 1 && bounds.Bottom <= window.Bounds.Height + 1,
            $"{scenario}: {control.Name} {bounds} is outside the window {window.Bounds.Size}.");
        return bounds;
    }

    /// <summary>Hosts the production XAML and theme in a headless window with the panel's insets.</summary>
    private static async Task WithFieldViewAsync(int width, int height, Action<Window, FieldPasteView> check)
    {
        var session = HeadlessTestHost.For<PanelInteractionTests.PanelApplication>();
        await session.Dispatch(() =>
        {
            var app = Assert.IsAssignableFrom<App>(Application.Current);
            var view = new FieldPasteView();
            var window = new Window
            {
                Width = width,
                Height = height,
                SystemDecorations = SystemDecorations.None,
                Background = Brushes.Transparent,
                RequestedThemeVariant = ThemeVariant.Dark
            };
            Assert.True(app.TryGetResource("PanelBrush", ThemeVariant.Dark, out var panelBrush));
            Assert.True(app.TryGetResource("PanelBorderBrush", ThemeVariant.Dark, out var borderBrush));
            var sideDock = width < height;
            var compactHeight = !sideDock && height < 230;
            var inset = !sideDock && width < 360 ? 5 : 14;
            window.Content = new Border
            {
                Background = Assert.IsAssignableFrom<IBrush>(panelBrush),
                BorderBrush = Assert.IsAssignableFrom<IBrush>(borderBrush),
                BorderThickness = sideDock ? new Thickness(0, 1, 1, 1) : new Thickness(1, 1, 1, 0),
                CornerRadius = sideDock ? new CornerRadius(0, 16, 16, 0) : new CornerRadius(16, 16, 0, 0),
                Padding = compactHeight ? new Thickness(inset, 4, inset, 2) : new Thickness(inset, 12, inset, 9),
                Child = view
            };
            window.Show();
            try
            {
                window.UpdateLayout();
                Assert.InRange(window.ClientSize.Width, width - 1, width + 1);
                Assert.InRange(window.ClientSize.Height, height - 1, height + 1);
                check(window, view);
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);
    }
}
