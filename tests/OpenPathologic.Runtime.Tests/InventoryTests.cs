using System.Numerics;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Scenes;

namespace OpenPathologic.Runtime.Tests;

// ENG-33 D1-V: item types, the player's inventory and the item natives, with synthetic XML in the shape of items.xml.
internal static class InventoryTests
{
    internal const string ItemsXml = """
        <!-- synthetic -->
        <Items>
          <Container Actor="Container" Extras="container_x.xml"/>
          <Item ID="2000" Name="Money" MaxStackSize="1000000">
            <Sprite>ui\ui_money.png</Sprite>
            <Properties><Category type="int">0</Category></Properties>
          </Item>
          <Item ID="9" Name="powder" MaxStackSize="5">
            <Sprite>ui\ui_poroshochek.png</Sprite>
            <Properties><Category type="int">2</Category></Properties>
          </Item>
          <Item ID="34" Name="bread" MaxStackSize="10">
            <Properties><Category type="int">3</Category></Properties>
          </Item>
          <Item ID="34" Name="bread" MaxStackSize="99"/>
        </Items>
        """;

    private const string ManXml = """
        <Items>
          <reference filename="items.xml" node="Items"/>
          <Item ID="10000" Name="Scalpel" MaxStackSize="1"><Properties><Category type="int">0</Category></Properties></Item>
        </Items>
        """;

    private const string BaseXml = """
        <Items><props><powder><Description type="int">503264</Description></powder><bread/></props></Items>
        """;

    private static ItemCatalog Catalog() => ItemCatalog.Parse(ItemsXml, ManXml, BaseXml);

    private static void Check(bool condition)
    {
        if (!condition) throw new InvalidOperationException("Failed assertion.");
    }

    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    private static Inventory NewInventory(out PlayerState state)
    {
        state = PlayerState.FromExtras("<Extras><Properties><money type=\"int\">100</money></Properties></Extras>");
        return new Inventory(Catalog(), state, [new ItemAmount("bread", 2), new ItemAmount("Scalpel", 1)]);
    }

    internal static void Catalogue()
    {
        ItemCatalog catalog = Catalog();
        Check(catalog.Items.Count == 4);
        Check(catalog.Find("POWDER") is { Id: 9, MaxStackSize: 5, Category: 2, Sprite: "ui/ui_poroshochek.png", DescriptionId: 503264 });
        // The first declaration of a name wins; a missing Category reads as zero; the man file adds items.
        Check(catalog.Find("bread") is { MaxStackSize: 10, Category: 3, DescriptionId: null });
        Check(catalog.Find("Scalpel") is { Id: 10000 } && catalog.FindById(2000)?.Name == "Money" && catalog.Find("absent") == null);
        Throws<MalformedDataException>(() => ItemCatalog.Parse("<Items><Item Name=\"x\" MaxStackSize=\"1\"/></Items>"));
        Throws<MalformedDataException>(() => ItemCatalog.Parse("<Other/>"));
        Throws<MalformedDataException>(() => ItemCatalog.Parse("<Items"));
        IReadOnlyList<ItemAmount> items = ItemExtras.Parse("""
            <Extras><Items>
              <Item1><Name>powder</Name></Item1>
              <Item2><Name>bread</Name><Amount>3</Amount></Item2>
              <Item2><Name>bread</Name><Amount>9</Amount></Item2>
              <Item3><Name>none</Name><Amount>0</Amount></Item3>
            </Items></Extras>
            """);
        Check(items is [{ Name: "powder", Count: 1 }, { Name: "bread", Count: 3 }]);
        Check(ItemExtras.Parse("<Extras/>").Count == 0);
        Throws<MalformedDataException>(() => ItemExtras.Parse("<Extras><Items><Item1><Amount>1</Amount></Item1></Items></Extras>"));
        Throws<MalformedDataException>(() => ItemExtras.Parse("<Extras><Items><Item1><Name>a</Name><Amount>x</Amount></Item1></Items></Extras>"));
    }

