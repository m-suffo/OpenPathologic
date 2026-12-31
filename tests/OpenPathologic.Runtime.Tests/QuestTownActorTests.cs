using System.Numerics;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Scenes;

namespace OpenPathologic.Runtime.Tests;

// ENG-33 D1-AC: the actors the day-1 quests place beside the fire and in the guardhouse answer the eye-height query
// their dialogue scripts make before the camera moves. Synthetic actors with the names of the placed ones.
internal static class QuestTownActorTests
{
    internal static void EyeHeights()
    {
        var host = new ScriptHost(new GameClock(), _ => { });
        var world = new WorldStart(new WorldDefinition("w.bin", new Dictionary<string, string>()), _ => [], host.Trace);
        var bound = new List<QuestNatives>();
        var factories = new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>
        {
            ["a.bin"] = (_, n) =>
            {
                bound.Add(n);
                return new QuestScript(() => { });
            }
        };
        var quests = new QuestWorld(world, host, factories, _ => null, () => [], host.Trace);
        world.Quests = quests;
        string[] names = ["pers_morlok", "pers_worker", "pers_gorbun", "pers_salesman", "pers_unlisted"];
        foreach (string name in names) world.Call("AddBlankActor", [null, "outdoor", name, "a.bin"]);
        float[] expected = [140f, 158f, 145f, 155f];
        for (int i = 0; i < expected.Length; i++)
        {
            object?[] height = [null];
            bound[i].Call("GetEyesHeight", height);
            if (height[0] is not float value || value != expected[i]) throw new InvalidOperationException($"Eye height of {names[i]}.");
        }
        try { bound[4].Call("GetEyesHeight", [null]); }
        catch (UnsupportedFormatException) { return; }
        throw new InvalidOperationException("An unlisted actor has no eye height.");
    }

    // ENG-41g: the street citizens' models answer the eye height their use handler queries (actor_heights.xml, same keys as the model).
    internal static void StreetEyeHeights()
    {
        var host = new ScriptHost(new GameClock(), _ => { });
        var world = new WorldStart(new WorldDefinition("w.bin", new Dictionary<string, string>()), _ => [], host.Trace);
        var bound = new List<QuestNatives>();
        var factories = new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>
        {
            ["a.bin"] = (_, n) =>
            {
                bound.Add(n);
                return new QuestScript(() => { });
            }
        };
        var quests = new QuestWorld(world, host, factories, _ => null, () => [], host.Trace);
        world.Quests = quests;
        (string Name, float Height)[] citizens =
        [
            ("pers_alkash", 162), ("pers_boy", 129), ("pers_dog", 50), ("pers_dohodyaga", 162), ("pers_girl", 141), ("pers_littleboy", 110),
            ("pers_littlegirl", 101), ("pers_nudegirl", 155), ("pers_unosha", 164), ("pers_wasted_girl", 156), ("pers_wasted_male", 169), ("pers_woman", 160)
        ];
        foreach ((string name, _) in citizens) world.Call("AddBlankActor", [null, "outdoor", name, "a.bin"]);
        for (int i = 0; i < citizens.Length; i++)
        {
            object?[] height = [null];
            bound[i].Call("GetEyesHeight", height);
            if (height[0] is not float value || value != citizens[i].Height) throw new InvalidOperationException($"Eye height of {citizens[i].Name}.");
        }
    }

    // ENG-33 D1-AD: IsLoaded is true for every live actor, except one that was told "cleanup" while the player is in another
    // scene: it answers false, so its own cleanup handler removes it.
    internal static void IsLoadedAfterCleanup()
    {
        var host = new ScriptHost(new GameClock(), _ => { });
        var world = new WorldStart(new WorldDefinition("w.bin", new Dictionary<string, string>()), _ => [], host.Trace);
        var bound = new Dictionary<string, QuestNatives>();
        var factories = new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>
        {
            ["a.bin"] = (_, n) =>
            {
                bound[n.Actor.Name] = n;
                return new QuestScript(() => { }, Receive: text =>
                {
                    object?[] loaded = [null];
                    n.Call("IsLoaded", loaded);
                    if (text == "cleanup" && loaded[0] is false) n.Call("RemoveActor", [n.Actor.Handle]);
                });
            }
        };
        var quests = new QuestWorld(world, host, factories, _ => null, () => [], host.Trace);
        world.Quests = quests;
        world.PlayerScene = "room";
        foreach (string name in new[] { "kept", "gone", "here" }) world.Call("AddBlankActor", [null, name == "here" ? "room" : "outdoor", name, "a.bin"]);
        quests.Send("kept", "other");
        if (IsLoaded("kept") != true) throw new InvalidOperationException("An actor that was not cleaned up is loaded.");
        quests.Send("here", "cleanup");
        if (quests.Find("here") == null || IsLoaded("here") != true) throw new InvalidOperationException("The player's scene is loaded.");
        int handle = quests.Find("gone")!.Handle;
        quests.Send("gone", "cleanup");
        if (quests.Get(handle) != null) throw new InvalidOperationException("A cleaned-up actor of another scene is not loaded.");

        bool? IsLoaded(string name)
        {
            object?[] loaded = [null];
            bound[name].Call("IsLoaded", loaded);
            return loaded[0] as bool?;
        }
    }

