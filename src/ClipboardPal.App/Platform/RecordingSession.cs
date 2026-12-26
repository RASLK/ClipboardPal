using ClipboardPal.Core.Models;

namespace ClipboardPal.Platform;

/// <summary>Owns active playback time and signals transitions to an in-flight sample.</summary>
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
    internal RecordingState Read()
    {
        lock (_gate)
        {
            return Inspect(Clock.GetTimestamp());
        }
    }

    /// <summary>Calculates deadlines while holding the session lock, excluding all paused intervals.</summary>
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
        return new RecordingState(Minimum(elapsed, Duration), remaining, _paused,
            _stopped || remaining <= TimeSpan.Zero, _changed.Task);
    }

    /// <summary>Wakes only work that was waiting in the former state.</summary>
    private void SignalChange()
    {
        _changed.TrySetResult();
        _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>Returns the earlier of two durations.</summary>
    private static TimeSpan Minimum(TimeSpan a, TimeSpan b) => a <= b ? a : b;

    /// <summary>Returns the later of two durations.</summary>
    private static TimeSpan Maximum(TimeSpan a, TimeSpan b) => a >= b ? a : b;
}

/// <summary>Snapshot of the active timeline and the task that invalidates this capture phase.</summary>
internal readonly record struct RecordingState(TimeSpan Elapsed, TimeSpan Remaining, bool Paused, bool Ended, Task Changed);
