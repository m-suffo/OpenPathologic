using System.Collections.ObjectModel;
using System.Numerics;

namespace OpenPathologic.Formats.Heads;

/// <summary>What a node of a face library moves.</summary>
public enum FaceUnitKind
{
    /// <summary>Other units.</summary>
    Group,
    /// <summary>A muscle of the head, by control name.</summary>
    Muscle,
    /// <summary>A joint of the head, by rotation name, about <see cref="FaceUnit.Axis"/>.</summary>
    Joint
}

/// <summary>The axis of a joint value, in file order.</summary>
public enum FaceAxis
{
    /// <summary>Not a joint.</summary>
    None,
    /// <summary>Left and right.</summary>
    Yaw,
    /// <summary>Up and down.</summary>
    Pitch,
    /// <summary>Toward a shoulder.</summary>
    Roll
}

/// <summary>A named movement. Its children receive its value through their own curves.</summary>
public sealed record FaceUnit(string Name, FaceUnitKind Kind, FaceAxis Axis, IReadOnlyList<FaceEdge> Children);

/// <summary>How a unit drives one child: (parent value, child value) keys, then a clamp. Joints take radians.</summary>
public sealed record FaceEdge(FaceUnit Child, IReadOnlyList<Vector2> Curve, float Minimum, float Maximum);

/// <summary>The named movements of an .mma file. Keys compare without case.</summary>
public sealed record FaceLibrary(ReadOnlyDictionary<string, FaceUnit> Units);
