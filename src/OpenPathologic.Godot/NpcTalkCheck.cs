#if IMPORTED_SCENE
using Godot;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Formats.Vfs;
using OpenPathologic.Runtime;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OpenPathologic.Godot;

// ENG-33 D1-N: each day-1 NPC, in a new world at day 1 06:00 and one house after the other: arrive by teleport, find the NPC at its
// point, use it through the ray the use key casts, answer reply 0 with the key until the conversation ends, and compare the room's
// requests with the headless run of the same conversation (day1-npcs output, optional).
internal static partial class NpcTalkCheck
{
    private static readonly string[] Expected = ["Maria", "Georg", "Viktor", "BigVlad", "MladVlad", "Anna", "Julia", "Lara", "Ospina", "Katerina", "Kapella", "Petr", "Mat", "Block", "Mishka", "Grif", "Notkin"];

    // Day-1 NPCs whose model has no idle clip: the single clip their script plays instead.
    private static readonly Dictionary<string, string> FirstClip = new() { ["Viktor"] = "stand" };

    // The reload starts a new world for each NPC, so the position in the list lives across reloads.
    private static int _index;
    // The whole check takes seven minutes: "--part n" runs one of these parts, so that they can run at the same time. The last has the street.
    private const int PartCount = 3;
    private static List<(string Npc, string Scene, string Point)>? _houses;

