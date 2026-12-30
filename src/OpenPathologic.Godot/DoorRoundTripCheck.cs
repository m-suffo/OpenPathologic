#if IMPORTED_SCENE
using Godot;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Runtime;
using System.Diagnostics;

namespace OpenPathologic.Godot;

internal static class DoorRoundTripCheck
{
    // SceneChangeCheck has run the conversation, used the exit and finished the camera.
    internal static async Task Run(RoomView view, RoomScriptServices services)
    {
        ObjectRoom town = services.Town!.Room;
        QuestWorld quests = services.World!.Quests!;
        QuestActors shown = view.Active.GetChildren().OfType<QuestActors>().Single();
        int[] figures = [quests.Find("pers_morlok")!.Handle, quests.Find("pers_worker")!.Handle];
        GameClock clock = services.Host.Clock;
        TimeSpan elapsed = clock.Elapsed;
        object? intro = town.Variables["ood1EvaIntro1"];
        RoomPlayer player = view.TownPlayer!;
        Camera3D camera = view.GetViewport().GetCamera3D();
        foreach (string locked in new[] { "cot_anna@door1", "factory@door1" })
        {
            int before = services.SoundPlays.Count;
            var previous = view.PendingChange;
            if (!services.Use(locked, camera.GlobalPosition) || view.PendingChange != previous)
                throw new InvalidOperationException("A locked town door did not stay shut.");
            RoomDoorCheck.ExpectSound(services, before, town.Find(locked)!.Definition.SoundTable, "door_closed", false);
        }

        // Simulate the missing-scene case by overriding just this in-memory lock for one use.
        ObjectNatives missing = town.Find("burah_home@door1")!;
        int soundCount = services.SoundPlays.Count;
        var pending = view.PendingChange;
        missing.SetProperty("locked", 0);
        if (!services.Use(missing.Name, camera.GlobalPosition) || view.PendingChange != pending)
            throw new InvalidOperationException("The unmapped entrance left town.");
        RoomDoorCheck.ExpectSound(services, soundCount, missing.Definition.SoundTable, "door_closed", false);
        missing.SetProperty("locked", 1);

        // A house that cannot be built: back to the same street, which the route below then uses.
        (Node3D street, Vector3 spot) = (view.Active, player.Position);
        bool isRefused = false;
        try { await view.Enter(new PlayerPlacement("no_such_house.isc", System.Numerics.Vector3.Zero, System.Numerics.Vector3.UnitZ)); }
        catch (Exception error) when (error is PathologicDataException or IOException or KeyNotFoundException) { isRefused = true; }
        await view.ToSignal(view.GetTree(), SceneTree.SignalName.ProcessFrame);
        if (!isRefused || view.Active != street || street.ProcessMode != Node.ProcessModeEnum.Inherit || player.Position != spot || services.Objects != town ||
            view.GetTree().GetNodeCountInGroup(nameof(LoadingScreen)) != 0)
            throw new InvalidOperationException("A house that cannot be built did not leave the player in the street.");
        GD.Print("missing_house=back_in_street");

        using var process = Process.GetCurrentProcess();
        long first = 0;
        int round = 0;
        var route = new[]
        {
            ("cot_eva", "cot_eva_danko.isc", "icot_eva@door1"),
            ("cot_georg", "cot_georg_danko.isc", "icot_georg@door1"),
            ("cot_eva", "cot_eva_danko.isc", "icot_eva@door1"),
            ("cot_viktor", "cot_viktor_danko.isc", "icot_viktor@door1"),
            ("house2_shop_dt05", "house2_shop_dt05.isc", "ihouse2_shop@door1")
        };
        // Viktor's script repeats an idle clip his model lacks; its waits once overflowed the stack
        // after his first clip ended. His door is opened here so the check can stay inside.
        town.Find("cot_viktor@door1")!.SetProperty("locked", 0);
        town.Find("cot_viktor@door1")!.SetProperty("dlocked", 0);
        int passes = OS.GetEnvironment("OPENPATHOLOGIC_DOOR_STRESS") == "1" ? 5 : 1;
        foreach ((string house, string scene, string exit) in Enumerable.Repeat(route, passes).SelectMany(pass => pass))
        {
            string entrance = house + "@door1";
            ScenePoint outside = WorldStart.FindLocator(quests.OutdoorPoints, "pt_" + entrance)!;
            ScenePoint inside = services.World.GetLocator(scene, "pt_door1")!;
            await Cross(entrance, scene, outside, inside);
            if (house == "cot_viktor")
            {
                var idle = ("NPC_Viktor", CharacterAnimation.Group, "idle");
                int before = CharacterAnimation.Played.GetValueOrDefault(idle);
                for (int i = 0; i < 1800; i++) await view.ToSignal(view.GetTree(), SceneTree.SignalName.PhysicsFrame);
                int repeats = CharacterAnimation.Played.GetValueOrDefault(idle) - before;
                // Thirty seconds at 60 Hz, allowing one cycle either side of the 3 s clip boundary.
                if (repeats is < 9 or > 11) throw new InvalidOperationException($"Unexpected Viktor idle count: {repeats}.");
                GD.Print($"viktor_stay_frames=1800 idle_repeats={repeats}");
            }
            await Cross(exit, WorldStart.OutdoorScene, inside, outside);
            if (services.Objects != town || !shown.IsInsideTree() || shown.Playback != null ||
                figures.Any(handle => !shown.Nodes[handle].IsInsideTree()) || !Equals(town.Variables["ood1EvaIntro1"], intro))
                throw new InvalidOperationException("Lost town state.");
            Vector3 saved = player.Position;
            player.Position = RoomGeometry.PositionMeters(shown.Areas.Values.Single().Center);
            for (int i = 0; i < 3; i++) await view.ToSignal(view.GetTree(), SceneTree.SignalName.PhysicsFrame);
            player.Position = saved;
            if (shown.Playback != null || quests.Requests.Count(line => line.Contains("CameraPlay ", StringComparison.Ordinal)) != 1)
                throw new InvalidOperationException("Fire camera count differs from one.");
            process.Refresh();
            long bytes = process.WorkingSet64;
            if (++round == 1) first = bytes;
            GD.Print($"round={round} working_set_bytes={bytes} delta_bytes={bytes - first} peak_bytes={process.PeakWorkingSet64}");
            if (round == 3 && Math.Abs(bytes - first) > 50L * 1024 * 1024)
                throw new InvalidOperationException("Third working set differs from the first by over 50 MiB.");
        }
        await MoveHint();
        GD.Print("Door round trip check passed.");

        // ENG-170: how to move is told the first time the player is outside after a load, not at each exit. Hints need the settings.
        async Task MoveHint()
        {
            string path = ProjectSettings.GlobalizePath("user://checks/hints.cfg");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.Delete(path);
            GameSettings.Install(view.GetTree(), path);
            int first = await CountMoveHints();
            (string house, string scene, string exit) = route[0];
            ScenePoint outside = WorldStart.FindLocator(quests.OutdoorPoints, $"pt_{house}@door1")!;
            ScenePoint inside = services.World.GetLocator(scene, "pt_door1")!;
            await Cross($"{house}@door1", scene, outside, inside);
            int within = await CountMoveHints();
            await Cross(exit, WorldStart.OutdoorScene, inside, outside);
            int again = await CountMoveHints();
            GD.Print($"move_hints outside={first} inside={within} outside_again={again}");
            if ((first, within, again) != (1, 0, 0)) throw new InvalidOperationException("The keys to move must be told once after a load.");
        }

        // Forty seconds of hints, a tenth at a time. A check does not run the view's frame, which offers them.
        async Task<int> CountMoveHints()
        {
            await view.ToSignal(view.GetTree(), SceneTree.SignalName.ProcessFrame);
            int count = 0;
            bool wasShown = false;
            for (int i = 0; i < 400; i++)
            {
                view.OfferHints(0.1);
                view.Hints!.Tick(0.1);
                bool isShown = view.Hints.Text.Contains("Jump", StringComparison.Ordinal);
                if (isShown && !wasShown) count++;
                wasShown = isShown;
            }
            return count;
        }

        async Task Cross(string actor, string scene, ScenePoint departure, ScenePoint arrival)
        {
            int before = services.SoundPlays.Count;
            var previous = view.PendingChange;
            ObjectNatives door = services.Objects!.Find(actor)!;
            Transform3D marker = RoomGeometry.CameraTransform(departure)!.Value;
            player.Position = marker.Origin;
            player.Rotation = Vector3.Up * (marker.Basis.GetEuler().Y + Mathf.Pi);
            camera.Rotation = Vector3.Zero;
            await view.ToSignal(view.GetTree(), SceneTree.SignalName.PhysicsFrame);
            var timer = Stopwatch.StartNew();
            if (!services.TryUse(camera) || view.PendingChange == previous || view.PendingChange == null)
                throw new InvalidOperationException($"No change through {actor}.");
            RoomDoorCheck.ExpectSound(services, before, door.Definition.SoundTable, "door_open", false);
            // Only a house is built on the way in: Eva's and the street are there already.
            bool hasPicture = false;
            while (!view.PendingChange.IsCompleted)
            {
                await view.ToSignal(view.GetTree(), SceneTree.SignalName.ProcessFrame);
                hasPicture |= view.GetTree().GetNodeCountInGroup(nameof(LoadingScreen)) != 0;
            }
            await view.PendingChange;
            if (hasPicture != (scene != WorldStart.OutdoorScene && scene != services.Self))
                throw new InvalidOperationException($"Loading picture through {actor}: {hasPicture}.");
            Transform3D target = RoomGeometry.CameraTransform(arrival)!.Value;
            float offset = player.GlobalPosition.DistanceTo(target.Origin);
            float dot = camera.GlobalBasis.Z.Dot(target.Basis.Z);
            GD.Print($"cross={actor} scene={services.Objects.Scene} offset_m={offset} facing_dot={dot} picture={hasPicture} elapsed_ms={timer.ElapsedMilliseconds}");
            if (services.Objects.Scene != scene || services.LastTeleport?.Scene != scene || offset > 0.1f || dot < 0.999f ||
                services.Host.Clock != clock || clock.Elapsed != elapsed)
                throw new InvalidOperationException($"Incorrect arrival through {actor}.");
            services.Advance(TimeSpan.FromMinutes(1));
            elapsed += TimeSpan.FromMinutes(1);
            if (clock.Elapsed != elapsed) throw new InvalidOperationException("Clock stopped.");
        }
    }
}
#endif
