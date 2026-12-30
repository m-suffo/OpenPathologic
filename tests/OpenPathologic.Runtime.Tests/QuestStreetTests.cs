using System.Numerics;
using OpenPathologic.Formats.Scenes;

namespace OpenPathologic.Runtime.Tests;

// ENG-41a: the world script's region table and the street population built from it. Synthetic fixtures only.
internal static class QuestStreetTests
{
    private static (WorldStart World, QuestWorld Quests, ScriptHost Host, List<string> Log) Make(int cap = 0)
    {
        var host = new ScriptHost(GameClock.NewGame(), _ => { });
        var world = new WorldStart(new WorldDefinition("w.bin", new Dictionary<string, string>()), _ => [], host.Trace);
        var log = new List<string>();
        var factories = new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>
        {
            ["citizen_test.bin"] = (_, n) => new QuestScript(() => log.Add("start " + n.Actor.Region))
        };
        var quests = new QuestWorld(world, host, factories, extras => extras == "t.xml" ? "citizen_test.bin" : null, () => [], host.Trace);
        world.Quests = quests;
        return (world, quests, host, log);
    }

    internal static void RegionTable()
    {
        var (world, _, _, _) = Make();
        world.Method("SetRegionActorCount", WorldStart.OutdoorScene, [2, "pers_t", "t.xml", 3]);
        world.Method("SetRegionActorCount", WorldStart.OutdoorScene, [2, "pers_u", "u.xml", 1, 4, 5]);
        world.Method("SetRegionActorCountByType", WorldStart.OutdoorScene, [2, "fog", "fog.xml", 1]);
        if (world.Regions[2].Count != 3 || world.Regions[2][0] is not { Name: "pers_t", Count: 3, ByType: false } ||
            world.Regions[2][1].Extra is not [4, 5] || !world.Regions[2][2].ByType)
            throw new InvalidOperationException("The region requests were not kept in order.");
        int version = world.RegionVersion;
        world.Method("RemoveAllRegionActors", WorldStart.OutdoorScene, [2]);
        if (world.Regions.ContainsKey(2) || world.RegionVersion == version)
            throw new InvalidOperationException("RemoveAllRegionActors did not clear the region.");
    }

