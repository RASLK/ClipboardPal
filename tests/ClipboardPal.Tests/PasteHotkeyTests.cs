using System.Reflection;
using System.Text.Json;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Core.ViewModels;
using ClipboardPal.Platform;
using SharpHook.Native;
using SharpHook.Providers;

namespace ClipboardPal.Tests;

[Collection("History profile")]
public sealed class PasteHotkeyTests
{
    /// <summary>A disabled shortcut from another device must remain editable without breaking the next launch.</summary>
    /// <param name="key">Persisted key name from the disabled shortcut</param>
    /// <param name="ctrl">Whether the persisted shortcut includes Ctrl</param>
    [Theory]
    [InlineData("D7", false)]
    [InlineData("", true)]
    [InlineData("MissingKey", true)]
    public async Task DisabledInvalidShortcutNeedsRepairBeforeEnabling(string key, bool ctrl)
    {
        await using var scenario = new SettingsScenario(key, screenshotEnabled: false, screenshotCtrl: ctrl);
        var view = scenario.View;
        Assert.False(view.CanToggleScreenshotHotkey);
        Assert.Equal(view.Loc["hotkey.unsupported"], view.ScreenshotHotkeyError);
        view.ScreenshotHotkeyEnabled = true;
        Assert.False(view.Settings.ScreenshotHotkeyEnabled);
        Assert.Equal(DiagnosticHotkeyStatus.Disabled, App.GetHotkeyHealth(scenario.Hotkeys, view.Settings).Screenshot);
        await view.SaveAsync();
        await using (var reloaded = new SettingsService())
        {
            Assert.False(reloaded.IsReadOnly);
            Assert.False(reloaded.Settings.ScreenshotHotkeyEnabled);
        }
        view.BeginScreenshotHotkeyCaptureCommand.Execute(null);
        scenario.Press(KeyCode.VcF6);
        Assert.True(view.CanToggleScreenshotHotkey);
        Assert.Empty(view.ScreenshotHotkeyError);
        view.ScreenshotHotkeyEnabled = true;
        Assert.Equal(DiagnosticHotkeyStatus.Ready, App.GetHotkeyHealth(scenario.Hotkeys, view.Settings).Screenshot);
        await view.SaveAsync();
        await using var repaired = new SettingsService();
        Assert.False(repaired.IsReadOnly);
        Assert.True(repaired.Settings.ScreenshotHotkeyEnabled);
        Assert.Equal("F6", repaired.Settings.ScreenshotHotkey.KeyName);
    }

    /// <summary>A broken chord must never intercept an ordinary letter, a native unknown key or Ctrl+V.</summary>
    /// <param name="screenshot">Whether to install the invalid chord as the screenshot shortcut instead of the panel shortcut</param>
    /// <param name="name">Persisted key name used to form the invalid chord</param>
    /// <param name="ctrl">Whether the invalid chord includes Ctrl</param>
    [Theory]
    [InlineData(true, "V", false)]
    [InlineData(false, "V", false)]
    [InlineData(true, "MissingKey", true)]
    [InlineData(false, "MissingKey", true)]
    [InlineData(false, "V,VcV", true)]
    [InlineData(true, "Undefined", true)]
    public async Task InvalidChordCannotTakeOverInput(bool screenshot, string name, bool ctrl)
    {
        using var native = new NativeHook();
        var ui = new PendingUi();
        var invalid = new HotkeySpec { Meta = false, Shift = false, Ctrl = ctrl, KeyName = name };
        var valid = new HotkeySpec { Meta = false, Shift = false, Ctrl = true, KeyName = "F6" };
        var settings = new AppSettings
        {
            Hotkey = screenshot ? valid : invalid,
            ScreenshotHotkey = screenshot ? invalid : valid,
            ScreenshotHotkeyEnabled = true
        };
        await using var service = new SharpHookHotkeyService(settings, ui, native);
        var health = App.GetHotkeyHealth(service, settings);
        Assert.Equal(DiagnosticHotkeyStatus.Unavailable, screenshot ? health.Screenshot : health.Panel);
        Assert.Equal(DiagnosticHotkeyStatus.Ready, screenshot ? health.Panel : health.Screenshot);
        var commands = new List<string>();
        service.HotkeyPressed += () => commands.Add("panel");
        service.ScreenshotHotkeyPressed += () => commands.Add("screenshot");
        var mask = ctrl ? ModifierMask.LeftCtrl : ModifierMask.None;
        foreach (var key in new[] { KeyCode.VcV, KeyCode.VcUndefined })
        {
            Assert.False(native.Key(EventType.KeyPressed, key, mask));
            native.Key(EventType.KeyReleased, key, mask);
        }
        ui.Drain();
        Assert.Empty(commands);
        Assert.False(service.AreEquivalent(invalid, new HotkeySpec { Meta = false, Ctrl = ctrl, Shift = false, KeyName = "V" }));
        native.Key(EventType.KeyPressed, KeyCode.VcF6, ModifierMask.LeftCtrl);
        ui.Drain();
        Assert.Equal(screenshot ? "panel" : "screenshot", Assert.Single(commands));
    }

