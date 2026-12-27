using System.Text.Json;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Platform;

namespace ClipboardPal.Tests;

public sealed class ClipboardPrivacyTests
{
    /// <summary>
    /// Advances a fake clock through pause expiry and proves pre-pause captures cannot publish under the new generation
    /// </summary>
    [Fact]
    public void PauseExpiresByElapsedTimeAndInvalidatesEarlierCapture()
    {
        var clock = new TestClock();
        var privacy = new ClipboardPrivacy(clock);
        var before = privacy.CaptureGeneration!.Value;
        var deadline = clock.GetUtcNow().AddMinutes(5);

        privacy.Pause(TimeSpan.FromMinutes(5));

        Assert.True(privacy.IsPaused);
        Assert.Equal(deadline, privacy.Until);
        Assert.Null(privacy.CaptureGeneration);
        Assert.False(privacy.TryPublish(before, () => throw new InvalidOperationException()));

        clock.Advance(TimeSpan.FromMinutes(5));

        Assert.False(privacy.IsPaused);
        Assert.Null(privacy.Until);
        Assert.False(privacy.TryPublish(before, () => throw new InvalidOperationException()));
        Assert.True(privacy.TryPublish(privacy.CaptureGeneration!.Value, () => { }));
    }

    /// <summary>Updates the tray without opening it, including an expiry while the panel is hidden.</summary>
    [Fact]
    public void PauseNotificationsExposeTheCommittedStateOnExtensionExpiryAndManualResume()
    {
        var clock = new TestClock();
        var privacy = new ClipboardPrivacy(clock);
        var deadlines = new List<DateTimeOffset?>();
        privacy.Paused += () => deadlines.Add(privacy.Until);
        privacy.Resumed += () => deadlines.Add(privacy.Until);
        var start = clock.GetUtcNow();
        privacy.Pause(TimeSpan.FromMinutes(1));
        privacy.Pause(TimeSpan.FromMinutes(2));
        clock.Advance(TimeSpan.FromMinutes(2));
        privacy.Pause(TimeSpan.FromMinutes(1));
        privacy.Resume();
        Assert.Equal(new DateTimeOffset?[] { start.AddMinutes(1), start.AddMinutes(2), null, start.AddMinutes(3), null },
            deadlines);
    }

    /// <summary>
    /// Checks that the resume notification establishes the clipboard revision before acquisition can proceed
    /// </summary>
    [Fact]
    public void ManualResumeObservesCurrentRevisionBeforeARegularCapture()
    {
        var privacy = new ClipboardPrivacy(new TestClock());
        var before = privacy.CaptureGeneration!.Value;
        var boundary = new ClipboardResumeBoundary();
        var resumeCount = 0;
        privacy.Resumed += () =>
        {
            resumeCount++;
            Assert.False(boundary.AllowsRead(privacy.CaptureGeneration!.Value, revision: 12));
        };

        privacy.Pause(TimeSpan.FromMinutes(5));
        privacy.Resume();
        privacy.Resume();

        var resumed = privacy.CaptureGeneration!.Value;
        Assert.Equal(1, resumeCount);
        Assert.False(privacy.TryPublish(before, () => throw new InvalidOperationException()));
        Assert.False(boundary.AllowsRead(resumed, revision: 12));
        Assert.False(boundary.AllowsRead(resumed, ClipboardRevision.Unknown));
        Assert.True(boundary.AllowsRead(resumed, revision: 13));
    }

    /// <summary>
    /// Keeps the expiration-time clipboard revision out of history while allowing the next copy
    /// </summary>
    [Fact]
    public void ExpirationEstablishesBoundaryBeforeFirstCopyAfterPause()
    {
        var clock = new TestClock();
        var privacy = new ClipboardPrivacy(clock);
        var boundary = new ClipboardResumeBoundary();
        var revision = 12L;
        var resumeCount = 0;
        privacy.Resumed += () =>
        {
            resumeCount++;
            Assert.False(boundary.AllowsRead(privacy.CaptureGeneration!.Value, revision));
        };

        privacy.Pause(TimeSpan.FromMinutes(5));
        revision++;
        clock.Advance(TimeSpan.FromMinutes(4));
        privacy.Pause(TimeSpan.FromMinutes(5));
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.True(privacy.IsPaused);
        Assert.Equal(0, resumeCount);

        clock.Advance(TimeSpan.FromMinutes(4));

        Assert.Equal(1, resumeCount);
        Assert.False(boundary.AllowsRead(privacy.CaptureGeneration!.Value, revision));
        Assert.True(boundary.AllowsRead(privacy.CaptureGeneration!.Value, revision + 1));
    }

