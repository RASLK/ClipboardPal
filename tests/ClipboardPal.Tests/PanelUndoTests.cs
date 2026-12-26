using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;

namespace ClipboardPal.Tests;

public sealed partial class PanelInteractionTests
{
    /// <summary>Uses the delete icon and the localized undo button at the narrow dock width, with no keyboard help.</summary>
    /// <param name="language">Interface language used to verify the delete tooltip and undo button</param>
    [Theory]
    [InlineData(UiLanguage.English)]
    [InlineData(UiLanguage.Russian)]
    [InlineData(UiLanguage.German)]
    [InlineData(UiLanguage.French)]
    [InlineData(UiLanguage.Chinese)]
    [InlineData(UiLanguage.Japanese)]
    public async Task PanelUndoRestoresTheCardFromTheNotice(UiLanguage language)
    {
        var loc = new LocalizationService();
        loc.SetLanguage(language);
        await WithPanelAsync(SampleCards(3), async (window, model, settings, platform, token) =>
        {
            await CaptureLayout.ResizeAsync(
                window: window,
                width: 360,
                height: 420,
                token: token);
            var original = model.Items.ToArray();
            var card = CardAt(window, 0);
            var delete = Assert.Single(card.GetVisualDescendants().OfType<Button>(),
                button => button.Content is ThemeGlyph { Role: GlyphRole.Delete });
            Assert.Equal(loc["tip.delete"], ToolTip.GetTip(delete));
            settings.SkipTrash = false;
            await SettleCapturedPanelAsync(window, token);
            Assert.Equal(loc["tip.trash.move"], ToolTip.GetTip(delete));
            ClickPanelButton(window, delete);
            await SettleCapturedPanelAsync(window, token);
            Assert.Same(original[0], Assert.Single(model.TrashItems));

            var notice = window.GetControl<Border>("PanelNotice");
            var action = window.GetControl<Button>("PanelNoticeAction");
            var label = window.GetControl<TextBlock>("PanelNoticeText");
            Assert.True(notice.IsHitTestVisible);
            Assert.Equal(1, notice.Opacity);
            Assert.Equal(loc["toast.undo"], action.Content);
            Assert.Equal(string.Format(loc["toast.cleared"], 1), label.Text);
            Assert.True(label.TextLayout.Height <= label.Bounds.Height + 1);
            Assert.True(label.TextLayout.Width <= label.Bounds.Width + 1);
            foreach (var button in new[] { action, window.GetControl<Button>("PanelNoticeClose") })
            {
                var bounds = new Rect(button.TranslatePoint(default, window)!.Value, button.Bounds.Size);
                Assert.True(new Rect(window.ClientSize).Contains(bounds));
                Assert.True(button.IsEffectivelyEnabled);
            }
            ClickPanelButton(window, action);
            await SettleLayoutAsync(window);
            Assert.Equal(original, model.Items);
            Assert.Empty(model.TrashItems);
            Assert.False(notice.IsHitTestVisible);
            Assert.False(action.IsEffectivelyEnabled);
            Assert.Empty(platform.CopiedText);
            Assert.Equal(0, platform.PasteCount);
        }, localization: loc);
    }

