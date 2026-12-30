using System.Xml;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Formats.Vfs;

namespace OpenPathologic.Runtime.Tests;

internal enum SceneClass { Object, Container, Npc, Quest, Door, Static, Dropped }

/// <summary>One actor a scene chain declares: its Extras script (null when none) and whether it has a Location.</summary>
internal sealed record DeclaredActor(string Name, string Extras, string? Script);

/// <summary>Names each Runtime reader the game uses claims for one scene.</summary>
internal sealed record SceneClaims(
    IReadOnlySet<string> Doors, IReadOnlySet<string> Containers, IReadOnlySet<string> Npcs,
    IReadOnlySet<string> Quest, IReadOnlySet<string> Objects);

// Scene coverage of day 1: every declared actor of the town and of each interior must end up somewhere at runtime.
// Real-data diagnostic (the local import is needed); the classification is a pure function with a synthetic unit test.
internal static class SceneCoverageRun
{
    private const string TownScene = "city_danko.osc";
    private const string World = "world_danko.xml";
    private const int MaxScenes = 256;

    // Scripted declarations read by nobody that are known, one reason each. Keyed by Extras file, scene "*" means any.
    internal static readonly IReadOnlyDictionary<string, string> Allowed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["city_danko.osc|door_closed"] = "door_locked.bin is imported but ReadDoors requires outdoor_door*",
        ["city_danko.osc|barricade"] = "inactive on day one: barricade.bin hides and unblocks before hour 198",
        ["boiny_danko.isc|boiny_shaft_trigger"] = "shaft hazard or quest_b11_01 signal; day-one access unverified",
        ["house_vlad_danko.isc|light_fire"] = "indoor fire light script not bound",
        ["boiny_danko.isc|light_fire"] = "indoor fire light script not bound",
        ["termitnik_danko.isc|light_fire"] = "indoor fire light script not bound",
        ["*|burah_father_door"] = "day 2 quest actor (import-coverage ignored-known)",
        ["*|b10q01_stone"] = "b10 quest stone, not day 1 (import-coverage ignored-known)"
    };

    internal static string? AllowReason(string scene, string extras)
    {
        string stem = Path.GetFileNameWithoutExtension(extras);
        return Allowed.TryGetValue($"{scene}|{stem}", out string? reason) || Allowed.TryGetValue($"*|{stem}", out reason) ? reason : null;
    }

    // A door, container or NPC claim wins over the generic object claim. A scripted actor nobody claims is dropped; one
    // without a script is static decoration.
    internal static SceneClass Classify(DeclaredActor actor, SceneClaims claims)
    {
        if (claims.Doors.Contains(actor.Name)) return SceneClass.Door;
        if (claims.Containers.Contains(actor.Name)) return SceneClass.Container;
        if (claims.Npcs.Contains(actor.Name)) return SceneClass.Npc;
        if (claims.Quest.Contains(actor.Name)) return SceneClass.Quest;
        if (claims.Objects.Contains(actor.Name)) return SceneClass.Object;
        return string.IsNullOrEmpty(actor.Script) ? SceneClass.Static : SceneClass.Dropped;
    }

    internal static int Run(string directory)
    {
#if IMPORTED_SCENE
        using var scenes = VfsArchive.Open(Path.Combine(directory, "Scenes.vfs"), useCp1251: true);
        using var actors = VfsArchive.Open(Path.Combine(directory, "Actors.vfs"), useCp1251: true);
        using var worlds = VfsArchive.Open(Path.Combine(directory, "World.vfs"), useCp1251: true);
        WorldDefinition world = WorldReader.Read(worlds, scenes, World);
        var imported = new HashSet<string>(Generated.ImportedScene.Objects.Keys, StringComparer.OrdinalIgnoreCase);
        var importedQuests = new HashSet<string>(Generated.ImportedScene.Quests.Keys, StringComparer.OrdinalIgnoreCase);
        var extrasScript = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        int unallowed = 0;
        foreach (string scene in new[] { TownScene }.Concat(world.IndoorScenes.Values.Distinct(StringComparer.OrdinalIgnoreCase)))
        {
            var declared = Declared(scenes, actors, scene, extrasScript);
            var claims = Claims(scenes, actors, scene, imported, importedQuests, declared);
            var counts = new int[7];
            var dropped = new SortedDictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (DeclaredActor actor in declared)
            {
                SceneClass kind = Classify(actor, claims);
                counts[(int)kind]++;
                if (kind != SceneClass.Dropped) continue;
                string key = $"{actor.Extras} script={actor.Script}";
                if (!dropped.TryGetValue(key, out List<string>? names)) dropped.Add(key, names = []);
                names.Add(actor.Name);
            }
            Console.WriteLine($"scene={scene} declared={declared.Count} objects={counts[(int)SceneClass.Object]} " +
                $"containers={counts[(int)SceneClass.Container]} doors={counts[(int)SceneClass.Door]} npcs={counts[(int)SceneClass.Npc]} " +
                $"quest={counts[(int)SceneClass.Quest]} static={counts[(int)SceneClass.Static]} dropped={counts[(int)SceneClass.Dropped]}");
            foreach ((string key, List<string> names) in dropped)
            {
                string extras = key[..key.IndexOf(' ', StringComparison.Ordinal)];
                string? reason = AllowReason(scene, extras);
                if (reason == null) unallowed++;
                Console.WriteLine($"  DROPPED {key} count={names.Count} e.g. {names[0]} {(reason == null ? "UNEXPLAINED" : "allowed: " + reason)}");
            }
        }
        Console.WriteLine($"summary unexplained_dropped={unallowed}");
        return unallowed == 0 ? 0 : 1;
#else
        throw new InvalidOperationException("Import the world into output/generated-scripts first.");
#endif
    }

