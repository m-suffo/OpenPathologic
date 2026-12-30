using System.Globalization;
using System.Numerics;
using System.Xml;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Formats.Vfs;

namespace OpenPathologic.Runtime;

/// <summary>One district of the town. <see cref="Index"/> is the world script's zero-based region number. Positions are scene
/// units. <see cref="Spots"/> are the centres of the walk polygons that belong to the district.</summary>
public sealed record StreetRegion(int Index, Vector3 Center, float Radius, IReadOnlyList<Vector3> Spots);

/// <summary>Where each district's street population may stand (ENG-41a). Hypothesis: the original engine places the actors
/// of <c>SetRegionActorCount</c> on the walk graph of the district; the data does not say how a district is bounded, so a
/// district is the walk polygons nearest its <c>pt_regionNN_center01</c> point, within the extent of its own buildings (the scene
/// actors whose Extras are <c>regionNN.xml</c>).</summary>
public sealed class StreetMap
{
    internal StreetGround? Ground { get; private init; }

    /// <summary>Tests the terrain directly, independently of the walk polygon and district filters.</summary>
    public bool IsPaved(Vector3 point) => Ground?.Contains(point) == true;

    private const int MaxScenes = 128;
    private const int MaxHouses = 4096;
    private const float RadiusMargin = 1.15f;

    /// <summary>The districts that have a centre point, in region order.</summary>
    public IReadOnlyList<StreetRegion> Regions { get; }

    /// <summary>A map of the given districts (tests and hosts that build their own).</summary>
    public StreetMap(IReadOnlyList<StreetRegion> regions) => Regions = regions;

    /// <summary>The district with this zero-based number, or null when it has no centre point (the script's region 6).</summary>
    public StreetRegion? Find(int index) => Regions.FirstOrDefault(region => region.Index == index);

    /// <summary>Builds the map of the town scene. <paramref name="points"/> are its outdoor points, <paramref name="graph"/> its
    /// walk graph. The archives are borrowed.</summary>
    public static StreetMap Read(VfsArchive scenes, VfsArchive actors, string scenePath, IReadOnlyList<ScenePoint> points,
        PathFindingData graph)
    {
        ArgumentNullException.ThrowIfNull(scenes);
        ArgumentNullException.ThrowIfNull(actors);
        ArgumentNullException.ThrowIfNull(scenePath);
        ArgumentNullException.ThrowIfNull(points);
        ArgumentNullException.ThrowIfNull(graph);
        var centers = new SortedDictionary<int, Vector3>();
        foreach (ScenePoint point in points)
        {
            if (point.Name.StartsWith("pt_region", StringComparison.OrdinalIgnoreCase) &&
                point.Name.EndsWith("_center01", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(point.Name.AsSpan(9, 2), NumberStyles.None, CultureInfo.InvariantCulture, out int number) && number >= 1)
                centers[number - 1] = point.Position;
        }
        var houses = new Dictionary<int, List<Vector3>>();
        StreetGround? ground = null;
        foreach (XmlElement element in DistrictElements(scenes, scenePath))
        {
            if (element.Name == "Land")
            {
                if (ground != null) throw new UnsupportedFormatException("Multiple town terrains.", scenePath);
                VfsEntry land = actors.GetEntry(element.InnerText.Trim());
                if (land.Size > 16 * 1024 * 1024) throw new UnsupportedFormatException("Town terrain exceeds the size limit.", land.Path);
                var data = new byte[land.Size];
                actors.ReadPrefix(land.Path, data);
                ground = new StreetGround(graph, SceneActorParser.ParseLandSurface(data));
                continue;
            }
            string extras = element.GetAttribute("Extras").Trim();
            if (extras.Length != 12 || !extras.StartsWith("region", StringComparison.OrdinalIgnoreCase) ||
                !extras.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) ||
                !int.TryParse(extras.AsSpan(6, 2), NumberStyles.None, CultureInfo.InvariantCulture, out int number)) continue;
            int index = number - 1;
            string name = element.GetAttribute("Name").Trim();
            if (!centers.ContainsKey(index)) continue;
            VfsEntry record;
            try { record = actors.GetEntry(name); }
            catch (KeyNotFoundException) { continue; }
            if (record.Size > 1024 * 1024) continue;
            byte[] bytes = new byte[record.Size];
            actors.ReadPrefix(record.Path, bytes);
            SceneActor actor;
            try { actor = SceneActorParser.Parse(bytes); }
            catch (PathologicDataException) { continue; }
            if (!houses.TryGetValue(index, out List<Vector3>? list)) houses.Add(index, list = []);
            list.Add(actor.Center);
        }

        if (ground == null) throw new UnsupportedFormatException("Missing town terrain.", scenePath);
        var spots = centers.Keys.ToDictionary(index => index, _ => new List<Vector3>());
        for (int cellIndex = 0; cellIndex < graph.Cells.Count; cellIndex++)
        {
            if (!ground.CanStand[cellIndex]) continue;
            Vector3 middle = ground.Centres[cellIndex];
            int nearest = -1;
            float best = float.MaxValue;
            foreach ((int index, Vector3 center) in centers)
            {
                float distance = Flat(middle - center);
                if (distance < best)
                {
                    best = distance;
                    nearest = index;
                }
            }
            if (nearest >= 0) spots[nearest].Add(middle);
        }

        var regions = new List<StreetRegion>();
        foreach ((int index, Vector3 center) in centers)
        {
            // 90th percentile of the district's buildings: a few outliers (a church far from its square) must not widen it.
            float radius = 0;
            if (houses.TryGetValue(index, out List<Vector3>? own) && own.Count != 0)
            {
                float[] distances = [.. own.Select(house => Flat(house - center)).Order()];
                radius = distances[(int)((distances.Length - 1) * 0.9f)] * RadiusMargin;
            }
            Vector3[] inside = radius == 0 ? [] : [.. spots[index].Where(spot => Flat(spot - center) <= radius)];
            regions.Add(new StreetRegion(index, center, radius, Array.AsReadOnly(inside)));
        }
        return new StreetMap(regions.AsReadOnly()) { Ground = ground };
    }