    /// <summary>A transient notice must leave the next card's tools under the same pointer in a horizontal dock.</summary>
    /// <param name="width">Panel width in device-independent units</param>
    /// <param name="height">Panel height in device-independent units</param>
    /// <param name="mode">Presentation of the clip history</param>
    /// <param name="tallDismissButton">Whether to simulate a notice taller than the keyboard legend</param>
    [Theory]
    [InlineData(1100, 296, PanelViewMode.Cards, false)]
    [InlineData(1100, 296, PanelViewMode.Cards, true)]
    [InlineData(1100, 290, PanelViewMode.Cards, false)]
    [InlineData(1100, 200, PanelViewMode.Cards, false)]
    [InlineData(360, 420, PanelViewMode.Cards, false)]
    [InlineData(360, 420, PanelViewMode.Rows, false)]
    [InlineData(1100, 296, PanelViewMode.Preview, false)]
    public Task PanelUndoKeepsTheNextCardActionReachable(int width, int height, PanelViewMode mode, bool tallDismissButton) =>
        WithPanelAsync(SampleCards(8), async (window, model, settings, _, token) =>
        {
            settings.SkipTrash = false;
            settings.PanelViewMode = mode;
            await CaptureLayout.ResizeAsync(
                window: window,
                width: width,
                height: height,
                token: token);
            await SettleCapturedPanelAsync(window, token);
            var index = mode == PanelViewMode.Cards && width > 1000 ? 2 : 0;
            var clipsArea = window.GetControl<Grid>("ClipsArea");
            var viewport = clipsArea.Bounds;
            var before = ActionCenter(window, DeleteButton());
            var dismiss = window.GetControl<Button>("PanelNoticeClose");
            if (tallDismissButton)
            {
                Assert.True(window.GetControl<WrapPanel>("HintBar").IsVisible);
                dismiss.MinHeight = 42;
            }
            model.DeleteCommand.Execute(model.FilteredItems[index]);
            await SettleCapturedPanelAsync(window, token);
            Assert.True(model.HasToast);
            if (tallDismissButton)
            {
                Assert.True(dismiss.Bounds.Height >= dismiss.MinHeight);
                Assert.Equal(viewport, clipsArea.Bounds);
            }
            var next = DeleteButton();
            var point = ActionCenter(window, next);
            if (mode == PanelViewMode.Cards)
            {
                AssertStationary(before, point);
            }
            var hit = window.InputHitTest(mode == PanelViewMode.Cards ? before : point) as Visual;
            Assert.True(hit == next || hit?.FindAncestorOfType<Button>() == next);
            ClickPanelButton(window, next);
            Assert.Equal(2, model.TrashItems.Count);

            /// <summary>Resolve the live button again because deletion can recycle the old container.</summary>
            Button DeleteButton() => Assert.Single(CardAt(window, index).GetVisualDescendants().OfType<Button>(),
                button => button.Content is ThemeGlyph { Role: GlyphRole.Delete });
        });

    /// <summary>Empty navigation accepts undo once. A query being edited owns the same keys.</summary>
    /// <param name="modifiers">Control or Meta modifier used for the undo shortcut</param>
    [Theory]
    [InlineData(RawInputModifiers.Control)]
    [InlineData(RawInputModifiers.Meta)]
    public Task PanelUndoYieldsToTheSearchEditor(RawInputModifiers modifiers) =>
        WithPanelAsync(SampleCards(3), async (window, model, settings, platform, token) =>
        {
            settings.SkipTrash = false;
            var first = model.Items[0];
            model.DeleteCommand.Execute(first);
            Assert.True(SearchBox(window).IsFocused);
            Press(
                window: window,
                key: Key.Z,
                physicalKey: PhysicalKey.Z,
                modifiers: modifiers);
            Assert.Empty(model.TrashItems);
            Assert.Same(first, model.Items[0]);
            Assert.False(model.HasToast);

            model.DeleteCommand.Execute(first);
            window.KeyTextInput("synthetic 001");
            await model.AwaitSearchAsync(token);
            Assert.Single(model.FilteredItems);
            Press(
                window: window,
                key: Key.Z,
                physicalKey: PhysicalKey.Z,
                modifiers: modifiers);
            await SettleLayoutAsync(window);
            Assert.Same(first, Assert.Single(model.TrashItems));
            Assert.True(model.HasToast);
            ClickPanelClearAction(window, "PanelNoticeClose");
            Assert.False(model.HasToast);
            Assert.False(model.TryUndoHistoryMove());
            Assert.Empty(platform.CopiedText);
            Assert.Equal(0, platform.PasteCount);
        });

