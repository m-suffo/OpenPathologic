using System.Numerics;
using OpenPathologic.Formats.Scenes;

namespace OpenPathologic.Runtime.Tests;

// ENG-41o: the barter window of a street citizen. Synthetic fixtures only (the shape of items.xml and prices.xml).
internal static class QuestTradeTests
{
    private const string ItemsXml = """
        <Items>
          <Item ID="2000" Name="Money" MaxStackSize="1000000"><Properties><Category type="int">0</Category></Properties></Item>
          <Item ID="9" Name="powder" MaxStackSize="5"><Properties><Category type="int">2</Category><BarterPrice5>3</BarterPrice5></Properties></Item>
          <Item ID="34" Name="bread" MaxStackSize="10"><Properties><Category type="int">3</Category></Properties></Item>
          <Item ID="35" Name="stone" MaxStackSize="10"><Properties><Category type="int">3</Category><BarterPrice5>-2</BarterPrice5></Properties></Item>
        </Items>
        """;

    private const string PricesXml = """
        <Items><props>
          <bread><Price type="int">150</Price><Price2 type="int">1500</Price2></bread>
          <powder><Price type="int">20</Price></powder>
          <free><Price type="int">0</Price></free>
        </props></Items>
        """;

    internal static void Prices()
    {
        ItemPrices prices = ItemPrices.Parse(PricesXml);
        Check(prices.Find("bread") == 150 && prices.Find("BREAD") == 150 && prices.Find("powder") == 20);
        Check(prices.Find("Bread", "Price2") == 1500 && prices.Find("bread", "Price") == 150 && prices.Find("bread", "Price3") == null);
        Check(prices.OnDay("bread", 1) == 150 && prices.OnDay("bread", 2) == 1500 && prices.OnDay("bread", 9) == 1500 && prices.OnDay("powder", 9) == 20 && prices.OnDay("stone", 1) == null);
        Check(prices.Find("free") == null && prices.Find("stone") == null);
        try { _ = ItemPrices.Parse("<Items><props>"); }
        catch (OpenPathologic.Formats.MalformedDataException) { return; }
        throw new InvalidOperationException("Malformed prices accepted.");
    }

    // ENG-58: the two ways to trade of ui_trade_any.bin.
    internal static void Terms()
    {
        const string items = """
            <Items>
              <Item ID="1" Name="bread" MaxStackSize="10"><Properties><Category>3</Category><BarterPrice1>2</BarterPrice1><BarterPrice5>-4</BarterPrice5><BarterPrice7>0</BarterPrice7></Properties></Item>
              <Item ID="2" Name="knife" MaxStackSize="1"><Properties><Category>0</Category><HasDurability /></Properties></Item>
            </Items>
            """;
        ItemCatalog catalog = ItemCatalog.Parse(items);
        ItemDefinition bread = catalog.Find("bread")!, knife = catalog.Find("knife")!;
        ItemPrices prices = ItemPrices.Parse("<Items><props><bread><Price>150</Price><Price2>1500</Price2></bread><knife><Price>301</Price></knife></props></Items>");
        TradeTerms money = TradeTerms.Parse("""
            <Extras><Properties><class>salesman</class><sellf1>90</sellf1><sellf3>50</sellf3><buyf1>110</buyf1><buyf2>200.5</buyf2></Properties></Extras>
            """);
        Check(money.BarterProfile == null && money.PriceOf(bread, prices, 1, playerBuys: false) == 135 && money.PriceOf(bread, prices, 1, playerBuys: true) == 165);
        // The price and the percentage of the last day given.
        Check(money.PriceOf(bread, prices, 2, playerBuys: false) == 1350 && money.PriceOf(bread, prices, 4, playerBuys: false) == 750 &&
            money.PriceOf(bread, prices, 4, playerBuys: true) == 3007);
        // Worn out: half the price, then the percentage; both drop the fraction.
        Check(money.PriceOf(knife, prices, 1, false, condition: 0) == 135 && money.PriceOf(knife, prices, 1, false, condition: 100) == 270);
        Check(TradeTerms.Plain.PriceOf(bread, prices, 1, playerBuys: true) == 150 && money.PriceOf(bread, null, 1, playerBuys: true) == null);
        Check(Swap(1).PriceOf(bread, prices, 1, playerBuys: false) == 2 && Swap(1).PriceOf(bread, prices, 1, playerBuys: true) == null);
        Check(Swap(5).PriceOf(bread, prices, 1, playerBuys: false) == null && Swap(5).PriceOf(bread, prices, 1, playerBuys: true) == 4);
        Check(Swap(7).PriceOf(bread, prices, 1, playerBuys: true) == null && Swap(2).PriceOf(knife, prices, 1, playerBuys: false) == null && Swap(0).BarterProfile == null);
        foreach (string bad in new[] { "<Extras>", "<Extras><Properties><barter>x</barter></Properties></Extras>", "<Extras><Properties><buyf1>-1</buyf1></Properties></Extras>" })
        {
            try { _ = TradeTerms.Parse(bad); }
            catch (OpenPathologic.Formats.MalformedDataException) { continue; }
            throw new InvalidOperationException("Malformed trade terms accepted.");
        }

        static TradeTerms Swap(int profile) => TradeTerms.Parse($"<Extras><Properties><barter>{profile}</barter></Properties></Extras>");
    }

