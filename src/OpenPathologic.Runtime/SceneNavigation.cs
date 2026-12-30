using System.Collections.ObjectModel;
using System.Numerics;
using System.Xml;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Formats.Vfs;

namespace OpenPathologic.Runtime;

/// <summary>Routes between scene positions using the scene's directed PFD links. All coordinates are in scene units.</summary>
public sealed class SceneNavigation
{
    private const int MaxSceneCount = 128;
    private const int MaxXmlSize = 1024 * 1024;
    private readonly PathFindingData _data;

    /// <summary>Uses the supplied graph without taking ownership of its collections.</summary>
    public SceneNavigation(PathFindingData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        _data = data;
    }

    /// <summary>The walk polygons and crossings this navigation routes over.</summary>
    public PathFindingData Graph => _data;

    /// <summary>Follows Scene references in a caller-owned archive. Returns null if no PathFinding entry is declared.</summary>
    public static SceneNavigation? Read(VfsArchive scenes, string scenePath)
    {
        ArgumentNullException.ThrowIfNull(scenes);
        var pending = new Queue<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        pending.Enqueue(scenes.GetEntry(scenePath).Path);
        while (pending.TryDequeue(out string? path))
        {
            if (!seen.Add(path)) continue;
            VfsEntry scene = scenes.GetEntry(path);
            using var input = new MemoryStream(ReadBytes(scene, MaxXmlSize), writable: false);
            using var reader = XmlReader.Create(input, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                ConformanceLevel = ConformanceLevel.Fragment
            });
            try
            {
                while (reader.Read())
                {
                    if (reader.Depth == 0 && reader.NodeType == XmlNodeType.EndElement) break;
                    if (reader.Depth != 1 || reader.NodeType != XmlNodeType.Element) continue;
                    if (reader.Name == "reference" && reader["node"] == "Scene")
                    {
                        if (seen.Count + pending.Count >= MaxSceneCount)
                            throw new UnsupportedFormatException("Too many navigation scene references.", scene.Path);
                        pending.Enqueue(Key("filename"));
                    }
                    if (reader.Name == "PathFinding")
                    {
                        VfsEntry entry = scenes.GetEntry(Key("DataFile"));
                        return new SceneNavigation(PathFindingParser.Parse(ReadBytes(entry, PathFindingParser.MaxSize)));
                    }
                }
            }
            catch (XmlException error)
            {
                throw new MalformedDataException("Invalid navigation scene XML.", scene.Path, scene.Offset, error);
            }

            string Key(string attribute)
            {
                try { return scenes.GetEntry(reader[attribute] ?? string.Empty).Path; }
                catch (Exception error) when (error is ArgumentException or KeyNotFoundException)
                {
                    throw new MalformedDataException("Invalid navigation reference.", scene.Path, scene.Offset, error);
                }
            }
        }
        return null;

