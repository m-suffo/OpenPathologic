using System.Text;
using System.Text.Json;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Formats.Strings;
using OpenPathologic.Formats.Vfs;

namespace OpenPathologic.Runtime.Tests;

// ENG-33 D1-V: prints what the real data says about items, for the validation report. Reads only; keeps nothing.
internal static class InventoryRun
{
    // The item names the day-1 scripts give or test, read from the strings of their reply handlers ("gold_ring is given").
    private static readonly string[] ScriptItems =
        ["Money", "powder", "gold_ring", "silver_ring", "bracelet", "ear_ring", "beads", "liver", "kidney", "heart", "blood"];

    internal static int Run(string directory)
    {
        using var worlds = VfsArchive.Open(Path.Combine(directory, "World.vfs"), useCp1251: true);
        using var scenes = VfsArchive.Open(Path.Combine(directory, "Scenes.vfs"), useCp1251: true);
        using var actors = VfsArchive.Open(Path.Combine(directory, "Actors.vfs"), useCp1251: true);
        using var strings = VfsArchive.Open(Path.Combine(directory, "Strings.vfs"), useCp1251: true);
        using var textures = VfsArchive.Open(Path.Combine(directory, "Textures.vfs"), useCp1251: true);
        var texts = MainStringsReader.Read(strings);
        ItemCatalog catalog = ItemCatalog.Read(worlds);
        int failed = 0;
        int withIcon = catalog.Items.Count(item => item.Sprite != null && Exists(textures, item.Sprite));
        int withText = catalog.Items.Count(item => item.DescriptionId is { } id && texts.ContainsKey(id));
        Console.WriteLine($"catalog items={catalog.Items.Count} with_icon={withIcon} with_description={withText} " +
            $"categories={string.Join(',', catalog.Items.Select(item => item.Category).Distinct().Order())}");
        foreach (string name in ScriptItems)
        {
            ItemDefinition? item = catalog.Find(name);
            if (item == null)
            {
                Console.WriteLine($"script_item {name} MISSING");
                failed++;
                continue;
            }
            Console.WriteLine($"script_item {name} id={item.Id} category={item.Category} max={item.MaxStackSize} sprite={item.Sprite} " +
                $"text={Brief(item.DescriptionId is { } key ? texts.GetValueOrDefault(key) : null)}");
        }
        PlayerState player = PlayerState.FromExtras(Text(actors, "player_danko.xml"));
        var inventory = new Inventory(catalog, player, player.StartingItems);
        Console.WriteLine($"player money={player.Money} items={string.Join(',', inventory.Stacks.Select(stack => $"{stack.Name}:{stack.Count}"))}");
        foreach (ItemAmount stack in inventory.Stacks)
        {
            ItemDefinition item = catalog.Find(stack.Name)!;
            bool hasIcon = item.Sprite != null && Exists(textures, item.Sprite);
            Console.WriteLine($"  {stack.Name} count={stack.Count} category={item.Category} icon={hasIcon} text={Brief(item.DescriptionId is { } key ? texts.GetValueOrDefault(key) : null)}");
            if (!hasIcon) failed++;
        }
        using var scripts = VfsArchive.Open(Path.Combine(directory, "Scripts.vfs"), useCp1251: true);
        var world = WorldReader.Read(worlds, scenes, "world_danko.xml");
        int total = 0, populated = 0, unsupported = 0;
        bool took = false;
        foreach (string scene in world.IndoorScenes.Values.Order(StringComparer.Ordinal))
        {
            SceneObjects objects = SceneObjectReader.ReadContainers(scenes, actors, scene);
            foreach (SceneObject item in objects.Objects)
            {
                total++;
                var choices = ItemContainer.DayOneRolls(scripts, item.Script ?? "", objects.Nailed);
                if (choices == null) unsupported++;
                ItemContainer? box = choices == null ? null : inventory.Container(scene, item.Name, choices);
                if (box?.Items.Count > 0) populated++;
                Console.WriteLine($"container scene={JsonSerializer.Serialize(scene)} actor={JsonSerializer.Serialize(item.Name)} " +
                    $"script={JsonSerializer.Serialize(item.Script)} nailed={objects.Nailed} rolls={choices?.Count} items={JsonSerializer.Serialize(box?.Items)}");
                if (scene == "r2_house_2_02_d1q04.isc" && !took && box?.Items.Count > 0)
                {
                    int before = inventory.Log.Count;
                    box.TakeAll();
                    int after = inventory.Log.Count;
                    inventory.Container(scene, item.Name, choices!).TakeAll();
                    took = after > before && inventory.Log.Count == after && box.Items.Count == 0;
                    if (!took) failed++;
                }
            }
        }
        Console.WriteLine($"scenes={world.IndoorScenes.Count} containers={total} populated={populated} unsupported={unsupported} took_once={took}");
        if (!took) failed++;
        string? mesh = SceneObjectReader.ReadObjectMesh(actors, "d1q04_item_powder.xml");
        Console.WriteLine($"powder_mesh={JsonSerializer.Serialize(mesh)}");
        if (mesh != "inv_powder.mesh") failed++;
        if (unsupported != 0) failed++;
        // The town's urn and its water items (the pump and barrel fill bottle_empty into bottle_water).
        IReadOnlyList<ItemRoll>? urn = ItemContainer.DayOneRolls(scripts, "urna.bin", null);
        Console.WriteLine($"urna rolls={JsonSerializer.Serialize(urn)} bottle_empty={catalog.Find(Inventory.EmptyBottle) != null} bottle_water={catalog.Find(Inventory.WaterBottle) != null}");
        if (urn is not [{ Name: "bottle_empty", Denominator: 2, Maximum: 2 }] || catalog.Find(Inventory.EmptyBottle) == null ||
            catalog.Find(Inventory.WaterBottle) == null) failed++;
#if IMPORTED_SCENE
        if (!CheckActorStock(world, scenes, actors, inventory)) failed++;
#endif
        // Every Extras file that lists items, and whether the catalog knows each one.
        var listed = new List<string>();
        int unknown = 0;
        foreach (VfsEntry entry in actors.Entries.Where(e => e.Path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) && e.Size < 65536))
        {
            IReadOnlyList<ItemAmount> items;
            try { items = ItemExtras.Parse(Text(actors, entry.Path)); }
            catch (PathologicDataException) { continue; }
            if (items.Count == 0) continue;
            listed.Add(entry.Path);
            foreach (ItemAmount item in items.Where(item => catalog.Find(item.Name) == null))
            {
                unknown++;
                Console.WriteLine($"unknown item {item.Name} in {entry.Path}");
            }
        }
        Console.WriteLine($"extras_with_items={listed.Count} unknown_item_names={unknown} examples={string.Join(',', listed.Take(8))}");
        // A name the catalog lacks in a later day's Extras (b1q05_key) is reported, not a failure of day 1.
        return failed == 0 ? 0 : 1;
    }

