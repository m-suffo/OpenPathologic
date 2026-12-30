using System.Numerics;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Scenes;

namespace OpenPathologic.Runtime.Tests;

// ENG-33 D1-AA: a save of a synthetic game is read back into a second game that has just run its start. The two games must
// then hold identical data and continue the same way. All scripts are C# delegates.
internal static class SaveTests
{
    private static readonly ScenePoint Fire = new("pt_fire", new Vector3(10, 2, 30), Vector3.UnitX);

    private sealed class Game
    {
        internal List<string> Lines { get; } = [];
        internal List<int> Fired { get; } = [];
        internal ScriptHost Host { get; set; } = null!;
        internal ScriptHost SceneHost { get; set; } = null!;
        internal WorldStart World { get; set; } = null!;
        internal QuestWorld Quests { get; set; } = null!;
        internal PlayerState Player { get; set; } = null!;
        internal PlayerGear Gear { get; set; } = null!;
        internal ObjectRoom Room { get; set; } = null!;
        internal QuestNatives? Child { get; set; }
        internal int Counter { get; set; }
        internal object?[] Slots { get; set; } = new object?[2];

        internal ItemUse? Items { get; set; }

        internal SaveParts Parts => new(Host, SceneHost, World, Player, Gear, [Room], Items,
            Items == null ? null : _ => ItemUseTests.TinctureScript(5f, 0.1f));
    }

    // A new game: the world start has run and placed one quest, which placed one scripted child with a repeating timer.
    private static Game NewGame()
    {
        var game = new Game();
        var strings = new Dictionary<int, string> { [100] = "Заметка" };
        var clock = GameClock.NewGame();
        game.Host = new ScriptHost(clock, game.Lines.Add, strings);
        game.Host.Run(new SceneScript(() => { game.Host.SetTimeEvent(1, 8); game.Host.SetTimeEvent(2, 12); }, (id, _) => game.Fired.Add(id)));
        game.SceneHost = new ScriptHost(GameClock.NewGame(), _ => { });
        game.SceneHost.Run(new SceneScript(() => game.SceneHost.SetTimeEvent(9, 7), (id, _) => game.Fired.Add(id)));
        var world = new WorldDefinition("w.bin", new Dictionary<string, string> { ["lab"] = "lab.isc", ["inn"] = InnScene, ["house"] = HouseScene });
        game.World = new WorldStart(world, _ => [Fire], game.Host.Trace, seed: 3);
        var scripts = new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>
        {
            ["quest.bin"] = (_, n) => new QuestScript(() =>
            {
                Call(n, "AddActor", null, "child", "outdoor", Fire.Position, Fire.Direction, "child.xml");
                Call(n, "AddActor", null, "gone", "outdoor", Vector3.One, Vector3.UnitZ, "gone.xml");
                object?[] root = [null];
                n.Call("GetDiaryRoot", root);
                object?[] entry = [null, 11, 2, 100];
                n.Call("CreateDiaryEntry", entry);
                n.Method("AddChild", root[0], [entry[0]]);
            }, text => Call(n, "SetVariable", "last_text", text)),
            ["child.bin"] = (_, n) =>
            {
                game.Child = n;
                int local = 0;
                // The slot arrays the importer exposes through Locals: filled by the timer only, so only a restore can bring them back.
                game.Slots = new object?[2];
                object?[] slots = game.Slots;
                return new QuestScript(() =>
                {
                    Call(n, "SetVariable", "child_started", 1);
                    Call(n, "SetTimer", 1, 5.0);
                }, Timer: _ =>
                {
                    object? ticks = Call(n, "GetVariable", "ticks", null)[1];
                    Call(n, "SetVariable", "ticks", (int)ticks! + 1);
                    game.Counter = ++local;
                    slots[0] = (int)ticks + 1;
                    slots[1] = "seen";
                }, Locals: () => [slots]);
            },
            ["gone.bin"] = (_, _) => new QuestScript(() => { }),
            ["inn.bin"] = (_, n) => Inn(n),
            ["scene_normal.bin"] = (_, n) => House(n),
            ["thing.bin"] = (_, n) => Thing(n),
            ["salesman_kabak.bin"] = (_, _) => new QuestScript(() => { })
        };
        game.Quests = new QuestWorld(game.World, game.Host, scripts,
            extras => extras switch { "child.xml" => "child.bin", "gone.xml" => "gone.bin", "barman.xml" => "salesman_kabak.bin", "item_bread_steal.xml" => "thing.bin", _ => null }, () => [Fire], game.Host.Trace)
        {
            ScriptOfScene = scene => scene == InnScene ? "inn.bin" : null,
            PropertiesOf = path => path == HouseScene ? new Dictionary<string, object> { ["nailed"] = 0 } : new Dictionary<string, object>()
        };
        game.World.Quests = game.Quests;
        game.Player = PlayerState.FromExtras("<Extras><Properties><money type=\"int\">100</money></Properties></Extras>");
        game.World.Inventory = new Inventory(ItemCatalog.Parse(InventoryTests.ItemsXml.Replace("</Items>",
            "<Item ID=\"35\" Name=\"jam\" MaxStackSize=\"9\"><Properties><Category type=\"int\">3</Category></Properties></Item>" +
            "<Item ID=\"1008\" Name=\"glove\" MaxStackSize=\"1\"><Properties><Category type=\"int\">1</Category><Group type=\"int\">4</Group></Properties></Item></Items>",
            StringComparison.Ordinal), GearXml), game.Player, [new ItemAmount("bread", 2)]);
        game.Gear = new PlayerGear(30) { Finder = new Plaguefinder(1, 100) };
        game.Room = ObjectTests.Room(game.Lines, game.World, strings);
        game.World.Call("AddBlankActor", [null, "outdoor", "quest", "quest.bin"]);
        return game;
    }