    internal static void Stacks()
    {
        Inventory inventory = NewInventory(out PlayerState state);
        Check(inventory.Stacks is [{ Name: "bread", Count: 2 }, { Name: "Scalpel", Count: 1 }] && inventory.Log.Count == 0);
        Check(inventory.Add("powder", 3) && inventory.Count("powder") == 3);
        // A stack never passes the item's largest size, and a refused add changes nothing.
        Check(!inventory.Add("powder", 3) && inventory.Count("powder") == 3);
        Check(inventory.Remove("powder", 3) && inventory.Stacks.All(stack => stack.Name != "powder"));
        Check(!inventory.Remove("powder", 1) && !inventory.Remove("bread", 3) && inventory.Count("bread") == 2);
        // Money is the player's money, not a stack.
        Check(inventory.Count("Money") == 100 && inventory.Add("money", 50) && state.Money == 150 && inventory.Stacks.Count == 2);
        Check(inventory.Remove("Money", 150) && state.Money == 0 && !inventory.Remove("Money", 1));
        // The lantern's kerosene is copied in by the host and leaves no log line.
        int lines = inventory.Log.Count;
        inventory.Sync("bread", 7);
        Check(inventory.Count("bread") == 7 && inventory.Log.Count == lines);
        inventory.Sync("bread", 0);
        Check(inventory.Count("bread") == 0 && inventory.Stacks is [{ Name: "Scalpel" }]);
        Check(string.Join(',', inventory.Log) == "+3 powder,-3 powder,+50 Money,-150 Money");
        Throws<UnsupportedFormatException>(() => inventory.Add("absent", 1));
        Throws<ArgumentOutOfRangeException>(() => inventory.Add("powder", 0));
        Throws<UnsupportedFormatException>(() => _ = new Inventory(Catalog(), state, [new ItemAmount("absent", 1)]));
        Throws<UnsupportedFormatException>(() => _ = new Inventory(Catalog(), state, [new ItemAmount("powder", 6)]));
    }

    // ENG-43s (provisional): a dropped stack lies in its scene until the player takes it back, whole.
    internal static void GroundDrop()
    {
        Inventory inventory = NewInventory(out _);
        var spot = new Vector3(1, 0.5f, -2);
        long version = inventory.Ground.Version;
        GroundItem dropped = inventory.Drop("bread", "lab.isc", spot) ?? throw new InvalidOperationException("Bread must drop.");
        Check(inventory.Ground.Version == version + 1);
        Check(dropped.Stack is { Name: "bread", Count: 2 } && dropped.Position == spot && inventory.Count("bread") == 0 &&
            inventory.Stacks is [{ Name: "Scalpel" }] && inventory.Ground.All is [{ Id: 1 }]);
        Check(inventory.Ground.In("LAB.ISC").Count() == 1 && !inventory.Ground.In("outdoor").Any());
        // Money, items not carried and unknown items do not drop.
        Check(inventory.Drop("Money", "lab.isc", spot) == null && inventory.Drop("powder", "lab.isc", spot) == null &&
            inventory.Drop("absent", "lab.isc", spot) == null && inventory.State.Money == 100 && inventory.Ground.All.Count == 1);
        // A stack that would pass the largest size when taken back stays on the ground.
        Check(inventory.Add("bread", 9) && !inventory.PickUp(dropped.Id) && inventory.Ground.All.Count == 1 && inventory.Count("bread") == 9);
        Check(inventory.Ground.Version == version + 1);
        Check(inventory.Remove("bread", 9) && inventory.PickUp(dropped.Id) && inventory.Count("bread") == 2 && inventory.Ground.All.Count == 0 &&
            !inventory.PickUp(dropped.Id));
        Check(inventory.Ground.Version == version + 2);
        // Numbers are not reused, and the pile of stacks is bounded.
        GroundItem next = inventory.Drop("bread", "outdoor", spot)!;
        Check(next.Id == 2);
        Check(inventory.PickUp(next.Id));
        for (int i = 0; i < GroundItems.MaxItems; i++)
            Check(inventory.Add("bread", 1) && inventory.Drop("bread", "outdoor", spot) != null);
        Check(inventory.Add("bread", 1) && inventory.Drop("bread", "outdoor", spot) == null && inventory.Count("bread") == 1);
    }

