using System.Numerics;
using OpenPathologic.Formats.Scenes;

namespace OpenPathologic.Runtime.Tests;

internal static class WorldItemTests
{
    // ENG-105: coins and trinkets on the ground of the town, by the metres walked and the district.
    internal static void Finds()
    {
        const string items = """
            <Items>
              <Item ID="1" Name="Money" MaxStackSize="1000000"><Properties><Category type="int">0</Category></Properties></Item>
              <Item ID="2" Name="flower" MaxStackSize="50"><Properties><Category type="int">3</Category></Properties></Item>
              <Item ID="3" Name="peanut" MaxStackSize="50"><Properties><Category type="int">3</Category></Properties></Item>
              <Item ID="4" Name="hook" MaxStackSize="50"><Properties><Category type="int">3</Category></Properties></Item>
              <Item ID="5" Name="beads" MaxStackSize="50"><Properties><Category type="int">3</Category></Properties></Item>
              <Item ID="6" Name="bracelet" MaxStackSize="50"><Properties><Category type="int">3</Category></Properties></Item>
            </Items>
            """;
        // Twenty kilometres in steps of half a metre are about 300 looks at the ground.
        (int coins, int trinkets, int messages) = Stroll(3, 50, WorldStart.OutdoorScene);
        Check(coins is > 300 and < 1000 && trinkets is > 0 and < 30 && messages > 200);
        (coins, trinkets, _) = Stroll(6, 50, WorldStart.OutdoorScene);
        Check(coins == 0 && trinkets is > 0 and < 30);
        Check(Stroll(-1, 50, WorldStart.OutdoorScene) == default);
        Check(Stroll(3, 50, "house.isc") == default);
        // Ten metres in a frame are not walked.
        Check(Stroll(3, 1000, WorldStart.OutdoorScene) == default);

        static (int Coins, int Trinkets, int Messages) Stroll(int district, float step, string scene)
        {
            var host = new ScriptHost(GameClock.NewGame(), _ => { });
            var world = new WorldStart(new WorldDefinition("w.bin", new Dictionary<string, string>()), _ => [], host.Trace);
            var quests = new QuestWorld(world, host, new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>(), _ => null, () => [], host.Trace);
            world.Quests = quests;
            world.PlayerScene = scene;
            var inventory = new Inventory(ItemCatalog.Parse(items), PlayerState.FromExtras("<Extras><Properties><money type=\"int\">0</money></Properties></Extras>"), []);
            world.Inventory = inventory;
            quests.Finds = new StreetFinds(quests, _ => district, new Random(5));
            for (int i = 0; i < 40000; i++)
            {
                quests.PlayerPosition = new Vector3(i * step, 0, 0);
                quests.Advance(1 / 60.0);
            }
            return (inventory.Count("Money"), inventory.Stacks.Where(stack => stack.Name != "Money").Sum(stack => stack.Count), quests.ItemMessages.Count);
        }
    }

    private static Inventory Empty() => new(ItemCatalog.Parse(InventoryTests.ItemsXml),
        PlayerState.FromExtras("<Extras><Properties><money type='int'>0</money></Properties></Extras>"), []);

    private static void Check(bool condition)
    {
        if (!condition) throw new InvalidOperationException("World item assertion failed.");
    }

    internal static void Containers()
    {
        var inventory = Empty();
        ItemRoll[] rolls = [new("Money", 1, 1), new("bread", 1, 1)];
        var box = inventory.Container("room", "desk", rolls);
        Check(box.Items.Count == 2 && inventory.Log.Count == 0 && inventory.Add("bread", 10));
        box.TakeAll();
        Check(inventory.State.Money == 1 && box.Items is [{ Name: "bread" }]);
        Check(inventory.Remove("bread", 1));
        inventory.Container("ROOM", "Desk", rolls).TakeAll();
        Check(inventory.Count("bread") == 10 && box.Items.Count == 0 && inventory.State.Money == 1);
        Check(inventory.Container("room", "drawer", rolls).Items.Count == 2);
        Check(inventory.Container("next", "desk", rolls).Items.Count == 2);
    }

