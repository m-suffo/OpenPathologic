using System.Globalization;
using OpenPathologic.Formats;

namespace OpenPathologic.Runtime;

/// <summary>The item natives that both room objects and outdoor quest actors call, over one <see cref="Inventory"/>. Argument
/// lists follow the compiled descriptor order of the day-1 scripts (the result slot sits where the bytes put it, which differs
/// between natives). Borrows the inventory and the record sink. Not thread-safe. ENG-33 D1-V.</summary>
internal sealed class ItemNatives
{
    private readonly Inventory _inventory;
    private readonly int _playerHandle;
    private readonly Action<string> _record;
    private readonly List<(InventoryItem Item, int Count)>? _stock;

    /// <summary>Creates the natives. <paramref name="ownItems"/> are the items of the calling actor's own Extras (what
    /// <c>GetItem</c> and <c>GetItemAmount</c> read), or null when it has none.</summary>
    internal ItemNatives(Inventory inventory, int playerHandle, IReadOnlyList<ItemAmount>? ownItems, Action<string> record)
    {
        _inventory = inventory;
        _playerHandle = playerHandle;
        _stock = ownItems?.Select(stack => (new InventoryItem { Name = Definition(stack.Name).Name }, stack.Count)).ToList();
        _record = record;
    }

    /// <summary>Direct natives. Returns false when the name and arity are not an item native, or the actor has no items.</summary>
    internal bool TryCall(string name, object?[] a)
    {
        switch (name, a.Length)
        {
            // Result only: a nameless value that SetItemName names (3 sites).
            case ("CreateInvItem", 1):
                a[0] = new InventoryItem();
                return true;
            // Result, name: "Money", or a literal such as "powder" (5 sites).
            case ("GetInvItemByName", 2):
                ItemDefinition named = Definition(Text(a[1]));
                a[0] = new InventoryItem { Name = named.Name, Id = named.Id };
                return true;
            // Result, item, property name. The item is an ID (GetItemID, R4774) or the value itself (GetInvItemByName, R7453);
            // only Category is read in the corpus (4 sites).
            case ("GetInvItemProperty", 3) when a[2] is "Category" && a[1] is int or InventoryItem:
                a[0] = (a[1] is int id ? _inventory.Catalog.FindById(id) ?? throw new UnsupportedFormatException($"Unknown item ID {id}.")
                    : Definition(NameOf((InventoryItem)a[1]!))).Category;
                return true;
            // Direct AddItem is the caller's stock (Morlok R1899), unlike the method on the player.
            case ("AddItem", 4) when _stock != null && a[1] is InventoryItem added && a[2] is 0:
                ItemDefinition definition = Definition(NameOf(added));
                int count = Integer(a[3]);
                bool fits = count > 0 && count <= definition.MaxStackSize;
                if (fits) _stock.Add((added, count));
                a[0] = fits;
                _record(string.Create(CultureInfo.InvariantCulture, $"AddItem self id={definition.Id} count={count} result={fits}"));
                return true;
            case ("GetItemCount", 1) when _stock != null:
                a[0] = _stock.Count;
                return true;
            // Result, index: the actor's own first item and its amount (powder, once).
            case ("GetItem", 2) when _stock != null && a[1] is int index:
                a[0] = index >= 0 && index < _stock.Count ? _stock[index].Item : null;
                return true;
            case ("GetItemAmount", 2) when _stock != null && a[1] is int amountIndex:
                a[0] = amountIndex >= 0 && amountIndex < _stock.Count ? _stock[amountIndex].Count : 0;
                return true;
            default:
                return false;
        }
    }

