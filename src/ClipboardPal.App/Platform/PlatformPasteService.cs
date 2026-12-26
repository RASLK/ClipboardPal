using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using ClipboardPal.Core.Abstractions;

namespace ClipboardPal.Platform;

public sealed class PlatformPasteService : IPasteService
{
    /// <summary>
    /// Captures the external foreground target before the ClipboardPal panel takes focus
    /// </summary>
    /// <param name="panelWindow">The panel window handle used to exclude the panel on X11</param>
    /// <returns>The platform-specific target, or null when no native target was captured</returns>
    public IPasteTarget? CaptureForegroundTarget(nint panelWindow = default)
    {
        if (OperatingSystem.IsMacOS())
            return MacPasteTarget.Capture();

        if (OperatingSystem.IsWindows())
            return WindowsPaste.CaptureForegroundTarget();

        return X11Paste.IsSession ? X11Paste.Capture((nuint)panelWindow) : null;
    }

    /// <summary>
    /// Asks the native backend to restore the captured target subject to its foreground checks
    /// </summary>
    /// <param name="target">The target captured before opening the panel</param>
    public void RestoreFocus(IPasteTarget? target)
    {
        if (OperatingSystem.IsMacOS() && target is MacPasteTarget macTarget)
        {
            if (MacPasteTarget.GetFrontmostProcessId() == Environment.ProcessId)
                macTarget.ReturnFocus();
        }
        else if (OperatingSystem.IsWindows() && target is WindowsPasteTarget windowsTarget)
        {
            WindowsPaste.TryRestoreFocus(windowsTarget);
        }
        else if (X11Paste.IsSession && target is X11PasteTarget x11Target)
        {
            X11Paste.RestoreFocus(x11Target);
        }
    }

    /// <summary>
    /// Checks a Windows window against both parts of the stored target identity
    /// </summary>
    /// <param name="target">The captured paste target</param>
    /// <param name="window">The window to compare</param>
    /// <returns>True when both the native window and PID match</returns>
    internal static bool IsWindowsTargetWindow(IPasteTarget? target, nint window) =>
        OperatingSystem.IsWindows() && target is WindowsPasteTarget windowsTarget &&
        WindowsPaste.MatchesWindow(windowsTarget, window);

    /// <summary>
    /// Dispatches an eligible paste through the active platform and reports its delivery or manual fallback
    /// </summary>
    /// <param name="target">The target captured before opening the panel</param>
    /// <param name="automaticPasteEnabled">Whether key injection is enabled</param>
    /// <param name="isCurrent">A check that the user request and clipboard write are still current</param>
    /// <param name="cancellationToken">Cancellation for foreground waits and dispatch</param>
    /// <returns>The paste dispatch result</returns>
    public async Task<PasteResult> PasteToAsync(
        IPasteTarget? target, bool automaticPasteEnabled, Func<bool> isCurrent, CancellationToken cancellationToken)
    {
        if (OperatingSystem.IsMacOS())
        {
            if (target is not MacPasteTarget macTarget)
                return PasteResult.Rejected;

            var fallback = PasteDispatch.GetManualFallback(
                MacPasteTarget.GetFrontmostProcessId(), macTarget.ProcessId, Environment.ProcessId,
                macTarget.IsRunning, !cancellationToken.IsCancellationRequested && isCurrent(),
                automaticPasteEnabled, MacPasteTarget.AccessibilityGranted, macTarget.CanPaste);
            if (fallback is { } result)
                return result;

            var posted = await PasteDispatch.TryPostAsync(
                macTarget.ProcessId, Environment.ProcessId,
                MacPasteTarget.GetFrontmostProcessId, macTarget.ReturnFocus,
                MacPasteTarget.ModifiersDown, macTarget.ReadFocus,
                macTarget.PostPaste, isCurrent, cancellationToken);
            return posted ? PasteResult.Posted : PasteResult.Rejected;
        }

        if (!automaticPasteEnabled)
            return PasteResult.Rejected;

        if (OperatingSystem.IsWindows())
            return target is WindowsPasteTarget windowsTarget && isCurrent() &&
                   await WindowsPaste.PasteAsync(windowsTarget, isCurrent, cancellationToken)
                ? PasteResult.Posted
                : PasteResult.Rejected;

        return await PasteOnLinuxAsync(X11Paste.IsSession, target, isCurrent, cancellationToken);
    }

    /// <summary>
    /// Allows automatic dispatch only to a captured target in a native X11 session.
    /// Without a verified destination, a successful key simulation could paste into
    /// a different application and incorrectly advance the queue.
    /// </summary>
    internal static Task<PasteResult> PasteOnLinuxAsync(bool x11Session, IPasteTarget? target,
        Func<bool> isCurrent, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested || !isCurrent())
        {
            return Task.FromResult(PasteResult.Rejected);
        }
        return x11Session && target is X11PasteTarget x11Target
            ? X11Paste.PasteAsync(x11Target, isCurrent, cancellationToken)
            : Task.FromResult(PasteResult.ManualPaste);
    }
}