    /// <summary>
    /// Enters the other active shortcut and checks that settings keep both values and retain a conflict message after reload
    /// </summary>
    /// <param name="panelCapture">Whether the panel shortcut is being captured instead of the screenshot shortcut</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SettingsCaptureKeepsBothShortcutsWhenTheOtherActiveShortcutIsEntered(bool panelCapture)
    {
        await using var scenario = new SettingsScenario();
        var view = scenario.View;
        var settings = view.Settings;
        var oldPanel = settings.Hotkey;
        var oldScreenshot = settings.ScreenshotHotkey;

        if (panelCapture)
        {
            view.BeginHotkeyCaptureCommand.Execute(null);
            scenario.Press(KeyCode.Vc8);
        }
        else
        {
            view.BeginScreenshotHotkeyCaptureCommand.Execute(null);
            scenario.Press(KeyCode.Vc7);
        }

        Assert.Same(oldPanel, settings.Hotkey);
        Assert.Same(oldScreenshot, settings.ScreenshotHotkey);
        var errorKey = panelCapture ? "hotkey.conflict.screenshot" : "hotkey.conflict.panel";
        Assert.Equal(view.Loc[errorKey], panelCapture ? view.PanelHotkeyError : view.ScreenshotHotkeyError);
        scenario.Localization.SetLanguage(UiLanguage.Russian);
        Assert.Equal(view.Loc[errorKey], panelCapture ? view.PanelHotkeyError : view.ScreenshotHotkeyError);
        await view.SaveAsync();
        var persisted = await ReadSettingsAsync();
        Assert.Equal("7", persisted.Hotkey.KeyName);
        Assert.Equal("D8", persisted.ScreenshotHotkey.KeyName);
        Assert.True(persisted.ScreenshotHotkeyEnabled);
    }

    /// <summary>
    /// Loads duplicate legacy keys, checks that the screenshot shortcut remains editable, and verifies that a repair is required before re-enabling it
    /// </summary>
    /// <param name="screenshotEnabled">Whether the legacy screenshot shortcut starts enabled</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LegacyDuplicateRemainsEditableAndCannotBeReenabledUntilRepaired(bool screenshotEnabled)
    {
        await using var scenario = new SettingsScenario("d7", screenshotEnabled);
        var view = scenario.View;
        var events = new List<string>();
        scenario.Hotkeys.HotkeyPressed += () => events.Add("panel");
        scenario.Hotkeys.ScreenshotHotkeyPressed += () => events.Add("screenshot");

        Assert.Equal(view.Loc["hotkey.conflict.panel"], view.ScreenshotHotkeyError);
        Assert.Equal(screenshotEnabled, view.CanToggleScreenshotHotkey);
        scenario.Press(KeyCode.Vc7);
        Assert.Equal(["panel"], events);

        view.ScreenshotHotkeyEnabled = false;
        Assert.False(view.Settings.ScreenshotHotkeyEnabled);
        Assert.False(view.CanToggleScreenshotHotkey);
        view.ScreenshotHotkeyEnabled = true;
        Assert.False(view.Settings.ScreenshotHotkeyEnabled);

        await view.SaveAsync();
        var persisted = await ReadSettingsAsync();
        Assert.Equal("d7", persisted.ScreenshotHotkey.KeyName);
        Assert.False(persisted.ScreenshotHotkeyEnabled);

        view.BeginScreenshotHotkeyCaptureCommand.Execute(null);
        scenario.Press(KeyCode.VcNumPad7);
        Assert.Empty(view.ScreenshotHotkeyError);
        Assert.True(view.CanToggleScreenshotHotkey);
        view.ScreenshotHotkeyEnabled = true;
        Assert.True(view.Settings.ScreenshotHotkeyEnabled);
        scenario.Press(KeyCode.VcNumPad7);
        Assert.Equal(["panel", "screenshot"], events);
    }

    /// <summary>
    /// Lets panel capture reuse a disabled screenshot key and checks that distinct modifier chords can later be enabled
    /// </summary>
    [Fact]
    public async Task DisabledScreenshotDoesNotBlockPanelCaptureAndDifferentModifiersRemainDistinct()
    {
        await using var scenario = new SettingsScenario(screenshotEnabled: false);
        var view = scenario.View;
        view.BeginHotkeyCaptureCommand.Execute(null);
        scenario.Press(KeyCode.Vc8);
        Assert.Equal("D8", view.Settings.Hotkey.KeyName);
        Assert.Empty(view.PanelHotkeyError);
        Assert.False(view.CanToggleScreenshotHotkey);

        view.BeginScreenshotHotkeyCaptureCommand.Execute(null);
        scenario.Press(KeyCode.Vc8, ModifierMask.RightCtrl | ModifierMask.RightShift);
        Assert.True(view.Settings.ScreenshotHotkey.Shift);
        Assert.True(view.Settings.ScreenshotHotkey.Ctrl);
        Assert.True(view.CanToggleScreenshotHotkey);
        view.ScreenshotHotkeyEnabled = true;

        var events = new List<string>();
        scenario.Hotkeys.HotkeyPressed += () => events.Add("panel");
        scenario.Hotkeys.ScreenshotHotkeyPressed += () => events.Add("screenshot");
        scenario.Press(KeyCode.Vc8);
        scenario.Press(KeyCode.Vc8, ModifierMask.LeftCtrl | ModifierMask.LeftShift);
        Assert.Equal(["panel", "screenshot"], events);
    }

