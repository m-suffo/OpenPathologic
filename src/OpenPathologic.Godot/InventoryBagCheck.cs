using Godot;
using OpenPathologic.Runtime;
using System.Globalization;
using static OpenPathologic.Godot.CheckTools;

namespace OpenPathologic.Godot;

/// <summary>Part of ui-windows-check: key I opens the bag view (<see cref="InventoryBag"/>) with every carried stack that is not
/// equipped under its category tab, twelve slots each, the wielded weapon in its slot, the money and the clock; a weapon comes off and goes back on; an item
/// that is not a weapon does not fit the weapon slot; DROP leaves the selected stack on the ground (ENG-43s, provisional) and the
/// stack is picked up again; closing releases the player. It does not look at the render: the figure kind is only printed.</summary>
internal static class InventoryBagCheck
{
    internal static void Run(PlayerSession session)
    {
        Require(!session.HasOpenWindow, "No window may be open before the bag view.");
        session.ToggleInventory();
        InventoryWindow window = session.Items;
        InventoryBag bag = window.Bag;
        Require(window.Visible && bag.Visible && !window.BarVisible, "Key I did not open the bag view.");
        Require(bag.FigureKind.Length > 0, "The figure was not built.");
        Require(bag.MoneyText == session.State.Money.ToString(CultureInfo.InvariantCulture), $"Unexpected money {bag.MoneyText}.");
        Require(bag.TimeText.Contains("Day", StringComparison.Ordinal), $"Unexpected clock \"{bag.TimeText}\".");

        List<string> expected = Expected(session);
        Require(Shown(bag).SequenceEqual(expected), $"Unexpected grid: {string.Join(',', Shown(bag))} instead of {string.Join(',', expected)}.");
        Require(InventoryBag.PageSize == 12 && InventoryBag.CategoryCount == 5, "The grid must have the original's five tabs of twelve slots.");
        for (int category = 0; category < InventoryBag.CategoryCount; category++)
        {
            bag.ShowCategory(category);
            int stacks = expected.Count(name => session.Inventory.Catalog.Find(name)?.Category == category);
            Require(bag.PageCount == Math.Max(1, (stacks + InventoryBag.PageSize - 1) / InventoryBag.PageSize), $"Unexpected page count in tab {category}.");
        }

        string weapon = session.Gear.Weapon ?? throw new InvalidOperationException("A new game starts with a weapon in hand.");
        Require(bag.EquippedIn(InventoryBag.WeaponSlot) == weapon && !Shown(bag).Contains(weapon), "The weapon must be in its slot, not in the grid.");
        Require(bag.TakeOff(InventoryBag.WeaponSlot) && session.Gear.Weapon == null && bag.EquippedIn(InventoryBag.WeaponSlot) == null &&
            Shown(bag).Contains(weapon), "Taking the weapon off did not put it back in the grid.");
        Require(bag.Equip(weapon, InventoryBag.WeaponSlot) && session.Gear.Weapon == weapon && bag.EquippedIn(InventoryBag.WeaponSlot) == weapon,
            "Equipping the weapon from the grid failed.");
        bag.SlotInput(true, InventoryBag.WeaponSlot, new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true });
        bag.SlotInput(true, InventoryBag.WeaponSlot, new InputEventMouseMotion { ButtonMask = MouseButtonMask.Left, Position = new Vector2(32, 32) });
        Require(bag.IsDragging, "The equipped weapon must start dragging.");
        session.ToggleInventory();
        session.ToggleInventory();
        Require(!bag.IsDragging, "Reopening the bag must clear the drag icon.");
        bag.SlotInput(true, InventoryBag.WeaponSlot, new InputEventMouseButton { ButtonIndex = MouseButton.Left, Position = new Vector2(-2000, -2000) });
        Require(session.Gear.Weapon == weapon, "A late release must leave the weapon equipped.");
        string plain = Shown(bag).First(name => !PlayerGear.CanEquip(session.Inventory.Catalog.Find(name)));
        Require(!bag.Equip(plain, InventoryBag.WeaponSlot) && !bag.Equip(plain, InventoryBag.HeadSlot), $"{plain} must fit no equipment slot.");

        int count = session.Inventory.Count(plain);
        bag.ShowCategory(session.Inventory.Catalog.Find(plain)!.Category);
        Require(!bag.DropSelected() && bag.Select(plain) && bag.Selected == plain, "Selecting a stack failed.");
        Require(bag.DropSelected() && session.Inventory.Count(plain) == 0 && bag.Selected == null && !Shown(bag).Contains(plain),
            "DROP did not leave the selected stack on the ground.");
        GroundItem dropped = session.Inventory.Ground.All[^1];
        Require(dropped.Stack.Name == plain && dropped.Stack.Count == count && session.Inventory.PickUp(dropped.Id), "The dropped stack could not be picked up.");
        window.Refresh();
        Require(Shown(bag).SequenceEqual(Expected(session)), "The picked up stack is missing from the grid.");

        GD.Print($"inventory_bag figure={bag.FigureKind} items={Shown(bag).Count} pages={bag.PageCount} weapon={weapon} dropped={plain}:{count} " +
            $"money={bag.MoneyText} time=\"{bag.TimeText}\"");
        session.ToggleInventory();
        Require(!window.Visible && !bag.Visible && !session.HasOpenWindow, "Closing the bag view did not release the player.");
    }

    private static List<string> Expected(PlayerSession session) =>
    [
        .. session.Inventory.Stacks.Select(stack => stack.Name)
            .Where(name => !name.Equals(Inventory.MoneyName, StringComparison.OrdinalIgnoreCase) && !session.Gear.IsEquipped(name))
            .OrderBy(name => session.Inventory.Catalog.Find(name)?.Category)
    ];

    private static List<string> Shown(InventoryBag bag)
    {
        int shown = bag.Category, page = bag.Page;
        var names = new List<string>();
        for (int category = 0; category < InventoryBag.CategoryCount; category++)
        {
            bag.ShowCategory(category);
            for (int p = 0; p < bag.PageCount; p++)
            {
                bag.ShowPage(p);
                names.AddRange(Enumerable.Range(0, InventoryBag.PageSize).Select(bag.GridItem).OfType<string>());
            }
        }
        bag.ShowCategory(shown);
        bag.ShowPage(page);
        return names;
    }
}