    // ENG-43d: dragging a stack onto another slot of its tab reorders the stacks (SaveTests checks the saved order).
    internal static void Reorder()
    {
        const string xml = """
            <Items>
              <Item ID="1" Name="a" MaxStackSize="9"><Properties><Category type="int">3</Category></Properties></Item>
              <Item ID="2" Name="b" MaxStackSize="9"><Properties><Category type="int">3</Category></Properties></Item>
              <Item ID="3" Name="c" MaxStackSize="9"><Properties><Category type="int">3</Category></Properties></Item>
              <Item ID="4" Name="x" MaxStackSize="9"><Properties><Category type="int">2</Category></Properties></Item>
            </Items>
            """;
        var state = PlayerState.FromExtras("<Extras><Properties><money type=\"int\">0</money></Properties></Extras>");
        var inventory = new Inventory(ItemCatalog.Parse(xml), state, [new ItemAmount("a", 1), new ItemAmount("x", 1), new ItemAmount("b", 2), new ItemAmount("c", 3)]);
        string Order() => string.Join(',', inventory.Stacks.Select(stack => stack.Name));
        Check(Order() == "a,x,b,c");
        // Onto a later slot: the stack lands in that slot; onto an earlier one: before it.
        Check(inventory.Move("a", "c") && Order() == "x,b,c,a");
        Check(inventory.Move("a", "b") && Order() == "x,a,b,c");
        Check(inventory.Move("B", null) && Order() == "x,a,c,b" && inventory.Stacks[3].Count == 2);
        int lines = inventory.Log.Count;
        // Other tabs never swap; unknown, uncarried and same items change nothing.
        Check(!inventory.Move("a", "x") && !inventory.Move("a", "a") && !inventory.Move("absent", "a") && !inventory.Move("a", "absent") && Order() == "x,a,c,b");
        Check(inventory.Log.Count == lines);
    }

    internal static void UrnSleep()
    {
        var world = new WorldStart(new WorldDefinition("w.bin", new Dictionary<string, string>()), _ => [], _ => { });
        world.Inventory = NewInventory(out _);
        var urn = new SceneObject("urn", "urn.xml", "urna.bin", new Dictionary<string, int>(), new Dictionary<string, string>(), 0, true);
        var room = new ObjectRoom("town", new SceneObjects(null, [urn]), [], _ => { }, world);
        ObjectNatives actor = room.Find("urn")!;
        var script = new ObjectScript(() =>
        {
            actor.Call("RemoveAllItems", []);
            actor.Call("AddItem", [false, "bread", 0, 2]);
            actor.Call("GameSleep", [3f]);
            while (true)
            {
                actor.Call("RemoveAllItems", []);
                actor.Call("AddItem", [false, "powder", 0, 1]);
                actor.Call("GameSleep", [5f]);
                actor.Loop();
            }
        }, user => actor.Call("Barter", [user]));
        ItemContainer stock = actor.UseUrn(script, TimeSpan.Zero)!;
        Check(stock.Items is [{ Name: "bread", Count: 2 }]);
        Check(actor.UseUrn(script, TimeSpan.FromHours(2)) == stock && stock.Items[0].Name == "bread");
        Check(actor.UseUrn(script, TimeSpan.FromHours(13)) == stock && stock.Items is [{ Name: "powder", Count: 1 }]);
        Check(stock.NextRefill == TimeSpan.FromHours(18) && room.Requests.Count(line => line == "urn: RemoveAllItems") == 4);
    }

    private const string WaterXml = """
        <Items>
          <Item ID="1" Name="bottle_empty" MaxStackSize="5"><Properties><Category type="int">7</Category></Properties></Item>
          <Item ID="2" Name="bottle_water" MaxStackSize="3"><Properties><Category type="int">7</Category></Properties></Item>
          <Item ID="3" Name="bread" MaxStackSize="9"><Properties><Category type="int">8</Category></Properties></Item>
        </Items>
        """;

    private static (ObjectNatives Source, Inventory Inventory, PlayerState State, List<string> Lines) WaterRoom(params ItemAmount[] starting)
    {
        var lines = new List<string>();
        var world = new WorldStart(new WorldDefinition("w.bin", new Dictionary<string, string>()), _ => [], lines.Add);
        PlayerState state = PlayerState.FromExtras("<Extras/>");
        world.Inventory = new Inventory(ItemCatalog.Parse(WaterXml), state, starting);
        var barrel = new SceneObject("barrel", "barrel.xml", "barrel_water.bin", new Dictionary<string, int>(), new Dictionary<string, string>(), 0, true);
        var room = new ObjectRoom("town", new SceneObjects(null, [barrel]), [], lines.Add, world);
        return (room.Find("barrel")!, world.Inventory, state, lines);
    }