    private const string GearXml = """
        <Items>
          <Item ID="10000" Name="Scalpel" MaxStackSize="1"><Properties><Category type="int">0</Category><Weapon>scalpel</Weapon></Properties></Item>
          <Item ID="10001" Name="Knife" MaxStackSize="1"><Properties><Category type="int">0</Category><Weapon>knife</Weapon></Properties></Item>
        </Items>
        """;

    internal static void GroundItems()
    {
        // ENG-43s (provisional): stacks left on the ground come back with the save; a save without them clears what lay about.
        Game saved = NewGame();
        Inventory inventory = saved.World.Inventory!;
        Check(inventory.Add("powder", 2) && inventory.Drop("bread", "lab.isc", new Vector3(1, 0.25f, -3)) is { Id: 1 } &&
            inventory.Drop("powder", "outdoor", new Vector3(4, 5, 6)) is { Id: 2 });
        string json = Dump(saved);
        Check(json.Contains("\"Ground\"", StringComparison.Ordinal));

        Game loaded = NewGame();
        Check(loaded.World.Inventory!.Drop("bread", "lab.isc", Vector3.One) != null);
        long version = loaded.World.Inventory.Ground.Version;
        SaveGame.FromJson(json).Restore(loaded.Parts);
        Inventory again = loaded.World.Inventory;
        Check(again.Ground.Version > version);
        Check(again.Ground.All is [{ Id: 1, Scene: "lab.isc", Stack: { Name: "bread", Count: 2 } }, { Id: 2, Scene: "outdoor", Stack: { Name: "powder", Count: 2 } }] &&
            again.Ground.Find(1)!.Position == new Vector3(1, 0.25f, -3) && again.Count("bread") == 0 && again.Count("powder") == 0);
        Check(Dump(loaded) == json);
        Check(again.PickUp(1) && again.Drop("bread", "lab.isc", Vector3.Zero)!.Id == 3);

        // A save from before the ground (no field) loads with nothing lying about; a bad stack is refused.
        System.Text.Json.Nodes.JsonNode node = System.Text.Json.Nodes.JsonNode.Parse(json)!;
        Check(node["Inventory"]!.AsObject().Remove("Ground"));
        Game legacy = NewGame();
        Check(legacy.World.Inventory!.Drop("bread", "lab.isc", Vector3.One) != null);
        version = legacy.World.Inventory.Ground.Version;
        SaveGame.FromJson(node.ToJsonString()).Restore(legacy.Parts);
        Check(legacy.World.Inventory.Ground.All.Count == 0 && legacy.World.Inventory.Ground.Version > version);
        string Edited(Action<System.Text.Json.Nodes.JsonObject> edit)
        {
            System.Text.Json.Nodes.JsonNode copy = System.Text.Json.Nodes.JsonNode.Parse(json)!;
            edit(copy["Inventory"]!["Ground"]![0]!.AsObject());
            return copy.ToJsonString();
        }
        Throws<MalformedDataException>(() => SaveGame.FromJson(Edited(ground => ground["Name"] = "absent")).Restore(NewGame().Parts));
        Throws<MalformedDataException>(() => SaveGame.FromJson(Edited(ground => ground["Count"] = 0)).Restore(NewGame().Parts));
        Throws<MalformedDataException>(() => SaveGame.FromJson(Edited(ground => ground["Id"] = 2)).Restore(NewGame().Parts));
    }

    internal static void Equipment()
    {
        // ENG-43g: the weapon, the worn clothes and what the player took from and left in a container come back with the save.
        Game saved = NewGame();
        Inventory inventory = saved.World.Inventory!;
        Check(inventory.Add("Scalpel", 1) && inventory.Add("Knife", 1) && inventory.Add("glove", 1) && inventory.Add("powder", 2));
        Check(saved.Gear.ToggleEquipped(inventory, "Scalpel") && saved.Gear.ToggleEquipped(inventory, "Knife") && saved.Gear.ToggleEquipped(inventory, "glove"));
        ItemContainer drawer = inventory.Container("lab.isc", "drawer", [new ItemRoll("bread", 1, 1)]);
        Check(drawer.Items.Count == 1 && drawer.Take(0) && drawer.Put("powder", 2) && drawer.Items is [{ Name: "powder", Count: 2 }]);
        string json = Dump(saved);
        Check(json.Contains("\"Weapon\": \"Knife\"", StringComparison.Ordinal));

        Game loaded = NewGame();
        Check(loaded.World.Inventory!.Add("Scalpel", 1) && loaded.Gear.ToggleEquipped(loaded.World.Inventory, "Scalpel"));
        SaveGame.FromJson(json).Restore(loaded.Parts);
        Check(loaded.Gear.Weapon == "Knife" && loaded.Gear.Clothes is { Count: 1 } worn && worn[4] == "glove" && !loaded.Gear.IsEquipped("Scalpel"));
        ItemContainer again = loaded.World.Inventory.Container("lab.isc", "drawer", [new ItemRoll("bread", 1, 1)]);
        Check(again.Items is [{ Name: "powder", Count: 2 }] && loaded.World.Inventory.Count("bread") == saved.World.Inventory!.Count("bread"));
        Check(Dump(loaded) == json);

        // A save from before equipment (no Gear) gives the scalpel (carried in this save) and no clothes.
        System.Text.Json.Nodes.JsonObject oldNode = System.Text.Json.Nodes.JsonNode.Parse(json)!.AsObject();
        Check(oldNode.Remove("Gear"));
        string old = oldNode.ToJsonString();
        Check(!old.Contains("\"Gear\"", StringComparison.Ordinal));
        Game legacy = NewGame();
        Check(legacy.World.Inventory!.Add("Knife", 1) && legacy.Gear.ToggleEquipped(legacy.World.Inventory, "Knife") && legacy.World.Inventory.Add("glove", 1) &&
            legacy.Gear.ToggleEquipped(legacy.World.Inventory, "glove"));
        SaveGame.FromJson(old).Restore(legacy.Parts);
        Check(legacy.Gear.Weapon == "Scalpel" && legacy.Gear.Clothes.Count == 0);

        // Equipment the inventory does not hold, or in the wrong slot, is refused.
        string bogus = json.Replace("\"Knife\"", "\"powder\"", StringComparison.Ordinal);
        Throws<MalformedDataException>(() => SaveGame.FromJson(bogus).Restore(NewGame().Parts));
        string wrongGroup = json.Replace("\"Group\": 4", "\"Group\": 2", StringComparison.Ordinal);
        Throws<MalformedDataException>(() => SaveGame.FromJson(wrongGroup).Restore(NewGame().Parts));
    }

