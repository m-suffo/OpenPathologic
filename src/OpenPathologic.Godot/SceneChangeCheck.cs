#if IMPORTED_SCENE
using Godot;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Runtime;

namespace OpenPathologic.Godot;

// ENG-33 D1-G: from the room at day 1 06:00 through Eva's conversation to the town, in one process.
internal static class SceneChangeCheck
{
    internal static async Task Run(RoomView view, RoomScriptServices services, Camera3D camera, RoomDialogue panel)
    {
        const string exit = "icot_eva@door1";
        ObjectRoom room = services.Objects!;
        GameClock clock = services.Host.Clock;
        if (clock.Day != 1 || clock.TimeOfDay != new TimeOnly(6, 0)) throw new InvalidOperationException("Expected day 1 06:00.");
        Vector3 eye = camera.GlobalPosition;

        // Locked: the door answers and nothing else happens.
        if (!services.Use(exit, eye) || view.PendingChange != null || services.LastTeleport != null ||
            room.Requests.Any(line => line.Contains("GetLocator pt_cot_eva", StringComparison.Ordinal)))
            throw new InvalidOperationException("The locked exit door changed the scene.");
        GD.Print("exit_locked_use=no_change");

        await RoomDoorCheck.Converse(view, services, camera, panel);
        // Eva ends by opening the map, as in the game: the player closes it before going out.
        PlayerSession session = view.GetChildren().OfType<PlayerSession>().Single();
        for (int i = 0; i < 10 && session.Journal is not { Visible: true }; i++) await view.ToSignal(view.GetTree(), SceneTree.SignalName.ProcessFrame);
        if (session.Journal is not { Visible: true }) throw new InvalidOperationException("Eva did not open the map.");
        session.ToggleJournal(Key.Escape);
        if (session.HasOpenWindow || view.GetChildren().OfType<RoomPlayer>().Any(each => each.ProcessMode == Node.ProcessModeEnum.Disabled))
            throw new InvalidOperationException("Closing the map did not release the player.");
        GD.Print("map_after_eva=opened_and_closed");
        object? introduction = room.Variables.GetValueOrDefault("ood1EvaIntro1");
        TimeSpan before = clock.Elapsed;
        ScriptHost host = services.Host;
        if (room.Variables.Count == 0 || introduction == null) throw new InvalidOperationException("Expected Runtime variables from the conversation.");

        await CheckLostTown(view, services);
        int played = services.SoundPlays.Count;
        if (!services.Use(exit, eye) || view.PendingChange == null)
            throw new InvalidOperationException("The released exit door did not start a scene change.");
        SoundPlay opening = RoomDoorCheck.ExpectSound(services, played, "indoor_door_id.xml", "door_open", positional: false);
        // The sound hangs from the kept layer, not from a node the change frees, and it is still playing when the room goes.
        var opener = (AudioStreamPlayer)opening.Player;
        if (opener.GetParent() != services.LogLayer || !opener.Playing)
            throw new InvalidOperationException("The door sound is tied to the room or did not start.");
        bool finished = false;
        opener.Finished += () => finished = true;
        RoomPlayer player = await view.PendingChange;
        if (!ReferenceEquals(view.TownPlayer, player) || services.LastTeleport is not { } placement)
            throw new InvalidOperationException("The scene change did not finish with a player.");

        GD.Print($"exit_sound_alive valid={GodotObject.IsInstanceValid(opener)} finished={finished}");

        // The town is loaded and the room is gone.
        int meshes = view.Active.GetChildren().OfType<MeshInstance3D>().Count() + view.Active.GetChildren().OfType<MultiMeshInstance3D>().Count();
        int stale = view.Active.GetChildren().Count(child => child is RoomDoor || child is RoomDialogue || child is RoomPlayer && child != player);
        if (meshes < 1000 || stale != 0 || view.Collisions.CreatedCount == 0)
            throw new InvalidOperationException($"Expected the town only: meshes={meshes} stale={stale}.");

        // The player stands at the script's point, facing its direction.
        Transform3D target = RoomGeometry.CameraTransform(new ScenePoint(string.Empty, placement.Position, placement.Direction))!.Value;
        Vector3 offset = player.GlobalPosition - target.Origin;
        float horizontal = new Vector2(offset.X, offset.Z).Length();
        Vector3 facing = -player.GetViewport().GetCamera3D().GlobalBasis.Z;
        Vector3 wanted = -target.Basis.Z;
        float alignment = new Vector2(facing.X, facing.Z).Normalized().Dot(new Vector2(wanted.X, wanted.Z).Normalized());
        GD.Print($"exit_arrival horizontal_m={horizontal} vertical_m={player.GlobalPosition.Y - target.Origin.Y} facing_dot={alignment}");
        if (offset.Length() > 0.1f || alignment < 0.999f) throw new InvalidOperationException("The player is not at the script's destination.");
        // Checks do not run the player's own physics; settle it the way the walk checks drive it.
        for (int i = 0; i < 30; i++)
        {
            await view.ToSignal(view.GetTree(), SceneTree.SignalName.PhysicsFrame);
            player.Walk(Vector2.Zero, (float)player.GetPhysicsProcessDeltaTime());
        }
        if (!player.IsOnFloor()) throw new InvalidOperationException("The player is not on the town floor.");

        await CheckQuestActors(view, services, player);

        // The Runtime is the same: the clock keeps its time and keeps running, and the variables survive.
        if (!ReferenceEquals(services.Host, host) || clock.Elapsed != before ||
            !Equals(room.Variables.GetValueOrDefault("ood1EvaIntro1"), introduction))
            throw new InvalidOperationException("The scene change reset the Runtime.");
        services.Advance(TimeSpan.FromHours(1));
        if (clock.Elapsed - before != TimeSpan.FromHours(1) || clock.TimeOfDay != new TimeOnly(7, 0))
            throw new InvalidOperationException("The clock did not keep running in the town.");
        GD.Print($"exit_clock day={clock.Day} time={clock.TimeOfDay:HH:mm} variables={room.Variables.Count}");
        await CheckTriggers(view, services, player);
        GD.Print("Scene change check passed.");
    }