    internal static void MoveStacks()
    {
        var inventory = Empty();
        var box = inventory.Container("room", "desk", [new("bread", 1, 1), new("Money", 1, 1)]);
        Check(box.Items.Count == 2 && inventory.Add("bread", 3));
        // Taking one stack leaves the others and logs the gain.
        Check(!box.Take(2) && !box.Take(-1) && box.Take(0));
        Check(inventory.Count("bread") == 4 && box.Items is [{ Name: "Money" }] && inventory.Log[^1] is { Name: "bread", Delta: 1 });
        // A stack that does not fit stays in the container.
        Check(inventory.Add("bread", 6) && inventory.Count("bread") == 10);
        Check(box.Put("bread", 4) && box.Put("bread", 2) && box.Items is [{ Name: "Money" }, { Name: "bread", Count: 6 }]);
        Check(inventory.Count("bread") == 4 && !box.Put("bread", 5) && box.Items[1].Count == 6 && !box.Take(5));
        Check(inventory.Add("bread", 6) && !box.Take(1) && box.Items.Count == 2 && inventory.Count("bread") == 10);
        // Money moves too.
        Check(box.Take(0) && inventory.State.Money == 1 && box.Put("Money", 1) && inventory.State.Money == 0 && !box.Put("Money", 1));
        Check(box.Items is [{ Name: "bread" }, { Name: "Money", Count: 1 }]);
        // A click moves one unit, or all of the money.
        Check(!box.TakeClick(0) && inventory.Remove("bread", 10) && box.TakeClick(0) && inventory.Count("bread") == 1 && box.Items[0].Count == 5);
        Check(box.PutClick("bread") && !box.PutClick("bread") && box.Items[0].Count == 6 && !box.TakeClick(2) && !box.TakeClick(-1));
        Check(inventory.Add("Money", 4) && box.Put("Money", 4) && box.TakeClick(1) && inventory.State.Money == 5 && box.Items is [{ Name: "bread" }]);
    }

    internal static void Stash()
    {
        var inventory = Empty();
        ItemAmount[] loot = [new("bread", 2), new("Money", 5)];
        var body = inventory.Stash("town", "corpse1", loot);
        // Seeded once with the data's items; no theft is logged by a corpse.
        Check(body.Scene == "TOWN" && body.Name == "CORPSE1" && body.Items is [{ Name: "bread", Count: 2 }, { Name: "Money", Count: 5 }]);
        Check(body.Take(0) && inventory.Count("bread") == 2 && body.Items is [{ Name: "Money" }] && inventory.Thefts.Count == 0);
        // A second visit, even with the data's full list, finds what the player left; the same container is shared with Container().
        Check(ReferenceEquals(inventory.Stash("TOWN", "Corpse1", loot), body) && body.Items.Count == 1);
        Check(ReferenceEquals(inventory.Container("town", "corpse1", [new("bread", 1, 1)]), body) && body.Items.Count == 1);
        Check(body.Put("bread", 1) && body.Items is [{ Name: "Money" }, { Name: "bread", Count: 1 }]);
        Check(inventory.Stash("town", "empty", []).Items.Count == 0);
        // The stock of an older save goes once to the first of those who shared it.
        inventory.Rename("town", "corpse1", "corpse1@one");
        inventory.Rename("town", "corpse1", "corpse1@two");
        Check(inventory.Stash("town", "corpse1@one", loot) is { Name: "CORPSE1@ONE", Items: [{ Name: "Money" }, { Name: "bread", Count: 1 }] });
        Check(inventory.Stash("town", "corpse1@two", loot).Items is [{ Count: 2 }, _]);
        bool refused = false;
        try
        {
            inventory.Stash("town", "bad", [new("no_such_item", 1)]);
        }
        catch (OpenPathologic.Formats.UnsupportedFormatException)
        {
            refused = true;
        }
        Check(refused);
    }

    internal static void Thefts()
    {
        var inventory = Empty();
        ItemRoll[] rolls = [new("bread", 1, 1)];
        var box = inventory.Container("room", "desk", rolls);
        Check(box.Scene == "ROOM" && box.Name == "DESK" && inventory.Thefts.Count == 0);
        // A container that still holds items broadcasts a steal when it is used, seen or not, and again on the next use.
        TheftEvent seen = box.Open(["Eva"])!;
        Check(seen is { Scene: "ROOM", Container: "DESK", IsWitnessed: true } && seen.Items is [{ Name: "bread", Count: 1 }] && seen.Witnesses is ["Eva"]);
        Check(box.Open([]) is { IsWitnessed: false } && inventory.Thefts.Count == 2 && inventory.Log.Count == 0);
        box.TakeAll();
        Check(box.Items.Count == 0 && box.Open(["Eva"]) == null && inventory.Thefts.Count == 2);
        Check(inventory.Container("room", "empty", []).Open([]) == null);
    }