    internal static void Population()
    {
        var (world, quests, host, log) = Make();
        Vector3[] spots = [.. Enumerable.Range(0, 20).Select(i => new Vector3(i * 100, 0, 0))];
        quests.Streets = new StreetMap([new StreetRegion(0, new Vector3(1000, 0, 0), 1000, spots), new StreetRegion(1, new Vector3(90000, 0, 0), 1000, spots)]);
        world.Method("SetRegionActorCount", WorldStart.OutdoorScene, [0, "pers_t", "t.xml", 3]);
        world.Method("SetRegionActorCount", WorldStart.OutdoorScene, [1, "pers_t", "t.xml", 3]);
        world.Method("SetRegionActorCount", WorldStart.OutdoorScene, [0, "pers_none", "none.xml", 2]);
        quests.PlayerPosition = new Vector3(0, 0, 3000);
        // Not in the town: nobody.
        world.PlayerScene = "house.isc";
        quests.Advance(1);
        if (quests.StreetActors.Any()) throw new InvalidOperationException("Citizens appeared while the player was indoors.");
        world.PlayerScene = WorldStart.OutdoorScene;
        quests.Advance(0.1);
        if (quests.StreetActors.Count() != QuestWorld.StreetSpawnsPerStep) throw new InvalidOperationException($"Spawns are not paced: {quests.StreetActors.Count()}.");
        for (int i = 0; i < 5; i++) quests.Advance(0.1);
        // Only the near region, only scripted kinds, never more than the table.
        if (quests.StreetActors.Count() != 3 || quests.StreetActors.Any(a => a.Region != 0 || a.Name != "pers_t" || !a.IsAmbient))
            throw new InvalidOperationException("Wrong street population.");
        if (log.Count != 3) throw new InvalidOperationException("Citizen scripts did not start.");
        if (quests.Requests.Any(r => r.Contains("pers_t", StringComparison.Ordinal)))
            throw new InvalidOperationException("A citizen filled the request log.");
        // In a town already full nobody appears in sight: one more waits until the player looks away.
        bool isLooking = true;
        quests.IsPlaceInView = _ => isLooking;
        world.Method("SetRegionActorCount", WorldStart.OutdoorScene, [0, "pers_t", "t.xml", 1]);
        int before = quests.StreetActors.Count();
        for (int i = 0; i < 3; i++) quests.Advance(1);
        if (quests.StreetActors.Count() != before) throw new InvalidOperationException("Somebody appeared in sight.");
        isLooking = false;
        for (int i = 0; i < 3; i++) quests.Advance(1);
        if (quests.StreetActors.Count() != before + 1) throw new InvalidOperationException("Nobody appeared out of sight.");
        // The table changes: fewer citizens leave, the farthest first.
        world.Method("RemoveAllRegionActors", WorldStart.OutdoorScene, [0]);
        world.Method("SetRegionActorCount", WorldStart.OutdoorScene, [0, "pers_t", "t.xml", 1]);
        quests.Advance(0.1);
        if (quests.StreetActors.Count() != 1) throw new InvalidOperationException("Surplus citizens stayed.");
        // The player walks away from the district.
        quests.PlayerPosition = new Vector3(0, 0, 90000);
        for (int i = 0; i < 3; i++) quests.Advance(1);
        if (quests.StreetActors.Any(a => a.Region == 0)) throw new InvalidOperationException("A far district kept its citizens.");
        // Indoors again: all gone.
        world.PlayerScene = "house.isc";
        for (int i = 0; i < 3; i++) quests.Advance(1);
        if (quests.StreetActors.Any()) throw new InvalidOperationException("Citizens followed the player indoors.");
        _ = host;
    }

    // ENG-41g: a street citizen is not an indoor resident, so the use key reaches its script's use handler (the dialogue), once and
    // only while no other dialogue is open; an actor that was removed (left the street) cannot be used.
    internal static void Use()
    {
        var host = new ScriptHost(GameClock.NewGame(), _ => { });
        var world = new WorldStart(new WorldDefinition("w.bin", new Dictionary<string, string>()), _ => [], host.Trace);
        var uses = new List<int>();
        var factories = new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>
        {
            ["citizen_test.bin"] = (_, n) => new QuestScript(() => { }, Use: user => uses.Add(user))
        };
        var quests = new QuestWorld(world, host, factories, extras => extras == "t.xml" ? "citizen_test.bin" : null, () => [], host.Trace);
        world.Quests = quests;
        quests.Streets = new StreetMap([new StreetRegion(0, Vector3.Zero, 1000, [Vector3.Zero, new Vector3(50, 0, 0)])]);
        world.Method("SetRegionActorCount", WorldStart.OutdoorScene, [0, "pers_t", "t.xml", 1]);
        world.PlayerScene = WorldStart.OutdoorScene;
        quests.PlayerPosition = new Vector3(0, 0, 3000);
        quests.Advance(0.1);
        QuestActor citizen = quests.StreetActors.Single();
        if (!citizen.CanUse || !quests.Use(citizen.Handle, world.FindActor("player")) || uses.Count != 1 || uses[0] != world.FindActor("player"))
            throw new InvalidOperationException("The street citizen's use handler did not run for the player.");
        world.PlayerScene = "house.isc";
        quests.Advance(1);
        if (quests.Use(citizen.Handle, world.FindActor("player")) || uses.Count != 1)
            throw new InvalidOperationException("A citizen that left the street was used.");
    }

