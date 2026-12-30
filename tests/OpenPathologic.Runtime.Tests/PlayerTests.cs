using OpenPathologic.Formats;

namespace OpenPathologic.Runtime.Tests;

internal static class PlayerTests
{
    // Synthetic Extras in the shape of the player XML: no original bytes.
    private const string Extras = """
        <Extras>
          <EyesHeight>150</EyesHeight>
          <Properties>
            <health type="float">1</health>
            <hunger type="float">0</hunger>
            <immunity type="float">0.5</immunity>
            <tiredness type="float">0.25</tiredness>
            <disease type="float">0</disease>
            <money type="int">120</money>
            <DiseaseSpeed type="int">2</DiseaseSpeed>
          </Properties>
          <Items>
            <Item1><Name>kerosene</Name><Amount>8</Amount></Item1>
            <Item2><Name>glove</Name></Item2>
            <Item2><Name>kerosene</Name><Amount>99</Amount></Item2>
          </Items>
        </Extras>
        """;

    private static void Check(bool condition)
    {
        if (!condition) throw new InvalidOperationException("Failed assertion.");
    }

    private static bool Near(double value, double expected, double tolerance) => Math.Abs(value - expected) <= tolerance;

    internal static void ReadExtras()
    {
        PlayerState state = PlayerState.FromExtras(Extras);
        Check(state.Money == 120 && state.DiseaseSpeed == 2 && state.EyesHeightCentimeters == 150);
        Check(state.Health == 1 && state.Immunity == 0.5 && state.Tiredness == 0.25 && state.Hunger == 0);
        // The second Item2 shares its tag with the first and is ignored.
        Check(state.Kerosene == 8);
        bool threw = false;
        try { PlayerState.FromExtras("<Extras><Properties><money>x</money></Properties></Extras>"); }
        catch (MalformedDataException) { threw = true; }
        Check(threw);
        threw = false;
        try { PlayerState.FromExtras("<Extras"); }
        catch (MalformedDataException) { threw = true; }
        Check(threw);
    }

    internal static void Rates()
    {
        PlayerState state = PlayerState.FromExtras(Extras);
        state.Tiredness = 0;
        state.Advance(TimeSpan.FromHours(12));
        // Per game hour: hunger 1/24, exhaustion 1/16, immunity kept at one half, nothing else moves.
        Check(Near(state.Hunger, 0.5, 0.001) && Near(state.Tiredness, 0.75, 0.001));
        Check(Near(state.Immunity, 0.5, 0.001) && state.Health == 1 && state.Disease == 0);
        state.Advance(TimeSpan.FromHours(12));
        Check(state.Hunger == 1 && state.Tiredness == 1 && state.Health == 0);

        // Hunger 1 costs 1/3 of health per hour, exhaustion 1 another 1/6.
        PlayerState starving = PlayerState.FromExtras(Extras);
        starving.Hunger = 1;
        starving.Tiredness = 0;
        starving.Advance(TimeSpan.FromHours(1));
        Check(Near(1 - starving.Health, 1.0 / 3, 0.001));
        starving.Health = 1;
        starving.Tiredness = 1;
        starving.Advance(TimeSpan.FromHours(1));
        Check(Near(1 - starving.Health, 0.5, 0.001));
        starving.Advance(TimeSpan.FromHours(5));
        Check(starving.Health == 0);

        PlayerState whole = PlayerState.FromExtras(Extras);
        PlayerState parts = PlayerState.FromExtras(Extras);
        whole.Advance(TimeSpan.FromHours(1));
        parts.Advance(TimeSpan.FromMinutes(30));
        parts.Advance(TimeSpan.FromMinutes(30));
        Check(Near(whole.Hunger, parts.Hunger, 1e-9) && Near(whole.Tiredness, parts.Tiredness, 1e-9));
        bool threw = false;
        try { state.Advance(TimeSpan.FromSeconds(-1)); }
        catch (ArgumentOutOfRangeException) { threw = true; }
        Check(threw);
    }

    internal static void Immunity()
    {
        PlayerState state = PlayerState.FromExtras(Extras);
        state.Immunity = 0.1;
        state.Advance(TimeSpan.FromHours(4));
        Check(state.Immunity == 0.5 || Near(state.Immunity, 0.5, 0.001));
        state.Immunity = 1;
        state.Advance(TimeSpan.FromHours(4));
        // From 1 it falls by 1/16 per hour until one half, and never below.
        Check(Near(state.Immunity, 0.75, 0.001));
        state.Advance(TimeSpan.FromHours(40));
        Check(state.Immunity is >= 0.49 and <= 0.5);
    }

    internal static void Disease()
    {
        PlayerState state = PlayerState.FromExtras(Extras);
        state.DiseaseSpeed = 1;
        state.Disease = 0.0005;
        state.Advance(TimeSpan.FromHours(1));
        // Below 0.001 the infection resets to zero.
        Check(state.Disease == 0);
        state.Disease = 0.1;
        state.Advance(TimeSpan.FromHours(1));
        Check(Near(state.Disease, 0.1 + 0.00694444, 0.0002));
        state.Disease = 0.5;
        double health = state.Health;
        state.Advance(TimeSpan.FromHours(1));
        Check(Near(state.Disease, 0.5 + 0.0416667, 0.001) && health - state.Health > 0.08);
        state.Advance(TimeSpan.FromHours(20));
        Check(state.Disease == 1);
    }

