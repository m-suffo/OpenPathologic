#if IMPORTED_SCENE
using System.Diagnostics;
using Godot;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Runtime;
using static OpenPathologic.Godot.CheckTools;

namespace OpenPathologic.Godot;

// ENG-84: an hour that passes at once (F11) and an hour slept, in houses with people and in the street, must not stop the game.
// The houses come first, before the town is built, as after loading a game saved in one: the figures of the town have no models then,
// and an idle script that goes on unseen repeats its clip for every two seconds skipped.
internal static class SleepCheck
{
    // Before the fix an hour in a house took some 15000 script requests, and now under 3000. Each one is a line of the log, which takes
    // from 0.04 ms to 2 ms depending on where it goes: the seconds alone would not tell on a fast log.
    private const int MaxHouseRequests = 6000;
    private const double MaxSeconds = 10, MaxStreetSleepSeconds = 40;
    private static readonly string[] Places = ["cot_lara_danko.isc", "shouse1_kabak_danko.isc", "house2_shop_dt05.isc", "House6_01.isc", WorldStart.OutdoorScene];

    internal static async Task Run(RoomView view, RoomScriptServices services, PlayerSession session)
    {
        WorldStart world = services.World!;
        QuestWorld quests = world.Quests!;
        GameClock clock = services.Host.Clock;
        services.Advance(TimeSpan.FromHours(10) - clock.Elapsed);
        foreach (string scene in Places)
        {
            bool isStreet = scene == WorldStart.OutdoorScene;
            if (isStreet) await view.EnterTown();
            else
            {
                ScenePoint point = world.GetLocator(scene, "pt_door1") ?? throw new InvalidOperationException($"No arrival point in {scene}.");
                await view.Enter(new PlayerPlacement(scene, point.Position, point.Direction));
            }
            for (int i = 0; i < 60; i++) await Frame();

            await Measure("f11", MaxSeconds, async () =>
            {
                using var key = new InputEventKey { PhysicalKeycode = Key.F11, Pressed = true };
                view._UnhandledInput(key);
                await Frame();
                await Frame();
            });
            await Measure("sleep", isStreet ? MaxStreetSleepSeconds : MaxSeconds, async () =>
            {
                session.OpenWindow();
                while (session.Sleep.Hours > 1) session.Window.Press("button_minus");
                session.Window.Press("sleep");
                while (session.Window.Visible) await Frame();
            });

            async Task Measure(string way, double maxSeconds, Func<Task> pass)
            {
                TimeSpan start = clock.Elapsed;
                int before = quests.Requests.Count;
                var watch = Stopwatch.StartNew();
                await pass();
                double seconds = watch.Elapsed.TotalSeconds;
                int requests = quests.Requests.Count - before;
                GD.Print($"sleep_hour scene={scene} way={way} seconds={seconds:F2} requests={requests}");
                Require((clock.Elapsed - start).TotalHours is >= 1 and < 1.1, $"Not one hour but {clock.Elapsed - start} passed in {scene} ({way}).");
                Require(seconds < maxSeconds, $"An hour in {scene} took {seconds:F1} s ({way}).");
                Require(isStreet || requests < MaxHouseRequests, $"An hour in {scene} took {requests} script requests ({way}).");
            }
        }
        GD.Print("Sleep check passed.");

        // The session ticks by itself, as in play; only the frame of the view is off in a check.
        async Task Frame()
        {
            view.AdvanceFrame(1.0 / 60);
            await view.ToSignal(view.GetTree(), SceneTree.SignalName.ProcessFrame);
        }
    }
}
#endif