    private static float Flat(Vector3 value) => MathF.Sqrt(value.X * value.X + value.Z * value.Z);

    /// <summary>Narrowest crossing, in scene units, a street citizen walks through. Measured on the town's walk graph (ENG-41h):
    /// every gate gap of the Kains' grounds is 162 to 166 wide, while the streets are 200 or more. Hypothesis: Classic HD keeps
    /// its citizens out of gated yards by the width of the crossing. For open yards the town also needs a surface check.</summary>
    public const float MinStreetWidth = 170;

    /// <summary>Width filter only, one flag per cell of <paramref name="graph"/>: the cells joined to the largest
    /// group of cells by crossings at least <see cref="MinStreetWidth"/> wide. A yard behind a gate and every other pocket that
    /// only narrow gaps lead into are false.</summary>
    public static bool[] StreetCells(PathFindingData graph)
    {
        ArgumentNullException.ThrowIfNull(graph);
        int count = graph.Cells.Count;
        if (count == 0) return [];
        var parent = new int[count];
        for (int i = 0; i < count; i++) parent[i] = i;
        // A portal and its reverse (the next index) are the two sides of one crossing: portal i leads into its Cell.
        for (int i = 0; i + 1 < graph.Portals.Count; i += 2)
        {
            WalkPortal portal = graph.Portals[i];
            if (Flat(portal.B - portal.A) < MinStreetWidth) continue;
            int a = Find(portal.Cell), b = Find(graph.Portals[i + 1].Cell);
            if (a != b) parent[a] = b;
        }
        var size = new int[count];
        for (int i = 0; i < count; i++) size[Find(i)]++;
        int main = 0;
        for (int i = 1; i < count; i++)
            if (size[i] > size[main]) main = i;
        var street = new bool[count];
        for (int i = 0; i < count; i++) street[i] = Find(i) == main;
        return street;

        int Find(int cell)
        {
            while (parent[cell] != cell) cell = parent[cell] = parent[parent[cell]];
            return cell;
        }
    }

    /// <summary>Steepest rise between neighbouring polygon centres, per run of horizontal distance, a citizen may stand on or be
    /// placed on. Hypothesis (ENG-41h): ramps, mounds and stairs are not where a street citizen stops; the host's feet check finds
    /// the walk graph up to a metre above the collision there (ENG-41d). Crossing them on the way stays allowed.</summary>
    public const float MaxStandSlope = 0.1f;

