namespace OpenPathologic.Runtime;

public sealed partial class Inventory
{
    internal SaveInventory Capture() => new(
        [.. _stacks.Select(stack => new SaveStack(stack.Name, stack.Count))],
        [.. _containers.Select(pair => new SaveContainer(pair.Key.Scene, pair.Key.Name,
            [.. pair.Value.Items.Select(stack => new SaveStack(stack.Name, stack.Count))]))],
        _rolls.Draws,
        _ground.All.Count == 0 ? null : _ground.Capture());

    // Money belongs to the player state and is restored with it. The log restarts: it only tells the HUD what is new.
    internal void Restore(SaveInventory saved)
    {
        _stacks.Clear();
        foreach (SaveStack stack in saved.Stacks)
        {
            if (Catalog.Find(stack.Name) is not { } definition || stack.Count <= 0 || stack.Count > definition.MaxCount)
                throw new Formats.MalformedDataException("The save holds an invalid item stack.");
            _stacks.Add(new ItemAmount(definition.Name, stack.Count));
        }
        _containers.Clear();
        foreach (SaveContainer container in saved.Containers)
            _containers[(container.Scene, container.Name)] = new ItemContainer(this, container.Scene, container.Name, [.. container.Items.Select(i => new ItemAmount(i.Name, i.Count))]);
        _ground.Restore(saved.Ground ?? [], Catalog);
        _rolls.Replay(saved.Draws);
        _log.Clear();
        _thefts.Clear();
    }
}
