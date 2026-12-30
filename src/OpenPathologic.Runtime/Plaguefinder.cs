namespace OpenPathologic.Runtime;

/// <summary>The Bachelor's plague detector (<c>visir</c>, "Plaguefinder" in the options; ENG-80), after <c>player_visir.bin</c> and the
/// key handler of <c>player_danko.bin</c>. Its charge goes down while it is on and comes back while it is off. Times are real seconds,
/// as the script's <c>sync</c> returns frame time. Not thread-safe.</summary>
public sealed class Plaguefinder
{
    /// <summary>The full charge.</summary>
    public const int MaxCharge = 100;
    /// <summary>The least charge that turns it on.</summary>
    public const int MinCharge = 10;
    /// <summary>What turning it on costs; after that, one point per second.</summary>
    public const int StartCost = 5;
    /// <summary>Seconds off for each point that comes back.</summary>
    public const int SecondsPerRecharge = 3;

    private double _seconds;
    internal double Seconds => _seconds;

    /// <summary>Creates the detector, off. A <paramref name="level"/> of 0 is no detector.</summary>
    public Plaguefinder(int level, int charge)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(level);
        Level = level;
        Charge = Math.Clamp(charge, 0, MaxCharge);
    }

    /// <summary>Its lenses (<c>visir</c>): the lit parts of the scale, 1 at the start and up to 4.</summary>
    public int Level { get; }
    /// <summary>Charge left (<c>vcharge</c>), 0 to <see cref="MaxCharge"/>.</summary>
    public int Charge { get; private set; }
    /// <summary>Whether it is in front of the eyes.</summary>
    public bool IsOn { get; private set; }

    /// <summary>Presses its key. Returns the new state.</summary>
    public bool Toggle()
    {
        if (IsOn) IsOn = false;
        else if (Level > 0 && Charge >= MinCharge)
        {
            IsOn = true;
            Charge -= StartCost;
        }
        _seconds = 0;
        return IsOn;
    }

    /// <summary>Passes a frame. Asleep, a detector left on neither spends nor recovers.</summary>
    public void Tick(double realSeconds, bool isSleeping)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(realSeconds);
        if (Level == 0) return;
        if (IsOn && isSleeping)
        {
            _seconds = 0;
            return;
        }
        _seconds += realSeconds;
        int period = IsOn ? 1 : SecondsPerRecharge, points = (int)(_seconds / period);
        if (points == 0) return;
        _seconds %= period;
        Charge = Math.Clamp(Charge + (IsOn ? -points : points), 0, MaxCharge);
        if (Charge > 0 || !IsOn) return;
        IsOn = false;
        _seconds = 0;
    }

    /// <summary>Puts back a saved charge and state.</summary>
    internal void Restore(int charge, bool isOn, double seconds = 0)
    {
        if (charge is < 0 or > MaxCharge || isOn && (Level == 0 || charge == 0))
            throw new Formats.MalformedDataException("The save holds an impossible detector charge.");
        if (!double.IsFinite(seconds) || seconds < 0 || seconds >= (isOn ? 1 : SecondsPerRecharge) || Level == 0 && seconds != 0)
            throw new Formats.MalformedDataException("The save holds an impossible detector interval.");
        Charge = charge;
        IsOn = isOn;
        _seconds = seconds;
    }
}
