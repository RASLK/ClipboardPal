using System.ComponentModel;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using SharpHook;
using SharpHook.Native;
using SharpHook.Providers;

namespace ClipboardPal.Platform;

/// <summary>
/// Cross-platform global hotkeys + pointer tracking via SharpHook (libuiohook).
/// </summary>
public sealed class SharpHookHotkeyService : IGlobalHotkeyService, IPointerTracker
{
    private readonly AppSettings _settings;
    private readonly IUiDispatcher _dispatcher;
    private readonly IGlobalHook _hook;
    private readonly HashSet<KeyCode> _down = [];
    private readonly HashSet<KeyCode> _suppressed = [];
    // The native hook writes the key state. The UI also reads it while a command is pending.
    private readonly Lock _downGate = new();
    private volatile ModifierMask _mask;

    private long _chordState;
    // Every visibility change advances the panel session; the low bit is its visibility.
    private int _panelSession;
    private int _quickModeSession;
    private long _pointerPressSequence;
    private long _inputSequence;
    /// <summary>
    /// Pairs an Enter ordinal with the input sequence used to validate a later UI action
    /// </summary>
    /// <param name="Ordinal">The number of physical first Enter presses observed</param>
    /// <param name="Sequence">The global input sequence assigned to this press</param>
    private sealed record EnterReceipt(long Ordinal, long Sequence);
    private volatile EnterReceipt _enter = new(0, 0);

    // Publish the key and modifier set together. The native callback must never combine two revisions.
    /// <summary>
    /// Publishes the configured chord and its native key as one snapshot for the hook callback
    /// </summary>
    /// <param name="Spec">The configured shortcut, including its modifier set</param>
    /// <param name="Code">The resolved native primary key</param>
    private sealed record Shortcut(HotkeySpec Spec, KeyCode Code);
    private volatile Shortcut? _panelShortcut;
    private volatile Shortcut? _screenshotShortcut;
    private volatile Action<HotkeySpec?>? _capture;
    private volatile Action? _screenshotEscapeHandler;
    private volatile Func<bool>? _cancelRecordingPreparation;
    private volatile RecordingKeyboardSession? _recordingKeyboard;
    private Task? _runTask;
    private int _pointerX;
    private int _pointerY;
    private int _hasPointer;

    public bool IsInstalled => _runTask is { IsCompleted: false };
    internal event Action? HookStopped;
    public bool PanelVisible
    {
        get => IsVisible(Volatile.Read(ref _panelSession));
        set
        {
            if (value != PanelVisible)
            {
                Interlocked.Increment(ref _panelSession);
            }
        }
    }

    public long InputSequence => Interlocked.Read(ref _inputSequence);
    internal long EnterPresses => _enter.Ordinal;

    // On X11 the record stream may lag behind the focused window's event stream.
    // Compare ordinals rather than accepting whichever Enter the hook sees next.
    /// <summary>
    /// Waits for the matching hook receipt while the listener and panel are active, then rejects newer input
    /// </summary>
    /// <param name="expected">The Enter ordinal expected by the UI</param>
    /// <param name="token">Cancellation for the polling wait</param>
    /// <returns>The matching input sequence, or null when the event is stale or unavailable</returns>
    internal async Task<long?> GetEnterReceiptAsync(long expected, CancellationToken token)
    {
        while (EnterPresses < expected && IsInstalled && PanelVisible)
            await Task.Delay(8, token).ConfigureAwait(false);
        var receipt = _enter;
        return receipt.Ordinal == expected && PanelVisible && InputSequence == receipt.Sequence ? receipt.Sequence : null;
    }

    /// <summary>
    /// Interprets the low bit of a panel generation as visibility
    /// </summary>
    /// <param name="session">The captured panel session value</param>
    /// <returns>True when that generation represents an open panel</returns>
    private static bool IsVisible(int session) => (session & 1) != 0;

    internal Action? ScreenshotEscapeHandler
    {
        get => _screenshotEscapeHandler;
        set => _screenshotEscapeHandler = value;
    }