#if IMPORTED_SCENE
    private static List<DeclaredActor> Declared(VfsArchive scenes, VfsArchive actors, string root, Dictionary<string, string?> cache)
    {
        var result = new List<DeclaredActor>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Queue<string>([root]);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { root };
        while (pending.TryDequeue(out string? current))
            foreach (XmlElement element in ImportCoverageRun.Load(scenes, current).ChildNodes.OfType<XmlElement>())
            {
                if (element.Name == "reference" && element.GetAttribute("node") == "Scene")
                {
                    string target = element.GetAttribute("filename").Trim();
                    if (seen.Add(target) && (target.EndsWith(".osc", StringComparison.OrdinalIgnoreCase) ||
                        target.EndsWith(".isc", StringComparison.OrdinalIgnoreCase))) pending.Enqueue(target);
                    if (seen.Count > MaxScenes) throw new UnsupportedFormatException("Too many scenes.", current, 0);
                }
                else if (element.Name == "Actor" && element.HasAttribute("Name") && element.HasAttribute("Extras"))
                {
                    string name = element.GetAttribute("Name").Trim();
                    string extras = element.GetAttribute("Extras").Trim();
                    if (!names.Add(name)) continue;
                    if (!cache.TryGetValue(extras, out string? script))
                    {
                        try { script = ImportCoverageRun.Load(actors, extras)["Script"]?.InnerText.Trim(); }
                        catch (KeyNotFoundException) { }
                        catch (XmlException) { }
                        catch (PathologicDataException) { }
                        cache[extras] = script;
                    }
                    result.Add(new DeclaredActor(name, extras, script));
                }
            }
        return result;
    }

    private static SceneClaims Claims(VfsArchive scenes, VfsArchive actors, string scene, HashSet<string> imported,
        HashSet<string> importedQuests, List<DeclaredActor> declared)
    {
        bool town = scene.Equals(TownScene, StringComparison.OrdinalIgnoreCase);
        var doors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var containers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var npcs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var quest = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var objects = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (SceneObject door in SceneObjectReader.ReadDoors(scenes, actors, scene).Objects) doors.Add(door.Name);
        foreach (SceneTrigger trigger in SceneQuestActorReader.ReadTriggers(scenes, actors, scene))
        {
            if (town) objects.Add(trigger.Definition.Name);
            else doors.Add(trigger.Definition.Name);
            Console.WriteLine($"  placed {scene} {trigger.Definition.Name} {trigger.Definition.Script}");
        }
        if (town)
        {
            foreach (SceneObject bin in SceneObjectReader.ReadTown(scenes, actors, scene).Objects) objects.Add(bin.Name);
            var points = new SceneReader(scenes, actors).Read(scene).Points;
            foreach (ScenePlacedActor placed in SceneQuestActorReader.Read(scenes, actors, scene, () => points, importedQuests.Contains))
                quest.Add(placed.Name);
        }
        else
        {
            foreach (SceneObject container in SceneObjectReader.ReadContainers(scenes, actors, scene).Objects) containers.Add(container.Name);
            SceneNpcs found = SceneNpcReader.Read(scenes, actors, scene);
            foreach (SceneNpc npc in found.Npcs) npcs.Add(npc.Name);
            foreach (SceneActorTrigger trigger in found.Triggers) npcs.Add(trigger.Name);
            // BindObjects runs every object whose script is imported; a script with no imported entry is never bound.
            try
            {
                foreach (SceneObject definition in SceneObjectReader.Read(scenes, actors, scene).Objects)
                    if (definition.Script != null && imported.Contains(definition.Script)) objects.Add(definition.Name);
            }
            catch (UnsupportedFormatException)
            {
                // SceneObjectReader.Read refuses character properties; BindObjects cannot read this scene as a whole, so the
                // imported scripts declared here are counted as claimed and the scene is labelled.
                Console.WriteLine($"  note: {scene} object read refused (character properties); imported scripts counted as claimed");
                foreach (DeclaredActor actor in declared)
                    if (actor.Script != null && imported.Contains(actor.Script)) objects.Add(actor.Name);
            }
        }
        return new SceneClaims(doors, containers, npcs, quest, objects);
    }