    /// <summary>Opening a nested action with the arrow key must leave Enter with the menu, not the paste route.</summary>
    [Fact]
    public Task PanelUndoCardMenuPinsFromKeyboard() =>
        WithPanelAsync(SampleCards(3), async (window, model, _, platform, _) =>
        {
            var popup = await OpenPanelMenuAsync(window, "OptionsButton");
            var menu = Assert.IsAssignableFrom<Control>(popup.Child);
            var group = Assert.Single(menu.GetVisualDescendants().OfType<MenuItem>(),
                option => Equals(option.Header, model.Loc["panel.menu.card"]));
            Assert.True(group.Focus(NavigationMethod.Directional));
            Press(Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(group)), Key.Right, PhysicalKey.ArrowRight);
            await SettleLayoutAsync(window);
            Assert.True(group.IsSubMenuOpen);
            var pin = Assert.Single(group.Items.OfType<MenuItem>(), option =>
                option.Header is string header && header.StartsWith(model.Loc["tip.pin"], StringComparison.Ordinal));
            Assert.True(pin.Focus(NavigationMethod.Directional));
            Press(Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(pin)), Key.Enter, PhysicalKey.Enter);
            await SettleLayoutAsync(window);
            Assert.False(popup.IsOpen);
            Assert.True(model.Items[0].IsPinned);
            Assert.Empty(platform.CopiedText);
            Assert.Equal(0, platform.PasteCount);
        });

    /// <summary>Renders the live confirmation, menu and undo controls over a synthetic history in an isolated profile.</summary>
    [Fact]
    public async Task PanelUndoDocumentation()
    {
        if (Environment.GetEnvironmentVariable("CLIPBOARDPAL_WORKFLOW_CAPTURE_DIR") is not { Length: > 0 } directory)
        {
            return;
        }
        var loc = new LocalizationService();
        loc.SetLanguage(UiLanguage.Russian);
        var samples = SampleCards(6);
        var names = new[] { "Design notes", "CLI", "Review", "Draft", "Typography", "Build" };
        var snippets = new[] { "1920 × 1080\nPNG · 2×", "dotnet test\n-c Release", "Test the panel\nat 360 px",
            "Field notes\n26 December", "Inter Medium\n14 / 20", "Mac · Windows\nLinux" };
        for (var index = 0; index < samples.Length; index++)
        {
            samples[index].Title = names[index];
            samples[index].Text = snippets[index];
        }
        samples[0].IsPinned = true;
        var previousTimes = RelativeTimeConverter.Localize;
        try
        {
            RelativeTimeConverter.Localize = key => loc[key];
            await WithPanelAsync(samples, async (window, model, settings, _, token) =>
            {
                await CaptureLayout.ResizeAsync(
                    window: window,
                    width: 1100,
                    height: 296,
                    token: token);
                settings.SkipTrash = false;
                model.DeleteCommand.Execute(model.Items[3]);
                await SettleCapturedPanelAsync(window, token);
                SaveFrame(window, "panel-undo.ru.png");
                Assert.True(model.TryUndoHistoryMove());
                settings.SkipTrash = true;
                model.ToggleQueueCommand.Execute(model.Items[1]);
                await SettleCapturedPanelAsync(window, token);
                var popup = await OpenPanelMenuAsync(window, "OptionsButton");
                await SettleCapturedPanelAsync(window, token);
                SaveFrame(window, "panel-menu.ru.png");
                popup.IsOpen = false;
                window.HidePanel();
                var previews = new List<HistoryClearWindow>();
                using var observer = ObservePanelClearPreviews(previews);
                window.RequestPanelClear(fromTray: true);
                var preview = Assert.Single(previews);
                await SettleCapturedPanelAsync(preview, token);
                SaveFrame(preview, "panel-clear.ru.png");
                preview.Close();
            }, localization: loc);
        }
        finally
        {
            RelativeTimeConverter.Localize = previousTimes;
        }

        /// <summary>Never overwrite an existing screenshot in the configured output directory.</summary>
        void SaveFrame(Window owner, string name)
        {
            using var file = new FileStream(Path.Combine(directory, name), FileMode.CreateNew);
            file.Write(CapturePanelFrame(owner));
        }
    }

    /// <summary>Routes pointer input to the arranged button in its own top level, including nested card controls.</summary>
    /// <param name="owner">Top-level window that hosts the button and receives synthetic pointer input</param>
    /// <param name="button">Arranged button whose action area is clicked</param>
    private static void ClickPanelButton(Window owner, Button button)
    {
        var point = ActionCenter(owner, button);
        owner.MouseMove(point);
        owner.MouseDown(point, MouseButton.Left);
        owner.MouseUp(point, MouseButton.Left);
    }
}
