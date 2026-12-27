using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;

namespace ClipboardPal.Tests;

public sealed partial class PanelInteractionTests
{
    /// <summary>Selects a card from its header and explicitly pastes it using the compact command in every view.</summary>
    [Theory]
    [InlineData(PanelDock.Bottom, PanelViewMode.Cards, 480, 200)]
    [InlineData(PanelDock.Left, PanelViewMode.Rows, 320, 640)]
    [InlineData(PanelDock.Right, PanelViewMode.Preview, 320, 640)]
    public Task PanelIntentSelectsBeforeTheCompactPrimaryCommand(PanelDock dock, PanelViewMode view, int width, int height) =>
        WithPanelAsync(SampleCards(3), async (window, model, settings, platform, token) =>
        {
            window.HidePanel();
            settings.PanelDock = dock;
            settings.PanelViewMode = view;
            settings.PermissionAccessibility = true;
            window.ShowPanel();
            await CaptureLayout.ResizeAsync(window, width, height, token);
            model.SelectFirst();
            var expected = model.FilteredItems[1];
            var select = CardPart<Button>(CardAt(window, 1), view == PanelViewMode.Preview ? "clip-reveal" : "clip-kind-select");
            Assert.True(select.IsEffectivelyVisible);

            ClickPanelIntentButton(window, select);
            Assert.Same(expected, model.SelectedClip);
            Assert.True(SearchBox(window).IsFocused);
            Assert.Empty(platform.CopiedText);

            var footer = window.GetControl<WrapPanel>("HintBar");
            var compact = window.GetControl<Button>(footer.IsVisible ? "ActionPasteCompact" : "ActionPasteHeader");
            var other = window.GetControl<Button>(footer.IsVisible ? "ActionPasteHeader" : "ActionPasteCompact");
            Assert.True(compact.IsEffectivelyVisible, $"{dock} / {view} / {compact.Name} at {window.ClientSize}");
            Assert.False(other.IsEffectivelyVisible);
            Assert.False(window.GetControl<Button>("ActionPaste").IsEffectivelyVisible);
            Assert.Equal(model.Loc["hint.paste"], AutomationProperties.GetName(compact));
            var search = window.GetControl<Border>("SearchBorder");
            var clipArea = window.GetControl<Grid>("ClipsArea");
            var pasting = new Rect(compact.TranslatePoint(default, window)!.Value, compact.Bounds.Size);
            var searching = new Rect(search.TranslatePoint(default, window)!.Value, search.Bounds.Size);
            var clips = new Rect(clipArea.TranslatePoint(default, window)!.Value, clipArea.Bounds.Size);
            Assert.True(pasting.Right < width && pasting.Bottom <= height, $"Command {pasting} in {window.ClientSize}");
            Assert.True(footer.IsVisible ? clips.Bottom <= pasting.Top : pasting.Bottom <= clips.Top,
                $"Command {pasting}, history {clips}, footer {footer.IsVisible}");
            Assert.True(footer.IsVisible || searching.Right < pasting.Left, $"Search {searching}, command {pasting}");

            ClickPanelIntentButton(window, compact);
            await platform.PasteCompleted.WaitAsync(token);
            Assert.Equal(expected.Text, Assert.Single(platform.CopiedText));
            Assert.Single(platform.DispatchedFields);
            Assert.Equal(1, platform.PasteCount);
        });

    /// <summary>Ignores stale releases from the primary command and the card selection control.</summary>
    [Fact]
    public Task PanelIntentRejectsRetargetedPrimaryAndHeaderPresses() =>
        WithPanelAsync(SampleCards(3), async (window, model, _, platform, token) =>
        {
            await CaptureLayout.ResizeAsync(window, 480, 200, token);
            model.SelectFirst();
            var primary = window.GetControl<Button>("ActionPasteHeader");
            var primaryPoint = ActionCenter(window, primary);
            window.MouseMove(primaryPoint);
            window.MouseDown(primaryPoint, MouseButton.Left);
            Assert.True(primary.IsPressed);
            model.SelectIndex(1);
            model.SelectFirst();
            window.MouseUp(primaryPoint, MouseButton.Left);
            Assert.Empty(platform.CopiedText);

            var select = CardPart<Button>(CardAt(window, 1), "clip-kind-select");
            var selectPoint = ActionCenter(window, select);
            window.MouseMove(selectPoint);
            window.MouseDown(selectPoint, MouseButton.Left);
            Assert.True(select.IsPressed);
            model.SearchText = "synthetic 00";
            await model.AwaitSearchAsync(token);
            await SettleLayoutAsync(window);
            window.MouseUp(selectPoint, MouseButton.Left);
            Assert.Equal(0, model.SelectedIndex());

            select = CardPart<Button>(CardAt(window, 1), "clip-kind-select");
            ClickPanelIntentButton(window, select);
            Assert.Equal(1, model.SelectedIndex());
            Assert.Empty(platform.CopiedText);
        });

