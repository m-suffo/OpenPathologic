#if IMPORTED_SCENE
using Godot;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Formats.Vfs;
using OpenPathologic.Runtime;

namespace OpenPathologic.Godot;

// ENG-33 D1-N: the day-1 characters of an interior wrapper (*_danko.isc). RoomBuilder already draws the model at its point;
// here the character's script joins the room's objects, so the use key finds it, and the scene's trigger areas are armed.
internal static class RoomNpc
{
    // Same layer RoomScriptServices.TryUse queries for scripted characters; the capsule only answers rays.
    private const uint ConversationLayer = 16;

    // ENG-74: the shopkeepers and the idle people of a house, on any day. They are actors of the quest world, so what they keep outlasts
    // the visit; QuestActors draws them, in place of the figures RoomBuilder made from the same declarations.
    private static void PlaceHouseholders(Node3D interior, string directory, string scene, RoomScriptServices services, IReadOnlyList<ScenePoint> points)
    {
        if (services.World?.Quests is not { } quests) return;
        using var scenes = VfsArchive.Open(Path.Combine(directory, "Scenes.vfs"), useCp1251: true);
        using var actors = VfsArchive.Open(Path.Combine(directory, "Actors.vfs"), useCp1251: true);
        ScenePlacedActor[] people = [.. SceneQuestActorReader.Read(scenes, actors, scene, () => points, Imported.Quests.ContainsKey)
            .Where(person => person.Script is "salesman.bin" or "disp_idler.bin")];
        foreach (ScenePlacedActor person in people)
            interior.GetChildren().OfType<MeshInstance3D>().FirstOrDefault(figure => figure.HasMeta(RoomBuilder.ActorMeta) &&
                figure.GetMeta(RoomBuilder.ActorMeta).AsString() == person.Name &&
                figure.Position.DistanceTo(RoomGeometry.PositionMeters(person.Position)) < 0.1f)?.Free();
        quests.AddSceneActors(people, scene);
    }

    /// <summary>Binds the characters, trigger areas and furniture of <paramref name="scene"/> into the exit bindings of that interior.
    /// Returns the characters bound. Only day 1: the other days' dialogues have no evidence yet. While everybody says the same thing
    /// (<see cref="WorldStart.TalkInstead"/>) the characters and the areas that wake them are bound on any day, and the furniture is not.</summary>
    internal static IReadOnlyList<string> Bind(RoomView view, Node3D interior, string directory, string scene,
        RoomScriptServices services, RoomScriptServices.Bindings bindings, RoomPlayer player)
    {
        PlaceHouseholders(interior, directory, scene, services, bindings.Room.Points);
        if (services.World?.Quests is { } furnished) RoomItems.Place(interior, directory, scene, furnished);
        bool isFirstDay = services.Host.Clock.Day == 1;
        if (!isFirstDay && !SaysTheSame(services)) return [];
        using var scenes = VfsArchive.Open(Path.Combine(directory, "Scenes.vfs"), useCp1251: true);
        using var actors = VfsArchive.Open(Path.Combine(directory, "Actors.vfs"), useCp1251: true);
        SceneNpcs found = SceneNpcReader.Read(scenes, actors, scene);
        // Texts come from the world's table, as in Eva's room; the exit bindings carry none.
        if (view.WorldHost?.Strings is { } strings) bindings.Room.UseStrings(strings);
        SceneObjects? furniture = isFirstDay ? SceneObjectReader.ReadContainers(scenes, actors, scene, includeBeds: true) : null;
        foreach (SceneObject bed in furniture?.Objects ?? [])
        {
            if (bed.Script != "bed.bin" || !bed.IsUsable || !Imported.Objects.TryGetValue(bed.Script, out var create)) continue;
            StartScript(services, bindings, bindings.Room.Add(bed), create);
        }
        var bound = new List<string>();
        foreach (SceneNpc npc in found.Npcs)
        {
            if (!Imported.Objects.TryGetValue(npc.Script, out Func<ScriptHost, ObjectNatives, ObjectScript>? create) ||
                WorldStart.FindLocator(bindings.Room.Points, npc.Point) is not { } point) continue;
            Node3D? figure = interior.GetChildren().OfType<Node3D>().FirstOrDefault(child => child.HasMeta(RoomBuilder.ActorMeta) &&
                child is not Area3D && child.GetMeta(RoomBuilder.ActorMeta).AsString() == npc.Name);
            SceneObject character = SceneObjectReader.ReadCharacter(actors, npc.Name, npc.Extras);
            interior.AddChild(BindCharacter(services, bindings, character, create, figure, RoomGeometry.PositionMeters(point.Position)));
            bound.Add(character.Name);
        }
        var areas = new List<(string, string, TriggerArea)>();
        foreach (SceneActorTrigger trigger in found.Triggers)
        {
            if (bindings.Room.Find(trigger.Target) == null) continue;
            VfsEntry entry = actors.GetEntry(trigger.Name);
            int remaining = 1024 * 1024;
            areas.Add((trigger.Name, trigger.Target, TriggerArea.Parse(RoomBuilder.Read(actors, entry, remaining, ref remaining))));
        }
        if (areas.Count != 0) interior.AddChild(new RoomTriggerAreas(bindings.Room, player, areas));
        if (furniture != null && services.World is { } world)
        {
            interior.TreeEntered += () => world.PlayerScene = scene;
            interior.TreeExiting += () => world.PlayerScene = WorldStart.OutdoorScene;
            if (world.Inventory is { } inventory && view.GetChildren().OfType<PlayerSession>().SingleOrDefault() is { } session)
                RoomItems.BindContainers(directory, furniture, bindings, inventory, session);
        }
        return bound;
    }