    // ENG-162: the table may ask for nobody while one of them talks to the player: he stays until the talk is over. Two bodies of the same
    // model keep their things apart.
    internal static void TalkAndBodies()
    {
        var host = new ScriptHost(GameClock.NewGame(), _ => { });
        var world = new WorldStart(new WorldDefinition("w.bin", new Dictionary<string, string>()), _ => [], host.Trace);
        object?[] made = [null];
        var factories = new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>
        {
            ["citizen_test.bin"] = (_, n) => new QuestScript(() => { }, Use: _ =>
            {
                n.Call("CreateDialog", made);
                n.Call("DoDialog", [made[0]]);
            }),
            ["body_test.bin"] = (_, n) => new QuestScript(() => { }, Use: _ => n.Call("Barter", [1]))
        };
        var quests = new QuestWorld(world, host, factories, extras => extras == "t.xml" ? "citizen_test.bin" : "body_test.bin", () => [], host.Trace);
        world.Quests = quests;
        world.Inventory = new Inventory(ItemCatalog.Parse(InventoryTests.ItemsXml), new PlayerState(), []) { ExtrasItems = _ => [new ItemAmount("bread", 2)] };
        quests.Streets = new StreetMap([new StreetRegion(0, Vector3.Zero, 1000, [Vector3.Zero, new Vector3(50, 0, 0)])]);
        world.Method("SetRegionActorCount", WorldStart.OutdoorScene, [0, "pers_t", "t.xml", 1]);
        world.Method("SetRegionActorCount", WorldStart.OutdoorScene, [0, "pers_b", "b.xml", 2]);
        world.PlayerScene = WorldStart.OutdoorScene;
        quests.PlayerPosition = new Vector3(0, 0, 3000);
        for (int i = 0; i < 4; i++) quests.Advance(0.1);
        int player = world.FindActor("player");
        var bodies = quests.StreetActors.Where(actor => actor.Name == "pers_b").Select(actor =>
        {
            if (!quests.Use(actor.Handle, player)) throw new InvalidOperationException("A body was not opened.");
            ItemContainer first = quests.TakeLootRequest()!;
            if (!quests.Use(actor.Handle, player) || !ReferenceEquals(quests.TakeLootRequest(), first)) throw new InvalidOperationException("A body was filled again.");
            int found = first.Items.Count;
            first.TakeAll();
            return found;
        }).ToArray();
        if (bodies is not [1, 1]) throw new InvalidOperationException($"Two bodies shared their things: {string.Join(',', bodies)}.");
        QuestActor talker = quests.StreetActors.Single(actor => actor.Name == "pers_t");
        if (!quests.Use(talker.Handle, player) || quests.Speaker != talker.Handle) throw new InvalidOperationException("The talk did not open.");
        world.Method("RemoveAllRegionActors", WorldStart.OutdoorScene, [0]);
        for (int i = 0; i < 4; i++) quests.Advance(1);
        if (!quests.Dialogue.IsOpen || quests.StreetActors.SingleOrDefault() != talker)
            throw new InvalidOperationException("Who talks to the player left the street, or somebody else stayed.");
    }