    private static (QuestWorld Quests, QuestNatives First, QuestNatives Second) Actors()
    {
        var host = new ScriptHost(new GameClock(), _ => { });
        var world = new WorldStart(new WorldDefinition("test", new Dictionary<string, string>()), _ => [], host.Trace)
        {
            Inventory = Empty()
        };
        var owners = new List<QuestNatives>();
        var scripts = new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>
        {
            ["test"] = (_, owner) =>
            {
                owners.Add(owner);
                return new QuestScript(() => { });
            }
        };
        world.Quests = new QuestWorld(world, host, scripts, _ => null, () => [], host.Trace);
        world.Call("AddBlankActor", [null, "room", "first", "test"]);
        world.Call("AddBlankActor", [null, "room", "second", "test"]);
        return (world.Quests, owners[0], owners[1]);
    }

    internal static void Stock()
    {
        var (quests, first, second) = Actors();
        object?[] made = [null];
        first.Call("CreateInvItem", made);
        first.Method("SetItemName", made[0], ["bread"]);
        first.Method("SetProperty", made[0], ["Organ", 1]);
        object?[] add = [null, made[0], 0, 1];
        first.Call("AddItem", add);
        Check(add[0] is true && quests.World.Inventory!.Log.Count == 0);
        add[3] = 11;
        first.Call("AddItem", add);
        Check(add[0] is false);
        object?[] count = [null];
        first.Call("GetItemCount", count);
        Check(count[0] is 1);
        object?[] read = [null, 0];
        first.Call("GetItem", read);
        Check(read[0] is InventoryItem { Name: "bread" } item && item.Properties["Organ"] == 1);
        second.Call("GetItem", read);
        Check(read[0] == null);
    }

    internal static void BarterLoot()
    {
        var host = new ScriptHost(new GameClock(), _ => { });
        var inventory = new Inventory(InventoryTests.KeroseneCatalog(), new PlayerState(), []);
        var gear = new PlayerGear(0) { Inventory = inventory };
        inventory.ExtrasItems = extras => extras == "body.xml" ? [new ItemAmount("kerosene", 2), new ItemAmount("Money", 3)] : [];
        var world = new WorldStart(new WorldDefinition("test", new Dictionary<string, string>()), _ => [], host.Trace) { Inventory = inventory };
        var owners = new List<QuestNatives>();
        var scripts = new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>
        {
            ["body.bin"] = (_, owner) =>
            {
                owners.Add(owner);
                return new QuestScript(() => { });
            }
        };
        world.Quests = new QuestWorld(world, host, scripts, extras => extras switch { "body.xml" or "bare.xml" => "body.bin", _ => null }, () => [], host.Trace);
        world.Call("AddBlankActor", [null, "outdoor", "host", "body.bin"]);
        owners[0].Call("AddActor", [null, "body", "outdoor", System.Numerics.Vector3.Zero, System.Numerics.Vector3.UnitZ, "body.xml"]);
        owners[0].Call("AddActor", [null, "bare", "outdoor", System.Numerics.Vector3.Zero, System.Numerics.Vector3.UnitZ, "bare.xml"]);
        QuestNatives body = owners[1], bare = owners[2];
        // Nothing moves and nothing is pending until the script asks; an actor with no items asks for nothing.
        Check(world.Quests.TakeLootRequest() == null);
        bare.Call("Barter", [1]);
        Check(world.Quests.TakeLootRequest() == null && inventory.Count("kerosene") == 0);
        // The script's Barter stocks the container from the Extras and requests the window once; nothing reaches the player.
        body.Call("Barter", [1]);
        Check(inventory.Count("kerosene") == 0 && inventory.State.Money == 0);
        ItemContainer? loot = world.Quests.TakeLootRequest();
        Check(loot is { Name: "BODY", Scene: "OUTDOOR" } && loot.Items is [{ Name: "kerosene", Count: 2 }, { Name: "Money", Count: 3 }]);
        Check(world.Quests.TakeLootRequest() == null);
        // A second use finds what the player left, not the full list.
        Check(loot!.Take(0));
        body.Call("Barter", [1]);
        Check(ReferenceEquals(world.Quests.TakeLootRequest(), loot) && loot.Items is [{ Name: "Money" }] && gear.Kerosene == 2);
    }

    internal static void Geometry()
    {
        var (quests, first, second) = Actors();
        int handle = first.Actor.Handle;
        object?[] mesh = ["object", null];
        first.Call("FindGeometry", mesh);
        first.Method("Enable", mesh[1], [true]);
        Check(quests.IsObjectEnabled(handle) && !quests.IsObjectEnabled(second.Actor.Handle));
        first.Method("Enable", mesh[1], [false]);
        Check(!quests.IsObjectEnabled(handle));
        first.Method("Enable", mesh[1], [true]);
        first.Call("RemoveActor", [handle]);
        Check(!quests.IsObjectEnabled(handle));
    }
}