    internal static void ItemEffects()
    {
        // ENG-43p: a tincture still running in game hours is saved as its item and start time. The load gives the player exactly the
        // saved stats (the instant part is not repeated) and the script goes on to the same end as the one that never stopped.
        Game saved = NewGame();
        saved.Items = new ItemUse(saved.World.Inventory!);
        saved.Player.Health = 0.5;
        saved.Player.Tiredness = 0.8;
        saved.Host.Clock.Advance(TimeSpan.FromHours(2));
        Check(saved.Items.TryUse("bread", ItemUseTests.TinctureScript(5f, 0.1f), saved.Host) && saved.Items.Pending == 1);
        saved.Host.Clock.Advance(TimeSpan.FromHours(1.5));
        saved.Items.Step();
        double health = saved.Player.Health, tiredness = saved.Player.Tiredness;
        Check(Math.Abs(health - 0.6) < 1e-6 && tiredness == 0.8);
        string json = Dump(saved);
        Check(json.Contains("\"Effects\"", StringComparison.Ordinal) && json.Contains("\"Item\": \"bread\"", StringComparison.Ordinal));

        Game loaded = NewGame();
        loaded.Items = new ItemUse(loaded.World.Inventory!);
        SaveGame.FromJson(json).Restore(loaded.Parts);
        Check(loaded.Items.Pending == 1 && loaded.Player.Health == health && loaded.Player.Tiredness == tiredness && loaded.Items.Records.Count == 0);
        Check(Dump(loaded) == json);

        // Both games sleep through the same hours: the loaded one counts them as the original does, up to the end of the five hours.
        foreach (Game game in new[] { saved, loaded })
        {
            game.Player.IsSleeping = true;
            game.Host.Clock.Advance(TimeSpan.FromHours(1));
            game.Items!.Step();
        }
        Check(Math.Abs(saved.Player.Tiredness - 0.7) < 1e-5 && loaded.Player.Tiredness == saved.Player.Tiredness && loaded.Items.Pending == 1);
        foreach (Game game in new[] { saved, loaded })
        {
            game.Host.Clock.Advance(TimeSpan.FromHours(10));
            game.Items!.Step();
        }
        Check(saved.Items.Pending == 0 && loaded.Items.Pending == 0 && Math.Abs(saved.Player.Tiredness - 0.45) < 1e-5 &&
            loaded.Player.Tiredness == saved.Player.Tiredness && loaded.Player.Health == saved.Player.Health);

        // A save whose effect ended holds no effects, and loading an old one clears what runs in the game that loads it.
        saved.Player.IsSleeping = false;
        Check(Dump(saved).Contains("\"Effects\": null", StringComparison.Ordinal));
        System.Text.Json.Nodes.JsonObject oldNode = System.Text.Json.Nodes.JsonNode.Parse(json)!.AsObject();
        Check(oldNode.Remove("Effects"));
        Game other = NewGame();
        other.Items = new ItemUse(other.World.Inventory!);
        Check(other.Items.TryUse("bread", ItemUseTests.TinctureScript(5f, 0.1f), other.Host) && other.Items.Pending == 1);
        SaveGame.FromJson(oldNode.ToJsonString()).Restore(other.Parts);
        Check(other.Items.Pending == 0);

        // A game that cannot run item scripts, or an item it does not have, refuses the save instead of dropping the effect.
        Throws<MalformedDataException>(() => SaveGame.FromJson(json).Restore(NewGame().Parts));
        Game unknown = NewGame();
        unknown.Items = new ItemUse(unknown.World.Inventory!);
        SaveParts blind = unknown.Parts with { ItemScripts = _ => null };
        Throws<MalformedDataException>(() => SaveGame.FromJson(json).Restore(blind));
        // A start time after the saved moment cannot be.
        string future = json.Replace("\"StartTicks\": ", "\"StartTicks\": 9", StringComparison.Ordinal);
        Game late = NewGame();
        late.Items = new ItemUse(late.World.Inventory!);
        Throws<MalformedDataException>(() => SaveGame.FromJson(future).Restore(late.Parts));
    }