    /// <summary>One flag per cell of <paramref name="graph"/>: no neighbouring cell centre is reached by a rise steeper than
    /// <see cref="MaxStandSlope"/>.</summary>
    public static bool[] LevelCells(PathFindingData graph)
    {
        ArgumentNullException.ThrowIfNull(graph);
        var centres = new Vector3[graph.Cells.Count];
        for (int i = 0; i < centres.Length; i++)
            centres[i] = graph.Cells[i].Vertices.Aggregate(Vector3.Zero, (sum, vertex) => sum + vertex) / graph.Cells[i].Vertices.Count;
        var level = new bool[centres.Length];
        Array.Fill(level, true);
        for (int i = 0; i + 1 < graph.Portals.Count; i += 2)
        {
            int a = graph.Portals[i].Cell, b = graph.Portals[i + 1].Cell;
            if (MathF.Abs(centres[a].Y - centres[b].Y) <= MaxStandSlope * MathF.Max(Flat(centres[a] - centres[b]), 1)) continue;
            level[a] = false;
            level[b] = false;
        }
        return level;
    }

    /// <summary>True when the crossing is narrower than <see cref="MinStreetWidth"/>.</summary>
    public static bool IsNarrow(WalkPortal portal)
    {
        ArgumentNullException.ThrowIfNull(portal);
        return Flat(portal.B - portal.A) < MinStreetWidth;
    }

    private static IEnumerable<XmlElement> DistrictElements(VfsArchive scenes, string scenePath)
    {
        var pending = new Queue<string>([scenePath]);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { scenePath };
        int count = 0;
        while (pending.TryDequeue(out string? path))
        {
            VfsEntry entry = scenes.GetEntry(path);
            foreach (XmlElement element in SceneQuestActorReader.Load(scenes, entry).ChildNodes.OfType<XmlElement>())
            {
                if (element.Name == "reference" && element.GetAttribute("node") == "Scene")
                {
                    string target = element.GetAttribute("filename").Trim();
                    if (!target.EndsWith(".osc", StringComparison.OrdinalIgnoreCase) || !seen.Add(target)) continue;
                    if (seen.Count > MaxScenes) throw new UnsupportedFormatException("Too many referenced scenes.", path, entry.Offset);
                    pending.Enqueue(target);
                    continue;
                }
                if (element.Name == "Land") yield return element;
                if (element.Name != "Actor" || !element.HasAttribute("Name") || !element.HasAttribute("Extras")) continue;
                if (++count > MaxHouses * 4) throw new UnsupportedFormatException("Too many scene actors.", path, entry.Offset);
                yield return element;
            }
        }
    }
}

// ENG-41n hypothesis. In the town Land collision, flag 0 covers every road_new and trotuar face,
// while all 66,360 faces of texture 3 have flag 3 or 4. The script asks for random walk points.
// Keep those walks inside one connected stretch of pavement, including the crossings between cells.
internal sealed class StreetGround
{
    private const int TileSize = 500;
    private readonly Dictionary<(int X, int Z), List<(Vector3 A, Vector3 B, Vector3 C)>> _tiles = [];

    internal PathFindingData Graph { get; }
    internal Vector3[] Centres { get; }
    internal bool[] CanStand { get; }
    internal bool[] Crossings { get; }
    internal int[] Component { get; }

    internal StreetGround(PathFindingData graph, CollisionSurface terrain)
    {
        Graph = graph;
        Index(terrain);
        Centres = [.. graph.Cells.Select(cell => cell.Vertices.Aggregate(Vector3.Zero, (sum, v) => sum + v) / cell.Vertices.Count)];
        bool[] paved = StreetMap.StreetCells(graph);
        CanStand = StreetMap.LevelCells(graph);
        for (int i = 0; i < paved.Length; i++)
        {
            paved[i] &= Contains(Centres[i]) && !IsYard(Centres[i]);
            CanStand[i] &= paved[i];
        }

        Crossings = new bool[graph.Portals.Count];
        for (int i = 0; i < Crossings.Length; i += 2)
        {
            WalkPortal gate = graph.Portals[i];
            int a = gate.Cell, b = graph.Portals[i + 1].Cell;
            if (!paved[a] || !paved[b] || StreetMap.IsNarrow(gate)) continue;
            Vector3 middle = (gate.A + gate.B) / 2;
            Crossings[i] = Crossings[i + 1] = Covers(Centres[a], middle) && Covers(Centres[b], middle);
        }

        // A lone level spot would leave a citizen with nowhere else to go.
        Component = new int[paved.Length];
        Array.Fill(Component, -1);
        var pending = new List<int>();
        for (int i = 0; i < paved.Length; i++)
        {
            if (!paved[i] || Component[i] >= 0) continue;
            pending.Clear();
            pending.Add(i);
            Component[i] = i;
            for (int j = 0; j < pending.Count; j++)
            {
                foreach (int exit in graph.Cells[pending[j]].Exits)
                {
                    int next = graph.Portals[exit].Cell;
                    if (!Crossings[exit] || Component[next] >= 0) continue;
                    Component[next] = i;
                    pending.Add(next);
                }
            }
            if (pending.Count(cell => CanStand[cell]) < 2)
                foreach (int cell in pending) CanStand[cell] = false;
        }
    }

