using ClipboardPal.Core.Abstractions;
using ClipboardPal.Platform;

namespace ClipboardPal.Tests;

public sealed class PasteDispatchTests
{
    /// <summary>
    /// Checks that missing Accessibility permission is reported only when automatic paste needs it
    /// </summary>
    /// <param name="automaticallyPaste">Whether automatic paste is enabled</param>
    /// <param name="accessibilityGranted">Whether macOS Accessibility permission is available</param>
    /// <param name="hasElement">Whether the original focused element was captured</param>
    /// <param name="expected">Expected feedback, or null if no fallback applies</param>
    [Theory]
    [InlineData(true, false, false, PasteResult.AccessibilityRequired)]
    [InlineData(true, true, false, PasteResult.ManualPaste)]
    [InlineData(false, false, false, PasteResult.ManualPaste)]
    [InlineData(false, true, true, PasteResult.ManualPaste)]
    [InlineData(true, true, true, null)]
    public void ManualPasteFeedbackOnlyAsksForPermissionIfNeeded(
        bool automaticallyPaste, bool accessibilityGranted, bool hasElement, PasteResult? expected)
    {
        Assert.Equal(expected, PasteDispatch.GetManualFallback(
            foreground: 2, targetPid: 1, ownPid: 2, targetRunning: true, requestCurrent: true,
            automaticallyPaste, accessibilityGranted, hasElement));
    }

    /// <summary>
    /// Checks that loss of the intended target or request suppresses permission prompts and manual-paste hints
    /// </summary>
    /// <param name="foreground">Simulated foreground process</param>
    /// <param name="requestCurrent">Whether the paste request is still current</param>
    /// <param name="targetRunning">Whether its target process is alive</param>
    [Theory]
    [InlineData(2, false, true)]
    [InlineData(2, true, false)]
    [InlineData(3, true, true)]
    public void StaleClipboardIntentClosedTargetOrAnotherForegroundAppSuppressesFeedback(
        int foreground, bool requestCurrent, bool targetRunning)
    {
        Assert.Equal(PasteResult.Rejected, PasteDispatch.GetManualFallback(
            foreground, targetPid: 1, ownPid: 2, targetRunning, requestCurrent,
            automaticallyPaste: true, accessibilityGranted: false, hasFocusedElement: false));
    }

    /// <summary>
    /// Checks that an invalid, local, or unreachable process receives no focus attempt or pasted text
    /// </summary>
    /// <param name="targetPid">Simulated target process identifier</param>
    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task MissingOwnOrUnreachableProcessDoesNotDispatch(int targetPid)
    {
        var desktop = new Desktop { Foreground = 1 };
        Assert.False(await desktop.PasteAsync(targetPid: targetPid));
        Assert.Equal(0, desktop.FocusAttempts);
        Assert.Equal(("", ""), (desktop.First, desktop.Second));
    }

    /// <summary>
    /// Switches foreground to an unrelated app during restore and checks neither field receives content
    /// </summary>
    [Fact]
    public async Task AnotherApplicationTakingFocusDuringRestoreDoesNotReceivePaste()
    {
        var desktop = new Desktop { Foreground = 2 };
        desktop.Restore = () => desktop.Foreground = 3;

        Assert.False(await desktop.PasteAsync());
        Assert.Equal(1, desktop.FocusAttempts);
        Assert.Equal(("", ""), (desktop.First, desktop.Second));
    }

    /// <summary>
    /// Advances a fake clock when the original app never activates and checks no global paste is posted
    /// </summary>
    [Fact]
    public async Task ActivationTimeoutDoesNotFallBackToGlobalPaste()
    {
        var desktop = new Desktop { Foreground = 2 };
        desktop.Restore = () => { };

        Assert.False(await desktop.PasteAsync(timeProvider: new DeadlineClock()));
        Assert.Equal(1, desktop.FocusAttempts);
        Assert.Equal(("", ""), (desktop.First, desktop.Second));
    }