    // Everything a player could have changed between the start and a save.
    private static void Play(Game game)
    {
        game.Host.Advance(TimeSpan.FromHours(3));
        game.SceneHost.Advance(TimeSpan.FromHours(3));
        game.World.Call("SetVariable", ["stage", 4]);
        game.World.Call("SetVariable", ["ratio", 0.5f]);
        game.World.Call("SetVariable", ["name", "Eva"]);
        game.World.Call("SetVariable", ["flag", true]);
        game.World.Call("SetVariable", ["spot", Vector3.One]);
        object?[] map = [null];
        game.World.Method("GetMap", WorldStart.OutdoorScene, map);
        game.World.Method("AddMark", map[0], ["m", "pt_fire", 1, 100, 6f]);
        int door = game.World.FindActor("lab@door1");
        game.World.Method("SetProperty", door, ["locked", true]);
        game.World.Call("irand", [null, 100]);
        game.World.Call("RandOneOf", [null, 1, 1, 1, "a", "b", "c"]);
        game.Quests.Advance(12);
        game.Quests.Find("child")!.UpdatePose(new Vector3(4, 5, 6), Vector3.UnitZ);
        Call(game.Child!, "RemoveActor", game.Quests.Find("gone")!.Handle);
        game.AddItems();
        game.World.Quests!.Send("quest", "hello");
        game.Room.Find("box")!.SetProperty("state", 3);
        game.Room.Find("box")!.Call("SetVisibility", [false]);
        game.Player.Advance(TimeSpan.FromHours(2));
        game.Gear.Toggle(false);
        game.Gear.Finder.Toggle();
    }

    private static void AddItems(this Game game)
    {
        Inventory inventory = game.World.Inventory!;
        Check(inventory.Add("powder", 2));
        Check(inventory.Remove("bread", 1));
        // A dragged stack changes the order of the saved stacks: bread (first) goes after the new jam.
        Check(inventory.Add("jam", 1) && inventory.Move("bread", "jam") && inventory.Stacks[^1].Name == "bread" && inventory.Stacks[^2].Name == "jam");
        ItemContainer drawer = inventory.Container("lab.isc", "drawer", [new ItemRoll("powder", 2, 1), new ItemRoll("bread", 2, 3)]);
        Check(drawer.Items.Count <= 2);
    }

    // The same data in both games: the JSON of a capture is complete, so equal JSON is equal state.
    private static string Dump(Game game) =>
        SaveGame.Capture(game.Parts, new SaveLocation("outdoor", new Vector3(1, 2, 3), 0.5f, -0.25f)).ToJson();

    internal static void Heroes()
    {
        Game game = NewGame();
        Check(SaveGame.FromJson(Dump(game)).Hero == Protagonist.Bachelor);
        game.World.Call("SetVariable", ["branch", 1]);
        Check(SaveGame.FromJson(Dump(game)).Hero == Protagonist.Haruspex);
        game.World.Call("SetVariable", ["branch", 2]);
        Check(SaveGame.FromJson(Dump(game)).Hero == Protagonist.Klara);
    }

    internal static void Subsets()
    {
        Game game = NewGame();
        WorldStart world = game.World;
        const string house = "dt_house_1_07";
        int handle = world.FindActor(house);
        Check(handle != 0);
        world.Method("EnableSubsets", WorldStart.OutdoorScene, [1, 200, false, false]);
        world.Method("EnableSubsets", WorldStart.OutdoorScene, [1, 100, false, true]);
        TownSubsets dawn = TownSubsets.Read(world.Variables);
        Check(dawn.IsVisible("a", 1, 100) && !dawn.IsLit(1) && !dawn.IsVisible("a", 1, 200));
        world.Method("EnableSubsets", WorldStart.OutdoorScene, [1, 100, true, true]);
        world.Method("EnableSubsets", WorldStart.OutdoorScene, [16, 200, true, false]);
        world.Method("EnableSubsets", "lab.isc", [1, 200, true, false]);
        world.Method("EnableSubset", handle, [200, true]);
        Game loaded = NewGame();
        SaveGame.FromJson(Dump(game)).Restore(loaded.Parts);
        TownSubsets restored = TownSubsets.Read(loaded.Room.Variables);
        Check(restored == TownSubsets.Read(world.Variables) && restored.IsLit(1) && !restored.IsLit(16));
        Check(restored.IsVisible("b", 16, 200) && !restored.IsVisible("a", 1, 200) && restored.IsVisible(house, null, 200));
        loaded.World.Method("EnableSubsets", WorldStart.OutdoorScene, [16, 200, false, false]);
        loaded.World.Method("EnableSubset", loaded.World.FindActor(house), [200, false]);
        TownSubsets cleared = TownSubsets.Read(loaded.World.Variables);
        Check(!cleared.IsVisible("b", 16, 200) && !cleared.IsVisible(house, null, 200) && cleared.IsVisible("b", 16, 201));
    }

