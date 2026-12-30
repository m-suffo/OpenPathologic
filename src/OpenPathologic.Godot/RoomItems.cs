#if IMPORTED_SCENE
using Godot;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Meshes;
using OpenPathologic.Formats.Vfs;
using OpenPathologic.Runtime;

namespace OpenPathologic.Godot;

internal static class RoomItems
{
    internal static void Place(Node3D interior, string directory, string scene, QuestWorld quests)
    {
        QuestActor[] items = [.. quests.Actors.Where(actor => actor is { Kind: QuestActorKind.ByType, Extras: not null } &&
            quests.IsObjectEnabled(actor.Handle) && actor.Scene.Equals(scene, StringComparison.OrdinalIgnoreCase))];
        Place(interior, directory, items, quests);
    }

    internal static void Place(Node3D parent, string directory, QuestActor[] items, QuestWorld quests)
    {
        if (items.Length == 0) return;
        using var actors = VfsArchive.Open(Path.Combine(directory, "Actors.vfs"), useCp1251: true);
        // Most of the things of a house are plates.
        var meshes = new Dictionary<string, ArrayMesh?>(StringComparer.OrdinalIgnoreCase);
        foreach (QuestActor actor in items)
        {
            if (actor.Position is not { } position || SceneObjectReader.ReadObjectMesh(actors, actor.Extras!) is not { } key) continue;
            if (!meshes.TryGetValue(key, out ArrayMesh? mesh)) meshes.Add(key, mesh = LoadMesh(directory, key));
            if (mesh == null)
            {
                GD.Print($"room_item_not_drawn handle={actor.Handle} mesh={key}");
                continue;
            }
            var model = new MeshInstance3D { Mesh = mesh, Position = RoomGeometry.PositionMeters(position) };
            Vector3 direction = RoomGeometry.ConvertVector(actor.Direction.GetValueOrDefault());
            if (!direction.Cross(Vector3.Up).IsZeroApprox()) model.Basis = Basis.LookingAt(direction, Vector3.Up);
            if (actor.CanUse)
            {
                // Same query-only layer and handle as QuestActors.TryUse. Give a small packet some aiming tolerance.
                Aabb box = mesh.GetAabb().Grow(0.035f);
                var area = new Area3D { CollisionLayer = 16, CollisionMask = 0, Position = box.GetCenter() };
                area.SetMeta("quest_actor_handle", actor.Handle);
                area.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = box.Size } });
                model.AddChild(area);
            }
            model.TreeEntered += () => quests.ActorRemoved += Removed;
            model.TreeExiting += () => quests.ActorRemoved -= Removed;
            parent.AddChild(model);
            GD.Print($"room_item handle={actor.Handle} position_m={model.Position} surfaces={mesh.GetSurfaceCount()}");

            void Removed(QuestActor removed)
            {
                if (removed != actor) return;
                model.Hide();
                model.QueueFree();
            }
        }
    }

    /// <summary>Meta key of the use volume of a stack on the ground; its value is the <see cref="GroundItem.Id"/>.</summary>
    internal static readonly StringName GroundMeta = "ground_item_id";

    /// <summary>The object of a stack on the ground. PROVISIONAL (ENG-43s, 2026-12-22; Classic HD shows no such object): the
    /// <c>inv_&lt;item&gt;.mesh</c> of the item resting on the floor, or a small grey box when the item has no such mesh. It is a query-only
    /// use volume on the layer of <see cref="QuestActors.ConversationLayer"/> that carries <see cref="GroundMeta"/>.</summary>
    internal static MeshInstance3D BuildGround(string directory, GroundItem item, out bool marker)
    {
        ArrayMesh? mesh = LoadMesh(directory, $"inv_{item.Stack.Name}.mesh");
        marker = mesh == null;
        Mesh shown = mesh != null ? mesh : new BoxMesh
        {
            Size = new Vector3(0.18f, 0.12f, 0.18f),
            Material = new StandardMaterial3D { AlbedoColor = new Color(0.55f, 0.5f, 0.42f) }
        };
        Aabb box = shown.GetAabb();
        // The mesh rests on its lowest point, centred over the spot the stack was left on.
        var model = new MeshInstance3D
        {
            Name = $"ground_{item.Id}",
            Mesh = shown,
            Position = new Vector3(item.Position.X - box.GetCenter().X, item.Position.Y - box.Position.Y, item.Position.Z - box.GetCenter().Z)
        };
        Aabb reach = box.Grow(0.05f);
        var area = new Area3D { CollisionLayer = QuestActors.ConversationLayer, CollisionMask = 0, Position = reach.GetCenter() };
        area.SetMeta(GroundMeta, item.Id);
        area.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = reach.Size } });
        model.AddChild(area);
        return model;
    }

    private static ArrayMesh? LoadMesh(string directory, string key)
    {
        int remaining = RoomBuilder.MaxRoomSize;
        using var geometries = VfsArchive.Open(Path.Combine(directory, "Geometries.vfs"), useCp1251: true);
        using var textures = VfsArchive.Open(Path.Combine(directory, "Textures.vfs"), useCp1251: true);
        VfsEntry entry;
        try
        {
            entry = geometries.GetEntry(key);
        }
        catch (KeyNotFoundException)
        {
            return null;
        }
        StaticMesh geometry = StaticMeshParser.Parse(RoomBuilder.Read(geometries, entry, StaticMeshParser.MaxSize, ref remaining), entry.Path, entry.Offset);
        var mesh = new ArrayMesh();
        foreach (MeshGroup group in geometry.Groups)
        {
            var material = RoomTexture.Material(group.TextureName == null ? null :
                RoomTexture.Load(RoomBuilder.Read(textures, textures.GetEntry(group.TextureName), RoomBuilder.MaxTextureSize, ref remaining)));
            RoomGeometry.AddSurface(mesh, group, material);
        }
        return mesh.GetSurfaceCount() == 0 ? null : mesh;
    }

    /// <summary>Where a dropped stack comes to rest: about <paramref name="distance"/> metres in front of the camera on the floor
    /// (a wall in the way brings it closer), found with a ray down. Without a floor under that spot, the player's feet.</summary>
    internal static Vector3 FloorAhead(Camera3D camera, float distance)
    {
        Vector3 eye = camera.GlobalPosition;
        Vector3 forward = -camera.GlobalBasis.Z with { Y = 0 };
        forward = forward.IsZeroApprox() ? Vector3.Forward : forward.Normalized();
        PhysicsDirectSpaceState3D space = camera.GetWorld3D().DirectSpaceState;
        Vector3 spot = eye + forward * distance;
        using (var wall = PhysicsRayQueryParameters3D.Create(eye, spot, RoomGeometry.SolidLayers))
        using (var blocked = space.IntersectRay(wall))
            if (blocked.Count != 0) spot = blocked["position"].AsVector3() - forward * 0.2f;
        using var down = PhysicsRayQueryParameters3D.Create(spot, spot + Vector3.Down * 4, RoomGeometry.SolidLayers);
        using var floor = space.IntersectRay(down);
        if (floor.Count != 0) return floor["position"].AsVector3();
        float feet = camera.GetParent() is Node3D body ? body.GlobalPosition.Y : eye.Y - 1.6f;
        return new Vector3(spot.X, feet, spot.Z);
    }

    /// <summary>The number of the stack on the ground the camera looks at within <paramref name="reach"/> metres, or null.</summary>
    internal static int? AimedGround(Camera3D camera, float reach)
    {
        Vector3 eye = camera.GlobalPosition;
        using var ray = PhysicsRayQueryParameters3D.Create(eye, eye - camera.GlobalBasis.Z * reach, RoomGeometry.SolidLayers | QuestActors.ConversationLayer);
        ray.CollideWithAreas = true;
        using var hit = camera.GetWorld3D().DirectSpaceState.IntersectRay(ray);
        return hit.Count != 0 && hit["collider"].AsGodotObject() is Area3D area && area.HasMeta(GroundMeta) ? area.GetMeta(GroundMeta).AsInt32() : null;
    }

    /// <summary>The characters of the room who could see the player: the visible NPC objects of the scene. The receivers of the
    /// steal message test line of sight (<c>CanSee</c>); here a character in the room counts, as an upper bound. Characters the quest
    /// scripts place in an interior are not included.</summary>
    internal static IReadOnlyList<string> Witnesses(ObjectRoom room) =>
        [.. room.Objects.Where(o => o.IsVisible && o.Definition.Script?.StartsWith("NPC_", StringComparison.OrdinalIgnoreCase) == true)
            .Select(o => o.Definition.Name)];

    internal static void BindContainers(string directory, SceneObjects declarations, RoomScriptServices.Bindings bindings,
        Inventory inventory, PlayerSession session)
    {
        if (declarations.Objects.Count == 0) return;
        using var scripts = VfsArchive.Open(Path.Combine(directory, "Scripts.vfs"), useCp1251: true);
        ObjectRoom room = bindings.Room;
        foreach (SceneObject item in declarations.Objects)
        {
            if (!item.IsUsable || item.Script == null || room.Find(item.Name) != null ||
                ItemContainer.DayOneRolls(scripts, item.Script, declarations.Nailed) is not { } rolls) continue;
            ItemContainer stock = inventory.Container(room.Scene, item.Name, rolls);
            var script = new ObjectScript(() => { }, user =>
            {
                if (!Equals(user, ObjectRoom.PlayerHandle) || WorldStart.Truth(room.Variables.GetValueOrDefault("nouse_container", 0)) ||
                    session.Items.Visible || session.Window.Visible) return;
                // The furniture scripts broadcast a steal as soon as a container that still holds items is used.
                if (stock.Open(Witnesses(room)) is { } theft)
                    GD.Print($"theft scene={theft.Scene} container={theft.Container} items={string.Join(',', theft.Items.Select(i => $"{i.Name}:{i.Count}"))} " +
                        $"witnesses={string.Join(',', theft.Witnesses)}");
                session.ToggleInventory();
                session.Items.ShowContainer(stock);
            });
            room.Add(item).Script = script;
            bindings.Scripts.Add(item.Name, script);
        }
    }

    /// <summary>Scripts of the usable street objects the town binds besides its entrances (see <see cref="BindTownObjects"/>).</summary>
    internal static bool IsTownObject(string? script) =>
        script is "rubbish_bin.bin" or "urna.bin" or "barrel_water.bin" or "kolonka_water.bin" or "fontan_water.bin";

    /// <summary>Street objects share the player's inventory, which becomes available after binding.</summary>
    internal static void BindTownObjects(string directory, SceneObjects declarations, RoomScriptServices.Bindings town,
        GameClock clock, Func<Inventory?> inventory, Func<PlayerSession?> session)
    {
        if (!declarations.Objects.Any(item => IsTownObject(item.Script))) return;
        using var scripts = VfsArchive.Open(Path.Combine(directory, "Scripts.vfs"), useCp1251: true);
        var rolls = ItemContainer.DayOneRolls(scripts, "rubbish_bin.bin", null) ??
            throw new UnsupportedFormatException("Unreadable rubbish_bin.bin script.");
        ObjectRoom room = town.Room;
        foreach (SceneObject item in declarations.Objects)
        {
            if (!item.IsUsable || !IsTownObject(item.Script) || room.Find(item.Name) is not { } target) continue;
            // Keep event 0 out of the world's handler. Pump and fountain set their group flag at that
            // deadline and fall through Hold to SetUsable(false). ObjectScript does not expose handler 9.
            var host = new ScriptHost(new GameClock(), _ => { });
            // ENG-43u: the barrel and the pump send 5 (bottles filled) without values.
            host.WindowMessageSent += code => WorldStart.QuestsOf(room)?.WindowMessages.Send(code);
            ObjectScript? imported = item.Script == "rubbish_bin.bin" ? null : Imported.Objects[item.Script!](host, target);
            bool enabled = true;
            if (imported != null && item.Script != "urna.bin")
                host.Start(new SceneScript(imported.Entry, (id, _) => { if (id == 0) enabled = false; }));

            var script = new ObjectScript(() => { }, user =>
            {
                if (!Equals(user, ObjectRoom.PlayerHandle) || inventory() is not { } items) return;
                if (item.Script is "barrel_water.bin" or "kolonka_water.bin" or "fontan_water.bin")
                {
                    host.Advance(clock.Elapsed - host.Clock.Elapsed);
                    if (!enabled) return;
                    // The imported use handler fills the bottles, drinks and plays its own sound.
                    imported!.Use!(user);
                    return;
                }
                if (session() is not { } player || player.Items.Visible || player.Window.Visible) return;
                ItemContainer? stock = imported != null ? target.UseUrn(imported, clock.Elapsed) :
                    WorldStart.Truth(room.Variables.GetValueOrDefault("nouse_container", 0)) ? null : items.Container(room.Scene, item.Name, rolls);
                if (stock == null) return;
                GD.Print($"bin scene={stock.Scene} container={stock.Name} script={item.Script} items={string.Join(',', stock.Items.Select(i => $"{i.Name}:{i.Count}"))}");
                player.ToggleInventory();
                player.Items.ShowContainer(stock);
            });
            target.Script = script;
            town.Scripts.Add(item.Name, script);
        }
    }
}
#endif
