#if IMPORTED_SCENE
using Godot;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Runtime;
using static OpenPathologic.Godot.CheckTools;

namespace OpenPathologic.Godot;

/// <summary>ENG-81 (<c>lockpick-check</c>): the lockpick opens the street doors with <c>lp</c> and no others, one lockpick for each door,
/// and the houses behind them hold: the player stands on a floor, cannot walk out of it, sees walls all around and finds the residents.
/// With <c>all</c> every door is opened, not a sample.</summary>
internal static class LockpickCheck
{
    private const string Lockpick = "lockpick";
    private const int SampleCount = 14;
    private const float CellMeters = 0.3f;

    internal static async Task Run(RoomView view, RoomScriptServices services, PlayerSession session, bool isAll)
    {
        QuestWorld quests = services.World!.Quests!;
        await view.EnterTown();
        ObjectRoom town = services.Town!.Room;
        ObjectNatives[] doors = [.. town.Objects.Where(item => item.Name.Contains('@') && item.GetProperty("locked") != 0)];
        ObjectNatives[] pickable = [.. doors.Where(door => door.GetProperty("lp") != 0).OrderBy(door => door.Name, StringComparer.Ordinal)];
        ObjectNatives[] others = [.. doors.Except(pickable)];
        GD.Print($"lockpick_doors locked={doors.Length} with_lp={pickable.Length} without={string.Join(',', others.Select(door => door.Name))}");

        // A door without lp stays shut and costs nothing.
        ObjectNatives? shut = null;
        foreach (ObjectNatives door in others)
            if (await Stand(view, services, door.Name))
            {
                shut = door;
                break;
            }
        Require(shut != null, "No door without lp can be aimed at.");
        Require(!Use(view, session) && shut.GetProperty("locked") != 0 && session.Inventory.Count(Lockpick) == 1 && session.Hands!.Weapon == Lockpick,
            $"The lockpick did something to {shut.Name}.");
        GD.Print($"lockpick_refused door={shut.Name}");
        // Nothing in front is the same.
        view.GetViewport().GetCamera3D().Rotation = Vector3.Right * 1.4f;
        Require(!Use(view, session) && session.Inventory.Count(Lockpick) == 1, "The lockpick was spent on the sky.");

        int step = isAll ? 1 : Math.Max(1, pickable.Length / SampleCount), entered = 0;
        var bad = new List<string>();
        for (int i = 0; i < pickable.Length; i += step)
        {
            string door = pickable[i].Name;
            await view.EnterTown();
            string? problem = await Open(view, services, session, door);
            if (problem == null)
            {
                Task? before = view.PendingChange;
                if (!services.TryUse(view.GetViewport().GetCamera3D()) || view.PendingChange == null || view.PendingChange == before) problem = "does not lead in";
                else
                {
                    await view.PendingChange;
                    entered++;
                    problem = await Inspect(view, services, quests);
                }
            }
            if (problem == null) continue;
            bad.Add($"{door}: {problem}");
            GD.Print($"lockpick_bad {bad[^1]}");
        }
        GD.Print($"lockpick_houses entered={entered} bad={bad.Count}");
        Require(entered >= 10 && bad.Count == 0, $"{bad.Count} doors are wrong: {string.Join("; ", bad)}");
        GD.Print("Lockpick check passed.");
    }

    /// <summary>Opens a street door with a lockpick from the front of it. Returns what went wrong, or null.</summary>
    internal static async Task<string?> Open(RoomView view, RoomScriptServices services, PlayerSession session, string door)
    {
        ObjectNatives target = services.Town!.Room.Find(door)!;
        if (!await Stand(view, services, door)) return "cannot be aimed at";
        if (target.GetProperty("locked") == 0) return null;
        int sounds = services.SoundPlays.Count;
        Task? before = view.PendingChange;
        services.TryUse(view.GetViewport().GetCamera3D());
        Require(view.PendingChange == before && services.SoundPlays.Count == sounds + 1, $"{door} is not locked.");
        if (!Use(view, session)) return "was not opened by the lockpick";
        Require(target.GetProperty("locked") == 0 && session.Inventory.Count(Lockpick) == 0 && session.Gear.Weapon == null, $"{door} did not cost one lockpick.");
        return null;
    }

    // In front of the door, looking at it. False when the ray does not meet it.
    internal static async Task<bool> Stand(RoomView view, RoomScriptServices services, string door)
    {
        if (WorldStart.FindLocator(services.World!.Quests!.OutdoorPoints, "pt_" + door) is not { } point ||
            RoomGeometry.CameraTransform(point) is not { } marker) return false;
        RoomPlayer player = view.TownPlayer!;
        player.Position = marker.Origin;
        player.Rotation = Vector3.Up * (marker.Basis.GetEuler().Y + Mathf.Pi);
        Camera3D camera = view.GetViewport().GetCamera3D();
        camera.Rotation = Vector3.Zero;
        await view.ToSignal(view.GetTree(), SceneTree.SignalName.PhysicsFrame);
        return RoomScriptServices.AimedActor(camera)?.Equals(door, StringComparison.OrdinalIgnoreCase) == true;
    }

