using OpenPathologic.Formats;

namespace OpenPathologic.Runtime;

public sealed partial class ObjectRoom
{
    /// <summary>Why this room cannot be saved now, or null. A conversation in progress is not saved.</summary>
    public string? UnsafeToSave => Dialogue.IsOpen ? "a conversation is open" : null;

    internal SaveRoom Capture() => new(Scene, [.. _objects.Select(item => item.Capture())]);

    // Objects are matched by name; the properties, door side and visibility are put back as they were saved.
    internal void Restore(SaveRoom saved)
    {
        foreach (SaveObject item in saved.Objects)
            (Find(item.Name) ?? throw new MalformedDataException("The save names an object this room does not have.")).Restore(item);
    }
}
