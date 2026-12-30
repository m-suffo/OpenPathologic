namespace OpenPathologic.Godot;

/// <summary>Empties an open container the way a player does, for the checks: Classic HD has no "take all".</summary>
internal static class ContainerClicks
{
    /// <summary>Clicks each slot until nothing else fits. Closes the window when the container ends up empty.</summary>
    internal static void Empty(InventoryWindow window)
    {
        for (int slot = 0; window.StockSlot(slot) != null;)
            if (!window.TakeSlot(slot)) slot++;
        if (window.Stock is { Items.Count: 0 }) window.Close();
    }
}