    // The calls of barrel_water R11 and its helpers R95 and R83, in order (ENG-41aa).
    private static void FillByScript(ObjectNatives actor)
    {
        object?[] empty = [0, "bottle_empty"];
        actor.Call("GetInvItemByName", empty);
        object?[] category = [0, empty[0], "Category"];
        actor.Call("GetInvItemProperty", category);
        object?[] stackCount = [0, category[0]];
        actor.Method("GetItemCount", ObjectRoom.PlayerHandle, stackCount);
        int total = 0;
        for (int index = 0; index < (int)stackCount[0]!;)
        {
            object?[] stack = [null, index, category[0]];
            actor.Method("GetItem", ObjectRoom.PlayerHandle, stack);
            object?[] id = [0];
            actor.Method("GetItemID", stack[0], id);
            if (!WorldStart.Same(id[0], empty[0]))
            {
                index++;
                continue;
            }
            object?[] amount = [0, index, category[0]];
            actor.Method("GetItemAmount", ObjectRoom.PlayerHandle, amount);
            total += (int)amount[0]!;
            actor.Method("RemoveItem", ObjectRoom.PlayerHandle, [index, amount[0], category[0]]);
            stackCount[0] = (int)stackCount[0]! - 1;
        }
        if (total == 0) return;
        object?[] water = [null];
        actor.Call("CreateInvItem", water);
        actor.Method("SetItemName", water[0], ["bottle_water"]);
        object?[] waterId = [0];
        actor.Method("GetItemID", water[0], waterId);
        object?[] waterCategory = [0, waterId[0], "Category"];
        actor.Call("GetInvItemProperty", waterCategory);
        object?[] added = [false, water[0], waterCategory[0], total];
        actor.Method("AddItem", ObjectRoom.PlayerHandle, added);
        if (!(bool)added[0]!) actor.Method("DropItems", ObjectRoom.PlayerHandle, [water[0], total]);
    }

    internal static void WaterSources()
    {
        var (actor, inventory, _, lines) = WaterRoom(new ItemAmount("bread", 2), new ItemAmount("bottle_water", 1));
        // Walking item stacks: only the stacks of the category, by index.
        object?[] count = [0, 7];
        actor.Method("GetItemCount", ObjectRoom.PlayerHandle, count);
        object?[] first = [null, 0, 7];
        object?[] past = [null, 1, 7];
        actor.Method("GetItem", ObjectRoom.PlayerHandle, first);
        actor.Method("GetItem", ObjectRoom.PlayerHandle, past);
        object?[] firstAmount = [0, 0, 7];
        actor.Method("GetItemAmount", ObjectRoom.PlayerHandle, firstAmount);
        Check(count[0] is 1 && first[0] is InventoryItem { Name: "bottle_water" } && past[0] == null && firstAmount[0] is 1);
        // No empty bottle: nothing changes.
        FillByScript(actor);
        Check(inventory.Count("bottle_water") == 1 && inventory.Log.Count == 0 && inventory.Dropped.Count == 0);
        // Two stacks of bread and bottles do not mix; the empty bottles all become water.
        inventory.Add("bottle_empty", 2);
        FillByScript(actor);
        Check(inventory.Count("bottle_empty") == 0 && inventory.Count("bottle_water") == 3 && inventory.Count("bread") == 2);
        // The water stack is full: the script has already removed the empties and drops what does not fit.
        inventory.Add("bottle_empty", 1);
        FillByScript(actor);
        Check(inventory.Count("bottle_empty") == 0 && inventory.Count("bottle_water") == 3 && inventory.Dropped is [{ Name: "bottle_water", Count: 1 }] &&
            inventory.Refused is [{ Name: "bottle_water", Count: 1 }]);
        Check(lines.Any(line => line.Contains("DropItems bottle_water x1", StringComparison.Ordinal)));
        // A stack that is not there, or whole-stack removal beyond the amount, fails by name.
        Throws<UnsupportedFormatException>(() => actor.Method("RemoveItem", ObjectRoom.PlayerHandle, [5, 1, 7]));
        Throws<UnsupportedFormatException>(() => actor.Method("RemoveItem", ObjectRoom.PlayerHandle, [0, 9, 7]));
        // The presentation wait is kept as a request and returns at once.
        actor.Call("Sleep", [1]);
        Check(lines.Any(line => line.Contains("Stub Sleep", StringComparison.Ordinal)));
    }