/// <summary>
/// Captures a Win32 foreground window and its owner, with optional native keyboard focus
/// </summary>
/// <param name="Window">The previously focused window</param>
/// <param name="ProcessId">The process that owned it when captured</param>
internal sealed record WindowsPasteTarget(nint Window, uint ProcessId) : IPasteTarget
{
    internal WindowsPasteFocus Focus { get; init; }
    internal bool RequireFieldFocus { get; init; }
    internal bool HasVerifiedFocus => Focus.IsKnown;

    /// <summary>
    /// Compares a live Win32 window identity with the snapshot
    /// </summary>
    /// <param name="window">The live window handle</param>
    /// <param name="processId">The live window's process ID</param>
    /// <returns>True when both parts of the identity match</returns>
    public bool Matches(nint window, uint processId) => window == Window && processId == ProcessId;

    /// <summary>Checks the dispatch focus after the foreground window and process have been validated.</summary>
    internal bool CanPostWithFocus(WindowsPasteFocus focus) =>
        !RequireFieldFocus || (HasVerifiedFocus && focus == Focus);

    /// <summary>
    /// Permits activation while ClipboardPal owns the foreground and the target still belongs to the captured process
    /// </summary>
    /// <param name="foregroundProcessId">The process currently in the foreground</param>
    /// <param name="targetProcessId">The process currently owning the target handle</param>
    /// <param name="ownProcessId">ClipboardPal's process ID</param>
    /// <returns>True when activation may be attempted</returns>
    public bool CanActivateFrom(uint foregroundProcessId, uint targetProcessId, uint ownProcessId) =>
        foregroundProcessId == ownProcessId && targetProcessId == ProcessId;

    /// <summary>
    /// Completes target disposal; the Win32 snapshot holds no owned handle
    /// </summary>
    public void Dispose() { }
}

/// <summary>Identifies the Win32 window that owns keyboard focus and the thread that owns that window.</summary>
/// <remarks>Multiple logical controls can share one native HWND. Their focus changes are not visible here.</remarks>
/// <param name="Window">The focused window handle.</param>
/// <param name="ThreadId">The focused window's owning thread ID.</param>
internal readonly record struct WindowsPasteFocus(nint Window, uint ThreadId)
{
    internal bool IsKnown => Window != 0 && ThreadId != 0;
}

