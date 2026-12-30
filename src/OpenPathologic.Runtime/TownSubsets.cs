namespace OpenPathologic.Runtime;

/// <summary>Outdoor mesh groups switched by the world. District numbers here are one-based, unlike street population.</summary>
public readonly record struct TownSubsets
{
    /// <summary>Number of districts addressed by the city manager.</summary>
    public const int DistrictCount = 16;

    // This is the only individual EnableSubset target in world_danko. Its Extras has no Group.
    internal const string SpecialHouse = "dt_house_1_07";
    internal const int SpecialHandle = int.MaxValue;

    // World variables already round-trip in v1 saves. Missing keys (older saves and viewers) mean dawn.
    private const string Infection = "OpenPathologic.subsets.200";
    private const string Lighting = "OpenPathologic.subsets.100";
    private const string Hidden = "OpenPathologic.subsets.100.hidden";
    private const string Special = "OpenPathologic.subsets.200." + SpecialHouse;

    /// <summary>One bit per district with the disease overlay, starting at the least significant bit.</summary>
    public int InfectedDistricts { get; private init; }
    private int LitDistricts { get; init; }
    private int HiddenCurtains { get; init; }
    private bool IsSpecialInfected { get; init; }

    /// <summary>Reads a snapshot from the world or the outdoor room sharing its variables.</summary>
    public static TownSubsets Read(IReadOnlyDictionary<string, object?> variables)
    {
        ArgumentNullException.ThrowIfNull(variables);
        return new TownSubsets
        {
            InfectedDistricts = Mask(variables, Infection),
            LitDistricts = Mask(variables, Lighting),
            HiddenCurtains = Mask(variables, Hidden),
            IsSpecialInfected = variables.GetValueOrDefault(Special) is true
        };
    }

    /// <summary>Whether the window lighting schedule is active in a district.</summary>
    public bool IsLit(int? district) => (LitDistricts & Bit(district)) != 0;

    /// <summary>Whether to draw a static actor's mesh group. Untargeted geometry stays visible.</summary>
    public bool IsVisible(string actor, int? district, uint subset) => subset switch
    {
        100 => (HiddenCurtains & Bit(district)) == 0,
        200 when SpecialHouse.Equals(actor, StringComparison.OrdinalIgnoreCase) => IsSpecialInfected,
        200 => (InfectedDistricts & Bit(district)) != 0,
        _ => true
    };

    internal static void SetSpecial(Dictionary<string, object?> variables, bool enabled) => variables[Special] = enabled;

    internal static void Set(Dictionary<string, object?> variables, int district, int subset, bool enabled, bool light)
    {
        int bit = Bit(district);
        if (bit == 0) return;
        if (subset == 200) Write(Infection, enabled);
        if (subset == 100)
        {
            // R785 always sets the last flag, R802 clears it. Hypothesis: light surfaces
            // remain visible without emission when their hourly switch is off.
            Write(Lighting, light && enabled);
            Write(Hidden, !light && !enabled);
        }

        void Write(string key, bool value)
        {
            int mask = Mask(variables, key);
            variables[key] = value ? mask | bit : mask & ~bit;
        }
    }

    private static int Mask(IReadOnlyDictionary<string, object?> variables, string key) =>
        variables.GetValueOrDefault(key) is int mask ? mask : 0;

    private static int Bit(int? district) => district is >= 1 and <= DistrictCount ? 1 << (district.Value - 1) : 0;
}
