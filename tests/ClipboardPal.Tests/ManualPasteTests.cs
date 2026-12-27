using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Platform;

namespace ClipboardPal.Tests;

public sealed class ManualPasteTests
{
    /// <summary>Exercises the Linux dispatch boundary without opening a display or posting any key.</summary>
    [Theory]
    [InlineData(false, false, false, true, PasteResult.ManualPaste)]
    [InlineData(false, true, false, true, PasteResult.ManualPaste)]
    [InlineData(true, false, false, true, PasteResult.ManualPaste)]
    [InlineData(true, true, false, true, PasteResult.ManualPaste)]
    [InlineData(false, false, false, false, PasteResult.Rejected)]
    [InlineData(true, false, true, true, PasteResult.Rejected)]
    public async Task UnverifiedDestinationCannotPost(bool x11, bool captured, bool cancelled, bool current,
        PasteResult expected)
    {
        // A zero clipboard owner is rejected before any display access in the native X11 backend.
        using var target = captured ? new X11PasteTarget(1, 2, 3) : null;
        var actual = await PlatformPasteService.PasteOnLinuxAsync(x11, target, () => current,
            new CancellationToken(cancelled));
        Assert.Equal(expected, actual);
    }

    /// <summary>Uses the target's own paste command without recommending a Mac shortcut on other platforms.</summary>
    [Fact]
    public void EveryLanguageHasAManualDestinationHint()
    {
        var localizer = new LocalizationService();
        var hints = new HashSet<string>();
        foreach (var language in Enum.GetValues<UiLanguage>())
        {
            localizer.SetLanguage(language);
            var hint = localizer["paste.manual.chooseWindow"];
            Assert.DoesNotContain("⌘", hint);
            Assert.DoesNotContain("paste.manual", hint);
            Assert.False(string.IsNullOrWhiteSpace(hint));
            Assert.True(hints.Add(hint));
        }
    }

    /// <summary>Simulates a clipboard replacement during X11 activation without using an X server.</summary>
    [Theory]
    [InlineData(0, PasteResult.ManualPaste)]
    [InlineData(1, PasteResult.Rejected)]
    [InlineData(2, PasteResult.Rejected)]
    [InlineData(3, PasteResult.Rejected)]
    public async Task ChangedSelectionCannotPromptForManualPaste(int changeAt, PasteResult expected)
    {
        using var target = new X11PasteTarget(1, 2, 3, 10);
        var display = new SelectionConnection(changeAt);
        var result = await X11Paste.DispatchAsync(display, target, () => true, default);
        Assert.Equal(expected, result);
        Assert.Equal(changeAt != 1, display.FocusRequested);
    }

    /// <summary>Simulates the destination changing the selection when focus returns after a manual fallback.</summary>
    [Theory]
    [InlineData(0, true, true, true)]
    [InlineData(0, true, false, true)]
    [InlineData(1, false, true, false)]
    [InlineData(1, true, true, false)]
    [InlineData(2, true, true, false)]
    [InlineData(2, true, false, false)]
    public void RestoreRechecksSelectionBeforeReportingAnUnnumberedCopy(int changeAt, bool restore,
        bool focusAccepted, bool showHint)
    {
        using var target = new X11PasteTarget(1, 2, 3, 10);
        var display = new SelectionConnection(changeAt, focusAccepted);
        Assert.True(PasteDispatch.MatchesClipboardRevision(ClipboardRevision.Unknown,
            () => throw new InvalidOperationException(), requireReceipt: false));
        Assert.Equal(showHint, X11Paste.ConfirmManualPaste(display, target, restore));
        Assert.Equal(restore && changeAt != 1, display.FocusRequested);
    }

    /// <summary>Models selection replacement before focus, during activation or during a failed post.</summary>
    internal sealed class SelectionConnection(int changeAt, bool? focusAccepted = null) : X11Paste.IPasteConnection
    {
        private int _step = 1;
        public bool FocusRequested { get; private set; }

        /// <inheritdoc />
        public nuint ClipboardOwner() => changeAt != 0 && _step >= changeAt ? 11u : 10u;

        /// <inheritdoc />
        public bool TryGetPasteKeys(out byte control, out byte v)
        {
            control = 1;
            v = 2;
            return true;
        }