    internal Func<bool>? CancelRecordingPreparation
    {
        get => _cancelRecordingPreparation;
        set => _cancelRecordingPreparation = value;
    }

    internal RecordingKeyboardSession? RecordingKeyboard
    {
        get => _recordingKeyboard;
        set => _recordingKeyboard = value;
    }

    /// <summary>Reserves exact function-key chords without taking the configured panel or still-capture shortcut.</summary>
    /// <returns>The pause, discard and stop bindings, or null while the hook is inactive</returns>
    internal RecordingKeyboardBindings? CreateRecordingKeyboardBindings()
    {
        if (!IsInstalled)
        {
            return null;
        }

        var panel = _panelShortcut;
        var capture = _settings.ScreenshotHotkeyEnabled ? _screenshotShortcut : null;
        KeyCode[] candidates = [KeyCode.VcF8, KeyCode.VcF9, KeyCode.VcF10, KeyCode.VcF11, KeyCode.VcF12];
        var available = candidates.Where(key => !UsesRecordingChord(panel, key) && !UsesRecordingChord(capture, key)).ToArray();
        if (capture is not null && (panel is null || !AreEquivalent(panel.Spec, capture.Spec)))
        {
            return new RecordingKeyboardBindings(
                Pause: available[0],
                Discard: available[1],
                AlternateStop: null,
                StopLabel: capture.Spec.ToString());
        }

        return new RecordingKeyboardBindings(
            Pause: available[0],
            Discard: available[1],
            AlternateStop: available[2],
            StopLabel: RecordingKeyboardBindings.Label(available[2]));
    }

    /// <summary>Matches the function-key chord while excluding plain input and system screenshot modifiers.</summary>
    /// <param name="shortcut">The configured shortcut to compare, if any</param>
    /// <param name="key">The function-key candidate for a recording command</param>
    /// <returns>True when the shortcut uses the same primary key with Ctrl and Shift only</returns>
    private static bool UsesRecordingChord(Shortcut? shortcut, KeyCode key) =>
        shortcut is { Spec: { Ctrl: true, Shift: true, Alt: false, Meta: false } } && shortcut.Code == key;

    /// <summary>Read from the hook thread's bookkeeping; safe to poll from the UI thread.</summary>
    public bool AnyModifierDown
    {
        get
        {
            var mask = _mask;
            if (mask.HasShift() || mask.HasCtrl() || mask.HasAlt() || mask.HasMeta())
            {
                return true;
            }
            lock (_downGate)
                return _down.Any(IsModifier);
        }
    }

    public event Action? HotkeyPressed;
    public event Action? ScreenshotHotkeyPressed;
    public event Action<int>? QuickSlotPressed;
    public event Action<bool>? QuickChordChanged;
    public event Action? QuickModeCycle;
    public event Action? QuickModeCommit;
    public event Action<int, int>? MousePressed;

    /// <summary>
    /// Starts listening for native hotkeys and pointer events through SharpHook's default provider
    /// </summary>
    /// <param name="settings">The live hotkey settings</param>
    /// <param name="dispatcher">The dispatcher used to deliver UI actions</param>
    public SharpHookHotkeyService(AppSettings settings, IUiDispatcher dispatcher)
        : this(settings, dispatcher, UioHookProvider.Instance)
    {
    }

