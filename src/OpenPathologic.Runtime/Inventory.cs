using System.Globalization;
using System.Numerics;
using OpenPathologic.Formats;

namespace OpenPathologic.Runtime;

/// <summary>An item type and how many of it: one inventory stack, or one entry of an Extras <c>Items</c> list.</summary>
public sealed record ItemAmount(string Name, int Count);

/// <summary>One change to the player's items: the item type and how many came (positive) or went (negative).
/// <see cref="object.ToString"/> reads <c>+3 powder</c>.</summary>
public sealed record ItemChange(string Name, int Delta)
{
    /// <inheritdoc />
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Delta:+0;-0} {Name}");
}

/// <summary>The Bachelor's items: stacks by item type, and money, which is the <see cref="PlayerState.Money"/> property
/// (the day-1 scripts add money by setting the player's <c>money</c> property, and also announce it as the item
/// <c>Money</c>). Items go in and out through the item natives and through <see cref="Add"/> and <see cref="Remove"/>.
/// Holds its catalog and state without owning them. Not thread-safe. ENG-33 D1-V.</summary>
public sealed partial class Inventory
{
    /// <summary>Name of the item that is the money counter.</summary>
    public const string MoneyName = "Money";

    private readonly List<ItemAmount> _stacks = [];
    private readonly List<ItemChange> _log = [];
    private readonly Dictionary<(string Scene, string Name), ItemContainer> _containers = [];
    private readonly List<TheftEvent> _thefts = [];
    private readonly RecordedRandom _rolls = new(1);
    private readonly GroundItems _ground = new();

    /// <summary>What the containers hold depends on the game: called before anything is rolled or replayed.</summary>
    internal void Reseed(int seed) => _rolls.Reseed(seed);

    /// <summary>Containers the player used while they still held items, oldest first. Like <see cref="Log"/> it is not saved.</summary>
    public IReadOnlyList<TheftEvent> Thefts => _thefts;

    internal void RecordTheft(TheftEvent theft) => _thefts.Add(theft);