    /// <summary>Methods of item values and of the player. Returns false for anything else.</summary>
    internal bool TryMethod(string name, object? receiver, object?[] a)
    {
        if (receiver is InventoryItem item)
        {
            switch (name, a.Length)
            {
                case ("SetItemName", 1):
                    item.Name = Definition(Text(a[0])).Name;
                    return true;
                case ("GetItemID", 1):
                    a[0] = Definition(item.Name ?? throw new UnsupportedFormatException("The item has no name.")).Id;
                    return true;
                case ("SetProperty", 2):
                    item.SetProperty(Text(a[0]), Integer(a[1]));
                    return true;
            }
            return false;
        }
        if (receiver is not int handle || handle != _playerHandle) return false;
        switch (name, a.Length)
        {
            // Result, item, category, count: false when the stack is full (the script then drops the items).
            case ("AddItem", 4) when a[1] is InventoryItem added:
                int count = Integer(a[3]);
                bool hasRoom = count > 0 && _inventory.Add(NameOf(added), count);
                a[0] = hasRoom;
                if (count > 0 && !hasRoom) _inventory.RecordRefusal(Definition(NameOf(added)).Name, count);
                _record(string.Create(CultureInfo.InvariantCulture, $"AddItem {added.Name} x{count} result={a[0]}"));
                return true;
            case ("DropItems", 2) when a[0] is InventoryItem dropped:
                _record(string.Create(CultureInfo.InvariantCulture, $"DropItems {dropped.Name} x{Show(a[1])}"));
                if (a[1] is int dropCount and > 0) _inventory.RecordDrop(Definition(NameOf(dropped)).Name, dropCount);
                return true;
            // The stacks of one category (inventory tab), walked by index: result, category.
            case ("GetItemCount", 2):
                a[0] = StacksIn(Integer(a[1])).Count;
                return true;
            // Result, index, category: the stack's item, or null past the end.
            case ("GetItem", 3) when a[1] is int itemIndex:
                IReadOnlyList<ItemAmount> items = StacksIn(Integer(a[2]));
                a[0] = itemIndex >= 0 && itemIndex < items.Count ? new InventoryItem { Name = items[itemIndex].Name } : null;
                return true;
            case ("GetItemAmount", 3) when a[1] is int amountIndex:
                IReadOnlyList<ItemAmount> counted = StacksIn(Integer(a[2]));
                a[0] = amountIndex >= 0 && amountIndex < counted.Count ? counted[amountIndex].Count : 0;
                return true;
            // Index, amount, category: takes the amount out of that stack. The water scripts remove whole stacks.
            case ("RemoveItem", 3) when a[0] is int removeIndex && a[1] is int amount and > 0:
                IReadOnlyList<ItemAmount> removable = StacksIn(Integer(a[2]));
                if (removeIndex < 0 || removeIndex >= removable.Count || !_inventory.Remove(removable[removeIndex].Name, amount))
                    throw new UnsupportedFormatException("RemoveItem names a stack the player does not have.");
                _record(string.Create(CultureInfo.InvariantCulture, $"RemoveItem {removable[removeIndex].Name} x{amount}"));
                return true;
            // The player's fractional properties (0 to 1): the fountain and the item use scripts read and write them.
            case ("HasProperty", 2):
                a[1] = a[0] is "money" or "health" or "immunity" or "disease" or "hunger" or "tiredness" or "reputation";
                return true;
            case ("GetProperty", 2) when a[0] is "health" or "immunity" or "disease" or "hunger" or "tiredness" or "reputation":
                a[1] = (float)Stat(Text(a[0]));
                return true;
            case ("SetProperty", 2) when a[0] is "health" or "immunity" or "disease" or "hunger" or "tiredness" or "reputation":
                double value = Math.Clamp(Number(a[1]), 0, 1);
                SetStat(Text(a[0]), value);
                _record(string.Create(CultureInfo.InvariantCulture, $"SetProperty player {a[0]}={value:0.####}"));
                return true;
            // Item, result.
            case ("HasItem", 2) when a[0] is InventoryItem probe:
                a[1] = _inventory.Count(NameOf(probe)) > 0;
                return true;
            // Laska names the sample directly instead of creating an inventory item.
            case ("RemoveItemByType", 3) when a[1] is string sample && a[2] is 1:
                a[0] = _inventory.Remove(Definition(sample).Name, 1);
                _record($"RemoveItemByType {sample} result={a[0]}");
                return true;
            // Result, item, category: one unit (the script announces a removal of 1 right after).
            case ("RemoveItemByType", 3) when a[1] is InventoryItem removed:
                a[0] = _inventory.Remove(NameOf(removed), 1);
                _record($"RemoveItemByType {removed.Name} result={a[0]}");
                return true;
            case ("GetProperty", 2) when a[0] is "money":
                a[1] = _inventory.State.Money;
                return true;
            case ("SetProperty", 2) when a[0] is "money":
                _inventory.SetMoney(Integer(a[1]));
                _record($"SetProperty player money={_inventory.State.Money}");
                return true;
            default:
                return false;
        }
    }

    private double Stat(string name) => name switch
    {
        "health" => _inventory.State.Health,
        "immunity" => _inventory.State.Immunity,
        "disease" => _inventory.State.Disease,
        "hunger" => _inventory.State.Hunger,
        "tiredness" => _inventory.State.Tiredness,
        _ => _inventory.State.Reputation
    };

    private void SetStat(string name, double value)
    {
        PlayerState state = _inventory.State;
        switch (name)
        {
            case "health": state.Health = value; break;
            case "immunity": state.Immunity = value; break;
            case "disease": state.Disease = value; break;
            case "hunger": state.Hunger = value; break;
            case "tiredness": state.Tiredness = value; break;
            default: state.Reputation = value; break;
        }
    }

    private ItemDefinition Definition(string name) =>
        _inventory.Catalog.Find(name) ?? throw new UnsupportedFormatException($"Unknown item {name}.");

    private IReadOnlyList<ItemAmount> StacksIn(int category) =>
        [.. _inventory.Stacks.Where(stack => Definition(stack.Name).Category == category)];

    private static double Number(object? value) => value switch
    {
        int i => i,
        float f => f,
        double d => d,
        _ => throw new UnsupportedFormatException("Expected a script number.")
    };

    private static string NameOf(InventoryItem item) =>
        item.Name ?? throw new UnsupportedFormatException("The item has no name.");

    private static string Text(object? value) => value as string ?? throw new UnsupportedFormatException("Expected a script string.");

    private static int Integer(object? value) => value switch
    {
        int i => i,
        bool b => b ? 1 : 0,
        _ => throw new UnsupportedFormatException("Expected a script integer.")
    };

    private static string Show(object? value) => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
}
