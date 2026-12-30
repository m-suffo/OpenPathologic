using System.Numerics;
using OpenPathologic.Formats;

namespace OpenPathologic.Runtime;

/// <summary>ForceWeather arguments. Sky order is back, front, left, right, up, then the same in rain.
/// The roles of the four colours remain hypotheses (ENG-12j). Distances are scene units.</summary>
public sealed record WeatherPreset(IReadOnlyList<string> Sky, bool Flag, Vector3 Sun, Vector3 Ambient,
    float FogStart, float FogEnd, Vector3 ClearFog, Vector3 RainFog);

/// <summary>A transition in absolute game hours. Linear display-space interpolation is a hypothesis.</summary>
public readonly record struct WeatherSample(WeatherPreset From, WeatherPreset To, double StartHours, double EndHours,
    float Blend, float RainLevel, Vector3 AmbientMod = default)
{
    /// <summary>Interpolated sun colour.</summary>
    public Vector3 Sun => Vector3.Lerp(From.Sun, To.Sun, Blend);

    /// <summary>Interpolated ambient colour.</summary>
    public Vector3 Ambient => Vector3.Lerp(From.Ambient, To.Ambient, Blend);

    /// <summary>Sky shader weight for the rain faces of both presets.</summary>
    public float RainSkyBlend => RainLevel;

    /// <summary>Interpolated fog colour.</summary>
    public Vector3 Fog => Vector3.Lerp(Vector3.Lerp(From.ClearFog, To.ClearFog, Blend),
        Vector3.Lerp(From.RainFog, To.RainFog, Blend), RainLevel);
}

/// <summary>Where the sun stands at an hour of the day. Deviation from the original: weather.bin only gives the sun colour, which is
/// lit from 06:00 to 21:00; the arc over those hours is ours (ENG-45). Azimuth is in degrees east (+) or west (-) of south.</summary>
public readonly record struct SunPosition(float ElevationDegrees, float AzimuthDegrees)
{
    private const double RiseHour = 6;
    private const double SetHour = 21;
    // The floor keeps the shadows of the first and last hour from stretching without end.
    private const double LowestDegrees = 8;
    private const double HighestDegrees = 45;

    /// <summary>East at 06:00, south and highest at 13:30, west at 21:00. It stays at the west end until 01:30 and waits in the
    /// east after that; the sun is black at night.</summary>
    public static SunPosition At(double hourOfDay)
    {
        double hour = hourOfDay < 1.5 ? hourOfDay + 24 : hourOfDay;
        double passed = Math.Clamp((hour - RiseHour) / (SetHour - RiseHour), 0, 1);
        return new SunPosition((float)(LowestDegrees + (HighestDegrees - LowestDegrees) * Math.Sin(Math.PI * passed)),
            (float)(90 - 180 * passed));
    }
}

/// <summary>A development look at another hour or rain level. Null keeps the world's own.</summary>
public readonly record struct SkyPreview(double? HourOfDay, float? RainLevel);

/// <summary>Runs the imported weather entry on a private clock to collect the campaign's daily transitions.
/// Sampling borrows the world's clock, including its exact save v1 restoration. Not thread-safe.</summary>
public sealed class TownWeather
{
    private readonly GameClock _clock;
    private readonly GameClock _schedule = GameClock.NewGame();
    private readonly List<WeatherSample> _changes = [];
    private bool _missingDifference;
    private readonly QuestWorld _quests;
    private Random _random;
    private int _seed;
    private readonly List<Storm> _storms = [];
    private readonly List<Thunder> _thunder = [];
    private double? _firstDelay;
    private const double HoursPerSecond = GameClock.GameMinutesPerRealSecond / 60;

    // The generated entry loops synchronously, with no yield at Sleep. Stop at the next
    // dawn after the last special day in R642. No iterator state needs serializing.
    private sealed class ScheduleCompleteException : Exception;