    // Two actors can share a name (the tutorial masks at the gate and the pair place_masks adds): scripts reach the later one.
    internal static void FindPrefersTheNewest()
    {
        var host = new ScriptHost(new GameClock(), _ => { });
        var world = new WorldStart(new WorldDefinition("w.bin", new Dictionary<string, string>()), _ => [], host.Trace);
        var bound = new List<QuestNatives>();
        var factories = new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>
        {
            ["a.bin"] = (_, n) =>
            {
                bound.Add(n);
                return new QuestScript(() => { });
            }
        };
        var quests = new QuestWorld(world, host, factories, _ => null, () => [], host.Trace);
        world.Quests = quests;
        world.Call("AddBlankActor", [null, "outdoor", "mask", "a.bin"]);
        world.Call("AddBlankActor", [null, "outdoor", "mask", "a.bin"]);
        QuestActor[] both = [.. quests.Actors.Where(a => a.Name == "mask")];
        if (both.Length != 2 || quests.Find("mask") != both[1]) throw new InvalidOperationException("Find did not return the newer actor.");
        bound[1].Call("RemoveActor", [both[1].Handle]);
        if (quests.Find("mask") != both[0]) throw new InvalidOperationException("Find did not fall back to the older actor.");
    }

    // Seen in a playtest: the tutorial masks wait for handler 6 after their own cleanup. It is sent once when the player is in
    // another scene, not while the player is in the actor's scene, and again after a return.
    internal static void TutorialMasksUnload()
    {
        var host = new ScriptHost(new GameClock(), _ => { });
        var world = new WorldStart(new WorldDefinition("w.bin", new Dictionary<string, string>()), _ => [], host.Trace);
        int unloads = 0;
        var factories = new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>
        {
            ["tutorial_mask1.bin"] = (_, _) => new QuestScript(() => { }, Dispatch: (group, id, _) =>
            {
                if (group != 0 || id != 6) return false;
                unloads++;
                return true;
            }, EntryGroup: 0),
            ["other.bin"] = (_, _) => new QuestScript(() => { }, Dispatch: (_, _, _) => throw new InvalidOperationException("Not a mask."))
        };
        var quests = new QuestWorld(world, host, factories, _ => null, () => [], host.Trace);
        world.Quests = quests;
        world.PlayerScene = "outdoor";
        world.Call("AddBlankActor", [null, "outdoor", "mask", "tutorial_mask1.bin"]);
        world.Call("AddBlankActor", [null, "outdoor", "other", "other.bin"]);
        quests.Advance(0);
        if (unloads != 0) throw new InvalidOperationException("Unloaded while the player is in the actor's scene.");
        world.PlayerScene = "house";
        quests.Advance(0);
        quests.Advance(0);
        if (unloads != 1) throw new InvalidOperationException($"Expected one unload, got {unloads}.");
        world.PlayerScene = "outdoor";
        quests.Advance(0);
        world.PlayerScene = "house";
        quests.Advance(0);
        if (unloads != 2) throw new InvalidOperationException($"Expected a second unload after a return, got {unloads}.");
    }

    // ENG-113: he is placed while the player is in a house, waits for them in the town and is gone once they enter another house.
    internal static void RunnerUnloads()
    {
        var host = new ScriptHost(new GameClock(), _ => { });
        var world = new WorldStart(new WorldDefinition("w.bin", new Dictionary<string, string>()), _ => [], host.Trace);
        var factories = new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>
        {
            [Combat.RunnerScript] = (_, natives) => new QuestScript(() => { }, Dispatch: (group, id, _) =>
            {
                if (group != -1 || id != 6) return false;
                natives.Call("RemoveActor", [natives.Actor.Handle]);
                return true;
            }, EntryGroup: 1)
        };
        var quests = new QuestWorld(world, host, factories, _ => null, () => [], host.Trace);
        world.Quests = quests;
        world.PlayerScene = "first house";
        world.Call("AddBlankActor", [null, "outdoor", "runner", Combat.RunnerScript]);
        QuestActor runner = quests.Find("runner")!;
        quests.Advance(1);
        world.PlayerScene = "outdoor";
        quests.Advance(1);
        if (runner.IsRemoved) throw new InvalidOperationException("The runner left before the player.");
        world.PlayerScene = "second house";
        quests.Advance(1);
        if (!runner.IsRemoved) throw new InvalidOperationException("The runner still waits outside.");
    }