    /// <summary>
    /// Registers synchronous native callbacks before attempting to start the hook
    /// </summary>
    /// <param name="settings">The live hotkey settings</param>
    /// <param name="dispatcher">The dispatcher used to deliver UI actions</param>
    /// <param name="hookProvider">The native hook provider</param>
    internal SharpHookHotkeyService(AppSettings settings, IUiDispatcher dispatcher, IGlobalHookProvider hookProvider)
    {
        _settings = settings;
        _dispatcher = dispatcher;
        RefreshHotkeyCodes();
        _settings.PropertyChanged += OnSettingsChanged;
        // SuppressEvent must be set inside the native callback. A TaskPoolGlobalHook returns
        // before any handler runs, so hotkey presses could also reach the focused application.
        _hook = new SimpleGlobalHook(hookProvider);
        _hook.KeyPressed += OnKeyPressed;
        _hook.KeyReleased += OnKeyReleased;
        _hook.MouseMoved += OnMouseMoved;
        _hook.MouseDragged += OnMouseMoved;
        _hook.MousePressed += OnMousePressed;

        try
        {
            _runTask = _hook.RunAsync();
            _ = ObserveHookAsync(_runTask);
        }
        catch
        {
            // The application remains accessible from the tray if the OS denied the hook.
        }
    }

    /// <summary>
    /// Observes listener completion and posts a state-only notification to the UI
    /// </summary>
    /// <param name="listener">The listener run task</param>
    private async Task ObserveHookAsync(Task listener)
    {
        try { await listener.ConfigureAwait(false); }
        catch (Exception) { /* Publish only the hook state, never the received input. */ }
        _dispatcher.Post(() => HookStopped?.Invoke());
    }

    /// <summary>
    /// Routes key presses to hotkey capture until completion or explicit cancellation
    /// </summary>
    /// <param name="onCaptured">The callback that receives the new chord or null on Escape</param>
    public void BeginCapture(Action<HotkeySpec?> onCaptured) => _capture = onCaptured;
    /// <summary>
    /// Leaves capture mode without publishing a chord
    /// </summary>
    public void EndCapture() => _capture = null;

    /// <summary>Uses the same native key mapping for diagnostics, editing and dispatch.</summary>
    /// <param name="shortcut">The configured chord to resolve</param>
    /// <returns>True when the configured chord resolves to a supported native key with modifiers</returns>
    public bool SupportsShortcut(HotkeySpec shortcut) => ResolveShortcut(shortcut) is not null;
    /// <summary>
    /// Refreshes visible quick-slot availability from the latest modifier and panel state
    /// </summary>
    public void RecheckChord() => UpdateChord();

    /// <summary>
    /// Compares valid configured chords after resolving digit aliases
    /// </summary>
    /// <param name="first">The first configured chord</param>
    /// <param name="second">The second configured chord</param>
    /// <returns>True when both modifier sets and resolved key codes match</returns>
    public bool AreEquivalent(HotkeySpec first, HotkeySpec second) =>
        first.Meta == second.Meta && first.Shift == second.Shift &&
        first.Ctrl == second.Ctrl && first.Alt == second.Alt &&
        ResolveShortcut(first) is { } primary && ResolveShortcut(second)?.Code == primary.Code;

    /// <summary>
    /// Reads the latest pointer position reported by the native hook
    /// </summary>
    /// <param name="x">Receives the pointer's desktop X coordinate</param>
    /// <param name="y">Receives the pointer's desktop Y coordinate</param>
    /// <returns>True after a pointer event has been observed</returns>
    public bool TryGetPosition(out int x, out int y)
    {
        if (Volatile.Read(ref _hasPointer) != 1)
        {
            x = y = 0;
            return false;
        }

        x = Volatile.Read(ref _pointerX);
        y = Volatile.Read(ref _pointerY);
        return true;
    }

    /// <summary>
    /// Publishes mouse motion or drag coordinates for readers outside the hook thread
    /// </summary>
    /// <param name="sender">The hook raising the event</param>
    /// <param name="e">The native pointer event</param>
    private void OnMouseMoved(object? sender, MouseHookEventArgs e)
    {
        Volatile.Write(ref _pointerX, e.Data.X);
        Volatile.Write(ref _pointerY, e.Data.Y);
        Volatile.Write(ref _hasPointer, 1);
    }

