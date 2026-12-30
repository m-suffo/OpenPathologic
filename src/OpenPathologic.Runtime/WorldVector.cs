namespace OpenPathologic.Runtime;

/// <summary>Script-owned growable vector created by the Create*Vector natives. Not thread-safe.</summary>
public sealed class WorldVector
{
    private const int MaxCount = 65536;
    private readonly List<object?> _items = [];

    /// <summary>Creates an empty vector whose element kind is recorded from the creating native.</summary>
    public WorldVector(string kind)
    {
        ArgumentNullException.ThrowIfNull(kind);
        Kind = kind;
    }

    /// <summary>Element kind named by the creating native: String, Object, Float or Int.</summary>
    public string Kind { get; }

    /// <summary>Number of elements.</summary>
    public int Count => _items.Count;

    /// <summary>Appends one element.</summary>
    public void Add(object? value)
    {
        if (_items.Count >= MaxCount) throw new InvalidOperationException("Script vector is too large.");
        _items.Add(value);
    }

    /// <summary>Returns the element at a zero-based index.</summary>
    public object? Get(int index) => _items[index];

    /// <summary>Replaces the element at a zero-based index.</summary>
    public void Set(int index, object? value) => _items[index] = value;

    /// <summary>Truncates or pads with the kind's default value.</summary>
    public void Resize(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, MaxCount);
        if (count < _items.Count) _items.RemoveRange(count, _items.Count - count);
        object? fill = Kind switch { "Float" => 0f, "Int" => 0, _ => null };
        while (_items.Count < count) _items.Add(fill);
    }

    /// <summary>Removes all elements.</summary>
    public void Clear() => _items.Clear();
}
