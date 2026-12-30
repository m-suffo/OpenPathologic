using System.Numerics;

namespace OpenPathologic.Runtime;

/// <summary>A current script mark, its outdoor position in original scene units and its message, when known.</summary>
public sealed record MapMarkLocation(MapMark Mark, Vector3? Position, string? Text);

/// <summary>Where the map looks (<c>SetMapParams</c>): original scene X and Z in the middle, and screen units per pixel of the map.</summary>
public readonly record struct MapFocus(float X, float Z, float Scale);
