namespace ClipboardPal;

/// <summary>Reduces decorative redraws when the dispatcher repeatedly misses the frame budget.</summary>
internal struct SceneCadence
{
    internal static readonly TimeSpan Normal = TimeSpan.FromMilliseconds(50);
    internal static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(100);
    private int _late;
    private int _stable;
    private TimeSpan _previous;
    private bool _quiet;

    /// <summary>A new visible interval starts fresh. Time spent hidden is unrelated to load.</summary>
    internal void Resume(TimeSpan elapsed)
    {
        this = default;
        _previous = elapsed;
    }

    /// <summary>Two consecutive misses halve the cadence. Twelve timely frames prevent rapid oscillation.</summary>
    internal TimeSpan Sample(TimeSpan elapsed)
    {
        var gap = elapsed - _previous;
        _previous = elapsed;
        if (_quiet)
        {
            _stable = gap.TotalMilliseconds <= 125 ? _stable + 1 : 0;
            if (_stable >= 12)
            {
                _quiet = false;
                _late = 0;
            }
        }
        else
        {
            _late = gap.TotalMilliseconds > 90 ? _late + 1 : 0;
            if (_late >= 2)
            {
                _quiet = true;
                _stable = 0;
            }
        }
        return _quiet ? Quiet : Normal;
    }
}