    /// <summary>
    /// Leaves the same app active with the wrong focused field and checks that paste is rejected
    /// </summary>
    [Fact]
    public async Task DifferentFieldOrWindowInOriginalAppRejectsPaste()
    {
        var desktop = new Desktop { OriginalFieldFocused = false };
        Assert.False(await desktop.PasteAsync());
        Assert.Equal(("", ""), (desktop.First, desktop.Second));
    }

    /// <summary>
    /// Changes foreground during the Accessibility check and confirms the reported focus match cannot authorize paste
    /// </summary>
    [Fact]
    public async Task ForegroundChangingDuringAccessibilityReadRejectsPaste()
    {
        var desktop = new Desktop();
        desktop.MatchFocus = () =>
        {
            desktop.Foreground = 3;
            return PasteFocus.Matches;
        };

        Assert.False(await desktop.PasteAsync());
        Assert.Equal(("", ""), (desktop.First, desktop.Second));
    }

    /// <summary>
    /// Invalidates the pending request during focus validation and checks that nothing is pasted
    /// </summary>
    [Fact]
    public async Task ChangedClipboardRevisionOrPointerPressRejectsPendingPaste()
    {
        var desktop = new Desktop();
        var current = true;
        desktop.MatchFocus = () =>
        {
            current = false;
            return PasteFocus.Matches;
        };

        Assert.False(await desktop.PasteAsync(isCurrent: () => current));
        Assert.Equal(("", ""), (desktop.First, desktop.Second));
    }

    /// <summary>
    /// Supplies different before and after clipboard revisions and checks that external text cannot be pasted by the earlier intent
    /// </summary>
    [Fact]
    public async Task ClipboardChangedAfterTheWriteCannotTurnIntoThePastedClip()
    {
        var desktop = new Desktop { Clip = "external-value" };
        const long receiptFromOwnWrite = 41;
        const long clipboardRevisionAfterAwait = 42;
        Assert.False(await desktop.PasteAsync(isCurrent: () => PasteDispatch.MatchesClipboardRevision(
            receiptFromOwnWrite, () => clipboardRevisionAfterAwait, requireReceipt: true)));
        Assert.Equal(("", ""), (desktop.First, desktop.Second));
    }

