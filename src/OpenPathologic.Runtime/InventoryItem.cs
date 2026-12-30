namespace OpenPathologic.Runtime;

/// <summary>A script's item value: made by <c>CreateInvItem</c>, <c>GetInvItemByName</c> or <c>GetItem</c>, named by
/// <c>SetItemName</c>. It names an item type and carries script properties (Morlok's organs set <c>Organ</c>); it is not a
/// stack. ENG-33 D1-V.</summary>
public sealed class InventoryItem
{
    private readonly Dictionary<string, int> _properties = new(StringComparer.Ordinal);

    /// <summary>Item type name, or null until a script names it.</summary>
    public string? Name { get; internal set; }

    /// <summary>Catalog ID when <c>GetInvItemByName</c> made the value: scripts compare it with <c>GetItemID</c> results.</summary>
    public int? Id { get; internal init; }

    /// <summary>Script properties set on this value.</summary>
    public IReadOnlyDictionary<string, int> Properties => _properties;

    internal void SetProperty(string name, int value) => _properties[name] = value;
}