    internal TownWeather(QuestWorld quests, Func<ScriptHost, QuestNatives, QuestScript> create)
    {
        _clock = quests.Host.Clock;
        _quests = quests;
        quests.World.SaveWeatherSeed();
        _seed = quests.World.WeatherSeed;
        _random = new Random(_seed);
        var actor = new QuestActor(0, "weather", QuestActorKind.Blank, WorldStart.OutdoorScene) { ScriptName = "weather.bin" };
        var services = new QuestNatives(quests, actor) { Weather = this };
        var host = new ScriptHost(_schedule, quests.Host.Trace);
        try
        {
            create(host, services).Entry();
        }
        catch (ScheduleCompleteException) { }
        if (_changes.Count == 0) throw new UnsupportedFormatException("Missing initial weather.");
        Forecast();
    }

    /// <summary>All the sky sets needed before the texture archive closes.</summary>
    public IEnumerable<WeatherPreset> Presets => _changes.Select(change => change.To);

    /// <summary>Changes only what is seen and heard of the sky. The clock, the quests, the forecast and saves never read it.</summary>
    public SkyPreview Preview { get; set; }

    /// <summary>The hours the sky shows: the world's, or the previewed hour of the same day.</summary>
    public double SkyHours => Preview.HourOfDay is { } hour ? Math.Floor(Hours / 24) * 24 + hour : Hours;

    /// <summary>Current transition, including after sleeping, crossing midnight or loading.</summary>
    public WeatherSample Current
    {
        get
        {
            double now = SkyHours;
            // After day 12 the script repeats the ordinary day (day 3).
            double day = Math.Floor((now - 6) / 24) + 1;
            double offset = day > 12 ? (day - 3) * 24 : 0;
            int i = _changes.Count - 1;
            while (i > 0 && now - offset < _changes[i].StartHours) i--;
            WeatherSample change = _changes[i];
            double start = change.StartHours + offset, end = change.EndHours + offset;
            float blend = end == start ? 1 : (float)Math.Clamp((now - start) / (end - start), 0, 1);
            RestoreForecast();
            float rain = Preview.RainLevel ?? GetModifierLevel(now);
            return change with
            {
                StartHours = start,
                EndHours = end,
                Blend = blend,
                RainLevel = rain,
                // A previewed hour stands still, and could stand on a lightning flash.
                AmbientMod = Preview.HourOfDay == null ? AmbientAt(now) : Vector3.Zero
            };
        }
    }

    // Handler 7 is absent from the generated QuestScript. These intervals implement its observed
    // timer edges directly. Store the schedule, not a frame counter, so sleeps skip expired effects.
    private readonly record struct Storm(double Start, double Fade, float Peak)
    {
        // 40: Rain, ModLinear(level, 2 * level). 41: ModLinear(0, 2).
        // 42: Bright and ModNothing restore zero. Units here are inferred game hours.
        internal double End => Fade + 2;

        internal float Level(double now)
        {
            if (now < Start || now >= End) return 0;
            double rise = Math.Min(Peak, (Math.Min(now, Fade) - Start) / 2);
            return (float)(rise * (now <= Fade ? 1 : (End - now) / 2));
        }
    }

    private readonly record struct Thunder(double Flash, double Sound, int Variant);

    private void RestoreForecast()
    {
        // Loading into a world created with another seed must reproduce the saved first rand(2,20).
        if (_seed == _quests.World.WeatherSeed || _firstDelay == null) return;
        _seed = _quests.World.WeatherSeed;
        _random = new Random(_seed);
        _firstDelay = 2 + (float)_random.NextDouble() * 18;
        _storms.Clear();
        _thunder.Clear();
        Forecast();
    }

    private void Forecast()
    {
        if (_firstDelay is not { } first) return;
        double start = GameClock.NewGameTime.ToTimeSpan().TotalHours + first;
        // Bound precomputation to the campaign, including the night into day 13.
        while (start < 12 * 24 + 6)
        {
            float peak = (float)Range(0.2, 1);
            double flash = start + Range(60, 120) * HoursPerSecond;
            var storm = new Storm(start, start + Range(1, 8), peak);
            _storms.Add(storm);
            // Timer 43 reschedules before testing GetModifierLevel >= 0.3 (334-338).
            while (flash < storm.End)
            {
                double next = flash + Range(60, 120) * HoursPerSecond;
                if (storm.Level(flash) >= 0.3f)
                {
                    // Approximate 52..60 by one short SetAmbientMod pulse, then timer 50.
                    double sound = flash + (8 * Range(0.01, 0.015) + Range(2, 3)) * HoursPerSecond;
                    _thunder.Add(new Thunder(flash, sound, _random.Next(3) + 1));
                }
                flash = next;
            }
            start = storm.End + Range(2, 20);
        }

        double Range(double low, double high) => low + _random.NextDouble() * (high - low);
    }