    /// <summary>Runs the next NPC. Returns true while more remain: the caller reloads the scene and calls again.</summary>
    internal static async Task<bool> Run(RoomView view, RoomScriptServices services, Camera3D camera, RoomDialogue panel,
        string directory, string? expectedFile, int? part)
    {
        if (_houses == null)
        {
            _houses = FindHouses(directory);
            _index = part - 1 ?? 0;
        }
        (string npc, string scene, string pointName) = _houses[_index];
        GameClock clock = services.Host.Clock;
        if (clock.Day != 1 || clock.TimeOfDay != new TimeOnly(6, 0)) throw new InvalidOperationException("Expected day 1 06:00.");
        string entrance = scene.Replace("_danko.isc", "@door1", StringComparison.Ordinal);
        string start = npc == "Mat" ? "termitnik_danko.isc" : scene;
        RoomPlayer player;
        if (npc == "Mishka")
        {
            player = await view.EnterTown();
            await UseDoor(entrance, scene);
        }
        else
        {
            ScenePoint arrival = Arrival(services.World!, directory, start, npc)
                ?? throw new InvalidOperationException($"No arrival point in {start}.");
            player = await view.Enter(new PlayerPlacement(start, arrival.Position, arrival.Direction));
        }
        ObjectRoom source = npc == "Mat" ? services.Objects! : services.Town!.Room;
        int locked = source.Find(entrance)?.GetProperty("locked") ?? -1;
        if (npc == "Mat") await UseDoor(entrance, scene);
        ObjectRoom room = services.Objects!;
        if (room.Scene != scene) throw new InvalidOperationException($"Did not arrive in {scene}.");

        // The NPC stands at its point: the model and the query capsule, and its script is bound.
        string actor = room.Objects.Select(item => item.Name).FirstOrDefault(name => name.Equals("NPC_" + npc, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"{scene} has no bound NPC_{npc}.");
        ScenePoint point = WorldStart.FindLocator(room.Points, pointName)!;
        Vector3 standing = RoomGeometry.PositionMeters(point.Position);
        // Characters settle onto the floor under their locator (RoomCharacter.Ground): compare in the floor plane.
        bool model = view.Active.GetChildren().OfType<MeshInstance3D>().Any(node => (node.Position - standing) with { Y = 0 } is var offset && offset.Length() < 0.01f);
        Area3D capsule = view.Active.GetChildren().OfType<Area3D>().Single(node =>
            node.HasMeta(RoomBuilder.ActorMeta) && node.GetMeta(RoomBuilder.ActorMeta).AsString() == actor);
        if (!model || capsule.Position.DistanceTo(standing + Vector3.Up * 0.85f) > 0.01f)
            throw new InvalidOperationException($"{actor} is not drawn at {pointName}.");
        int mark = RequestMark(room);
        // The model was drawn with its clips and the script drives them (ENG-33 D1-P): the idle request of Entry already played.
        Node3D? figure = view.Active.GetChildren().OfType<Node3D>().FirstOrDefault(node => node is not Area3D &&
            node.HasMeta(RoomBuilder.ActorMeta) && node.GetMeta(RoomBuilder.ActorMeta).AsString() == actor);
        bool animated = figure != null && CharacterAnimation.Player(figure) != null;
        if (!animated) throw new InvalidOperationException($"{actor} has no animated model.");
        // Viktor's model only has the clip "stand": RoomCharacter plays it from the start. His Entry asks for "idle" (no such clip,
        // not played) and his trigger asks for "stand", so his clip is checked after the trigger area below.
        FirstClip.TryGetValue(npc, out string? onlyClip);
        if (onlyClip == null && ClipCount(actor, "idle") < 1) throw new InvalidOperationException($"{actor}'s script did not play idle.");
        if (onlyClip != null && CharacterAnimation.Player(figure!)!.CurrentAnimation != onlyClip)
            throw new InvalidOperationException($"{actor}'s model is not playing {onlyClip}.");

        // Trigger areas: stepping into each one is noticed and sent to its target.
        RoomTriggerAreas? areas = view.Active.GetChildren().OfType<RoomTriggerAreas>().SingleOrDefault();
        Vector3 arrivedAt = player.GlobalPosition;
        int reentryStart = -1, reentryEnd = -1;
        if (areas != null)
        {
            player.GlobalPosition = arrivedAt + Vector3.Up * 100;
            areas.Update();
            foreach ((string name, string target, TriggerArea area) in areas.Areas)
            {
                int before = room.Requests.Count;
                // Standing on the arrival floor under the area's centre, as a walking player would (Viktor's area starts
                // above his floor; teleporting to the centre hid that feet never entered it).
                Vector3 inside = RoomGeometry.PositionMeters(area.Center) with { Y = arrivedAt.Y };
                player.GlobalPosition = inside;
                areas.Update();
                if (!areas.Inside.Contains(name) || !room.Requests.Skip(before).Contains($"Trigger actor={target} text={name}"))
                    throw new InvalidOperationException($"Entering {name} did not reach {target}.");
                GD.Print($"npc_area npc={npc} area={name} target={target}");
                // Leave and enter again: the sender has no guard, so the message is sent again; the receiver must take it without
                // repeating its effects (Viktor's gate), so only the Enter, FindActor and Trigger lines are new.
                player.GlobalPosition = arrivedAt + Vector3.Up * 100;
                areas.Update();
                reentryStart = room.Requests.Count;
                player.GlobalPosition = inside;
                areas.Update();
                reentryEnd = room.Requests.Count;
                string[] again = [.. room.Requests.Skip(reentryStart)];
                if (again.Length == 0 || again.Any(line => !line.StartsWith("Enter area=", StringComparison.Ordinal) &&
                        !line.StartsWith("FindActor ", StringComparison.Ordinal) && !line.StartsWith("Trigger actor=", StringComparison.Ordinal)))
                    throw new InvalidOperationException($"Entering {name} twice repeated more than the message: {string.Join(" | ", again)}.");
                GD.Print($"npc_area_reentry npc={npc} area={name} requests={again.Length}");
            }
            player.GlobalPosition = arrivedAt;
            areas.Update();
        }
        if (onlyClip != null && ClipCount(actor, onlyClip) < 1) throw new InvalidOperationException($"{actor}'s script did not play {onlyClip}.");

        // Use through the ray, from around the NPC, until the use key's own query finds it.
        Vector3 chest = standing + Vector3.Up * 1.35f;
        Vector3 facing = RoomGeometry.PositionMeters(point.Direction).Normalized();
        Transform3D saved = camera.GlobalTransform;
        bool used = false;
        for (int step = 0; step < 8 && !used; step++)
        {
            Vector3 side = facing.Rotated(Vector3.Up, step * Mathf.Pi / 4);
            camera.GlobalPosition = chest + side * 1.1f;
            camera.LookAt(chest);
            used = services.TryUse(camera);
        }
        camera.GlobalTransform = saved;
        if (used) await CheckView(view, panel, player, figure!, npc, standing, facing);
        Dialogue dialogue = room.Dialogue;
        // The check moves the player and keeps its view. Maria's talk is seen as in the game.
        bool isWatched = npc == "Maria";
        if (isWatched) player.SetPhysicsProcess(true);
        panel.Refresh();
        if (isWatched) await WaitForWindow(view, panel, npc);
        int openings = dialogue.Openings;
        await view.ToSignal(view.GetTree(), SceneTree.SignalName.ProcessFrame);
        if (!used || !panel.Visible || !panel.HasVisibleText || !panel.StripActive || !dialogue.IsOpen)
            throw new InvalidOperationException($"{actor} did not open its dialogue.");
        string speaker = dialogue.NpcName;
        string firstLine = dialogue.Message;
        int firstId = dialogue.MessageId;
        bool portrait = panel.HasPortrait;
        bool isCut = false;
        int turns = 0;
        while (panel.Visible && turns < 100)
        {
            panel.SelectReply(Key.Key1);
            turns++;
            if (!isWatched || dialogue.Openings == openings) continue;
            // ENG-111: the day's conversation starts with the view of the player and without the window.
            openings = dialogue.Openings;
            if (!panel.View.GlobalPosition.IsEqualApprox(player.Eyes.GlobalPosition))
                throw new InvalidOperationException($"{actor}: the view stayed on the face between two conversations.");
            await WaitForWindow(view, panel, npc);
            isCut = true;
        }
        if (isWatched)
        {
            player.SetPhysicsProcess(false);
            TalkCamera.Finish(view.GetTree());
            if (!isCut) throw new InvalidOperationException($"{actor} had no first meeting.");
        }
        if (!dialogue.HasEnded || panel.Visible || panel.StripActive || turns >= 100)
            throw new InvalidOperationException($"{actor} did not end its conversation.");

        List<string> requests = [.. room.Requests.Skip(mark)];
        // The second entry into an area is not part of the headless run's single entry.
        if (reentryStart >= 0) requests.RemoveRange(reentryStart - mark, reentryEnd - reentryStart);
        string clips = string.Join(",", CharacterAnimation.Played.Where(pair => pair.Key.Actor == actor)
            .OrderBy(pair => pair.Key.Clip, StringComparer.Ordinal).Select(pair => $"{pair.Key.Group}/{pair.Key.Clip}x{pair.Value}"));
        GD.Print($"npc_clips npc={npc} actor={actor} animated={animated} clips={clips}");
        GD.Print($"npc_talk npc={npc} scene={scene} locked_entrance={locked} speaker={JsonSerializer.Serialize(speaker)} first_id={firstId} " +
            $"portrait={portrait} turns={turns} requests={requests.Count}");
        GD.Print($"npc_first_line npc={npc} text={JsonSerializer.Serialize(firstLine)}");
        string verdict = expectedFile == null ? "not_compared" : Compare(expectedFile, npc, requests, turns);
        GD.Print($"npc_compare npc={npc} {verdict}");
        if (verdict.StartsWith("differs", StringComparison.Ordinal)) throw new InvalidOperationException($"{npc}: {verdict}");
        if (npc == "Mishka" && !services.Use("ivagon_mishka_matras", camera.GlobalPosition))
            throw new InvalidOperationException("Missing bed use handler in the wagon.");

        if (npc == "Grif") await TradeWithGrif(view, services, panel, camera, chest, firstId);

        // The first house also tests the player's session across the scene change: lantern lit here, still lit in the town.
        PlayerSession? session = _index == 0 ? view.GetChildren().OfType<PlayerSession>().SingleOrDefault() : null;
        if (_index == 0 && session == null) throw new InvalidOperationException("No player session in the room.");
        if (session != null && !session.ToggleLantern()) throw new InvalidOperationException("The lantern did not light in the house.");

        // The inner room returns through the other interior before the usual exit to town.
        if (npc == "Mat")
        {
            await UseDoor("termitnik@door2", start);
            room = services.Objects!;
        }
        ObjectNatives exit = room.Objects.First(item => item.Definition.Script == "indoor_door.bin");
        await UseDoor(exit.Name, WorldStart.OutdoorScene);
        if (services.Objects != services.Town!.Room)
            throw new InvalidOperationException($"{exit.Name} did not return to the town.");
        GD.Print($"npc_exit npc={npc} door={exit.Name}");
        if (session != null) PlayerCheck.CheckTown(view, session, services.Host.Clock);

        _index += part == null ? 1 : PartCount;
        if (_index < _houses.Count) return true;
        if (part is not (null or PartCount))
        {
            GD.Print($"NPC talk check passed. part={part}");
            return false;
        }
        await StreetTalk(view, services, panel, directory);
        await StreetLook(view, services);
        await StreetTrade(view, services, panel, "pers_alkash");
        await StreetTrade(view, services, panel, "pers_unosha");
        GD.Print($"NPC talk check passed. npcs={_houses.Count}");
        return false;

        async Task UseDoor(string name, string destination)
        {
            Task<RoomPlayer>? previous = view.PendingChange;
            if (!services.Use(name, camera.GlobalPosition) || view.PendingChange == null || view.PendingChange == previous)
                throw new InvalidOperationException($"{name} did not start a scene change.");
            await view.PendingChange;
            if (services.LastTeleport?.Scene != destination || services.Objects?.Scene != destination)
                throw new InvalidOperationException($"{name} did not reach {destination}.");
        }
    }

    // The window waits for the view to reach the face.
    private static async Task WaitForWindow(RoomView view, RoomDialogue panel, string npc)
    {
        int frames = 0;
        for (; frames < 600 && !panel.View.IsThere; frames++)
        {
            if (panel.StripActive) throw new InvalidOperationException($"The window of {npc} came before the view.");
            await view.ToSignal(view.GetTree(), SceneTree.SignalName.ProcessFrame);
        }
        await view.ToSignal(view.GetTree(), SceneTree.SignalName.ProcessFrame);
        GD.Print($"npc_window npc={npc} frames={frames} shown={panel.StripActive}");
        if (frames == 0 || !panel.StripActive) throw new InvalidOperationException($"The window of {npc} did not wait for the view, or never came.");
    }

    // ENG-110: whoever turns to the player keeps the face in the view, also with the head away from the axis of the turn. From three sides.
    private static async Task CheckView(RoomView view, RoomDialogue panel, RoomPlayer player, Node3D figure, string npc, Vector3 standing, Vector3 facing)
    {
        if (figure.FindChildren(HeadLook.NodeName, owned: false).OfType<HeadLook>().SingleOrDefault() is not { } head)
        {
            GD.Print($"npc_view npc={npc} head=none");
            return;
        }
        Transform3D before = player.GlobalTransform;
        foreach (float side in new[] { 0f, 1.2f, -2.4f })
        {
            player.GlobalPosition = standing + facing.Rotated(Vector3.Up, side) * 1.3f;
            panel.View.Begin(player, head, null);
            for (int i = 0; i < 90; i++) await view.ToSignal(view.GetTree(), SceneTree.SignalName.ProcessFrame);
            Skeleton3D rig = head.GetSkeleton();
            Vector3 eyes = (rig.GlobalTransform * rig.GetBoneGlobalPose(head.Head)).Origin + Vector3.Up * head.EyesOverBone;
            Vector3 seen = panel.View.GlobalTransform.AffineInverse() * eyes;
            GD.Print($"npc_view npc={npc} side={side} eyes={seen} over_bone_m={head.EyesOverBone:0.00} aim_error_degrees={head.AimErrorDegrees:0.0}");
            if (!panel.View.IsThere || seen.DistanceTo(new Vector3(-0.25f, 0.1f, -0.7f)) > 0.06f)
                throw new InvalidOperationException($"The face of {npc} is out of the view: {seen}.");
            TalkCamera.Finish(view.GetTree());
        }
        player.GlobalTransform = before;
    }

    // ENG-41g: the first line of the dialogue each day-1 street citizen script opens (message id read from the imported scripts; the same
    // ids as the street-citizens runner). citizen_dog opens none.
    private static readonly Dictionary<string, int> StreetOpening = new(StringComparer.Ordinal)
    {
        ["citizen_alkash.bin"] = 536636,
        ["citizen_worker.bin"] = 538207,
        ["citizen_woman.bin"] = 538167,
        ["citizen_unosha.bin"] = 537969,
        ["citizen_wasted_girl.bin"] = 538136,
        ["citizen_wasted_male.bin"] = 538128
    };

    // Back in the town after the last house: waits for a street citizen whose script opens a dialogue, uses it through the use ray
    // (while it walks), answers with the key until it ends, and checks the script's first line, that the script asked for no sound
    // and that the citizen walks again. Then resolves the death sounds its Extras name to Ogg streams.
    private static async Task StreetTalk(RoomView view, RoomScriptServices services, RoomDialogue panel, string directory)
    {
        QuestWorld quests = services.World!.Quests!;
        RoomPlayer player = view.TownPlayer ?? throw new InvalidOperationException("No player in the town.");
        QuestActors shown = view.Active.GetChildren().OfType<QuestActors>().Single();
        Camera3D camera = view.GetViewport().GetCamera3D();
        // The last house (a wagon) lies outside every district: stand in the busiest one, on the walk graph point nearest its centre.
        StreetRegion district = quests.Streets!.Regions.Where(region => quests.World.Regions.ContainsKey(region.Index) && region.Spots.Count != 0)
            .OrderByDescending(region => quests.World.Regions[region.Index].Sum(request => request.Count)).First();
        System.Numerics.Vector3 spot = district.Spots.OrderBy(point => System.Numerics.Vector2.Distance(
            new(point.X, point.Z), new(district.Center.X, district.Center.Z))).First();
        player.GlobalPosition = RoomGeometry.PositionMeters(spot) + Vector3.Up * 0.5f;
        QuestActor? citizen = null;
        for (int frame = 0; frame < 3600 && citizen == null; frame++)
        {
            view.AdvanceFrame(1.0 / 60);
            await view.ToSignal(view.GetTree(), SceneTree.SignalName.ProcessFrame);
            citizen = quests.StreetActors.FirstOrDefault(actor => actor.ScriptName != null && StreetOpening.ContainsKey(actor.ScriptName) &&
                actor.CanUse && actor.MovementTarget != null && shown.Nodes.ContainsKey(actor.Handle));
        }
        if (citizen == null)
            throw new InvalidOperationException("No street citizen with a dialogue appeared in the town: " + string.Join(", ",
                quests.StreetActors.GroupBy(actor => actor.ScriptName).Select(group => $"{group.Key}x{group.Count()}")) +
                $" (player at {quests.PlayerPosition}, {quests.Streets?.Regions.Count} districts, region table {quests.World.Regions.Count}).");
        string script = citizen.ScriptName!;
        Node3D model = shown.Nodes[citizen.Handle];
        int mark = quests.Requests.Count;
        int? used = null;
        for (int attempt = 0; attempt < 16 && used == null; attempt++)
        {
            Vector3 feet = model.GlobalPosition;
            player.GlobalPosition = feet + Vector3.Forward.Rotated(Vector3.Up, attempt * Mathf.Pi / 4) * 1.1f;
            camera.LookAt(feet + Vector3.Up * 1.35f);
            await view.ToSignal(view.GetTree(), SceneTree.SignalName.PhysicsFrame);
            used = shown.TryUse(panel);
        }
        Dialogue dialogue = quests.Dialogue;
        panel.Refresh();
        await view.ToSignal(view.GetTree(), SceneTree.SignalName.ProcessFrame);
        if (used != citizen.Handle || !dialogue.IsOpen || !panel.Visible || !panel.HasVisibleText || !panel.StripActive)
            throw new InvalidOperationException($"The use ray did not open {citizen.Name}'s ({script}) dialogue.");
        int expected = StreetOpening[script];
        if (dialogue.MessageId != expected || dialogue.Message.Length == 0)
            throw new InvalidOperationException($"{script} opened message {dialogue.MessageId}, expected {expected}.");
        string firstLine = dialogue.Message;
        Key answer = Key.Key1;
        if (script == "citizen_alkash.bin")
        {
            // The first reply returns 1000 to request trade. Check the offer, then use the scripted farewell.
            if (dialogue.Replies is not [{ ReplyId: 38466 }, _, { ReplyId: 38686 }])
                throw new InvalidOperationException("Expected a trade offer and a farewell on day one.");
            answer = Key.Key3;
        }
        int turns = 0;
        while (panel.Visible && turns < 100)
        {
            panel.SelectReply(answer);
            turns++;
        }
        if (!dialogue.HasEnded || panel.Visible || turns >= 100)
            throw new InvalidOperationException($"{citizen.Name} did not end its conversation.");
        Vector3 after = model.GlobalPosition;
        float walked = 0;
        for (int frame = 0; frame < 1800 && walked < 1f; frame++)
        {
            view.AdvanceFrame(1.0 / 60);
            await view.ToSignal(view.GetTree(), SceneTree.SignalName.ProcessFrame);
            if (citizen.IsRemoved || !GodotObject.IsInstanceValid(model)) break;
            walked = model.GlobalPosition.DistanceTo(after);
        }
        if (quests.Requests.Skip(mark).FirstOrDefault(line => line.StartsWith($"{citizen.Name}: script stopped", StringComparison.Ordinal)) is { } stop)
            throw new InvalidOperationException(stop);
        if (walked < 1f) throw new InvalidOperationException($"{citizen.Name} did not walk again after the conversation.");
        // Only this citizen's own requests count; other actors (the bull's IsExisting3DSound queries since world start) share the log.
        int sounds = quests.Requests.Skip(mark).Where(line => line.StartsWith($"{citizen.Name}:", StringComparison.Ordinal))
            .Count(line => line.Contains("Sound", StringComparison.Ordinal) || line.Contains("Music", StringComparison.Ordinal) ||
            line.Contains("Speak", StringComparison.Ordinal));
        if (sounds != 0) throw new InvalidOperationException($"{script} requested {sounds} sounds while it talked.");
        int streams = DeathStreams(directory, citizen.Extras!);
        GD.Print($"street_talk actor={JsonSerializer.Serialize(citizen.Name)} script={script} message={dialogue.MessageId} turns={turns} " +
            $"first_line={JsonSerializer.Serialize(firstLine)} walked_m={walked:0.00} sounds_requested={sounds} death_streams={streams}");
    }

    // ENG-41s: a walking street citizen whose script senses the player turns its head to the player's eyes when he stands in front of
    // it, within the sense radius (the check keeps him 2 m ahead of the citizen), and lets go when he is far away. Tolerance: 5 degrees
    // between the head's forward and the direction to his eyes (the aim error HeadLook measures after the animation).
    // Only women and children look, and only above a reputation of 0.7; the men's scripts answer 0, no reaction.
    private static async Task StreetLook(RoomView view, RoomScriptServices services)
    {
        string[] lookers = ["citizen_woman.bin", "citizen_girl.bin", "citizen_littlegirl.bin", "citizen_littleboy.bin", "citizen_wasted_girl.bin"];
        const float toleranceDegrees = 5;
        QuestWorld quests = services.World!.Quests!;
        quests.World.Inventory!.State.Reputation = 1;
        RoomPlayer player = view.TownPlayer ?? throw new InvalidOperationException("No player in the town.");
        QuestActors shown = view.Active.GetChildren().OfType<QuestActors>().Single();
        QuestActor? citizen = null;
        for (int frame = 0; frame < 5400 && citizen == null; frame++)
        {
            view.AdvanceFrame(1.0 / 60);
            await view.ToSignal(view.GetTree(), SceneTree.SignalName.ProcessFrame);
            citizen = quests.StreetActors.FirstOrDefault(actor => actor.SensesPlayer && lookers.Contains(actor.ScriptName) && actor.MovementTarget != null &&
                !actor.IsAlarmed && shown.Nodes.ContainsKey(actor.Handle) && shown.HeadLookOf(actor.Handle) != null);
        }
        if (citizen == null)
            throw new InvalidOperationException("No walking street citizen with a head appeared: " + string.Join(", ",
                quests.StreetActors.GroupBy(actor => actor.ScriptName).Select(group => $"{group.Key}x{group.Count()}")) + ".");
        Node3D model = shown.Nodes[citizen.Handle];
        HeadLook head = shown.HeadLookOf(citizen.Handle)!;
        // First away from it (beyond 1.25 sense radii), so the arrival is a fresh one.
        player.GlobalPosition = model.GlobalPosition + Vector3.Right * 15;
        for (int frame = 0; frame < 20; frame++)
        {
            view.AdvanceFrame(1.0 / 60);
            await view.ToSignal(view.GetTree(), SceneTree.SignalName.ProcessFrame);
        }
        int mark = quests.Requests.Count;
        float error = float.NaN;
        int framesToLook = -1;
        for (int frame = 0; frame < 900 && !(framesToLook >= 0 && head.Weight >= 0.99f && !float.IsNaN(head.AimErrorDegrees) && head.AimErrorDegrees < toleranceDegrees); frame++)
        {
            // 2 m ahead of the citizen along its facing, on its ground.
            player.GlobalPosition = model.GlobalPosition - model.GlobalBasis.Z * 2f;
            view.AdvanceFrame(1.0 / 60);
            await view.ToSignal(view.GetTree(), SceneTree.SignalName.PhysicsFrame);
            await view.ToSignal(view.GetTree(), SceneTree.SignalName.ProcessFrame);
            if (citizen.Look != null && framesToLook < 0) framesToLook = frame;
            error = head.AimErrorDegrees;
        }
        (float yaw, float pitch) = head.Turn;
        if (framesToLook < 0 || citizen.Look is not { } look || look.Target != quests.World.FindActor("player"))
            throw new InvalidOperationException($"{citizen.Name} ({citizen.ScriptName}) got no look target: " + string.Join(" | ",
                quests.Requests.Skip(mark).Where(line => line.Contains(citizen.Name, StringComparison.Ordinal) || line.StartsWith("Dispatch", StringComparison.Ordinal)).Take(8)));
        if (!(head.Weight >= 0.99f) || float.IsNaN(error) || error >= toleranceDegrees)
            throw new InvalidOperationException($"{citizen.Name} head aim error {error:0.0} degrees, weight {head.Weight:0.00}, tolerance {toleranceDegrees}.");
        // Gone: the look ends after the script's five seconds and the head blend fades out.
        player.GlobalPosition = model.GlobalPosition + Vector3.Right * 15;
        int released = -1;
        for (int frame = 0; frame < 1800 && released < 0; frame++)
        {
            view.AdvanceFrame(1.0 / 60);
            await view.ToSignal(view.GetTree(), SceneTree.SignalName.ProcessFrame);
            if (citizen.Look == null && head.Weight <= 0.001f) released = frame;
        }
        if (released < 0) throw new InvalidOperationException($"{citizen.Name} did not release its look (weight {head.Weight:0.00}).");
        GD.Print($"street_look actor={JsonSerializer.Serialize(citizen.Name)} script={citizen.ScriptName} frames_to_look={framesToLook} aim_error_deg={error:0.00} " +
            $"yaw_deg={yaw:0.0} pitch_deg={pitch:0.0} released_after_frames={released}");
    }

    // ENG-41o: the drunk's first reply asks to trade (it returns 1000). The script then calls DoTrade/0 and loops until the engine sends
    // handler 11 of group 0. The check uses a walking street drunk through the ray (preferring one with goods: its start routine rolls
    // a tourniquet and a bandage by chance), answers with key 1, and expects the barter panel with the citizen's own goods, one purchase
    // and one sale at the base prices, then closes the window and expects the script to end the trade and the citizen to walk again.
    private static async Task StreetTrade(RoomView view, RoomScriptServices services, RoomDialogue panel, string modelName)
    {
        const string script = "citizen_alkash.bin";
        QuestWorld quests = services.World!.Quests!;
        RoomPlayer player = view.TownPlayer ?? throw new InvalidOperationException("No player in the town.");
        PlayerSession session = view.GetChildren().OfType<PlayerSession>().Single();
        QuestActors shown = view.Active.GetChildren().OfType<QuestActors>().Single();
        Camera3D camera = view.GetViewport().GetCamera3D();
        Inventory inventory = session.Inventory;
        StreetRegion district = quests.Streets!.Regions.Where(region => quests.World.Regions.ContainsKey(region.Index) && region.Spots.Count != 0)
            .OrderByDescending(region => quests.World.Regions[region.Index].Sum(request => request.Count)).First();
        System.Numerics.Vector3 spot = district.Spots.OrderBy(point => System.Numerics.Vector2.Distance(
            new(point.X, point.Z), new(district.Center.X, district.Center.Z))).First();
        player.GlobalPosition = RoomGeometry.PositionMeters(spot) + Vector3.Up * 0.5f;
        // ENG-43r: the world script's hourly refresh clears every region's request list and removes the citizens staged here. The phase
        // needs well under an hour of game time (6000 frames, twice with _Process), so start it just after a refresh.
        GameClock clock = services.Host.Clock;
        if (clock.TimeOfDay.Minute >= 10)
        {
            int hour = clock.TimeOfDay.Hour;
            for (int frame = 0; frame < 20000 && clock.TimeOfDay.Hour == hour; frame++)
            {
                view.AdvanceFrame(1.0 / 60);
                await view.ToSignal(view.GetTree(), SceneTree.SignalName.ProcessFrame);
            }
            if (clock.TimeOfDay.Hour == hour) throw new InvalidOperationException($"The clock did not pass {hour}:00 (now {clock.TimeOfDay}).");
        }
        // The day-one unosha dialogue has no reply returning 1000. Stage the same
        // barter script on the second model, leaving its ordinary citizens alone.
        void Stage()
        {
            if (modelName == "pers_unosha" && !(quests.World.Regions.GetValueOrDefault(district.Index) ?? []).Any(request => request.Name == modelName && request.Extras == "alkash.xml"))
                quests.World.Method("SetRegionActorCount", WorldStart.OutdoorScene, [district.Index, modelName, "alkash.xml", 1]);
        }
        Stage();
        QuestActor? citizen = null;
        for (int frame = 0; frame < 5400 && citizen == null; frame++)
        {
            Stage();
            view.AdvanceFrame(1.0 / 60);
            await view.ToSignal(view.GetTree(), SceneTree.SignalName.ProcessFrame);
            citizen = quests.StreetActors.FirstOrDefault(actor => actor.Name == modelName && actor.ScriptName == script && actor.CanUse && actor.MovementTarget != null &&
                shown.Nodes.ContainsKey(actor.Handle) && (actor.TradeStock.Count > 0 || frame > 2700));
        }
        if (citizen == null)
            throw new InvalidOperationException($"No walking {modelName} with {script} appeared in the town at {clock.TimeOfDay}: " + string.Join(", ",
                quests.StreetActors.GroupBy(actor => actor.ScriptName).Select(group => $"{group.Key}x{group.Count()}")) + ".");
        Node3D model = shown.Nodes[citizen.Handle];
        List<ItemAmount> goods = [.. citizen.TradeStock];
        int mark = quests.Requests.Count;
        int? used = null;
        for (int attempt = 0; attempt < 16 && used == null; attempt++)
        {
            Vector3 feet = model.GlobalPosition;
            player.GlobalPosition = feet + Vector3.Forward.Rotated(Vector3.Up, attempt * Mathf.Pi / 4) * 1.1f;
            camera.LookAt(feet + Vector3.Up * 1.35f);
            await view.ToSignal(view.GetTree(), SceneTree.SignalName.PhysicsFrame);
            used = shown.TryUse(panel);
        }
        Dialogue dialogue = quests.Dialogue;
        if (used != citizen.Handle || !dialogue.IsOpen || dialogue.Replies is not [{ ReplyId: 38466 }, _, { ReplyId: 38686 }])
            throw new InvalidOperationException($"The use ray did not open {citizen.Name}'s dialogue with the trade offer.");
        panel.SelectReply(Key.Key1);
        for (int frame = 0; frame < 120 && !session.Items.IsTrading; frame++)
        {
            view.AdvanceFrame(1.0 / 60);
            await view.ToSignal(view.GetTree(), SceneTree.SignalName.ProcessFrame);
        }
        QuestTrade trade = quests.Trade;
        InventoryWindow window = session.Items;
        if (!trade.IsOpen || trade.Actor != citizen || !window.Visible || window.Trade != trade || panel.Visible || !dialogue.HasEnded)
            throw new InvalidOperationException($"{citizen.Name} did not open the barter window (open={trade.IsOpen} window={window.Visible}).");
        if (!trade.Goods.SequenceEqual(goods) || quests.Use(citizen.Handle, quests.World.FindActor("player")))
            throw new InvalidOperationException($"The barter window did not offer the citizen's goods ({string.Join(',', trade.Goods)}).");
        TradeWindow barter = window.Barter;
        int sellable = inventory.Stacks.Count(stack => stack.Name != Inventory.MoneyName);
        int pricedGoods = goods.Count(stack => stack.Name != Inventory.MoneyName);
        int shownBuy = Enumerable.Range(0, TradeWindow.Slots).Count(slot => barter.SlotStack(true, slot) != null);
        int shownSell = Enumerable.Range(0, TradeWindow.Slots).Count(slot => barter.SlotStack(false, slot) != null);
        if (!barter.Visible || TradeWindow.Slots != 16 || shownBuy != Math.Min(TradeWindow.Slots, pricedGoods) || shownSell != Math.Min(TradeWindow.Slots, sellable))
            throw new InvalidOperationException($"The barter window shows {shownBuy} goods and {shownSell} sales of {pricedGoods} and {sellable} ({TradeWindow.Slots} slots).");
        // Street citizens swap goods (ENG-58): give the player some of what this one takes.
        if (trade.Terms.BarterProfile is not { } profile || trade.Purse != 0) throw new InvalidOperationException($"{citizen.Name} does not swap goods.");
        ItemDefinition taken = inventory.Catalog.Items.Where(item => trade.PriceOf(item.Name, false) != null && inventory.Count(item.Name) + 2 <= item.MaxStackSize)
            .MaxBy(item => (long)trade.PriceOf(item.Name, false)!.Value * (item.MaxStackSize - inventory.Count(item.Name) - 1)) ??
            throw new InvalidOperationException($"Nothing has a price in the swap {profile}.");
        if (!inventory.Add(taken.Name, taken.MaxStackSize - inventory.Count(taken.Name))) throw new InvalidOperationException("Could not give test goods.");
        window.RefreshTrade();
        int Slot(bool buy, string name) => Enumerable.Range(0, TradeWindow.Slots).FirstOrDefault(slot => barter.SlotStack(buy, slot)?.Split(':')[0] == name, -1);
        int money = inventory.Count("Money"), owned = inventory.Count(taken.Name), worth = trade.PriceOf(taken.Name, false)!.Value, give = Slot(false, taken.Name);
        // An empty offer does nothing, and nothing is taken for nothing.
        if (barter.Confirm()) throw new InvalidOperationException("An empty offer made an exchange.");
        ItemAmount? want = goods.Where(stack => trade.PriceOf(stack.Name, true) <= worth * (owned - 1) && Slot(true, stack.Name) >= 0).MinBy(stack => trade.PriceOf(stack.Name, true));
        int cost = want == null ? 0 : trade.PriceOf(want.Name, true)!.Value, given = Math.Max(1, (cost + worth - 1) / worth), had = want == null ? 0 : inventory.Count(want.Name);
        if (want != null && barter.Stage(true, Slot(true, want.Name))) throw new InvalidOperationException("Goods were taken for nothing.");
        for (int i = 0; i < given; i++)
            if (!barter.Stage(false, give)) throw new InvalidOperationException($"Could not offer {taken.Name}.");
        if (!barter.Unstage(false, give) || barter.Staged(false, give) != given - 1 || !barter.Stage(false, give) || barter.Balance != (long)worth * given)
            throw new InvalidOperationException("Taking a unit back out of the offer failed.");
        if (want != null && (!barter.Stage(true, Slot(true, want.Name)) || barter.Unstage(false, give) || barter.Balance != (long)worth * given - cost))
            throw new InvalidOperationException($"The offer for {want.Name} is wrong (balance {barter.Balance}).");
        if (inventory.Count(taken.Name) != owned) throw new InvalidOperationException("Staging changed the inventory before OK.");
        if (!barter.CanConfirm || !barter.Confirm()) throw new InvalidOperationException("OK did not make the exchange.");
        if (inventory.Count("Money") != money || inventory.Count(taken.Name) != owned - given || !trade.Goods.Any(stack => stack.Name == taken.Name) ||
            want != null && inventory.Count(want.Name) != had + 1)
            throw new InvalidOperationException("The swap did not move the goods, or moved money.");
        // What the citizen takes it does not give back.
        if (Slot(true, taken.Name) is >= 0 and int kept && barter.Stage(true, kept)) throw new InvalidOperationException($"The citizen gave {taken.Name} back.");
        string trading = TradeInput(barter, window, inventory, trade);
        // The player leaves: the window closes and the script gets its handler 11 of group 0.
        session.ToggleInventory();
        if (window.Visible || trade.IsOpen || !quests.Requests.Skip(mark).Contains($"Trade closed actor={citizen.Handle} exchanges=1"))
            throw new InvalidOperationException("Closing the barter window did not end the trade.");
        Vector3 after = model.GlobalPosition;
        float walked = 0;
        for (int frame = 0; frame < 1800 && walked < 1f; frame++)
        {
            view.AdvanceFrame(1.0 / 60);
            await view.ToSignal(view.GetTree(), SceneTree.SignalName.ProcessFrame);
            if (citizen.IsRemoved || !GodotObject.IsInstanceValid(model)) break;
            walked = model.GlobalPosition.DistanceTo(after);
        }
        if (quests.Requests.Skip(mark).FirstOrDefault(line => line.Contains("script stopped", StringComparison.Ordinal)) is { } stop)
            throw new InvalidOperationException(stop);
        if (walked < 1f) throw new InvalidOperationException($"{citizen.Name} did not walk again after the trade: walked={walked} target={citizen.MovementTarget} at={citizen.Position} from={after} removed={citizen.IsRemoved} " +
            $"fighting={citizen.IsFighting} alarmed={citizen.IsAlarmed} dialogue={dialogue.IsOpen} trade={trade.IsOpen} repair={quests.Repair.IsOpen} now={quests.Now} shown={GodotObject.IsInstanceValid(model)}.");
        GD.Print($"street_trade actor={JsonSerializer.Serialize(citizen.Name)} script={script} goods={string.Join(',', goods.Select(g => $"{g.Name}:{g.Count}"))} " +
            $"swap={profile} given={taken.Name}:{given} worth={worth} taken={want?.Name ?? "none"} cost={cost} rows={shownBuy + shownSell} {trading} walked_m={walked:0.00}");
    }

    // ENG-71: Grif's second conversation skips the meeting, and its trade reply opens the money window with his goods at 250 % and 70 %.
    private static async Task TradeWithGrif(RoomView view, RoomScriptServices services, RoomDialogue panel, Camera3D camera, Vector3 chest, int meetingId)
    {
        const int trades = 35393; // The reply that asks to trade.
        PlayerSession session = view.GetChildren().OfType<PlayerSession>().Single();
        Dialogue dialogue = services.Objects!.Dialogue;
        Inventory inventory = session.Inventory;
        QuestTrade trade = services.World!.Quests!.Trade;
        // The first answers of the day's conversation already ended in a trade.
        if (!trade.IsOpen) throw new InvalidOperationException("Grif's first conversation did not end in a trade.");
        trade.Close();
        if (trade.IsOpen) throw new InvalidOperationException("Leaving Grif's first trade did not end it.");
        for (int step = 0; step < 8 && !dialogue.IsOpen; step++)
        {
            camera.GlobalPosition = chest + Vector3.Forward.Rotated(Vector3.Up, step * Mathf.Pi / 4) * 1.1f;
            camera.LookAt(chest);
            services.TryUse(camera);
        }
        panel.Refresh();
        if (!dialogue.IsOpen || dialogue.MessageId == meetingId) throw new InvalidOperationException("Grif repeated the first meeting or did not talk.");
        for (int turn = 0; panel.Visible && turn < 20; turn++)
        {
            int index = dialogue.Replies.ToList().FindIndex(reply => reply.ReplyId == trades);
            panel.SelectReply(Key.Key1 + Math.Max(0, index));
        }
        for (int frame = 0; frame < 120 && !session.Items.IsTrading; frame++)
        {
            session.Refresh();
            await view.ToSignal(view.GetTree(), SceneTree.SignalName.ProcessFrame);
        }
        TradeWindow window = session.Items.Barter;
        if (!trade.IsOpen || !session.Items.IsTrading || !window.Visible || trade.Goods.Count == 0)
            throw new InvalidOperationException($"Grif did not open the trade window (open={trade.IsOpen} goods={trade.Goods.Count}).");
        for (int frame = 0; frame < 60; frame++) await view.ToSignal(view.GetTree(), SceneTree.SignalName.ProcessFrame);
        if (!(session.Deal.OffDegrees < 2)) throw new InvalidOperationException($"Grif is {session.Deal.OffDegrees} degrees from the player.");
        string goods = trade.Goods.Single(item => item.Name == "lockpick").Name;
        int plain = inventory.Prices!.OnDay(goods, 1)!.Value, buys = trade.PriceOf(goods, true)!.Value, sells = trade.PriceOf(goods, false)!.Value;
        if (trade.Terms.BarterProfile != null || buys != plain * 250 / 100 || sells != plain * 70 / 100)
            throw new InvalidOperationException($"Grif asks {buys} and pays {sells} for a price of {plain}.");
        session.State.Money = Math.Max(session.State.Money, buys);
        int money = trade.Purse, owned = inventory.Count(goods), stock = trade.Goods.Single(item => item.Name == goods).Count;
        var one = new Dictionary<string, int> { [goods] = 1 };
        var none = new Dictionary<string, int>();
        if (!trade.Exchange(one, none) || trade.Purse != money - buys || inventory.Count(goods) != owned + 1 ||
            !trade.Exchange(none, one) || trade.Purse != money - buys + sells || trade.Goods.Single(item => item.Name == goods).Count != stock)
            throw new InvalidOperationException("Buying from Grif and selling to him did not move the goods and the money.");
        session.ToggleInventory();
        if (session.Items.Visible || trade.IsOpen || !services.Objects.Requests.Contains("NPC_Grif: StopTrade"))
            throw new InvalidOperationException("Closing the window did not end Grif's trade.");
        GD.Print($"grif_trade goods={trade.Goods.Count} item={goods} price={plain} buys={buys} sells={sells}");
    }

    // ENG-43i: the barter window's mouse input with synthetic events: Shift+click stages a stack, a drag past the threshold stages it
    // into the middle and takes it out on its own panel, a plain click stages a unit, and a side with more stacks than slots scrolls.
    // Nothing is confirmed; the offer is left empty and the inventory as it was.
    private static string TradeInput(TradeWindow barter, InventoryWindow window, Inventory inventory, QuestTrade trade)
    {
        int slot = Enumerable.Range(0, TradeWindow.Slots).FirstOrDefault(i => barter.SlotStack(false, i) != null, -1);
        if (slot < 0) return "input=none";
        int count = int.Parse(barter.SlotStack(false, slot)!.Split(':')[1], CultureInfo.InvariantCulture);
        Vector2 origin = barter.SlotRect(false, slot).Position;
        InputEventMouseButton Click(bool pressed, Vector2 at, bool shift = false) =>
            new() { ButtonIndex = MouseButton.Left, Pressed = pressed, Position = at, ShiftPressed = shift };
        InputEventMouseMotion Move(Vector2 at) => new() { Position = at, ButtonMask = MouseButtonMask.Left };
        void Fail(string what) => throw new InvalidOperationException($"Barter input: {what}");

        barter.SlotInput(false, slot, Click(true, new(10, 10)));
        barter.SlotInput(false, slot, Click(false, new(10, 10)));
        if (barter.Staged(false, slot) != 1) Fail("a click did not stage one unit");
        if (barter.CountText(false, slot) != $"{count - 1}(-1)") Fail($"the slot says {barter.CountText(false, slot)}, not what is left and what is offered");
        barter.SlotInput(false, slot, Click(true, new(10, 10)));
        barter.SlotInput(false, slot, Click(false, new(10, 10), shift: true));
        if (barter.Staged(false, slot) != count) Fail($"Shift+click did not stage the whole stack of {count}");
        if (!barter.UnstageAll(false, slot) || barter.Staged(false, slot) != 0) Fail("the stack did not leave the offer");
        // A small movement stays a click.
        barter.SlotInput(false, slot, Click(true, new(10, 10)));
        barter.SlotInput(false, slot, Move(new(12, 10)));
        if (barter.IsDragging) Fail("a movement under the threshold began a drag");
        barter.SlotInput(false, slot, Click(false, new(12, 10)));
        if (barter.Staged(false, slot) != 1) Fail("a click with a small movement did not stage one unit");
        barter.UnstageAll(false, slot);
        // A drag to the middle stages the whole stack; a drag to its own panel takes it out.
        Vector2 middle = new Vector2(960, 500) - origin;
        barter.SlotInput(false, slot, Click(true, new(10, 10)));
        barter.SlotInput(false, slot, Move(new(30, 10)));
        if (!barter.IsDragging) Fail("moving past the threshold did not begin a drag");
        barter.SlotInput(false, slot, Click(false, middle));
        if (barter.IsDragging || barter.LastDrop != "stage" || barter.Staged(false, slot) != count) Fail($"dropping in the middle did not stage the stack ({barter.LastDrop})");
        Vector2 own = new Vector2(1830, 500) - origin;
        barter.SlotInput(false, slot, Click(true, new(10, 10)));
        barter.SlotInput(false, slot, Move(new(30, 10)));
        barter.SlotInput(false, slot, Click(false, own));
        if (barter.LastDrop != "unstage" || barter.Staged(false, slot) != 0) Fail($"dropping on its own panel did not take it out ({barter.LastDrop})");
        // The sale side's stack dropped on the buy panel also stages it (the other side's panel is the offer).
        barter.SlotInput(false, slot, Click(true, new(10, 10)));
        barter.SlotInput(false, slot, Move(new(30, 10)));
        barter.SlotInput(false, slot, Click(false, new Vector2(70, 500) - origin));
        if (barter.LastDrop != "stage" || barter.Staged(false, slot) != count) Fail($"dropping on the other panel did not stage the stack ({barter.LastDrop})");
        barter.UnstageAll(false, slot);
        if (barter.CanConfirm) Fail("an empty offer can be confirmed");
        // Scroll: give one of each item the player lacks so the sell side has more than its 16 slots, then take them back.
        List<string> added = [];
        foreach (ItemDefinition item in inventory.Catalog.Items.Where(item => item.Name != Inventory.MoneyName && inventory.Count(item.Name) == 0))
            if (barter.StackCount(false) < TradeWindow.Slots + 6 && inventory.Add(item.Name, 1)) added.Add(item.Name);
        window.RefreshTrade();
        int stacks = barter.StackCount(false), scrolled = 0;
        try
        {
            if (stacks > TradeWindow.Slots)
            {
                string? top = barter.SlotStack(false, 0);
                if (barter.Scroll(false, -1) || barter.Offset(false) != 0) Fail("scrolled above the top");
                if (!barter.Scroll(false, 1) || barter.Offset(false) != TradeWindow.Columns || barter.SlotStack(false, 0) == top) Fail("a row down did not move the list");
                if (barter.SlotStack(false, 0) == null || !barter.Wheel(new Vector2(1800, 300), up: true) || barter.Offset(false) != 0 || barter.SlotStack(false, 0) != top)
                    Fail("the wheel did not scroll back to the top");
                int guard = 0;
                while (barter.Scroll(false, 1) && guard++ < 100) { }
                if (barter.Offset(false) + TradeWindow.Slots < stacks || barter.Offset(false) + TradeWindow.Columns >= stacks || barter.SlotStack(false, 0) == null)
                    Fail($"the bottom of the list is wrong (offset {barter.Offset(false)} of {stacks})");
                // A staged unit stays with its stack when the list moves: in a swap only the first stacks may have a price.
                barter.Scroll(false, -100);
                if (!barter.Stage(false, 0)) Fail("could not stage in the list");
                barter.Scroll(false, 1);
                if (barter.SlotStack(false, 0) == top || barter.Staged(false, 0) != 0) Fail("the offer moved with the scroll");
                barter.Scroll(false, -1);
                if (barter.SlotStack(false, 0) != top || barter.Staged(false, 0) != 1) Fail("a scrolled stack lost its staged unit");
                barter.UnstageAll(false, 0);
                scrolled = 1;
            }
        }
        finally
        {
            foreach (string name in added) inventory.Remove(name, 1);
            window.RefreshTrade();
        }
        return $"input=ok scroll={(scrolled == 1 ? "ok" : "not-exercised")} sell_stacks={stacks}";
    }

    // The sound files the citizen's common Extras name under Sounds3D, loaded as Ogg streams with the sound bank.
    private static int DeathStreams(string directory, string extras)
    {
        using var actors = VfsArchive.Open(Path.Combine(directory, "Actors.vfs"), useCp1251: true);
        string common = Combat.CommonFile(Read(extras)) ?? throw new InvalidOperationException($"{extras} has no common Extras.");
        using SoundBank bank = SoundBank.Open(directory);
        int count = 0;
        foreach (System.Xml.Linq.XElement tag in System.Xml.Linq.XElement.Parse(Read(common)).Elements("Sounds3D").SelectMany(group => group.Elements())
            .Where(element => element.Name != "reference" && element.Value.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase)))
        {
            if (bank.Load(Path.GetFileNameWithoutExtension(tag.Value)).GetLength() <= 0) throw new InvalidOperationException($"{tag.Value} is empty.");
            count++;
        }
        if (count == 0) throw new InvalidOperationException($"{common} names no death sounds.");
        return count;

        string Read(string name)
        {
            VfsEntry entry = actors.GetEntry(name);
            var bytes = new byte[entry.Size];
            actors.ReadPrefix(entry.Path, bytes);
            return System.Text.Encoding.UTF8.GetString(bytes);
        }
    }

