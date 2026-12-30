using System.Numerics;

namespace OpenPathologic.Formats.Heads;

/// <summary>Moves the vertices of one head part into a pose. The rules are hypotheses checked on rendered heads:
/// a muscle pulls its vertices toward its fixed end, a joint turns them about its center.</summary>
public sealed class FaceDeformer
{
    private const string Head = "a_Head_ROT", Neck = "a_Neck_ROT", Eye = "a_Eye_ROT", Lid = "a_EyelidUPP_Open", LowerLid = "a_EyelidLOW", Lips = "a_Lip";
    // The angle that the library's blink gives every upper lid.
    private const float Blink = 0.732f;
    private readonly HeadPart _part;
    private readonly (int Vertex, string Muscle, Vector3 Pull)[] _pulls;
    // From the tongue to the jaw: a joint's parent turns its vertices after it.
    private readonly (HeadRotation Joint, float Reach, (int Vertex, float Share)[] Turned)[] _joints;
    private readonly HeadRotation? _head, _neck;
    private readonly float[] _headShare;

    /// <summary>Prepares one part. The other parts of a head follow only the head and neck joints, given by <paramref name="face"/>.</summary>
    public FaceDeformer(HeadPart part, HeadPart face)
    {
        ArgumentNullException.ThrowIfNull(part);
        ArgumentNullException.ThrowIfNull(face);
        _part = part;
        HeadRig rig = part.Rig;
        var joints = rig.Rotations.SelectMany(rotation => rotation.Controls).ToHashSet();
        float Share(HeadLink link)
        {
            HeadControl control = rig.Controls[link.Control];
            Vector3 segment = control.MovingEnd - control.FixedEnd;
            float distance = (part.Positions[link.Vertex] - control.FixedEnd - segment * link.Along).Length();
            return FacePose.Sample(control.Falloff, distance);
        }
        bool IsMuscle(int control) => rig.Controls[control].Name.StartsWith("a_", StringComparison.Ordinal);
        _pulls = [.. rig.Links.Where(link => IsMuscle(link.Control)).Select(link =>
        {
            HeadControl control = rig.Controls[link.Control];
            // A vertex past the moving end, up to 2.5 times as far, goes with that end, or the cheeks swell by centimeters. The brows and lower
            // lids match the original with the plain position. Ours: the lips squared, or those of seven heads out of seven stay open in M, B and P.
            float along = Math.Clamp(link.Along, -1, 1);
            if (control.Name.StartsWith(Lips, StringComparison.Ordinal)) along *= MathF.Abs(along);
            return (link.Vertex, control.Name, (control.FixedEnd - control.MovingEnd) * (along * Share(link)));
        })];

        var turned = new List<(HeadRotation, float, (int, float)[])>();
        var shares = new Dictionary<int, float>[rig.Rotations.Count];
        for (int i = rig.Rotations.Count - 1; i >= 0; i--)
        {
            HeadRotation joint = rig.Rotations[i];
            shares[i] ??= [];
            if (joint.Name is Head or Neck) continue;
            // A joint has its own control, but the tongue, whose muscles say which vertices are its own.
            bool hasControl = joint.Controls.Any(control => !IsMuscle(control));
            foreach (HeadLink link in rig.Links)
            {
                if (!joint.Controls.Contains(link.Control) || hasControl == IsMuscle(link.Control)) continue;
                // Eyes and upper lids turn whole. By their distance, the middle of a lid passes the eye before the corners shut.
                float share = hasControl && !IsWhole(joint) ? Share(link) : 1;
                shares[i][link.Vertex] = Math.Max(shares[i].GetValueOrDefault(link.Vertex), share);
            }
            if (joint.Parent >= 0 && joint.Parent < i)
            {
                shares[joint.Parent] ??= [];
                foreach (int vertex in shares[i].Keys) shares[joint.Parent][vertex] = 1;
            }
            turned.Add((joint, joint.Name.StartsWith(Lid, StringComparison.Ordinal) ? ShutAngle(part, joint, shares[i].Keys) / Blink : 1,
                [.. shares[i].Select(pair => (pair.Key, pair.Value))]));
        }
        _joints = [.. turned];

        _head = face.Rig.Rotations.FirstOrDefault(rotation => rotation.Name == Head);
        _neck = face.Rig.Rotations.FirstOrDefault(rotation => rotation.Name == Neck);
        _headShare = HeadShare(part);
    }