    /// <summary>
    /// Suppresses the paused clipboard fingerprint on repeated reads until different content appears
    /// </summary>
    [Fact]
    public void UnknownRevisionSuppressesTheSameFingerprintUntilClipboardChanges()
    {
        var boundary = new ClipboardResumeBoundary();

        Assert.True(boundary.AllowsRead(generation: 1, ClipboardRevision.Unknown));
        Assert.True(boundary.SkipsFingerprint("paused-fingerprint"));
        Assert.True(boundary.AllowsRead(generation: 1, ClipboardRevision.Unknown));
        Assert.True(boundary.SkipsFingerprint("paused-fingerprint"));
        Assert.False(boundary.SkipsFingerprint("different-fingerprint"));
    }

    /// <summary>
    /// Switches from fingerprint suppression to revision comparison when a revision becomes available
    /// </summary>
    [Fact]
    public void UnknownBoundaryUsesRevisionAsSoonAsItIsAvailable()
    {
        var boundary = new ClipboardResumeBoundary();

        Assert.True(boundary.AllowsRead(generation: 1, ClipboardRevision.Unknown));
        Assert.True(boundary.SkipsFingerprint("paused-fingerprint"));
        Assert.False(boundary.AllowsRead(generation: 1, revision: 20));
        Assert.True(boundary.AllowsRead(generation: 1, revision: 21));
        Assert.False(boundary.SkipsFingerprint("paused-fingerprint"));
    }

    /// <summary>
    /// Verifies that a temporary pause leaves the saved monitoring setting enabled and omits session state from JSON
    /// </summary>
    [Fact]
    public void PauseDoesNotChangeMonitoringSettingOrSerializeSessionState()
    {
        var settings = new AppSettings { ClipboardMonitoringEnabled = true };
        settings.Privacy.Pause(TimeSpan.FromMinutes(5));

        using var encoded = JsonDocument.Parse(JsonSerializer.Serialize(settings));

        Assert.True(settings.ClipboardMonitoringEnabled);
        Assert.True(encoded.RootElement.GetProperty(nameof(AppSettings.ClipboardMonitoringEnabled)).GetBoolean());
        Assert.False(encoded.RootElement.TryGetProperty(nameof(AppSettings.Privacy), out _));
    }

    private sealed class TestClock : TimeProvider
    {
        private readonly DateTimeOffset _epoch = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        private long _timestamp;
        private TestTimer? _timer;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        /// <summary>
        /// Projects fixture ticks onto a fixed UTC epoch for deterministic deadlines
        /// </summary>
        public override DateTimeOffset GetUtcNow() => _epoch.AddTicks(_timestamp);
        /// <summary>
        /// Reports elapsed fixture time in ticks
        /// </summary>
        public override long GetTimestamp() => _timestamp;

        /// <summary>
        /// Registers a one-shot timer driven by the simulated clock
        /// </summary>
        /// <param name="callback">Callback for the expiration notification</param>
        /// <param name="state">State forwarded to the callback</param>
        /// <param name="dueTime">Delay before the first callback</param>
        /// <param name="period">Expected non-repeating interval</param>
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new TestTimer(this, () => callback(state));
            timer.Change(dueTime, period);
            return _timer = timer;
        }

        /// <summary>
        /// Advances simulated time and dispatches any due expiration synchronously
        /// </summary>
        /// <param name="duration">Amount of time to advance</param>
        public void Advance(TimeSpan duration)
        {
            _timestamp += duration.Ticks;
            _timer?.FireIfDue();
        }

        /// <summary>
        /// Keeps a one-shot deadline in the same time domain as the fixture clock
        /// </summary>
        /// <param name="clock">Clock that owns the simulated time</param>
        /// <param name="callback">Action invoked when the deadline is reached</param>
        private sealed class TestTimer(TestClock clock, Action callback) : ITimer
        {
            private long? _due;

            /// <summary>
            /// Arms or disarms a single callback and rejects periodic scheduling
            /// </summary>
            /// <param name="dueTime">Delay from the current fixture timestamp, or infinite to disarm</param>
            /// <param name="period">Expected infinite repeat interval</param>
            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                Assert.Equal(Timeout.InfiniteTimeSpan, period);
                _due = dueTime == Timeout.InfiniteTimeSpan ? null : clock.GetTimestamp() + dueTime.Ticks;
                return true;
            }

            /// <summary>
            /// Clears a due deadline before invoking the callback so a reentrant update can schedule a new one
            /// </summary>
            public void FireIfDue()
            {
                if (_due <= clock.GetTimestamp())
                {
                    _due = null;
                    callback();
                }
            }

            /// <summary>
            /// Disarms the pending deadline
            /// </summary>
            public void Dispose() => _due = null;

            /// <summary>
            /// Disarms the timer and completes without background work
            /// </summary>
            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
