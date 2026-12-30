using OpenPathologic.Formats.Scripts;

namespace OpenPathologic.Runtime.Tests;

// ENG-43c: what the player has equipped, over a synthetic catalog in the shape of items.xml and items_man.xml.
internal static class EquipmentTests
{
    private const string ItemsXml = """
        <Items>
          <Item ID="1001" Name="boot_a" MaxStackSize="1"><Properties><Category type="int">1</Category><Group type="int">1</Group>
            <OnSelect><Script>item_boot_a.bin</Script></OnSelect></Properties></Item>
          <Item ID="1002" Name="boot_b" MaxStackSize="1"><Properties><Category type="int">1</Category><Group type="int">1</Group></Properties></Item>
          <Item ID="1008" Name="glove" MaxStackSize="1"><Properties><Category type="int">1</Category><Group type="int">4</Group></Properties></Item>
          <Item ID="1020" Name="rag" MaxStackSize="1"><Properties><Category type="int">1</Category></Properties></Item>
          <Item ID="34" Name="bread" MaxStackSize="10"><Properties><Category type="int">3</Category></Properties></Item>
        </Items>
        """;

    private const string ManXml = """
        <Items>
          <Item ID="10001" Name="Knife" MaxStackSize="1"><Properties><Category type="int">0</Category><Weapon>knife</Weapon></Properties></Item>
          <Item ID="10003" Name="Rifle" MaxStackSize="1"><Properties><Category type="int">0</Category><Weapon>rifle</Weapon></Properties></Item>
        </Items>
        """;

    internal static void Equip()
    {
        ItemCatalog catalog = ItemCatalog.Parse(ItemsXml, ManXml);
        Check(catalog.Find("boot_a") is { Group: 1, SelectScript: "item_boot_a.bin", Weapon: null });
        Check(catalog.Find("Knife") is { Weapon: "knife", Group: null, SelectScript: null });
        var state = PlayerState.FromExtras("<Extras/>");
        var inventory = new Inventory(catalog, state, [new ItemAmount("boot_a", 1), new ItemAmount("boot_b", 1), new ItemAmount("glove", 1),
            new ItemAmount("Knife", 1), new ItemAmount("Rifle", 1), new ItemAmount("rag", 1), new ItemAmount("bread", 2)]);
        var gear = new PlayerGear(0);
        Check(gear.Weapon == null && gear.Clothes.Count == 0);

        // Only weapons and clothes with a group can be worn; the rest, the unknown and what is not carried change nothing.
        Check(!gear.ToggleEquipped(inventory, "bread") && !gear.ToggleEquipped(inventory, "rag") && !gear.ToggleEquipped(inventory, "absent"));
        Check(!PlayerGear.CanEquip(catalog.Find("bread")) && PlayerGear.CanEquip(catalog.Find("glove")) && !PlayerGear.CanEquip(null));
        Check(gear.Weapon == null && gear.Clothes.Count == 0 && !gear.IsEquipped("bread"));

        // One weapon at a time, one piece of clothing per group.
        Check(gear.ToggleEquipped(inventory, "KNIFE") && gear.Weapon == "Knife");
        Check(gear.ToggleEquipped(inventory, "Rifle") && gear.Weapon == "Rifle" && !gear.IsEquipped("Knife"));
        Check(gear.ToggleEquipped(inventory, "boot_a") && gear.ToggleEquipped(inventory, "glove"));
        Check(gear.Clothes.Select(worn => $"{worn.Key}:{worn.Value}").SequenceEqual(["1:boot_a", "4:glove"]));
        Check(gear.ToggleEquipped(inventory, "boot_b") && gear.Clothes[1] == "boot_b" && !gear.IsEquipped("boot_a") && gear.Clothes.Count == 2);

        // The same action takes it off again.
        Check(gear.ToggleEquipped(inventory, "boot_b") && gear.Clothes.Count == 1 && gear.ToggleEquipped(inventory, "Rifle") && gear.Weapon == null);

        // What leaves the inventory leaves the body.
        Check(gear.ToggleEquipped(inventory, "Knife") && inventory.Remove("Knife", 1) && inventory.Remove("glove", 1));
        gear.Prune(inventory);
        Check(gear.Weapon == null && gear.Clothes.Count == 0);
    }