    // ENG-52: the natives of the repair routine and the choice in its window.
    internal static void Repair()
    {
        const string items = """
            <Items>
              <Item ID="2000" Name="Money" MaxStackSize="1000000"><Properties><Category type="int">0</Category></Properties></Item>
              <Item ID="1" Name="Scalpel" MaxStackSize="1"><Properties><Category>0</Category><Weapon>scalpel</Weapon><HasDurability /></Properties></Item>
              <Item ID="2" Name="Knife" MaxStackSize="1"><Properties><Category>0</Category><Weapon>knife</Weapon><HasDurability /></Properties></Item>
              <Item ID="3" Name="cap" MaxStackSize="1"><Properties><Category>1</Category><Group>2</Group></Properties></Item>
            </Items>
            """;
        var host = new ScriptHost(GameClock.NewGame(), _ => { });
        var world = new WorldStart(new WorldDefinition("w.bin", new Dictionary<string, string>()), _ => [], host.Trace);
        QuestNatives? made = null;
        var factories = new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>
        {
            ["worker.bin"] = (_, n) => { made = n; return new QuestScript(() => { }); }
        };
        var quests = new QuestWorld(world, host, factories, _ => null, () => [], host.Trace);
        world.Quests = quests;
        PlayerState state = PlayerState.FromExtras("""
            <Extras><Properties><money type="int">100</money></Properties>
            <Items><Item1><Name>Scalpel</Name><Properties><durability>50</durability></Properties></Item1></Items></Extras>
            """);
        world.Inventory = new Inventory(ItemCatalog.Parse(items), state, [new ItemAmount("Scalpel", 1), new ItemAmount("Knife", 1), new ItemAmount("cap", 1)])
        { Prices = ItemPrices.Parse("<Items><props><Knife><Price>300</Price><Price2>1600</Price2></Knife></props></Items>") };
        var gear = new PlayerGear(0);
        quests.Combat.Gear = gear;
        gear.Wear("Knife", 40);
        world.Call("AddBlankActor", [null, "outdoor", "worker", "worker.bin"]);
        QuestNatives n = made!;
        int player = world.FindActor("player");

        object?[] containers = [null];
        n.Method("GetSubContainerCount", player, containers);
        object?[] first = [null, 0, 0], second = [null, 1, 0], third = [null, 0, 1];
        n.Method("GetItem", player, first);
        n.Method("GetItem", player, second);
        n.Method("GetItem", player, third);
        Check(containers[0] is 2 && Durability(first[0]) is 50 && Durability(second[0]) is 60 && Has("HasDurability", 2) && !Has("HasDurability", 3));
        object?[] owned = [null, "durability"];
        n.Method("HasProperty", third[0], owned);
        Check(owned[0] is false && Has("Weapon", 1) && !Has("Weapon", 3) && Has("Price2", 2) && !Has("Price3", 2));
        object?[] price = [null, 2, "Price2"];
        n.Call("GetInvItemProperty", price);
        Check(price[0] is 1600);

        WorldVector chosen = Open();
        QuestRepair repair = quests.Repair;
        Check(n.IsChoosing && repair.Offers.SequenceEqual([("Scalpel", 60), ("Knife", 50)]) && repair.MoneyLeft == 100);
        // The money left is not enough for both, until the first is taken back.
        Check(repair.Choose(0) && !repair.Choose(0) && !repair.Choose(1) && !repair.Choose(2) && repair.Total == 60 && repair.MoneyLeft == 40);
        Check(repair.TakeBack(0) && !repair.TakeBack(0) && repair.Choose(1));
        repair.Close(accept: true);
        Check(!n.IsChoosing && chosen.Count == 1 && chosen.Get(0) is 1 && state.Money == 100);
        // Cancelled: the script gets nothing.
        chosen = Open();
        Check(quests.Repair.Total == 0 && quests.Repair.Choose(0));
        quests.Repair.Close(accept: false);
        Check(chosen.Count == 0 && !quests.Repair.Choose(0));

        foreach ((object? item, int index) in new[] { (first[0], 0), (second[0], 1) })
        {
            n.Method("SetProperty", item, ["durability", 100]);
            n.Method("SetItem", player, [item, 1, index, 0]);
        }
        Check(state.ScalpelDurability == 100 && gear.Condition("Knife") == 100);

        WorldVector Open()
        {
            var offers = new WorldVector("Object");
            offers.Add(first[0]);
            offers.Add(second[0]);
            var costs = new WorldVector("Int");
            costs.Add(60);
            costs.Add(50);
            var result = new WorldVector("Int");
            n.Call("ChooseItem", [offers, result, costs, "repair.xml"]);
            return result;
        }
        bool Has(string property, int id)
        {
            object?[] a = [null, id, property];
            n.Call("HasInvItemProperty", a);
            return a[0] is true;
        }
        object? Durability(object? item)
        {
            object?[] a = [null, "durability"];
            n.Method("GetProperty", item, a);
            return a[0];
        }
    }