    /// <summary>
    /// Starts capture again after a conflict and checks that a queued callback from the canceled capture cannot replace the eventual valid key
    /// </summary>
    [Fact]
    public async Task RetryIgnoresTheCancelledCaptureAndClearsTheConflictAfterAValidShortcut()
    {
        await using var scenario = new SettingsScenario(screenshotKey: "v");
        var view = scenario.View;
        view.BeginHotkeyCaptureCommand.Execute(null);
        scenario.Press(KeyCode.VcV);
        Assert.NotEmpty(view.PanelHotkeyError);

        view.BeginHotkeyCaptureCommand.Execute(null);
        scenario.Press(KeyCode.Vc9, drain: false);
        view.CancelHotkeyCaptureCommand.Execute(null);
        view.BeginHotkeyCaptureCommand.Execute(null);
        scenario.Ui.Drain();
        Assert.True(view.IsCapturingHotkey);
        Assert.Equal("7", view.Settings.Hotkey.KeyName);

        scenario.Press(KeyCode.VcK);
        Assert.False(view.IsCapturingHotkey);
        Assert.Empty(view.PanelHotkeyError);
        Assert.Equal("K", view.Settings.Hotkey.KeyName);
        await view.SaveAsync();
        Assert.Equal("K", (await ReadSettingsAsync()).Hotkey.KeyName);
    }

    /// <summary>
    /// Checks that delayed Enter receives a receipt only for the current key ordinal with no intervening input
    /// </summary>
    [Fact]
    public async Task DelayedEnterRequiresTheSameOrdinalAndNoInterveningInput()
    {
        using var native = new NativeHook();
        var ui = new PendingUi();
        await using var service = Start(native, ui);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var first = service.EnterPresses + 1;
        var second = service.GetEnterReceiptAsync(first + 1, deadline.Token);
        native.Key(EventType.KeyPressed, KeyCode.VcEnter, ModifierMask.None);
        native.Key(EventType.KeyReleased, KeyCode.VcEnter, ModifierMask.None);
        Assert.False(second.IsCompleted);
        Assert.Equal(service.InputSequence, await service.GetEnterReceiptAsync(first, deadline.Token));

        native.Key(EventType.KeyPressed, KeyCode.VcNumPadEnter, ModifierMask.None);
        native.Key(EventType.KeyReleased, KeyCode.VcNumPadEnter, ModifierMask.None);
        Assert.Equal(service.InputSequence, await second);
        Assert.Null(await service.GetEnterReceiptAsync(first, deadline.Token));
        native.Click();
        Assert.Null(await service.GetEnterReceiptAsync(first + 1, deadline.Token));
        service.PanelVisible = false;
        Assert.Null(await service.GetEnterReceiptAsync(first + 2, deadline.Token));
    }

    /// <summary>
    /// Sends repeated key-down events and checks that the quick slot suppresses native handling and dispatches once
    /// </summary>
    [Fact]
    public async Task AQuickSlotSuppressesTheNativeEventAndOnlyDispatchesOnceOnKeyRepeat()
    {
        using var native = new NativeHook();
        var ui = new PendingUi();
        await using var service = Start(native, ui);
        var slots = new List<int>();
        service.QuickSlotPressed += slots.Add;

        native.Key(EventType.KeyPressed, KeyCode.VcLeftControl, ModifierMask.LeftCtrl);
        Assert.True(native.Key(EventType.KeyPressed, KeyCode.Vc3, ModifierMask.LeftCtrl));
        Assert.True(native.Key(EventType.KeyPressed, KeyCode.Vc3, ModifierMask.LeftCtrl));
        Assert.False(native.Key(EventType.KeyReleased, KeyCode.VcLeftControl, ModifierMask.None));
        Assert.True(native.Key(EventType.KeyReleased, KeyCode.Vc3, ModifierMask.None));
        ui.Drain();

        Assert.Equal([3], slots);
        Assert.False(service.AnyModifierDown);
    }

    /// <summary>
    /// Queues a quick slot, invalidates the session before UI dispatch, and checks that it is dropped
    /// </summary>
    /// <param name="reopen">Whether to invalidate the action by reopening instead of a pointer press</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AQueuedSlotDoesNotSurviveReopenOrPointerPress(bool reopen)
    {
        using var native = new NativeHook();
        var ui = new PendingUi();
        await using var service = Start(native, ui);
        var slots = new List<int>();
        service.QuickSlotPressed += slots.Add;
        native.Key(EventType.KeyPressed, KeyCode.VcLeftControl, ModifierMask.LeftCtrl);
        native.Key(EventType.KeyPressed, KeyCode.Vc3, ModifierMask.LeftCtrl);

        if (reopen)
        {
            service.PanelVisible = false;
            service.PanelVisible = true;
        }
        else
        {
            native.Click();
        }

        ui.Drain();
        Assert.Empty(slots);
    }