    internal static void RoundTrip()
    {
        Game saved = NewGame();
        Play(saved);
        string json = Dump(saved);
        SaveGame file = SaveGame.FromJson(json);
        Check(file.Location is { Scene: "outdoor", Yaw: 0.5f } place && place.Position == new Vector3(1, 2, 3));
        Check(file.Elapsed == saved.Host.Clock.Elapsed);

        Game loaded = NewGame();
        file.Restore(loaded.Parts);
        Check(Dump(loaded) == json);
        Check(loaded.Host.Clock.Elapsed == TimeSpan.FromHours(9) && loaded.Host.PendingEvents is [(2, _)]);
        Check(loaded.SceneHost.Clock.Elapsed == TimeSpan.FromHours(9) && loaded.SceneHost.PendingEventCount == 0);
        Check(loaded.World.Variables["stage"] is 4 && loaded.World.Variables["ratio"] is 0.5f && loaded.World.Variables["name"] is "Eva" &&
            loaded.World.Variables["flag"] is true && loaded.World.Variables["spot"] is Vector3 v && v == Vector3.One);
        Check(loaded.World.Marks["m"] is { Locator: "pt_fire", TextId: 100, Hours: 6f });
        Check(loaded.Room.Find("lab@door1")!.GetProperty("locked") == 1);
        Check(loaded.World.Inventory!.Count("powder") == 2 && loaded.World.Inventory.Count("bread") == 1);
        Check(string.Join(',', loaded.World.Inventory.Stacks.Select(stack => stack.Name)) == "powder,jam,bread");
        Check(loaded.Player.Money == saved.Player.Money && loaded.Player.Hunger == saved.Player.Hunger && loaded.Gear is { IsLanternOn: true, Kerosene: 29, Finder: { IsOn: true, Charge: 95 } });
        Check(loaded.Quests.Diary.Entries is [{ Id: 11, Text: "Заметка" }] && loaded.Quests.Diary.UpdateCount == saved.Quests.Diary.UpdateCount);
        Check(loaded.Quests.Now == 12 && loaded.Quests.Find("gone") == null && loaded.Quests.Actors.Count(a => a.IsRemoved) == 1);
        QuestActor child = loaded.Quests.Find("child")!;
        Check(child.Position == new Vector3(4, 5, 6) && child.Handle == saved.Quests.Find("child")!.Handle && child.IsScripted);
        Check(loaded.Room.Find("box") is { IsVisible: false } box && box.GetProperty("state") == 3);

        // Both games go on the same way: events, timers, random draws and the stock of a container rolled after the save.
        foreach (Game game in new[] { saved, loaded })
        {
            game.Fired.Clear();
            game.Host.Advance(TimeSpan.FromHours(4));
            game.Quests.Advance(11);
            game.World.Call("irand", [null, 1000]);
            game.World.Inventory!.Container("lab.isc", "cabinet", [new ItemRoll("powder", 2, 1), new ItemRoll("bread", 3, 3)]);
        }
        Check(saved.Fired.SequenceEqual(loaded.Fired) && loaded.Fired is [2]);
        Check(Dump(loaded) == Dump(saved));
        Check(Equals(loaded.World.Variables["ticks"], 4) && saved.Counter == 4);
    }

    internal static void ScriptLocals()
    {
        // A script's own local variable is not in the save: the loaded child starts counting again, while the world variable
        // that it also writes carries on. This is the stated limit of the format.
        Game saved = NewGame();
        Play(saved);
        Game loaded = NewGame();
        SaveGame.FromJson(Dump(saved)).Restore(loaded.Parts);
        saved.Quests.Advance(5);
        loaded.Quests.Advance(5);
        Check(saved.Counter == 3 && loaded.Counter == 1);
        Check(Equals(saved.World.Variables["ticks"], loaded.World.Variables["ticks"]));
    }

    internal static void Interiors()
    {
        // ENG-77: the script of an inn places a barman, takes his goods into its vectors on leaving and gives them to the next one.
        Game saved = NewGame();
        int others = saved.Quests.Actors.Count;
        saved.Quests.VisitScene(InnScene, "inn.bin", isEntering: true);
        Check(Barman(saved).Position == Fire.Position && Barman(saved).TradeStock is [{ Name: "bread", Count: 3 }]);
        for (int visit = 0; visit < 3; visit++)
        {
            saved.Quests.VisitScene(InnScene, "inn.bin", isEntering: false);
            Check(saved.Quests.Actors.Count == others + 1);
            saved.Quests.VisitScene(InnScene, "inn.bin", isEntering: true);
            Check(saved.Quests.Actors.Count == others + 2 && Barman(saved).TradeStock is [{ Name: "bread", Count: 3 }]);
        }

        // A load in the inn sends him away with his goods; the visit that follows brings him back once.
        saved.World.PlayerScene = InnScene;
        Game loaded = NewGame();
        SaveGame.FromJson(Dump(saved)).Restore(loaded.Parts);
        Check(!loaded.Quests.Actors.Any(actor => actor.IsSalesman && !actor.IsRemoved));
        loaded.Quests.VisitScene(InnScene, "inn.bin", isEntering: true);
        Check(Barman(loaded).TradeStock is [{ Name: "bread", Count: 3 }]);

        // A text reaches the script before the first visit; a scene without an imported script takes none.
        Game closed = NewGame();
        closed.Quests.SendScene("other.isc", "nobody");
        Check(closed.Quests.Actors.Count == others);
        closed.Quests.SendScene(InnScene, "nobody");
        closed.Quests.VisitScene(InnScene, "inn.bin", isEntering: true);
        Check(closed.Quests.Actors.Count == others + 1);

        static QuestActor Barman(Game game) => game.Quests.Actors.Single(actor => actor.IsSalesman && !actor.IsRemoved);
    }

    private const string InnScene = "inn.isc";

    // Slots: whether the barman is here, his handle, and his goods and their amounts while the player is away.
    private static QuestScript Inn(QuestNatives n)
    {
        object?[] slots = [true, null, null, null];
        return new QuestScript(() => { }, Receive: _ => slots[0] = false, Locals: () => [slots], Dispatch: (_, id, _) =>
        {
            if (id == 5 && Equals(slots[0], true))
            {
                object?[] point = Call(n, "GetLocator", "pt_fire", null, null, null);
                Check(Equals(point[1], true) && Equals(Call(n, "GetLocator", "pt_none", null, null)[1], false));
                slots[1] = Call(n, "AddActor", null, "barman", InnScene, point[2], point[3], "barman.xml")[0];
                object? bread = Call(n, "CreateInvItem", [null])[0];
                n.Method("SetItemName", bread, ["bread"]);
                if (slots[2] is not WorldVector kept) n.Method("AddItem", slots[1], [null, bread, 0, 3]);
                else
                    for (int i = 0; i < kept.Count; i++)
                        n.Method("AddItem", slots[1], [null, kept.Get(i), 0, ((WorldVector)slots[3]!).Get(i)]);
            }
            else if (id == 6 && slots[1] != null)
            {
                object?[] count = [null, 0];
                n.Method("GetItemCount", slots[1], count);
                WorldVector items = new("object"), amounts = new("int");
                for (int i = 0; i < (int)count[0]!; i++)
                {
                    object?[] item = [null, i, 0], amount = [null, i, 0];
                    n.Method("GetItem", slots[1], item);
                    n.Method("GetItemAmount", slots[1], amount);
                    items.Add(item[0]);
                    amounts.Add(amount[0]);
                }
                (slots[2], slots[3]) = (items, amounts);
                Call(n, "RemoveActor", slots[1]);
                slots[1] = null;
            }
            return true;
        });
    }