    // ENG-71: an indoor character trades its own goods; the world keeps them and its marks between visits and in the save.
    internal static void Indoors()
    {
        (WorldStart world, QuestWorld quests, ObjectNatives keeper) = Visit(null);
        object?[] slots = keeper.Globals(2);
        slots[0] = true;
        slots[1] = 1;
        keeper.Call("ClearSubContainer", [0]);
        keeper.Call("AddItem", [false, "bread", 0, 3]);
        int left = 0;
        keeper.Trade(() => { left++; keeper.Call("StopTrade", []); });
        QuestTrade trade = quests.Trade;
        Check(trade.IsOpen && trade.Actor == null && trade.Goods is [{ Name: "bread", Count: 3 }] && trade.PriceOf("bread", true) == 375 && trade.PriceOf("bread", false) == 105);
        Check(trade.Exchange(new Dictionary<string, int> { ["bread"] = 1 }, new Dictionary<string, int>()) && trade.Goods is [{ Count: 2 }] && trade.Purse == 625);
        trade.Close();
        trade.Close();
        Check(left == 1 && !trade.IsOpen);

        // The next visit builds another object with the same name; a load fills the world of another game.
        (_, _, ObjectNatives again) = Visit(world);
        Check(ReferenceEquals(again.Globals(2), slots));
        string saved = SaveGame.Capture(Parts(world), null).ToJson();
        (WorldStart other, QuestWorld otherQuests, ObjectNatives loaded) = Visit(null);
        object?[] live = loaded.Globals(2);
        SaveGame.FromJson(saved).Restore(Parts(other));
        Check(ReferenceEquals(live, loaded.Globals(2)) && live is [true, 1]);
        loaded.Trade(() => { });
        Check(otherQuests.Trade.Goods is [{ Name: "bread", Count: 2 }]);
        // An older save knows nobody.
        var older = System.Text.Json.Nodes.JsonNode.Parse(saved)!;
        Check(older["World"]!.AsObject().Remove("Npcs"));
        SaveGame.FromJson(older.ToJsonString()).Restore(Parts(other));
        Check(live is [null, null] && otherQuests.Trade.Goods.Count == 0);
    }

