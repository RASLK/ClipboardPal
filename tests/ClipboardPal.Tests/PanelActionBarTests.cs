using Avalonia;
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
    /// <summary>A held button must never follow a selection change, including an out-and-back transition.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task PanelActionBarRejectsRetargetedGesture(bool keyboard) =>
        WithPanelAsync(SampleCards(4), async (window, model, _, platform, _) =>
        {
            window.Width = 1280;
            await SettleLayoutAsync(window);
            var button = window.GetControl<Button>("ActionQueue");
            Assert.True(button.IsEffectivelyVisible);
            var center = ActionCenter(window, button);
            if (keyboard)
            {
                Assert.True(button.Focus());
                window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
            }
            else
            {
                window.MouseMove(center);
                window.MouseDown(center, MouseButton.Left);
            }
            Assert.True(button.IsPressed);
            model.SelectIndex(1);
            model.SelectIndex(0);
            if (keyboard)
            {
                window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
            }
            else
            {
                window.MouseUp(center, MouseButton.Left);
            }
            await SettleLayoutAsync(window);
            Assert.Equal(0, model.QueueCount);
            Assert.Equal(0, platform.PasteCount);
            window.MouseMove(center);
            window.MouseDown(center, MouseButton.Left);
            window.MouseUp(center, MouseButton.Left);
            Assert.True(model.FilteredItems[0].IsQueued);
            Assert.Equal(1, model.QueueCount);
            Assert.Equal(model.Loc["tip.queue.remove"], window.GetControl<TextBlock>("ActionQueueLabel").Text);
            Assert.Empty(platform.CopiedText);
        });

    /// <summary>Moving focus during a press must not click the button that receives the release or repeat.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public Task PanelActionBarRejectsSpaceFromAnotherButton(bool repeated, bool pointer) =>
        WithPanelAsync(SampleCards(4), async (window, model, _, platform, _) =>
        {
            window.Width = 1280;
            await SettleLayoutAsync(window);
            var queue = window.GetControl<Button>("ActionQueue");
            Assert.True(queue.Focus());
            window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
            Press(window, Key.Tab, PhysicalKey.Tab);
            var paste = window.GetControl<Button>("ActionPaste");
            Assert.True(paste.IsFocused);
            if (pointer)
            {
                var center = ActionCenter(window, paste);
                window.MouseMove(center);
                window.MouseDown(center, MouseButton.Left);
                Assert.True(paste.IsPressed);
            }
            if (repeated)
            {
                window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
            }
            window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
            if (pointer)
            {
                window.MouseMove(default, RawInputModifiers.LeftMouseButton);
                window.MouseUp(default, MouseButton.Left);
            }
            await SettleLayoutAsync(window);
            Assert.True(window.IsPanelOnScreen);
            Assert.Empty(platform.CopiedText);
            Assert.Equal(0, model.QueueCount);
            Assert.Equal(0, platform.PasteCount);
            Assert.True(queue.Focus());
            Press(window, Key.Space, PhysicalKey.Space);
            Assert.Equal(1, model.QueueCount);
        });

    /// <summary>Reopening the panel must not let an old Space auto-repeat initiate a new paste.</summary>
    [Fact]
    public Task PanelActionBarIgnoresHeldSpaceAcrossReopen() =>
        WithPanelAsync(SampleCards(3), async (window, model, _, platform, _) =>
        {
            window.Width = 1280;
            await SettleLayoutAsync(window);
            var queue = window.GetControl<Button>("ActionQueue");
            Assert.True(queue.Focus());
            window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
            window.HidePanel();
            window.ShowPanel();
            window.Width = 1280;
            await SettleLayoutAsync(window);
            Assert.True(window.GetControl<Button>("ActionPaste").Focus());
            Press(window, Key.Space, PhysicalKey.Space);
            await SettleLayoutAsync(window);
            Assert.Empty(platform.CopiedText);
            Assert.Equal(0, platform.PasteCount);
            Assert.True(queue.Focus());
            Press(window, Key.Space, PhysicalKey.Space);
            Assert.Equal(1, model.QueueCount);
        });

    /// <summary>A press that starts on Inspect cannot invoke the palette by tabbing backwards.</summary>
    [Fact]
    public Task PanelActionBarPaletteRequiresItsOwnPress() =>
        WithPanelAsync(SampleCards(4), async (window, _, _, _, _) =>
        {
            window.Width = 1280;
            await SettleLayoutAsync(window);
            Assert.True(window.GetControl<Button>("ActionInspect").Focus());
            window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
            Press(window, Key.Tab, PhysicalKey.Tab, RawInputModifiers.Shift);
            Assert.True(window.GetControl<Button>("PaletteShortcutHint").IsFocused);
            window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
            var palette = window.GetControl<Control>("CommandPalette");
            Assert.False(palette.IsVisible);
            Press(window, Key.Enter, PhysicalKey.Enter);
            Assert.True(palette.IsVisible);
        });

    /// <summary>Enter on an action fires once. Modified Enter retains its panel-wide copy meaning.</summary>
    [Fact]
    public Task PanelActionBarRoutesEnterWithoutRepeatingOrPastingOnCopy() =>
        WithPanelAsync(SampleCards(4), async (window, model, _, platform, _) =>
        {
            window.Width = 1280;
            await SettleLayoutAsync(window);
            Assert.True(window.GetControl<Button>("ActionQueue").Focus());
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Assert.Equal(1, model.QueueCount);
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Assert.Equal(1, model.QueueCount);
            var expected = model.FilteredItems[0].Text;
            Assert.True(window.GetControl<Button>("ActionPaste").Focus());
            Press(window, Key.Enter, PhysicalKey.Enter, OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control);
            await SettleLayoutAsync(window);
            Assert.Equal(expected, Assert.Single(platform.CopiedText));
            Assert.Equal(0, platform.PasteCount);
        });

    /// <summary>Arrow navigation after a queue click returns Enter to the newly selected card.</summary>
    [Fact]
    public Task PanelActionBarQueueThenArrowPastesTheNextCard() =>
        WithPanelAsync(SampleCards(4), async (window, model, _, platform, token) =>
        {
            window.Width = 1280;
            await SettleLayoutAsync(window);
            var expected = model.FilteredItems[1];
            var point = ActionCenter(window, window.GetControl<Button>("ActionQueue"));
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Assert.Equal(1, model.QueueCount);
            Press(window, Key.Right, PhysicalKey.ArrowRight);
            Assert.Same(expected, model.SelectedClip);
            Press(window, Key.Enter, PhysicalKey.Enter);
            await platform.PasteCompleted.WaitAsync(token);
            Assert.Equal(expected.Text, Assert.Single(platform.CopiedText));
            Assert.Equal(1, platform.PasteCount);
        });

    /// <summary>Draft and clipboard actions stay tied to the selected card without executing an automatic paste.</summary>
    [Fact]
    public Task PanelActionBarOffersDraftAndCopyWithoutPostingPaste() =>
        WithPanelAsync(SampleCards(4), async (window, model, _, platform, token) =>
        {
            window.Width = 1280;
            await SettleLayoutAsync(window);
            Press(window, Key.Right, PhysicalKey.ArrowRight);
            var second = model.FilteredItems[1];
            Assert.Same(second, model.SelectedClip);
            var center = ActionCenter(window, window.GetControl<Button>("ActionCopy"));
            window.MouseMove(center);
            window.MouseDown(center, MouseButton.Left);
            window.MouseUp(center, MouseButton.Left);
            await SettleLayoutAsync(window);
            Assert.Equal(second.Text, Assert.Single(platform.CopiedText));
            Assert.Equal(0, platform.PasteCount);
            window.ShowPanel();
            model.SelectIndex(1);
            await SettleLayoutAsync(window);
            var edit = ActionCenter(window, window.GetControl<Button>("ActionInspect"));
            window.MouseMove(edit);
            window.MouseDown(edit, MouseButton.Left);
            window.MouseUp(edit, MouseButton.Left);
            await SettleLayoutAsync(window);
            var draft = Assert.IsType<TextToolsWindow>(window.ToolsEditor);
            Assert.False(window.IsPanelOnScreen);
            draft.Close();
            Assert.Single(platform.CopiedText);
            Assert.Equal(0, platform.PasteCount);
        });

    /// <summary>Translations and longer reversible captions must not make a second footer row over the cards.</summary>
    [Fact]
    public Task PanelActionBarFitsAllLanguagesAndCollapsesForShortDocks()
    {
        var loc = new LocalizationService();
        return WithPanelAsync(SampleCards(4), async (window, model, _, _, _) =>
        {
            var actions = window.GetControl<StackPanel>("ActionStrip");
            var footer = window.GetControl<WrapPanel>("HintBar");
            var paste = window.GetControl<Button>("ActionPaste");
            window.Height = 390;
            model.ToggleQueueCommand.Execute(model.FilteredItems[0]);
            foreach (var language in Enum.GetValues<UiLanguage>())
            {
                loc.SetLanguage(language);
                foreach (var width in new[] { 760, 960, 1020, 1180, 1280 })
                {
                    window.Width = width;
                    await SettleLayoutAsync(window);
                    Assert.True(actions.IsEffectivelyVisible);
                    Assert.True(footer.Bounds.Height <= 31, $"{language} / {width} / {footer.Bounds.Height}");
                    Assert.True(paste.TranslatePoint(new Point(paste.Bounds.Width, 0), window)!.Value.X < width);
                    Assert.Equal(loc["hint.paste"], window.GetControl<TextBlock>("ActionPasteLabel").Text);
                }
            }
            window.Width = 680;
            await SettleLayoutAsync(window);
            Assert.False(actions.IsEffectivelyVisible);
            window.Height = 200;
            await SettleLayoutAsync(window);
            Assert.False(footer.IsEffectivelyVisible);
        }, localization: loc, budget: TimeSpan.FromSeconds(30));
    }

    /// <summary>All resolved palettes get a separate ambient treatment without idle work on hide or reduced motion.</summary>
    [Fact]
    public Task PanelActionBarAmbientArtworkIsOptInAndStopsWithItsHost() =>
        WithPanelAsync(SampleCards(4), async (window, _, settings, _, _) =>
        {
            var app = Assert.IsAssignableFrom<App>(Application.Current);
            var strand = window.GetControl<ThemeScene>("HeaderArtwork");
            var village = window.GetControl<ThemeScene>("LegendScene");
            window.Width = 1440;
            settings.ReducePanelMotion = false;
            settings.PanelEffects = PanelEffects.Atmospheric;
            foreach (var theme in Enum.GetValues<ThemeKind>())
            {
                app.ApplyTheme(theme);
                await SettleLayoutAsync(window);
                Assert.True(strand.IsPlaying, theme.ToString());
                Assert.True(village.IsPlaying, theme.ToString());
                Assert.False(strand.IsHitTestVisible);
                Assert.False(village.IsHitTestVisible);
            }
            settings.ReducePanelMotion = true;
            Assert.False(strand.IsPlaying);
            Assert.False(village.IsPlaying);
            settings.ReducePanelMotion = false;
            window.HidePanel();
            Assert.False(strand.IsPlaying);
            Assert.False(village.IsPlaying);
        });
}
