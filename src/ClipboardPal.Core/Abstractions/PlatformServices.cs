using ClipboardPal.Core.Models;

namespace ClipboardPal.Core.Abstractions;

/// <summary>Watches OS clipboard and raises captures as <see cref="ClipItem"/>.</summary>
public interface IClipboardWatcher : IAsyncDisposable
{
    event Action<ClipItem>? ItemCaptured;

    /// <summary>Ignore clipboard changes for a short window (self-writes).</summary>
    /// <param name="duration">How long capture callbacks for clipboard changes should be suppressed</param>
    void SuppressFor(TimeSpan duration);

    /// <summary>Returns the revision owned by this write, or -1 when the platform cannot identify it.</summary>
    /// <param name="text">The plain-text clipboard payload</param>
    /// <param name="cancellationToken">Cancellation for the clipboard write</param>
    /// <returns>The owned clipboard revision, or -1 when unavailable</returns>
    Task<long> SetTextAsync(string text, CancellationToken cancellationToken = default);

    /// <summary>Returns the revision owned by this write, or -1 when the platform cannot identify it.</summary>
    /// <param name="pngBytes">The PNG image to publish to the clipboard</param>
    /// <param name="cancellationToken">Cancellation for the clipboard write</param>
    /// <returns>The owned clipboard revision, or -1 when unavailable</returns>
    Task<long> SetImageAsync(byte[] pngBytes, CancellationToken cancellationToken = default);

}

public interface IGlobalHotkeyService : IAsyncDisposable
{
    bool IsInstalled { get; }
    bool PanelVisible { get; set; }

    /// <summary>
    /// True while the user is still physically holding any modifier (Shift/Ctrl/Alt/Meta).
    /// A quick-slot paste is triggered mid-chord — Cmd+Shift are down at that exact moment — so
    /// the synthetic Cmd+V would reach the target app as Cmd+Shift+V, which several apps bind to
    /// something else entirely (VS Code / Cursor: "Markdown: Open Preview"). The paste path waits
    /// on this before injecting.
    /// </summary>
    bool AnyModifierDown { get; }
    /// <summary>Advances when a physical pointer press or new non-modifier key press arrives.</summary>
    long InputSequence { get; }

    event Action? HotkeyPressed;
    event Action? ScreenshotHotkeyPressed;
    event Action<int>? QuickSlotPressed;
    event Action<bool>? QuickChordChanged;
    event Action? QuickModeCycle;
    event Action? QuickModeCommit;

    /// <summary>Screen-pixel coordinates of a primary mouse button press.</summary>
    event Action<int, int>? MousePressed;

    /// <summary>
    /// Routes input to the settings shortcut picker until a chord is captured or the picker ends
    /// </summary>
    /// <param name="onCaptured">Callback for the selected chord, or null when the user cancels with Escape</param>
    void BeginCapture(Action<HotkeySpec?> onCaptured);
    /// <summary>
    /// Releases the picker callback so input returns to normal hotkey handling
    /// </summary>
    void EndCapture();
    /// <summary>
    /// Checks for a shortcut conflict using the platform's interpretation of key names and modifiers
    /// </summary>
    /// <param name="first">The first configured shortcut</param>
    /// <param name="second">The second configured shortcut</param>
    /// <returns>True when the two shortcuts match the same native chord</returns>
    bool AreEquivalent(HotkeySpec first, HotkeySpec second);
    /// <summary>Checks an individual binding without installing it or requesting platform permissions.</summary>
    bool SupportsShortcut(HotkeySpec shortcut) => shortcut.IsComplete;
    /// <summary>
    /// Updates the quick-slot chord state after the panel changes visibility
    /// </summary>
    void RecheckChord();
}

public interface IPasteService
{
    /// <summary>
    /// Remembers the application selected for paste before the clipboard panel takes focus
    /// </summary>
    /// <param name="panelWindow">The optional native window handle that identifies the panel</param>
    /// <returns>A captured native target, or null when the target cannot be established</returns>
    IPasteTarget? CaptureForegroundTarget(nint panelWindow = default);

    /// <summary>
    /// Attempts paste dispatch subject to the target, platform, and continued validity of the request
    /// </summary>
    /// <param name="target">The foreground target captured before opening the panel, when available</param>
    /// <param name="automaticPasteEnabled">Whether the user permits automatic key injection</param>
    /// <param name="isCurrent">Checks that the input and clipboard revision still belong to this request</param>
    /// <param name="cancellationToken">Cancellation for foreground waits and dispatch</param>
    /// <returns>The dispatch outcome, including a manual fallback when the platform supports it</returns>
    Task<PasteResult> PasteToAsync(
        IPasteTarget? target, bool automaticPasteEnabled, Func<bool> isCurrent, CancellationToken cancellationToken);

    /// <summary>Returns focus to the previous app when ClipboardPal still owns it.</summary>
    /// <param name="target">The foreground target to restore, if one was captured</param>
    void RestoreFocus(IPasteTarget? target);
}

public interface IPasteTarget : IDisposable;

public enum PasteResult
{
    Rejected,
    Posted,
    ManualPaste,
    AccessibilityRequired
}

public interface IAutostartService
{
    bool IsEnabled { get; }
    /// <summary>
    /// Updates the operating system's preference for launching the app at login
    /// </summary>
    /// <param name="enabled">Whether ClipboardPal should launch automatically</param>
    void SetEnabled(bool enabled);
}

public interface IForegroundAppService
{
    /// <summary>Returns a best-effort display name for the foreground application.</summary>
    /// <param name="cancellationToken">Cancellation for the foreground application lookup</param>
    /// <returns>The application display name, or null when no reliable name was obtained</returns>
    Task<string?> GetForegroundProcessNameAsync(CancellationToken cancellationToken);
}

/// <summary>Last known global pointer position (updated by the hotkey hook).</summary>
public interface IPointerTracker
{
    /// <summary>
    /// Reads the last position reported by the global input hook
    /// </summary>
    /// <param name="x">The horizontal coordinate in screen pixels when available</param>
    /// <param name="y">The vertical coordinate in screen pixels when available</param>
    /// <returns>True after the hook has reported a pointer position</returns>
    bool TryGetPosition(out int x, out int y);
}

public interface IUiDispatcher
{
    /// <summary>
    /// Enqueues a UI callback for a caller that does not need to await completion
    /// </summary>
    /// <param name="action">The callback that owns UI state</param>
    void Post(Action action);
    /// <summary>
    /// Schedules UI work for a caller that needs to resume after it finishes
    /// </summary>
    /// <param name="action">The callback that owns UI state</param>
    Task InvokeAsync(Action action);
    /// <summary>
    /// Schedules deferrable work on the UI thread, falling back to normal scheduling by default
    /// </summary>
    /// <param name="action">The callback that may run after higher-priority UI work</param>
    Task InvokeBackgroundAsync(Action action) => InvokeAsync(action);
    /// <summary>True when the caller is already on the UI thread.</summary>
    /// <returns>True if the calling thread can access UI state directly</returns>
    bool CheckAccess();
}