    // ENG-41s: a street citizen that asked to sense the player is told (handler 1) when he comes near, looks at his eyes with
    // LookAsync "head" and lets go with UnlookAsync; one that did not ask is never told.
    internal static void Sense()
    {
        var host = new ScriptHost(GameClock.NewGame(), _ => { });
        var world = new WorldStart(new WorldDefinition("w.bin", new Dictionary<string, string>()), _ => [], host.Trace);
        var reports = new List<(string Actor, int Who)>();
        var factories = new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>
        {
            ["citizen_test.bin"] = (_, n) => new QuestScript(() => n.Call("SensePlayerOnly", [true]),
                Dispatch: (group, id, args) =>
                {
                    if (group != 0 || args is not [int who]) return false;
                    if (id == 1)
                    {
                        reports.Add((n.Actor.Name, who));
                        n.Call("LookAsync", [who, "head", new Vector3(0, 160, 0)]);
                        return true;
                    }
                    if (id != 2) return false;
                    n.Call("UnlookAsync", ["head"]);
                    return true;
                }),
            ["citizen_deaf.bin"] = (_, n) => new QuestScript(() => { }, Dispatch: (_, _, _) => throw new InvalidOperationException("Reported to a citizen that did not ask."))
        };
        var quests = new QuestWorld(world, host, factories, extras => extras == "t.xml" ? "citizen_test.bin" : "citizen_deaf.bin", () => [], host.Trace);
        world.Quests = quests;
        quests.Streets = new StreetMap([new StreetRegion(0, Vector3.Zero, 1000, [Vector3.Zero, new Vector3(50, 0, 0)])]);
        world.Method("SetRegionActorCount", WorldStart.OutdoorScene, [0, "pers_t", "t.xml", 1]);
        world.Method("SetRegionActorCount", WorldStart.OutdoorScene, [0, "pers_u", "u.xml", 1]);
        world.PlayerScene = WorldStart.OutdoorScene;
        quests.PlayerPosition = new Vector3(0, 0, 3000);
        for (int i = 0; i < 3; i++) quests.Advance(0.1);
        QuestActor citizen = quests.StreetActors.Single(a => a.Name == "pers_t");
        if (quests.StreetActors.Single(a => a.Name == "pers_u").SensesPlayer || !citizen.SensesPlayer || citizen.Look != null || reports.Count != 0)
            throw new InvalidOperationException("A far player was reported or the sense flag was not set.");
        int player = world.FindActor("player");
        quests.PlayerPosition = citizen.Position!.Value + new Vector3(QuestWorld.SenseRadius - 50, 0, 0);
        quests.Advance(0.5);
        if (reports.Count != 1 || reports[0].Who != player || citizen.Look is not { } look || look.Target != player || look.Offset != new Vector3(0, 160, 0))
            throw new InvalidOperationException("A near player was not reported once with a look at his eyes.");
        // The script releases the look. Staying near, even just beyond the radius, sends nothing more; going beyond 1.25 radii and
        // coming back reports again.
        quests.Dispatch(citizen.Handle, 0, 2, player);
        if (citizen.Look != null) throw new InvalidOperationException("UnlookAsync did not release the look.");
        for (int i = 0; i < 16; i++) quests.Advance(0.25);
        quests.PlayerPosition = citizen.Position!.Value + new Vector3(QuestWorld.SenseRadius + 100, 0, 0);
        for (int i = 0; i < 4; i++) quests.Advance(0.25);
        quests.PlayerPosition = citizen.Position!.Value + new Vector3(QuestWorld.SenseRadius - 50, 0, 0);
        for (int i = 0; i < 4; i++) quests.Advance(0.25);
        if (reports.Count != 1) throw new InvalidOperationException("The report repeated while the player stayed near.");
        quests.PlayerPosition = citizen.Position!.Value + new Vector3(QuestWorld.SenseRadius * 1.5f, 0, 0);
        for (int i = 0; i < 4; i++) quests.Advance(0.25);
        if (reports.Count != 1) throw new InvalidOperationException("A player beyond the radius was reported.");
        quests.PlayerPosition = citizen.Position!.Value + new Vector3(QuestWorld.SenseRadius - 50, 0, 0);
        for (int i = 0; i < 4; i++) quests.Advance(0.25);
        if (reports.Count != 2) throw new InvalidOperationException("A player who left and came back was not reported again.");
    }

    internal static void Cap()
    {
        var (world, quests, _, _) = Make();
        Vector3[] spots = [Vector3.Zero, new(50, 0, 0)];
        quests.Streets = new StreetMap([.. Enumerable.Range(0, 5).Select(i => new StreetRegion(i, new Vector3(i * 10, 0, 0), 500, spots))]);
        for (int i = 0; i < 5; i++) world.Method("SetRegionActorCount", WorldStart.OutdoorScene, [i, "pers_t", "t.xml", 20]);
        world.PlayerScene = WorldStart.OutdoorScene;
        quests.PlayerPosition = Vector3.Zero;
        for (int i = 0; i < 100; i++) quests.Advance(0.5);
        if (quests.StreetActors.Count() != QuestWorld.MaxStreetActors)
            throw new InvalidOperationException($"{quests.StreetActors.Count()} citizens against a cap of {QuestWorld.MaxStreetActors}.");
    }
}
