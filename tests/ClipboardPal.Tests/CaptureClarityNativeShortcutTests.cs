using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Platform;
using SharpHook.Native;

namespace ClipboardPal.Tests;

public sealed class CaptureClarityNativeShortcutTests
{
    /// <summary>Nonactivating overlays must not take copy from a focused app on another display.</summary>
    [Fact]
    public async Task NativeCopyKeyRemainsWithTheFocusedApplicationDuringCapture()
    {
        using var native = new PasteHotkeyTests.NativeHook();
        var ui = new QueuedUi();
        await using var service = new SharpHookHotkeyService(new AppSettings(), ui, native);
        var escapes = 0;
        service.ScreenshotEscapeHandler = () => escapes++;
        Assert.False(Press(native, ModifierMask.LeftMeta));
        native.Click();
        Assert.False(native.Key(EventType.KeyPressed, KeyCode.VcC, ModifierMask.RightMeta));
        Assert.False(native.Key(EventType.KeyPressed, KeyCode.VcC, ModifierMask.RightMeta));
        Assert.False(native.Key(EventType.KeyReleased, KeyCode.VcC, ModifierMask.None));
        Assert.False(Press(native, ModifierMask.LeftCtrl));
        ui.Drain();
        Assert.Equal(0, escapes);
        Assert.True(native.Key(EventType.KeyPressed, KeyCode.VcEscape, ModifierMask.None));
        Assert.True(native.Key(EventType.KeyReleased, KeyCode.VcEscape, ModifierMask.None));
        ui.Drain();
        Assert.Equal(1, escapes);
    }

    /// <summary>Verifies that suppression covers a complete native copy press.</summary>
    /// <param name="native">Synthetic hook receiving the events</param>
    /// <param name="modifiers">Native modifier state at the time of the press</param>
    /// <returns>Whether both input events were suppressed</returns>
    private static bool Press(PasteHotkeyTests.NativeHook native, ModifierMask modifiers)
    {
        bool suppressed = native.Key(EventType.KeyPressed, KeyCode.VcC, modifiers);
        Assert.Equal(suppressed, native.Key(EventType.KeyReleased, KeyCode.VcC, ModifierMask.None));
        return suppressed;
    }

    private sealed class QueuedUi : IUiDispatcher
    {
        private readonly Queue<Action> _queue = [];

        /// <summary>Adds a callback to the test dispatcher.</summary>
        public void Post(Action action) => _queue.Enqueue(action);

        /// <summary>Queues a dispatcher invocation until the test sends the next input.</summary>
        public Task InvokeAsync(Action action)
        {
            Post(action);
            return Task.CompletedTask;
        }

        /// <summary>Reports that test callbacks use the test thread as the dispatcher.</summary>
        public bool CheckAccess() => true;

        /// <summary>Processes queued input after the test has updated the active owner.</summary>
        public void Drain()
        {
            while (_queue.TryDequeue(out var callback))
            {
                callback();
            }
        }
    }
}
