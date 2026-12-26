using ClipboardPal.Core.Models;

namespace ClipboardPal.Platform;

/// <summary>Owns active playback time and signals transitions to an in-flight sample.</summary>
/// <param name="seconds">The requested active recording duration in seconds</param>
/// <param name="framesPerSecond">The requested sampling and playback rate in frames per second</param>
/// <param name="clock">The optional time provider used for the active and wall-clock deadlines</param>
internal sealed class RecordingSession(int seconds, int framesPerSecond, TimeProvider? clock = null)
{
    internal static readonly TimeSpan ExtraWallTime = TimeSpan.FromMinutes(1);

    private readonly object _gate = new();
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TimeSpan _accumulated;
    private long? _started;
    private long _activeSince;
    private bool _paused;
    private bool _stopped;

    internal TimeProvider Clock { get; } = clock ?? TimeProvider.System;
    internal TimeSpan Duration { get; } = TimeSpan.FromSeconds(RegionRecording.DurationSeconds(seconds));
    internal TimeSpan WallLimit => Duration + ExtraWallTime;
    internal int FramesPerSecond { get; } = AppSettings.NormalizeRecordingRate(framesPerSecond);

    /// <summary>Starts timing after preparation and encoder startup, just before the first live read.</summary>
    internal void Start()
    {
        lock (_gate)
        {
            _activeSince = Clock.GetTimestamp();
            _started = _activeSince;
        }
    }

    /// <summary>Freezes or resumes the timeline and invalidates any capture begun before the change.</summary>
    /// <returns>True when the session changed between paused and active before its end</returns>
    internal bool TogglePause()
    {
        lock (_gate)
        {
            long now = Clock.GetTimestamp();
            var state = Inspect(now);
            if (state.Ended)
            {
                return false;
            }

            _accumulated = state.Elapsed;
            _activeSince = now;
            _paused = !_paused;
            SignalChange();
            return true;
        }
    }

    /// <summary>Records the endpoint before waking a pending capture or a pause.</summary>
    internal void Stop()
    {
        lock (_gate)
        {
            if (_stopped)
            {
                return;
            }

            _accumulated = Inspect(Clock.GetTimestamp()).Elapsed;
            _stopped = true;
            SignalChange();
        }
    }

    /// <summary>Reads elapsed playback time and the next deadline as one consistent state.</summary>
    /// <returns>The timeline state and phase-change signal captured under the session lock</returns>
    internal RecordingState Read()
    {
        lock (_gate)
        {
            return Inspect(Clock.GetTimestamp());
        }
    }

    /// <summary>Calculates deadlines while holding the session lock, excluding all paused intervals.</summary>
    /// <param name="now">The timestamp at which to evaluate the deadlines</param>
    /// <returns>The playback time, remaining time and change signal for that instant</returns>
    private RecordingState Inspect(long now)
    {
        var wallRemaining = _started is { } start ? WallLimit - Clock.GetElapsedTime(start, now) : WallLimit;
        var elapsed = _accumulated;
        if (_started.HasValue && !_paused && !_stopped)
        {
            var active = Clock.GetElapsedTime(_activeSince, now) + Minimum(wallRemaining, TimeSpan.Zero);
            elapsed += Maximum(active, TimeSpan.Zero);
        }

        var remaining = _paused ? wallRemaining : Minimum(wallRemaining, Duration - elapsed);
        return new RecordingState(
            Elapsed: Minimum(elapsed, Duration),
            Remaining: remaining,
            Paused: _paused,
            Ended: _stopped || remaining <= TimeSpan.Zero,
            Changed: _changed.Task);
    }

    /// <summary>Wakes only work that was waiting in the former state.</summary>
    private void SignalChange()
    {
        _changed.TrySetResult();
        _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>Returns the earlier of two durations.</summary>
    /// <param name="a">The first duration to compare</param>
    /// <param name="b">The second duration to compare</param>
    /// <returns>The smaller of the two durations</returns>
    private static TimeSpan Minimum(TimeSpan a, TimeSpan b) => a <= b ? a : b;

    /// <summary>Returns the later of two durations.</summary>
    /// <param name="a">The first duration to compare</param>
    /// <param name="b">The second duration to compare</param>
    /// <returns>The larger of the two durations</returns>
    private static TimeSpan Maximum(TimeSpan a, TimeSpan b) => a >= b ? a : b;
}

/// <summary>Snapshot of the active timeline and the task that invalidates this capture phase.</summary>
/// <param name="Elapsed">Elapsed active playback time capped at the requested duration</param>
/// <param name="Remaining">Time until the next applicable active or wall-clock deadline</param>
/// <param name="Paused">Whether sampling is currently suspended</param>
/// <param name="Ended">Whether the recording was stopped or reached a deadline</param>
/// <param name="Changed">A task completed when the session invalidates this capture phase</param>
internal readonly record struct RecordingState(TimeSpan Elapsed, TimeSpan Remaining, bool Paused, bool Ended, Task Changed);