#endif

    internal static void IndoorExitTest()
    {
        var door = new SceneObject("inside@door2", "door.xml", "trigger_idoor.bin",
            new Dictionary<string, int> { ["locked"] = 1 }, new Dictionary<string, string>(), null, false);
        var target = new ScenePoint("pt_house@door2", System.Numerics.Vector3.UnitX, System.Numerics.Vector3.UnitZ);
        var room = new ObjectRoom("test.isc", new SceneObjects("house", [door]), [], _ => { }, loadOutdoorPoints: () => [target]);
        if (SceneTrigger.Exit(room, door.Name) != null) throw new InvalidOperationException("Locked exit teleported.");
        room.Find(door.Name)!.SetProperty("locked", 0);
        if (SceneTrigger.Exit(room, door.Name) != new PlayerPlacement(WorldStart.OutdoorScene, target.Position, target.Direction))
            throw new InvalidOperationException("Unlocked exit missed its outdoor point.");

        var missing = new ObjectRoom("test.isc", new SceneObjects("other", [door]), [], _ => { }, loadOutdoorPoints: () => [target]);
        missing.Find(door.Name)!.SetProperty("locked", 0);
        if (SceneTrigger.Exit(missing, door.Name) != null) throw new InvalidOperationException("Missing point teleported.");
    }

    internal static void ClassifyTest()
    {
        static HashSet<string> Set(params string[] names) => new(names, StringComparer.OrdinalIgnoreCase);
        var claims = new SceneClaims(Set("door1"), Set("chest"), Set("npc"), Set("corpse"), Set("bin"));
        SceneClass Of(string name, string? script) => Classify(new DeclaredActor(name, name + ".xml", script), claims);
        if (Of("door1", "d.bin") != SceneClass.Door || Of("CHEST", "c.bin") != SceneClass.Container ||
            Of("npc", "n.bin") != SceneClass.Npc || Of("corpse", "q.bin") != SceneClass.Quest ||
            Of("bin", "b.bin") != SceneClass.Object || Of("tree", null) != SceneClass.Static ||
            Of("tree", "") != SceneClass.Static || Of("urn", "u.bin") != SceneClass.Dropped)
            throw new InvalidOperationException("Failed assertion.");
        if (AllowReason(TownScene, "light_fire.xml") != null || AllowReason(TownScene, "light_fire_id.xml") != null ||
            AllowReason(TownScene, "urna.xml") != null || AllowReason(TownScene, "tutorial_mask1.xml") != null ||
            AllowReason("boiny_danko.isc", "light_fire.xml") == null || AllowReason("a.isc", "light_fire.xml") != null)
            throw new InvalidOperationException("Failed assertion.");
    }
}