    // ENG-172: a town that cannot be loaded leaves the player in the house, and the next way out builds it again.
    private static async Task CheckLostTown(RoomView view, RoomScriptServices services)
    {
        (Node3D house, ObjectRoom? room) = (view.Active, services.Objects);
        RoomPlayer inside = view.GetChildren().OfType<RoomPlayer>().Single();
        Vector3 spot = inside.GlobalPosition;
        ScenePoint outside = WorldStart.FindLocator(services.Home!.Room.OutdoorPoints!, TownBuilder.DoorPoint)!;
        view.Change!.TownLoadPhase = (_, _) => throw new IOException("A lost file.");
        bool isRefused = false;
        try { await view.Enter(new PlayerPlacement(WorldStart.OutdoorScene, outside.Position, outside.Direction)); }
        catch (IOException) { isRefused = true; }
        view.Change.TownLoadPhase = null;
        await view.ToSignal(view.GetTree(), SceneTree.SignalName.ProcessFrame);
        if (!isRefused || view.Active != house || !house.IsInsideTree() || house.ProcessMode != Node.ProcessModeEnum.Inherit || services.Objects != room ||
            view.Change.IsChanging || view.TownPlayer != null || inside.GlobalPosition != spot || view.Collisions.SurfaceCount != 0 ||
            view.GetTree().GetNodeCountInGroup(nameof(LoadingScreen)) != 0)
            throw new InvalidOperationException("A town that cannot be loaded did not leave the player in the house.");
        GD.Print("lost_town=back_in_house");
        // ENG-176: without its picture the loading screen is black, and the door still opens.
        LoadingScreen? dark = await LoadingScreen.Show(view, Path.Combine(Path.GetTempPath(), "no-such-folder"));
        if (dark == null) throw new InvalidOperationException("A lost picture took the loading screen away.");
        dark.Free();
    }

