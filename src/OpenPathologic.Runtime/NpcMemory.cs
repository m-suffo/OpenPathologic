namespace OpenPathologic.Runtime;

/// <summary>What an indoor character keeps between visits: its script's own slots (whether the player met it, the day of its stock) and
/// the goods it sells. An interior is built again on each visit, so the world holds this and the save writes it. ENG-71.</summary>
internal sealed class NpcMemory(int slots)
{
    internal object?[] Slots { get; } = new object?[slots];

    // Empty after a sale is different from not yet filled.
    internal bool HasStockRecord { get; set; }

    internal TradeStock Stock { get; } = new();

    internal SaveNpc Capture(string name) => new(name, [.. Slots.Select(value => SaveValue.Encode(value, $"memory of {name}"))],
        [.. Stock.Items.Select(item => new SaveStack(item.Name, item.Count))]);

    // In place: the script of a character in the start house keeps its array.
    internal void Restore(SaveNpc? saved)
    {
        for (int i = 0; i < Slots.Length; i++) Slots[i] = saved != null && i < saved.Slots.Count ? saved.Slots[i].Decode() : null;
        HasStockRecord = saved != null;
        Stock.Clear();
        foreach (SaveStack item in saved?.Stock ?? []) Stock.Add(item.Name, item.Count);
    }
}
