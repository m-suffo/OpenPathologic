namespace OpenPathologic.Runtime;

/// <summary>What an actor's own script put in its sub-container 0 (<c>ClearSubContainer</c>, <c>AddItem</c>): the goods the trade window
/// offers when the script calls <c>DoTrade</c>. Single-threaded.</summary>
public sealed class TradeStock
{
    private readonly List<ItemAmount> _items = [];

    /// <summary>The goods, in the order they came in.</summary>
    public IReadOnlyList<ItemAmount> Items => _items;

    internal void Clear() => _items.Clear();

    internal void Add(string name, int count)
    {
        int index = _items.FindIndex(stack => stack.Name == name);
        if (index >= 0) _items[index] = new ItemAmount(name, _items[index].Count + count);
        else _items.Add(new ItemAmount(name, count));
    }

    internal bool Remove(string name, int count)
    {
        int index = _items.FindIndex(stack => stack.Name == name);
        if (index < 0 || _items[index].Count < count) return false;
        if (_items[index].Count == count) _items.RemoveAt(index);
        else _items[index] = new ItemAmount(name, _items[index].Count - count);
        return true;
    }
}