    internal static void BuyingAndSellingKeroseneUpdatesLantern()
    {
        (WorldStart world, QuestWorld quests, ObjectNatives keeper) = Visit(null, "kerosene");
        var gear = new PlayerGear(0) { Inventory = world.Inventory };
        keeper.Call("AddItem", [false, "kerosene", 0, 1]);
        keeper.Trade(() => { });
        Check(quests.Trade.Exchange(One("kerosene"), None) && gear.Kerosene == 1);
        Check(quests.Trade.Exchange(None, One("kerosene")) && gear.Kerosene == 0);
    }

    private static (WorldStart, QuestWorld, ObjectNatives) Visit(WorldStart? world, string item = "bread")
    {
        var host = new ScriptHost(GameClock.NewGame(), _ => { });
        if (world == null)
        {
            world = new WorldStart(new WorldDefinition("w.bin", new Dictionary<string, string>()), _ => [], host.Trace);
            world.Quests = new QuestWorld(world, host, new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>(), _ => null, () => [], host.Trace);
            world.Quests.Trade.TermsOf = _ => TradeTerms.Parse("<Extras><Properties><sellf1>70</sellf1><buyf1>250</buyf1></Properties></Extras>");
            world.Inventory = new Inventory(ItemCatalog.Parse(ItemsXml.Replace("bread", item, StringComparison.Ordinal)), PlayerState.FromExtras("<Extras><Properties><money type=\"int\">1000</money></Properties></Extras>"), [])
            { Prices = ItemPrices.Parse(PricesXml.Replace("bread", item, StringComparison.Ordinal)) };
        }
        return (world, world.Quests!, ObjectTests.Room([], world).Find("box")!);
    }

