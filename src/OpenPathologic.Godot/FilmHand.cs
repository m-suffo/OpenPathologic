using Godot;

namespace OpenPathologic.Godot;

/// <summary>How the fingers of a <see cref="FilmHand"/> bend, in degrees from the resting hand: at the knuckle, in the middle and at the
/// tip, and to the side of the little finger. For the thumb: across the palm at its base and at its two joints, and away from the palm.</summary>
internal sealed record Grip(Vector4 Index, Vector4 Middle, Vector4 Ring, Vector4 Little, Vector4 Thumb)
{
    internal Vector4 this[int finger] => finger switch { 0 => Index, 1 => Middle, 2 => Ring, 3 => Little, _ => Thumb };
}

/// <summary>A hand for the films, made at run time from the player's own mesh. In the game two chains of bones move four fingers, each
/// point hangs rigidly from a bone or two, and a closed hand opens gaps and pinches its joints. This one rounds the mesh, moves every
/// finger on its own, and spreads each bend along the finger, which keeps its thickness. It replaces the hand in the mesh of the body.</summary>
internal sealed class FilmHand
{
    /// <summary>The bones of a hand: the forearm, the hand, and its knuckles toward the thumb and toward the little finger.</summary>
    internal sealed record Side(int Forearm, int Hand, int First, int Last, bool IsLeft);

    // How much of a point goes with a finger, and how far along each of its three bends the point is.
    private readonly record struct Pull(int Finger, float Weight, Vector3 Bends);

    // Each round cuts every triangle in four.
    private const int Rounds = 2;

    // Measured on the hands of the figures, all of one shape. In meters from the wrist: toward the knuckles, toward the little finger and
    // out of the palm. The knuckle, the two joints and the tip of each finger.
    private static readonly Vector3[][] Fingers =
    [
        [new(0.086f, -0.0205f, 0.001f), new(0.121f, -0.0175f, 0.02f), new(0.1385f, -0.014f, 0.0385f), new(0.153f, -0.012f, 0.053f)],
        [new(0.089f, 0.0035f, 0), new(0.1285f, 0.0055f, 0.0285f), new(0.147f, 0.007f, 0.0465f), new(0.165f, 0.0075f, 0.066f)],
        [new(0.086f, 0.0255f, 0.002f), new(0.1235f, 0.0275f, 0.027f), new(0.139f, 0.029f, 0.047f), new(0.152f, 0.03f, 0.062f)],
        [new(0.079f, 0.043f, 0.002f), new(0.11f, 0.047f, 0.0165f), new(0.1205f, 0.047f, 0.0335f), new(0.132f, 0.047f, 0.046f)]
    ];
    private static readonly Vector3[] RightThumb = [new(0.024f, -0.026f, 0.004f), new(0.045f, -0.041f, 0.0175f), new(0.071f, -0.0445f, 0.028f), new(0.097f, -0.0545f, 0.041f)],
        LeftThumb = [new(0.024f, -0.026f, 0.004f), new(0.05f, -0.041f, 0.008f), new(0.076f, -0.0425f, 0.017f), new(0.108f, -0.04f, 0.026f)];

    // Half of the length over which each joint bends.
    private static readonly Vector3 FingerBends = new(0.011f, 0.0065f, 0.005f), ThumbBends = new(0.014f, 0.009f, 0.007f);

    // Ours: the wrist stands this far out of the sleeve, in meters, so that a bent hand clears the cuff.
    private const float Reach = 0.03f;

    private readonly Skeleton3D _rig;
    private readonly Side _side;
    private readonly Transform3D _frame, _unrestHand, _unrestForearm;
    private readonly Vector3 _outward;
    private readonly Vector3[][] _joints;
    private readonly (Vector3 Bend, Vector3 Aside)[] _axes;
    private readonly Vector3[] _points;
    private readonly Pull[][] _pulls;
    private readonly float[] _wrist;
    private readonly int[] _corners, _places, _indices;
    private readonly Vector2[] _uvs;
    private readonly ArrayMesh _mesh;
    private readonly MeshInstance3D _body;

