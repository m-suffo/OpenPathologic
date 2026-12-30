namespace OpenPathologic.Runtime.Tests;

internal static class GameClockTests
{
    internal static void FrameRates()
    {
        foreach (int fps in new[] { 30, 60, 144 })
        {
            GameClock clock = GameClock.NewGame();
            for (int i = 0; i < 5 * fps; i++)
            {
                if (i == 1) clock.Advance(TimeSpan.FromHours(1));
                clock.Advance(clock.FrameDuration(1.0 / fps));
            }
            if (clock.TimeOfDay != new TimeOnly(7, 1))
                throw new InvalidOperationException($"Unexpected time at {fps} fps.");
        }
    }

    internal static void Midnight()
    {
        var clock = new GameClock();
        clock.Set(1, new TimeOnly(23, 59, 54));
        var host = new ScriptHost(clock, _ => { });
        var calls = new List<(int, float, TimeSpan)>();
        host.Run(new SceneScript(() => host.SetTimeEvent(7, 24),
            (id, hours) => calls.Add((id, hours, clock.Elapsed))));
        foreach (double delta in new[] { 0.1, 0.25, 0.45, 0.2 })
            host.Advance(clock.FrameDuration(delta));
        if (calls is not [(7, 24, var due)] || due != TimeSpan.FromDays(1) ||
            clock.Day != 2 || clock.TimeOfDay != new TimeOnly(0, 0, 6))
            throw new InvalidOperationException("Expected one callback at midnight and six seconds of overshoot.");
    }

    internal static void FrameInput()
    {
        var clock = new GameClock();
        foreach (double invalid in new[] { -1, double.NaN, double.PositiveInfinity, double.MaxValue })
        {
            try { clock.FrameDuration(invalid); }
            catch (ArgumentOutOfRangeException) { continue; }
            throw new InvalidOperationException("Accepted an invalid frame duration.");
        }
        double tinyFrame = 0.4 / (GameClock.GameMinutesPerRealSecond * TimeSpan.TicksPerMinute);
        if (clock.FrameDuration(tinyFrame) != TimeSpan.Zero) throw new InvalidOperationException();
        clock.Set(1, default);
        if (clock.FrameDuration(tinyFrame) != TimeSpan.Zero || clock.FrameDuration(tinyFrame).Ticks != 1 ||
            clock.Elapsed != TimeSpan.Zero)
            throw new InvalidOperationException("Expected fresh fractional ticks without advancing the clock.");
    }
}