#if IMPORTED_SCENE
    // Force the other branch in an isolated world. No ordinary Bachelor interaction calls the organ routine.
    private static bool CheckActorStock(WorldDefinition definition, VfsArchive scenes, VfsArchive actors, Inventory inventory)
    {
        var reader = new SceneReader(scenes, actors);
        var host = new ScriptHost(GameClock.NewGame(), _ => { });
        var world = new WorldStart(definition, key => reader.Read(key).Points, host.Trace) { Inventory = inventory };
        world.Call("SetVariable", ["branch", 1]);
        QuestNatives? owner = null;
        const string script = "quest_d1_01_morlok_run.bin";
        var factories = new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>
        {
            ["probe"] = (_, n) => new QuestScript(() => n.Call("AddActor", [null, "pers_morlok", WorldStart.OutdoorScene,
                System.Numerics.Vector3.One, System.Numerics.Vector3.UnitZ, "d1q01_morlok_run.xml"])),
            [script] = (h, n) =>
            {
                owner = n;
                return Generated.ImportedScene.Quests[script](h, n);
            }
        };
        var quests = new QuestWorld(world, host, factories, extras => SceneObjectReader.ReadCharacter(actors, "probe", extras).Script,
            () => reader.Read("city_danko.osc").Points, host.Trace);
        world.Quests = quests;
        quests.PlayerPosition = System.Numerics.Vector3.Zero;
        int changes = inventory.Log.Count;
        world.Call("AddBlankActor", [null, WorldStart.OutdoorScene, "probe", "probe"]);
        if (owner == null || !quests.Dispatch(owner.Actor.Handle, -1, 41, world.FindActor("player"))) return false;
        if (quests.Requests.FirstOrDefault(line => line.Contains("script stopped", StringComparison.Ordinal)) is { } stop)
        {
            Console.WriteLine($"actor_probe {JsonSerializer.Serialize(stop)}");
            return false;
        }
        string[] expected = ["liver", "kidney", "heart", "blood"];
        for (int i = 0; i < expected.Length; i++)
        {
            object?[] value = [null, i];
            owner.Call("GetItem", value);
            object?[] amount = [null, i];
            owner.Call("GetItemAmount", amount);
            if (value[0] is not InventoryItem item || item.Name != expected[i] || item.Properties.GetValueOrDefault("Organ") != 1 ||
                amount[0] is not 1) return false;
        }
        Console.WriteLine($"actor_stock script={script} handler=41 branch=1 organs={expected.Length} player_changes={inventory.Log.Count - changes}");
        return inventory.Log.Count == changes;
    }
#endif

    private static bool Exists(VfsArchive archive, string path)
    {
        try
        {
            archive.GetEntry(path);
            return true;
        }
        catch (KeyNotFoundException)
        {
            return false;
        }
    }

    private static string Brief(string? text) => text == null ? "none" : JsonSerializer.Serialize(text.Length > 60 ? text[..60] + "..." : text);

    private static string Text(VfsArchive archive, string path)
    {
        VfsEntry entry = archive.GetEntry(path);
        byte[] bytes = new byte[entry.Size];
        archive.ReadPrefix(entry.Path, bytes);
        return Encoding.UTF8.GetString(bytes);
    }
}
