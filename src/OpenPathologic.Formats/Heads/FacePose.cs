using System.Numerics;

namespace OpenPathologic.Formats.Heads;

/// <summary>How far every muscle and joint of a face is moved at one moment. Movements add up. Not thread-safe.</summary>
public sealed class FacePose(FaceLibrary library)
{
    private const string Energy = "Energy", Consonants = "PhnCons";
    // Tuned: how far to each side of a moment a line is averaged, in milliseconds. The file has the loudness of the voice every 6 ms and
    // vowels that jump in one frame: taken as they are, the lips tremble. A consonant is averaged less, or M, B and P would not close them.
    private const int SoftMs = 70, SoftConsonantMs = 30, SoftStepMs = 5;
    private readonly Dictionary<(string Name, FaceAxis Axis), float> _values = [];
    private readonly HashSet<(string Name, FaceAxis Axis)> _spoken = [];
    private readonly HashSet<string> _played = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string Name, FaceAxis Axis), (float Low, float High)> _reach = Reach(library);

    /// <summary>Returns to the resting face.</summary>
    public void Clear() => _values.Clear();

    /// <summary>Adds a library unit at a value from -1 to 1. Returns false when the library lacks it, as it does the
    /// "Energy" of the spoken lines.</summary>
    public bool Add(string unit, float value)
    {
        ArgumentNullException.ThrowIfNull(unit);
        if (!library.Units.TryGetValue(unit, out FaceUnit? found)) return false;
        Add(found, value);
        return true;
    }

    /// <summary>Adds everything a clip plays at a time, or a share of it while one expression fades into another.</summary>
    /// <remarks>Of two tracks with the same unit only the first in the file plays. Four heads have such pairs, a gesture over a resting pose:
    /// added up, they shut the eyes of Rubin, which stay half open in the original.</remarks>
    public void Add(FaceClip clip, double timeMs, float share = 1)
    {
        ArgumentNullException.ThrowIfNull(clip);
        _played.Clear();
        foreach (FaceClipItem item in clip.Items)
        {
            if (ValueAt(item, timeMs) is { } value && library.Units.TryGetValue(item.Unit, out FaceUnit? unit) && _played.Add(item.Unit))
                Add(unit, value, share);
        }
    }

    /// <summary>Adds a spoken line over the expression already in the pose. The line owns every muscle and joint its units can
    /// move, which leaves the brows, eyes and head to the expression. <paramref name="share"/> fades it in and out.</summary>
    /// <remarks>Hypothesis: a line writes shares as -1 to 1. All 9,143 consonants start and end at -1, and so does the energy
    /// of the voice. A consonant takes the place of the vowels, or the lips would not close in M, B and P.</remarks>
    public void Speak(FaceClip line, double timeMs, float share = 1)
    {
        ArgumentNullException.ThrowIfNull(line);
        _spoken.Clear();
        float voice = 1, consonant = 0;
        foreach (FaceClipItem item in line.Items)
        {
            if (library.Units.TryGetValue(item.Unit, out FaceUnit? unit)) Own(unit);
            float value = Soft(item, timeMs);
            if (item.Unit == Energy) voice = (value + 1) / 2;
            else if (item.Track == Consonants) consonant = Math.Max(consonant, (value + 1) / 2);
        }
        foreach (var key in _spoken)
            if (_values.TryGetValue(key, out float value)) _values[key] = value * (1 - share);
        foreach (FaceClipItem item in line.Items)
        {
            if (!library.Units.TryGetValue(item.Unit, out FaceUnit? unit)) continue;
            float value = Soft(item, timeMs), weight = item.Track == Consonants ? (value + 1) / 2 : voice * (1 - consonant);
            if (weight > 0) Add(unit, value, share * weight);
        }

        void Own(FaceUnit unit)
        {
            foreach (FaceEdge edge in unit.Children)
                if (edge.Child.Kind == FaceUnitKind.Group) Own(edge.Child);
                else _spoken.Add((edge.Child.Name, edge.Child.Axis));
        }
    }

    /// <summary>Turns a joint less: past an angle in radians, to either side, only a share of the rest is kept.</summary>
    public void Ease(string joint, FaceAxis axis, float freeRadians, float share)
    {
        ArgumentNullException.ThrowIfNull(joint);
        if (!_values.TryGetValue((joint, axis), out float angle) || MathF.Abs(angle) <= freeRadians) return;
        _values[(joint, axis)] = MathF.CopySign(freeRadians + (MathF.Abs(angle) - freeRadians) * share, angle);
    }

    // The mean of a spoken item around a time, where the nearest moments weigh the most. Outside the item there is silence, -1.
    private static float Soft(FaceClipItem item, double timeMs)
    {
        int reach = item.Track == Consonants ? SoftConsonantMs : SoftMs;
        if (timeMs + reach < item.StartMs || timeMs - reach >= item.StartMs + item.DurationMs) return -1;
        float sum = 0, weights = 0;
        for (int offset = SoftStepMs - reach; offset < reach; offset += SoftStepMs)
        {
            float weight = reach - Math.Abs(offset);
            sum += weight * (ValueAt(item, timeMs + offset) ?? -1);
            weights += weight;
        }
        return sum / weights;
    }

    private static float? ValueAt(FaceClipItem item, double timeMs)
    {
        double elapsed = timeMs - item.StartMs;
        return elapsed < 0 || elapsed >= item.DurationMs ? null : Sample(item.Keys, (float)(elapsed / item.DurationMs));
    }

    /// <summary>A muscle's contraction from -1 to 1, or a joint's angle in radians. A joint turns no further than the widest of its units
    /// turns it alone: a blink with the eyes cast down does not take the lids past the eye.</summary>
    public float this[string name, FaceAxis axis = FaceAxis.None] => !_values.TryGetValue((name, axis), out float value) ? 0 :
        _reach.TryGetValue((name, axis), out var reach) ? Math.Clamp(value, reach.Low, reach.High) : value;

    private static Dictionary<(string Name, FaceAxis Axis), (float Low, float High)> Reach(FaceLibrary library)
    {
        var reach = new Dictionary<(string Name, FaceAxis Axis), (float Low, float High)>();
        foreach (FaceEdge edge in library.Units.Values.SelectMany(unit => unit.Children).Where(edge => edge.Child.Kind == FaceUnitKind.Joint))
        {
            (float low, float high) = reach.GetValueOrDefault((edge.Child.Name, edge.Child.Axis));
            foreach (Vector2 key in edge.Curve)
            {
                float driven = Math.Clamp(key.Y, edge.Minimum, edge.Maximum);
                (low, high) = (Math.Min(low, driven), Math.Max(high, driven));
            }
            reach[(edge.Child.Name, edge.Child.Axis)] = (low, high);
        }
        return reach;
    }

    private void Add(FaceUnit unit, float value, float share = 1)
    {
        foreach (FaceEdge edge in unit.Children)
        {
            float driven = Math.Clamp(Sample(edge.Curve, value), edge.Minimum, edge.Maximum);
            if (edge.Child.Kind == FaceUnitKind.Group)
            {
                Add(edge.Child, driven, share);
                continue;
            }
            var key = (edge.Child.Name, edge.Child.Axis);
            _values[key] = _values.GetValueOrDefault(key) + driven * share;
        }
    }

    /// <summary>Straight lines between keys, and the end values outside them.</summary>
    internal static float Sample(IReadOnlyList<Vector2> keys, float x)
    {
        if (x <= keys[0].X) return keys[0].Y;
        for (int i = 1; i < keys.Count; i++)
            if (x < keys[i].X) return float.Lerp(keys[i - 1].Y, keys[i].Y, (x - keys[i - 1].X) / (keys[i].X - keys[i - 1].X));
        return keys[^1].Y;
    }
}