    /// <summary>A delayed toggle cannot close a different session, and sequential current shortcuts still toggle.</summary>
    [Fact]
    public async Task AQueuedToggleOnlyActsOnItsOriginalPanelSession()
    {
        using var native = new NativeHook();
        var ui = new PendingUi();
        await using var service = Start(native, ui, quickMode: false);
        var toggles = 0;
        service.HotkeyPressed += () =>
        {
            toggles++;
            service.PanelVisible = !service.PanelVisible;
        };

        PressHotkey();
        service.PanelVisible = false;
        service.PanelVisible = true;
        ui.Drain();
        Assert.True(service.PanelVisible);
        Assert.Equal(0, toggles);

        PressHotkey();
        ui.Drain();
        Assert.False(service.PanelVisible);
        PressHotkey();
        ui.Drain();
        Assert.True(service.PanelVisible);
        Assert.Equal(2, toggles);

        /// <summary>Queues a complete native chord without running any UI work.</summary>
        void PressHotkey()
        {
            native.Key(EventType.KeyPressed, KeyCode.VcLeftControl, ModifierMask.LeftCtrl);
            Assert.True(native.Key(EventType.KeyPressed, KeyCode.VcV, ModifierMask.LeftCtrl));
            native.Key(EventType.KeyReleased, KeyCode.VcV, ModifierMask.LeftCtrl);
            native.Key(EventType.KeyReleased, KeyCode.VcLeftControl, ModifierMask.None);
        }
    }

    /// <summary>A held chord is sampled again on reopen even when the previous hint had the same state.</summary>
    [Fact]
    public async Task ReopenedPanelGetsOnlyTheCurrentChordHint()
    {
        using var native = new NativeHook();
        var ui = new PendingUi();
        await using var service = Start(native, ui);
        var hints = new List<bool>();
        service.QuickChordChanged += hints.Add;

        native.Key(EventType.KeyPressed, KeyCode.VcLeftControl, ModifierMask.LeftCtrl);
        service.PanelVisible = false;
        service.PanelVisible = true;
        service.RecheckChord();
        ui.Drain();
        Assert.Equal([true], hints);

        native.Key(EventType.KeyReleased, KeyCode.VcLeftControl, ModifierMask.None);
        ui.Drain();
        Assert.Equal([true, false], hints);
    }

    /// <summary>The external application receives a digit chord while the panel does not own input.</summary>
    [Fact]
    public async Task QuickDigitsAreNotSuppressedUntilThePanelTakesInput()
    {
        using var native = new NativeHook();
        var ui = new PendingUi();
        await using var service = Start(native, ui);
        var slots = new List<int>();
        service.QuickSlotPressed += slots.Add;
        service.HotkeyPressed += () => service.PanelVisible = true;
        service.PanelVisible = false;

        native.Key(EventType.KeyPressed, KeyCode.VcLeftControl, ModifierMask.LeftCtrl);
        Assert.False(native.Key(EventType.KeyPressed, KeyCode.Vc3, ModifierMask.LeftCtrl));
        Assert.False(native.Key(EventType.KeyReleased, KeyCode.Vc3, ModifierMask.LeftCtrl));
        ui.Drain();
        Assert.Empty(slots);
        Assert.True(native.Key(EventType.KeyPressed, KeyCode.VcV, ModifierMask.LeftCtrl));
        native.Key(EventType.KeyReleased, KeyCode.VcV, ModifierMask.LeftCtrl);
        ui.Drain();

        Assert.True(service.PanelVisible);
        Assert.True(native.Key(EventType.KeyPressed, KeyCode.Vc3, ModifierMask.LeftCtrl));
        Assert.True(native.Key(EventType.KeyReleased, KeyCode.Vc3, ModifierMask.LeftCtrl));
        ui.Drain();
        Assert.Equal([3], slots);
    }

    /// <summary>A corner dwell queued before reopening or shutdown does not activate a later session.</summary>
    [Fact]
    public async Task CornerActivationBelongsToTheSessionThatStartedIt()
    {
        using var native = new NativeHook();
        var ui = new PendingUi();
        await using var hooks = Start(native, ui);
        await using var edge = new HotEdgeService(new AppSettings { HotEdgeEnabled = false }, ui, hooks);
        using var cancelled = new CancellationTokenSource();
        long generation = 0;
        var activations = 0;
        edge.TrackPanelSession(() => generation);
        edge.EdgeTriggered += () => activations++;

        edge.QueueActivation(CancellationToken.None);
        generation++;
        edge.QueueActivation(cancelled.Token);
        cancelled.Cancel();
        edge.QueueActivation(CancellationToken.None);
        ui.Drain();
        Assert.Equal(1, activations);
    }

