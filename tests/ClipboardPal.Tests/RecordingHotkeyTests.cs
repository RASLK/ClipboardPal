using System.Collections.Concurrent;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Platform;
using SharpHook.Native;

namespace ClipboardPal.Tests;

public sealed class RecordingHotkeyTests
{
    private const ModifierMask Chord = ModifierMask.LeftCtrl | ModifierMask.LeftShift;

    /// <summary>Keeps ordinary input, functional media keys and macOS screenshot chords outside the temporary commands.</summary>
    [Fact]
    public async Task OnlyTheAdvertisedPhysicalChordIsHandledByTheActiveOwner()
    {
        using var native = new PasteHotkeyTests.NativeHook();
        var ui = new RecordingUi();
        await using var service = new SharpHookHotkeyService(new AppSettings
        {
            ScreenshotHotkey = new HotkeySpec { Meta = false, Ctrl = true, Shift = false, KeyName = "V" }
        }, ui, native);
        var bindings = Assert.IsType<RecordingKeyboardBindings>(service.CreateRecordingKeyboardBindings());
        Assert.Equal("Ctrl+Shift+F8", bindings.PauseLabel);
        Assert.Equal("Ctrl+Shift+F9", bindings.DiscardLabel);
        Assert.Equal("Ctrl + V", bindings.StopLabel);
        Assert.False(Press(native, KeyCode.VcF8, Chord));

        int screenshotCalls = 0;
        service.ScreenshotHotkeyPressed += () => screenshotCalls++;
        var actions = new List<RecordingKeyboardCommand>();
        service.RecordingKeyboard = new RecordingKeyboardSession(bindings, actions.Add);
        Assert.False(Press(native, KeyCode.VcF8, ModifierMask.None));
        Assert.False(Press(native, KeyCode.VcF8, Chord | ModifierMask.LeftAlt));
        Assert.False(Press(native, KeyCode.VcV, Chord));
        Assert.False(Press(native, KeyCode.VcEscape, ModifierMask.None));
        Assert.False(Press(native, KeyCode.Vc3, ModifierMask.LeftMeta | ModifierMask.LeftShift));
        Assert.False(Press(native, KeyCode.Vc4, ModifierMask.LeftMeta | ModifierMask.LeftShift | ModifierMask.LeftCtrl));
        Assert.False(Press(native, KeyCode.VcLeftControl, Chord));

        Assert.True(Press(native, bindings.Pause, ModifierMask.RightCtrl | ModifierMask.RightShift));
        Assert.True(Press(native, bindings.Discard, Chord));
        Assert.True(Press(native, KeyCode.VcV, ModifierMask.LeftCtrl));
        ui.Drain();
        Assert.Equal([RecordingKeyboardCommand.TogglePause, RecordingKeyboardCommand.Discard, RecordingKeyboardCommand.Stop], actions);
        Assert.Equal(0, screenshotCalls);

        service.RecordingKeyboard = null;
        Assert.False(Press(native, bindings.Discard, Chord));
        Assert.True(Press(native, KeyCode.VcV, ModifierMask.LeftCtrl));
        ui.Drain();
        Assert.Equal(1, screenshotCalls);
    }

    /// <summary>Preserves configured shortcuts and keeps held or queued input out of a successor.</summary>
    /// <param name="sameShortcut">Whether panel activation and screenshot capture share the same configured shortcut</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BindingConflictsAndRepeatsRespectTheCurrentOwner(bool sameShortcut)
    {
        using var native = new PasteHotkeyTests.NativeHook();
        var ui = new RecordingUi();
        await using var service = new SharpHookHotkeyService(new AppSettings
        {
            Hotkey = new HotkeySpec { Meta = false, Ctrl = true, Shift = true, KeyName = "F8" },
            ScreenshotHotkey = new HotkeySpec { Meta = false, Ctrl = true, Shift = true, KeyName = sameShortcut ? "F8" : "F9" }
        }, ui, native);
        var bindings = Assert.IsType<RecordingKeyboardBindings>(service.CreateRecordingKeyboardBindings());
        Assert.Equal(sameShortcut ? KeyCode.VcF9 : KeyCode.VcF10, bindings.Pause);
        Assert.Equal(sameShortcut ? KeyCode.VcF10 : KeyCode.VcF11, bindings.Discard);
        Assert.Equal(sameShortcut ? KeyCode.VcF11 : (KeyCode?)null, bindings.AlternateStop);
        int panels = 0;
        service.HotkeyPressed += () => panels++;
        Assert.True(Press(native, KeyCode.VcF8, Chord));
        Assert.False(native.Key(EventType.KeyPressed, bindings.Pause, Chord));

        var paused = new List<RecordingKeyboardCommand>();
        service.RecordingKeyboard = new RecordingKeyboardSession(bindings, _ => throw new InvalidOperationException());
        Assert.False(native.Key(EventType.KeyPressed, bindings.Pause, Chord));
        Assert.False(native.Key(EventType.KeyReleased, bindings.Pause, ModifierMask.None));
        Assert.True(native.Key(EventType.KeyPressed, bindings.Pause, Chord));
        Assert.True(native.Key(EventType.KeyPressed, bindings.Pause, Chord));
        service.RecordingKeyboard = new RecordingKeyboardSession(bindings, paused.Add);
        Assert.True(native.Key(EventType.KeyReleased, bindings.Pause, ModifierMask.None));
        ui.Drain();
        Assert.Empty(paused);
        Assert.Equal(1, panels);

        Assert.True(Press(native, bindings.Pause, Chord));
        Assert.True(Press(native, sameShortcut ? bindings.AlternateStop!.Value : KeyCode.VcF9, Chord));
        ui.Drain();
        Assert.Equal([RecordingKeyboardCommand.TogglePause, RecordingKeyboardCommand.Stop], paused);
    }

    /// <summary>Checks suppression at both ends of a physical key press.</summary>
    /// <param name="native">Synthetic native hook that receives both key events</param>
    /// <param name="key">Physical key sent in the press and release</param>
    /// <param name="mask">Modifiers held during the press</param>
    /// <returns>Whether the hook suppressed the press and the matching release</returns>
    private static bool Press(PasteHotkeyTests.NativeHook native, KeyCode key, ModifierMask mask)
    {
        bool pressed = native.Key(EventType.KeyPressed, key, mask);
        Assert.Equal(pressed, native.Key(EventType.KeyReleased, key, ModifierMask.None));
        return pressed;
    }

    private sealed class RecordingUi : IUiDispatcher
    {
        private readonly ConcurrentQueue<Action> _queued = new();

        /// <summary>Queues a hook callback for explicit execution by the test.</summary>
        /// <param name="action">Callback queued until the fixture explicitly drains its dispatcher</param>
        public void Post(Action action) => _queued.Enqueue(action);

        /// <summary>Reports dispatcher ownership for the test caller.</summary>
        /// <returns>Always <see langword="true"/> for this synthetic dispatcher</returns>
        public bool CheckAccess() => true;

        /// <summary>Rejects synchronous dispatch, which the recording hook never uses.</summary>
        /// <param name="action">Callback passed to the unsupported synchronous route</param>
        public Task InvokeAsync(Action action) => throw new NotSupportedException();

        /// <summary>Runs all recorded UI callbacks in delivery order.</summary>
        internal void Drain()
        {
            while (_queued.TryDequeue(out var callback))
            {
                callback();
            }
        }
    }
}
