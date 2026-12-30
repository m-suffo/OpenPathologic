using System.Buffers.Binary;
using System.Collections.ObjectModel;
using System.Numerics;
using System.Text;

namespace OpenPathologic.Formats.Motion;

/// <summary>One rigid piece held by the first-person hands: its mesh, its resting key and one track per clip. Keys act on mesh-space
/// points like the bone keys of a skinned mesh.</summary>
public sealed record HandPart(string GeometryName, BoneKey Rest, IReadOnlyDictionary<string, IReadOnlyList<BoneKey>> Tracks);

/// <summary>One weapon of the hands: its name in the scripts, its clips and its pieces. The clips of the arms themselves are the bone
/// group of the same name in the hands' mesh.</summary>
public sealed record HandWeapon(string Name, IReadOnlyList<string> Clips, IReadOnlyList<HandPart> Parts);

/// <summary>A first-person hands file (<c>danko.hand</c>): where the hands' mesh stands in front of the eyes, and its weapons.</summary>
/// <param name="Placement">Rotation and translation of the mesh in the space of the camera, in file units.</param>
/// <param name="GeometryName">The skinned mesh of the arms.</param>
/// <param name="Weapons">In stored order.</param>
public sealed record HandModel(BoneKey Placement, string GeometryName, IReadOnlyList<HandWeapon> Weapons)
{
    /// <summary>Largest file accepted. The observed one is 434 KB.</summary>
    public const int MaxSize = 8 * 1024 * 1024;

    private const int MaxWeapons = 64, MaxClips = 256, MaxParts = 256;
    private const int KeySize = 32;

    /// <summary>Parses a whole file. Throws <see cref="MalformedDataException"/> for truncated or inconsistent data and
    /// <see cref="UnsupportedFormatException"/> for sizes and flags not seen in the local file.</summary>
    public static HandModel Parse(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > MaxSize) throw new UnsupportedFormatException("Hand model is too large.");
        var reader = new Reader(bytes);
        BoneKey placement = reader.Pose(0);
        string geometry = reader.Name();
        var weapons = new HandWeapon[reader.Count(MaxWeapons, 9)];
        for (int i = 0; i < weapons.Length; i++)
        {
            string name = reader.Name();
            var clips = new string[reader.Count(MaxClips, 2)];
            for (int j = 0; j < clips.Length; j++) clips[j] = reader.Name();
            if (clips.Distinct(StringComparer.Ordinal).Count() != clips.Length) throw new MalformedDataException("Repeated hand clip.");
            var parts = new HandPart[reader.Count(MaxParts, 30)];
            for (int j = 0; j < parts.Length; j++)
            {
                string part = reader.Name();
                BoneKey rest = reader.Pose(0);
                var tracks = new Dictionary<string, IReadOnlyList<BoneKey>>(StringComparer.Ordinal);
                foreach (string clip in clips) tracks.Add(clip, reader.Track());
                parts[j] = new HandPart(part, rest, tracks);
            }
            weapons[i] = new HandWeapon(name, Array.AsReadOnly(clips), Array.AsReadOnly(parts));
        }
        if (!reader.IsEmpty) throw new MalformedDataException("Unexpected bytes after the hand model.");
        return new HandModel(placement, geometry, Array.AsReadOnly(weapons));
    }

    private ref struct Reader(ReadOnlySpan<byte> bytes)
    {
        private ReadOnlySpan<byte> _remaining = bytes;

        internal readonly bool IsEmpty => _remaining.IsEmpty;

        private ReadOnlySpan<byte> Take(int size)
        {
            if (size > _remaining.Length) throw new MalformedDataException("Truncated hand model.");
            ReadOnlySpan<byte> data = _remaining[..size];
            _remaining = _remaining[size..];
            return data;
        }

        internal int Count(int limit, int stride)
        {
            uint count = BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
            if (count > _remaining.Length / stride) throw new MalformedDataException("Invalid hand model count.");
            if (count > limit) throw new UnsupportedFormatException("Hand model count exceeds the supported limit.");
            return (int)count;
        }

        internal string Name()
        {
            ReadOnlySpan<byte> name = Take(Take(1)[0]);
            if (name.IsEmpty || name.ContainsAnyExceptInRange((byte)0x20, (byte)0x7e))
                throw new MalformedDataException("Hand model name is empty or not printable ASCII.");
            return Encoding.ASCII.GetString(name);
        }

        private float Single()
        {
            float value = BinaryPrimitives.ReadSingleLittleEndian(Take(4));
            return float.IsFinite(value) ? value : throw new MalformedDataException("Non-finite hand model value.");
        }

        internal BoneKey Pose(float time)
        {
            var rotation = new Quaternion(Single(), Single(), Single(), Single());
            if (MathF.Abs(rotation.LengthSquared() - 1) > 0.01f) throw new MalformedDataException("Hand model rotation is not a unit quaternion.");
            return new BoneKey(time, rotation, new Vector3(Single(), Single(), Single()));
        }

        internal ReadOnlyCollection<BoneKey> Track()
        {
            var keys = new BoneKey[Count(65536, KeySize)];
            for (int i = 0; i < keys.Length; i++)
            {
                float time = Single();
                if (time < 0 || (i > 0 && time <= keys[i - 1].TimeSeconds)) throw new MalformedDataException("Hand model keys are not in order.");
                keys[i] = Pose(time);
            }
            // Zero in the 267 tracks of the local file. Its meaning is open.
            if (Take(1)[0] != 0) throw new UnsupportedFormatException("Unknown hand track flag.");
            return Array.AsReadOnly(keys);
        }
    }
}
