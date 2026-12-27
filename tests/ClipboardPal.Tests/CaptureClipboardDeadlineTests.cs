using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Platform;

namespace ClipboardPal.Tests;

public sealed partial class OcrReviewTests
{
    /// <summary>Tests the actual review, preview lease and history boundary while the OS ignores cancellation.</summary>
    [Theory]
    [InlineData("close", true)]
    [InlineData("escape", false)]
    [InlineData("supersede", true)]
    [InlineData("supersede", false)]
    public async Task PendingCopyCannotHoldTheCaptureOrPublishAfterDismissal(string dismissal, bool lateSuccess)
    {
        var session = HeadlessTestHost.For<PanelInteractionTests.PanelApplication>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await session.Dispatch<bool>(async () =>
        {
            var clock = new ConfirmationClock();
            await using var scenario = new FeedbackCaptureTests.CaptureScenario(true, clipboardClock: clock);
            using var owner = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
            var localization = new LocalizationService();
            var receipt = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var attempts = 0;
            scenario.Recognize = _ => Task.FromResult(OcrResult.Success("synthetic original", "test"));
            scenario.Clipboard.TextWrite = _ =>
            {
                ++attempts;
                return receipt.Task;
            };

            var capture = scenario.Capture.ReviewAndSaveTextAsync(CreatePng(), async (draft, publish, token) =>
            {
                using var crop = draft.OpenImage();
                using var preview = new Bitmap(crop);
                var window = new OcrReviewWindow(draft, preview, localization, publish);
                var review = window.RunAsync(token);
                var copy = window.FindControl<Button>("CopyButton")!;
                var cancel = window.FindControl<Button>("CancelButton")!;
                var editor = window.FindControl<TextBox>("Editor")!;
                var image = window.FindControl<Image>("RegionPreview")!;
                try
                {
                    editor.Text = "synthetic correction";
                    copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.False(cancel.IsEnabled);
                    Assert.Equal(1, attempts);
                    if (dismissal == "supersede")
                    {
                        owner.Cancel();
                        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => review.WaitAsync(timeout.Token));
                    }
                    else
                    {
                        clock.Expire();
                        while (!cancel.IsEnabled)
                        {
                            await Task.Delay(1, timeout.Token);
                        }
                        Assert.True(draft.CopyUnconfirmed);
                        Assert.Equal(localization["shot.ocr.review.unconfirmed"], window.FindControl<TextBlock>("CopyError")!.Text);
                        Assert.Equal(localization["dialog.close"], cancel.Content);
                        Assert.False(copy.IsVisible);
                        Assert.Equal("synthetic correction", editor.Text);
                        copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Assert.False(await publish("duplicate", token));
                        Assert.Equal(1, attempts);
                        if (dismissal == "escape")
                        {
                            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                        }
                        else
                        {
                            window.Close();
                        }
                        await review.WaitAsync(timeout.Token);
                    }
                    Assert.False(window.IsVisible);
                    Assert.Null(image.Source);
                }
                finally
                {
                    if (window.IsVisible)
                    {
                        owner.Cancel();
                    }
                }
            }, cancellationToken: owner.Token);
            if (dismissal == "supersede")
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => capture.WaitAsync(timeout.Token));
            }
            else
            {
                Assert.Null(await capture.WaitAsync(timeout.Token));
            }
            Assert.False(timeout.IsCancellationRequested);
            Assert.True(clock.Disposed);
            Assert.True(scenario.Clipboard.LastWriteToken.IsCancellationRequested);
            Assert.False(receipt.Task.IsCompleted);
            if (lateSuccess)
            {
                receipt.SetResult();
            }
            else
            {
                receipt.SetException(new IOException("Late synthetic failure."));
            }
            await Task.Yield();
            Assert.Empty(scenario.Feedback);
            Assert.Empty(scenario.Items);
            Assert.Equal(1, attempts);
            return true;
        }, CancellationToken.None);
    }

    /// <summary>A pending copy from a direct capture or existing image must also leave its caller responsive.</summary>
    [Theory]
    [InlineData("image")]
    [InlineData("text")]
    [InlineData("region")]
    public async Task DirectCaptureTimeoutHasNoSuccessOrHistory(string kind)
    {
        var clock = new ConfirmationClock();
        await using var scenario = new FeedbackCaptureTests.CaptureScenario(true, clipboardClock: clock);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var native = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        scenario.Recognize = _ => Task.FromResult(OcrResult.Success("synthetic text", "test"));
        scenario.Clipboard.TextWrite = _ => { started.SetResult(); return native.Task; };
        scenario.Clipboard.ImageWrite = _ => { started.SetResult(); return native.Task; };
        var card = new ClipItem { Type = ClipItemType.Image, OcrText = "original" };
        Task operation = kind switch
        {
            "image" => scenario.Capture.SaveImageAsync(CreatePng()),
            "text" => scenario.Capture.RecognizeAndSaveTextAsync(CreatePng()),
            "region" => scenario.Region.RecognizeAsync(card, CreatePng()),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        clock.Expire();
        await operation.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(native.Task.IsCompleted);
        native.SetResult();
        Assert.True(clock.Disposed);
        var notice = Assert.Single(scenario.Feedback);
        Assert.Equal(FeedbackKind.Failure, notice.Kind);
        Assert.Equal(new LocalizationService()["shot.copy.unconfirmed"], notice.Caption);
        Assert.Empty(scenario.Items);
        Assert.Equal("original", card.OcrText);
        if (kind == "region")
        {
            Assert.Equal(OcrStatus.Failed, card.OcrStatus);
            Assert.Equal(notice.Caption, card.OcrError);
            Assert.False((await (Task<RegionOcrOutcome>)operation).CanRetrySameRegion);
        }
    }

    /// <summary>A definite recognition failure still permits the user to retry without selecting the same crop.</summary>
    [Fact]
    public async Task KnownRegionFailureKeepsTheRetryAction()
    {
        await using var scenario = new FeedbackCaptureTests.CaptureScenario();
        scenario.Recognize = _ => throw new IOException("Synthetic recognition failure.");
        var card = new ClipItem { Type = ClipItemType.Image };
        var result = await scenario.Region.RecognizeAsync(card, CreatePng());
        Assert.True(result.CanRetrySameRegion);
        Assert.Equal(OcrStatus.Failed, card.OcrStatus);
        Assert.NotNull(result.Error);
    }

    /// <summary>An already completed task cannot override an earlier cancellation during hand-off.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExpirationDuringHandoffWinsOverAnImmediateReceipt(bool cancelOwner)
    {
        using var owner = new CancellationTokenSource();
        var clock = new ConfirmationClock();
        var copy = CaptureClipboardWrite.ConfirmAsync(_ =>
        {
            if (cancelOwner)
            {
                owner.Cancel();
            }
            else
            {
                clock.Expire();
            }
            return Task.FromResult(1L);
        }, owner.Token, clock);
        if (cancelOwner)
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => copy);
        }
        else
        {
            Assert.False(await copy);
        }
        Assert.True(clock.Disposed);
    }

    /// <summary>A backend can complete inline from its cancellation callback, before the deadline callback runs.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NativeCompletionInsideCancellationCannotWinConfirmation(bool success)
    {
        var clock = new ConfirmationClock();
        var native = new TaskCompletionSource<long>();
        CancellationTokenRegistration registration = default;
        var copy = CaptureClipboardWrite.ConfirmAsync(token =>
        {
            registration = token.Register(() =>
            {
                if (success)
                {
                    native.SetResult(1);
                }
                else
                {
                    native.SetException(new IOException("Synthetic failure after expiry."));
                }
            });
            return native.Task;
        }, CancellationToken.None, clock);
        using (registration)
        {
            clock.Expire();
            Assert.False(await copy.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.True(native.Task.IsCompleted);
            Assert.True(clock.Disposed);
        }
    }

    /// <summary>Once the review receives a receipt, dismissing its owner must keep exactly that history item.</summary>
    [Fact]
    public async Task ConfirmedReceiptSurvivesOwnerCancellation()
    {
        using var owner = new CancellationTokenSource();
        await using var scenario = new FeedbackCaptureTests.CaptureScenario(true);
        scenario.Recognize = _ => Task.FromResult(OcrResult.Success("synthetic original", "test"));
        var writes = new List<string>();
        scenario.Clipboard.TextWrite = text => { writes.Add(text); return Task.CompletedTask; };
        var capture = scenario.Capture.ReviewAndSaveTextAsync(CreatePng(), async (_, publish, token) =>
        {
            Assert.True(await publish("reviewed", token));
            owner.Cancel();
        }, cancellationToken: owner.Token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => capture);
        Assert.Equal("reviewed", Assert.Single(writes));
        Assert.Equal("reviewed", Assert.Single(scenario.Items).Text);
        Assert.Equal(FeedbackKind.Success, Assert.Single(scenario.Feedback).Kind);
    }

    /// <summary>A presenter cannot keep a stale callback and publish after the review has closed.</summary>
    [Fact]
    public async Task ClosedReviewRejectsLatePublish()
    {
        await using var scenario = new FeedbackCaptureTests.CaptureScenario(true);
        scenario.Recognize = _ => Task.FromResult(OcrResult.Success("synthetic original", "test"));
        var writes = 0;
        scenario.Clipboard.TextWrite = _ => { writes++; return Task.CompletedTask; };
        Func<string, CancellationToken, Task<bool>>? saved = null;
        Assert.Null(await scenario.Capture.ReviewAndSaveTextAsync(CreatePng(), (_, publish, _) =>
        {
            saved = publish;
            return Task.CompletedTask;
        }));
        Assert.NotNull(saved);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => saved("late", CancellationToken.None));
        Assert.Equal(0, writes);
        Assert.Empty(scenario.Items);
        Assert.Empty(scenario.Feedback);
    }

    /// <summary>The production gate retains an outstanding write and discards a queued copy after its deadline.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GateRejectsOverlappingReadsAndExpiredWritersUntilNativeCompletion(bool lateSuccess)
    {
        var session = HeadlessTestHost.For<PanelInteractionTests.PanelApplication>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await session.Dispatch<bool>(async () =>
        {
            var gate = new ClipboardWriteGate();
            var before = gate.Generation;
            var native = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var firstClock = new ConfirmationClock();
            var secondClock = new ConfirmationClock();
            var writes = new List<string>();
            var first = CaptureClipboardWrite.ConfirmAsync(async token =>
            {
                await gate.RunAsync(() =>
                {
                    writes.Add("first");
                    started.TrySetResult();
                    return native.Task;
                }, token);
                return 1L;
            }, timeout.Token, firstClock);
            await started.Task.WaitAsync(timeout.Token);
            firstClock.Expire();
            Assert.False(await first.WaitAsync(timeout.Token));
            Assert.True(gate.Writing);
            Assert.False(gate.CanPublish(gate.Generation));

            var queued = CaptureClipboardWrite.ConfirmAsync(async token =>
            {
                await gate.RunAsync(() =>
                {
                    writes.Add("expired");
                    return Task.CompletedTask;
                }, token);
                return 2L;
            }, timeout.Token, secondClock);
            secondClock.Expire();
            Assert.False(await queued.WaitAsync(timeout.Token));
            var next = gate.RunAsync(() =>
            {
                writes.Add("next");
                return Task.CompletedTask;
            }, timeout.Token);
            Assert.False(next.IsCompleted);
            Assert.Equal("first", Assert.Single(writes));
            if (lateSuccess)
            {
                native.SetResult();
            }
            else
            {
                native.SetException(new IOException("Late synthetic failure."));
            }
            await next.WaitAsync(timeout.Token);
            Assert.Equal(["first", "next"], writes);
            Assert.False(gate.Writing);
            Assert.False(gate.CanPublish(before));
            Assert.True(gate.CanPublish(gate.Generation));
            Assert.Equal(before + 2, gate.Generation);
            return true;
        }, CancellationToken.None);
    }

    /// <summary>Advances the one-shot clipboard deadline without making the test sleep for five seconds.</summary>
    internal sealed class ConfirmationClock : TimeProvider
    {
        private Expiry? _expiry;
        internal bool Disposed => _expiry?.Disposed == true;

        /// <summary>Checks that each copy owns one timer with the production deadline.</summary>
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Assert.Null(_expiry);
            Assert.Equal(CaptureClipboardWrite.ConfirmationLimit, dueTime);
            Assert.Equal(Timeout.InfiniteTimeSpan, period);
            return _expiry = new Expiry(() => callback(state));
        }

        /// <summary>Simulates the end of the confirmation budget.</summary>
        internal void Expire() => Assert.IsType<Expiry>(_expiry).Expire();
    }

    /// <summary>Exposes timer cleanup and rejects an unexpected second use.</summary>
    private sealed class Expiry(Action expire) : ITimer
    {
        internal bool Disposed { get; private set; }

        /// <summary>Invokes the system timer callback on demand.</summary>
        internal void Expire()
        {
            Assert.False(Disposed);
            expire();
        }

        /// <summary>Detects any unexpected attempt to rearm the test deadline.</summary>
        public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();

        /// <summary>Records synchronous cancellation or expiration.</summary>
        public void Dispose() => Disposed = true;

        /// <summary>Mirrors asynchronous cleanup of the same timer.</summary>
        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
