namespace OpenPathologic.Runtime;

/// <summary>Deterministic elapsed game time, starting on day one at midnight. Not thread-safe.</summary>
public sealed class GameClock
{
    /// <summary>Provisional Bachelor rate. The world's 1/300 hour lead is assumed to be one real second (ENG-33 D1-L).</summary>
    public const double GameMinutesPerRealSecond = 0.2;
    private double _fractionalTicks;

    /// <summary>Time of day when a new game hands control to the player. Classic HD observation, not data:
    /// the HUD read 6:03 on day 1 at first control (ENG-33 D1-D). Neither world_danko.xml nor any script sets a start hour.</summary>
    public static readonly TimeOnly NewGameTime = new(6, 0);

    /// <summary>Returns a clock at day 1 and <see cref="NewGameTime"/>.</summary>
    public static GameClock NewGame()
    {
        var clock = new GameClock();
        clock.Set(1, NewGameTime);
        return clock;
    }

    /// <summary>Time since the start of day one.</summary>
    public TimeSpan Elapsed { get; private set; }

    /// <summary>One-based game day.</summary>
    public int Day => Elapsed.Days + 1;

    /// <summary>Local game time within the current day.</summary>
    public TimeOnly TimeOfDay => TimeOnly.FromTimeSpan(Elapsed - TimeSpan.FromDays(Elapsed.Days));

    /// <summary>Sets a starting time before binding the clock to a script host.</summary>
    public void Set(int day, TimeOnly time)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(day, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(day, TimeSpan.MaxValue.Days);
        Elapsed = TimeSpan.FromDays(day - 1) + time.ToTimeSpan();
        _fractionalTicks = 0;
    }

    /// <summary>Converts one real frame to game time, carrying rounding error into the next frame.
    /// Does not advance the clock. Pass the same result to each synchronized script host.</summary>
    public TimeSpan FrameDuration(double realSeconds)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(realSeconds);
        double ticks = realSeconds * (GameMinutesPerRealSecond * TimeSpan.TicksPerMinute) + _fractionalTicks;
        if (!double.IsFinite(ticks) || ticks >= long.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(realSeconds));
        double rounded = Math.Round(ticks, MidpointRounding.ToEven);
        _fractionalTicks = ticks - rounded;
        return TimeSpan.FromTicks((long)rounded);
    }

    /// <summary>Sets the saved time and the rounding error carried between frames, so a loaded clock continues exactly.</summary>
    internal void Restore(TimeSpan elapsed, double fractionalTicks)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(elapsed, TimeSpan.Zero);
        Elapsed = elapsed;
        _fractionalTicks = fractionalTicks;
    }

    internal double FractionalTicks => _fractionalTicks;

    /// <summary>Moves a standalone clock forward. Use ScriptHost.Advance for scheduled scripts.</summary>
    public void Advance(TimeSpan duration)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(duration, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(duration, TimeSpan.MaxValue - Elapsed);
        Elapsed += duration;
    }
}
