using OpenPathologic.Formats;
using OpenPathologic.Formats.Scripts;
using OpenPathologic.Formats.Vfs;

namespace OpenPathologic.Runtime;

/// <summary>One independent chance in the observed scripts. A success gives one to Maximum units.</summary>
public sealed record ItemRoll(string Name, int Denominator, int Maximum);

/// <summary>The player used a container that still held items. The furniture scripts (<c>container_tumba</c>,
/// <c>container_wardrobe</c>, <c>container_kitchen_cabinet</c>) call BroadcastSteal for the scene at that moment, before the window
/// opens, whoever the furniture belongs to: they test neither an owner nor the viewers. <see cref="Witnesses"/> is what the adapter
/// found in the room (the receivers, the <c>icitizen_*</c> scripts, react only when they can see the player).</summary>
public sealed record TheftEvent(string Scene, string Container, IReadOnlyList<ItemAmount> Items, IReadOnlyList<string> Witnesses)
{
    /// <summary>Whether somebody was there to see it.</summary>
    public bool IsWitnessed => Witnesses.Count > 0;
}

public sealed partial class Inventory
{
    internal bool HasStockRecord(string scene, string name) => _containers.ContainsKey((scene.ToUpperInvariant(), name.ToUpperInvariant()));

    internal int Roll(int bound) => _rolls.Next(bound);
    internal float RollHours(int bound) => (float)(_rolls.NextDouble() * bound);

    internal QuestWorld? Citizens { get; set; }

    /// <summary>The stock of a holder whose items come from data, not from rolls (a street corpse's Extras). The first call seeds it
    /// with <paramref name="items"/>; later calls, and a loaded save, return the stock as the player left it, so it is saved with the
    /// other containers and never refilled.</summary>
    public ItemContainer Stash(string scene, string name, IReadOnlyList<ItemAmount> items)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(items);
        var key = (scene.ToUpperInvariant(), name.ToUpperInvariant());
        if (_containers.TryGetValue(key, out ItemContainer? stock)) return stock;
        foreach (ItemAmount item in items)
            if (Catalog.Find(item.Name) == null) throw new UnsupportedFormatException("Unknown stash item.");
        stock = new ItemContainer(this, key.Item1, key.Item2, items);
        _containers.Add(key, stock);
        return stock;
    }

    /// <summary>Gives a stock another name, unless that one exists. Until ENG-162 the residents of a house with the same model shared one
    /// under the bare name: the first body opened takes over what such a save holds, so that what was taken stays taken.</summary>
    public void Rename(string scene, string from, string to)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        (string, string) old = (scene.ToUpperInvariant(), from.ToUpperInvariant()), key = (scene.ToUpperInvariant(), to.ToUpperInvariant());
        if (_containers.ContainsKey(key) || !_containers.Remove(old, out ItemContainer? stock)) return;
        _containers.Add(key, new ItemContainer(this, key.Item1, key.Item2, stock.Items));
    }

    private readonly List<ItemAmount> _dropped = [];

    /// <summary>Items a script dropped because they did not fit (the water sources, when the water bottle stack is full), oldest
    /// first. There is no ground to show them on yet. Like <see cref="Log"/> it is not saved.</summary>
    public IReadOnlyList<ItemAmount> Dropped => _dropped;

    private readonly List<ItemAmount> _refused = [];

    /// <summary>What a script tried to give and did not fit, oldest first. What becomes of it is up to the script: a thing on a table
    /// stays there. Like <see cref="Log"/> it is not saved.</summary>
    public IReadOnlyList<ItemAmount> Refused => _refused;

    internal void RecordRefusal(string name, int count) => _refused.Add(new ItemAmount(name, count));

    internal void RecordDrop(string name, int count) => _dropped.Add(new ItemAmount(name, count));

    /// <summary>Name of the item a water source fills.</summary>
    public const string EmptyBottle = "bottle_empty";

    /// <summary>Name of the filled bottle.</summary>
    public const string WaterBottle = "bottle_water";
}

/// <summary>Stock of one piece of furniture. Borrows the receiving inventory. Not thread-safe.</summary>
public sealed class ItemContainer
{
    private readonly Inventory _inventory;
    private readonly List<ItemAmount> _items = [];