    /// <summary>
    /// Exercises panel transitions, bare digits, and a pointer press without arming a quick slot or committing a clip
    /// </summary>
    [Fact]
    public async Task OpeningAndClosingThePanelBareDigitsAndPointerPressesDoNotCommitAClip()
    {
        using var native = new NativeHook();
        var ui = new PendingUi();
        await using var service = Start(native, ui);
        var commits = 0;
        var slots = new List<int>();
        service.QuickModeCommit += () => commits++;
        service.QuickSlotPressed += slots.Add;

        service.PanelVisible = false;
        native.Click();
        Assert.False(native.Key(EventType.KeyPressed, KeyCode.Vc3, ModifierMask.None));
        native.Key(EventType.KeyReleased, KeyCode.Vc3, ModifierMask.None);
        service.PanelVisible = true;
        native.Click();
        Assert.False(native.Key(EventType.KeyPressed, KeyCode.Vc3, ModifierMask.None));
        native.Key(EventType.KeyReleased, KeyCode.Vc3, ModifierMask.None);
        ui.Drain();

        Assert.Equal(4, service.InputSequence);
        Assert.Empty(slots);
        Assert.Equal(0, commits);
    }

    /// <summary>
    /// Uses a two-modifier shortcut with slots disabled and checks that quick mode commits only after both are released
    /// </summary>
    [Fact]
    public async Task QuickModeCommitsOnlyAfterBothModifiersAreReleasedWithQuickSlotsDisabled()
    {
        using var native = new NativeHook();
        var ui = new PendingUi();
        await using var service = Start(
            native: native,
            ui: ui,
            quickSlots: false,
            secondModifier: true);
        var actions = new List<string>();
        service.QuickModeCycle += () => actions.Add("cycle");
        service.QuickModeCommit += () => actions.Add("commit");

        var chord = ModifierMask.LeftCtrl | ModifierMask.LeftShift;
        native.Key(EventType.KeyPressed, KeyCode.VcLeftControl, ModifierMask.LeftCtrl);
        native.Key(EventType.KeyPressed, KeyCode.VcLeftShift, chord);
        Assert.True(native.Key(EventType.KeyPressed, KeyCode.VcV, chord));
        native.Key(EventType.KeyReleased, KeyCode.VcV, chord);
        native.Key(EventType.KeyReleased, KeyCode.VcLeftShift, ModifierMask.LeftCtrl);
        ui.Drain();
        Assert.Equal(["cycle"], actions);

        native.Key(EventType.KeyReleased, KeyCode.VcLeftControl, ModifierMask.None);
        ui.Drain();
        Assert.Equal(["cycle", "commit"], actions);
    }

    /// <summary>
    /// Arms a quick-mode commit and checks that a later quick slot replaces it before release
    /// </summary>
    [Fact]
    public async Task QuickSlotSupersedesAnArmedQuickModeCommit()
    {
        using var native = new NativeHook();
        var ui = new PendingUi();
        await using var service = Start(native, ui);
        var actions = new List<string>();
        service.QuickModeCycle += () => actions.Add("cycle");
        service.QuickModeCommit += () => actions.Add("commit");
        service.QuickSlotPressed += slot => actions.Add(slot.ToString());

        native.Key(EventType.KeyPressed, KeyCode.VcLeftControl, ModifierMask.LeftCtrl);
        native.Key(EventType.KeyPressed, KeyCode.VcV, ModifierMask.LeftCtrl);
        native.Key(EventType.KeyPressed, KeyCode.Vc3, ModifierMask.LeftCtrl);
        native.Key(EventType.KeyReleased, KeyCode.VcLeftControl, ModifierMask.None);
        ui.Drain();
        Assert.Equal(["cycle", "3"], actions);
    }

    /// <summary>
    /// Queues two slot choices before draining UI callbacks and checks that only the latest is emitted
    /// </summary>
    [Fact]
    public async Task TwoQuickSlotChoicesQueuedBeforeTheUiRunsKeepTheLatestSlot()
    {
        using var native = new NativeHook();
        var ui = new PendingUi();
        await using var service = Start(native, ui);
        var slots = new List<int>();
        service.QuickSlotPressed += slots.Add;

        native.Key(EventType.KeyPressed, KeyCode.VcLeftControl, ModifierMask.LeftCtrl);
        Assert.True(native.Key(EventType.KeyPressed, KeyCode.Vc1, ModifierMask.LeftCtrl));
        Assert.True(native.Key(EventType.KeyPressed, KeyCode.Vc2, ModifierMask.LeftCtrl));
        native.Key(EventType.KeyReleased, KeyCode.VcLeftControl, ModifierMask.None);
        ui.Drain();

        Assert.Equal([2], slots);
    }

