using System.Numerics;

namespace OpenPathologic.Runtime;

/// <summary>What the player finds on the ground while walking the town (ENG-105), after <c>player_gifts.bin</c>: about every 67 metres,
/// a few coins or, one time in seven, a trinket of the kind the district's people drop. Its draws are its own, so walking does not
/// change what the rest of the world does with the same seed.</summary>
public sealed class StreetFinds
{
    // R16: a jump of ten metres in a frame is a door or a load, not a walk. The metres are weighed by a draw from 0.5 to 1.
    private const float JumpUnits = 1000, UnitsPerMeter = 100, StepMeters = 50;
    private const double TrinketChance = 0.14, PurseChance = 0.1;

    // R79 and R136 to R313, by district from zero: the name and one chance in how many. The number of rows is part of the draw.
    private static readonly (string Name, int OneIn)[]
        Steppe = [("flower", 5), ("peanut", 5), ("hook", 5)],
        Poor = [("beads", 9), ("bracelet", 5)],
        Rich = [("silver_ring", 5), ("gold_ring", 10), ("funduk", 5)],
        Works = [("needle", 6), ("razor", 7)];

    /// <summary>The names of the trinkets, for the check against the real catalogue.</summary>
    public static IEnumerable<string> Trinkets => new[] { Steppe, Poor, Rich, Works }.SelectMany(rows => rows.Select(row => row.Name));

    private readonly QuestWorld _quests;
    private readonly Func<Vector3, int> _district;
    private readonly Random _random;
    private (string? Scene, Vector3 Feet)? _last;
    private double _meters;

    /// <summary><paramref name="district"/> gives the zero-based district of a scene point, or -1.</summary>
    public StreetFinds(QuestWorld quests, Func<Vector3, int> district, Random random)
    {
        ArgumentNullException.ThrowIfNull(quests);
        ArgumentNullException.ThrowIfNull(district);
        ArgumentNullException.ThrowIfNull(random);
        (_quests, _district, _random) = (quests, district, random);
    }

    /// <summary>One frame of play, with the player's new place in <see cref="QuestWorld.PlayerPosition"/>.</summary>
    internal void Walk()
    {
        string? scene = _quests.World.PlayerScene;
        if (scene != WorldStart.OutdoorScene || _quests.PlayerPosition is not { } feet) return;
        feet.Y = 0;
        float moved = _last is { } last && last.Scene == scene ? Vector3.Distance(last.Feet, feet) : JumpUnits;
        _last = (scene, feet);
        if (moved >= JumpUnits) return;
        _meters += (0.5 + 0.5 * _random.NextDouble()) * moved / UnitsPerMeter;
        if (_meters < StepMeters) return;
        _meters = 0;
        Look(_district(feet));
    }

    private void Look(int district)
    {
        (string Name, int OneIn)[]? trinkets = district switch
        {
            6 => Steppe,
            >= 1 and <= 5 => Poor,
            0 or (>= 7 and <= 13) => Rich,
            14 or 15 => Works,
            _ => null
        };
        if (trinkets == null) return;
        if (_random.NextDouble() < TrinketChance)
        {
            (string name, int oneIn) = trinkets[_random.Next(trinkets.Length)];
            if (_random.Next(oneIn) == 0) Find(name, 1);
        }
        // No coins in the district of the steppe.
        else if (district != 6) Find(Inventory.MoneyName, 1 + _random.Next(_random.NextDouble() < PurseChance ? 10 : 3));
    }

    private void Find(string name, int count)
    {
        if (_quests.World.Inventory is not { } inventory || !inventory.Add(name, count)) return;
        var values = new WorldVector("Int");
        values.Add(inventory.Catalog.Find(name)!.Id);
        values.Add(count);
        _quests.Notify(WindowMessageCode.ItemReceived, values);
    }
}
