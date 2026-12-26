using System.Reflection;
using Avalonia;
using Avalonia.Animation;

namespace ClipboardPal.Tests;

/// <summary>Drives Avalonia animations in a single test window with explicit elapsed times.</summary>
internal sealed class HeadlessAnimationClock : TimeProvider
{
    private static readonly Type ClockType = typeof(Animatable).Assembly.GetType("Avalonia.Animation.ClockBase", true)!;
    private readonly object _clock;
    private readonly Action<TimeSpan> _pulse;
    private TimeSpan _elapsed;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    /// <summary>Keeps elapsed-time effects synchronized with the explicitly advanced animation frames.</summary>
    /// <returns>Time elapsed on the fixture clock in ticks</returns>
    public override long GetTimestamp() => _elapsed.Ticks;

    /// <summary>Creates an Avalonia clock that only receives ticks from the test.</summary>
    public HeadlessAnimationClock()
    {
        _clock = Activator.CreateInstance(ClockType, nonPublic: true)!;
        _pulse = ClockType.GetMethod("Pulse", BindingFlags.NonPublic | BindingFlags.Instance)!
            .CreateDelegate<Action<TimeSpan>>(_clock);
    }

    /// <summary>Supplies the same clock to styled keyframes and transitions below the given test root.</summary>
    /// <param name="root">Root whose styled animations and descendants should inherit this test clock</param>
    public void Attach(Animatable root)
    {
        // Avalonia 11.3's animation clock is internal. The inherited property avoids replacing the
        // global render timer, whose forced headless ticks still read the wall clock.
        var property = (AvaloniaProperty)typeof(Animatable)
            .GetField("ClockProperty", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        root.SetValue(property, _clock);
    }

    /// <summary>Starts any new animations at the current time, then advances them by the requested duration.</summary>
    /// <param name="duration">Time to add to the fixture clock after starting any newly scheduled animations</param>
    public void Advance(TimeSpan duration)
    {
        _pulse(_elapsed);
        _elapsed += duration;
        _pulse(_elapsed);
    }
}