    /// <summary>
    /// Arms quick mode and checks that a click or a screenshot shortcut cancels its pending commit
    /// </summary>
    [Fact]
    public async Task ClickingOrStartingAnotherShortcutDisarmsPendingQuickMode()
    {
        using var native = new NativeHook();
        var ui = new PendingUi();
        await using var service = Start(native, ui);
        var commits = 0;
        service.QuickModeCommit += () => commits++;

        native.Key(EventType.KeyPressed, KeyCode.VcLeftControl, ModifierMask.LeftCtrl);
        native.Key(EventType.KeyPressed, KeyCode.VcV, ModifierMask.LeftCtrl);
        native.Key(EventType.KeyReleased, KeyCode.VcV, ModifierMask.LeftCtrl);
        native.Click();
        native.Key(EventType.KeyReleased, KeyCode.VcLeftControl, ModifierMask.None);
        ui.Drain();
        Assert.Equal(0, commits);

        native.Key(EventType.KeyPressed, KeyCode.VcLeftControl, ModifierMask.LeftCtrl);
        native.Key(EventType.KeyPressed, KeyCode.VcV, ModifierMask.LeftCtrl);
        native.Key(EventType.KeyReleased, KeyCode.VcV, ModifierMask.LeftCtrl);
        native.Key(EventType.KeyPressed, KeyCode.VcTab, ModifierMask.LeftCtrl);
        native.Key(EventType.KeyReleased, KeyCode.VcTab, ModifierMask.LeftCtrl);
        native.Key(EventType.KeyReleased, KeyCode.VcLeftControl, ModifierMask.None);
        ui.Drain();
        Assert.Equal(0, commits);
    }

    /// <summary>
    /// Checks that the macOS screenshot Escape callback suppresses repeat events and cannot cancel the next capture
    /// </summary>
    [MacFact]
    public async Task ScreenshotEscapeSuppressesOnlyTheCurrentCaptureAndCannotReachASuccessor()
    {
        using var native = new NativeHook();
        var ui = new PendingUi();
        await using var service = Start(native, ui);
        var calls = new List<string>();
        service.ScreenshotEscapeHandler = () => calls.Add("previous");
        Assert.True(native.Key(EventType.KeyPressed, KeyCode.VcEscape, ModifierMask.None));
        Assert.True(native.Key(EventType.KeyReleased, KeyCode.VcEscape, ModifierMask.None));

        service.ScreenshotEscapeHandler = () => calls.Add("current");
        ui.Drain();
        Assert.Empty(calls);

        Assert.True(native.Key(EventType.KeyPressed, KeyCode.VcEscape, ModifierMask.None));
        Assert.True(native.Key(EventType.KeyPressed, KeyCode.VcEscape, ModifierMask.None));
        Assert.True(native.Key(EventType.KeyReleased, KeyCode.VcEscape, ModifierMask.None));
        ui.Drain();
        Assert.Equal(["current"], calls);

        service.ScreenshotEscapeHandler = null;
        Assert.False(native.Key(EventType.KeyPressed, KeyCode.VcEscape, ModifierMask.None));
    }

    private sealed class MacFactAttribute : FactAttribute
    {
        /// <summary>
        /// Skips screenshot Escape assertions outside macOS
        /// </summary>
        public MacFactAttribute()
        {
            if (!OperatingSystem.IsMacOS())
            {
                Skip = "Requires the macOS screenshot shortcut behavior.";
            }
        }
    }

    /// <summary>
    /// Creates a visible-panel hotkey service with native callbacks and UI dispatch controlled by the fixture
    /// </summary>
    /// <param name="native">Synthetic global hook provider</param>
    /// <param name="ui">Queue used to delay UI callbacks</param>
    /// <param name="quickSlots">Whether numbered shortcuts are enabled</param>
    /// <param name="secondModifier">Whether the panel chord includes Shift as well as Ctrl</param>
    /// <param name="quickMode">Whether the chord cycles an already visible panel.</param>
    /// <returns>The hotkey service configured with the fake native loop and a visible panel</returns>
    private static SharpHookHotkeyService Start(
        NativeHook native, PendingUi ui, bool quickSlots = true, bool secondModifier = false, bool quickMode = true)
    {
        var settings = new AppSettings
        {
            Hotkey = new HotkeySpec { Meta = false, Ctrl = true, Shift = secondModifier, KeyName = "V" },
            QuickSlotsEnabled = quickSlots,
            QuickModeEnabled = quickMode
        };

        return new SharpHookHotkeyService(settings, ui, native) { PanelVisible = true };
    }

    /// <summary>
    /// Reads the persisted settings from the isolated profile to verify a settings action survived serialization
    /// </summary>
    /// <returns>The settings deserialized from the isolated profile</returns>
    private static async Task<AppSettings> ReadSettingsAsync() => Assert.IsType<AppSettings>(
        JsonSerializer.Deserialize(await File.ReadAllTextAsync(AppDataPaths.SettingsFile), AppJson.SettingsType));