    private static async Task CheckTriggers(RoomView view, RoomScriptServices services, RoomPlayer player)
    {
        var towers = services.Town!.Triggers;
        if (towers.Count != 3) throw new InvalidOperationException("Missing tower volumes.");
        foreach (SceneTrigger tower in towers)
        {
            Vector3 center = RoomGeometry.PositionMeters(tower.Area.Center);
            view.Collisions.Update(view.Active, center);
            await Tick();
            // Sample the solid geometry separately from forcing entry. A roof hit alone proves no walking route.
            int floors = 0;
            float highest = float.NegativeInfinity;
            using var ray = PhysicsRayQueryParameters3D.Create(center, center, RoomGeometry.SolidLayers);
            for (int x = -24; x <= 24; x++)
                for (int z = -24; z <= 24; z++)
                {
                    Vector3 sample = center + new Vector3(x, 0, z) * 0.5f;
                    if (!tower.Area.Contains(new System.Numerics.Vector3(sample.X, sample.Y, -sample.Z) * 100)) continue;
                    ray.From = sample + Vector3.Up * (tower.Area.Radius / 100);
                    ray.To = sample + Vector3.Down * 50;
                    using var hit = player.GetWorld3D().DirectSpaceState.IntersectRay(ray);
                    if (hit.Count == 0 || hit["normal"].AsVector3().Y < 0.7f) continue;
                    Vector3 floor = hit["position"].AsVector3();
                    highest = Math.Max(highest, floor.Y);
                    if (tower.Area.Contains(new System.Numerics.Vector3(floor.X, floor.Y + RoomTriggerAreas.BodyCentreMeters, -floor.Z) * 100))
                        floors++;
                }
            GD.Print($"tower={tower.Definition.Name} floor_hits_inside={floors} highest_m={highest}");
            int played = services.SoundPlays.Count;
            player.GlobalPosition = center - Vector3.Up * RoomTriggerAreas.BodyCentreMeters;
            await Tick();
            await Tick();
            if (services.SoundPlays.Count != played + 1 || services.SoundPlays[^1] is not
                { Table: "tower_trigger.xml", Key: "sound1" or "sound2", Seconds: > 0 })
                throw new InvalidOperationException("Expected one laughter request on entry.");
        }

        // Maria's pair is the one of Eva's gate: that one is gone after the next house, and hers after she is told to remove it. Neither
        // house has people of the quests.
        QuestWorld quests = services.World!.Quests!;
        QuestActor[] Masks(string script) => [.. quests.Actors.Where(a => !a.IsRemoved && a.ScriptName?.StartsWith(script, StringComparison.Ordinal) == true &&
            a.Name is "pers_birdmask" or "pers_whitemask")];
        quests.Send("quest_d1_01", "place_masks");
        await Tick();
        if (Masks("tutorial_mask").Length != 2 || Masks("quest_d1_01").Length != 2) throw new InvalidOperationException("Expected both pairs of masks.");
        int houses = 0;
        foreach ((string scene, string suffix) in new[] { ("boiny", "door1"), ("boiny", "door2"), ("mnogogrannik_han", "door1") })
        {
            string point = $"pt_{scene}@{suffix}";
            ScenePoint target = services.World!.Quests!.OutdoorPoints.Single(p => p.Name == point);
            await view.Enter(new PlayerPlacement($"{scene}_danko.isc", System.Numerics.Vector3.Zero, System.Numerics.Vector3.UnitZ));
            if (Masks("tutorial_mask").Length != 0 || Masks("quest_d1_01").Length != (houses++ == 0 ? 2 : 0))
                throw new InvalidOperationException("The masks did not leave when the player went into a house.");
            var exit = view.Active.GetChildren().OfType<PlayerTriggers>().Single().Triggers.Single(t => t.Definition.Name == $"i{scene}@{suffix}");
            player.GlobalPosition = RoomGeometry.PositionMeters(exit.Area.Center) - Vector3.Up * RoomTriggerAreas.BodyCentreMeters;
            await Tick();
            await Tick();
            await view.PendingChange!;
            if (view.TownPlayer != player || player.GlobalPosition.DistanceTo(RoomGeometry.PositionMeters(target.Position)) > 0.01f)
                throw new InvalidOperationException($"Indoor trigger missed {point}.");
            if (houses == 1) quests.Send("quest_d1_01", "remove_masks");
            GD.Print($"trigger_exit={exit.Definition.Name} arrived={point}");
        }

        async Task Tick() => await view.ToSignal(view.GetTree(), SceneTree.SignalName.PhysicsFrame);
    }

