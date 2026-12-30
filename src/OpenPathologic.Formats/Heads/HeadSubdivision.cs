using System.Numerics;

namespace OpenPathologic.Formats.Heads;

/// <summary>A head part with every triangle split in four and rounded (Loop's scheme), except at its borders and folds.
/// The vertices are fixed mixes of the read ones, so a moved face is smoothed by placing them again.</summary>
public sealed class HeadSubdivision
{
    // About 73 degrees: the edges of the lips and lids, which would open if they were rounded away.
    private const float FoldCosine = 0.3f;
    private readonly (int Source, float Weight)[][] _mixes;

    /// <summary>Splits a part <paramref name="levels"/> times. With none, the part stays as read.</summary>
    public HeadSubdivision(HeadPart part, int levels)
    {
        ArgumentNullException.ThrowIfNull(part);
        ArgumentOutOfRangeException.ThrowIfNegative(levels);
        Part = part;
        _mixes = [.. part.Positions.Select((_, i) => new[] { (i, 1f) })];
        for (int i = 0; i < levels; i++)
        {
            (Part, _mixes) = Split(Part, _mixes);
            var positions = new Vector3[_mixes.Length];
            Place([.. part.Positions], positions);
            Part = Part with { Positions = positions };
        }
    }

    /// <summary>The split part at rest. It has no rig: the read part keeps it.</summary>
    public HeadPart Part { get; }

    /// <summary>Places the split part's vertices for the read part's vertices.</summary>
    public void Place(ReadOnlySpan<Vector3> read, Span<Vector3> positions)
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(positions.Length, _mixes.Length);
        for (int i = 0; i < positions.Length; i++)
        {
            Vector3 sum = Vector3.Zero;
            foreach ((int source, float weight) in _mixes[i]) sum += read[source] * weight;
            positions[i] = sum;
        }
    }

    private static (HeadPart, (int, float)[][]) Split(HeadPart part, (int Source, float Weight)[][] mixes)
    {
        // The two sides of a texture seam are one vertex for the shape and two for the texture.
        int[] shared = [.. Enumerable.Range(0, mixes.Length)];
        foreach ((int first, int second) in part.Seams) shared[Math.Max(first, second)] = shared[Math.Min(first, second)];
        var wings = new Dictionary<(int, int), List<int>>();
        for (int i = 0; i < part.Indices.Count; i++)
        {
            (int a, int b, int c) = (Corner(i, 0), Corner(i, 1), Corner(i, 2));
            if (!wings.TryGetValue(Edge(a, b), out List<int>? opposite)) wings.Add(Edge(a, b), opposite = []);
            opposite.Add(c);
        }
        var neighbors = new Dictionary<int, HashSet<int>>();
        var kept = new HashSet<int>();
        foreach (((int a, int b), List<int> opposite) in wings)
        {
            Around(a).Add(b);
            Around(b).Add(a);
            if (opposite is not [int left, int right] || IsFold(a, b, left, right)) kept.UnionWith([a, b]);
        }

        // Borders and folds stay on their lines: the neck still meets the body, and the lids and lips keep their opening.
        var result = new List<(int, float)[]>(mixes.Length * 4);
        for (int i = 0; i < mixes.Length; i++)
            result.Add(neighbors.ContainsKey(shared[i]) && !kept.Contains(shared[i]) ? Mix(Rounded(shared[i])) : mixes[i]);
        var uvs = new List<Vector2>(part.UVs);
        var middles = new Dictionary<(int, int), int>();
        var firstOfEdge = new Dictionary<(int, int), int>();
        List<(int, int)> seams = [.. part.Seams];
        var indices = new ushort[part.Indices.Count * 4];
        for (int i = 0; i < part.Indices.Count; i += 3)
        {
            int a = part.Indices[i], b = part.Indices[i + 1], c = part.Indices[i + 2];
            int ab = Middle(a, b), bc = Middle(b, c), ca = Middle(c, a);
            int[] split = [a, ab, ca, ab, b, bc, ca, bc, c, ab, bc, ca];
            for (int j = 0; j < split.Length; j++) indices[i * 4 + j] = checked((ushort)split[j]);
        }
        HeadMaterial[] materials = [.. part.Materials.Select(range =>
            range with { FirstIndex = range.FirstIndex * 4, TriangleCount = range.TriangleCount * 4 })];
        return (new HeadPart(new Vector3[result.Count], uvs, indices, materials, seams, new HeadRig([], [], [], [])), [.. result]);

        // Both faces of an edge turn the same way around it when the surface is flat there.
        bool IsFold(int a, int b, int left, int right)
        {
            Vector3 along = part.Positions[b] - part.Positions[a];
            Vector3 first = Vector3.Cross(along, part.Positions[left] - part.Positions[a]);
            Vector3 second = Vector3.Cross(part.Positions[right] - part.Positions[a], along);
            return Vector3.Dot(first, second) < FoldCosine * first.Length() * second.Length();
        }

        int Corner(int index, int step) => shared[part.Indices[index - index % 3 + (index + step) % 3]];

        HashSet<int> Around(int vertex)
        {
            if (!neighbors.TryGetValue(vertex, out HashSet<int>? around)) neighbors.Add(vertex, around = []);
            return around;
        }

        int Middle(int a, int b)
        {
            if (middles.TryGetValue(Edge(a, b), out int middle)) return middle;
            middles.Add(Edge(a, b), middle = result.Count);
            uvs.Add((part.UVs[a] + part.UVs[b]) / 2);
            result.Add(Mix(Halfway(shared[a], shared[b])));
            if (!firstOfEdge.TryAdd(Edge(shared[a], shared[b]), middle)) seams.Add((firstOfEdge[Edge(shared[a], shared[b])], middle));
            return middle;
        }

        IEnumerable<(int, float)> Halfway(int a, int b)
        {
            if (wings[Edge(a, b)] is not [int left, int right] || kept.Contains(a) && kept.Contains(b)) return [(a, 0.5f), (b, 0.5f)];
            return [(a, 0.375f), (b, 0.375f), (left, 0.125f), (right, 0.125f)];
        }

        IEnumerable<(int, float)> Rounded(int vertex)
        {
            int count = neighbors[vertex].Count;
            float each = (count == 3 ? 3 / 16f : 3f / (8 * count));
            return neighbors[vertex].Select(other => (other, each)).Append((vertex, 1 - count * each));
        }

        (int, float)[] Mix(IEnumerable<(int Vertex, float Weight)> parts) => [.. parts
            .SelectMany(each => mixes[each.Vertex].Select(mix => (mix.Source, Weight: mix.Weight * each.Weight)))
            .GroupBy(mix => mix.Source, (source, same) => (source, same.Sum(mix => mix.Weight))).Where(mix => mix.Item2 != 0)];
    }

    private static (int, int) Edge(int a, int b) => a < b ? (a, b) : (b, a);
}