    // ENG-74: two shops with the same script. Each rolls its goods at the first use of the day.
    internal static void Shops()
    {
        var ticks = new Dictionary<string, int> { ["a.isc"] = 0, ["b.isc"] = 0 };
        (WorldStart world, QuestWorld quests) = Houses(ticks);
        quests.AddSceneActors([Keeper("food.xml")], "a.isc");
        quests.AddSceneActors([Keeper("cloth.xml")], "b.isc");
        quests.AddSceneActors([Keeper("food.xml")], "a.isc"); // The second visit.
        QuestActor food = quests.Actors.Single(a => a.Scene == "a.isc"), cloth = quests.Actors.Single(a => a.Scene == "b.isc");
        // A quest that asks for a name does not get the shopkeeper.
        Check(food.IsSalesman && quests.Find("pers_salesman") == null);

        // Only the one in the player's house goes on.
        world.PlayerScene = "a.isc";
        quests.Advance(5.5);
        Check(ticks["a.isc"] == 5 && ticks["b.isc"] == 0);
        world.PlayerScene = WorldStart.OutdoorScene;
        quests.LeaveHouse("a.isc");
        quests.Advance(1000);
        Check(ticks["a.isc"] == 5 && ticks["b.isc"] == 0);
        world.PlayerScene = "a.isc";
        quests.Advance(2);
        Check(ticks["a.isc"] is 6 or 7);

        int player = world.FindActor("player");
        Check(quests.Use(food.Handle, player) && food.TradeStock is [{ Name: "bread", Count: 2 }] && cloth.TradeStock.Count == 0);
        Check(quests.Trade.Exchange(One("bread"), None));
        quests.Trade.Close();
        Check(quests.Use(food.Handle, player) && quests.Trade.Goods is [{ Name: "bread", Count: 1 }]);
        quests.Trade.Close();
        world.PlayerScene = "b.isc";
        Check(quests.Use(cloth.Handle, player) && quests.Trade.Goods is [{ Name: "powder", Count: 1 }]);
        quests.Trade.Close();

        // While everybody says the same thing the shopkeeper says it too, and trades again afterwards.
        world.TalkInstead = () => new FixedTalk("Go.", ["No.", "Yes."]);
        Check(quests.Use(cloth.Handle, player) && !quests.Trade.IsOpen && quests.Speaker == cloth.Handle);
        Check(quests.Dialogue is { IsOpen: true, Message: "Go.", NpcName: "Shopkeeper", Photo: "ui/NPC_Citizen1.png", Replies.Count: 2 });
        quests.Dialogue.Choose(1);
        Check(!quests.Dialogue.IsOpen && !quests.Trade.IsOpen && quests.Speaker == null);
        world.TalkInstead = null;
        Check(quests.Use(cloth.Handle, player) && quests.Trade.IsOpen);
        quests.Trade.Close();

        string saved = SaveGame.Capture(Parts(world), null).ToJson();
        (WorldStart other, QuestWorld loaded) = Houses([]);
        SaveGame.FromJson(saved).Restore(Parts(other));
        QuestActor again = loaded.Actors.Single(a => a.Scene == "a.isc");
        loaded.AddSceneActors([Keeper("food.xml")], "a.isc");
        other.PlayerScene = "a.isc";
        Check(loaded.Actors.Count(a => a.Scene == "a.isc") == 1 && again.TradeStock is [{ Name: "bread", Count: 1 }]);
        Check(loaded.Use(again.Handle, other.FindActor("player")) && loaded.Trade.Goods is [{ Count: 1 }]);
        loaded.Trade.Close();
        // An older save has no goods for anybody.
        var older = System.Text.Json.Nodes.JsonNode.Parse(saved)!;
        foreach (var actor in older["Quests"]!["Actors"]!.AsArray()) actor!.AsObject().Remove("Stock");
        SaveGame.FromJson(older.ToJsonString()).Restore(Parts(other));
        Check(loaded.Actors.Single(a => a.Scene == "a.isc").TradeStock.Count == 0);

        static ScenePlacedActor Keeper(string extras) => new("pers_salesman", extras, "salesman.bin", Vector3.Zero, Vector3.UnitX, "pt_salesman");
    }

    internal static void Householders()
    {
        (_, QuestWorld quests) = Houses([]);
        ScenePlacedActor boy = new("pers_boy", "disp_idler.xml", "disp_idler.bin", Vector3.Zero, Vector3.UnitX, "pt_1");
        ScenePlacedActor[] boys = [boy, boy with { Point = "pt_2" }];
        quests.AddSceneActors(boys, "a.isc");
        quests.AddSceneActors(boys, "a.isc");
        Check(quests.Actors.Count(a => a.IsHouseholder && !a.IsSalesman) == 2 && quests.Find("pers_boy") == null);
    }

    // ENG-84: a bull of the town idles only for a player who is there, however many hours pass at once.
    internal static void Bulls()
    {
        int clips = 0;
        var host = new ScriptHost(GameClock.NewGame(), _ => { });
        var world = new WorldStart(new WorldDefinition("w.bin", new Dictionary<string, string>()), _ => [], host.Trace) { PlayerScene = "a.isc" };
        var quests = new QuestWorld(world, host, new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>
        {
            ["bull.bin"] = (_, n) => new QuestScript(() => n.Run(Idle(n)))
        }, _ => null, () => [], host.Trace);
        quests.AddSceneActors([new("pers_bull", "bull.xml", "bull.bin", Vector3.Zero, Vector3.UnitX, "pt_bull1")]);
        quests.Advance(5100);
        Check(clips == 1);
        world.PlayerScene = WorldStart.OutdoorScene;
        quests.Advance(10);
        Check(clips is 6 or 7);

        IEnumerable<QuestWait> Idle(QuestNatives natives)
        {
            while (true)
            {
                clips++;
                yield return natives.AwaitAnimation();
            }
        }
    }