    // Grounds behind a fence whose gate is as wide as a street and whose way to the house is paved like one, so neither test tells them apart.
    // Seen in the first one (ENG-168). Corners after zabor_saburov_01 to 04, and after fence_grille_21, 22 and 25 to 29.
    private static readonly Vector2[][] Yards =
    [
        [new(6400, 21500), new(9600, 21500), new(9600, 24300), new(6400, 24300)],
        [new(-13320, 85), new(-15358, -2272), new(-17700, -205), new(-19150, 1060), new(-17940, 2430), new(-16170, 880), new(-15340, 1840)]
    ];

    internal static bool IsYard(Vector3 point) => Yards.Any(corners =>
    {
        bool isInside = false;
        for (int i = 0, last = corners.Length - 1; i < corners.Length; last = i++)
        {
            Vector2 a = corners[i], b = corners[last];
            if (a.Y > point.Z != b.Y > point.Z && point.X < (b.X - a.X) * (point.Z - a.Y) / (b.Y - a.Y) + a.X) isInside = !isInside;
        }

        return isInside;
    });

    // Test the actual leg, since a convex PFD cell can straddle the edge of a road.
    internal bool Covers(Vector3 a, Vector3 b)
    {
        float length = Vector3.Distance(a, b);
        if (length > 4000) return false;
        int steps = Math.Max(1, (int)MathF.Ceiling(length / 5));
        for (int i = 0; i <= steps; i++)
            if (!Contains(Vector3.Lerp(a, b, (float)i / steps))) return false;
        return true;
    }

    internal bool Contains(Vector3 point)
    {
        if (!_tiles.TryGetValue((Tile(point.X), Tile(point.Z)), out var faces)) return false;
        foreach ((Vector3 a, Vector3 b, Vector3 c) in faces)
        {
            Vector3 ab = b - a, ac = c - a, offset = point - a;
            float area = Cross(ab, ac);
            if (area == 0) continue;
            float u = Cross(offset, ac) / area;
            float v = Cross(ab, offset) / area;
            // Allow for the PFD being above the collision floor at the Kains' steps (ENG-41m).
            if (u >= 0 && v >= 0 && u + v <= 1 && MathF.Abs(offset.Y - u * ab.Y - v * ac.Y) <= 125) return true;
        }
        return false;

        static float Cross(Vector3 a, Vector3 b) => a.X * b.Z - a.Z * b.X;
    }

    private static int Tile(float coordinate) => (int)MathF.Floor(coordinate / TileSize);

    private void Index(CollisionSurface terrain)
    {
        // Bound the total number of references even for corrupt, very large triangles.
        int remaining = 1_000_000;
        foreach (CollisionTriangle face in terrain.Triangles)
        {
            if (face.Flag != 0) continue;
            Vector3 a = terrain.Positions[face.A], b = terrain.Positions[face.B], c = terrain.Positions[face.C];
            Vector3 low = Vector3.Min(a, Vector3.Min(b, c)), high = Vector3.Max(a, Vector3.Max(b, c));
            if (low.X < -1e6f || low.Z < -1e6f || high.X > 1e6f || high.Z > 1e6f)
                throw new UnsupportedFormatException("Terrain exceeds the town coordinate range.");
            for (int x = Tile(low.X); x <= Tile(high.X); x++)
            {
                for (int z = Tile(low.Z); z <= Tile(high.Z); z++)
                {
                    if (--remaining < 0) throw new UnsupportedFormatException("Too many town terrain references.");
                    if (!_tiles.TryGetValue((x, z), out var faces)) _tiles.Add((x, z), faces = []);
                    faces.Add((a, b, c));
                }
            }
        }
    }
}
