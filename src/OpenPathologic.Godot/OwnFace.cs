using Godot;
using OpenPathologic.Formats.Heads;

namespace OpenPathologic.Godot;

/// <summary>Moves a head of our own (<see cref="OwnModel"/>) with the expressions and the lines of the original face (ENG-119). Its file has one
/// shape for each muscle, named like the original's, and shapes for the lids and the eyes. The head turns on its bone, after the look.
/// Main thread only.</summary>
internal sealed partial class OwnFace : SkeletonModifier3D
{
    private const string NodeName = "OwnFace", HeadJoint = "a_Head_ROT", JawJoint = "a_Jaw_ROT", LidJoint = "a_EyelidUPP_Open", EyeJoint = "a_Eye_ROT";
    // In radians: how far the shape of the jaw opens it, the shapes of the eyes turn them, and the library's blink turns the lids.
    private const float JawTurn = 0.2f, EyeTurn = Mathf.Pi / 8, ShutTurn = 0.73f;
    // Weaker shapes are not worth their cost on the graphics card.
    private const float LeastStrength = 0.004f;

    private readonly List<(MeshInstance3D Part, int Shape, Func<FacePose, float> Strength)> _shapes = [];
    private readonly int _head;
    private Quaternion _turn = Quaternion.Identity;

    private OwnFace(int head) => (Name, _head) = (NodeName, head);

    /// <summary>Hangs it from the skeleton of a dressed figure, after what turns the head. Null if the head has no such shapes.</summary>
    internal static OwnFace? Attach(Skeleton3D rig, Node3D own)
    {
        var face = new OwnFace(rig.GetNodeOrNull<HeadLook>(HeadLook.NodeName)?.Head ?? -1);
        foreach (MeshInstance3D part in OwnModel.Parts(own))
        {
            for (int i = 0; i < part.GetBlendShapeCount(); i++)
                if (StrengthOf(((ArrayMesh)part.Mesh).GetBlendShapeName(i)) is { } strength) face._shapes.Add((part, i, strength));
        }
        if (!face._shapes.Any(each => ((ArrayMesh)each.Part.Mesh).GetBlendShapeName(each.Shape) == JawJoint))
        {
            face.Free();
            return null;
        }
        rig.AddChild(face);
        return face;
    }

    private static Func<FacePose, float>? StrengthOf(string shape) => shape switch
    {
        "Blink" => pose => Mathf.Clamp((pose[LidJoint + "_L", FaceAxis.Pitch] + pose[LidJoint + "_R", FaceAxis.Pitch]) / 2 / ShutTurn, 0, 1),
        "LookLeft" => pose => Mathf.Clamp(pose[EyeJoint + "_L", FaceAxis.Yaw] / EyeTurn, 0, 1),
        "LookRight" => pose => Mathf.Clamp(-pose[EyeJoint + "_L", FaceAxis.Yaw] / EyeTurn, 0, 1),
        "LookUp" => pose => Mathf.Clamp(-pose[EyeJoint + "_L", FaceAxis.Pitch] / EyeTurn, 0, 1),
        "LookDown" => pose => Mathf.Clamp(pose[EyeJoint + "_L", FaceAxis.Pitch] / EyeTurn, 0, 1),
        JawJoint => pose => pose[JawJoint, FaceAxis.Pitch] / JawTurn,
        _ when shape.StartsWith("a_", StringComparison.Ordinal) => pose => Mathf.Clamp(pose[shape], -1, 1),
        _ => null
    };

    /// <summary>Moves the head to a pose. The next one replaces it.</summary>
    internal void Show(FacePose pose)
    {
        foreach ((MeshInstance3D part, int shape, Func<FacePose, float> strength) in _shapes)
        {
            float value = strength(pose);
            part.SetBlendShapeValue(shape, Mathf.Abs(value) < LeastStrength ? 0 : value);
        }
        // Forward is -Z here, and positive pitch lowers it. The order is that of FaceDeformer.
        _turn = new Quaternion(Vector3.Up, pose[HeadJoint, FaceAxis.Yaw]) * new Quaternion(Vector3.Right, -pose[HeadJoint, FaceAxis.Pitch]) *
            new Quaternion(Vector3.Forward, pose[HeadJoint, FaceAxis.Roll]);
    }

    public override void _ProcessModificationWithDelta(double delta)
    {
        if (_head < 0 || _turn.IsEqualApprox(Quaternion.Identity) || GetSkeleton() is not { } rig) return;
        Transform3D pose = rig.GetBoneGlobalPose(_head);
        Basis stands = rig.GetBoneGlobalRest(_head).Basis;
        rig.SetBoneGlobalPose(_head, new Transform3D(pose.Basis * stands.Inverse() * new Basis(_turn) * stands, pose.Origin));
    }
}