    // ENG-102: the pair at the gate leaves for the pair of the quest, and the figures at the fire leave once their scene cannot play.
    internal static void LeftoversLeaveUnseen()
    {
        var host = new ScriptHost(new GameClock(), _ => { });
        var world = new WorldStart(new WorldDefinition("w.bin", new Dictionary<string, string>()), _ => [], host.Trace);
        string[] scripts = ["tutorial_mask1.bin", "light.bin", "quest_d1_01_birdmask.bin", "trigger.bin", "play.bin"];
        QuestNatives? natives = null;
        var factories = scripts.ToDictionary(name => name, _ => (Func<ScriptHost, QuestNatives, QuestScript>)((_, own) =>
        {
            natives = own;
            return new QuestScript(() => { });
        }));
        var quests = new QuestWorld(world, host, factories, _ => null, () => [], host.Trace);
        world.Quests = quests;
        QuestActor mask = Add("pers_birdmask", scripts[0]), light = Add("tutorial_light_1", scripts[1]);
        QuestActor trigger = Add("d1q01_trigger", scripts[3]), figure = Add("cs_d1q01_morlok", scripts[4]);
        Visit("house");
        if (mask.IsRemoved || light.IsRemoved || figure.IsRemoved) throw new InvalidOperationException("Somebody left before their time.");
        Visit("outdoor");
        QuestActor other = Add("pers_birdmask", scripts[2]);
        natives!.Call("RemoveActor", [trigger.Handle]);
        quests.Advance(0);
        if (!trigger.IsRemoved || mask.IsRemoved || figure.IsRemoved) throw new InvalidOperationException("Somebody left in front of the player.");
        Visit("house");
        if (!mask.IsRemoved || !light.IsRemoved || !figure.IsRemoved || other.IsRemoved) throw new InvalidOperationException("The wrong ones stayed.");

        QuestActor Add(string name, string script)
        {
            world.Call("AddBlankActor", [null, "outdoor", name, script]);
            return quests.Actors[^1];
        }

        void Visit(string scene)
        {
            world.PlayerScene = scene;
            quests.Advance(0);
        }
    }

    // ENG-47a: a quest that removes a figure the player may see only marks it; the figure goes once it is far and out of view.
    internal static void RemovalWaitsForUnload()
    {
        var host = new ScriptHost(new GameClock(), _ => { });
        var world = new WorldStart(new WorldDefinition("w.bin", new Dictionary<string, string>()), _ => [], host.Trace);
        QuestNatives? quest = null;
        var factories = new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>
        {
            ["quest.bin"] = (_, n) =>
            {
                quest = n;
                return new QuestScript(() => { });
            },
            ["mask.bin"] = (_, _) => new QuestScript(() => { })
        };
        var quests = new QuestWorld(world, host, factories, _ => "mask.bin", () => [], host.Trace);
        world.Quests = quests;
        world.PlayerScene = "outdoor";
        world.Call("AddBlankActor", [null, "outdoor", "quest", "quest.bin"]);
        quest!.Method("AddStationaryActor", "outdoor", [null, Vector3.Zero, Vector3.UnitZ, "mask", "mask.xml"]);
        QuestActor mask = quests.Find("mask")!;
        bool seen = true;
        quests.IsInView = _ => seen;
        quests.PlayerPosition = Vector3.UnitX * 300;
        quest.Method("Remove", mask.Handle, []);
        quests.Advance(1);
        Require(mask is { IsLeaving: true, IsRemoved: false }, "removed in the player's face");
        seen = false;
        quests.Advance(1);
        Require(!mask.IsRemoved, "removed beside the player");
        quests.PlayerPosition = Vector3.UnitX * 4000;
        seen = true;
        quests.Advance(1);
        Require(!mask.IsRemoved, "removed in sight");
        seen = false;
        quests.Advance(1);
        Require(mask.IsRemoved, "kept out of sight");

        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }

