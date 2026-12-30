#if IMPORTED_SCENE
using Godot;
using OpenPathologic.Runtime;

namespace OpenPathologic.Godot;

internal static class ClockCheck
{
    internal static async Task Run(RoomView view, RoomScriptServices services, ScriptHost world)
    {
        const int framesPerSecond = 60;
        const int seconds = 10;
        GameClock clock = services.Host.Clock;
        TimeSpan start = TimeSpan.FromHours(10) - TimeSpan.FromMinutes(1);
        services.Advance(start - clock.Elapsed);
        if (!world.PendingEvents.Contains((45008, TimeSpan.FromHours(10))) || Reminders() != 0)
            throw new InvalidOperationException("Expected the pending 10:00 Kain reminder.");

        Simulate(2);
        await view.EnterTown();
        TownAmbience ambience = view.Active.GetChildren().OfType<TownAmbience>().Single();
        CheckPeriod("morning", birds: true);
        Simulate(3);
        if (clock.TimeOfDay != new TimeOnly(10, 0) || Reminders() != 1)
            throw new InvalidOperationException("Expected the reminder on the frame reaching 10:00.");
        if (!services.WorldSounds.Contains("kolokol")) throw new InvalidOperationException("The bell must ring at the hours.");
        await CheckAfterPhysics("day", birds: true);
        Simulate(seconds - 5);
        if (Reminders() != 1 || world.PendingEvents.Any(e => e.Id == 45008))
            throw new InvalidOperationException("Expected exactly one Kain reminder.");
        GD.Print($"clock_seconds={seconds} fps={framesPerSecond} game_minutes={(clock.Elapsed - start).TotalMinutes} reminders={Reminders()}");

        // At Eva's door the morning/day bird should drop out on the first evening tick.
        services.Advance(TimeSpan.FromHours(17) - clock.Elapsed);
        using var key = new InputEventKey { PhysicalKeycode = Key.F11, Pressed = true };
        view._UnhandledInput(key);
        await CheckAfterPhysics("evening", birds: false);
        services.Advance(TimeSpan.FromHours(2));
        await CheckAfterPhysics("night", birds: false);
        await NightShowCheck.Run(view, services);

        int Reminders() => world.Messages.Count(m => m is { FirstId: 501154, SecondId: 501153, Hours: 10 });

        void Simulate(int count)
        {
            TimeSpan expected = clock.Elapsed + TimeSpan.FromMinutes(GameClock.GameMinutesPerRealSecond * count);
            for (int i = 0; i < count * framesPerSecond; i++)
                view.AdvanceFrame(1.0 / framesPerSecond);
            if (clock.Elapsed != expected || world.Clock.Elapsed != expected)
                throw new InvalidOperationException("Scene and world clocks must both advance at the game rate.");
        }

        async Task CheckAfterPhysics(string period, bool birds)
        {
            await view.ToSignal(view.GetTree(), SceneTree.SignalName.PhysicsFrame);
            await view.ToSignal(view.GetTree(), SceneTree.SignalName.ProcessFrame);
            CheckPeriod(period, birds);
        }

        void CheckPeriod(string period, bool birds)
        {
            bool active = ambience.ActiveKeys.Any(key => key.StartsWith("sound_birds.xml:", StringComparison.Ordinal));
            GD.Print($"time={clock.TimeOfDay:HH:mm} period={ambience.Period} birds={active}");
            if (ambience.Period != period || active != birds)
                throw new InvalidOperationException("Unexpected town ambience for the clock.");
            // ENG-80: only the plague clouds answer to the detector (SetVisirVisibility), and day 1 has none.
            if (services.World!.Regions.Count == 0 || services.World.Regions.Values.SelectMany(region => region).Any(spawn => spawn.Name == "fog"))
                throw new InvalidOperationException("Day 1 must have no plague clouds.");
        }
    }
}
#endif