    private const string HouseScene = "house.isc";

    internal static void Houses()
    {
        // ENG-79: the script of an ordinary house puts things on its tables when it starts, and only then.
        Game saved = NewGame();
        saved.World.Inventory!.ExtrasItems = _ => [new ItemAmount("bread", 1)];
        saved.World.PlayerScene = HouseScene;
        saved.Quests.OpenScene("other.isc", "absent.bin");
        saved.Quests.OpenScene(HouseScene, "scene_normal.bin");
        QuestActor[] things = Things(saved);
        Check(things.Length == 3 && things.All(thing => saved.Quests.IsObjectEnabled(thing.Handle)));
        // The handlers of the people are not sent: they would throw here.
        saved.Quests.OpenScene(HouseScene, "scene_normal.bin");
        saved.Quests.VisitScene(HouseScene, "scene_normal.bin", isEntering: true);
        saved.Quests.VisitScene(HouseScene, "scene_normal.bin", isEntering: false);
        Check(Things(saved).SequenceEqual(things));

        int bread = saved.World.Inventory.Count("bread");
        Check(saved.Quests.Use(things[1].Handle, saved.World.FindActor("player")) && saved.World.Inventory.Count("bread") == bread + 1);
        Check(things[1].IsRemoved && saved.Quests.Requests.Any(line => line.Contains("BroadcastSteal scene=house.isc witnesses=", StringComparison.Ordinal)));
        Check(!saved.Quests.Use(things[1].Handle, saved.World.FindActor("player")));

        Game loaded = NewGame();
        SaveGame.FromJson(Dump(saved)).Restore(loaded.Parts);
        loaded.Quests.OpenScene(HouseScene, "scene_normal.bin");
        Check(Things(loaded).Select(thing => (thing.Handle, thing.Position)).SequenceEqual([(things[0].Handle, things[0].Position), (things[2].Handle, things[2].Position)]));
        Check(Things(loaded).All(thing => loaded.Quests.IsObjectEnabled(thing.Handle)));

        // A save from before the house was visited, as every older one: the house is furnished at the next visit.
        Game older = NewGame();
        SaveGame.FromJson(Dump(NewGame())).Restore(older.Parts);
        older.Quests.OpenScene(HouseScene, "scene_normal.bin");
        Check(Things(older).Length == 3);

        static QuestActor[] Things(Game game) => [.. game.Quests.Actors.Where(actor => actor.Extras == "item_bread_steal.xml" && !actor.IsRemoved)];
    }

    // The natives of scene_normal: its property, lots with weights, a turn, and things by type.
    private static QuestScript House(QuestNatives n) => new(() =>
    {
        Check(Equals(Call(n, "GetProperty", "nailed", false)[1], 0));
        Throws<UnsupportedFormatException>(() => Call(n, "RandOneOf", null, "heavy", "bread"));
        for (int i = 0; i < 3; i++)
        {
            object? name = Call(n, "RandOneOf", null, 0, 5, "never", "bread")[0];
            object?[] turn = Call(n, "RandVec2D", 0f, 0f);
            var direction = new Vector3((float)turn[0]!, 0, (float)turn[1]!);
            Check(Math.Abs(direction.Length() - 1) < 1e-5);
            Call(n, "AddActorByType", null, "scripted_container", HouseScene, new Vector3(i + 1, 0, 0), direction, $"item_{name}_steal.xml");
        }
    }, Dispatch: (_, _, _) => throw new InvalidOperationException("The people of a house come from elsewhere."), Locals: () => []);

    // actor_item_steal: the item, then the noise, then the actor goes.
    private static QuestScript Thing(QuestNatives n) => new(() =>
    {
        object?[] geometry = Call(n, "FindGeometry", "object", null);
        n.Method("Enable", geometry[1], [true]);
    }, Use: user =>
    {
        object? item = Call(n, "GetItem", null, 0)[0];
        object?[] added = [false, item, 0, 1];
        n.Method("AddItem", user, added);
        Check(Equals(added[0], true));
        Call(n, "BroadcastSteal", user, HouseScene);
        Call(n, "RemoveActor", n.Actor.Handle);
    }, Locals: () => []);

    internal static void ScriptSlots()
    {
        // The slots the script exposes through Locals come back with the save, even though its entry never sets them.
        Game saved = NewGame();
        Play(saved);
        Check(Equals(saved.Slots[0], 2) && Equals(saved.Slots[1], "seen"));
        Game loaded = NewGame();
        SaveGame.FromJson(Dump(saved)).Restore(loaded.Parts);
        Check(Equals(loaded.Slots[0], 2) && Equals(loaded.Slots[1], "seen"));
    }

