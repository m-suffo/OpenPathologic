namespace OpenPathologic.Runtime;

/// <summary>The sleep window's logic (ENG-33 D1-F), from <c>ui_dream.bin</c>. The hour selector starts at 6 and moves
/// by one between 1 and 6 while not sleeping. Sleeping advances game time at 200 times the normal rate until the selected
/// hours have passed or the player presses the button again. The script may overshoot by one frame; this ends exactly.
/// Does not own the player state. Not thread-safe.</summary>
public sealed class PlayerSleep(PlayerState player)
{
    /// <summary>Lowest selectable number of hours (button_minus clamps to 1).</summary>
    public const int MinHours = 1;
    /// <summary>Highest selectable number of hours, and the default (group variable set to 6.0).</summary>
    public const int MaxHours = 6;
    /// <summary>Sleeping runs the game clock this many times faster (AdvanceGameTime(dt * scale * 200)).</summary>
    public const double ClockFactor = 200;

    private readonly PlayerState _player = player ?? throw new ArgumentNullException(nameof(player));
    private double _sleptHours;

    /// <summary>Hours chosen in the selector.</summary>
    public int Hours { get; private set; } = MaxHours;
    /// <summary>Whether the window is sleeping.</summary>
    public bool IsSleeping { get; private set; }
    /// <summary>Game hours slept since <see cref="Start"/>.</summary>
    public double SleptHours => _sleptHours;

    /// <summary>Raises the selection by one hour. Ignored while sleeping.</summary>
    public void Increase()
    {
        if (!IsSleeping) Hours = Math.Min(MaxHours, Hours + 1);
    }

    /// <summary>Lowers the selection by one hour. Ignored while sleeping.</summary>
    public void Decrease()
    {
        if (!IsSleeping) Hours = Math.Max(MinHours, Hours - 1);
    }

    /// <summary>Begins sleeping: sets the player's sleeping property.</summary>
    public void Start()
    {
        if (IsSleeping) return;
        IsSleeping = true;
        _player.IsSleeping = true;
        _sleptHours = 0;
    }

    /// <summary>Stops sleeping early or at the end, and clears the player's sleeping property.</summary>
    public void Stop()
    {
        IsSleeping = false;
        _player.IsSleeping = false;
    }

    /// <summary>Whether the chosen hours have passed. The caller advances the clock with the last step, then calls <see cref="Stop"/>,
    /// so that step still counts as sleep for the stats.</summary>
    public bool IsFinished => IsSleeping && _sleptHours >= Hours;

    /// <summary>Game time to advance for one real frame while sleeping, at the given hours per real second of the
    /// normal clock; zero when not sleeping or finished.</summary>
    public TimeSpan Step(double realSeconds, double normalHoursPerSecond)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(realSeconds);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(normalHoursPerSecond);
        if (!IsSleeping || IsFinished) return TimeSpan.Zero;
        // Differences of rounded totals telescope, so the steps add up to exactly the chosen hours.
        TimeSpan before = TimeSpan.FromHours(_sleptHours);
        _sleptHours = Math.Min(_sleptHours + realSeconds * normalHoursPerSecond * ClockFactor, Hours);
        return TimeSpan.FromHours(_sleptHours) - before;
    }
}
