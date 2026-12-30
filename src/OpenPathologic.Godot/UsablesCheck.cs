#if IMPORTED_SCENE
using Godot;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Formats.Vfs;
using OpenPathologic.Runtime;
using System.Xml;

namespace OpenPathologic.Godot;

/// <summary>usables-check: sweeps every thing a day-1 script makes usable (scripted objects, characters, quest actors) in Eva's house,
/// the town and each interior a day-1 NPC lives in, and asks whether the camera ray the use key casts can reach it from the floor.
/// Aim only: nothing is used, so no side effect needs undoing. The object ray repeats <see cref="RoomScriptServices.TryUse"/> and the
/// door ray <see cref="RoomPlayer.TryUseDoor"/>; quest actors go through <see cref="QuestActors.Aimed"/> itself. Needs the world import.</summary>
internal static class UsablesCheck
{
    private const uint ConversationLayer = 16;
    private const float ReachMeters = 1.8f;
    private static readonly float[] GroundRadii = [0f, 1f, 2f];

    // The 10 day-1 NPCs of NpcTalkCheck: the interiors they live in.
    private static readonly string[] NpcNames = ["Maria", "Georg", "Viktor", "BigVlad", "MladVlad", "Anna", "Julia", "Lara", "Ospina", "Katerina"];

    // Usables the sweep may leave unreachable, with the reason. Keyed by "kind:name" or "kind:*".
    private static readonly Dictionary<string, string> Allowed = new(StringComparer.OrdinalIgnoreCase)
    {
        ["door:house1_kabak@door1"] = "Measured: the entrance sits 2.8 m below the terrain around it, so no floor reaches it. Hypothesis: a building the day-1 town never opens.",
        ["door:ihouse_vlad@door2"] = "Hypothesis: a 1 x 0.05 x 1 m horizontal hatch plate about 0.3 m under the level floor, covered by the level mesh; not reachable from the floor.",
    };

    private sealed record Usable(string Scene, string Kind, string Name, string? Script, int Handle);

    private sealed record Outcome(Usable Item, bool Reached, string Cause);

    internal static async Task Run(RoomView view, RoomScriptServices services, RoomPlayer player, string directory)
    {
        var results = new List<(string Scene, int Total, List<Outcome> Items)>();
        // Eva's house first (where the world starts), then the town, then each house.
        results.Add(await Sweep(view, services, player, services.Self, directory));
        player = await view.EnterTown();
        results.Add(await Sweep(view, services, player, WorldStart.OutdoorScene, directory));
        foreach (string scene in Houses(directory))
        {
            ScenePoint arrival = services.World!.GetLocator(scene, "pt_door1") ?? throw new InvalidOperationException($"No arrival point in {scene}.");
            player = await view.Enter(new PlayerPlacement(scene, arrival.Position, arrival.Direction));
            if (services.Objects!.Scene != scene) throw new InvalidOperationException($"Did not arrive in {scene}.");
            results.Add(await Sweep(view, services, player, scene, directory));
        }
        var failures = new List<string>();
        // The town's urns and water sources are usable things of their own kind (the import coverage report counts 6 to 21 of each script).
        var town = results.Single(r => r.Scene == WorldStart.OutdoorScene).Items;
        foreach (string kind in new[] { "bin", "urn", "water" })
            if (town.Count(o => o.Item.Kind == kind) < 6)
                failures.Add($"{WorldStart.OutdoorScene}:fewer than 6 usable {kind} objects ({town.Count(o => o.Item.Kind == kind)})");
        foreach ((string scene, int total, List<Outcome> items) in results)
        {
            GD.Print($"usables scene={scene} total={total} reachable={items.Count(o => o.Reached)}");
            GD.Print($"usables_kinds scene={scene} " + string.Join(' ', items.GroupBy(o => o.Item.Kind).Select(g => $"{g.Key}={g.Count(o => o.Reached)}/{g.Count()}")));
            foreach (Outcome miss in items.Where(o => !o.Reached))
            {
                string? reason = Allowed.GetValueOrDefault($"{miss.Item.Kind}:{miss.Item.Name}") ?? Allowed.GetValueOrDefault($"{miss.Item.Kind}:*");
                GD.Print($"usable_unreachable scene={scene} kind={miss.Item.Kind} name={miss.Item.Name} script={miss.Item.Script} " +
                    $"cause={miss.Cause} allowed={(reason ?? "no")}");
                if (reason == null) failures.Add($"{scene}:{miss.Item.Name}");
            }
        }
        GD.Print($"usables_total scenes={results.Count} total={results.Sum(r => r.Total)} reachable={results.Sum(r => r.Items.Count(o => o.Reached))}");
        if (failures.Count != 0)
            throw new InvalidOperationException($"{failures.Count} usable things cannot be reached by the use ray and are not allowed: {string.Join(", ", failures)}.");
        GD.Print("Usables check passed.");
    }