    // The calls of fontan_water R24 with its helper R70 (probe, read, clamp, write), repeated for hunger and tiredness.
    private static void DrinkByScript(ObjectNatives actor)
    {
        foreach ((string property, float delta) in new[] { ("hunger", -0.01f), ("tiredness", 0.03f) })
        {
            Check(actor.HasMethod(ObjectRoom.PlayerHandle, "HasProperty", 2));
            object?[] has = [property, false];
            actor.Method("HasProperty", ObjectRoom.PlayerHandle, has);
            Check(has[1] is true);
            object?[] current = [property, 0f];
            actor.Method("GetProperty", ObjectRoom.PlayerHandle, current);
            float next = Convert.ToSingle(WorldStart.Add(current[1], delta), System.Globalization.CultureInfo.InvariantCulture);
            // R92 clamps with the integer limits 0 and 1.
            object clamped = next < 0 ? 0 : next >= 1 ? 1 : next;
            actor.Method("SetProperty", ObjectRoom.PlayerHandle, [property, clamped]);
        }
    }

    internal static void FountainSources()
    {
        var (actor, inventory, state, _) = WaterRoom();
        state.Hunger = 0.5;
        state.Tiredness = 0.5;
        DrinkByScript(actor);
        Check(Math.Abs(state.Hunger - 0.49) < 1e-6 && Math.Abs(state.Tiredness - 0.53) < 1e-6);
        // Clamped within 0 and 1, with an integer limit written back.
        state.Hunger = 0.005;
        state.Tiredness = 0.99;
        DrinkByScript(actor);
        Check(state.Hunger == 0 && state.Tiredness == 1);
        // The stats and money read as player properties (ENG-43a added health, immunity, infection and reputation); others are absent, not an error.
        object?[] other = ["durability", true];
        actor.Method("HasProperty", ObjectRoom.PlayerHandle, other);
        Check(other[1] is false && !actor.HasMethod(99, "HasProperty", 2) && !actor.HasMethod(ObjectRoom.PlayerHandle, "Fly", 2));
        Check(inventory.Log.Count == 0);
    }
    // The sequence the bytes of R4793 and R4774 compile to: CreateInvItem, SetItemName, GetItemID, GetInvItemProperty, AddItem.
    private static bool GiveByScript(ObjectNatives actor, string name, int count)
    {
        object?[] made = [null];
        actor.Call("CreateInvItem", made);
        actor.Method("SetItemName", made[0], [name]);
        object?[] id = [0];
        actor.Method("GetItemID", made[0], id);
        object?[] category = [0, id[0], "Category"];
        actor.Call("GetInvItemProperty", category);
        object?[] added = [false, made[0], category[0], count];
        actor.Method("AddItem", ObjectRoom.PlayerHandle, added);
        return (bool)added[0]!;
    }

    private static (ObjectRoom Room, ObjectNatives Actor, Inventory Inventory, List<string> Lines) Room(bool withInventory)
    {
        var lines = new List<string>();
        var world = new WorldStart(new WorldDefinition("w.bin", new Dictionary<string, string>()), _ => [], lines.Add);
        Inventory inventory = NewInventory(out _);
        if (withInventory) world.Inventory = inventory;
        var box = new SceneObject("box", "box.xml", "container.bin", new Dictionary<string, int>(), new Dictionary<string, string>(), 0, true);
        var giver = new SceneObject("giver", "giver.xml", null, new Dictionary<string, int>(), new Dictionary<string, string>(), null, true);
        inventory.ExtrasItems = extras => extras == "box.xml" ? [new ItemAmount("powder", 2), new ItemAmount("bread", 1)] : [];
        var room = new ObjectRoom("lab", new SceneObjects(null, [box, giver]), [], lines.Add, world);
        return (room, room.Find("giver")!, inventory, lines);
    }