[SupportedOSPlatform("windows")]
file static class WindowsPaste
{
    /// <summary>
    /// Reads the Win32 foreground window before capture, restoration, or injection
    /// </summary>
    /// <returns>The foreground window or zero</returns>
    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    /// <summary>
    /// Resolves the current identity of a Win32 window handle
    /// </summary>
    /// <param name="hWnd">The window being queried</param>
    /// <param name="processId">Receives the process ID</param>
    /// <returns>The window thread ID, or zero on failure</returns>
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hWnd, out uint processId);

    /// <summary>Reads the active and focused windows from a specific GUI thread's input queue.</summary>
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetGUIThreadInfo(uint threadId, ref GUITHREADINFO info);

    /// <summary>Checks whether the focused window belongs to the foreground window's child hierarchy.</summary>
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsChild(nint parent, nint window);

    /// <summary>
    /// Requests that User32 move a window to the foreground
    /// </summary>
    /// <param name="hWnd">The target window</param>
    /// <returns>True when the window was brought to the foreground</returns>
    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hWnd);

    /// <summary>
    /// Submits the complete Ctrl-V gesture in one Win32 keyboard input batch
    /// </summary>
    /// <param name="nInputs">The event count</param>
    /// <param name="pInputs">The native input array</param>
    /// <param name="cbSize">The native INPUT structure size</param>
    /// <returns>The count of events inserted</returns>
    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const ushort VK_CONTROL = 0x11;
    private const ushort VK_V = 0x56;

    [StructLayout(LayoutKind.Sequential)]
    private struct GUITHREADINFO
    {
        public uint Size;
        public uint Flags;
        public nint ActiveWindow;
        public nint FocusWindow;
        public nint CaptureWindow;
        public nint MenuOwner;
        public nint MoveSizeWindow;
        public nint CaretWindow;
        public RECT Caret;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion u;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public MOUSEINPUT mi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public nint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public nint dwExtraInfo;
    }

    /// <summary>
    /// Looks up the owning process only for a valid window and a successful User32 result
    /// </summary>
    /// <param name="window">The native window handle</param>
    /// <returns>The process ID or zero</returns>
    private static uint GetProcessId(nint window) =>
        window != 0 && GetWindowThreadProcessId(window, out var processId) != 0 ? processId : 0;

    /// <summary>
    /// Captures the external foreground window and its native keyboard focus before the panel takes focus
    /// </summary>
    /// <returns>The external target, or null if no eligible window is active</returns>
    public static WindowsPasteTarget? CaptureForegroundTarget()
    {
        var window = GetForegroundWindow();
        if (window == 0)
        {
            return null;
        }

        var threadId = GetWindowThreadProcessId(window, out var processId);
        if (threadId == 0 || processId == 0 || processId == Environment.ProcessId)
        {
            return null;
        }

        var focus = ReadFocus(window, processId, threadId);
        return GetForegroundWindow() == window ? new WindowsPasteTarget(window, processId) { Focus = focus } : null;
    }

    /// <summary>Reads native keyboard focus only within the given active window and owning process.</summary>
    private static WindowsPasteFocus ReadFocus(nint window, uint processId, uint threadId)
    {
        var info = new GUITHREADINFO { Size = (uint)Marshal.SizeOf<GUITHREADINFO>() };
        if (!GetGUIThreadInfo(threadId, ref info) || info.ActiveWindow != window || info.FocusWindow == 0 ||
            (info.FocusWindow != window && !IsChild(window, info.FocusWindow)))
        {
            return default;
        }

        var focusThread = GetWindowThreadProcessId(info.FocusWindow, out var focusProcess);
        return focusThread != 0 && focusProcess == processId
            ? new WindowsPasteFocus(info.FocusWindow, focusThread)
            : default;
    }

    /// <summary>
    /// Rechecks a candidate window against the captured handle and its live owner
    /// </summary>
    /// <param name="target">The captured target</param>
    /// <param name="window">The current window handle</param>
    /// <returns>True while both the handle and its owner match</returns>
    public static bool MatchesWindow(WindowsPasteTarget target, nint window) =>
        target.Matches(window, GetProcessId(window));

    /// <summary>
    /// Restores focus only when ClipboardPal is still foreground and the window identity still matches
    /// </summary>
    /// <param name="target">The captured target to restore</param>
    /// <returns>True when the target already has focus or restoration succeeds</returns>
    public static bool TryRestoreFocus(WindowsPasteTarget target)
    {
        var foreground = GetForegroundWindow();
        var foregroundProcessId = GetProcessId(foreground);
        return target.Matches(foreground, foregroundProcessId) ||
            (target.CanActivateFrom(foregroundProcessId, GetProcessId(target.Window), (uint)Environment.ProcessId) &&
             GetForegroundWindow() == foreground &&
             SetForegroundWindow(target.Window));
    }

    /// <summary>
    /// Restores the target, waits briefly, and revalidates the foreground and request before submitting Ctrl-V
    /// </summary>
    /// <param name="target">The captured Windows destination</param>
    /// <param name="isCurrent">A check for a still-current request and clipboard</param>
    /// <param name="cancellationToken">Cancellation for the wait or injection</param>
    /// <returns>True when User32 inserts the complete input batch</returns>
    public static async Task<bool> PasteAsync(
        WindowsPasteTarget target, Func<bool> isCurrent, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if ((target.RequireFieldFocus && !target.HasVerifiedFocus) || !isCurrent() || !TryRestoreFocus(target))
        {
            return false;
        }

        await Task.Delay(120, cancellationToken).ConfigureAwait(false);
        var inputs = new[]
        {
            Key(VK_CONTROL, up: false),
            Key(VK_V, up: false),
            Key(VK_V, up: true),
            Key(VK_CONTROL, up: true)
        };
        var inputSize = Marshal.SizeOf<INPUT>();
        cancellationToken.ThrowIfCancellationRequested();
        if (!isCurrent())
        {
            return false;
        }

        var foreground = GetForegroundWindow();
        if (foreground == 0 || foreground != target.Window)
        {
            return false;
        }

        var threadId = GetWindowThreadProcessId(foreground, out var processId);
        if (threadId == 0 || processId != target.ProcessId)
        {
            return false;
        }

        var focus = target.RequireFieldFocus ? ReadFocus(foreground, processId, threadId) : default;
        return target.CanPostWithFocus(focus) && GetForegroundWindow() == foreground &&
               SendInput((uint)inputs.Length, inputs, inputSize) == inputs.Length;
    }

    /// <summary>
    /// Builds one key transition in the native INPUT union
    /// </summary>
    /// <param name="vk">The Win32 virtual key code</param>
    /// <param name="up">Whether to emit a key-up event</param>
    /// <returns>The Win32 keyboard input structure</returns>
    private static INPUT Key(ushort vk, bool up) => new()
    {
        type = INPUT_KEYBOARD,
        u = new InputUnion
        {
            ki = new KEYBDINPUT
            {
                wVk = vk,
                dwFlags = up ? KEYEVENTF_KEYUP : 0
            }
        }
    };
}