    /// <summary>
    /// Checks that an unknown write revision causes rejection only for platforms that require a receipt
    /// </summary>
    /// <param name="requireReceipt">Whether the platform must supply a write revision</param>
    /// <param name="expected">Whether revision validation should pass</param>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void MissingClipboardReceiptDisablesMacPasteWithoutBreakingPlatformsWithoutReceipts(
        bool requireReceipt, bool expected) =>
        Assert.Equal(expected, PasteDispatch.MatchesClipboardRevision(
            ClipboardRevision.Unknown, () => 42, requireReceipt));

    /// <summary>
    /// Simulates release of the final held modifier and checks focus is restored once and exactly one clip is pasted
    /// </summary>
    [Fact]
    public async Task ReleaseOfPhysicalModifiersAllowsExactlyOnePaste()
    {
        var readCount = 0;
        var desktop = new Desktop { Foreground = 2, ModifiersDown = () => ++readCount == 1 };

        Assert.True(await desktop.PasteAsync());
        Assert.Equal(1, desktop.FocusAttempts);
        Assert.Equal(("synthetic-clip", ""), (desktop.First, desktop.Second));
    }

    /// <summary>
    /// Keeps modifiers held through the deadline and checks that focus and both fields remain untouched
    /// </summary>
    [Fact]
    public async Task HeldModifiersExpireWithoutReturningFocusOrPasting()
    {
        var desktop = new Desktop { Foreground = 2, ModifiersDown = () => true };

        Assert.False(await desktop.PasteAsync(timeProvider: new DeadlineClock()));
        Assert.Equal(0, desktop.FocusAttempts);
        Assert.Equal(("", ""), (desktop.First, desktop.Second));
    }

    /// <summary>
    /// Makes focus temporarily unavailable after activation and checks that a later exact match permits a single paste
    /// </summary>
    [Fact]
    public async Task ActivationMayNeedOneRunLoopTurnToExposeTheOriginalFieldAgain()
    {
        var readCount = 0;
        var desktop = new Desktop
        {
            Foreground = 2,
            MatchFocus = () => ++readCount == 1 ? PasteFocus.Unavailable : PasteFocus.Matches
        };

        Assert.True(await desktop.PasteAsync());
        Assert.Equal(1, desktop.FocusAttempts);
        Assert.Equal(("synthetic-clip", ""), (desktop.First, desktop.Second));
    }

    /// <summary>
    /// Starts a second paste intent to cancel the first, then checks that only the second choice reaches the original field
    /// </summary>
    [Fact]
    public async Task ASecondExplicitChoiceCancelsThePendingFirstChoice()
    {
        var gate = new PasteActionGate();
        var desktop = new Desktop { Foreground = 2, ModifiersDown = () => true };
        var first = gate.Begin();
        var pending = desktop.PasteAsync(cancellationToken: first.Token);
        Assert.False(pending.IsCompleted);

        var second = gate.Begin();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        gate.Complete(first);
        Assert.False(second.IsCancellationRequested);

        desktop.ModifiersDown = () => false;
        desktop.Clip = "second-choice";
        Assert.True(await desktop.PasteAsync(cancellationToken: second.Token));
        gate.Complete(second);
        Assert.Equal(("second-choice", ""), (desktop.First, desktop.Second));
    }

    /// <summary>
    /// Cancels an armed action as the panel reopens and checks the old action cannot paste
    /// </summary>
    [Fact]
    public async Task ReopeningPanelRevokesThePreviousAction()
    {
        var gate = new PasteActionGate();
        var desktop = new Desktop { Foreground = 2, ModifiersDown = () => true };
        var first = gate.Begin();
        var pending = desktop.PasteAsync(cancellationToken: first.Token);
        Assert.False(pending.IsCompleted);
        gate.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        gate.Complete(first);
        Assert.Equal(("", ""), (desktop.First, desktop.Second));
    }

    private sealed class DeadlineClock : TimeProvider
    {
        private long _timestamp;
        /// <summary>
        /// Advances monotonic time by one second per read to exercise deadlines without waiting for wall-clock time
        /// </summary>
        public override long GetTimestamp() => _timestamp += TimestampFrequency;
    }

    private sealed class Desktop
    {
        public int Foreground { get; set; } = 1;
        public bool OriginalFieldFocused { get; set; } = true;
        public Func<bool> ModifiersDown { get; set; } = () => false;
        public Func<PasteFocus>? MatchFocus { get; set; }
        public Action? Restore { get; set; }
        public int FocusAttempts { get; private set; }
        public string Clip { get; set; } = "synthetic-clip";
        public string First { get; private set; } = "";
        public string Second { get; private set; } = "";

        /// <summary>
        /// Calls the real paste dispatcher against a simulated desktop and records typed text in memory
        /// </summary>
        /// <param name="targetPid">Process selected for paste</param>
        /// <param name="isCurrent">Optional predicate that tracks whether the request is current</param>
        /// <param name="cancellationToken">Token that revokes the pending paste</param>
        /// <param name="timeProvider">Optional clock for deadline scenarios</param>
        public Task<bool> PasteAsync(
            int targetPid = 1,
            Func<bool>? isCurrent = null,
            CancellationToken cancellationToken = default,
            TimeProvider? timeProvider = null) =>
            PasteDispatch.TryPostAsync(targetPid, ownPid: 2, () => Foreground, RestoreFocus,
                ModifiersDown, MatchFocus ?? (() => OriginalFieldFocused ? PasteFocus.Matches : PasteFocus.Changed),
                TypeInFocusedField,
                isCurrent ?? (() => true), cancellationToken, timeProvider);

        /// <summary>
        /// Counts the focus restore attempt and applies the configured desktop transition, defaulting to the original app
        /// </summary>
        private void RestoreFocus()
        {
            FocusAttempts++;
            if (Restore is { } restore)
                restore();
            else
                Foreground = 1;
        }

        /// <summary>
        /// Records the current clipboard payload in the original or wrong field according to the simulated focus state
        /// </summary>
        private bool TypeInFocusedField()
        {
            if (Foreground == 1 && OriginalFieldFocused)
                First += Clip;
            else
                Second += Clip;
            return true;
        }
    }
}