    /// <param name="body">The skinned body of one surface, with its skeleton at its origin. Its hand is taken out of the mesh.</param>
    internal FilmHand(MeshInstance3D body, Skeleton3D rig, Side side)
    {
        (_body, _rig, _side) = (body, rig, side);
        _unrestHand = rig.GetBoneGlobalRest(side.Hand).AffineInverse();
        _unrestForearm = rig.GetBoneGlobalRest(side.Forearm).AffineInverse();
        Vector3 wrist = rig.GetBoneGlobalRest(side.Hand).Origin, first = rig.GetBoneGlobalRest(side.First).Origin, last = rig.GetBoneGlobalRest(side.Last).Origin;
        Vector3 along = ((first + last) / 2 - wrist).Normalized(), across = (last - first - (last - first).Project(along)).Normalized();
        _frame = new Transform3D(new Basis(along, across, along.Cross(across)), wrist);
        _outward = _frame.Basis.Inverse() * (wrist - rig.GetBoneGlobalRest(side.Forearm).Origin).Normalized() * Reach;
        Vector3 mirror = side.IsLeft ? new(1, 1, -1) : Vector3.One;
        _joints = [.. Fingers.Append(side.IsLeft ? LeftThumb : RightThumb).Select(finger => finger.Select(joint => joint * mirror).ToArray())];
        _axes = [.. _joints.Select((finger, i) =>
        {
            Vector3 line = (finger[3] - finger[0]).Normalized(), palm = Vector3.Back * mirror;
            // A thumb bends across the palm, and a finger into it.
            return i == 4 ? (line.Cross(Vector3.Up).Normalized(), palm.Cross(line).Normalized()) : (Vector3.Right.Cross(palm), Vector3.Right.Cross(Vector3.Up));
        })];

        (Vector3[] points, int[] corners, int[] seams, Vector2[] uvs) = TakeOut(body);
        // Rounding shrinks the thin fingers. Push the first points out by as much as they would move in.
        Vector3[] shrunk = points;
        (Vector3[] round, int[] at, int[] uvAt, Vector2[] map) = (points, corners, seams, uvs);
        for (int i = 0; i < Rounds; i++) (round, at, uvAt, map) = FilmMesh.Round(round, at, uvAt, map);
        for (int i = 0; i < points.Length; i++) shrunk[i] += (points[i] - round[i]) * 0.9f;
        (round, at, uvAt, map) = (shrunk, corners, seams, uvs);
        for (int i = 0; i < Rounds; i++) (round, at, uvAt, map) = FilmMesh.Round(round, at, uvAt, map);

        (_points, _corners) = (round, at);
        var copies = new Dictionary<(int, int), int>();
        _indices = new int[at.Length];
        for (int i = 0; i < at.Length; i++)
        {
            if (!copies.TryGetValue((at[i], uvAt[i]), out int copy)) copies.Add((at[i], uvAt[i]), copy = copies.Count);
            _indices[i] = copy;
        }
        _places = [.. copies.Keys.Select(key => key.Item1)];
        _uvs = [.. copies.Keys.Select(key => map[key.Item2])];
        _pulls = [.. _points.Select(PullsOn)];
        // The hand turns from the forearm little by little, inside the cuff.
        _wrist = [.. _points.Select(point => Mathf.SmoothStep(-0.02f, 0.02f, point.X))];
        var shown = new MeshInstance3D { Mesh = new ArrayMesh(), Layers = body.Layers };
        _mesh = (ArrayMesh)shown.Mesh;
        body.AddChild(shown);
    }

    // The triangles of the hand, in its own space: the points, and the point and the place in the texture of every corner.
    private (Vector3[] Points, int[] Corners, int[] Seams, Vector2[] Uvs) TakeOut(MeshInstance3D body)
    {
        var whole = (ArrayMesh)body.Mesh;
        using global::Godot.Collections.Array surface = whole.SurfaceGetArrays(0);
        Vector3[] vertices = surface[(int)Mesh.ArrayType.Vertex].AsVector3Array();
        Vector2[] uvs = surface[(int)Mesh.ArrayType.TexUV].AsVector2Array();
        int[] bones = surface[(int)Mesh.ArrayType.Bones].AsInt32Array(), indices = surface[(int)Mesh.ArrayType.Index].AsInt32Array();
        float[] weights = surface[(int)Mesh.ArrayType.Weights].AsFloat32Array();
        int each = bones.Length / vertices.Length;
        bool[] isHand = [.. Enumerable.Range(0, _rig.GetBoneCount()).Select(IsHand)];
        bool[] isTaken = [.. vertices.Select((_, i) => isHand[bones[Enumerable.Range(i * each, each).MaxBy(j => weights[j])]])];

        Transform3D inside = _frame.AffineInverse();
        var points = new List<Vector3>();
        var known = new Dictionary<Vector3I, int>();
        var known2 = new Dictionary<Vector2I, int>();
        var map = new List<Vector2>();
        List<int> corners = [], seams = [], rest = [];
        for (int i = 0; i < indices.Length; i += 3)
        {
            int[] triangle = indices[i..(i + 3)];
            if (!triangle.Any(corner => isTaken[corner]))
            {
                rest.AddRange(triangle);
                continue;
            }
            foreach (int corner in triangle)
            {
                var key = (Vector3I)(vertices[corner] * 20000).Round();
                if (!known.TryGetValue(key, out int point))
                {
                    known.Add(key, point = points.Count);
                    points.Add(inside * vertices[corner]);
                }
                var place = (Vector2I)(uvs[corner] * 8192).Round();
                if (!known2.TryGetValue(place, out int seam))
                {
                    known2.Add(place, seam = map.Count);
                    map.Add(uvs[corner]);
                }
                corners.Add(point);
                seams.Add(seam);
            }
        }
        surface[(int)Mesh.ArrayType.Index] = rest.ToArray();
        var left = new ArrayMesh();
        RoomGeometry.AddTriangles(left, surface);
        left.SurfaceSetMaterial(0, whole.SurfaceGetMaterial(0));
        body.Mesh = left;
        return ([.. points], [.. corners], [.. seams], [.. map]);

        bool IsHand(int bone)
        {
            while (bone >= 0 && bone != _side.Hand) bone = _rig.GetBoneParent(bone);
            return bone >= 0;
        }
    }

