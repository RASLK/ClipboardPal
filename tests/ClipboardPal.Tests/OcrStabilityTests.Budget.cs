using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Services;
using ClipboardPal.Platform;
using ClipboardPal.Platform.Ocr;

namespace ClipboardPal.Tests;

public sealed partial class OcrStabilityTests
{
    /// <summary>
    /// Holds a slot for eight seconds and checks the exact point where the queued
    /// request hands off to the second backend, independently of scheduler latency.
    /// </summary>
    /// <param name="indexing">Whether queue time is excluded from the deadline</param>
    /// <param name="firstShareSeconds">Time reserved for the first engine after admission</param>
    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 5)]
    public async Task QueuedRecognitionReservesHalfOfRemainingTimeForFallback(bool indexing, int firstShareSeconds)
    {
        var clock = new OcrClock();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = 0;
        var fallbacks = 0;
        var first = new Engine(async token =>
        {
            if (Interlocked.Increment(ref attempts) == 1)
            {
                return OcrEngineResult.NoText();
            }
            started.SetResult(token);
            await Task.Delay(Timeout.Infinite, token);
            return OcrEngineResult.NoText();
        });
        var fallback = new Engine(async token =>
        {
            if (Interlocked.Increment(ref fallbacks) == 1)
            {
                await release.Task.WaitAsync(token);
                return OcrEngineResult.Success("previous");
            }
            return OcrEngineResult.Success("queued");
        });
        await using var service = new PlatformOcrService(new LocalizationService(), [first, fallback],
            TimeSpan.FromSeconds(10), clock);
        var previous = indexing ? service.RecognizeForIndexAsync(Image) : service.RecognizeAsync(Image);
        var queued = indexing ? service.RecognizeForIndexAsync(Image) : service.RecognizeAsync(Image);
        Assert.Equal(1, fallbacks);
        Assert.False(started.Task.IsCompleted);
        clock.Advance(TimeSpan.FromSeconds(8));
        release.SetResult();
        Assert.Equal("previous", (await previous.WaitAsync(TimeSpan.FromSeconds(5))).Text);
        var token = await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        clock.Advance(TimeSpan.FromSeconds(firstShareSeconds) - TimeSpan.FromMilliseconds(1));
        Assert.False(token.IsCancellationRequested);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.True(token.IsCancellationRequested);
        Assert.Equal("queued", (await queued.WaitAsync(TimeSpan.FromSeconds(5))).Text);
        Assert.Equal(2, fallbacks);
        Assert.Equal(0, clock.ActiveTimers);
    }

    /// <summary>Rejects results beyond the first engine's share even if its timer has not run.</summary>
    [Theory]
    [InlineData(4999, "first")]
    [InlineData(5000, "fallback")]
    [InlineData(6000, "fallback")]
    public async Task ElapsedShareDeterminesHandoffWhenTimersAreLate(int elapsedMs, string expected)
    {
        var clock = new OcrClock();
        var first = new Engine(_ =>
        {
            clock.Advance(TimeSpan.FromMilliseconds(elapsedMs), deliverTimers: false);
            return Task.FromResult(OcrEngineResult.Success("first"));
        });
        var second = new Engine(_ => Task.FromResult(OcrEngineResult.Success("fallback")));
        await using var service = new PlatformOcrService(new LocalizationService(), [first, second],
            TimeSpan.FromSeconds(10), clock);
        Assert.Equal(expected, (await service.RecognizeAsync(Image)).Text);
        Assert.Equal(0, clock.ActiveTimers);
    }

    /// <summary>Checks caller cancellation while propagation to a linked engine token is still pending.</summary>
    [Fact]
    public async Task OriginalCancellationWinsBeforeLinkedCallbacksRun()
    {
        using var caller = new CancellationTokenSource();
        using var unblock = new ManualResetEventSlim();
        var cancelling = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var result = new TaskCompletionSource<OcrEngineResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var engine = new Engine(_ => result.Task);
        await using var service = new PlatformOcrService(new LocalizationService(), [engine],
            TimeSpan.FromSeconds(10), new OcrClock());
        var request = service.RecognizeAsync(Image, caller.Token);
        // The last registration runs first. Hold it until the engine's reply is processed.
        using var hold = caller.Token.Register(() =>
        {
            cancelling.SetResult();
            if (!unblock.Wait(TimeSpan.FromSeconds(10)))
            {
                throw new TimeoutException();
            }
        });
        var cancellation = caller.CancelAsync();
        try
        {
            await cancelling.Task.WaitAsync(TimeSpan.FromSeconds(5));
            result.SetResult(OcrEngineResult.Success("late"));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request.WaitAsync(TimeSpan.FromSeconds(5)));
        }
        finally
        {
            unblock.Set();
            result.TrySetCanceled();
            await cancellation;
        }
    }

    /// <summary>Checks that elapsed time still bounds admission and completion if timers run late.</summary>
    [Fact]
    public async Task LateTimerDoesNotAllowStaleSuccessOrStartAnExpiredQueuedRequest()
    {
        var clock = new OcrClock();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var engine = new Engine(async token =>
        {
            Interlocked.Increment(ref calls);
            await release.Task.WaitAsync(token);
            return OcrEngineResult.Success("late");
        });
        await using var service = new PlatformOcrService(new LocalizationService(), [engine],
            TimeSpan.FromSeconds(10), clock);
        var previous = service.RecognizeAsync(Image);
        var queued = service.RecognizeAsync(Image);
        clock.Advance(TimeSpan.FromSeconds(10), deliverTimers: false);
        release.SetResult();
        var results = await Task.WhenAll(previous, queued).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.All(results, result => Assert.Equal(OcrOutcome.Failed, result.Outcome));
        Assert.Equal(1, calls);
        Assert.Equal(0, clock.ActiveTimers);
    }

    /// <summary>Controls independent one-shot cancellation timers for engines and their queues.</summary>
    private sealed class OcrClock : TimeProvider
    {
        private long _ticks;
        private readonly List<Alarm> _alarms = [];
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public int ActiveTimers
        {
            get
            {
                lock (_alarms)
                {
                    return _alarms.Count(timer => timer.Active);
                }
            }
        }

        /// <summary>Reads elapsed ticks without accessing the system clock.</summary>
        public override long GetTimestamp() => Interlocked.Read(ref _ticks);

        /// <summary>Schedules a single cancellation at the end of one recognition budget.</summary>
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Assert.Equal(Timeout.InfiniteTimeSpan, period);
            lock (_alarms)
            {
                var timer = new Alarm(GetTimestamp() + dueTime.Ticks, () => callback(state));
                _alarms.Add(timer);
                return timer;
            }
        }

        /// <summary>Advances the clock, optionally withholding callbacks to simulate a busy timer queue.</summary>
        public void Advance(TimeSpan by, bool deliverTimers = true)
        {
            Alarm[] due;
            lock (_alarms)
            {
                var now = Interlocked.Add(ref _ticks, by.Ticks);
                if (!deliverTimers)
                {
                    return;
                }
                due = _alarms.Where(a => a.Due <= now).OrderBy(a => a.Due).ToArray();
            }
            foreach (var timer in due)
            {
                timer.Fire();
            }
        }

        /// <summary>Delivers a callback at most once and releases its state on disposal.</summary>
        private sealed class Alarm(long due, Action callback) : ITimer
        {
            private Action? _callback = callback;
            public long Due => due;
            public bool Active => Volatile.Read(ref _callback) is not null;

            /// <summary>Fires an alarm if the request has not already completed.</summary>
            public void Fire() => Interlocked.Exchange(ref _callback, null)?.Invoke();

            /// <summary>Rejects unexpected rescheduling of one-shot deadlines.</summary>
            public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();

            /// <summary>Disarms the pending callback.</summary>
            public void Dispose() => Interlocked.Exchange(ref _callback, null);

            /// <summary>Disarms the pending callback without scheduling additional work.</summary>
            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