    internal static ScenePoint? Arrival(WorldStart world, string directory, string scene, string npc)
    {
        if (npc != "Block") return world.GetLocator(scene, "pt_door1");
        // The army replaces the administration later. Stage the dialogue in that ISC without changing the day-one world.
        if (world.GetSceneByName("uprava_admin") != "uprava_admin.isc")
            throw new InvalidOperationException("Expected the ordinary administration on day one.");
        using var scenes = VfsArchive.Open(Path.Combine(directory, "Scenes.vfs"), useCp1251: true);
        using var actors = VfsArchive.Open(Path.Combine(directory, "Actors.vfs"), useCp1251: true);
        GD.Print($"npc_staged npc={npc} scene={scene} day1_entrance=false");
        return WorldStart.FindLocator(new SceneReader(scenes, actors).Read(scene).Points, "pt_door1");
    }

    private static int ClipCount(string actor, string clip) =>
        CharacterAnimation.Played.Where(pair => pair.Key.Actor == actor && pair.Key.Clip == clip).Sum(pair => pair.Value);

    // Doors and beds run before the NPC and record their own entries.
    private static int RequestMark(ObjectRoom room)
    {
        string[] fixtures = [.. room.Objects.Where(item => item.Definition.Script is "indoor_door.bin" or "outdoor_door.bin" or "bed.bin").Select(item => item.Name + ":")];
        int first = room.Requests.ToList().FindIndex(line => !fixtures.Any(prefix => line.StartsWith(prefix, StringComparison.Ordinal)));
        return first < 0 ? room.Requests.Count : first;
    }

