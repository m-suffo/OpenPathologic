using System.Numerics;

namespace OpenPathologic.Formats.Heads;

/// <summary>A timeline of face movements. Times are milliseconds. SoundName is the recorded line, or null for expressions.</summary>
public sealed record FaceClip(int DurationMs, string? SoundName, IReadOnlyList<FaceClipItem> Items);

/// <summary>One library unit played on a named track from StartMs for DurationMs. Keys are (share of the duration, value from -1 to 1).</summary>
public sealed record FaceClipItem(string Unit, int StartMs, int DurationMs, IReadOnlyList<Vector2> Keys, string Track = "");