    private sealed class SettingsScenario : IAsyncDisposable, IAutostartService, IOcrService,
        IUpdateService, ISoundService, ITrayFeedbackService, ILinkPreviewService
    {
        private readonly string? _originalSettings;
        private readonly SettingsService _settings;
        private readonly MainViewModel _main;
        private readonly NativeHook _native = new();
        public readonly PendingUi Ui = new();
        public readonly SharpHookHotkeyService Hotkeys;
        public readonly LocalizationService Localization = new();
        public readonly SettingsViewModel View;

        /// <summary>
        /// Replaces the test settings with legacy shortcut values and creates the settings view model with native hooks replaced by a fake
        /// </summary>
        /// <param name="screenshotKey">Screenshot key spelling to persist in the fixture</param>
        /// <param name="screenshotEnabled">Whether the persisted screenshot shortcut starts enabled</param>
        /// <param name="panelKey">Panel key spelling to persist in the fixture</param>
        /// <param name="screenshotCtrl">Whether to include the screenshot modifier in this profile.</param>
        public SettingsScenario(string screenshotKey = "D8", bool screenshotEnabled = true, string panelKey = "7",
            bool screenshotCtrl = true)
        {
            AppDataPaths.EnsureCreated();
            var path = AppDataPaths.SettingsFile;
            _originalSettings = File.Exists(path) ? File.ReadAllText(path) : null;
            File.WriteAllText(path, $$"""
                {
                    "SchemaVersion": 1,
                    "Hotkey": { "Win": false, "Shift": false, "Ctrl": true, "KeyName": "{{panelKey}}" },
                    "ScreenshotHotkey": { "Win": false, "Shift": false, "Ctrl": {{(screenshotCtrl ? "true" : "false")}}, "KeyName": "{{screenshotKey}}" },
                    "ScreenshotHotkeyEnabled": {{(screenshotEnabled ? "true" : "false")}}
                }
                """);
            _settings = new SettingsService();
            Hotkeys = new SharpHookHotkeyService(_settings.Settings, Ui, _native);
            _main = new MainViewModel(
                store: new HistoryStore(),
                settings: _settings.Settings,
                queue: new ClipQueueService(),
                linkPreview: this,
                ocr: this,
                sound: this,
                tray: this,
                dispatcher: Ui,
                l10n: Localization);
            View = new SettingsViewModel(
                settingsService: _settings,
                main: _main,
                autostart: this,
                hotkeys: Hotkeys,
                l10n: Localization,
                updates: this,
                ocr: this);
        }

        /// <summary>
        /// Sends one synthetic key press and release, optionally publishing callbacks immediately
        /// </summary>
        /// <param name="key">Physical key sent by the hook fake</param>
        /// <param name="mask">Modifier mask active during key-down</param>
        /// <param name="drain">Whether to run pending UI callbacks afterward</param>
        public void Press(KeyCode key, ModifierMask mask = ModifierMask.LeftCtrl, bool drain = true)
        {
            _native.Key(EventType.KeyPressed, key, mask);
            _native.Key(EventType.KeyReleased, key, ModifierMask.None);
            if (drain)
            {
                Ui.Drain();
            }
        }

        /// <summary>
        /// Waits for the model and hook to stop, then restores or removes the settings file saved during fixture setup
        /// </summary>
        public async ValueTask DisposeAsync()
        {
            try
            {
                var historyLoaded = typeof(MainViewModel).GetProperty("HistoryLoaded", BindingFlags.Instance | BindingFlags.NonPublic);
                await Assert.IsAssignableFrom<Task>(historyLoaded?.GetValue(_main)).WaitAsync(TimeSpan.FromSeconds(5));
                await _main.DisposeAsync();
                await _settings.DisposeAsync();
                await Hotkeys.DisposeAsync();
            }
            finally
            {
                _native.Dispose();
                if (_originalSettings is null)
                {
                    File.Delete(AppDataPaths.SettingsFile);
                }
                else
                {
                    await File.WriteAllTextAsync(AppDataPaths.SettingsFile, _originalSettings);
                }
            }
        }

        public bool IsEnabled { get; private set; }
        /// <summary>
        /// Records the requested autostart state without writing OS settings
        /// </summary>
        /// <param name="enabled">Desired autostart setting</param>
        public void SetEnabled(bool enabled) => IsEnabled = enabled;
        /// <summary>
        /// Suppresses audio output from the settings fixture
        /// </summary>
        /// <param name="kind">Requested sound kind</param>
        public void PlayCopySound(CopySoundKind kind) { }
        /// <summary>
        /// Absorbs tray visibility changes without creating an icon
        /// </summary>
        /// <param name="visible">Requested tray icon visibility</param>
        public void SetVisible(bool visible) { }
        /// <summary>
        /// Absorbs copy animation requests without a tray icon
        /// </summary>
        public void AnimateCopy() { }
        /// <summary>
        /// Rejects link previews because testing shortcut settings needs no network
        /// </summary>
        /// <param name="url">URL supplied by an unexpected request</param>
        /// <param name="token">Cancellation token supplied by an unexpected request</param>
        public Task<LinkPreview?> FetchAsync(string url, CancellationToken token = default) => throw new NotSupportedException();
        /// <summary>
        /// Rejects OCR because shortcut settings do not exercise recognition
        /// </summary>
        /// <param name="path">Path supplied by an unexpected request</param>
        /// <param name="token">Cancellation token supplied by an unexpected request</param>
        public Task<OcrResult> RecognizeAsync(string path, CancellationToken token = default) => throw new NotSupportedException();
        /// <summary>
        /// Rejects engine probing during shortcut tests
        /// </summary>
        /// <param name="token">Cancellation token supplied by an unexpected call</param>
        public Task<IReadOnlyList<OcrEngineStatus>> ProbeAsync(CancellationToken token = default) => throw new NotSupportedException();
        /// <summary>
        /// Rejects release checks so shortcut tests remain offline
        /// </summary>
        /// <param name="token">Cancellation token supplied by an unexpected call</param>
        public Task<UpdateCheck> CheckAsync(CancellationToken token = default) => throw new NotSupportedException();
        /// <summary>
        /// Rejects package installation because update behavior is outside the fixture
        /// </summary>
        /// <param name="update">Update metadata supplied by an unexpected call</param>
        /// <param name="progress">Optional progress reporter supplied by an unexpected call</param>
        /// <param name="token">Cancellation token supplied by an unexpected call</param>
        public Task InstallAsync(UpdateCheck update, IProgress<int>? progress = null, CancellationToken token = default) =>
            throw new NotSupportedException();
        /// <summary>
        /// Rejects release-page navigation to keep the fixture from opening a browser
        /// </summary>
        /// <param name="update">Release metadata supplied by an unexpected call</param>
        public void OpenReleasePage(UpdateCheck update) => throw new NotSupportedException();
    }