    // The interiors (*_danko.isc) of the day-1 NPCs, found as NpcTalkCheck does.
    private static List<string> Houses(string directory)
    {
        using var scenes = VfsArchive.Open(Path.Combine(directory, "Scenes.vfs"), useCp1251: true);
        using var actors = VfsArchive.Open(Path.Combine(directory, "Actors.vfs"), useCp1251: true);
        var houses = new List<string>();
        foreach (VfsEntry entry in scenes.Entries.Where(e => e.Path.EndsWith("_danko.isc", StringComparison.OrdinalIgnoreCase) && e.Size < 1 << 20))
        {
            SceneNpcs found;
            try { found = SceneNpcReader.Read(scenes, actors, entry.Path); }
            catch (Exception error) when (error is PathologicDataException or KeyNotFoundException) { continue; }
            if (found.Npcs.Any(npc => NpcNames.Any(n => npc.Script.Equals($"NPC_Danko_{n}.bin", StringComparison.OrdinalIgnoreCase))))
                houses.Add(entry.Path);
        }
        return houses;
    }

    private static async Task<(string Scene, int Total, List<Outcome> Items)> Sweep(RoomView view, RoomScriptServices services,
        RoomPlayer player, string scene, string directory)
    {
        Node3D active = view.Active;
        Camera3D camera = view.GetViewport().GetCamera3D();
        QuestActors? shown = active.GetChildren().OfType<QuestActors>().FirstOrDefault();
        // Whoever is far from the arrival still waits for a figure. Asking for them places them all.
        _ = shown?.Nodes;
        List<Usable> usables = Enumerate(services, scene, directory, active);
        var bodies = new List<(CollisionObject3D Body, string? Name, int? Handle)>();
        Collect(active, bodies);
        var outcomes = new List<Outcome>();
        var pending = new List<(Usable Item, Aabb Bounds)>();
        foreach (Usable item in usables)
        {
            var own = bodies.Where(b => item.Kind == "quest" ? b.Handle == item.Handle :
                b.Body is RoomDoor door ? door.ActorName.Equals(item.Name, StringComparison.OrdinalIgnoreCase) :
                b.Name?.Equals(item.Name, StringComparison.OrdinalIgnoreCase) == true).Select(b => b.Body).ToList();
            if (own.Count == 0)
            {
                outcomes.Add(new Outcome(item, false, item.Kind switch
                {
                    "quest" => shown == null ? "no QuestActors node in the scene and no use volume" : "no use volume (no Area3D with the actor handle)",
                    "town_character" => "no collider or use volume, and no script binding in the town room",
                    _ => "no collider or use volume with the actor name",
                }));
                continue;
            }
            if (item.Kind == "quest" && shown == null)
            {
                outcomes.Add(new Outcome(item, false, "a use volume exists but the scene has no QuestActors node to answer the use key"));
                continue;
            }
            Aabb? bounds = null;
            foreach (CollisionObject3D body in own)
                if (WorldBounds(body) is { } box) bounds = bounds is { } known ? known.Merge(box) : box;
            if (bounds is not { } target)
            {
                outcomes.Add(new Outcome(item, false, "the collider has no shape"));
                continue;
            }
            pending.Add((item, target));
        }
        // The town's collision is streamed around the player: walk it west to east so little of it is rebuilt.
        foreach ((Usable item, Aabb target) in scene == WorldStart.OutdoorScene ? pending.OrderBy(p => p.Bounds.GetCenter().X).ToList() : pending)
        {
            if (scene == WorldStart.OutdoorScene)
            {
                view.Collisions.Update(active, target.GetCenter());
                await view.ToSignal(view.GetTree(), SceneTree.SignalName.PhysicsFrame);
            }
            outcomes.Add(new Outcome(item, TryReach(player, camera, shown, item, target, out string note), note));
        }
        return (scene, usables.Count, outcomes);
    }