        byte[] ReadBytes(VfsEntry entry, int limit)
        {
            if (entry.Size > limit) throw new UnsupportedFormatException("Navigation resource exceeds the size limit.", entry.Path);
            var bytes = new byte[entry.Size];
            if (scenes.ReadPrefix(entry.Path, bytes) != bytes.Length)
                throw new MalformedDataException("Truncated navigation resource.", entry.Path);
            return bytes;
        }
    }

    private Vector3[]? _centres;
    private (float MinX, float MaxX, float MinZ, float MaxZ)[]? _bounds;
    private StreetGround? _ground;

    internal void SetGround(StreetGround? ground)
    {
        if (ground != null && ground.Graph != _data)
            throw new ArgumentException("The street map belongs to a different walk graph.", nameof(ground));
        _ground = ground;
    }

    private bool[]? _street;
    private bool[]? _level;

    // The cells of the street (ENG-41h): see StreetMap.StreetCells.
    private bool[] Level => _level ??= StreetMap.LevelCells(_data);
    private bool[] Street => _street ??= StreetMap.StreetCells(_data);

    /// <summary>Tests the connected width filter (<see cref="StreetMap.MinStreetWidth"/>) and, when the quest world has
    /// attached its town map, the pavement at the actual position.</summary>
    public bool IsStreet(Vector3 point)
    {
        int cell = LocateWalker(point);
        return cell >= 0 && Street[cell] && (_ground == null || _ground.Contains(point));
    }

    /// <summary>Whether <paramref name="point"/> is street from which <see cref="RandomPoint"/> can go on.</summary>
    internal bool CanWander(Vector3 point) => IsStreet(point) && _ground?.CanStand[LocateWalker(point)] != false;

    /// <summary>A random point inside a walk polygon whose centre lies within <paramref name="radius"/> of
    /// <paramref name="center"/> (horizontally, and within three metres of its height), or null when none does. Polygons are
    /// taken as convex. With <paramref name="streetOnly"/> only level street polygons qualify. With town terrain attached
    /// the result is the centre of another such polygon on the same stretch of pavement.</summary>
    public Vector3? RandomPoint(Vector3 center, float radius, Random random, bool streetOnly = false)
    {
        ArgumentNullException.ThrowIfNull(random);
        if (!float.IsFinite(center.LengthSquared()) || !float.IsFinite(radius)) throw new ArgumentOutOfRangeException(nameof(center));
        StreetGround? ground = streetOnly ? _ground : null;
        int from = ground == null ? -1 : LocateWalker(center);
        if (ground != null && (from < 0 || ground.Component[from] < 0)) return null;
        _centres ??= _ground?.Centres ?? [.. _data.Cells.Select(cell => cell.Vertices.Aggregate(Vector3.Zero, (sum, vertex) => sum + vertex) / cell.Vertices.Count)];
        int chosen = -1;
        int seen = 0;
        for (int i = 0; i < _centres.Length; i++)
        {
            if (ground != null && (i == from || !ground.CanStand[i] || ground.Component[i] != ground.Component[from])) continue;
            float x = _centres[i].X - center.X;
            float z = _centres[i].Z - center.Z;
            if (x * x + z * z > radius * radius || Math.Abs(_centres[i].Y - center.Y) > 300 || (streetOnly && !(Street[i] && Level[i]))) continue;
            if (random.Next(++seen) == 0) chosen = i;
        }
        if (chosen < 0) return null;
        // A random offset within a mixed polygon could put the goal back on grass.
        if (ground != null) return _centres[chosen];
        IReadOnlyList<Vector3> vertices = _data.Cells[chosen].Vertices;
        var weights = new float[vertices.Count];
        float total = 0;
        for (int i = 0; i < weights.Length; i++) total += weights[i] = random.NextSingle() + 0.01f;
        Vector3 point = Vector3.Zero;
        for (int i = 0; i < weights.Length; i++) point += vertices[i] * (weights[i] / total);
        // Keep off the polygon's edges, where the walls and fences are (ENG-41h): half way from the centroid to the drawn point.
        Vector3 centroid = vertices.Aggregate(Vector3.Zero, (sum, vertex) => sum + vertex) / vertices.Count;
        return centroid + (point - centroid) * 0.5f;
    }

    // Added to the cost of every crossing narrower than the street width, so a route between two points of the street never
    // goes through a gate into a yard and out of another (hypothesis, ENG-41h), while a route to a point inside a yard still exists.
    private const float NarrowCost = 1_000_000;

    // What a search needs of every crossing, and its notes, kept from one search to the next: a search over the whole town would
    // otherwise allocate a megabyte. An entry belongs to the running search only when its mark is the search's.
    private sealed class SearchNotes(PathFindingData data)
    {
        internal Vector3[] Middle { get; } = [.. data.Portals.Select(portal => (portal.A + portal.B) * 0.5f)];
        internal bool[] IsNarrow { get; } = [.. data.Portals.Select(portal => StreetMap.IsNarrow(portal))];
        internal int[] Cell { get; } = [.. data.Portals.Select(portal => portal.Cell)];
        // The links of crossing i are those from FirstLink[i] to FirstLink[i + 1].
        internal WalkLink[] Links { get; } = [.. data.Portals.SelectMany(portal => portal.Links)];
        internal int[] FirstLink { get; } = LinkStarts(data);
        internal float[] Cost { get; } = new float[data.Portals.Count];
        internal int[] Previous { get; } = new int[data.Portals.Count];
        internal int[] Mark { get; } = new int[data.Portals.Count];
        internal PriorityQueue<int, float> Pending { get; } = new();
        internal int Search { get; set; }

        private static int[] LinkStarts(PathFindingData data)
        {
            var starts = new int[data.Portals.Count + 1];
            for (int i = 0; i < data.Portals.Count; i++) starts[i + 1] = starts[i] + data.Portals[i].Links.Count;
            return starts;
        }
    }

    private SearchNotes? _notes;
    // Who picks a goal asks for the way there, and again on setting out.
    private (Vector3 Start, Vector3 Target, bool IsDirect, StreetGround? Ground, IReadOnlyList<Vector3> Path)? _last;

    /// <summary>Returns crossings in order and the requested endpoint, or an empty list for an unreachable target. A crossing
    /// narrower than <see cref="StreetMap.MinStreetWidth"/> costs far more than its length. Between paved cells the same
    /// penalty applies to unpaved links. A bend may include an extra point inside the cell to stay on pavement. With
    /// <paramref name="direct"/> neither counts and the shortest way is taken. One search at a time.</summary>
    public IReadOnlyList<Vector3> FindPath(Vector3 start, Vector3 target, bool direct = false)
    {
        if (_last is { } last && last.Start == start && last.Target == target && last.IsDirect == direct && last.Ground == _ground) return last.Path;
        IReadOnlyList<Vector3> path = Search(start, target, direct);
        _last = (start, target, direct, _ground, path);
        return path;
    }

    private ReadOnlyCollection<Vector3> Search(Vector3 start, Vector3 target, bool direct)
    {
        int from = LocateWalker(start);
        int to = LocateWalker(target);
        if (from < 0 || to < 0) return ReadOnlyCollection<Vector3>.Empty;
        if (from == to) return new([target]);

        // The adapter also calls FindPath directly. Prefer paved links between street endpoints,
        // leaving routes to quest actors inside yards available.
        StreetGround? ground = !direct && _ground != null && _ground.Component[from] >= 0 && _ground.Component[to] >= 0 ? _ground : null;
        SearchNotes notes = _notes ??= new(_data);
        PriorityQueue<int, float> pending = notes.Pending;
        pending.Clear();
        int search = ++notes.Search;
        foreach (int exit in _data.Cells[from].Exits)
            Visit(exit, -1, Vector3.Distance(start, Middle(exit)));
        while (pending.TryDequeue(out int index, out float priority))
        {
            float cost = notes.Cost[index];
            if (priority > cost + Vector3.Distance(Middle(index), target)) continue;
            if (notes.Cell[index] == to)
            {
                var route = new List<int>();
                for (int i = index; i >= 0; i = notes.Previous[i]) route.Add(i);
                route.Reverse();
                List<Vector3> points = Crossings(route, start, target);
                if (ground != null && ground.Component[from] == ground.Component[to] && route.All(i => ground.Crossings[i]))
                    points = PavedPath(ground, route, points, from, start, target);
                return points.AsReadOnly();
            }
            for (int i = notes.FirstLink[index]; i < notes.FirstLink[index + 1]; i++) Visit(notes.Links[i].Portal, index, cost + notes.Links[i].Cost);
        }
        return ReadOnlyCollection<Vector3>.Empty;

        void Visit(int index, int previous, float cost)
        {
            if (!direct && notes.IsNarrow[index] || (ground != null && !ground.Crossings[index])) cost += NarrowCost;
            if (notes.Mark[index] == search && notes.Cost[index] <= cost) return;
            (notes.Mark[index], notes.Cost[index], notes.Previous[index]) = (search, cost, previous);
            pending.Enqueue(index, cost + Vector3.Distance(Middle(index), target));
        }
    }

    // Keep the usual straightening wherever it stays on pavement. Otherwise take the validated
    // midpoint and, at a bend, the cell centre that connects the two paved half-crossings.
    private List<Vector3> PavedPath(StreetGround ground, List<int> route, List<Vector3> points, int from, Vector3 start, Vector3 target)
    {
        Vector3 previous = start;
        foreach (Vector3 point in points)
        {
            if (!ground.Covers(previous, point)) break;
            if (point == target) return points;
            previous = point;
        }

        var path = new List<Vector3>();
        previous = start;
        for (int i = 0; i <= route.Count; i++)
        {
            Vector3 next = i == route.Count ? target : Middle(route[i]);
            if (!ground.Covers(previous, next)) path.Add(ground.Centres[from]);
            path.Add(next);
            previous = next;
            if (i < route.Count) from = _data.Portals[route[i]].Cell;
        }
        return path;
    }

    private Vector3 Middle(int index) => (_notes ??= new(_data)).Middle[index];

    private List<Vector3> Crossings(List<int> route, Vector3 start, Vector3 target)
    {
        var points = route.Select(Middle).ToList();
        points.Add(target);
        // Straighten local zigzags without skipping a crossing. Keep away from
        // portal ends so adjacent corners never collapse into a single step.
        for (int pass = 0; pass < 3; pass++)
        {
            for (int i = 0; i < route.Count; i++)
            {
                WalkPortal gate = _data.Portals[route[i]];
                Vector3 before = i == 0 ? start : points[i - 1];
                Vector3 line = points[i + 1] - before;
                Vector3 edge = gate.B - gate.A;
                float determinant = Cross(edge, line);
                if (Math.Abs(determinant) < 0.001f) continue;
                float fraction = Cross(before - gate.A, line) / determinant;
                points[i] = gate.A + edge * Math.Clamp(fraction, 0.15f, 0.85f);
            }
        }
        return points;
    }

    private static float Cross(Vector3 a, Vector3 b) => a.X * b.Z - a.Z * b.X;

    // A walker stands on the collision floor, which can lie more than 0.75 m under the walk polygon on a ramp or stairs (ENG-41m: a
    // citizen at the foot of the Kains' steps stood 1.1 m under the polygon, so it was neither "street" nor able to find a route). When
    // no polygon is within reach in height, take the one under or over the point.
    private int LocateWalker(Vector3 point)
    {
        int cell = Locate(point);
        return cell >= 0 ? cell : Locate(point, anyHeight: true);
    }

    // The cells that reach into each square of the map, by number.
    private const float SquareSize = 1000;
    private Dictionary<(int X, int Z), List<int>>? _squares;

    private static int SquareOf(float value) => (int)Math.Clamp(MathF.Floor(value / SquareSize), int.MinValue / 2, int.MaxValue / 2);

    private static Dictionary<(int X, int Z), List<int>> Squares((float MinX, float MaxX, float MinZ, float MaxZ)[] bounds)
    {
        var squares = new Dictionary<(int X, int Z), List<int>>();
        for (int i = 0; i < bounds.Length; i++)
            for (int x = SquareOf(bounds[i].MinX); x <= SquareOf(bounds[i].MaxX); x++)
                for (int z = SquareOf(bounds[i].MinZ); z <= SquareOf(bounds[i].MaxZ); z++)
                {
                    if (!squares.TryGetValue((x, z), out List<int>? cells)) squares.Add((x, z), cells = []);
                    cells.Add(i);
                }
        return squares;
    }

    // Pick the closest floor, including at stairs and overlapping storeys. Some locators are slightly outside a cell.
    private int Locate(Vector3 point, bool anyHeight = false)
    {
        if (!float.IsFinite(point.LengthSquared())) throw new ArgumentOutOfRangeException(nameof(point));
        int result = -1;
        float best = anyHeight ? float.MaxValue : 75 * 75;
        _bounds ??= [.. _data.Cells.Select(cell => (
            MinX: cell.Vertices.Min(v => v.X) - 25, MaxX: cell.Vertices.Max(v => v.X) + 25,
            MinZ: cell.Vertices.Min(v => v.Z) - 25, MaxZ: cell.Vertices.Max(v => v.Z) + 25))];
        _squares ??= Squares(_bounds);
        // In the order of the cells, as the first of two equally near ones counts.
        foreach (int i in _squares.GetValueOrDefault((SquareOf(point.X), SquareOf(point.Z)), []))
        {
            (float minX, float maxX, float minZ, float maxZ) = _bounds[i];
            if (point.X < minX || point.X > maxX || point.Z < minZ || point.Z > maxZ) continue;
            IReadOnlyList<Vector3> vertices = _data.Cells[i].Vertices;
            Vector3 a = vertices[0];
            for (int j = 1; j + 1 < vertices.Count; j++)
            {
                Vector3 b = vertices[j];
                Vector3 c = vertices[j + 1];
                if (point.X < Math.Min(a.X, Math.Min(b.X, c.X)) - 25 ||
                    point.X > Math.Max(a.X, Math.Max(b.X, c.X)) + 25 ||
                    point.Z < Math.Min(a.Z, Math.Min(b.Z, c.Z)) - 25 ||
                    point.Z > Math.Max(a.Z, Math.Max(b.Z, c.Z)) + 25) continue;
                Vector3 ab = b - a;
                Vector3 ac = c - a;
                float area = Cross(ab, ac);
                if (area == 0) continue;
                float u = Cross(point - a, ac) / area;
                float v = Cross(ab, point - a) / area;
                if (u >= 0 && v >= 0 && u + v <= 1) Consider(a + u * ab + v * ac, i);
                else
                {
                    if (j == 1) Edge(a, b, i);
                    Edge(b, c, i);
                    if (j + 2 == vertices.Count) Edge(c, a, i);
                }
            }
        }
        return result;

        void Edge(Vector3 a, Vector3 b, int cell)
        {
            Vector3 delta = b - a;
            Vector3 flat = delta with { Y = 0 };
            float t = Vector3.Dot(point - a, flat) / flat.LengthSquared();
            Consider(a + Math.Clamp(t, 0, 1) * delta, cell);
        }

        void Consider(Vector3 position, int cell)
        {
            Vector3 offset = point - position;
            if (anyHeight && offset.X * offset.X + offset.Z * offset.Z > 25 * 25) return;
            // Prefer a containing cell to an adjacent, slightly higher polygon.
            float score = 9 * (offset.X * offset.X + offset.Z * offset.Z) + offset.Y * offset.Y;
            if (!float.IsFinite(score) || score >= best) return;
            best = score;
            result = cell;
        }
    }
}