    internal static void SafePoints()
    {
        Game game = NewGame();
        Check(SaveGame.UnsafeReason(game.Parts) == null);
        // A conversation in the town, then one in a room.
        object?[] dialogue = [null];
        game.Child!.Call("CreateDialog", dialogue);
        game.Child.Call("DoDialog", dialogue);
        Check(SaveGame.UnsafeReason(game.Parts) == "a conversation is open");
        Throws<InvalidOperationException>(() => SaveGame.Capture(game.Parts, null));
        game.Child.Call("StopDialog", dialogue);
        Check(SaveGame.UnsafeReason(game.Parts) == null);
        game.Player.IsSleeping = true;
        Check(SaveGame.UnsafeReason(game.Parts) == "the player is asleep");
        game.Player.IsSleeping = false;
        // A variable that is not a plain value cannot be written.
        game.World.Call("SetVariable", ["list", new WorldVector("Int")]);
        Throws<UnsupportedFormatException>(() => SaveGame.Capture(game.Parts, null));
    }

    internal static void BadFiles()
    {
        Game game = NewGame();
        string json = SaveGame.Capture(game.Parts, null).ToJson();
        Throws<MalformedDataException>(() => SaveGame.FromJson("{"));
        Throws<MalformedDataException>(() => SaveGame.FromJson("null"));
        Throws<MalformedDataException>(() => SaveGame.FromJson("{\"Version\":1}"));
        Throws<UnsupportedFormatException>(() => SaveGame.FromJson(json.Replace("\"Version\": 1", "\"Version\": 2", StringComparison.Ordinal)));
        // A save made for a game with other parts, and one that names an actor the new game does not have.
        Game other = NewGame();
        other.World.Quests = null;
        Throws<MalformedDataException>(() => SaveGame.FromJson(json).Restore(other.Parts));
        Game renamed = NewGame();
        Call(renamed.Child!, "RemoveActor", renamed.Quests.Find("child")!.Handle);
        string mismatch = json.Replace("\"Name\": \"child\"", "\"Name\": \"other\"", StringComparison.Ordinal);
        Throws<MalformedDataException>(() => SaveGame.FromJson(mismatch).Restore(NewGame().Parts));

        // The file route: written through a temporary file, read back, and a damaged file is refused.
        string path = Path.Combine(Path.GetTempPath(), "openpathologic-save-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            SaveGame.Capture(game.Parts, null).WriteTo(path);
            Check(!File.Exists(path + ".tmp") && SaveGame.ReadFrom(path).ToJson() == json);
            File.WriteAllText(path, json[..(json.Length / 2)]);
            Throws<MalformedDataException>(() => SaveGame.ReadFrom(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static object?[] Call(QuestNatives n, string name, params object?[] arguments)
    {
        n.Call(name, arguments);
        return arguments;
    }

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

    private static SaveParts LanternGame(int seed = 0)
    {
        var host = new ScriptHost(GameClock.NewGame(), _ => { });
        var world = new WorldStart(new WorldDefinition("w.bin", new Dictionary<string, string>()), _ => [], host.Trace, seed: seed);
        var player = PlayerState.FromExtras("<Extras><Properties/></Extras>");
        var inventory = new Inventory(InventoryTests.KeroseneCatalog(), player, [new ItemAmount("kerosene", 2)]);
        world.Inventory = inventory;
        var gear = new PlayerGear(2) { Inventory = inventory, Finder = new Plaguefinder(1, 14) };
        return new SaveParts(host, null, world, player, gear, []);
    }

    private static void Load(SaveParts source, SaveParts target) =>
        SaveGame.FromJson(SaveGame.Capture(source, null).ToJson()).Restore(target);

    // ENG-168: every new game draws other things, and a loaded one goes on with its own. A save from before has no seed and stays as it was.
    internal static void SeedAfterLoad()
    {
        ItemRoll[] rolls = [.. Enumerable.Range(0, 24).Select(_ => new ItemRoll("kerosene", 2, 9))];
        string Roll(SaveParts game, string name) => string.Join(',', game.World.Inventory!.Container("room", name, rolls).Items.Select(item => item.Count));
        SaveParts live = LanternGame(7), loaded = LanternGame(), plain = LanternGame();
        Check(Roll(live, "first") != Roll(plain, "first"));
        Load(live, loaded);
        Check(loaded.World.Seed == 7 && Roll(loaded, "second") == Roll(live, "second"));
        var old = System.Text.Json.Nodes.JsonNode.Parse(SaveGame.Capture(plain, null).ToJson())!;
        Check(old["World"]!.AsObject().Remove("Seed"));
        SaveParts other = LanternGame(7);
        SaveGame.FromJson(old.ToJsonString()).Restore(other);
        Check(other.World.Seed == 0 && Roll(other, "second") == Roll(plain, "second"));
    }

    internal static void LanternBurnAfterLoad()
    {
        SaveParts live = LanternGame(), loaded = LanternGame();
        live.Gear.Toggle(false);
        live.Gear.Burn(4, false);
        Load(live, loaded);
        live.Gear.Burn(2, false);
        loaded.Gear.Burn(2, false);
        Check(live.Gear.Kerosene == 0 && loaded.Gear.Kerosene == 0);
    }

    internal static void DetectorRechargeAfterLoad()
    {
        SaveParts live = LanternGame(), loaded = LanternGame();
        live.Gear.Finder.Toggle();
        live.Gear.Finder.Toggle();
        live.Gear.Finder.Tick(2, false);
        Load(live, loaded);
        live.Gear.Finder.Tick(1, false);
        loaded.Gear.Finder.Tick(1, false);
        Check(live.Gear.Finder.Charge == 10 && loaded.Gear.Finder.Charge == 10);
    }

    internal static void StreetPopulationAfterLoad()
    {
        SaveParts live = LanternGame(), loaded = LanternGame();
        foreach (SaveParts game in new[] { live, loaded })
        {
            var scripts = new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>
            {
                ["citizen.bin"] = (_, _) => new QuestScript(() => { })
            };
            game.World.Quests = new QuestWorld(game.World, game.WorldHost, scripts, _ => "citizen.bin", () => [], game.WorldHost.Trace)
            {
                Streets = new StreetMap([new StreetRegion(0, Vector3.Zero, 1000, [new Vector3(3000, 0, 0)])]),
                PlayerPosition = Vector3.Zero
            };
            game.World.PlayerScene = WorldStart.OutdoorScene;
            game.World.Method("SetRegionActorCount", WorldStart.OutdoorScene, [0, "pers_t", "t.xml", 1]);
        }
        live.World.Method("RemoveAllRegionActors", WorldStart.OutdoorScene, [0]);
        live.World.Method("SetRegionActorCount", WorldStart.OutdoorScene, [0, "pers_t", "t.xml", 2]);
        Load(live, loaded);
        foreach (SaveParts game in new[] { live, loaded })
            for (int frame = 0; frame < 4; frame++) game.World.Quests!.Advance(0.1);
        int expected = live.World.Quests!.StreetActors.Count(), actual = loaded.World.Quests!.StreetActors.Count();
        if (expected != 2 || actual != expected)
            throw new InvalidOperationException($"Citizens: continuous {expected}, loaded {actual}.");
    }

    // ENG-162: a game loaded in a house before the street was ever shown: its resident still sees a theft, and the body of Morlok opens.
    internal static void HouseAfterLoad()
    {
        const string house = "house.isc", morlok = "quest_d1_01_morlok.bin";
        SaveParts live = LanternGame(), loaded = LanternGame();
        foreach (SaveParts game in new[] { live, loaded })
        {
            var scripts = new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>
            {
                ["place"] = (_, n) => new QuestScript(() =>
                {
                    n.Call("AddActor", [null, "morlok", house, Vector3.Zero, Vector3.UnitZ, "m.xml"]);
                    n.Call("AddActor", [null, "resident", house, Vector3.UnitX, Vector3.UnitZ, "r.xml"]);
                }),
                ["icitizen_test.bin"] = (_, _) => new QuestScript(() => { }),
                [morlok] = (_, n) => new QuestScript(() => { }, Dispatch: (group, id, _) =>
                {
                    if (id == 41) n.Call("SetDeathState", []);
                    return id == 41 || (group, id) == (5, 0);
                })
            };
            game.World.Quests = new QuestWorld(game.World, game.WorldHost, scripts, extras => extras == "m.xml" ? morlok : "icitizen_test.bin", () => [], game.WorldHost.Trace)
            { CanSeePlayer = _ => true };
            game.World.PlayerScene = house;
            game.World.Call("AddBlankActor", [null, house, "quest", "place"]);
            Combat.Register(Body(game), "<Extras><Properties><health type=\"float\">0.5</health><armor type=\"int\">50</armor></Properties></Extras>",
                "<Extras><AttackDistance>100</AttackDistance></Extras>");
        }
        live.World.Quests!.Dispatch(Body(live).Handle, -1, 41, 1);
        Check(Body(live).IsDead);
        Load(live, loaded);
        Check(Body(loaded) is { IsDead: true, IsCorpse: true } && loaded.World.Quests!.Use(Body(loaded).Handle, 1));
        Check(loaded.World.Inventory!.Stash(house, "table", [new ItemAmount("kerosene", 1)]).Open([]) is { Witnesses: ["resident"] });

        static QuestActor Body(SaveParts game) => game.World.Quests!.Actors.Single(actor => actor.Name == "morlok");
    }

    internal static void MissingIntervalsAndRegionsLoadAsVersionOne()
    {
        SaveParts live = LanternGame(), loaded = LanternGame();
        live.Gear.Toggle(false);
        live.Gear.Burn(4, false);
        live.Gear.Finder.Tick(2, false);
        var json = System.Text.Json.Nodes.JsonNode.Parse(SaveGame.Capture(live, null).ToJson())!;
        Check(json["Player"]!.AsObject().Remove("LitSeconds") && json["Player"]!.AsObject().Remove("FinderSeconds"));
        Check(json["World"]!.AsObject().Remove("Regions"));
        json["Inventory"]!["Stacks"]![0]!["Count"] = 2;
        loaded.World.Method("SetRegionActorCount", WorldStart.OutdoorScene, [0, "person", "person.xml", 3]);
        SaveGame.FromJson(json.ToJsonString()).Restore(loaded);
        loaded.Gear.Burn(2, false);
        loaded.Gear.Finder.Tick(1, false);
        Check(loaded.World.Inventory!.Count("kerosene") == 1 && loaded.Gear.Finder.Charge == 14 && loaded.World.Regions[0].Single().Count == 3);
        Load(live, loaded);
        Check(loaded.World.Regions.Count == 0);
    }

    internal static void InvalidLanternDetectorOrRegionDataIsRejected()
    {
        SaveParts game = LanternGame();
        game.Gear.Toggle(false);
        game.Gear.Finder.Toggle();
        game.World.Method("SetRegionActorCount", WorldStart.OutdoorScene, [0, "person", "person.xml", 2]);
        string saved = SaveGame.Capture(game, null).ToJson();
        foreach ((string field, int value) in new[] { ("LitSeconds", -1), ("LitSeconds", 6), ("FinderSeconds", 1), ("Kerosene", 101) })
        {
            var json = System.Text.Json.Nodes.JsonNode.Parse(saved)!;
            json["Player"]![field] = value;
            Throws<MalformedDataException>(() => SaveGame.FromJson(json.ToJsonString()).Restore(LanternGame()));
        }
        var invalidRegion = System.Text.Json.Nodes.JsonNode.Parse(saved)!;
        invalidRegion["World"]!["Regions"]!["0"]![0]!["Name"] = "";
        Throws<MalformedDataException>(() => SaveGame.FromJson(invalidRegion.ToJsonString()).Restore(LanternGame()));
    }
}