    internal static void ObjectItems()
    {
        var (room, actor, inventory, lines) = Room(withInventory: true);
        Check(GiveByScript(actor, "powder", 2) && inventory.Count("powder") == 2);
        // The ID of an item and its Category come from the catalog.
        object?[] byName = [null, "Money"];
        actor.Call("GetInvItemByName", byName);
        object?[] id = [0];
        actor.Method("GetItemID", byName[0], id);
        Check(id[0] is 2000);
        // The category is read from an item ID or from the item value itself.
        object?[] fromId = [-1, 9, "Category"];
        object?[] fromItem = [-1, byName[0], "Category"];
        actor.Call("GetInvItemProperty", fromId);
        actor.Call("GetInvItemProperty", fromItem);
        Check(fromId[0] is 2 && fromItem[0] is 0);
        // A full stack is refused and nothing is added.
        Check(!GiveByScript(actor, "powder", 4) && inventory.Count("powder") == 2);
        Check(lines.Any(line => line.Contains("AddItem powder x4 result=False", StringComparison.Ordinal)));
        // Money moves by the player's property, the way R9931 gets and sets it.
        object?[] money = ["money", 0];
        actor.Method("GetProperty", ObjectRoom.PlayerHandle, money);
        Check(money[1] is 100);
        actor.Method("SetProperty", ObjectRoom.PlayerHandle, ["money", 1100]);
        Check(inventory.State.Money == 1100 && inventory.Log[^1] == new ItemChange("Money", 1000) && inventory.Log[^1].ToString() == "+1000 Money");
        // HasItem and RemoveItemByType take one unit; the result slots differ (HasItem: last, RemoveItemByType: first).
        object?[] powder = [null, "powder"];
        actor.Call("GetInvItemByName", powder);
        object?[] probe = [powder[0], false];
        actor.Method("HasItem", ObjectRoom.PlayerHandle, probe);
        Check(probe[1] is true);
        object?[] removed = [false, powder[0], 2];
        actor.Method("RemoveItemByType", ObjectRoom.PlayerHandle, removed);
        Check(removed[0] is true && inventory.Count("powder") == 1);
        actor.Method("RemoveItemByType", ObjectRoom.PlayerHandle, removed);
        actor.Method("RemoveItemByType", ObjectRoom.PlayerHandle, removed);
        Check(removed[0] is false && inventory.Count("powder") == 0);
        actor.Method("HasItem", ObjectRoom.PlayerHandle, probe);
        Check(probe[1] is false);
        // A literal name and a count of one (the other form used by the sample dialogue).
        Check(inventory.Add("powder", 2));
        object?[] named = [false, "powder", 1];
        actor.Method("RemoveItemByType", ObjectRoom.PlayerHandle, named);
        Check(named[0] is true && inventory.Count("powder") == 1);
        Check(inventory.Remove("powder", 1));
        // A name the catalog lacks, and a property it does not read, fail by name.
        Throws<UnsupportedFormatException>(() => actor.Call("GetInvItemByName", [null, "absent"]));
        Throws<UnsupportedFormatException>(() => actor.Call("GetInvItemProperty", [0, 9, "Weight"]));
        // The container's first use moves its Extras items into the inventory, once.
        ObjectNatives box = room.Find("box")!;
        box.Call("Barter", [ObjectRoom.PlayerHandle]);
        Check(inventory.Count("powder") == 2 && inventory.Count("bread") == 3);
        box.Call("Barter", [ObjectRoom.PlayerHandle]);
        Check(inventory.Count("powder") == 2 && lines.Contains("box: Barter user=1 capacity=0 items=0"));
    }

    internal static void WithoutInventory()
    {
        var (room, actor, _, lines) = Room(withInventory: false);
        Throws<UnsupportedFormatException>(() => GiveByScript(actor, "powder", 1));
        room.Find("box")!.Call("Barter", [ObjectRoom.PlayerHandle]);
        Check(lines.Contains("box: Barter user=1 capacity=0 items=0"));
    }