        /// <inheritdoc />
        public bool RequestFocus(X11PasteTarget target)
        {
            FocusRequested = true;
            _step = 2;
            return focusAccepted ?? changeAt != 2;
        }

        /// <inheritdoc />
        public PasteResult? TryPost(X11PasteTarget target, byte control, byte v)
        {
            _step = 3;
            return PasteResult.ManualPaste;
        }
    }
}

public sealed partial class PanelInteractionTests
{
    /// <summary>Rejects late feedback and focus restoration even if the native operation ignores cancellation.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task HideDuringManualHandoffRevokesFocusAndFeedback(bool hideAfterPaste) =>
        WithPanelAsync([new ClipItem { Text = "queue sample", IsQueued = true }],
            async (window, model, settings, platform, token) =>
            {
                settings.HidePopupAfterPaste = hideAfterPaste;
                settings.QueueRemoveAfterPaste = true;
                settings.PermissionAccessibility = true;
                platform.PendingPaste = new TaskCompletionSource<PasteResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                model.Space = PanelSpace.Queue;
                await model.AwaitSearchAsync(token);
                var item = Assert.Single(model.FilteredItems);
                Press(window, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Shift);
                await platform.PasteCompleted.WaitAsync(token);
                Assert.False(platform.PasteToken.IsCancellationRequested);
                window.HidePanel();
                Assert.True(platform.PasteToken.IsCancellationRequested);
                platform.PendingPaste.SetResult(PasteResult.ManualPaste);
                await SettleLayoutAsync(window);
                Assert.Null(platform.FeedbackCaption);
                Assert.Equal(0, platform.FocusRestorations);
                Assert.True(item.IsQueued);
            });

    /// <summary>A lost X11 owner vetoes a manual fallback even without a numeric clipboard revision.</summary>
    [Fact]
    public Task LostX11SelectionCannotAdvanceQueueOrPublishAHint() =>
        WithPanelAsync([new ClipItem { Text = "queue sample", IsQueued = true }],
            async (window, model, settings, platform, token) =>
            {
                settings.HidePopupAfterPaste = true;
                settings.QueueRemoveAfterPaste = true;
                settings.PermissionAccessibility = true;
                platform.UnknownRevision = true;
                platform.PendingPaste = new TaskCompletionSource<PasteResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                model.Space = PanelSpace.Queue;
                await model.AwaitSearchAsync(token);
                var item = Assert.Single(model.FilteredItems);
                Press(window, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Shift);
                await platform.PasteCompleted.WaitAsync(token);
                using var target = new X11PasteTarget(1, 2, 3, 10);
                var dispatch = await X11Paste.DispatchAsync(new ManualPasteTests.SelectionConnection(3),
                    target, () => true, platform.PasteToken);
                platform.PendingPaste.SetResult(dispatch);
                await SettleLayoutAsync(window);
                Assert.Equal(PasteResult.Rejected, dispatch);
                Assert.Null(platform.FeedbackCaption);
                Assert.Equal(0, platform.FocusRestorations);
                Assert.True(item.IsQueued);
            });

    /// <summary>Verifies the queued card survives manual paste, cancellation and a superseded receipt.</summary>
    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public Task ManualPastePreservesQueueAndOnlyReportsCurrentCopies(int offset, bool showHint)
    {
        var localization = new LocalizationService();
        localization.SetLanguage(UiLanguage.Russian);
        return WithPanelAsync([new ClipItem { Text = "queue sample", IsQueued = true }],
            async (window, model, settings, platform, token) =>
            {
                settings.QueueRemoveAfterPaste = true;
                settings.PermissionAccessibility = true;
                platform.DispatchResult = PasteResult.ManualPaste;
                platform.RevisionOffset = offset;
                model.Space = PanelSpace.Queue;
                await model.AwaitSearchAsync(token);
                var item = Assert.Single(model.FilteredItems);
                Press(window, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Shift);
                await platform.PasteCompleted.WaitAsync(token);
                await SettleLayoutAsync(window);
                Assert.Equal("queue sample", Assert.Single(platform.CopiedText));
                Assert.Equal(0, platform.PasteCount);
                Assert.True(item.IsQueued);
                Assert.Same(item, Assert.Single(model.FilteredItems));
                var hint = localization[OperatingSystem.IsMacOS() ? "paste.manual" : "paste.manual.chooseWindow"];
                Assert.Equal(showHint ? hint : null, platform.FeedbackCaption);
            }, localization: localization);
    }