    // ENG-81: one lockpick for each lock. More than one is carried, and the next one has to be taken in hand again.
    internal static void Lockpick()
    {
        ItemCatalog catalog = ItemCatalog.Parse("""
            <Items>
              <Item ID="10007" Name="lockpick" MaxStackSize="1"><Properties><Category type="int">0</Category><Weapon>lockpick</Weapon><HasUses></HasUses></Properties></Item>
              <Item ID="10001" Name="Knife" MaxStackSize="1"><Properties><Category type="int">0</Category><Weapon>knife</Weapon></Properties></Item>
            </Items>
            """);
        Check(catalog.Find("lockpick") is { HasUses: true, MaxStackSize: 1, MaxCount: > 1 } && catalog.Find("Knife") is { HasUses: false, MaxCount: 1 });
        var inventory = new Inventory(catalog, PlayerState.FromExtras("<Extras/>"), [new ItemAmount("Knife", 1)]);
        Check(!inventory.Add("Knife", 1) && inventory.Add("lockpick", 1) && inventory.Add("lockpick", 1) && inventory.Count("lockpick") == 2);
        var gear = new PlayerGear(0);
        gear.SpendLockpick(inventory);
        Check(inventory.Count("lockpick") == 2);
        Check(gear.ToggleEquipped(inventory, "lockpick"));
        gear.SpendLockpick(inventory);
        Check(gear.Weapon == null && inventory.Count("lockpick") == 1);
        Check(gear.ToggleEquipped(inventory, "lockpick"));
        gear.SpendLockpick(inventory);
        Check(gear.Weapon == null && inventory.Count("lockpick") == 0);
    }

    // ENG-81: a lock with lp opens and stays open; without lp, or already open, nothing happens.
    internal static void PickLock()
    {
        static SceneObject Door(string name, params (string Name, int Value)[] properties) =>
            new(name, "door.xml", null, properties.ToDictionary(each => each.Name, each => each.Value), new Dictionary<string, string>(), null, true);
        var room = new ObjectRoom("town", new SceneObjects(null, [Door("a@door1", ("locked", 1), ("lp", 1)), Door("b@door1", ("locked", 1)),
            Door("c@door1", ("locked", 1), ("lp", 0)), Door("d@door1", ("locked", 0), ("lp", 1))]), [], _ => { });
        Check(room.Find("a@door1")!.PickLock() && room.Find("a@door1")!.GetProperty("locked") == 0 && !room.Find("a@door1")!.PickLock());
        foreach (string name in new[] { "b@door1", "c@door1" })
            Check(!room.Find(name)!.PickLock() && room.Find(name)!.GetProperty("locked") == 1);
        Check(!room.Find("d@door1")!.PickLock());
    }