    private static List<Usable> Enumerate(RoomScriptServices services, string scene, string directory, Node3D active)
    {
        var list = new List<Usable>();
        var host = new ScriptHost(new GameClock(), _ => { });
        foreach (ObjectNatives item in services.Objects!.Objects)
        {
            // A script that handles use: one bound to the object (containers, bins, characters), or an imported one whose factory
            // builds a use handler (Entry is not run).
            string? script = item.Definition.Script;
            bool handlesUse = item.Script?.Use != null || script != null && Imported.Objects.TryGetValue(script, out var create) &&
                create(host, item).Use != null;
            if (!handlesUse) continue;
            list.Add(new Usable(scene, script?.StartsWith("NPC_", StringComparison.OrdinalIgnoreCase) == true ? "npc" :
                script?.Contains("door", StringComparison.OrdinalIgnoreCase) == true ? "door" :
                script?.Contains("bin", StringComparison.OrdinalIgnoreCase) == true && script.StartsWith("rubbish", StringComparison.OrdinalIgnoreCase) ? "bin" :
                script == "urna.bin" ? "urn" : script?.EndsWith("_water.bin", StringComparison.OrdinalIgnoreCase) == true ? "water" : "object",
                item.Name, script, -1));
        }
        if (services.World?.Quests is { } quests)
            foreach (QuestActor actor in quests.Actors.Where(a => a.CanUse && a.Scene.Equals(scene, StringComparison.OrdinalIgnoreCase)))
                list.Add(new Usable(scene, "quest", actor.Name, actor.ScriptName, actor.Handle));
        if (scene == WorldStart.OutdoorScene)
            list.AddRange(TownCharacters(services, directory, active));
        return list;
    }