    // A point of the palm goes with the fingers near it, and past the web with one alone.
    private Pull[] PullsOn(Vector3 point)
    {
        float[] far = [.. _joints.Select(finger => Distance(point, [Vector3.Zero, .. finger]))];
        int own = Array.IndexOf(far, far.Min());
        Vector3[] near = _joints[own];
        float past = (point - near[0]).Dot((near[1] - near[0]).Normalized());
        float soft = Mathf.Lerp(0.006f, 0.0006f, Mathf.SmoothStep(0.006f, 0.017f, past));
        var pulls = new List<Pull>();
        float sum = 0;
        for (int i = 0; i < far.Length; i++)
        {
            float ratio = (far[i] - far[own]) / soft, weight = MathF.Exp(-ratio * ratio);
            if (weight < 0.01f) continue;
            sum += weight;
            pulls.Add(new Pull(i, weight, new Vector3(Bent(i, 0), Bent(i, 1), Bent(i, 2))));
        }
        return [.. pulls.Select(pull => pull with { Weight = pull.Weight / sum })];

        float Bent(int finger, int joint)
        {
            Vector3[] line = _joints[finger];
            Vector3 before = joint == 0 ? (finger == 4 ? line[1] - line[0] : Vector3.Right) : line[joint] - line[joint - 1], after = line[joint + 1] - line[joint];
            float half = (finger == 4 ? ThumbBends : FingerBends)[joint];
            return Mathf.SmoothStep(-half, half, (point - line[joint]).Dot((before.Normalized() + after.Normalized()).Normalized()));
        }
    }

    private static float Distance(Vector3 point, Vector3[] line) =>
        Enumerable.Range(1, line.Length - 1).Min(i => Geometry3D.GetClosestPointToSegment(point, line[i - 1], line[i]).DistanceTo(point));

    /// <summary>Follows the pose of the skeleton, with the fingers on the way from one grip to another.</summary>
    internal void Show(Grip from, Grip to, float part)
    {
        // The hand is in the space of its own rest: the forearm says where it goes, and its own bone how it turns.
        Transform3D hand = FilmStage.Pose(_rig, _side.Hand) * _unrestHand * _frame, forearm = FilmStage.Pose(_rig, _side.Forearm) * _unrestForearm * _frame;
        hand.Origin += forearm.Basis * _outward;
        var turns = new (Vector3 At, Vector3 Axis, float Angle)[5][];
        for (int i = 0; i < 5; i++)
        {
            Vector4 bend = from[i].Lerp(to[i], part) * (Mathf.Pi / 180);
            (Vector3 axis, Vector3 aside) = _axes[i];
            turns[i] = [(_joints[i][2], axis, bend.Z), (_joints[i][1], axis, bend.Y), (_joints[i][0], axis, bend.X), (_joints[i][0], aside, bend.W)];
        }
        var points = new Vector3[_points.Length];
        for (int i = 0; i < points.Length; i++)
        {
            Vector3 sum = Vector3.Zero;
            foreach (Pull pull in _pulls[i])
            {
                Vector3 point = _points[i];
                for (int joint = 0; joint < 4; joint++)
                {
                    (Vector3 at, Vector3 axis, float angle) = turns[pull.Finger][joint];
                    float bent = angle * pull.Bends[Math.Max(2 - joint, 0)];
                    if (bent != 0) point = at + (point - at).Rotated(axis, bent);
                }
                sum += point * pull.Weight;
            }
            points[i] = (forearm * sum).Lerp(hand * sum, _wrist[i]);
        }
        var normals = new Vector3[points.Length];
        for (int i = 0; i < _corners.Length; i += 3)
        {
            (int a, int b, int c) = (_corners[i], _corners[i + 1], _corners[i + 2]);
            Vector3 normal = (points[c] - points[a]).Cross(points[b] - points[a]);
            normals[a] += normal;
            normals[b] += normal;
            normals[c] += normal;
        }
        using var surface = new global::Godot.Collections.Array();
        surface.Resize((int)Mesh.ArrayType.Max);
        surface[(int)Mesh.ArrayType.Vertex] = _places.Select(place => points[place]).ToArray();
        surface[(int)Mesh.ArrayType.Normal] = _places.Select(place => normals[place].Normalized()).ToArray();
        surface[(int)Mesh.ArrayType.TexUV] = _uvs;
        surface[(int)Mesh.ArrayType.Index] = _indices;
        _mesh.ClearSurfaces();
        RoomGeometry.AddTriangles(_mesh, surface);
        _mesh.SurfaceSetMaterial(0, _body.Mesh.SurfaceGetMaterial(0));
    }
}