    // ENG-43t: the five armor* literals are found by name, five instructions later, in the shape of the 11 real clothes scripts.
    internal static void Armor()
    {
        static ScriptInstruction Op(ushort opcode, string? literal = null, int value = 0) =>
            new(0, opcode, literal == null ? [.. new byte[4], .. BitConverter.GetBytes(value)] : [4, 0, 0, 0, 0, 0, 0, 0], null, null, null, literal);
        var instructions = new List<ScriptInstruction> { Op(0) };
        foreach ((string name, int value) in new[] { ("armor", 5), ("armor_fire", 10), ("armor_phys", 3), ("armor_bullet", 2), ("armor_disease", 15) })
        {
            instructions.Add(Op(4, name));
            for (int filler = 0; filler < 4; filler++) instructions.Add(Op(0));
            instructions.Add(Op(2, value: value));
        }
        var data = new ScriptData([], 0, [], 0, 0, [], [], instructions.Count, instructions, null, null);
        Check(ItemCatalog.ParseClothesArmor(data) == new ClothesArmor(5, 10, 3, 2, 15));
        Check(ItemCatalog.ParseClothesArmor(data with { Instructions = instructions.Take(10).ToList() }) == null);

        ScriptInstruction hours = new(0, 19, [.. BitConverter.GetBytes(0.5f)], null, null, null, null);
        Check(ItemCatalog.ParseClothesArmor(data with { Instructions = [hours, .. instructions] }) == new ClothesArmor(5, 10, 3, 2, 15, 0.5f));

        ItemCatalog catalog = ItemCatalog.Parse(ItemsXml, ManXml, null,
            script => script == "item_boot_a.bin" ? new ClothesArmor(20, 5, 0, 0, 15) : null);
        Check(catalog.Find("boot_a")?.Armor == new ClothesArmor(20, 5, 0, 0, 15) && catalog.Find("glove")?.Armor == null);
        var state = PlayerState.FromExtras("<Extras><Properties><armor>10</armor></Properties></Extras>");
        var inventory = new Inventory(catalog, state, [new ItemAmount("boot_a", 1), new ItemAmount("boot_b", 1), new ItemAmount("glove", 1)]);
        var gear = new PlayerGear(0);
        Check(gear.Armor == default && gear.PhysicalArmor(state) == 10);
        Check(gear.ToggleEquipped(inventory, "glove") && gear.Armor == default);
        Check(gear.ToggleEquipped(inventory, "boot_a") && gear.Armor == new ArmorTotals(20, 0, 5, 15) && gear.PhysicalArmor(state) == 30);
        // Replacing by group, taking off and losing the item all update the totals.
        Check(gear.ToggleEquipped(inventory, "boot_b") && gear.Armor == default);
        Check(gear.ToggleEquipped(inventory, "boot_a") && gear.ToggleEquipped(inventory, "boot_a") && gear.Armor == default);
        Check(gear.ToggleEquipped(inventory, "boot_a") && inventory.Remove("boot_a", 1));
        gear.Prune(inventory);
        Check(gear.Armor == default);
    }

    // ENG-52: a point every so many hours while worn, three quarters of a blow by its share of the armour, and new after a repair.
    internal static void ClothesWear()
    {
        ItemCatalog catalog = ItemCatalog.Parse(ItemsXml, ManXml, null,
            script => script == "item_boot_a.bin" ? new ClothesArmor(20, 5, 0, 0, 15, 0.5f) : null);
        var state = PlayerState.FromExtras("<Extras><Properties><armor>20</armor></Properties></Extras>");
        var inventory = new Inventory(catalog, state, [new ItemAmount("boot_a", 1), new ItemAmount("boot_b", 1)]);
        var gear = new PlayerGear(0);
        gear.AgeClothes(catalog, 1);
        Check(gear.ToggleEquipped(inventory, "boot_a") && gear.Condition("boot_a") == 100);
        gear.AgeClothes(catalog, 10);
        gear.AgeClothes(catalog, 10.4);
        Check(gear.Condition("boot_a") == 100);
        gear.AgeClothes(catalog, 11.2);
        gear.AgeClothes(catalog, 11.5);
        Check(gear.Condition("boot_a") == 97 && gear.Armor == new ArmorTotals(19, 0, 4, 14));
        gear.Repair(catalog, "boot_a");
        Check(gear.Condition("boot_a") == 100 && gear.Armor.Physical == 20);
        // Half of the armour is the boot's: 0.2 * 0.5 * 75 = 7.5, in whole points.
        gear.HitClothes(catalog, state, 0.2);
        Check(gear.Condition("boot_a") == 93 && gear.Armor.Physical == 18);
        // Off, it neither ages nor takes blows; put on again, the count starts there.
        Check(gear.ToggleEquipped(inventory, "boot_a"));
        gear.AgeClothes(catalog, 30);
        gear.HitClothes(catalog, state, 1);
        Check(gear.Condition("boot_a") == 93 && gear.ToggleEquipped(inventory, "boot_a"));
        gear.AgeClothes(catalog, 50);
        gear.AgeClothes(catalog, 50.4);
        Check(gear.Condition("boot_a") == 93);
    }

    private static void Check(bool condition)
    {
        if (!condition) throw new InvalidOperationException("Equipment assertion failed.");
    }
}
