using System.Buffers.Binary;
using System.Numerics;
using OpenPathologic.Formats.Meshes;
using OpenPathologic.Formats.Scenes;

namespace OpenPathologic.Formats.Motion;

/// <summary>Absolute time, stored XYZW and translation in file units. The observed bone delta acts
/// on mesh-space points using the conjugate rotation followed by the translation.</summary>
public readonly record struct BoneKey(float TimeSeconds, Quaternion Rotation, Vector3 Position);

/// <summary>One bone's mesh-space deltas relative to its parent's deformation.</summary>
public sealed record BoneTrack(int BoneIndex, IReadOnlyList<BoneKey> Keys);

/// <summary>An actor of type 16 or 17, or a named mesh idle. The separate actor trajectory is not a bone.</summary>
public sealed record SkeletalMotion(IReadOnlyList<BoneTrack> Tracks, IReadOnlyList<BoneKey> Trajectory,
    Vector3 Displacement)
{
    private const int KeySize = 32;
    private const int MaxSamples = 65536;
    private const int MaxGroups = 256;
    private const int MaxClips = 4096;
    private const int MaxSize = 64 * 1024 * 1024;

    // The affine matrix, scale and bone of a separate head.
    private const int HeadSize = 72;

    /// <summary>Reads a complete type 16 actor, or a type 17 one, which also places a head. Track ordinal is the mesh bone index.</summary>
    public static SkeletalMotion Parse(ReadOnlySpan<byte> bytes, out SceneActor actor)
    {
        if (bytes.Length > MaxSize) throw new UnsupportedFormatException("Actor motion is too large.");
        actor = SceneActorParser.Parse(bytes);
        if (actor.RecordType is not (16 or 17)) throw new UnsupportedFormatException("Expected a type 16 or 17 actor.");
        var reader = new Reader(bytes[(5 + bytes[4])..]);
        int count = reader.Count(StaticMeshParser.MaxBoneCount, 4);
        if (actor.RecordType == 17) reader.Take(HeadSize);
        var trajectory = reader.Track();
        Vector3 displacement = reader.Vector();
        var tracks = new BoneTrack[count];
        for (int i = 0; i < count; i++) tracks[i] = new BoneTrack(i, reader.Track());
        if (!reader.IsEmpty) throw new MalformedDataException("Unexpected bytes after actor motion.");
        return new SkeletalMotion(Array.AsReadOnly(tracks), trajectory, displacement);
    }

    /// <summary>Reads all/idle from the trailing block of an extended skinned mesh, or returns null
    /// when absent. Checks framing for other clips without interpreting their samples.</summary>
    public static SkeletalMotion? ParseIdle(ReadOnlySpan<byte> trailing, int boneCount) =>
        ParseClips(trailing, boneCount, "all").GetValueOrDefault("idle");

    /// <summary>Reads every clip of one bone group, by clip name, from the trailing block of an extended
    /// skinned mesh. Scripts select a clip as PlayAnimation(group, clip), e.g. ("all", "idle"). Empty when
    /// the block is absent. Checks framing for other groups without interpreting their samples.</summary>
    public static IReadOnlyDictionary<string, SkeletalMotion> ParseClips(ReadOnlySpan<byte> trailing, int boneCount,
        string group)
    {
        ArgumentNullException.ThrowIfNull(group);
        ArgumentOutOfRangeException.ThrowIfLessThan(boneCount, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(boneCount, StaticMeshParser.MaxBoneCount);
        var result = new Dictionary<string, SkeletalMotion>(StringComparer.Ordinal);
        if (trailing.IsEmpty) return result;
        if (trailing.Length > StaticMeshParser.MaxSize) throw new UnsupportedFormatException("Mesh motion is too large.");
        var reader = new Reader(trailing);
        int groups = reader.Count(MaxGroups, 9);
        for (int index = 0; index < groups; index++)
        {
            bool wanted = System.Text.Encoding.Latin1.GetString(reader.Label()) == group;
            int count = reader.Count(StaticMeshParser.MaxBoneCount, 4);
            if (count == 0 || count > boneCount) throw new MalformedDataException("Invalid bone group size.");
            var indices = new int[count];
            var seen = new bool[boneCount];
            for (int i = 0; i < count; i++)
            {
                uint bone = reader.Word();
                if (bone >= boneCount || seen[bone]) throw new MalformedDataException("Invalid group bone index.");
                seen[bone] = true;
                indices[i] = (int)bone;
            }
            int clips = reader.Count(MaxClips, 14 + 4 * count);
            for (int clip = 0; clip < clips; clip++)
            {
                string name = System.Text.Encoding.Latin1.GetString(reader.Label());
                byte flag = reader.Take(1)[0];
                if (flag > 1) throw new UnsupportedFormatException("Unknown motion flag.");
                Vector3 displacement = reader.Vector();
                if (wanted)
                {
                    if (result.ContainsKey(name)) throw new MalformedDataException("Ambiguous mesh motion name.");
                    var tracks = new BoneTrack[count];
                    for (int i = 0; i < count; i++) tracks[i] = new BoneTrack(indices[i], reader.Track());
                    result.Add(name, new SkeletalMotion(Array.AsReadOnly(tracks), [], displacement));
                }
                else
                {
                    for (int i = 0; i < count; i++) reader.SkipTrack();
                }
                // Optional triples on locomotion clips. Their purpose is still open.
                if (flag == 1) reader.Take(12 * reader.Count(MaxSamples, 12));
            }
        }
        if (!reader.IsEmpty) throw new MalformedDataException("Unexpected bytes after mesh motion.");
        return result;
    }

    private ref struct Reader(ReadOnlySpan<byte> bytes)
    {
        private ReadOnlySpan<byte> _remaining = bytes;

        internal readonly bool IsEmpty => _remaining.IsEmpty;

        internal ReadOnlySpan<byte> Take(int size)
        {
            if (size > _remaining.Length) throw new MalformedDataException("Truncated skeletal motion.");
            var data = _remaining[..size];
            _remaining = _remaining[size..];
            return data;
        }

        internal uint Word() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
        internal ReadOnlySpan<byte> Label() => Take(Take(1)[0]);

        internal int Count(int limit, int stride)
        {
            uint count = Word();
            if (count > _remaining.Length / stride) throw new MalformedDataException("Invalid motion count.");
            if (count > limit) throw new UnsupportedFormatException("Motion count exceeds the supported limit.");
            return (int)count;
        }

        private float Single()
        {
            float value = BinaryPrimitives.ReadSingleLittleEndian(Take(4));
            return float.IsFinite(value) ? value : throw new MalformedDataException("Non-finite motion value.");
        }

        internal Vector3 Vector() => new(Single(), Single(), Single());

        private int SampleCount()
        {
            int count = Count(MaxSamples, KeySize);
            return count > 0 ? count : throw new MalformedDataException("Empty bone track.");
        }

        internal void SkipTrack() => Take(SampleCount() * KeySize);

        internal System.Collections.ObjectModel.ReadOnlyCollection<BoneKey> Track()
        {
            var keys = new BoneKey[SampleCount()];
            for (int i = 0; i < keys.Length; i++)
            {
                float time = Single();
                var rotation = new Quaternion(Single(), Single(), Single(), Single());
                Vector3 position = Vector();
                if ((i == 0 ? time != 0 : time <= keys[i - 1].TimeSeconds) ||
                    !float.IsFinite(position.LengthSquared()) || MathF.Abs(rotation.LengthSquared() - 1) > 0.001f)
                    throw new MalformedDataException("Invalid skeletal motion key.");
                keys[i] = new BoneKey(time, Quaternion.Normalize(rotation), position);
            }
            return Array.AsReadOnly(keys);
        }
    }
}
