using System.Numerics;
using OpenPathologic.Formats.Scenes;

namespace OpenPathologic.Runtime.Tests;

internal static class QuestCitizenTests
{
    internal static void Sounds()
    {
        var host = new ScriptHost(GameClock.NewGame(), _ => { });
        var world = new WorldStart(new WorldDefinition("w.bin", new Dictionary<string, string>()), _ => [], host.Trace);
        var plays = new List<(string Key, string File, Vector3 Position)>();
        var factories = new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>
        {
            ["icitizen_test.bin"] = (_, natives) =>
            {
                object?[] probe = [null, "attack1"];
                if (!natives.TrySoundCall("IsExisting3DSound", probe) || probe[0] is not true)
                    throw new InvalidOperationException("Missing attack key.");
                probe[1] = "attack2";
                if (!natives.TrySoundCall("Is3DSoundLoaded", probe) || probe[0] is not false)
                    throw new InvalidOperationException("Unexpected second voice.");
                natives.TrySoundCall("Speak", ["attack1"]);
                natives.TrySoundCall("PlayGlobalSound", ["fdie", Vector3.UnitY]);
                natives.TrySoundCall("PlayGlobalSound", ["missing", Vector3.Zero]);
                return new QuestScript(() => { });
            }
        };
        var quests = new QuestWorld(world, host, factories, _ => null, () => [], host.Trace)
        {
            CitizenSoundFile = (extras, key) => (extras, key) switch
            {
                ("e.xml", "attack1") => "voice.ogg",
                ("e.xml", "fdie") => "fall.ogg",
                _ => null
            },
            PlayCitizenSound = (_, key, file, position) => plays.Add((key, file, position))
        };
        var actor = new ScenePlacedActor("test", "e.xml", "icitizen_test.bin", Vector3.UnitX, Vector3.UnitZ);
        quests.BindCitizens([new("a", "one", actor)]);
        quests.PlaceCitizens("a");
        if (!plays.SequenceEqual([("attack1", "voice.ogg", Vector3.UnitX), ("fdie", "fall.ogg", Vector3.UnitX + Vector3.UnitY)]))
            throw new InvalidOperationException("Unexpected citizen sound or position.");
    }

    internal static void BonfireLoop()
    {
        var host = new ScriptHost(GameClock.NewGame(), _ => { });
        var world = new WorldStart(new WorldDefinition("w.bin", new Dictionary<string, string>()), _ => [], host.Trace);
        var factories = new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>
        {
            ["lights.bin"] = (_, natives) =>
            {
                natives.Call("AddActorByType", [null, "scripted", WorldStart.OutdoorScene, Vector3.One, Vector3.UnitZ, "f.xml"]);
                return new QuestScript(() => { });
            }
        };
        var quests = new QuestWorld(world, host, factories, extras => extras == "f.xml" ? "bonfire.bin" : null, () => [], host.Trace);
        ActorLoop? shown = null;
        quests.ActorAdded += actor => shown ??= actor.Loop;
        quests.BindCitizens([new("a", "one", new ScenePlacedActor("test", "e.xml", "lights.bin", Vector3.UnitX, Vector3.UnitZ))]);
        quests.PlaceCitizens("a");
        // The host places the node on this event, so the loop must be known by then.
        if (shown != new ActorLoop("fire_loop", new Vector3(0, 10, 0)) || quests.MissingScripts.Count != 0)
            throw new InvalidOperationException("The bonfire does not ask for its sound.");
    }

    internal static void TimeEvents()
    {
        var clock = GameClock.NewGame();
        var host = new ScriptHost(clock, _ => { });
        var world = new WorldStart(new WorldDefinition("w.bin", new Dictionary<string, string>()), _ => [], host.Trace);
        var log = new List<string>();
        var factories = new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>
        {
            ["a.bin"] = (_, n) => new QuestScript(() => n.SetTimeEvent(0, 24), Dispatch: (group, id, args) =>
            {
                if (group != 2 || id != 9 || args is not [0, 24f] || clock.Elapsed != TimeSpan.FromHours(24)) return false;
                log.Add(n.Actor.Name);
                n.Call("RemoveActor", [n.Actor.Handle]);
                return true;
            }, EntryGroup: 2)
        };
        world.Quests = new QuestWorld(world, host, factories, _ => null, () => [], host.Trace);
        host.Run(new SceneScript(() => host.SetTimeEvent(0, 24), (id, hours) =>
        {
            if (!world.Quests.DispatchTimeEvent(id, hours) && id == 0) log.Add("world");
        }));
        foreach (string actor in new[] { "first", "second" })
            world.Call("AddBlankActor", [null, "outdoor", actor, "a.bin"]);
        host.Advance(TimeSpan.FromHours(17));
        if (log.Count != 0) throw new InvalidOperationException("Early callback.");
        host.Advance(TimeSpan.FromHours(2));
        if (!log.SequenceEqual(["world", "first", "second"]) || world.Quests.Actors.Any(a => !a.IsRemoved))
            throw new InvalidOperationException("Lost or misrouted simultaneous callbacks.");
    }

    internal static void Witnesses()
    {
        var host = new ScriptHost(GameClock.NewGame(), _ => { });
        var world = new WorldStart(new WorldDefinition("w.bin", new Dictionary<string, string>()), _ => [], host.Trace);
        var inventory = new Inventory(ItemCatalog.Parse(InventoryTests.ItemsXml), new PlayerState(), []);
        world.Inventory = inventory;
        var received = new List<string>();
        var factories = new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>
        {
            ["icitizen_test.bin"] = (_, n) => new QuestScript(() => { }, Dispatch: (group, id, args) =>
            {
                if (group != 3 || id != 40 || !Equals(args.Single(), world.FindActor("player"))) return false;
                received.Add(n.Actor.Scene + n.Actor.Point);
                return true;
            }, EntryGroup: 3)
        };
        var quests = new QuestWorld(world, host, factories, _ => null, () => [], host.Trace);
        world.PlayerScene = "a";
        var actor = new ScenePlacedActor("same", "e.xml", "icitizen_test.bin", Vector3.Zero, Vector3.UnitZ);
        quests.BindCitizens([new("a", "one", actor), new("a", "two", actor), new("b", "one", actor)]);
        quests.PlaceCitizens("b");
        var stock = inventory.Container("a", "box", [new ItemRoll("bread", 1, 1)]);
        quests.PlaceCitizens("A");
        if (quests.Actors.Count != 3 || stock.Open([])!.IsWitnessed) throw new InvalidOperationException("Missing sight query.");
        quests.CanSeePlayer = a => a.Point == "one";
        var theft = stock.Open(["owner"]);
        stock.TakeAll();
        if (theft?.Witnesses is not ["owner", "same"] || stock.Open([]) != null || !received.SequenceEqual(["aone"]))
            throw new InvalidOperationException("Unexpected theft delivery.");
    }
}