    internal static void QuestItems()
    {
        var lines = new List<string>();
        var host = new ScriptHost(new GameClock(), lines.Add);
        var world = new WorldStart(new WorldDefinition("w.bin", new Dictionary<string, string>()), _ => [], host.Trace);
        Inventory inventory = NewInventory(out _);
        inventory.ExtrasItems = extras => extras == "pickup.xml" ? [new ItemAmount("powder", 2)] : [];
        QuestNatives? pickup = null;
        var factories = new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>
        {
            ["quest.bin"] = (_, natives) => new QuestScript(() =>
                natives.Call("AddActorByType", [null, "scripted_container", "outdoor", System.Numerics.Vector3.One, System.Numerics.Vector3.UnitZ, "pickup.xml"])),
            ["pickup.bin"] = (_, natives) =>
            {
                pickup = natives;
                return new QuestScript(() => { });
            }
        };
        var quests = new QuestWorld(world, host, factories, extras => extras == "pickup.xml" ? "pickup.bin" : null, () => [], host.Trace);
        world.Quests = quests;
        world.Call("AddBlankActor", [null, "outdoor", "quest", "quest.bin"]);
        QuestNatives natives = pickup ?? throw new InvalidOperationException("The pickup was not placed.");
        // Without an inventory the item natives stay unsupported, as before.
        Throws<UnsupportedFormatException>(() => natives.Call("GetItem", [null, 0]));
        world.Inventory = inventory;
        // The powder pickup: the actor's own first item and amount, then the player's AddItem (R53 and R182 of the script).
        object?[] item = [null, 0];
        natives.Call("GetItem", item);
        object?[] amount = [0, 0];
        natives.Call("GetItemAmount", amount);
        Check(item[0] is InventoryItem { Name: "powder" } && amount[0] is 2);
        object?[] outOfRange = [null, 1];
        natives.Call("GetItem", outOfRange);
        Check(outOfRange[0] == null);
        object?[] added = [false, item[0], 2, amount[0]];
        natives.Method("AddItem", world.FindActor("player"), added);
        Check(added[0] is true && inventory.Count("powder") == 2);
        natives.Method("SetProperty", world.FindActor("player"), ["money", 1430]);
        Check(inventory.State.Money == 1430);
        // Another receiver is not the player: the item methods leave it to the world, which does not know the method.
        Throws<UnsupportedFormatException>(() => natives.Method("AddItem", 99, added));
    }

    internal static ItemCatalog KeroseneCatalog() => ItemCatalog.Parse("""
        <Items><Item ID="1" Name="Money" MaxStackSize="1000"><Properties><Category>0</Category></Properties></Item>
        <Item ID="4" Name="kerosene" MaxStackSize="100">
          <Properties><Category type="int">3</Category></Properties>
        </Item></Items>
        """);

    internal static void FurnitureAndLanternShareKerosene()
    {
        var inventory = new Inventory(KeroseneCatalog(), new PlayerState(), [new ItemAmount("kerosene", 2)]);
        var gear = new PlayerGear(0) { Inventory = inventory };
        ItemContainer cupboard = inventory.Container("house", "cupboard", []);
        Check(cupboard.PutClick("kerosene") && gear.Kerosene == 1 && cupboard.Items.Single().Count == 1);
        Check(cupboard.TakeClick(0) && gear.Kerosene == 2 && cupboard.Items.Count == 0);
        int changes = inventory.Log.Count;
        Check(gear.Toggle(false) && gear.Kerosene == 1);
        gear.Burn(6, false);
        Check(gear.Kerosene == 0 && inventory.Count("kerosene") == 0 && inventory.Log.Count == changes);
        gear.Burn(6, false);
        Check(!gear.IsLanternOn && !gear.Toggle(false));
        // Left on the ground with the lantern lit (ENG-153): the unit already taken burns out, then the light goes.
        Check(inventory.Add("kerosene", 3) && gear.Toggle(false) && inventory.Drop("kerosene", "house", default) is { Stack.Count: 2 });
        gear.Burn(4, false);
        Check(gear.IsLanternOn && gear.Kerosene == 0);
        gear.Burn(2, false);
        Check(!gear.IsLanternOn && inventory.PickUp(inventory.Ground.All[0].Id) && gear.Kerosene == 2 && gear.Toggle(false));
    }
}