    private float GetModifierLevel(double now)
    {
        foreach (Storm storm in _storms)
            if (now < storm.End) return storm.Level(now);
        return 0;
    }

    private Vector3 AmbientAt(double now)
    {
        foreach (Thunder thunder in _thunder)
        {
            if (thunder.Flash > now) break;
            if (now - thunder.Flash < 0.1 * HoursPerSecond) return new Vector3(1, 1, 183f / 255);
        }
        return Vector3.Zero;
    }

    /// <summary>Absolute world time for consumers that poll sound cues.</summary>
    public double Hours => _clock.Elapsed.TotalHours;

    /// <summary>PlaySound key due since the previous frame. Hypothesis: only the active town permits thunder.
    /// Skip historical sounds on time jumps and re-entry.</summary>
    public string? ThunderSince(double previousHours)
    {
        double now = Hours;
        if (!(_quests.TownShown ?? _quests.World.PlayerScene == WorldStart.OutdoorScene) ||
            now <= previousHours || now - previousHours > HoursPerSecond) return null;
        RestoreForecast();
        foreach (Thunder thunder in _thunder)
        {
            if (thunder.Sound > now) break;
            if (thunder.Sound > previousHours) return thunder.Variant switch { 1 => "thunder1", 2 => "thunder2", _ => "thunder3" };
        }
        return null;
    }

    // R686 computes target - (time % 24). The current transpiler emits Unproven(695,50)
    // instead of assigning this result for the non-wrapping branch. Only that exact site
    // uses the observed target literals (59/68, 110 or 135/144, 170/179, 205).
    internal void MissingDifference() => _missingDifference = true;

    private float Duration(float hours, bool sleep)
    {
        if (!_missingDifference) return hours;
        _missingDifference = false;
        int hour = _schedule.TimeOfDay.Hour;
        int target = (hour, sleep) switch
        {
            (6, false) => 8,
            (6, true) => 10,
            (10, false) => 11,
            (10, true) => 18,
            (18, false) => 19,
            (18, true) => 20,
            (20, false) => 21,
            _ => throw new UnsupportedFormatException("Unexpected weather time difference.")
        };
        return target - hour;
    }

    internal void Call(string name, object?[] a)
    {
        double now = _schedule.Elapsed.TotalHours;
        switch (name)
        {
            case "rand" when a is [_, int low, int high]:
                a[0] = low + (float)_random.NextDouble() * (high - low);
                return;
            case "SetTimer" when a is [40, float first] && first > 0 && float.IsFinite(first):
                _firstDelay = first;
                return;
            case "ForceWeather" when a.Length == 17:
            case "ChangeWeather" when a.Length == 18 && a[17] is float && _changes.Count > 0:
                if (_changes.Count >= 64 || a[..10].Any(value => value is not string { Length: > 0 }) ||
                    a[10..17] is not [bool flag, Vector3 sun, Vector3 ambient, float near, float far, Vector3 clear, Vector3 rain] ||
                    !(near >= 0 && far > near && float.IsFinite(far)))
                    throw new UnsupportedFormatException("Invalid weather preset.");
                var preset = new WeatherPreset(Array.AsReadOnly(a[..10].Cast<string>().ToArray()), flag, sun, ambient,
                    near, far, clear, rain);
                float duration = a.Length == 17 ? 0 : Duration((float)a[17]!, false);
                if (!(duration >= 0 && duration <= 24)) throw new UnsupportedFormatException("Invalid weather duration.");
                _changes.Add(new WeatherSample(a.Length == 17 ? preset : _changes[^1].To, preset, now, now + duration, 0, 0));
                return;
            case "Sleep" when a is [float delay]:
                float hours = Duration(delay, true);
                if (!(hours > 0 && hours <= 24)) throw new UnsupportedFormatException("Invalid weather sleep.");
                _schedule.Advance(TimeSpan.FromHours(hours));
                if (_schedule.Day > 12) throw new ScheduleCompleteException();
                return;
            default:
                throw new UnsupportedFormatException("Unexpected weather native or arguments.");
        }
    }
}
