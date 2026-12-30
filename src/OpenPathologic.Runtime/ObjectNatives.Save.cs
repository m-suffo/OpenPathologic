namespace OpenPathologic.Runtime;

public sealed partial class ObjectNatives
{
    internal SaveObject Capture() => new(Name, OpenSide, IsVisible,
        [.. _properties.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => new SaveNumber(pair.Key, pair.Value))]);

    internal void Restore(SaveObject saved)
    {
        OpenSide = saved.OpenSide;
        IsVisible = saved.IsVisible;
        _properties.Clear();
        foreach (SaveNumber property in saved.Properties) _properties[property.Name] = property.Value;
    }
}
