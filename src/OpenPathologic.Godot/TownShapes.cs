using Godot;
using OpenPathologic.Formats.Meshes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace OpenPathologic.Godot;

/// <summary>The large models of a town being built, to use one mesh for all that are the same shape somewhere else (ENG-175). The files hold
/// each one in its place in the world, as if they were different. Keeps the points of each shape until the town is built. Main thread only.</summary>
internal sealed class TownShapes
{
    /// <summary>One mesh on the graphics card. <paramref name="Parts"/> has, for each surface of the model, its own mesh when it is a window or
    /// a disease decal, which are drawn apart.</summary>
    internal sealed record Shape(TownFiles.Model Model, ArrayMesh Mesh, int Triangles, IReadOnlyList<ArrayMesh?> Parts);

    // Four in ten of the vertices are in the copies of models this large. The small ones are many and weigh little.
    private const int LeastVertices = 1000;
    // The files round each point where it stands, so two copies never agree exactly.
    private const float MaxGapMeters = 0.004f, MaxNormalGap = 0.01f;
    private readonly Dictionary<string, List<Shape>> _shapes = new(StringComparer.Ordinal);

    /// <summary>How many models use the mesh of another one.</summary>
    internal int SharedCount { get; private set; }

    /// <summary>What two copies have in common: textures, groups, triangles and texture coordinates. Null for a model too small to look for.
    /// Any thread.</summary>
    internal static string? SignatureOf(IReadOnlyList<TownFiles.Surface> surfaces)
    {
        if (surfaces.Sum(surface => surface.Arrays.Vertices.Length) < LeastVertices) return null;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach ((MeshGroup group, RoomGeometry.SurfaceArrays arrays) in surfaces)
        {
            hash.AppendData(Encoding.UTF8.GetBytes($"{group.TextureName?.ToUpperInvariant()}|{group.GroupId}|{group.Layout}|{arrays.Vertices.Length}|{arrays.Normals.Length}|{arrays.UVs.Length}|{arrays.Indices.Length}|"));
            hash.AppendData(MemoryMarshal.AsBytes(arrays.Indices.AsSpan()));
            hash.AppendData(MemoryMarshal.AsBytes(arrays.UVs.AsSpan()));
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    /// <summary>The shape this model is a copy of and where the copy stands, or null when it is a new one.</summary>
    internal (Shape Shape, Transform3D Place)? Find(TownFiles.Model model)
    {
        if (model.Signature == null || !_shapes.TryGetValue(model.Signature, out List<Shape>? shapes)) return null;
        foreach (Shape shape in shapes)
            if (Fit(shape.Model.Surfaces, model.Surfaces) is { } place)
            {
                SharedCount++;
                return (shape, place);
            }
        return null;
    }

    internal void Add(Shape shape)
    {
        if (shape.Model.Signature is not { } signature) return;
        if (!_shapes.TryGetValue(signature, out List<Shape>? shapes)) _shapes.Add(signature, shapes = []);
        shapes.Add(shape);
    }

    /// <summary>How to turn and move the first model onto the second, or null when no way brings every point and normal to its place.</summary>
    internal static Transform3D? Fit(IReadOnlyList<TownFiles.Surface> from, IReadOnlyList<TownFiles.Surface> to)
    {
        (Vector3 fromMiddle, Vector3 toMiddle) = (Middle(from), Middle(to));
        // The farthest point from the middle, and the farthest one from the line through both, give the turn the least error.
        (int Surface, int Vertex) first = Farthest(point => (point - fromMiddle).LengthSquared());
        Vector3 along = At(from, first) - fromMiddle;
        if (along.LengthSquared() < 0.0001f) return null;
        Vector3 line = along.Normalized();
        (int Surface, int Vertex) second = Farthest(point => (point - fromMiddle).Cross(line).LengthSquared());
        if ((At(from, second) - fromMiddle).Cross(line).LengthSquared() < 0.0001f) return null;
        Vector3 toAlong = At(to, first) - toMiddle, toSide = At(to, second) - toMiddle;
        if (toAlong.Cross(toSide).LengthSquared() < 0.000001f) return null;
        // Never a mirror image: its triangles would face inwards.
        Basis turn = Frame(toAlong, toSide) * Frame(along, At(from, second) - fromMiddle).Transposed();
        if (turn.IsEqualApprox(Basis.Identity)) turn = Basis.Identity;
        var place = new Transform3D(turn, toMiddle - turn * fromMiddle);
        for (int i = 0; i < from.Count; i++)
        {
            RoomGeometry.SurfaceArrays a = from[i].Arrays, b = to[i].Arrays;
            for (int j = 0; j < a.Vertices.Length; j++)
                if ((place * a.Vertices[j]).DistanceSquaredTo(b.Vertices[j]) > MaxGapMeters * MaxGapMeters) return null;
            for (int j = 0; j < a.Normals.Length; j++)
                if ((turn * a.Normals[j]).DistanceSquaredTo(b.Normals[j]) > MaxNormalGap * MaxNormalGap) return null;
        }
        return place;

        (int, int) Farthest(Func<Vector3, float> measure)
        {
            (int, int) best = default;
            float most = -1;
            for (int i = 0; i < from.Count; i++)
            {
                Vector3[] points = from[i].Arrays.Vertices;
                for (int j = 0; j < points.Length; j++)
                    if (measure(points[j]) is var distance && distance > most) (most, best) = (distance, (i, j));
            }
            return best;
        }

        static Vector3 At(IReadOnlyList<TownFiles.Surface> surfaces, (int Surface, int Vertex) at) => surfaces[at.Surface].Arrays.Vertices[at.Vertex];
        static Basis Frame(Vector3 x, Vector3 side)
        {
            x = x.Normalized();
            Vector3 z = x.Cross(side).Normalized();
            return new Basis(x, z.Cross(x), z);
        }

        // In doubles: the sum of thousands of points a kilometre away loses millimetres in floats.
        static Vector3 Middle(IReadOnlyList<TownFiles.Surface> surfaces)
        {
            double x = 0, y = 0, z = 0;
            int count = 0;
            foreach (TownFiles.Surface surface in surfaces)
                foreach (Vector3 point in surface.Arrays.Vertices)
                {
                    (x, y, z) = (x + point.X, y + point.Y, z + point.Z);
                    count++;
                }
            return count == 0 ? Vector3.Zero : new Vector3((float)(x / count), (float)(y / count), (float)(z / count));
        }
    }
}
