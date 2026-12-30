using Godot;
using OpenPathologic.Formats.Meshes;

namespace OpenPathologic.Godot;

/// <summary>What a bullet or a blow meets: the triangles of a character as they stand now. The faces stored with 4 are the head
/// (<c>player_danko</c> triples the damage there), and so are the parts of a separate head.</summary>
internal sealed partial class BodyShape : Node
{
    internal const string NodeName = "Shape";
    private const byte HeadFace = 4;
    private readonly SkinnedMesh _body = null!;
    private readonly MeshInstance3D _figure = null!;
    private readonly Skeleton3D _rig = null!;
    private Part[]? _parts;

    private sealed record Part(Vector3[] Points, int[] Bones, float[] Weights, int[] Indices, bool IsHead);

    private BodyShape()
    {
    }

    internal BodyShape(MeshInstance3D figure, Skeleton3D rig, SkinnedMesh body)
    {
        Name = NodeName;
        (_figure, _rig, _body) = (figure, rig, body);
    }

    /// <summary>The nearest triangle a segment crosses: how far along it, from 0 to 1, and whether it is the head. Null on a miss.</summary>
    internal (float At, bool IsHead)? Hit(Vector3 from, Vector3 to)
    {
        // The arrays are read on the first shot at this body.
        _parts ??= [.. Enumerable.Range(0, _figure.Mesh.GetSurfaceCount()).Select(Read)];
        Transform3D world = _figure.GlobalTransform;
        var pose = new Transform3D[_rig.GetBoneCount()];
        for (int i = 0; i < pose.Length; i++) pose[i] = world * _rig.GetBoneGlobalPose(i) * _figure.Skin.GetBindPose(i);
        (float At, bool IsHead)? best = null;
        Vector3 way = to - from;
        for (int surface = 0; surface < _parts.Length; surface++)
        {
            Part part = _parts[surface];
            var points = new Vector3[part.Points.Length];
            for (int i = 0; i < points.Length; i++)
                for (int j = 4 * i; j < 4 * i + 4; j++)
                    if (part.Weights[j] > 0) points[i] += part.Weights[j] * (pose[part.Bones[j]] * part.Points[i]);
            for (int i = 0; i + 2 < part.Indices.Length; i += 3)
                if (Cross(from, way, points[part.Indices[i]], points[part.Indices[i + 1]], points[part.Indices[i + 2]]) is { } at && (best == null || at < best.Value.At))
                    best = (at, part.IsHead || surface == 0 && i / 3 < _body.FaceFlags.Count && _body.FaceFlags[i / 3] == HeadFace);
        }
        return best;
    }

    private Part Read(int surface)
    {
        using var arrays = _figure.Mesh.SurfaceGetArrays(surface);
        return new Part(arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array(), arrays[(int)Mesh.ArrayType.Bones].AsInt32Array(),
            arrays[(int)Mesh.ArrayType.Weights].AsFloat32Array(), arrays[(int)Mesh.ArrayType.Index].AsInt32Array(), surface > 0);
    }

    // From either side: how far along the segment, or null.
    private static float? Cross(Vector3 from, Vector3 way, Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 ab = b - a, ac = c - a, p = way.Cross(ac);
        float area = ab.Dot(p);
        if (MathF.Abs(area) < 1e-12f) return null;
        Vector3 start = from - a, q = start.Cross(ab);
        float u = start.Dot(p) / area, v = way.Dot(q) / area, at = ac.Dot(q) / area;
        return u >= 0 && v >= 0 && u + v <= 1 && at is >= 0 and <= 1 ? at : null;
    }
}
