using ClipboardPal.Core.Abstractions;

namespace ClipboardPal.Platform;

internal enum PasteFocus
{
    Unavailable,
    Changed,
    Matches
}

internal static class PasteDispatch
{
    // The target may take a run-loop turn to become key after panel deactivation.
    private static readonly TimeSpan FocusTimeout = TimeSpan.FromMilliseconds(350);
    private static readonly TimeSpan ModifierTimeout = TimeSpan.FromMilliseconds(600);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(15);

    /// <summary>
    /// Checks that a paste receipt still identifies the current clipboard write
    /// </summary>
    /// <param name="receipt">The revision recorded by the write</param>
    /// <param name="currentRevision">A reader for the live platform revision</param>
    /// <param name="requireReceipt">Whether an unknown write revision disallows dispatch</param>
    /// <returns>True when the receipt matches or is optional and unknown</returns>
    public static bool MatchesClipboardRevision(long receipt, Func<long> currentRevision, bool requireReceipt) =>
        receipt == ClipboardRevision.Unknown ? !requireReceipt : receipt == currentRevision();

    /// <summary>
    /// Determines whether macOS can attempt an automatic paste
    /// </summary>
    /// <param name="foreground">The current foreground PID</param>
    /// <param name="targetPid">The captured target PID</param>
    /// <param name="ownPid">ClipboardPal's process ID</param>
    /// <param name="targetRunning">Whether the target application is running</param>
    /// <param name="requestCurrent">Whether the request and its clipboard revision are still current</param>
    /// <param name="automaticallyPaste">Whether automatic paste is enabled</param>
    /// <param name="accessibilityGranted">Whether the process can read accessibility focus</param>
    /// <param name="hasFocusedElement">Whether the target snapshot includes a focused element</param>
    /// <returns>A rejection or manual fallback result, or null when dispatch may proceed</returns>
    public static PasteResult? GetManualFallback(
        int foreground, int targetPid, int ownPid, bool targetRunning, bool requestCurrent,
        bool automaticallyPaste, bool accessibilityGranted, bool hasFocusedElement)
    {
        if (!requestCurrent || !targetRunning || targetPid <= 0 || targetPid == ownPid ||
            (foreground != targetPid && foreground != ownPid))
            return PasteResult.Rejected;

        if (!automaticallyPaste)
            return PasteResult.ManualPaste;

        if (!accessibilityGranted)
            return PasteResult.AccessibilityRequired;

        return hasFocusedElement ? null : PasteResult.ManualPaste;
    }

    /// <summary>
    /// Waits for modifiers and restores focus within bounded windows before checking the captured field and posting paste
    /// </summary>
    /// <param name="targetPid">The captured destination PID</param>
    /// <param name="ownPid">ClipboardPal's process ID</param>
    /// <param name="foreground">A reader for the current foreground PID</param>
    /// <param name="returnFocus">A callback to reactivate the captured app</param>
    /// <param name="modifiersDown">A check for still-held modifiers</param>
    /// <param name="readFocus">A check of focus against the captured target</param>
    /// <param name="postPaste">A callback to send the native paste event</param>
    /// <param name="isCurrent">A check for a still-current request and clipboard</param>
    /// <param name="cancellationToken">Cancellation for the wait and final dispatch</param>
    /// <param name="timeProvider">An optional clock for the two polling deadlines</param>
    /// <returns>True only when the native paste callback accepts the request</returns>
    public static async Task<bool> TryPostAsync(
        int targetPid,
        int ownPid,
        Func<int> foreground,
        Action returnFocus,
        Func<bool> modifiersDown,
        Func<PasteFocus> readFocus,
        Func<bool> postPaste,
        Func<bool> isCurrent,
        CancellationToken cancellationToken,
        TimeProvider? timeProvider = null)
    {
        if (targetPid <= 0 || targetPid == ownPid)
            return false;

        timeProvider ??= TimeProvider.System;
        var started = timeProvider.GetTimestamp();
        while (modifiersDown())
        {
            if (!RequestIsCurrent() || !TargetIsReachable() ||
                timeProvider.GetElapsedTime(started) >= ModifierTimeout)
                return false;

            await Task.Delay(PollInterval, timeProvider, cancellationToken);
        }

        if (!RequestIsCurrent() || !TargetIsReachable())
            return false;

        var restoringFocus = foreground() == ownPid;
        if (restoringFocus)
            returnFocus();

        started = timeProvider.GetTimestamp();
        while (true)
        {
            if (!RequestIsCurrent() || !TargetIsReachable())
                return false;

            if (foreground() == targetPid)
            {
                var focus = readFocus();
                if (focus == PasteFocus.Matches)
                    return RequestIsCurrent() && foreground() == targetPid &&
                           !modifiersDown() && postPaste();

                if (!restoringFocus || focus == PasteFocus.Changed)
                    return false;
            }

            if (timeProvider.GetElapsedTime(started) >= FocusTimeout)
                return false;

            await Task.Delay(PollInterval, timeProvider, cancellationToken);
        }

        // Combine cancellation with the caller's check for a superseded request
        bool RequestIsCurrent() => !cancellationToken.IsCancellationRequested && isCurrent();

        // Abort as soon as foreground focus moves to an unrelated application
        bool TargetIsReachable()
        {
            var pid = foreground();
            return pid == targetPid || pid == ownPid;
        }
    }
}