    private static SaveParts Parts(WorldStart world) => new(world.Quests!.Host, null, world, world.Inventory!.State, new PlayerGear(0), []);

    // Counts the seconds of each shopkeeper by its scene.
    private static (WorldStart, QuestWorld) Houses(Dictionary<string, int> ticks)
    {
        var host = new ScriptHost(GameClock.NewGame(), _ => { }, new Dictionary<int, string> { [531556] = "Shopkeeper", [531557] = "Sells things" });
        var world = new WorldStart(new WorldDefinition("w.bin", new Dictionary<string, string>()), _ => [], host.Trace);
        var factories = new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>
        {
            ["disp_idler.bin"] = (_, _) => new QuestScript(() => { }),
            ["salesman.bin"] = (_, n) =>
            {
                object?[] group = [-1];
                return new QuestScript(() => { group[0] = -1; n.Call("SetTimer", [10, 1f]); },
                    Timer: _ => ticks[n.Actor.Scene] = ticks.GetValueOrDefault(n.Actor.Scene) + 1,
                    Use: _ =>
                    {
                        if (group[0] is not int day || day != host.Clock.Day)
                        {
                            group[0] = host.Clock.Day;
                            n.Call("ClearSubContainer", [0]);
                            object?[] asked = ["food", null];
                            n.Method("HasProperty", n.Actor.Handle, asked);
                            if (asked[1] is not true) n.Call("AddItem", [false, "powder", 0]);
                            else
                            {
                                n.Call("GetProperty", asked);
                                n.Method("AddItem", n.Actor.Handle, [false, "BREAD", 0, asked[1]]);
                            }
                        }
                        n.Call("DoTrade", []);
                    },
                    Dispatch: (id, handler, _) =>
                    {
                        if ((id, handler) is not (0, 11)) return false;
                        n.Call("StopTrade", []);
                        return true;
                    },
                    Locals: () => [group]);
            }
        };
        world.Quests = new QuestWorld(world, host, factories, _ => null, () => [], host.Trace)
        {
            PropertiesOf = extras => extras == "food.xml" ? new Dictionary<string, object> { ["food"] = 2 } : new Dictionary<string, object>()
        };
        world.Inventory = new Inventory(ItemCatalog.Parse(ItemsXml), PlayerState.FromExtras("<Extras><Properties><money type=\"int\">1000</money></Properties></Extras>"), [])
        { Prices = ItemPrices.Parse(PricesXml) };
        return (world, world.Quests);
    }