    // One press of the left button with a lockpick in hand, until the hands rest again. True when a lock opened.
    private static bool Use(RoomView view, PlayerSession session)
    {
        PlayerHands hands = session.Hands!;
        if (session.Inventory.Count(Lockpick) == 0) session.Inventory.Add(Lockpick, 1);
        if (session.Gear.Weapon != Lockpick) Require(session.ToggleEquipped(Lockpick), "The lockpick cannot be held.");
        RoomPlayer player = view.GetChildren().OfType<RoomPlayer>().Single();
        bool isWalking = player.IsPhysicsProcessing();
        player.SetPhysicsProcess(true);
        if (!hands.IsOut) hands.Toggle();
        Until(() => hands.IsReady && hands.Weapon == Lockpick);
        hands.Strike();
        Until(() => hands.Clip == "lockpick_use_begin");
        Until(() => hands.Clip is "lockpick_use_success" or "lockpick_use_fail");
        bool isOpened = hands.Clip == "lockpick_use_success";
        Until(() => hands.IsReady && hands.Weapon == (isOpened ? "empty" : Lockpick));
        player.SetPhysicsProcess(isWalking);
        return isOpened;

        void Until(Func<bool> condition)
        {
            for (int i = 0; i < 1000; i++)
            {
                if (condition()) return;
                session.Tick(0.02, sneak: false);
            }
            throw new InvalidOperationException($"The hands stopped: weapon={hands.Weapon} clip={hands.Clip} ready={hands.IsReady}.");
        }
    }

    private static async Task<string?> Inspect(RoomView view, RoomScriptServices services, QuestWorld quests)
    {
        string scene = services.Objects!.Scene;
        RoomPlayer player = view.GetChildren().OfType<RoomPlayer>().Single();
        player.SetPhysicsProcess(false);
        Vector3 arrival = player.GlobalPosition;
        for (int i = 0; i < 30; i++)
        {
            view.AdvanceFrame(1.0 / 60);
            await view.ToSignal(view.GetTree(), SceneTree.SignalName.PhysicsFrame);
            player.Walk(Vector2.Zero, 1 / 60f);
        }
        Vector3 start = player.GlobalPosition;
        PhysicsDirectSpaceState3D space = player.GetWorld3D().DirectSpaceState;
        var problems = new List<string>();
        if (start.DistanceTo(arrival) > 0.5f) problems.Add($"the player moved {start.DistanceTo(arrival):0.0} m on arrival");
        // Every place at the height of the door that can be walked to: over a floor, and with something solid on every side.
        var open = new Queue<Vector2I>([Vector2I.Zero]);
        var seen = new HashSet<Vector2I> { Vector2I.Zero };
        int holes = 0, gaps = 0;
        float reach = 0;
        while (open.TryDequeue(out Vector2I cell))
        {
            Vector3 feet = start + new Vector3(cell.X, 0, cell.Y) * CellMeters;
            reach = Math.Max(reach, feet.DistanceTo(start));
            if (!Hits(feet + Vector3.Up, Vector3.Down, 6)) holes++;
            for (int turn = 0; turn < 16; turn++)
                if (!Hits(feet + Vector3.Up * 1.5f, Vector3.Forward.Rotated(Vector3.Up, turn * Mathf.Tau / 16), 60)) gaps++;
            foreach (Vector2I way in new[] { Vector2I.Up, Vector2I.Down, Vector2I.Left, Vector2I.Right })
                if (seen.Count < 4000 && !seen.Contains(cell + way) &&
                    !player.TestMove(new Transform3D(player.GlobalBasis, feet + Vector3.Up * 0.05f), new Vector3(way.X, 0, way.Y) * CellMeters))
                {
                    seen.Add(cell + way);
                    open.Enqueue(cell + way);
                }
        }
        if (seen.Count < 8) problems.Add($"only {seen.Count} places to stand");
        if (seen.Count >= 4000 || reach > 40) problems.Add($"the player can walk {reach:0} m away");
        if (holes > 0) problems.Add($"no floor in {holes} of {seen.Count} places");
        if (gaps > 0) problems.Add($"no wall in {gaps} of {seen.Count * 16} directions");
        QuestActor[] residents = [.. quests.Actors.Where(actor => actor.IsCitizen && !actor.IsRemoved && actor.Scene.Equals(scene, StringComparison.OrdinalIgnoreCase))];
        QuestActors? shown = view.Active.GetChildren().OfType<QuestActors>().SingleOrDefault();
        foreach (QuestActor resident in residents)
            if (shown?.Nodes.GetValueOrDefault(resident.Handle) is not { } model) problems.Add($"{resident.Name} is not drawn");
            else if (!Hits(model.GlobalPosition + Vector3.Up * 0.5f, Vector3.Down, 1)) problems.Add($"{resident.Name} has no floor");
        GD.Print($"lockpick_house scene={scene} places={seen.Count} reach_m={reach:0.0} holes={holes} gaps={gaps} residents={residents.Length}");
        return problems.Count == 0 ? null : string.Join(", ", problems);

        bool Hits(Vector3 from, Vector3 way, float metres)
        {
            using var ray = PhysicsRayQueryParameters3D.Create(from, from + way * metres, RoomGeometry.SolidLayers);
            ray.HitBackFaces = true;
            ray.Exclude = [player.GetRid()];
            using var hit = space.IntersectRay(ray);
            return hit.Count != 0;
        }
    }
}
#endif