/// <summary>Rounds a mesh of triangles by Loop's scheme: every triangle becomes four, and the points settle between their neighbors.</summary>
internal static class FilmMesh
{
    /// <param name="points">The points, without copies at the seams of the texture. They stay first in the result, moved.</param>
    /// <param name="corners">The point of each corner, three to a triangle.</param>
    /// <param name="seams">The place in the texture of each corner, in <paramref name="uvs"/>.</param>
    /// <param name="uvs">The places in the texture.</param>
    internal static (Vector3[] Points, int[] Corners, int[] Seams, Vector2[] Uvs) Round(Vector3[] points, int[] corners, int[] seams, Vector2[] uvs)
    {
        // The two points across each edge. An edge of one triangle is the border.
        var edges = new Dictionary<(int, int), (int Middle, Vector3 Across, int Sides)>();
        for (int i = 0; i < corners.Length; i++)
        {
            (int, int) edge = Edge(corners[i], corners[Next(i)]);
            edges.TryGetValue(edge, out (int Middle, Vector3 Across, int Sides) known);
            edges[edge] = (known.Sides == 0 ? points.Length + edges.Count : known.Middle, known.Across + points[corners[Next(Next(i))]], known.Sides + 1);
        }
        var round = new Vector3[points.Length + edges.Count];
        var around = new (Vector3 Sum, int Count, Vector3 Border, int Borders)[points.Length];
        foreach (((int a, int b), (int middle, Vector3 across, int sides)) in edges)
        {
            bool isBorder = sides != 2;
            round[middle] = isBorder ? (points[a] + points[b]) / 2 : (points[a] + points[b]) * 0.375f + across * 0.125f;
            foreach ((int one, int other) in new[] { (a, b), (b, a) })
            {
                (Vector3 sum, int count, Vector3 border, int borders) = around[one];
                around[one] = (sum + points[other], count + 1, isBorder ? border + points[other] : border, isBorder ? borders + 1 : borders);
            }
        }
        for (int i = 0; i < points.Length; i++)
        {
            (Vector3 sum, int count, Vector3 border, int borders) = around[i];
            float each = count == 3 ? 0.1875f : 0.375f / count;
            round[i] = borders == 0 ? points[i] * (1 - each * count) + sum * each : borders == 2 ? points[i] * 0.75f + border * 0.125f : points[i];
        }

        var middles = new Dictionary<(int, int), int>();
        var map = new List<Vector2>(uvs);
        List<int> cut = new(corners.Length * 4), cutSeams = new(corners.Length * 4);
        for (int i = 0; i < corners.Length; i += 3)
        {
            int[] at = [corners[i], corners[i + 1], corners[i + 2], Middle(i), Middle(i + 1), Middle(i + 2)];
            int[] on = [seams[i], seams[i + 1], seams[i + 2], Seam(i), Seam(i + 1), Seam(i + 2)];
            foreach (int corner in new[] { 0, 3, 5, 3, 1, 4, 5, 4, 2, 3, 4, 5 })
            {
                cut.Add(at[corner]);
                cutSeams.Add(on[corner]);
            }
        }
        return (round, [.. cut], [.. cutSeams], [.. map]);

        static int Next(int corner) => corner % 3 == 2 ? corner - 2 : corner + 1;

        static (int, int) Edge(int a, int b) => (Math.Min(a, b), Math.Max(a, b));

        int Middle(int corner) => edges[Edge(corners[corner], corners[Next(corner)])].Middle;

        int Seam(int corner)
        {
            (int, int) edge = Edge(seams[corner], seams[Next(corner)]);
            if (middles.TryGetValue(edge, out int middle)) return middle;
            map.Add((uvs[edge.Item1] + uvs[edge.Item2]) / 2);
            return middles[edge] = map.Count - 1;
        }
    }
}