    /// <summary>Reports a current ordinary paste rejection while keeping the card and the single clipboard write.</summary>
    [Theory]
    [InlineData(true, 0L, RawInputModifiers.None, true)]
    [InlineData(false, 0L, RawInputModifiers.None, true)]
    [InlineData(true, 1L, RawInputModifiers.None, false)]
    [InlineData(true, 0L, RawInputModifiers.Shift, true)]
    public Task RejectedOrdinaryPasteReportsOnlyAConfirmedClipboardWrite(bool hideAfterPaste, long revisionOffset,
        RawInputModifiers modifiers, bool showHint)
    {
        var localization = new LocalizationService();
        localization.SetLanguage(UiLanguage.English);
        return WithPanelAsync([new ClipItem { Text = "queue sample", IsQueued = true }],
            async (window, model, settings, platform, token) =>
            {
                settings.HidePopupAfterPaste = hideAfterPaste;
                settings.QueueRemoveAfterPaste = true;
                settings.PermissionAccessibility = true;
                platform.DispatchResult = PasteResult.Rejected;
                platform.RevisionOffset = revisionOffset;
                model.Space = PanelSpace.Queue;
                await model.AwaitSearchAsync(token);
                var item = Assert.Single(model.FilteredItems);

                Press(window, Key.Enter, PhysicalKey.Enter, modifiers);
                await platform.PasteCompleted.WaitAsync(token);
                await SettleLayoutAsync(window);

                Assert.Equal(!hideAfterPaste, window.IsPanelOnScreen);
                Assert.Equal("queue sample", Assert.Single(platform.CopiedText));
                Assert.Single(platform.DispatchedFields);
                Assert.Equal(0, platform.PasteCount);
                Assert.Equal(0, platform.FocusRestorations);
                Assert.True(item.IsQueued);
                Assert.Equal(showHint ? "Automatic paste failed. Check the intended window." : null, platform.FeedbackCaption);
            }, localization: localization);
    }

    /// <summary>Discards a late rejection after the current query or captured destination has been replaced.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task SupersededOrdinaryPasteRejectionStaysSilent(bool reopenPanel) =>
        WithPanelAsync([new ClipItem { Text = "queue sample", IsQueued = true }],
            async (window, model, settings, platform, token) =>
            {
                settings.HidePopupAfterPaste = reopenPanel;
                settings.QueueRemoveAfterPaste = true;
                settings.PermissionAccessibility = true;
                var pending = new TaskCompletionSource<PasteResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                platform.PendingPaste = pending;
                model.Space = PanelSpace.Queue;
                await model.AwaitSearchAsync(token);
                var item = Assert.Single(model.FilteredItems);

                Press(window, Key.Enter, PhysicalKey.Enter);
                await platform.PasteCompleted.WaitAsync(token);
                try
                {
                    Assert.False(platform.PasteToken.IsCancellationRequested);
                    if (reopenPanel)
                    {
                        Assert.False(window.IsPanelOnScreen);
                        platform.DestinationWindow = 2;
                        window.ShowPanel();
                    }
                    else
                    {
                        window.KeyTextInput("another query");
                        await model.AwaitSearchAsync(token);
                        Assert.Empty(model.FilteredItems);
                    }
                    Assert.True(platform.PasteToken.IsCancellationRequested);
                }
                finally
                {
                    pending.TrySetResult(PasteResult.Rejected);
                }
                await SettleLayoutAsync(window);

                Assert.True(window.IsPanelOnScreen);
                Assert.True(platform.HasLivePasteTarget);
                Assert.Equal("queue sample", Assert.Single(platform.CopiedText));
                Assert.Single(platform.DispatchedFields);
                Assert.Equal(0, platform.FocusRestorations);
                Assert.Null(platform.FeedbackCaption);
                Assert.True(item.IsQueued);
            });
}
