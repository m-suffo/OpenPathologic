using System.Numerics;

namespace OpenPathologic.Formats.Heads;

/// <summary>What moves a head part. All lists are empty for the hair part.</summary>
public sealed record HeadRig(IReadOnlyList<HeadControl> Controls, IReadOnlyList<HeadLink> Links,
    IReadOnlyList<HeadRotation> Rotations, IReadOnlyList<HeadVertexSet> Sets);

/// <summary>One facial muscle: a segment from its fixed end to its moving end. Falloff holds (distance from the segment's
/// line, share) keys in ascending distance.</summary>
public sealed record HeadControl(string Name, Vector3 FixedEnd, Vector3 MovingEnd, IReadOnlyList<Vector2> Falloff);

/// <summary>A vertex moved by a control. Along is the vertex's place on the control's segment: 0 at the fixed end, 1 at the
/// moving end, and beyond that range outside it.</summary>
public readonly record struct HeadLink(int Vertex, int Control, float Along);

/// <summary>A joint: its center, the parent joint or -1, and the controls that turn with it.</summary>
public sealed record HeadRotation(string Name, int Parent, Vector3 Center, IReadOnlyList<int> Controls);

/// <summary>Named vertices in ascending or file order.</summary>
public sealed record HeadVertexSet(string Name, IReadOnlyList<int> Vertices);