    internal static List<(string Npc, string Scene, string Point)> FindHouses(string directory)
    {
        using var scenes = VfsArchive.Open(Path.Combine(directory, "Scenes.vfs"), useCp1251: true);
        using var actors = VfsArchive.Open(Path.Combine(directory, "Actors.vfs"), useCp1251: true);
        var houses = new List<(string Npc, string Scene, string Point)>();
        foreach (VfsEntry entry in scenes.Entries.Where(e => e.Path.EndsWith("_danko.isc", StringComparison.OrdinalIgnoreCase) && e.Size < 1 << 20))
        {
            SceneNpcs found;
            try { found = SceneNpcReader.Read(scenes, actors, entry.Path); }
            catch (Exception error) when (error is PathologicDataException or KeyNotFoundException) { continue; }
            foreach (SceneNpc npc in found.Npcs)
            {
                string? name = Expected.FirstOrDefault(n => npc.Script.Equals($"NPC_Danko_{n}.bin", StringComparison.OrdinalIgnoreCase));
                if (name != null) houses.Add((name, entry.Path, npc.Point));
            }
        }
        houses = [.. Expected.Select(n => houses.Single(house => house.Npc == n))];
        GD.Print("npc_houses " + JsonSerializer.Serialize(houses.Select(house => $"{house.Npc}:{house.Scene}@{house.Point}")));
        return houses;
    }