    // The actor shares the host clock but never calls the world's handler with its own event ID.
    internal static void SceneDeclaredActors()
    {
        var host = new ScriptHost(new GameClock(), _ => { });
        var world = new WorldStart(new WorldDefinition("w.bin", new Dictionary<string, string>()), _ => [], host.Trace);
        QuestNatives? bound = null;
        var factories = new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>
        {
            ["a.bin"] = (_, n) =>
            {
                bound = n;
                return new QuestScript(() => n.SetTimeEvent(0, 24f));
            }
        };

        var quests = new QuestWorld(world, host, factories, _ => null, () => [], host.Trace);
        world.Quests = quests;
        host.Run(new SceneScript(() => { }, (id, hours) =>
        {
            if (!quests.DispatchTimeEvent(id, hours)) throw new InvalidOperationException("Unexpected world callback.");
        }));
        var declared = new[] { new ScenePlacedActor("corpse", "corpse.xml", "a.bin", new System.Numerics.Vector3(1, 2, 3), System.Numerics.Vector3.UnitZ) };
        if (quests.AddSceneActors(declared) != 1 || quests.Find("corpse") is not { IsScripted: true, Kind: QuestActorKind.Placed } actor ||
            actor.Position != new System.Numerics.Vector3(1, 2, 3) || actor.Scene != WorldStart.OutdoorScene)
            throw new InvalidOperationException("The declared actor was not placed with its script.");
        if (host.PendingEventCount != 1) throw new InvalidOperationException("Missing actor time event.");
        bound!.Call("RemoveActor", [actor.Handle]);
        host.Advance(TimeSpan.FromHours(25));
        if (quests.AddSceneActors(declared) != 0 || quests.Actors.Count != 1)
            throw new InvalidOperationException("A declared actor is added once, even after it was removed.");
    }

    // ENG-41y: the world start routine for the Termite Mound guards (GetLocator, then AddStationaryActor) on the outdoor scene.
    internal static void WorldStartGuards()
    {
        var trace = new List<string>();
        var host = new ScriptHost(new GameClock(), trace.Add);
        var world = new WorldStart(new WorldDefinition("w.bin", new Dictionary<string, string>()), _ => [], trace.Add);
        var points = new List<ScenePoint>
        {
            new("pt_guard_term1", new System.Numerics.Vector3(1, 2, 3), System.Numerics.Vector3.UnitX),
            new("pt_guard_term2", new System.Numerics.Vector3(4, 5, 6), System.Numerics.Vector3.UnitZ)
        };
        var factories = new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>();
        world.Quests = new QuestWorld(world, host, factories, _ => null, () => points, trace.Add);
        for (int n = 1; n <= 3; n++)
        {
            object?[] scene = [null];
            world.Call("GetMainOutdoorScene", scene);
            object?[] found = ["pt_guard_term" + n, null];
            world.Method("GetLocator", scene[0], found);
            ScenePoint? point = WorldStart.FindLocator(points, "pt_guard_term" + n);
            if (found[1] is not bool exists || exists != (point != null)) throw new InvalidOperationException($"Locator of term{n}.");
            if (point == null) continue;
            object?[] add = [null, point.Position, point.Direction, "term" + n, "pers_patrool"];
            world.Method("AddStationaryActor", scene[0], add);
            if (add[0] is not int) throw new InvalidOperationException($"Handle of term{n}.");
        }
        var guards = world.Quests.Actors.Where(a => a.Kind == QuestActorKind.Stationary).ToList();
        if (guards.Count != 2 || world.Quests.Find("term3") != null)
            throw new InvalidOperationException("Expected two stationary guards and none for term3.");
        if (world.Quests.Find("term1") is not { Extras: "pers_patrool" } first || first.Position != points[0].Position ||
            first.Direction != points[0].Direction || world.Quests.Find("term2") is not { Extras: "pers_patrool" } second ||
            second.Position != points[1].Position || second.Scene != WorldStart.OutdoorScene)
            throw new InvalidOperationException("The guards were not placed at their points.");
        if (!trace.Contains("GetLocator pt_guard_term1 found=True") || !trace.Contains("GetLocator pt_guard_term2 found=True") ||
            !trace.Contains("GetLocator pt_guard_term3 found=False"))
            throw new InvalidOperationException("Missing locator trace lines.");
    }

