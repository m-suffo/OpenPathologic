using System.Numerics;

namespace OpenPathologic.Runtime;

/// <summary>One stack the player left on the ground (ENG-43s). PROVISIONAL: Classic HD data show no item lying in the world after a
/// drop, so this is our own rule, not a recovered behaviour.</summary>
/// <param name="Id">Stable number inside the game, used to find the object again.</param>
/// <param name="Scene">Scene key the stack lies in (<see cref="WorldStart.OutdoorScene"/> for the town).</param>
/// <param name="Position">Where the stack rests on the floor, in the adapter's metres.</param>
/// <param name="Stack">Item type and count; the whole pile that was dropped.</param>
public sealed record GroundItem(int Id, string Scene, Vector3 Position, ItemAmount Stack);

/// <summary>The stacks lying in the world, in the order they were dropped. PROVISIONAL (ENG-43s, see <see cref="GroundItem"/>). The
/// inventory drops into and picks up from it; the adapter only shows what is here for the scene the player is in. Not thread-safe.</summary>
public sealed class GroundItems
{
    /// <summary>Most stacks lying at once, so a save stays small.</summary>
    public const int MaxItems = 256;

    private readonly List<GroundItem> _items = [];
    private int _nextId = 1;

    /// <summary>Increases after each drop, pickup or restore.</summary>
    public long Version { get; private set; }

    /// <summary>Every stack lying in the world, oldest first.</summary>
    public IReadOnlyList<GroundItem> All => _items;

    /// <summary>The stacks of one scene (scene keys compare ignoring case).</summary>
    public IEnumerable<GroundItem> In(string scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        return _items.Where(item => item.Scene.Equals(scene, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Finds a stack by its number, or null.</summary>
    public GroundItem? Find(int id) => _items.FirstOrDefault(item => item.Id == id);

    internal GroundItem? Add(string scene, Vector3 position, ItemAmount stack)
    {
        if (_items.Count >= MaxItems) return null;
        var item = new GroundItem(_nextId++, scene, position, stack);
        _items.Add(item);
        Version++;
        return item;
    }

    internal bool Remove(int id)
    {
        if (_items.RemoveAll(item => item.Id == id) == 0) return false;
        Version++;
        return true;
    }

    internal List<SaveGround> Capture() =>
        [.. _items.Select(item => new SaveGround(item.Id, item.Scene, SaveVector.Of(item.Position)!, item.Stack.Name, item.Stack.Count))];

    internal void Restore(IReadOnlyList<SaveGround> saved, ItemCatalog catalog)
    {
        var restored = new List<GroundItem>();
        foreach (SaveGround ground in saved)
        {
            if (catalog.Find(ground.Name) is not { } definition || ground.Count <= 0 || ground.Count > definition.MaxCount ||
                string.IsNullOrEmpty(ground.Scene) || ground.Id <= 0 || restored.Any(item => item.Id == ground.Id) || restored.Count >= MaxItems)
                throw new Formats.MalformedDataException("The save holds an invalid item on the ground.");
            restored.Add(new GroundItem(ground.Id, ground.Scene, ground.Position.ToVector(), new ItemAmount(definition.Name, ground.Count)));
        }
        _items.Clear();
        _items.AddRange(restored);
        Version++;
        _nextId = restored.Count == 0 ? 1 : restored.Max(item => item.Id) + 1;
    }
}