    // The headless run prints every trace of the world and the room; the room's requests are the ones counted by "requests=".
    // The Godot room has other objects, so handle numbers may differ. Every request of this room must appear, in order.
    private static string Compare(string file, string npc, List<string> requests, int turns)
    {
        string[] lines = File.ReadAllLines(file);
        int start = Array.IndexOf(lines, "== " + npc);
        if (start < 0) return "differs section_missing";
        int end = Array.FindIndex(lines, start + 1, line => line.StartsWith("turns=", StringComparison.Ordinal));
        if (end < 0) return "differs summary_missing";
        Match summary = SummaryPattern().Match(lines[end]);
        int expectedTurns = int.Parse(summary.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        int expectedAll = int.Parse(summary.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
        var expected = new List<string>();
        foreach (string line in lines[(start + 1)..end])
            if (line.StartsWith("trace ", StringComparison.Ordinal))
                expected.Add(Normalize(JsonSerializer.Deserialize<string>(line[6..])!));
        // The headless run records its animation requests as stubs; here the model plays them, so they are counted by the clips
        // line instead and compared only apart from the other requests (ENG-33 D1-P).
        int expectedAnimation = expected.Count(IsAnimation);
        expected = [.. expected.Where(line => !IsAnimation(line))];
        int expectedCount = expectedAll - expectedAnimation;
        int next = 0;
        List<string> actual = [.. requests.Select(Normalize).Where(line => !IsAnimation(line))];
        foreach (string line in actual)
        {
            while (next < expected.Count && expected[next] != line) next++;
            if (next++ >= expected.Count) return $"differs unmatched={JsonSerializer.Serialize(line)}";
        }
        return turns == expectedTurns && actual.Count == expectedCount
            ? $"same turns={turns} requests={actual.Count}"
            : $"differs turns={turns}/{expectedTurns} requests={actual.Count}/{expectedCount}";
    }

    private static bool IsAnimation(string line) => AnimationPattern().IsMatch(line);

    private static string Normalize(string line) => HandlePattern().Replace(line, "handle=#");

    // Also the voices: the headless run has none, and a line that is found moves voice_common on (ENG-65).
    [GeneratedRegex(@"^[^:]+: (Stub )?(lsh)?(PlayAnimation|WaitForAnimEnd|StopAnimation|StopGroup0|HasAnimation|HasAnimationTrack|IsAnimationPlaying|HasSpeech|PlaySpeech|StopSpeech|GetAnimTimes)\b|^[^:]+: [GS]etVariable voice_common\b")]
    private static partial Regex AnimationPattern();

    [GeneratedRegex(@"handle=-?\d+")]
    private static partial Regex HandlePattern();

    [GeneratedRegex(@"^turns=(\d+) requests=(\d+) ended=True$")]
    private static partial Regex SummaryPattern();
}
#endif