    /// <summary>
    /// Invalidates pending keyboard actions on a physical mouse press and reports coordinates for primary-button presses
    /// </summary>
    /// <param name="sender">The hook raising the event</param>
    /// <param name="e">The native button event</param>
    private void OnMousePressed(object? sender, MouseHookEventArgs e)
    {
        if (e.IsEventSimulated)
        {
            return;
        }

        Interlocked.Increment(ref _pointerPressSequence);
        Interlocked.Increment(ref _inputSequence);
        _quickModeSession = 0;
        if (e.Data.Button is not SharpHook.Native.MouseButton.Button1)
        {
            return;
        }

        Volatile.Write(ref _pointerX, e.Data.X);
        Volatile.Write(ref _pointerY, e.Data.Y);
        Volatile.Write(ref _hasPointer, 1);
        MousePressed?.Invoke(e.Data.X, e.Data.Y);
    }

    /// <summary>
    /// Processes each physical key press, suppresses handled shortcuts, and queues any matching UI action
    /// </summary>
    /// <param name="sender">The hook raising the event</param>
    /// <param name="e">The native keyboard press</param>
    private void OnKeyPressed(object? sender, KeyboardHookEventArgs e)
    {
        if (e.IsEventSimulated)
        {
            return;
        }

        var key = e.Data.KeyCode;
        bool firstPress;
        lock (_downGate)
            firstPress = _down.Add(key);
        _mask = e.RawEvent.Mask;
        // Advance the input sequence only once per physical non-modifier press, even if the OS repeats it
        if (firstPress && !IsModifier(key))
        {
            var input = Interlocked.Increment(ref _inputSequence);
            if (key is KeyCode.VcEnter or KeyCode.VcNumPadEnter)
            {
                _enter = new EnterReceipt(_enter.Ordinal + 1, input);
            }
        }

        if (_suppressed.Contains(key))
        {
            e.SuppressEvent = true;
            return;
        }

        if (_capture is not null)
        {
            Suppress(e);
            HandleCapture(key);
            return;
        }

        UpdateChord();
        if (!firstPress)
        {
            return;
        }

        if (key == KeyCode.VcEscape && !AnyModifierDown)
        {
            if (CancelRecordingPreparation?.Invoke() == true)
            {
                _quickModeSession = 0;
                Suppress(e);
                return;
            }
            if (ScreenshotEscapeHandler is { } escapeHandler)
            {
                _quickModeSession = 0;
                Suppress(e);
                _dispatcher.Post(() =>
                {
                    if (ReferenceEquals(ScreenshotEscapeHandler, escapeHandler))
                    {
                        escapeHandler();
                    }
                });
                return;
            }
        }

        var session = Volatile.Read(ref _panelSession);
        if (_panelShortcut is { } panel && key == panel.Code && ModifiersMatch(panel.Spec))
        {
            Suppress(e);
            NeutralizeMetaIfNeeded();

            if (IsVisible(session) && _settings.QuickModeEnabled)
            {
                _quickModeSession = session;
                PostForPanel(session, () => QuickModeCycle?.Invoke());
                return;
            }

            PostForPanel(session, () => HotkeyPressed?.Invoke());
            return;
        }

        if (_settings.ScreenshotHotkeyEnabled && _screenshotShortcut is { } capture &&
            key == capture.Code && ModifiersMatch(capture.Spec))
        {
            _quickModeSession = 0;
            Suppress(e);
            NeutralizeMetaIfNeeded();
            if (RecordingKeyboard is { } recording)
            {
                PostRecordingCommand(recording, RecordingKeyboardCommand.Stop);
            }
            else
            {
                _dispatcher.Post(() => ScreenshotHotkeyPressed?.Invoke());
            }
            return;
        }

        if (RecordingKeyboard is { } keyboard && _mask.HasCtrl() && _mask.HasShift() &&
            !_mask.HasAlt() && !_mask.HasMeta() && keyboard.Bindings.GetCommand(key) is { } recordingCommand)
        {
            _quickModeSession = 0;
            Suppress(e);
            PostRecordingCommand(keyboard, recordingCommand);
            return;
        }

        // A bare digit must still reach the search box. Only a digit in the visible slot chord
        // invokes a clip action.
        if (AreQuickSlotsAvailable(session) && TryDigitSlot(key, out var slot))
        {
            // An explicit slot choice supersedes a quick-mode cycle in the same chord.
            _quickModeSession = 0;
            Suppress(e);
            NeutralizeMetaIfNeeded();
            PostForPanel(session, () => QuickSlotPressed?.Invoke(slot), requireCurrentInput: true);
            return;
        }

        if (!IsModifier(key))
        {
            _quickModeSession = 0;
        }
    }

