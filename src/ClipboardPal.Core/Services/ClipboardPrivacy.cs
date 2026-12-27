namespace ClipboardPal.Core.Services;

/// <summary>Session-only pause for automatic clipboard capture.</summary>
/// <param name="timeProvider">The clock and timer source, or null to use system time</param>
public sealed class ClipboardPrivacy(TimeProvider? timeProvider = null)
{
    private readonly TimeProvider _clock = timeProvider ?? TimeProvider.System;
    private readonly object _gate = new();
    private DateTimeOffset? _until;
    private long _started;
    private TimeSpan _duration;
    private long _generation;
    private ITimer? _expiry;

    /// <summary>Raised after starting or extending a pause, outside the capture lock.</summary>
    public event Action? Paused;

    /// <summary>Raised after manual resume or expiration. Expiration can run on a worker.</summary>
    public event Action? Resumed;

    public bool IsPaused => Until.HasValue;

    public DateTimeOffset? Until
    {
        get
        {
            lock (_gate)
            {
                return IsPausedLocked() ? _until : null;
            }
        }
    }

    /// <summary>A pause invalidates older captures even if it ends before they finish.</summary>
    public long? CaptureGeneration
    {
        get
        {
            lock (_gate)
            {
                return IsPausedLocked() ? null : _generation;
            }
        }
    }

    /// <summary>
    /// Starts or replaces a temporary pause and invalidates capture work from before it
    /// </summary>
    /// <param name="duration">A positive interval measured from this pause request</param>
    public void Pause(TimeSpan duration)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(duration, TimeSpan.Zero);
        lock (_gate)
        {
            _until = _clock.GetUtcNow() + duration;
            _started = _clock.GetTimestamp();
            _duration = duration;
            _generation++;
            _expiry ??= _clock.CreateTimer(static state => ((ClipboardPrivacy)state!).CompletePause(whenExpired: true),
                this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _expiry.Change(duration, Timeout.InfiniteTimeSpan);
        }
        Paused?.Invoke();
    }

    /// <summary>
    /// Ends the current pause immediately so new clipboard captures can be published
    /// </summary>
    public void Resume() => CompletePause(whenExpired: false);

    /// <summary>
    /// Clears the active pause and releases its timer before raising the resume event
    /// </summary>
    /// <param name="whenExpired">True when a timer callback must first verify that the current pause has elapsed</param>
    private void CompletePause(bool whenExpired)
    {
        lock (_gate)
        {
            if (!_until.HasValue)
            {
                return;
            }
            // A timer callback can already be queued when the user extends a pause.
            var remaining = _duration - _clock.GetElapsedTime(_started);
            if (whenExpired && remaining > TimeSpan.Zero)
            {
                _expiry?.Change(remaining, Timeout.InfiniteTimeSpan);
                return;
            }
            _until = null;
            _expiry?.Dispose();
            _expiry = null;
        }
        Resumed?.Invoke();
    }

    /// <summary>Publishes only if no pause started after the capture began.</summary>
    /// <param name="captureGeneration">The generation observed when the capture was allowed to start</param>
    /// <param name="publish">The callback run under the pause lock once the capture is admitted</param>
    /// <returns>True if the callback ran, or false if paused or the generation is stale</returns>
    public bool TryPublish(long captureGeneration, Action publish)
    {
        lock (_gate)
        {
            if (IsPausedLocked() || _generation != captureGeneration)
            {
                return false;
            }

            publish();
            return true;
        }
    }

    /// <summary>
    /// Checks expiry using monotonic elapsed time while the caller holds the pause lock
    /// </summary>
    /// <returns>True while a pause is active and its full interval has not elapsed</returns>
    private bool IsPausedLocked() => _until.HasValue && _clock.GetElapsedTime(_started) < _duration;
}