    // ENG-33 D1-H1: the actors quest_d1_01 and its trigger placed at world start are in the town at their points; entering the
    // trigger area runs the script, whose cutscene_end places the two figures at the fire.
    private static async Task CheckQuestActors(RoomView view, RoomScriptServices services, RoomPlayer player)
    {
        QuestWorld quests = services.World?.Quests ?? throw new InvalidOperationException("The world started no quests.");
        QuestActors shown = view.Active.GetChildren().OfType<QuestActors>().SingleOrDefault()
            ?? throw new InvalidOperationException("The town shows no quest actors.");
        foreach (string name in new[] { "quest_d1_01", "d1q01_trigger", "cs_d1q01_morlok", "cs_d1q01_worker", "d1q01_light", "scripted" })
            if (quests.Find(name) == null) throw new InvalidOperationException($"The quest start did not add {name}.");
        QuestActor trigger = quests.Find("d1q01_trigger")!;
        QuestActor light = quests.Find("d1q01_light")!;
        QuestActor fire = quests.Find("scripted")!;
        ScenePoint firePoint = quests.OutdoorPoints.Single(point => point.Name == "pt_d1q01_fire");
        if (fire.Position != firePoint.Position || fire.Point != "pt_d1q01_fire")
            throw new InvalidOperationException("The fire is not at pt_d1q01_fire.");
        if (!shown.Areas.TryGetValue(trigger.Handle, out TriggerArea? area) || shown.Entered.Count != 0)
            throw new InvalidOperationException("The trigger area is missing or was entered at arrival.");
        if (!shown.Nodes.TryGetValue(light.Handle, out Node3D? lamp) || lamp.GetChildCount() == 0 ||
            lamp.GetChildren().OfType<OmniLight3D>().Any(omni => omni.Position.DistanceTo(RoomGeometry.PositionMeters(firePoint.Position)) > 1f))
            throw new InvalidOperationException("The fire light is missing or not at the fire.");
        // The cutscene models stand at the points the first animation sample names; the real actors replace them later.
        foreach ((string name, string point) in new[] { ("cs_d1q01_morlok", "pt_d1q01_morlok"), ("cs_d1q01_worker", "pt_d1q01_worker") })
        {
            QuestActor model = quests.Find(name)!;
            ScenePoint expected = quests.OutdoorPoints.Single(candidate => candidate.Name == point);
            if (!shown.Nodes.TryGetValue(model.Handle, out Node3D? body) ||
                body.Position.DistanceTo(RoomGeometry.PositionMeters(expected.Position)) > 0.01f)
                throw new InvalidOperationException($"{name} is not drawn at {point}.");
        }
        if (shown.Nodes.ContainsKey(trigger.Handle) || quests.Find("pers_morlok") != null ||
            // The gate pair (tutorial_mask1/2) shares the names and stands from the start; Maria's pair comes later.
            quests.Actors.Any(actor => actor.Name == "pers_whitemask" && actor.ScriptName != "tutorial_mask2.bin"))
            throw new InvalidOperationException("Actors that only later commands place are already there.");
        GD.Print($"quest_start actors={quests.Actors.Count} drawn={shown.Nodes.Count} areas={shown.Areas.Count} not_drawn={shown.Notes.Count}");

        // Walk into the area: the player's feet are inside every plane, so the log line must come.
        Vector3 feet = RoomGeometry.PositionMeters(area.Center);
        feet.Y = (area.Planes[^1].W is var floor && floor < 0 ? -floor : area.Center.Y) / RoomGeometry.UnitsPerMeter + 0.1f;
        Vector3 before = player.GlobalPosition;
        Camera3D previous = view.GetViewport().GetCamera3D();
        player.SetPhysicsProcess(true);
        player.SetProcessUnhandledInput(true);
        player.GlobalPosition = feet;
        await view.ToSignal(view.GetTree(), SceneTree.SignalName.PhysicsFrame);
        await view.ToSignal(view.GetTree(), SceneTree.SignalName.PhysicsFrame);
        if (!shown.Entered.Contains(trigger.Handle)) throw new InvalidOperationException("Entering the trigger area was not noticed.");
        Cutscene playback = shown.Playback ?? throw new InvalidOperationException("No camera on area entry.");
        var keys = playback.Motion.Keys;
        if (keys.Count != 601 || Math.Abs(keys[^1].TimeSeconds - 20) > 0.001 ||
            !quests.IsWaitingForCamera || quests.CameraKey != "space" || quests.PlayerNoAccess != 1 ||
            quests.Sepia != (0.5f, 0.886f) || player.IsPhysicsProcessing() || player.IsProcessingUnhandledInput() ||
            quests.Find("pers_morlok") != null || quests.Find("pers_worker") != null)
            throw new InvalidOperationException("Expected a suspended camera wait and disabled controls.");
        CheckCamera(0);
        QuestActor[] models = [quests.Find("cs_d1q01_morlok")!, quests.Find("cs_d1q01_worker")!];
        Vector3[] starts = [.. models.Select(model => shown.Nodes[model.Handle].Position)];
        for (int tick = 0; tick < 30; tick++) await NextTick();
        if (playback.Camera.GlobalPosition.DistanceTo(RoomGeometry.PositionMeters(keys[0].Position)) < 0.01f)
            throw new InvalidOperationException("The camera did not move.");

        bool skip = OS.GetEnvironment("OPENPATHOLOGIC_FULL_CUTSCENE") != "1";
        if (skip)
        {
            using var space = new InputEventKey { PhysicalKeycode = Key.Space, Keycode = Key.Space, Pressed = true };
            view.GetViewport().PushInput(space);
        }
        int limit = skip ? 2 : 21 * Engine.PhysicsTicksPerSecond;
        for (int tick = 0; tick < limit && playback.Seconds < keys[^1].TimeSeconds; tick++) await NextTick();
        CheckCamera(keys.Count - 1);
        for (int i = 0; i < models.Length; i++)
            if (!models[i].IsAnimationRequested || shown.Nodes[models[i].Handle].Position.Y - starts[i].Y < 0.45f)
                throw new InvalidOperationException("The model did not follow its leading track.");
        await NextTick();
        if (shown.Playback != null || quests.IsWaitingForCamera || quests.CameraKey != null || quests.Sepia != default ||
            quests.PlayerNoAccess > 0 || quests.CameraMotion != null || previous != view.GetViewport().GetCamera3D() ||
            !player.IsPhysicsProcessing() || !player.IsProcessingUnhandledInput() || quests.UnknownNatives.Count != 0 ||
            models.Any(model => !model.IsRemoved || shown.Nodes.ContainsKey(model.Handle)) ||
            quests.Requests.Contains("Camera skipped") != skip)
            throw new InvalidOperationException("Camera, models or controls did not finish correctly: " +
                $"playback={shown.Playback != null} waiting={quests.IsWaitingForCamera} key={quests.CameraKey} sepia={quests.Sepia} access={quests.PlayerNoAccess} " +
                $"motion={quests.CameraMotion != null} camera={previous == view.GetViewport().GetCamera3D()} physics={player.IsPhysicsProcessing()} " +
                $"input={player.IsProcessingUnhandledInput()} unknown={string.Join(',', quests.UnknownNatives.Keys)} " +
                $"models={string.Join(',', models.Select(model => $"{model.IsRemoved}/{shown.Nodes.ContainsKey(model.Handle)}"))}.");
        GD.Print($"cutscene_end skip={skip} restored=True removed={models.Length}");
        player.SetPhysicsProcess(false);
        player.SetProcessUnhandledInput(false);
        player.GlobalPosition = before;

        async Task NextTick() => await view.ToSignal(view.GetTree(), SceneTree.SignalName.PhysicsFrame);

        void CheckCamera(int index)
        {
            Camera3D current = view.GetViewport().GetCamera3D();
            float error = current.GlobalPosition.DistanceTo(RoomGeometry.PositionMeters(keys[index].Position));
            Vector3 toward = current.GlobalPosition.DirectionTo(RoomGeometry.PositionMeters(firePoint.Position));
            float alignment = toward.Dot(-current.GlobalBasis.Z);
            GD.Print($"cutscene_key={index} error_m={error} fire_dot={alignment}");
            if (current != playback.Camera || error > 0.1f || alignment < 0.95f)
                throw new InvalidOperationException("The active camera missed a key or faces away from the fire.");
        }

        foreach ((string name, string point) in new[] { ("pers_morlok", "pt_d1q01_morlok"), ("pers_worker", "pt_d1q01_worker") })
        {
            QuestActor actor = quests.Find(name) ?? throw new InvalidOperationException($"cutscene_end did not add {name}.");
            ScenePoint expected = quests.OutdoorPoints.Single(candidate => candidate.Name == point);
            if (actor.Position != expected.Position || !shown.Nodes.TryGetValue(actor.Handle, out Node3D? figure) ||
                figure.Position.DistanceTo(RoomGeometry.PositionMeters(expected.Position)) > 0.01f)
                throw new InvalidOperationException($"{name} is not drawn at {point}.");
            GD.Print($"quest_figure {name} point={point} position_m={figure.Position}");
        }
        if (quests.Actors.Any(actor => actor.Name == "NPC_Rubin" ||
                actor.Name == "pers_birdmask" && actor.ScriptName != "tutorial_mask1.bin"))
            throw new InvalidOperationException("cutscene_end placed more than the two figures.");
    }
}
#endif
