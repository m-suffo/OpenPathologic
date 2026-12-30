namespace OpenPathologic.Runtime;

/// <summary>One population entry a world script asked a region to hold: the model name, its Extras file and how many.
/// <see cref="Extra"/> holds the two trailing integers of the six-argument form (agony groups; their meaning is open).</summary>
public sealed record RegionSpawn(string Name, string Extras, int Count, bool ByType = false, IReadOnlyList<int>? Extra = null);

public sealed partial class WorldStart
{
    private readonly Dictionary<int, IReadOnlyList<RegionSpawn>> _regions = [];

    /// <summary>What the world script's city manager last asked each region (zero-based, as the script counts them) to hold.
    /// Hypothesis, from the call names and the day-one trace: the engine fills the region with that many actors of the
    /// model and Extras, and RemoveAllRegionActors clears the region's request list before the hourly update refills it.</summary>
    public IReadOnlyDictionary<int, IReadOnlyList<RegionSpawn>> Regions => _regions;

    /// <summary>Raised-by-poll counter: changes whenever a region's request list changes, so a host can cheaply notice.</summary>
    public int RegionVersion { get; private set; }

    private bool TryRegionMethod(string name, object?[] a)
    {
        switch (name, a.Length)
        {
            case ("RemoveAllRegionActors", 1):
                _regions.Remove(Integer(a[0]));
                RegionVersion++;
                Record($"RemoveAllRegionActors scene={OutdoorScene} {Show(a[0])}");
                return true;
            case ("SetRegionActorCount" or "SetRegionActorCountByType", 4 or 6):
                int region = Integer(a[0]);
                int[]? extra = a.Length == 6 ? [Integer(a[4]), Integer(a[5])] : null;
                var request = new RegionSpawn(Text(a[1]), Text(a[2]), Integer(a[3]), name.EndsWith("ByType", StringComparison.Ordinal), extra);
                _regions[region] = [.. _regions.GetValueOrDefault(region) ?? [], request];
                RegionVersion++;
                Record($"{name} scene={OutdoorScene} {string.Join(' ', a.Select(Show))}");
                return true;
            default:
                return false;
        }
    }
}