    /// <summary>
    /// Releases tracked keys, mirrors suppression, and commits quick mode once its modifiers are all up
    /// </summary>
    /// <param name="sender">The hook raising the event</param>
    /// <param name="e">The native keyboard release</param>
    private void OnKeyReleased(object? sender, KeyboardHookEventArgs e)
    {
        if (e.IsEventSimulated)
        {
            return;
        }

        bool allUp;
        lock (_downGate)
        {
            _down.Remove(e.Data.KeyCode);
            allUp = _down.Count == 0;
        }

        var mask = e.RawEvent.Mask;
        if (allUp)
        {
            mask = ModifierMask.None;
        }

        _mask = mask;
        e.SuppressEvent = _suppressed.Remove(e.Data.KeyCode);
        UpdateChord();

        var session = Volatile.Read(ref _panelSession);
        if (_quickModeSession == 0 || !IsVisible(session))
        {
            return;
        }

        if (_quickModeSession != session || !_settings.QuickModeEnabled)
        {
            _quickModeSession = 0;
            return;
        }

        var hk = _settings.Hotkey;
        if ((hk.Meta && mask.HasMeta()) || (hk.Shift && mask.HasShift()) ||
            (hk.Ctrl && mask.HasCtrl()) || (hk.Alt && mask.HasAlt()))
        {
            return;
        }

        _quickModeSession = 0;
        PostForPanel(session, () => QuickModeCommit?.Invoke(), requireCurrentInput: true);
    }

    /// <summary>
    /// Suppresses the current key down and remembers to suppress its later release
    /// </summary>
    /// <param name="e">The keyboard event being handled</param>
    private void Suppress(KeyboardHookEventArgs e)
    {
        _suppressed.Add(e.Data.KeyCode);
        e.SuppressEvent = true;
    }

    /// <summary>Delivers a recorded command only while its original keyboard owner is registered.</summary>
    /// <param name="owner">The original recording session that owns the command</param>
    /// <param name="command">The command to execute if the session still owns the hook</param>
    private void PostRecordingCommand(RecordingKeyboardSession owner, RecordingKeyboardCommand command)
    {
        _dispatcher.Post(() =>
        {
            if (ReferenceEquals(RecordingKeyboard, owner))
            {
                owner.Execute(command);
            }
        });
    }

    /// <summary>
    /// Posts a panel command that is discarded after a visibility change, pointer press, or optionally any newer input
    /// </summary>
    /// <param name="session">The panel session that owns the command</param>
    /// <param name="action">The command to run on the UI thread</param>
    /// <param name="requireCurrentInput">Whether newer keyboard input also invalidates it</param>
    private void PostForPanel(int session, Action action, bool requireCurrentInput = false)
    {
        var pointerSequence = Interlocked.Read(ref _pointerPressSequence);
        var inputSequence = InputSequence;
        _dispatcher.Post(() =>
        {
            if (Volatile.Read(ref _panelSession) == session &&
                Interlocked.Read(ref _pointerPressSequence) == pointerSequence &&
                (!requireCurrentInput || InputSequence == inputSequence))
            {
                action();
            }
        });
    }