    private sealed class PendingUi : IUiDispatcher
    {
        private readonly Queue<Action> _queue = [];
        /// <summary>
        /// Queues work until the scenario explicitly advances the dispatcher
        /// </summary>
        /// <param name="action">Callback posted by the hook service</param>
        public void Post(Action action) => _queue.Enqueue(action);
        /// <summary>
        /// Models the test caller as the UI thread
        /// </summary>
        /// <returns>True for every test caller</returns>
        public bool CheckAccess() => true;
        /// <summary>
        /// Rejects synchronous dispatch because inputs in these cases use the posted callback queue
        /// </summary>
        /// <param name="action">Action supplied by an unexpected caller</param>
        public Task InvokeAsync(Action action) => throw new NotSupportedException();

        /// <summary>
        /// Runs queued callbacks in order, including callbacks posted during the drain
        /// </summary>
        public void Drain()
        {
            while (_queue.TryDequeue(out var action))
                action();
        }
    }

    // Runs the exact SharpHook dispatch implementation with a synthetic native callback.
    internal sealed class NativeHook : IGlobalHookProvider, IDisposable
    {
        private readonly ManualResetEventSlim _ready = new();
        private readonly ManualResetEventSlim _stop = new();
        private DispatchProc? _callback;

        /// <summary>
        /// Captures the SharpHook dispatch callback so tests can deliver synthetic native events
        /// </summary>
        /// <param name="dispatchProc">Managed callback registered by SharpHook</param>
        /// <param name="userData">Native user-data value unused by the fake</param>
        public void SetDispatchProc(DispatchProc? dispatchProc, nint userData) => _callback = dispatchProc;

        /// <summary>
        /// Signals that input can be delivered and blocks the fake hook thread until it is stopped
        /// </summary>
        /// <returns>A success result after the fixture loop is released</returns>
        public UioHookResult Run()
        {
            _ready.Set();
            _stop.Wait();
            return UioHookResult.Success;
        }

        /// <summary>
        /// Uses the shared fake loop for keyboard-only startup
        /// </summary>
        /// <returns>A success result after the shared loop is released</returns>
        public UioHookResult RunKeyboard() => Run();
        /// <summary>
        /// Uses the shared fake loop for mouse-only startup
        /// </summary>
        /// <returns>A success result after the shared loop is released</returns>
        public UioHookResult RunMouse() => Run();

        /// <summary>
        /// Releases the fake hook loop so the owning service can shut down
        /// </summary>
        /// <returns>A success result after signaling the stop gate</returns>
        public UioHookResult Stop()
        {
            _stop.Set();
            return UioHookResult.Success;
        }

        /// <summary>
        /// Dispatches a synthetic key event and reports whether the service requested suppression
        /// </summary>
        /// <param name="type">Native key press or release event type</param>
        /// <param name="key">Physical key sent by the provider</param>
        /// <param name="mask">Native modifier state included with the event</param>
        /// <returns>True when the service requests suppression of the synthetic key event</returns>
        public bool Key(EventType type, KeyCode key, ModifierMask mask) =>
            Dispatch(new UioHookEvent
            {
                Type = type,
                Mask = mask,
                Keyboard = new KeyboardEventData { KeyCode = key }
            });

        /// <summary>
        /// Dispatches a synthetic primary mouse press to exercise pointer invalidation
        /// </summary>
        public void Click() => Dispatch(new UioHookEvent
        {
            Type = EventType.MousePressed,
            Mouse = new MouseEventData { Button = MouseButton.Button1 }
        });

        /// <summary>
        /// Waits for hook readiness and reports the suppression flag written by SharpHook
        /// </summary>
        /// <param name="evt">Synthetic native event passed by reference to the callback</param>
        /// <returns>True when the hook marks the event for suppression</returns>
        private bool Dispatch(UioHookEvent evt)
        {
            Assert.True(_ready.Wait(TimeSpan.FromSeconds(5)));
            _callback!(ref evt, 0);
            return (evt.Reserved & EventReservedValueMask.SuppressEvent) != 0;
        }

        /// <summary>
        /// Releases the synchronization gates after the owning hook service has stopped
        /// </summary>
        public void Dispose()
        {
            _stop.Dispose();
            _ready.Dispose();
        }
    }
}