    private static bool SaysTheSame(RoomScriptServices services) => services.World?.TalkInstead?.Invoke() != null;

    /// <summary>Binds a character that the interior's own script has just placed (Andrei, Laska, Spi4ka), on the same days as the others.
    /// ENG-77.</summary>
    internal static void BindPlaced(string directory, RoomScriptServices services, RoomScriptServices.Bindings bindings, QuestActor actor, Node3D figure)
    {
        if (services.Host.Clock.Day != 1 && !SaysTheSame(services) || bindings.Room.Find(actor.Name) != null) return;
        using var actors = VfsArchive.Open(Path.Combine(directory, "Actors.vfs"), useCp1251: true);
        SceneObject character = SceneObjectReader.ReadCharacter(actors, actor.Name, actor.Extras!);
        figure.AddChild(BindCharacter(services, bindings, character, Imported.Objects[actor.ScriptName!], figure, Vector3.Zero));
    }

    // Starts the character's script on its figure and returns the area the use key finds, at its feet.
    private static Area3D BindCharacter(RoomScriptServices services, RoomScriptServices.Bindings bindings, SceneObject character,
        Func<ScriptHost, ObjectNatives, ObjectScript> create, Node3D? figure, Vector3 feet)
    {
        ObjectNatives item = bindings.Room.Add(character);
        // The script's PlayAnimation/WaitForAnimEnd/HasAnimation requests drive the drawn model (ENG-38c routing).
        // Bind before Entry: the idle loop starts there.
        if (figure != null && CharacterAnimation.Player(figure) != null) CharacterAnimation.Bind(item.Animation, item.Name, figure);
        StartScript(services, bindings, item, create);
        var area = new Area3D { CollisionLayer = ConversationLayer, CollisionMask = 0, Position = feet + Vector3.Up * 0.85f };
        area.SetMeta(RoomBuilder.ActorMeta, item.Name);
        area.AddChild(new CollisionShape3D { Shape = new CapsuleShape3D { Height = 1.7f, Radius = 0.3f } });
        area.AddChild(new PersonBody());
        return area;
    }

    private static void StartScript(RoomScriptServices services, RoomScriptServices.Bindings bindings, ObjectNatives item,
        Func<ScriptHost, ObjectNatives, ObjectScript> create)
    {
        ObjectScript script = create(services.Host, item);
        item.Script = script;
        script.Entry();
        bindings.Scripts.Add(item.Name, script);
    }
}
#endif