    internal ItemContainer(Inventory inventory, string scene, string name, IReadOnlyList<ItemRoll> rolls, RecordedRandom random)
    {
        _inventory = inventory;
        Scene = scene;
        Name = name;
        Items = _items.AsReadOnly();
        // Citizens are placed per house; the town's street containers belong to no house.
        if (!scene.Equals(WorldStart.OutdoorScene, StringComparison.OrdinalIgnoreCase)) inventory.Citizens?.PlaceCitizens(scene);
        foreach (ItemRoll roll in rolls)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(roll.Denominator);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(roll.Maximum);
            ItemDefinition item = inventory.Catalog.Find(roll.Name) ?? throw new UnsupportedFormatException("Unknown container item.");
            // Hypothesis: irand(n) is zero-based and exclusive, as for the actors' animation choices.
            if (random.Next(roll.Denominator) == 0)
                _items.Add(new ItemAmount(item.Name, roll.Maximum == 1 ? 1 : 1 + random.Next(roll.Maximum)));
        }
    }

    // A container as it was saved: the stock is the saved one and nothing is rolled.
    internal ItemContainer(Inventory inventory, string scene, string name, IEnumerable<ItemAmount> stock)
    {
        _inventory = inventory;
        Scene = scene;
        Name = name;
        Items = _items.AsReadOnly();
        _items.AddRange(stock);
    }

    /// <summary>The scene of the furniture, as the inventory keys it (upper case).</summary>
    public string Scene { get; }

    /// <summary>The furniture's name, as the inventory keys it (upper case).</summary>
    public string Name { get; }

    /// <summary>Absolute game time of the urn script's next roll, while this session is running.</summary>
    public TimeSpan? NextRefill { get; internal set; }

    internal void ClearStock() => _items.Clear();
    internal void Stock(ItemAmount stack) => _items.Add(stack);

    /// <summary>Stacks still available, in entry order.</summary>
    public IReadOnlyList<ItemAmount> Items { get; }

    /// <summary>The player uses the furniture. A container that still holds items broadcasts a steal first, as the scripts do
    /// (<c>GetItemCount</c> not zero, then <c>BroadcastSteal</c>, then <c>Barter</c>); an empty one returns null and nothing
    /// is logged. The event goes to <see cref="Inventory.Thefts"/>. No restocking exists for these scripts: see the ENG-33ab report.</summary>
    public TheftEvent? Open(IReadOnlyList<string> witnesses)
    {
        ArgumentNullException.ThrowIfNull(witnesses);
        if (_items.Count == 0) return null;
        var theft = new TheftEvent(Scene, Name, [.. _items], [.. witnesses, .. _inventory.Citizens?.BroadcastSteal(Scene) ?? []]);
        _inventory.RecordTheft(theft);
        return theft;
    }

    /// <summary>Moves the stack at <paramref name="index"/> (whole) to the player. Returns false, and changes nothing, when the index
    /// is out of range or the player's stack would pass the item's largest size.</summary>
    public bool Take(int index) => (uint)index < (uint)_items.Count && Take(index, _items[index].Count);

    /// <summary>One click on a container slot, as <c>ui_container.bin</c> does it: one unit, or all of the money. Returns false, and
    /// changes nothing, when the index is out of range or the unit does not fit.</summary>
    public bool TakeClick(int index) => (uint)index < (uint)_items.Count && Take(index, IsMoney(_items[index].Name) ? _items[index].Count : 1);

    /// <summary>One click on an inventory slot with the container open: one unit goes in. False when the player has none.</summary>
    public bool PutClick(string name) => Put(name, 1);

    private static bool IsMoney(string name) => name.Equals("Money", StringComparison.OrdinalIgnoreCase);

    private bool Take(int index, int count)
    {
        ItemAmount stack = _items[index];
        if (!_inventory.Add(stack.Name, count)) return false;
        if (count == stack.Count) _items.RemoveAt(index);
        else _items[index] = new ItemAmount(stack.Name, stack.Count - count);
        return true;
    }

    /// <summary>Moves items from the player into the container, joining a stack of the same item. Returns false, and changes nothing,
    /// when the player has fewer. The container has no size limit here; the scripts' furniture shows none.</summary>
    public bool Put(string name, int count)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        ItemDefinition item = _inventory.Catalog.Find(name) ?? throw new UnsupportedFormatException($"Unknown item {name}.");
        if (!_inventory.Remove(item.Name, count)) return false;
        int index = _items.FindIndex(stack => stack.Name == item.Name);
        if (index < 0) _items.Add(new ItemAmount(item.Name, count));
        else _items[index] = new ItemAmount(item.Name, _items[index].Count + count);
        return true;
    }

    /// <summary>Moves of each stack as many units as fit. Leaves the others available on the next visit.</summary>
    public void TakeAll()
    {
        for (int i = _items.Count - 1; i >= 0; i--)
        {
            string name = _items[i].Name;
            int fits = Math.Min(_items[i].Count, (_inventory.Catalog.Find(name)?.MaxCount ?? 0) - _inventory.Count(name));
            if (fits > 0) Take(i, fits);
        }
    }

    /// <summary>Reads the day-one choices from the three ordinary furniture scripts and the street bin <c>rubbish_bin.bin</c> in the
    /// borrowed archive. The bin's entry rolls five items (the same chance helper as the furniture), clears and rolls again after a
    /// game-time sleep; only the first roll is read here. Returns null for other scripts or scene variants. Plain storage starts empty.</summary>
    public static IReadOnlyList<ItemRoll>? DayOneRolls(VfsArchive scripts, string script, int? nailed)
    {
        ArgumentNullException.ThrowIfNull(scripts);
        ArgumentNullException.ThrowIfNull(script);
        // Lara's supply schedules later events. Its initial vector is empty on day one.
        if (script is "container.bin" or "container_supply.bin") return [];
        bool bin = script is "rubbish_bin.bin" or "urna.bin";
        if (!bin && nailed != 0) return null;
        // Only the reached straight-line blocks, excluding later day gates and the nailed branch.
        // Each pair is [first instruction, end). The two helpers share one chance test.
        (int helper, int start, int end) = script switch
        {
            "container_tumba.bin" => (326, 167, 186),
            "container_wardrobe.bin" => (200, 149, 156),
            "container_kitchen_cabinet.bin" => (210, 58, 166),
            // Entry R0 calls R26: RemoveAllItems, then one block per item; R80 and R91 are the helpers.
            "rubbish_bin.bin" => (80, 28, 59),
            // The urn rolls one item in the same form: R26 removes all items, then one block whose helper is R56 (chance in R71).
            "urna.bin" => (45, 28, 35),
            _ => (0, 0, 0)
        };
        if (helper == 0) return null;
        VfsEntry entry = scripts.GetEntry(script);
        if (entry.Size > ScriptReader.MaxSize) throw new UnsupportedFormatException("Container script exceeds the size limit.", entry.Path);
        byte[] bytes = new byte[entry.Size];
        scripts.ReadPrefix(entry.Path, bytes);
        ScriptData data = ScriptReader.Parse(bytes);
        IReadOnlyList<ScriptInstruction> code = data.Instructions;
        if (script == "urna.bin")
        {
            if (data.UnknownOpcode != null || code.Count <= 74 || data.EntryIndex != 0 || !Calls(26, "RemoveAllItems", 0) ||
                !Calls(63, "irand", 2) || !Calls(68, "AddItem", 4) || !Calls(72, "irand", 2) || code[74].Opcode != 59) throw Unsupported();
        }
        else if (data.UnknownOpcode != null || code.Count <= helper + 29 || data.EntryIndex != 0 ||
            (bin ? !Calls(26, "RemoveAllItems", 0) :
                code[8].Literal != "nailed" || code[9].MethodName != "GetProperty" || code[12].Opcode != 15 ||
                code[12].TargetIndex != (script == "container_tumba.bin" ? 163 : script == "container_wardrobe.bin" ? 91 : 58)) ||
            !Calls(helper + 8, "AddItem", 3) || !Calls(helper + 18, "irand", 2) ||
            !Calls(helper + 23, "AddItem", 4) || !Calls(helper + 27, "irand", 2) || code[helper + 29].Opcode != 59)
            throw Unsupported();

        var rolls = new List<ItemRoll>();
        ReadBlock(start, end);
        if (script == "container_tumba.bin")
        {
            // day <= 7 chooses the first packet roll, then jumps over its alternative.
            if (code[187].Opcode != 43 || code[195].TargetIndex != 202) throw Unsupported();
            ReadBlock(189, 195);
            ReadBlock(202, 282);
        }
        return rolls.AsReadOnly();

        void ReadBlock(int first, int limit)
        {
            for (int i = first; i < limit;)
            {
                bool multiple = code[i + 4].Opcode == 2;
                int call = i + (multiple ? 5 : 4);
                if (call + 2 > limit || code[i].Opcode != 23 || code[i + 1] is not { Opcode: 4, Literal: { } name } ||
                    Number(i + 2) != 1 || code[call].Opcode != 79 || code[call].TargetIndex != (multiple ? helper + 11 : helper) ||
                    code[call + 1].Opcode != 26) throw Unsupported();
                rolls.Add(new ItemRoll(name, Number(i + 3), multiple ? Number(i + 4) : 1));
                i = call + 2;
            }
        }

        int Number(int index) => code[index].Opcode == 2 && SceneOperation.Decode(code[index]).Value is int value && value > 0
            ? value : throw Unsupported();

        bool Calls(int index, string name, int count) => code[index].ImportIndex is int import &&
            data.Imports[import].Name == name && data.Imports[import].ArgumentCount == count;

        UnsupportedFormatException Unsupported() => new("Unsupported day-one container script layout.", entry.Path);
    }
}