    /// <summary>Returns the same stock on a return visit, even when the room has been rebuilt.</summary>
    public ItemContainer Container(string scene, string name, IReadOnlyList<ItemRoll> rolls)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(rolls);
        var key = (scene.ToUpperInvariant(), name.ToUpperInvariant());
        if (!_containers.TryGetValue(key, out ItemContainer? stock))
        {
            stock = new ItemContainer(this, key.Item1, key.Item2, rolls, _rolls);
            _containers.Add(key, stock);
        }
        return stock;
    }

    /// <summary>Creates the inventory with the starting stacks, normally <see cref="PlayerState.StartingItems"/>.</summary>
    public Inventory(ItemCatalog catalog, PlayerState state, IEnumerable<ItemAmount> starting)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(starting);
        Catalog = catalog;
        State = state;
        foreach (ItemAmount stack in starting)
            if (!Add(stack.Name, stack.Count))
                throw new UnsupportedFormatException($"Starting item {stack.Name} does not fit.");
        _log.Clear();
    }

    /// <summary>Item types.</summary>
    public ItemCatalog Catalog { get; }

    /// <summary>The player stats that hold the money.</summary>
    public PlayerState State { get; }

    /// <summary>Reads the items of an Extras file by name (for example <c>d1q04_item_powder.xml</c>), or null when the host
    /// gave none. The Runtime does not know where Extras live.</summary>
    public Func<string, IReadOnlyList<ItemAmount>>? ExtrasItems { get; set; }

    /// <summary>The base prices of the item types, or null when the host gave none (no barter without it).</summary>
    public ItemPrices? Prices { get; set; }

    /// <summary>Stacks except money, in the order they first appeared.</summary>
    public IReadOnlyList<ItemAmount> Stacks => _stacks;

    /// <summary>What happened to the inventory since it was made, newest last (starting items are not listed).</summary>
    public IReadOnlyList<ItemChange> Log => _log;

    /// <summary>How many of this item the player has. Money is the player's money.</summary>
    public int Count(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        ItemDefinition? definition = Catalog.Find(name);
        if (definition == null) return 0;
        if (IsMoney(definition)) return State.Money;
        return _stacks.FirstOrDefault(stack => stack.Name == definition.Name)?.Count ?? 0;
    }

    /// <summary>Adds items. Returns false, and changes nothing, when the stack would pass the item's largest size.</summary>
    public bool Add(string name, int count)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        ItemDefinition definition = Catalog.Find(name) ?? throw new UnsupportedFormatException($"Unknown item {name}.");
        long total = (long)Count(definition.Name) + count;
        if (total > definition.MaxCount) return false;
        Set(definition, (int)total);
        _log.Add(new ItemChange(definition.Name, count));
        return true;
    }

    /// <summary>Takes items away. Returns false, and changes nothing, when the player has fewer.</summary>
    public bool Remove(string name, int count)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        ItemDefinition definition = Catalog.Find(name) ?? throw new UnsupportedFormatException($"Unknown item {name}.");
        int have = Count(definition.Name);
        if (have < count) return false;
        Set(definition, have - count);
        _log.Add(new ItemChange(definition.Name, -count));
        return true;
    }

    /// <summary>The stacks the player left on the ground. PROVISIONAL (ENG-43s).</summary>
    public GroundItems Ground => _ground;

    /// <summary>Leaves the whole stack of an item on the ground at <paramref name="position"/> of <paramref name="scene"/>. PROVISIONAL
    /// (ENG-43s, 2026-12-22: Classic HD data do not show it). Returns null, and changes nothing, for money, an item the player
    /// does not carry or when too many stacks already lie about.</summary>
    public GroundItem? Drop(string name, string scene, Vector3 position)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentException.ThrowIfNullOrEmpty(scene);
        ItemDefinition? definition = Catalog.Find(name);
        if (definition == null || IsMoney(definition) || _ground.All.Count >= GroundItems.MaxItems) return null;
        int count = Count(definition.Name);
        if (count <= 0) return null;
        GroundItem? dropped = _ground.Add(scene, position, new ItemAmount(definition.Name, count));
        if (dropped != null) Remove(definition.Name, count);
        return dropped;
    }

    /// <summary>Takes a stack lying on the ground back, whole. Returns false, and leaves it there, when it is gone or the
    /// player's stack of that item would pass its largest size.</summary>
    public bool PickUp(int id)
    {
        if (_ground.Find(id) is not { } item || !Add(item.Stack.Name, item.Stack.Count)) return false;
        return _ground.Remove(id);
    }

    /// <summary>Reorders the stacks (a drag in the window). The stack of <paramref name="name"/> takes the place of the stack of
    /// <paramref name="target"/>, or goes last when <paramref name="target"/> is null. Items shown in different tabs (another
    /// <see cref="ItemDefinition.Category"/>) never swap. Returns false, and changes nothing, when either item is not carried, they
    /// are the same, or the categories differ. The order is saved with the stacks.</summary>
    public bool Move(string name, string? target)
    {
        ArgumentNullException.ThrowIfNull(name);
        ItemDefinition? moved = Catalog.Find(name);
        int from = moved == null ? -1 : _stacks.FindIndex(stack => stack.Name == moved.Name);
        if (from < 0) return false;
        ItemAmount stack = _stacks[from];
        if (target == null)
        {
            _stacks.RemoveAt(from);
            _stacks.Add(stack);
            return true;
        }
        ItemDefinition? other = Catalog.Find(target);
        int to = other == null ? -1 : _stacks.FindIndex(item => item.Name == other.Name);
        if (to < 0 || to == from || other!.Category != moved!.Category) return false;
        _stacks.RemoveAt(from);
        _stacks.Insert(to, stack);
        return true;
    }

    /// <summary>Makes the count of an item the one the owner of the real state says, without a log line.</summary>
    public void Sync(string name, int count)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ItemDefinition definition = Catalog.Find(name) ?? throw new UnsupportedFormatException($"Unknown item {name}.");
        if (Count(definition.Name) != count) Set(definition, count);
    }

    /// <summary>Sets the player's money from a script, as <c>SetProperty("money")</c> does. Negative values read as zero.</summary>
    internal void SetMoney(int value)
    {
        int next = Math.Clamp(value, 0, Catalog.Find(MoneyName)?.MaxStackSize ?? int.MaxValue);
        if (next != State.Money) _log.Add(new ItemChange(MoneyName, next - State.Money));
        State.Money = next;
    }

    private static bool IsMoney(ItemDefinition definition) => definition.Name.Equals(MoneyName, StringComparison.OrdinalIgnoreCase);

    private void Set(ItemDefinition definition, int count)
    {
        if (IsMoney(definition))
        {
            State.Money = count;
            return;
        }
        int index = _stacks.FindIndex(stack => stack.Name == definition.Name);
        if (index < 0 && count > 0) _stacks.Add(new ItemAmount(definition.Name, count));
        else if (index >= 0 && count > 0) _stacks[index] = new ItemAmount(definition.Name, count);
        else if (index >= 0) _stacks.RemoveAt(index);
    }
}
