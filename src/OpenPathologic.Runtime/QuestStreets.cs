using System.Numerics;

namespace OpenPathologic.Runtime;

public sealed partial class QuestWorld
{
    /// <summary>Most street citizens alive at once. The count is a performance cap, not an original value.</summary>
    public const int MaxStreetActors = 40;

    /// <summary>Street citizens added per call of <see cref="Advance"/>, so a host builds few models in one frame.</summary>
    public const int StreetSpawnsPerStep = 1;

    // Scene units. A district is populated while the player is within its radius plus this reach of its centre (a hypothesis
    // for the original per-district streaming), and a citizen never appears nearer than the clearance.
    private const float StreetReach = 6000;
    private const float StreetClearance = 2500;
    // Ours: nobody appears in sight nearer than this, where the fog already hides everything.
    private const float StreetSight = 6000;
    private const double StreetPeriod = 2;
    internal Random StreetRandom { get; } = new(41);
    private readonly Dictionary<string, string?> _streetScripts = new(StringComparer.OrdinalIgnoreCase);
    private int _streetVersion = -1;
    // True until everybody the table asks for stands in a town just entered: only then may they appear in sight.
    private bool _isFillingStreets;
    private double _nextStreet;
    private bool _streetsActive;

    /// <summary>The districts and where their citizens may stand. While null no street population exists.</summary>
    public StreetMap? Streets
    {
        get;
        set
        {
            Navigation?.SetGround(value?.Ground);
            field = value;
        }
    }

    /// <summary>Set by a host that draws the town: true while the town is on screen, false while it is not. Null leaves the
    /// decision to the world's player scene.</summary>
    public bool? TownShown { get; set; }

    /// <summary>Walk graph of the town for the actors' pathfinding natives. Null while the host has none.</summary>
    public SceneNavigation? Navigation
    {
        get;
        set
        {
            value?.SetGround(Streets?.Ground);
            field = value;
        }
    }

    /// <summary>Walk graph of the interior the player is in, for the rats that run about it. Null while the host has none.</summary>
    public SceneNavigation? HouseNavigation { get; set; }

    /// <summary>Radius in scene units around a citizen inside which it picks its next walking target. Hypothesis: the scripts
    /// ask the engine for the camera's far distance; this local value keeps the walks inside the quarter.</summary>
    public float WanderRadius { get; set; } = 4000;

    /// <summary>The live street citizens.</summary>
    public IEnumerable<QuestActor> StreetActors => _actors.Where(actor => actor.IsAmbient && !actor.IsRemoved);

    // Brings the street population to what the world script's region table asks for, around the player. The town is only
    // populated while the player stands in it; every citizen goes when the player goes indoors.
    private void UpdateStreets()
    {
        if (Streets == null) return;
        bool outdoors = (TownShown ?? World.PlayerScene == WorldStart.OutdoorScene) && PlayerPosition != null && !Combat.IsPlayerDead;
        if (!outdoors)
        {
            if (_streetsActive) RemoveStreet(_ => true);
            _streetsActive = false;
            return;
        }
        // Spawning is paced, so a pending spawn keeps the update running every call.
        if (_streetsActive && _streetVersion == World.RegionVersion && Now < _nextStreet) return;
        if (!_streetsActive) _isFillingStreets = true;
        _streetsActive = true;
        _streetVersion = World.RegionVersion;
        _nextStreet = Now + StreetPeriod;
        Vector3 player = PlayerPosition!.Value;
        var wanted = new Dictionary<(int Region, string Name, string Extras), int>();
        foreach (StreetRegion region in Streets.Regions)
        {
            if (Flat(region.Center - player) > region.Radius + StreetReach || !World.Regions.TryGetValue(region.Index, out var requests))
                continue;
            foreach (RegionSpawn request in requests)
                if (!request.ByType && request.Count > 0 && region.Spots.Count != 0 && StreetScript(request.Extras) is { } script && _scripts.ContainsKey(script))
                    wanted[(region.Index, request.Name, request.Extras)] = wanted.GetValueOrDefault((region.Index, request.Name, request.Extras)) + request.Count;
        }
        // Remove what no longer belongs: a region the player left, or more than the table asks for (the farthest first).
        var surplus = new List<QuestActor>();
        foreach (var group in StreetActors.GroupBy(actor => (actor.Region, actor.Name, Extras: actor.Extras ?? "")))
        {
            int allowed = wanted.GetValueOrDefault(group.Key);
            // Who talks to the player stays until they are done. The window of a trade closes by itself.
            surplus.AddRange(group.Where(actor => actor != _speaker).OrderByDescending(actor => Flat(actor.Position!.Value - player)).Take(Math.Max(group.Count() - allowed, 0)));
        }
        RemoveStreet(surplus.Contains);
        int alive = StreetActors.Count();
        int budget = StreetSpawnsPerStep;
        bool more = false;
        foreach (((int regionIndex, string name, string extras), int count) in wanted.OrderBy(pair => pair.Key.Region))
        {
            StreetRegion region = Streets.Find(regionIndex)!;
            int have = StreetActors.Count(actor => actor.Region == regionIndex && actor.Name == name && actor.Extras == extras);
            for (; have < count && alive < MaxStreetActors && budget > 0; have++, alive++, budget--)
                if (!AddStreet(region, name, extras, player)) break;
            more |= have < count && alive < MaxStreetActors;
        }
        // More to place: come back at the next call, not in two seconds.
        if (more) _nextStreet = Now;
        else _isFillingStreets = false;
    }

    // False when every place drawn is in the player's sight: it is tried again later.
    private bool AddStreet(StreetRegion region, string name, string extras, Vector3 player)
    {
        Vector3 spot = region.Spots[StreetRandom.Next(region.Spots.Count)];
        for (int attempt = 0; attempt < 8 && (Flat(spot - player) < StreetClearance || IsSeen()); attempt++)
            spot = region.Spots[StreetRandom.Next(region.Spots.Count)];
        if (IsSeen()) return false;
        double turn = StreetRandom.NextDouble() * Math.PI * 2;
        Add(new QuestActor(World.NewHandle(), name, QuestActorKind.Street, WorldStart.OutdoorScene)
        {
            Region = region.Index,
            Extras = extras,
            ScriptName = StreetScript(extras),
            Position = spot,
            Direction = new Vector3((float)Math.Sin(turn), 0, (float)Math.Cos(turn))
        });
        return true;

        bool IsSeen() => !_isFillingStreets && Flat(spot - player) < StreetSight && IsPlaceInView?.Invoke(spot) == true;
    }

    private void RemoveStreet(Func<QuestActor, bool> match)
    {
        foreach (QuestActor actor in StreetActors.Where(match).ToArray())
        {
            Remove(actor.Handle);
            _actors.Remove(actor);
            _stopped.RemoveWhere(item => item.Handle == actor.Handle);
        }
    }

    private string? StreetScript(string extras)
    {
        if (!_streetScripts.TryGetValue(extras, out string? script)) _streetScripts.Add(extras, script = ScriptOf(extras));
        return script;
    }

    private static float Flat(Vector3 value) => MathF.Sqrt(value.X * value.X + value.Z * value.Z);
}