    /// <summary>Preserves the body click and rejects a drag from the body to a header action.</summary>
    [Fact]
    public Task PanelIntentCardBodyStillDispatchesExactlyOnce() =>
        WithPanelAsync(SampleCards(3), async (window, model, settings, platform, token) =>
        {
            settings.DoubleClickEnabled = false;
            settings.PermissionAccessibility = true;
            await CaptureLayout.ResizeAsync(window, 480, 200, token);
            var card = CardAt(window, 1);
            var preview = CardPart<TextBlock>(card, "plain-preview");
            var body = preview.TranslatePoint(new Point(preview.Bounds.Width / 2, preview.Bounds.Height / 2), window)!.Value;
            var select = ActionCenter(window, CardPart<Button>(card, "clip-kind-select"));
            window.MouseMove(body);
            window.MouseDown(body, MouseButton.Left);
            Assert.Contains("pressed", card.Classes);
            window.MouseMove(select, RawInputModifiers.LeftMouseButton);
            window.MouseUp(select, MouseButton.Left);
            Assert.Empty(platform.CopiedText);

            // The first press counted towards Avalonia's double tap, but never activated a card.
            window.MouseMove(body);
            window.MouseDown(body, MouseButton.Left);
            Assert.Contains("pressed", card.Classes);
            window.MouseUp(body, MouseButton.Left);
            await platform.PasteCompleted.WaitAsync(token);
            Assert.Equal(model.FilteredItems[1].Text, Assert.Single(platform.CopiedText));
            Assert.Single(platform.DispatchedFields);
            Assert.Equal(1, platform.PasteCount);
        });

    /// <summary>Shows a localized restore action in the smallest side layout and restores a card without pasting.</summary>
    [Fact]
    public Task PanelIntentCompactRestoreFitsEveryLanguage()
    {
        var localization = new LocalizationService();
        return WithPanelAsync([new ClipItem { Text = "pending restore", IsInTrash = true, TrashedAt = DateTime.Now }],
            async (window, model, settings, platform, token) =>
            {
                window.HidePanel();
                settings.PanelDock = PanelDock.Left;
                window.ShowPanel();
                await CaptureLayout.ResizeAsync(window, 320, 640, token);
                model.Space = PanelSpace.Trash;
                await model.AwaitSearchAsync(token);
                var button = window.GetControl<Button>("ActionPasteCompact");
                var label = window.GetControl<TextBlock>("ActionPasteCompactLabel");
                foreach (var language in Enum.GetValues<UiLanguage>())
                {
                    localization.SetLanguage(language);
                    await SettleLayoutAsync(window);
                    Assert.True(button.IsEffectivelyVisible);
                    Assert.True(button.IsEffectivelyEnabled);
                    Assert.Equal(localization["panel.action.restoreCompact"], label.Text);
                    Assert.NotEqual("panel.action.restoreCompact", label.Text);
                    Assert.Equal(label.Text, AutomationProperties.GetName(button));
                    var right = button.TranslatePoint(new Point(button.Bounds.Width, 0), window)!.Value.X;
                    Assert.True(right < window.Width, $"{language}: command edge {right}, panel width {window.Width}");
                    var searchWidth = SearchBox(window).Bounds.Width;
                    Assert.True(searchWidth >= 120, $"{language}: search text width {searchWidth} at {window.ClientSize}");
                }

                await SettleCapturedPanelAsync(window, token);
                ClickPanelIntentButton(window, button);
                Assert.Empty(platform.CopiedText);
                Assert.False(Assert.Single(model.Items).IsInTrash);
            }, localization: localization);
    }

    /// <summary>Clicks the actual hit target of the visible button.</summary>
    private static void ClickPanelIntentButton(MainWindow window, Button button)
    {
        var point = ActionCenter(window, button);
        window.MouseMove(point);
        var hit = window.InputHitTest(point) as Visual;
        Assert.True(hit == button || hit?.FindAncestorOfType<Button>() == button,
            $"Expected {button.GetType().Name} ({button.Name}, {string.Join(" ", button.Classes)}) at {point} in {window.ClientSize}; " +
            $"hit {hit?.GetType().Name ?? "nothing"} ({(hit as Control)?.Name ?? "unnamed"}).");
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }
}