    internal static void Sleeping()
    {
        PlayerState state = PlayerState.FromExtras(Extras);
        state.Tiredness = 0.5;
        var sleep = new PlayerSleep(state);
        Check(sleep.Hours == 6 && !sleep.IsSleeping);
        sleep.Decrease();
        Check(sleep.Hours == 5);
        for (int i = 0; i < 9; i++) sleep.Decrease();
        Check(sleep.Hours == 1);
        for (int i = 0; i < 9; i++) sleep.Increase();
        Check(sleep.Hours == 6);
        const double hoursPerSecond = 1.0 / 300;
        Check(sleep.Step(1, hoursPerSecond) == TimeSpan.Zero);
        sleep.Start();
        Check(state.IsSleeping);
        sleep.Decrease();
        Check(sleep.Hours == 6);
        var clock = new GameClock();
        int frames = 0;
        while (!sleep.IsFinished)
        {
            TimeSpan duration = sleep.Step(1.0 / 60, hoursPerSecond);
            clock.Advance(duration);
            state.Advance(duration);
            frames++;
        }
        sleep.Stop();
        // 200 times the normal rate: six hours in nine real seconds, ended exactly.
        Check(frames is >= 539 and <= 541 && clock.Elapsed == TimeSpan.FromHours(6) && !state.IsSleeping);
        Check(state.Tiredness == 0 && Near(state.Hunger, 0.25, 0.001) && state.Health == 1);
        sleep.Start();
        sleep.Step(1, hoursPerSecond);
        Check(Near(sleep.SleptHours, 200.0 / 300, 1e-9));
        sleep.Stop();
        Check(!state.IsSleeping && sleep.Step(1, hoursPerSecond) == TimeSpan.Zero);
    }

    internal static void Finder()
    {
        PlayerState state = PlayerState.FromExtras("<Extras><Properties><visir type=\"int\">1</visir><vcharge type=\"int\">100</vcharge></Properties></Extras>");
        Check(state is { FinderLevel: 1, FinderCharge: 100 });
        var finder = new Plaguefinder(state.FinderLevel, state.FinderCharge);
        Check(finder.Toggle() && finder.Charge == 95);
        finder.Tick(0.6, false);
        Check(finder.Charge == 95);
        finder.Tick(0.6, false);
        Check(finder.Charge == 94);
        finder.Tick(20, isSleeping: true);
        Check(finder.IsOn && finder.Charge == 94);
        finder.Tick(93, false);
        Check(finder.IsOn && finder.Charge == 1);
        // The last point turns it off; ten are needed to turn it on again, one every three seconds.
        finder.Tick(1, false);
        Check(!finder.IsOn && finder.Charge == 0 && !finder.Toggle());
        finder.Tick(29, false);
        Check(finder.Charge == 9 && !finder.Toggle());
        finder.Tick(3, false);
        Check(finder.Charge == 10 && finder.Toggle() && finder.Charge == 5 && !finder.Toggle());
        finder.Tick(1000, false);
        Check(finder.Charge == 100);
        Check(!new Plaguefinder(0, 100).Toggle());
    }

    internal static void Gear()
    {
        var gear = new PlayerGear(2, seed: 3);
        gear.UpdateEyes(true, 0.05);
        Check(Near(gear.EyesCoefficient, 0.94, 1e-6));
        gear.UpdateEyes(true, 1);
        Check(gear.EyesCoefficient == PlayerGear.CrouchCoefficient);
        gear.UpdateEyes(false, 0.1);
        Check(Near(gear.EyesCoefficient, 0.92, 1e-6));
        gear.UpdateEyes(false, 1);
        Check(gear.EyesCoefficient == 1);

        Check(!gear.Toggle(isSleeping: true) && gear.Kerosene == 2);
        Check(gear.Toggle(false) && gear.IsLanternOn && gear.Kerosene == 1);
        for (int i = 0; i < 290; i++)
        {
            gear.Burn(1.0 / 60, false);
            Check(gear.Flicker is >= PlayerGear.FlickerMin and <= PlayerGear.FlickerMax);
        }
        // Past five lit seconds one unit goes; with none left the light goes out.
        Check(gear.IsLanternOn && gear.Kerosene == 1);
        gear.Burn(0.2, false);
        Check(gear.IsLanternOn && gear.Kerosene == 0);
        gear.Burn(5.5, false);
        Check(!gear.IsLanternOn);
        Check(!gear.Toggle(false));
        var other = new PlayerGear(1);
        Check(other.Toggle(false) && !other.Toggle(false) && other.Kerosene == 0);
        other = new PlayerGear(5);
        other.Toggle(false);
        other.Burn(0.1, isSleeping: true);
        Check(!other.IsLanternOn);
        Check(PlayerGear.LanternColor.Red is > 0.480f and < 0.481f);
    }
}