    /// <summary>Writes the posed positions, in the part's vertex order and axes.</summary>
    public void Deform(FacePose pose, Span<Vector3> positions)
    {
        ArgumentNullException.ThrowIfNull(pose);
        ArgumentOutOfRangeException.ThrowIfNotEqual(positions.Length, _part.Positions.Count);
        for (int i = 0; i < positions.Length; i++) positions[i] = _part.Positions[i];
        foreach ((int vertex, string muscle, Vector3 pull) in _pulls)
            positions[vertex] += pull * Math.Clamp(pose[muscle], -1, 1);
        foreach ((HeadRotation joint, float reach, (int Vertex, float Share)[] turned) in _joints)
        {
            Vector3 angles = Angles(pose, joint);
            angles.Y *= reach;
            if (angles == Vector3.Zero) continue;
            foreach ((int vertex, float share) in turned) positions[vertex] = Turn(positions[vertex], joint.Center, angles * share);
        }
        foreach (HeadRotation? joint in new[] { _head, _neck })
        {
            if (joint == null || Angles(pose, joint) is var angles && angles == Vector3.Zero) continue;
            for (int i = 0; i < positions.Length; i++)
                if (_headShare[i] > 0) positions[i] = Turn(positions[i], joint.Center, angles * _headShare[i]);
        }
    }

    private static bool IsWhole(HeadRotation joint) =>
        joint.Name.StartsWith(Eye, StringComparison.Ordinal) || joint.Name.StartsWith(Lid, StringComparison.Ordinal);

    // The library's blink turns every upper lid by the same angle, but the lids of the 30 heads meet between 0.4 and 1. This is where the edge of
    // the upper lid meets the lower one, seen from the joint, in the middle of the eye. A half-shut lid turns in proportion, as in the original. The sizes, in file units, take the edges and leave the cheek.
    private static float ShutAngle(HeadPart part, HeadRotation joint, IReadOnlyCollection<int> lid)
    {
        const float halfWidth = 0.45f, nearest = 1.1f, farthest = 2.2f;
        float Angle(int vertex) => MathF.Atan2(joint.Center.Z - part.Positions[vertex].Z, part.Positions[vertex].X - joint.Center.X);
        bool IsEdge(int vertex)
        {
            Vector3 point = part.Positions[vertex] - joint.Center;
            return MathF.Abs(point.Y) < halfWidth && new Vector2(point.X, point.Z).Length() is > nearest and < farthest;
        }
        float[] upper = [.. lid.Where(IsEdge).Select(Angle)];
        float[] lower = [.. part.Rig.Links.Where(link => part.Rig.Controls[link.Control].Name.StartsWith(LowerLid, StringComparison.Ordinal) &&
            !lid.Contains(link.Vertex) && IsEdge(link.Vertex)).Select(link => Angle(link.Vertex)).Where(angle => angle > 0)];
        return upper.Length == 0 || lower.Length == 0 ? Blink : Math.Max(lower.Min() - upper.Max(), 0);
    }

    // Roll, pitch and yaw about X (forward), Y (left) and Z (up). Positive yaw is left. Positive pitch lowers what is in front: it opens the jaw
    // and shuts the upper lids. In 28 heads out of 29 the blinks are short peaks to -1, which the library makes a positive pitch of the lids.
    private static Vector3 Angles(FacePose pose, HeadRotation joint) =>
        new(pose[joint.Name, FaceAxis.Roll], pose[joint.Name, FaceAxis.Pitch], pose[joint.Name, FaceAxis.Yaw]);

    private static Vector3 Turn(Vector3 point, Vector3 center, Vector3 angles) => center + Vector3.Transform(point - center,
        Quaternion.CreateFromAxisAngle(Vector3.UnitZ, angles.Z) * Quaternion.CreateFromAxisAngle(Vector3.UnitY, angles.Y) *
        Quaternion.CreateFromAxisAngle(Vector3.UnitX, angles.X));

    // The base of the neck stays on the body. Each of the neck's eight sectors stretches from its lower to its upper vertex.
    private static float[] HeadShare(HeadPart part)
    {
        var shares = new float[part.Positions.Count];
        Array.Fill(shares, 1);
        foreach (HeadLink link in part.Rig.Links)
            if (part.Rig.Controls[link.Control].Name == "z_aNeck") shares[link.Vertex] = 0;
        var sets = part.Rig.Sets.ToDictionary(set => set.Name, set => set.Vertices);
        for (int i = 0; sets.TryGetValue($"Neck_Zone_{i}", out IReadOnlyList<int>? zone); i++)
        {
            if (sets.GetValueOrDefault($"Neck_Lower_{i}") is not [int lower, ..] || sets.GetValueOrDefault($"Neck_Upper_{i}") is not [int upper, ..]) continue;
            float bottom = part.Positions[lower].Z, height = part.Positions[upper].Z - bottom;
            foreach (int vertex in zone) shares[vertex] = Math.Clamp((part.Positions[vertex].Z - bottom) / height, 0, 1);
        }
        return shares;
    }
}