    /// <summary>
    /// Builds a captured chord when a non-modifier key arrives with a modifier held
    /// </summary>
    /// <param name="key">The physical key observed by the listener</param>
    private void HandleCapture(KeyCode key)
    {
        if (key == KeyCode.VcUndefined || IsModifier(key))
        {
            return;
        }

        // Esc always cancels capture and restores the previous hotkey (null callback arg).
        if (key == KeyCode.VcEscape)
        {
            CompleteCapture(null);
            return;
        }

        var spec = new HotkeySpec
        {
            Meta = IsMetaDown(),
            Shift = _mask.HasShift(),
            Ctrl = _mask.HasCtrl(),
            Alt = _mask.HasAlt(),
            KeyName = FromKeyCode(key)
        };
        if (!spec.HasModifier)
        {
            return;
        }

        if (spec.Meta)
        {
            NeutralizeMetaIfNeeded();
        }
        CompleteCapture(spec);
    }

    /// <summary>
    /// Disarms capture before dispatching its result to the UI
    /// </summary>
    /// <param name="spec">The captured chord, or null when Escape cancels capture</param>
    private void CompleteCapture(HotkeySpec? spec)
    {
        var callback = _capture;
        _capture = null;
        if (callback is null)
        {
            return;
        }
        _dispatcher.Post(() => callback(spec));
    }

    /// <summary>
    /// Posts a quick-slot visibility update only when the current chord activation changes
    /// </summary>
    private void UpdateChord()
    {
        var session = Volatile.Read(ref _panelSession);
        var active = AreQuickSlotsAvailable(session);
        var state = ((long)session << 1) | (active ? 1L : 0L);
        if (Interlocked.Exchange(ref _chordState, state) == state)
        {
            return;
        }
        _dispatcher.Post(() =>
        {
            if (session == Volatile.Read(ref _panelSession) && active == AreQuickSlotsAvailable(session))
            {
                QuickChordChanged?.Invoke(active);
            }
        });
    }

    // A modifier-less hotkey should not arm slots while the panel is idle.
    /// <summary>
    /// Checks whether the open panel, settings, and held modifiers allow digit shortcuts
    /// </summary>
    /// <param name="session">The captured panel session</param>
    /// <returns>True when the quick-slot chord is active</returns>
    private bool AreQuickSlotsAvailable(int session) =>
        IsVisible(session) && _settings.QuickSlotsEnabled &&
        _panelShortcut is { } panel && ModifiersMatch(panel.Spec);

    /// <summary>
    /// Requires the native modifier mask to match every configured modifier in the chord
    /// </summary>
    /// <param name="hk">The configured hotkey to compare</param>
    /// <returns>True when no required modifier is missing and no extra modifier is held</returns>
    private bool ModifiersMatch(HotkeySpec hk) =>
        IsMetaDown() == hk.Meta &&
        _mask.HasShift() == hk.Shift &&
        _mask.HasCtrl() == hk.Ctrl &&
        _mask.HasAlt() == hk.Alt;

    /// <summary>
    /// Reads the platform's Meta modifier bit from the active native mask
    /// </summary>
    /// <returns>True when a Meta key is held</returns>
    private bool IsMetaDown() => _mask.HasMeta();

    /// <summary>
    /// Recognizes both left and right variants of the four chord modifiers
    /// </summary>
    /// <param name="key">The native key code</param>
    /// <returns>True for Shift, Control, Alt, or Meta</returns>
    private static bool IsModifier(KeyCode key) => key is
        KeyCode.VcLeftShift or KeyCode.VcRightShift or
        KeyCode.VcLeftControl or KeyCode.VcRightControl or
        KeyCode.VcLeftAlt or KeyCode.VcRightAlt or
        KeyCode.VcLeftMeta or KeyCode.VcRightMeta;

    /// <summary>
    /// Maps top-row digits to visible slots, with zero used for the tenth slot
    /// </summary>
    /// <param name="key">The native key code</param>
    /// <param name="slot">Receives the one-based slot index, or zero when unmatched</param>
    /// <returns>True when the key belongs to a slot</returns>
    private static bool TryDigitSlot(KeyCode key, out int slot)
    {
        slot = key switch
        {
            KeyCode.Vc1 => 1,
            KeyCode.Vc2 => 2,
            KeyCode.Vc3 => 3,
            KeyCode.Vc4 => 4,
            KeyCode.Vc5 => 5,
            KeyCode.Vc6 => 6,
            KeyCode.Vc7 => 7,
            KeyCode.Vc8 => 8,
            KeyCode.Vc9 => 9,
            KeyCode.Vc0 => 10,
            _ => 0
        };
        return slot != 0;
    }

