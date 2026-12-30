#if IMPORTED_SCENE
using Godot;
using OpenPathologic.Runtime;
using static OpenPathologic.Godot.CheckTools;

namespace OpenPathologic.Godot;

/// <summary>The theatre's night of ENG-64 (part of <c>clock-check</c>): nothing before midnight, then once the bachelor in the hall and the
/// show on the stage, through the scene's own script.</summary>
internal static class NightShowCheck
{
    // From the town, on the evening of the first day, with the theatre already open.
    internal static async Task Run(RoomView view, RoomScriptServices services)
    {
        const string entrance = "theater@door1", exit = "itheater@door1", figure = "cs_mask_danko";
        WorldStart world = services.World!;
        QuestWorld quests = world.Quests!;
        GameClock clock = services.Host.Clock;

        QuestActors evening = await Enter();
        Require(evening.Playback == null && quests.CameraMotion == null && !world.Variables.ContainsKey("Performance1"), "There is no show before midnight.");
        await Cross(exit);

        // The day's main quest is done, or the game would end at midnight.
        world.Call("SetVariable", ["d1q01", 1000]);
        services.Advance(new TimeSpan(1, 0, 30, 0) - clock.Elapsed);
        // The controls must come back at the end, and other checks may have left them off.
        var player = (RoomPlayer)view.GetViewport().GetCamera3D().GetParent();
        player.EnableControls();
        QuestActors night = await Enter();
        int handle = quests.Find(figure)?.Handle ?? throw new InvalidOperationException("The bachelor must sit in the hall.");
        Require(night.Playback != null && quests.CameraMotion == "cs_mask_danko1.mot" && night.Nodes.ContainsKey(handle) && Equals(world.Variables.GetValueOrDefault("Performance2"), 1),
            "The first night must start with the camera of the hall.");
        Require(!player.IsPhysicsProcessing(), "The player must stand still in the hall.");
        Require(services.SoundPlays.Any(play => play.Key == "nightmask1.ogg"), "The hall must have its music.");
        double hall = await Wait(() => night.Night != null, 50);
        Require(night.Playback == null && quests.Find(figure) == null && view.GetTree().Paused && quests.UnsafeToSave != null, "The show must follow the hall and stop the game.");

        var shots = new List<int>();
        TimeSpan before = clock.Elapsed;
        double show = await Wait(() =>
        {
            if (night.Night is { CurrentShot: >= 0 and var shot } && !shots.Contains(shot)) shots.Add(shot);
            return night.Night == null;
        }, 40);
        Require(shots.SequenceEqual(Enumerable.Range(0, 10)), $"The show must have its ten shots, not {string.Join(',', shots)}.");
        // A frame or two pass between the end and this check.
        Require(clock.Elapsed - before < TimeSpan.FromSeconds(1) && !view.GetTree().Paused && quests.Movie == null &&
            view.GetViewport().GetCamera3D().GetParent() == player && player.IsPhysicsProcessing(), "The game must go on after the show.");

        await Cross(exit);
        QuestActors again = await Enter();
        Require(again.Playback == null && again.Night == null && quests.CameraMotion == null, "The night has one show.");
        await Cross(exit);
        GD.Print($"night_show hall_seconds={hall:0.0} show_seconds={show:0.0} shots={shots.Count}");

        async Task<QuestActors> Enter()
        {
            await Cross(entrance);
            Require(services.Objects!.Scene.Equals("theater_danko.isc", StringComparison.OrdinalIgnoreCase), "The door must lead to the theatre.");
            return view.Active.GetChildren().OfType<QuestActors>().Single();
        }

        async Task Cross(string door)
        {
            Task? previous = view.PendingChange;
            Require(services.Use(door, view.GetViewport().GetCamera3D().GlobalPosition) && view.PendingChange != previous, $"{door} must open.");
            await view.PendingChange!;
        }

        async Task<double> Wait(Func<bool> until, double limit)
        {
            for (double seconds = 0; seconds < limit; seconds += view.GetProcessDeltaTime())
            {
                if (until()) return seconds;
                await view.ToSignal(view.GetTree(), SceneTree.SignalName.ProcessFrame);
            }
            throw new InvalidOperationException("The night at the theatre did not go on.");
        }
    }
}
#endif
