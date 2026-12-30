using Godot;

namespace OpenPathologic.Godot;

/// <summary>Turns a character's neck and head toward a world point on top of the playing animation (the host side of the
/// scripts' LookAsync "head" / UnlookAsync "head", ENG-41s). The figure's forward is -Z in skeleton space. The look limits,
/// the neck's share and the blend speeds are hypotheses to tune against Classic HD, not read from the original.</summary>
internal sealed partial class HeadLook : SkeletonModifier3D
{
    internal const string NodeName = "HeadLook";

    /// <summary>The one of the indoor character <paramref name="name"/> somewhere under <paramref name="place"/>, if it is drawn.</summary>
    internal static HeadLook? Of(Node place, string name) => place.FindChildren(NodeName, owned: false).OfType<HeadLook>().FirstOrDefault(each =>
        each.GetSkeleton()?.GetParent() is Node3D figure && figure.IsVisibleInTree() && figure.HasMeta(RoomBuilder.ActorMeta) &&
        figure.GetMeta(RoomBuilder.ActorMeta).AsString().Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Largest turn of the head from the body's forward, to either side, in degrees (hypothesis).</summary>
    internal const float MaxYawDegrees = 70;

    /// <summary>Largest nod up or down, in degrees (hypothesis).</summary>
    internal const float MaxPitchDegrees = 35;

    /// <summary>Share of the turn the neck bone takes when it has the head as its only child (hypothesis).</summary>
    private const float NeckShare = 0.4f;

    // Seconds to blend in and out, and the rate at which the aim follows a moving target (hypotheses).
    private const float BlendSeconds = 0.4f;
    private const float FollowRate = 8;

    private float _weight;
    private float _yaw;
    private float _pitch;
    private Vector3? _restForward;

    /// <summary>The bone that gets the whole remaining turn.</summary>
    internal int Head { get; set; } = -1;

    /// <summary>The bone above the head that takes <see cref="NeckShare"/> of the turn, or -1.</summary>
    internal int Neck { get; set; } = -1;

    /// <summary>Height of the eyes over the bone at rest, in meters. A figure without a head file keeps this guess.</summary>
    internal float EyesOverBone { get; set; } = 0.1f;

    /// <summary>World point to look at, or null to release the look. The blend then fades out.</summary>
    internal Vector3? Target { get; set; }

    /// <summary>Blend weight now: 0 not applied, 1 fully turned.</summary>
    internal float Weight => _weight;

    /// <summary>Angle in degrees between the head's forward after the last update and the direction to the target; NaN when no
    /// update ran with a target. A target beyond the limits keeps an error of the excess.</summary>
    internal float AimErrorDegrees { get; private set; } = float.NaN;

    /// <summary>Turn of the head from the body's forward in the last update, in degrees (yaw positive to the left, pitch up).</summary>
    internal (float Yaw, float Pitch) Turn => (Mathf.RadToDeg(_yaw), Mathf.RadToDeg(_pitch));

    public override void _ProcessModificationWithDelta(double delta)
    {
        Skeleton3D? skeleton = GetSkeleton();
        if (skeleton == null || Head < 0 || Head >= skeleton.GetBoneCount()) return;
        float seconds = (float)delta;
        _weight = Mathf.MoveToward(_weight, Target.HasValue ? 1 : 0, seconds / BlendSeconds);
        if (_weight <= 0.0001f && Target == null)
        {
            _weight = 0;
            AimErrorDegrees = float.NaN;
            return;
        }
        _restForward ??= skeleton.GetBoneGlobalRest(Head).Basis.Inverse() * Vector3.Forward;
        Transform3D head = skeleton.GetBoneGlobalPose(Head);
        if (Target is { } world)
        {
            Vector3 toward = skeleton.GlobalTransform.AffineInverse() * world - head.Origin - Vector3.Up * EyesOverBone;
            float flat = new Vector2(toward.X, toward.Z).Length();
            float yaw = Mathf.Clamp(Mathf.Atan2(-toward.X, -toward.Z), -Mathf.DegToRad(MaxYawDegrees), Mathf.DegToRad(MaxYawDegrees));
            float pitch = Mathf.Clamp(Mathf.Atan2(toward.Y, flat), -Mathf.DegToRad(MaxPitchDegrees), Mathf.DegToRad(MaxPitchDegrees));
            float follow = 1 - Mathf.Exp(-FollowRate * seconds);
            // Start from the body's forward, so a fresh look does not sweep from a stale aim.
            if (_weight <= 0.0001f) (_yaw, _pitch) = (0, 0);
            _yaw = Mathf.Lerp(_yaw, yaw, follow);
            _pitch = Mathf.Lerp(_pitch, pitch, follow);
        }
        Vector3 aim = new Basis(Vector3.Up, _yaw) * new Basis(Vector3.Right, _pitch) * Vector3.Forward;
        if (Neck >= 0)
            Rotate(skeleton, Neck, Head, aim, NeckShare * _weight);
        Rotate(skeleton, Head, Head, aim, _weight);
        if (Target is { } point)
        {
            Transform3D done = skeleton.GetBoneGlobalPose(Head);
            Vector3 forward = (done.Basis * _restForward.Value).Normalized();
            Vector3 wanted = (skeleton.GlobalTransform.AffineInverse() * point - done.Origin - Vector3.Up * EyesOverBone).Normalized();
            AimErrorDegrees = Mathf.RadToDeg(forward.AngleTo(wanted));
        }
        else AimErrorDegrees = float.NaN;
    }

    // Turns the bone about its own origin by the given share of the shortest arc that takes the head's forward to the aim.
    private void Rotate(Skeleton3D skeleton, int bone, int head, Vector3 aim, float share)
    {
        Vector3 forward = (skeleton.GetBoneGlobalPose(head).Basis * _restForward!.Value).Normalized();
        if (forward.DistanceSquaredTo(aim) < 1e-8f || share <= 0) return;
        var arc = new Quaternion(forward, aim);
        Quaternion part = Quaternion.Identity.Slerp(arc, Mathf.Clamp(share, 0, 1));
        Transform3D pose = skeleton.GetBoneGlobalPose(bone);
        skeleton.SetBoneGlobalPose(bone, new Transform3D(new Basis(part) * pose.Basis, pose.Origin));
    }
}
