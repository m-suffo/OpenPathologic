using Godot;

namespace OpenPathologic.Godot;

/// <summary>The triangles of one mesh that a person can stand on, ordered so that a vertical line finds the few it can cross (ENG-154).
/// Godot's own triangle tree keeps the walls and the roofs' sides too and takes several times the memory. Immutable, any thread.</summary>
internal sealed class FloorMesh
{
    private const int LeafTriangles = 8;
    // Godot's own test ignores a triangle this thin seen from above.
    private const float LeastArea = 0.00001f;
    // Nobody falls through the seam between two triangles.
    private const float SeamMeters = 0.0002f;

    // A box of the ground plan. A leaf holds triangles from Start; the children of any other are the next node and the one at Start.
    private readonly record struct Node(float MinX, float MinZ, float MaxX, float MaxZ, int Start, int Count);

    private readonly (Vector3 A, Vector3 B, Vector3 C)[] _triangles;
    private readonly Node[] _nodes;

    private FloorMesh((Vector3 A, Vector3 B, Vector3 C)[] triangles, Node[] nodes) => (_triangles, _nodes) = (triangles, nodes);

    internal long Bytes => _triangles.Length * 36L + _nodes.Length * 24L;
    internal int TriangleCount => _triangles.Length;

    internal static FloorMesh Build(IReadOnlyList<RoomGeometry.SurfaceArrays> surfaces, Transform3D place)
    {
        bool isMoved = place != Transform3D.Identity;
        var found = new List<(Vector3 A, Vector3 B, Vector3 C)>();
        foreach (RoomGeometry.SurfaceArrays surface in surfaces)
            for (int i = 0; i + 2 < surface.Indices.Length; i += 3)
            {
                Vector3 a = surface.Vertices[surface.Indices[i]], b = surface.Vertices[surface.Indices[i + 1]], c = surface.Vertices[surface.Indices[i + 2]];
                if (isMoved) (a, b, c) = (place * a, place * b, place * c);
                Vector3 normal = (b - a).Cross(c - a);
                if (MathF.Abs(normal.Y) >= LeastArea && RoomCharacter.IsFloor(normal)) found.Add((a, b, c));
            }
        var triangles = found.ToArray();
        var nodes = new List<Node>();
        if (triangles.Length != 0) Split(triangles, 0, triangles.Length, nodes);
        return new FloorMesh(triangles, [.. nodes]);
    }

    /// <summary>The highest floor over the point between two heights, or null.</summary>
    internal float? Under(float x, float z, float top, float bottom)
    {
        float? best = null;
        if (_nodes.Length == 0) return best;
        Span<int> pending = stackalloc int[64];
        int waiting = 1;
        pending[0] = 0;
        while (waiting != 0)
        {
            int at = pending[--waiting];
            Node node = _nodes[at];
            if (x < node.MinX || x > node.MaxX || z < node.MinZ || z > node.MaxZ) continue;
            if (node.Count == 0)
            {
                pending[waiting++] = at + 1;
                pending[waiting++] = node.Start;
                continue;
            }
            foreach ((Vector3 a, Vector3 b, Vector3 c) in _triangles.AsSpan(node.Start, node.Count))
                if (Height(a, b, c, x, z) is { } y && y <= top && y >= bottom && (best == null || y > best)) best = y;
        }
        return best;
    }

    private static float? Height(Vector3 a, Vector3 b, Vector3 c, float x, float z)
    {
        double bx = (double)b.X - a.X, bz = (double)b.Z - a.Z, cx = (double)c.X - a.X, cz = (double)c.Z - a.Z, px = (double)x - a.X, pz = (double)z - a.Z;
        double area = bx * cz - bz * cx, side = Math.Sign(area);
        double overB = px * cz - pz * cx, overC = bx * pz - bz * px, overA = area - overB - overC;
        // Each over its side is a distance to the edge.
        if (side * overB < -SeamMeters * Math.Sqrt(cx * cx + cz * cz) || side * overC < -SeamMeters * Math.Sqrt(bx * bx + bz * bz) ||
            side * overA < -SeamMeters * Math.Sqrt((cx - bx) * (cx - bx) + (cz - bz) * (cz - bz))) return null;
        return (float)(a.Y + (overB * ((double)b.Y - a.Y) + overC * ((double)c.Y - a.Y)) / area);
    }

    private static void Split((Vector3 A, Vector3 B, Vector3 C)[] triangles, int start, int count, List<Node> nodes)
    {
        float minX = float.MaxValue, minZ = float.MaxValue, maxX = float.MinValue, maxZ = float.MinValue;
        for (int i = start; i < start + count; i++)
        {
            (Vector3 a, Vector3 b, Vector3 c) = triangles[i];
            minX = MathF.Min(minX, MathF.Min(a.X, MathF.Min(b.X, c.X)));
            minZ = MathF.Min(minZ, MathF.Min(a.Z, MathF.Min(b.Z, c.Z)));
            maxX = MathF.Max(maxX, MathF.Max(a.X, MathF.Max(b.X, c.X)));
            maxZ = MathF.Max(maxZ, MathF.Max(a.Z, MathF.Max(b.Z, c.Z)));
        }
        (minX, minZ, maxX, maxZ) = (minX - SeamMeters, minZ - SeamMeters, maxX + SeamMeters, maxZ + SeamMeters);
        int at = nodes.Count;
        if (count <= LeafTriangles)
        {
            nodes.Add(new Node(minX, minZ, maxX, maxZ, start, count));
            return;
        }
        nodes.Add(default);
        bool isWide = maxX - minX > maxZ - minZ;
        Array.Sort(triangles, start, count, Comparer<(Vector3 A, Vector3 B, Vector3 C)>.Create((left, right) => isWide
            ? (left.A.X + left.B.X + left.C.X).CompareTo(right.A.X + right.B.X + right.C.X)
            : (left.A.Z + left.B.Z + left.C.Z).CompareTo(right.A.Z + right.B.Z + right.C.Z)));
        int half = count / 2;
        Split(triangles, start, half, nodes);
        int second = nodes.Count;
        Split(triangles, start + half, count - half, nodes);
        nodes[at] = new Node(minX, minZ, maxX, maxZ, second, 0);
    }
}

/// <summary>The floors of the town's own meshes, for <see cref="StreetFloor"/>. Each is made on another thread from the data that built its
/// mesh, so nothing is read back from the graphics card (ENG-154). A child of the town, and gone with it. Main thread only.</summary>
internal sealed partial class TownFloors : Node
{
    private readonly Dictionary<ulong, (Transform3D Place, Task<FloorMesh> Floor)> _floors = [];

    /// <param name="node">Already in its place.</param>
    /// <param name="surfaces">What its mesh was made from, in the coordinates of the mesh.</param>
    internal void Add(MeshInstance3D node, IReadOnlyList<RoomGeometry.SurfaceArrays> surfaces)
    {
        Transform3D place = node.Transform;
        _floors.Add(node.GetInstanceId(), (place, Task.Run(() => FloorMesh.Build(surfaces, place))));
    }

    /// <summary>The floor of a model, or null when the town was not built with it or it was moved since.</summary>
    internal Task<FloorMesh>? Of(MeshInstance3D node, Transform3D world) =>
        _floors.TryGetValue(node.GetInstanceId(), out var known) && known.Place == world ? known.Floor : null;

    /// <summary>What they take, for a check. Waits for all.</summary>
    internal (int Meshes, long Triangles, long Bytes) Size => (_floors.Count, _floors.Values.Sum(each => (long)each.Floor.Result.TriangleCount), _floors.Values.Sum(each => each.Floor.Result.Bytes));
}