    // The characters the town scene declares, drawn by TownBuilder, whose script handles use. BindTownCharacters only starts their
    // idle loop, so they are not objects of the town room.
    private static List<Usable> TownCharacters(RoomScriptServices services, string directory, Node3D active)
    {
        var list = new List<Usable>();
        var drawn = active.GetChildren().OfType<MeshInstance3D>().Where(node => node.HasMeta(RoomBuilder.ActorMeta))
            .Select(node => node.GetMeta(RoomBuilder.ActorMeta).AsString()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        using var scenes = VfsArchive.Open(Path.Combine(directory, "Scenes.vfs"), useCp1251: true);
        using var actors = VfsArchive.Open(Path.Combine(directory, "Actors.vfs"), useCp1251: true);
        VfsEntry entry = scenes.GetEntry(Protagonist.Bachelor.Town);
        int remaining = 1024 * 1024;
        using var stream = new MemoryStream(RoomBuilder.Read(scenes, entry, remaining, ref remaining), writable: false);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            ConformanceLevel = ConformanceLevel.Fragment
        });
        var host = new ScriptHost(new GameClock(), _ => { });
        while (reader.Read())
        {
            if (reader.Depth == 0 && reader.NodeType == XmlNodeType.EndElement) break;
            if (reader.Depth != 1 || reader.NodeType != XmlNodeType.Element || reader.Name != "Actor" ||
                reader.GetAttribute("Name") is not string name || !drawn.Contains(name) || reader.GetAttribute("Extras") is not string extras) continue;
            SceneObject definition = SceneObjectReader.ReadCharacter(actors, name, extras);
            if (definition.Script is not { } script || !Imported.Objects.TryGetValue(script, out var create)) continue;
            var room = new ObjectRoom(WorldStart.OutdoorScene, new SceneObjects(null, [definition]), [], _ => { });
            if (create(host, room.Objects.Single()).Use != null && services.Town!.Room.Find(name) == null)
                list.Add(new Usable(WorldStart.OutdoorScene, "town_character", name, script, -1));
        }
        return list;
    }

    private static void Collect(Node node, List<(CollisionObject3D, string?, int?)> into)
    {
        foreach (Node child in node.GetChildren())
        {
            if (child is CollisionObject3D body)
            {
                string? name = body.HasMeta(RoomBuilder.ActorMeta) ? body.GetMeta(RoomBuilder.ActorMeta).AsString() : null;
                int? handle = body.HasMeta(QuestActors.HandleMeta) ? body.GetMeta(QuestActors.HandleMeta).AsInt32() : null;
                if (name != null || handle != null || body is RoomDoor) into.Add((body, name, handle));
            }
            Collect(child, into);
        }
    }

    private static Aabb? WorldBounds(CollisionObject3D body)
    {
        Aabb? box = null;
        foreach (CollisionShape3D shape in body.GetChildren().OfType<CollisionShape3D>())
        {
            if (shape.Shape == null) continue;
            Transform3D transform = shape.GlobalTransform;
            IEnumerable<Vector3> points = shape.Shape switch
            {
                ConcavePolygonShape3D concave => concave.GetFaces(),
                ConvexPolygonShape3D convex => convex.Points,
                BoxShape3D cube => Corners(new Aabb(-cube.Size / 2, cube.Size)),
                CapsuleShape3D capsule => Corners(new Aabb(new Vector3(-capsule.Radius, -capsule.Height / 2, -capsule.Radius),
                    new Vector3(capsule.Radius * 2, capsule.Height, capsule.Radius * 2))),
                _ => Corners(shape.Shape.GetDebugMesh().GetAabb()),
            };
            foreach (Vector3 point in points)
            {
                Vector3 world = transform * point;
                box = box is { } known ? known.Expand(world) : new Aabb(world, Vector3.Zero);
            }
        }
        return box;
    }

    private static IEnumerable<Vector3> Corners(Aabb box)
    {
        for (int i = 0; i < 8; i++)
            yield return box.GetEndpoint(i);
    }

    // Stand on the floor around the thing, on rings widening past its footprint, and aim at a grid of points inside its bounds.
    private static bool TryReach(RoomPlayer player, Camera3D camera, QuestActors? shown, Usable item, Aabb bounds, out string note)
    {
        Vector3 center = bounds.GetCenter();
        Vector3 half = bounds.Size / 2;
        var aims = new List<Vector3>();
        foreach (float x in new[] { 0.5f, 0.2f, 0.8f })
            foreach (float y in new[] { 0.5f, 0.2f, 0.8f })
                foreach (float z in new[] { 0.5f, 0.2f, 0.8f })
                    aims.Add(bounds.Position + bounds.Size * new Vector3(x, y, z));
        int stands = 0;
        var blockers = new Dictionary<string, int>();
        foreach (float ring in new[] { 0.4f, 0.8f, 1.2f, 1.6f })
            for (int step = 0; step < 16; step++)
            {
                Vector3 direction = Vector3.Right.Rotated(Vector3.Up, step * Mathf.Pi / 8);
                float reach = MathF.Min(half.X / MathF.Max(MathF.Abs(direction.X), 1e-4f), half.Z / MathF.Max(MathF.Abs(direction.Z), 1e-4f));
                Vector3 spot = center + direction * (reach + ring);
                using var down = PhysicsRayQueryParameters3D.Create(new Vector3(spot.X, bounds.Position.Y + 0.6f, spot.Z),
                    new Vector3(spot.X, bounds.Position.Y - 2.5f, spot.Z), RoomGeometry.SolidLayers);
                using var ground = player.GetWorld3D().DirectSpaceState.IntersectRay(down);
                if (ground.Count == 0) continue;
                Vector3 floor = ground["position"].AsVector3();
                // Standing room: nothing between the floor and the eye.
                using var head = PhysicsRayQueryParameters3D.Create(floor + Vector3.Up * 0.05f, floor + Vector3.Up * 1.65f, RoomGeometry.SolidLayers);
                using var blocked = player.GetWorld3D().DirectSpaceState.IntersectRay(head);
                if (blocked.Count != 0) continue;
                stands++;
                player.GlobalPosition = floor + Vector3.Up * 0.05f;
                foreach (Vector3 aim in aims)
                {
                    Vector3 eye = camera.GlobalPosition;
                    if (eye.DistanceTo(aim) < 0.05f || MathF.Abs((aim - eye).Normalized().Y) > 0.999f) continue;
                    camera.LookAt(aim);
                    if (Aimed(camera, shown, item, out string? other)) { note = $"reached stands={stands}"; return true; }
                    if (other != null) blockers[other] = blockers.GetValueOrDefault(other) + 1;
                }
            }
        string around = Ground(player, bounds);
        note = stands == 0 ? $"no floor to stand on near the collider (bounds {bounds.Position:0.00} size {bounds.Size:0.00}; {around})" :
            $"never hit it from {stands} floor spots (bounds {bounds.Position:0.00} size {bounds.Size:0.00}; {around}); the ray hit instead: " +
            (blockers.Count == 0 ? "nothing" : string.Join(", ", blockers.OrderByDescending(b => b.Value).Take(3).Select(b => $"{b.Key} x{b.Value}")));
        return false;
    }

    // Highest and lowest first solid met by rays dropped from far above the collider's centre and from points 1 and 2 m around it,
    // relative to the collider's bottom: a negative number buries it, a positive one hangs it over a floor.
    private static string Ground(RoomPlayer player, Aabb bounds)
    {
        Vector3 center = bounds.GetCenter();
        var heights = new List<float>();
        foreach (float radius in GroundRadii)
            for (int i = 0; i < (radius == 0 ? 1 : 8); i++)
            {
                Vector3 spot = center + Vector3.Right.Rotated(Vector3.Up, i * Mathf.Pi / 4) * radius;
                using var probe = PhysicsRayQueryParameters3D.Create(spot + Vector3.Up * 60, spot + Vector3.Down * 60, RoomGeometry.SolidLayers);
                using var found = player.GetWorld3D().DirectSpaceState.IntersectRay(probe);
                if (found.Count != 0) heights.Add(found["position"].AsVector3().Y - bounds.Position.Y);
            }
        return heights.Count == 0 ? "no solid within 2 m" :
            $"first solid from above within 2 m is {heights.Min():0.0} to {heights.Max():0.0} m from its bottom";
    }

    private static bool Aimed(Camera3D camera, QuestActors? shown, Usable item, out string? other)
    {
        other = null;
        if (item.Kind == "quest") return shown?.Aimed() == item.Handle;
        Vector3 eye = camera.GlobalPosition;
        Vector3 end = eye - camera.GlobalBasis.Z * ReachMeters;
        PhysicsDirectSpaceState3D space = camera.GetWorld3D().DirectSpaceState;
        // The player's door ray (RoomPlayer.TryUseDoor), then the use ray (RoomScriptServices.TryUse).
        using var doorRay = PhysicsRayQueryParameters3D.Create(eye, end, RoomGeometry.SolidLayers);
        using var doorHit = space.IntersectRay(doorRay);
        if (doorHit.Count != 0 && doorHit["collider"].AsGodotObject() is RoomDoor door && door.ActorName.Equals(item.Name, StringComparison.OrdinalIgnoreCase))
            return true;
        using var ray = PhysicsRayQueryParameters3D.Create(eye, end, RoomGeometry.SolidLayers | ConversationLayer);
        ray.CollideWithAreas = true;
        using var hit = space.IntersectRay(ray);
        if (hit.Count == 0) return false;
        if (hit["collider"].AsGodotObject() is CollisionObject3D body)
        {
            if (body.HasMeta(RoomBuilder.ActorMeta) && body.GetMeta(RoomBuilder.ActorMeta).AsString().Equals(item.Name, StringComparison.OrdinalIgnoreCase))
                return true;
            other = $"{body.GetType().Name}(layer {body.CollisionLayer}{(body.HasMeta(RoomBuilder.ActorMeta) ? " " + body.GetMeta(RoomBuilder.ActorMeta).AsString() : "")})";
        }
        return false;
    }
}
#endif