    internal static void Barter()
    {
        var host = new ScriptHost(GameClock.NewGame(), _ => { });
        var world = new WorldStart(new WorldDefinition("w.bin", new Dictionary<string, string>()), _ => [], host.Trace);
        var factories = new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>
        {
            ["citizen_test.bin"] = (_, n) => new QuestScript(() =>
                {
                    // The start routine of the real scripts: empty the sub-container, then roll the goods in.
                    n.Call("ClearSubContainer", [0]);
                    n.Call("AddItem", [false, "bread", 0]);
                    n.Call("AddItem", [false, "bread", 0]);
                    n.Call("AddItem", [false, "stone", 0, 3]);
                },
                Use: _ => n.Call("DoTrade", []),
                Dispatch: (group, id, args) =>
                {
                    if ((group, id, args) is not (0, 11, [int])) return false;
                    n.Call("StopTrade", []);
                    return true;
                })
        };
        var quests = new QuestWorld(world, host, factories, extras => extras == "t.xml" ? "citizen_test.bin" : null, () => [], host.Trace);
        world.Quests = quests;
        PlayerState state = PlayerState.FromExtras("<Extras><Properties><money type=\"int\">400</money></Properties></Extras>");
        var inventory = new Inventory(ItemCatalog.Parse(ItemsXml), state, [new ItemAmount("powder", 2)]) { Prices = ItemPrices.Parse(PricesXml) };
        world.Inventory = inventory;
        quests.Streets = new StreetMap([new StreetRegion(0, Vector3.Zero, 1000, [Vector3.Zero])]);
        world.Method("SetRegionActorCount", WorldStart.OutdoorScene, [0, "pers_t", "t.xml", 1]);
        world.PlayerScene = WorldStart.OutdoorScene;
        quests.PlayerPosition = Vector3.Zero;
        quests.Advance(0.1);
        QuestActor citizen = quests.StreetActors.Single();
        // Only the street citizen's own start routine fills the goods; identical calls stack.
        Check(citizen.TradeStock.SequenceEqual([new ItemAmount("bread", 2), new ItemAmount("stone", 3)]));
        Check(!quests.Trade.IsOpen && !quests.Trade.Exchange(One("bread"), None));

        int player = world.FindActor("player");
        Check(quests.Use(citizen.Handle, player) && quests.Trade.IsOpen && quests.Trade.Actor == citizen);
        Check(quests.Trade.Goods.Count == 2);
        // The window blocks a second use.
        Check(!quests.Use(citizen.Handle, player));

        // For money: the difference of the whole exchange is paid. Without a price, enough money or goods nothing changes.
        QuestTrade trade = quests.Trade;
        Check(trade.Purse == 400 && trade.PriceOf("bread", true) == 150 && trade.PriceOf("Money", true) == null && trade.PriceOf("stone", true) == null);
        Check(!trade.Exchange(None, None) && !trade.Exchange(One("bread", 3), None) && !trade.Exchange(One("stone"), None) && !trade.Exchange(None, One("powder", 3)) &&
            !trade.Exchange(None, One("Money")) && !trade.Exchange(One("bread", 0), None) && state.Money == 400 && trade.Exchanges == 0);
        Check(trade.Exchange(One("bread", 2), One("powder")) && inventory.Count("bread") == 2 && inventory.Count("powder") == 1 && state.Money == 120);
        Check(citizen.TradeStock.SequenceEqual([new ItemAmount("stone", 3), new ItemAmount("powder", 1)]));
        Check(trade.Exchange(None, One("bread")) && state.Money == 270 && !trade.Exchange(One("bread", 2), None));
        // The bread it was sold can be bought again only with money for it.
        state.Money = 100;
        Check(!trade.Exchange(One("bread"), One("powder")) && inventory.Count("powder") == 1 && state.Money == 100);
        Check(trade.Exchanges == 2);

        // Closing sends handler 11 of group 0, whose script calls StopTrade; the citizen can then be used again.
        quests.Trade.Close();
        Check(!quests.Trade.IsOpen && quests.Requests.Contains("Dispatch actor=" + citizen.Handle + " group=0 handler=11") &&
            quests.Requests.Contains($"Trade closed actor={citizen.Handle} exchanges=2"));
        // A swap: goods for goods, the money stays and what is offered beyond the cost is lost.
        trade.TermsOf = extras => TradeTerms.Parse(extras == "t.xml" ? "<Extras><Properties><barter>5</barter></Properties></Extras>" : "");
        Check(quests.Use(citizen.Handle, player) && trade.IsOpen && trade.Terms.BarterProfile == 5 && trade.Purse == 0);
        Check(trade.PriceOf("powder", false) == 3 && trade.PriceOf("powder", true) == null && trade.PriceOf("stone", true) == 2 && trade.PriceOf("bread", false) == null);
        Check(!trade.Exchange(One("stone"), None) && !trade.Exchange(One("stone", 2), One("powder")));
        Check(trade.Exchange(One("stone"), One("powder")) && inventory.Count("stone") == 1 && inventory.Count("powder") == 0 && state.Money == 100);
        // A citizen that leaves the street takes the window with it.
        world.Method("RemoveAllRegionActors", WorldStart.OutdoorScene, [0]);
        quests.Advance(0.1);
        Check(!quests.Trade.IsOpen);
    }

    private static readonly Dictionary<string, int> None = [];

    private static Dictionary<string, int> One(string name, int count = 1) => new() { [name] = count };

    private static void Check(bool condition)
    {
        if (!condition) throw new InvalidOperationException("Failed assertion.");
    }
}