    // ENG-109: R8829 of the world start puts bread or milk on the graves whose slot reads as none; the script of the thing gives it.
    internal static void GraveFood()
    {
        var (world, slots, inventory) = Start("bread");
        Fill(world, slots, "milk");
        QuestActor bread = world.Quests!.Actors.Single();
        Check(bread is { Extras: "item_bread_stat.xml", CanUse: true } && world.Quests.IsObjectEnabled(bread.Handle));
        string untouched = Dump(world);

        // A new start that drew milk under the same handle gets the saved bread.
        var (other, _, _) = Start("milk");
        Check(other.Quests!.Actors.Single().Handle == bread.Handle);
        Load(untouched, other);
        Check(other.Quests.Actors.Single(a => !a.IsRemoved) is { Extras: "item_bread_stat.xml", CanUse: true } same && same.Handle == bread.Handle);

        Check(world.Quests.Use(bread.Handle, world.FindActor("player")) && inventory.Count("bread") == 1 && bread.IsRemoved);
        Check(!world.Quests.Use(bread.Handle, world.FindActor("player")));
        string taken = Dump(world);
        var (after, _, _) = Start("bread");
        Load(taken, after);
        Check(after.Quests!.Actors.All(a => a.IsRemoved));

        // A save without any trace of it keeps what the start placed.
        var (old, _, _) = Start("milk");
        System.Text.Json.Nodes.JsonNode earlier = System.Text.Json.Nodes.JsonNode.Parse(untouched)!;
        earlier["Quests"]!["Actors"] = new System.Text.Json.Nodes.JsonArray();
        Load(earlier.ToJsonString(), old);
        Check(old.Quests!.Actors.Single() is { IsRemoved: false, Extras: "item_milk_stat.xml" });

        // The emptied slot is filled again, once.
        Fill(world, slots, "milk");
        Fill(world, slots, "bread");
        Check(world.Quests.Actors.Single(a => !a.IsRemoved).Extras == "item_milk_stat.xml");

        // The draw of a plant can give no name.
        Check(!WorldStart.Truth("") && WorldStart.Truth("grass_savyur"));

        // Another thing of the same call has no script of its own and stays a mark.
        object?[] fog = [null, Vector3.One, Vector3.UnitX, "scripted", "fog_stat.xml"];
        world.Method("AddStationaryActorByType", WorldStart.OutdoorScene, fog);
        Check(fog[0] is int mark && world.Quests.Get(mark) == null);

        static SaveParts Parts(WorldStart world) => new(world.Quests!.Host, null, world, world.Inventory!.State, new PlayerGear(30), []);

        static string Dump(WorldStart world) => SaveGame.Capture(Parts(world), new SaveLocation("outdoor", Vector3.Zero, 0, 0)).ToJson();

        static void Load(string json, WorldStart world) => SaveGame.FromJson(json).Restore(Parts(world));

        static (WorldStart, WorldVector, Inventory) Start(string item)
        {
            var host = new ScriptHost(new GameClock(), _ => { });
            var world = new WorldStart(new WorldDefinition("w.bin", new Dictionary<string, string>()), _ => [], _ => { });
            var scripts = new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>
            {
                ["actor_item_stat.bin"] = (_, n) => new QuestScript(() =>
                {
                    object?[] found = ["object", null];
                    n.Call("FindGeometry", found);
                    n.Method("Enable", found[1], [true]);
                }, Use: user =>
                {
                    object?[] name = ["Item", ""], made = [null], scene = [null], self = [null];
                    n.Call("GetProperty", name);
                    n.Call("CreateInvItem", made);
                    n.Method("SetItemName", made[0], [name[1]]);
                    n.Method("AddItem", user, [false, made[0], 0, 1]);
                    n.Call("GetScene", scene);
                    n.Call("self", self);
                    n.Method("RemoveStationaryActor", scene[0], [self[0]]);
                    n.Call("RemoveActor", self);
                })
            };
            world.Quests = new QuestWorld(world, host, scripts, extras => extras.StartsWith("item_", StringComparison.Ordinal) ? "actor_item_stat.bin" : null, () => [], _ => { })
            {
                PropertiesOf = extras => new Dictionary<string, object> { ["Item"] = extras["item_".Length..^"_stat.xml".Length] }
            };
            var inventory = new Inventory(ItemCatalog.Parse(InventoryTests.ItemsXml),
                PlayerState.FromExtras("<Extras><Properties><money type=\"int\">1</money></Properties></Extras>"), []);
            world.Inventory = inventory;
            var slots = new WorldVector("Object");
            slots.Resize(1);
            Fill(world, slots, item);
            return (world, slots, inventory);
        }

        static void Fill(WorldStart world, WorldVector slots, string item)
        {
            object?[] slot = [null, 0];
            world.Method("get", slots, slot);
            if (WorldStart.Truth(slot[0])) return;
            object?[] add = [null, new Vector3(1, 2, 3), Vector3.UnitX, "scripted", $"item_{item}_stat.xml"];
            world.Method("AddStationaryActorByType", WorldStart.OutdoorScene, add);
            world.Method("set", slots, [0, add[0]]);
        }

        static void Check(bool condition, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
        {
            if (!condition) throw new InvalidOperationException($"Grave food, line {line}.");
        }
    }
}