    /// <summary>Observes chord replacement only while the native listener is owned by this service.</summary>
    /// <param name="sender">The publisher of the settings change notification</param>
    /// <param name="args">The notification identifying the changed setting</param>
    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(AppSettings.Hotkey) or nameof(AppSettings.ScreenshotHotkey))
        {
            RefreshHotkeyCodes();
        }
    }

    /// <summary>Resolves both bindings outside the native keyboard callback.</summary>
    private void RefreshHotkeyCodes()
    {
        _panelShortcut = ResolveShortcut(_settings.Hotkey);
        _screenshotShortcut = ResolveShortcut(_settings.ScreenshotHotkey);
    }

    /// <summary>Normalizes saved digit aliases and leaves malformed or unsupported chords inactive.</summary>
    /// <param name="spec">The configured key name and modifier set</param>
    /// <returns>The configured chord paired with a native key, or null when the chord is invalid</returns>
    private static Shortcut? ResolveShortcut(HotkeySpec spec)
    {
        var name = spec.KeyName;
        // Enum.TryParse also accepts comma-separated combinations. One global chord has one primary key.
        if (!spec.HasModifier || string.IsNullOrWhiteSpace(name) || name.Contains(','))
        {
            return null;
        }
        var keyName = name.Length == 2 && (name[0] is 'D' or 'd') && char.IsAsciiDigit(name[1])
            ? name[1..]
            : name;
        return Enum.TryParse<KeyCode>("Vc" + keyName, ignoreCase: true, out var key) &&
               key != KeyCode.VcUndefined && !IsModifier(key) ? new Shortcut(spec, key) : null;
    }

    /// <summary>
    /// Formats a native key into the key-name form stored in settings
    /// </summary>
    /// <param name="key">The native key code</param>
    /// <returns>The stored name, with digit keys using a D prefix</returns>
    private static string FromKeyCode(KeyCode key)
    {
        var s = key.ToString();
        if (s.StartsWith("Vc", StringComparison.Ordinal) && s.Length == 3 && char.IsLetter(s[2]))
        {
            return s[2].ToString();
        }
        if (s.StartsWith("Vc", StringComparison.Ordinal) && s.Length == 3 && char.IsDigit(s[2]))
        {
            return "D" + s[2];
        }
        return s.StartsWith("Vc", StringComparison.Ordinal) ? s[2..] : s;
    }

    /// <summary>
    /// Emits a neutral F24 pair while Windows Meta is down to prevent Start from opening on release
    /// </summary>
    private void NeutralizeMetaIfNeeded()
    {
        // Only Windows needs a neutral key to suppress its Start menu. On X11 our
        // synthetic F24 comes back as real input and cancels the very slot being used.
        if (!OperatingSystem.IsWindows() || !IsMetaDown())
        {
            return;
        }
        try
        {
            var sim = new EventSimulator();
            sim.SimulateKeyPress(KeyCode.VcF24);
            sim.SimulateKeyRelease(KeyCode.VcF24);
        }
        catch
        {
            // ignore
        }
    }

    /// <summary>
    /// Unsubscribes native callbacks, disposes the hook, and awaits listener completion
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        RecordingKeyboard = null;
        _settings.PropertyChanged -= OnSettingsChanged;
        _hook.KeyPressed -= OnKeyPressed;
        _hook.KeyReleased -= OnKeyReleased;
        _hook.MouseMoved -= OnMouseMoved;
        _hook.MouseDragged -= OnMouseMoved;
        _hook.MousePressed -= OnMousePressed;
        _hook.Dispose();
        if (_runTask is not null)
        {
            try { await _runTask.ConfigureAwait(false); } catch { /* ignore */ }
        }
    }
}
