using System.Globalization;
using OpenPathologic.Formats;

namespace OpenPathologic.Runtime;

// The repairs of the street workers (weapons) and women (clothes), after the reply that returns 100 (ENG-52). The routine walks every
// item of the player and works out each cost by itself (R6355 of citizen_worker.bin); these are the natives only it needs.
public sealed partial class QuestNatives
{
    /// <summary>Whether the window this actor opened with <c>ChooseItem</c> is still open.</summary>
    public bool IsChoosing => _quests.Repair.IsOpen && _quests.Repair.Actor == Actor;

    private bool TryRepairCall(string name, object?[] a)
    {
        if (_quests.World.Inventory is not { } inventory) return false;
        switch (name, a.Length)
        {
            // Result, item ID, property.
            case ("HasInvItemProperty", 3) when a[1] is int probed && a[2] is string property && inventory.Catalog.FindById(probed) is { } item:
                a[0] = PropertyOf(inventory, item, property) != null;
                return true;
            case ("GetInvItemProperty", 3) when a[1] is int read && a[2] is string priced && priced.StartsWith("Price", StringComparison.Ordinal) &&
                inventory.Catalog.FindById(read) is { } sold:
                a[0] = PropertyOf(inventory, sold, priced) ?? throw new UnsupportedFormatException($"{sold.Name} has no {priced}.");
                return true;
            // Items, result (their indexes), costs, form.
            case ("ChooseItem", 4) when a[0] is WorldVector items && a[1] is WorldVector chosen && a[2] is WorldVector costs && items.Count == costs.Count:
                if (a[3] is not "repair.xml") throw new UnsupportedFormatException($"Unsupported choice of items {Show(a[3])}.");
                _quests.Repair.Open(Actor, [.. Enumerable.Range(0, items.Count).Select(i => (NameOf(items.Get(i)), Convert.ToInt32(costs.Get(i), CultureInfo.InvariantCulture)))], chosen);
                return true;
            default:
                return false;
        }
    }

    private bool TryRepairMethod(string name, object? receiver, object?[] a)
    {
        if (_quests.World.Inventory is not { } inventory) return false;
        switch (receiver, name, a.Length)
        {
            // Result only: one container for each category of items.
            case (int player, "GetSubContainerCount", 1) when player == ObjectRoom.PlayerHandle:
                a[0] = inventory.Catalog.Items.Max(item => item.Category) + 1;
                return true;
            // Item, amount, index, container: puts the repaired item back. Only its condition can have changed.
            case (int player, "SetItem", 4) when player == ObjectRoom.PlayerHandle && a[0] is InventoryItem { Name: { } repaired } value &&
                value.Properties.TryGetValue("durability", out int condition):
                if (condition != 100) throw new UnsupportedFormatException("Expected a repaired item.");
                if (IsScalpel(inventory, repaired)) inventory.State.ScalpelDurability = condition;
                else _quests.Combat.Gear?.Repair(inventory.Catalog, repaired);
                Record($"Repaired {repaired}");
                return true;
            // Result, property.
            case (InventoryItem { Name: { } probed }, "HasProperty", 2) when a[1] is "durability":
                a[0] = inventory.Catalog.Find(probed) is { } definition && PropertyOf(inventory, definition, "HasDurability") != null;
                return true;
            case (InventoryItem { Name: { } worn }, "GetProperty", 2) when a[1] is "durability":
                a[0] = IsScalpel(inventory, worn) ? inventory.State.ScalpelDurability : _quests.Combat.Gear?.Condition(worn) ?? 100;
                return true;
            default:
                return false;
        }
    }

    private static bool IsScalpel(Inventory inventory, string name) => inventory.Catalog.Find(name)?.Weapon == "scalpel";

    // The value of an item type's property, or null when it lacks it.
    private static int? PropertyOf(Inventory inventory, ItemDefinition item, string property) => property switch
    {
        "HasDurability" => item.HasDurability ? 1 : null,
        "Weapon" => item.Weapon != null ? 1 : null,
        "Category" => item.Category,
        _ when property.StartsWith("Price", StringComparison.Ordinal) => inventory.Prices?.Find(item.Name, property),
        _ => throw new UnsupportedFormatException($"Unsupported item property {property}.")
    };

    private static string NameOf(object? item) =>
        (item as InventoryItem)?.Name ?? throw new UnsupportedFormatException("Expected a named item.");
}
