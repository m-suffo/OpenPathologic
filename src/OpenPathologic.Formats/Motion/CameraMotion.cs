using System.Buffers.Binary;
using System.Numerics;

namespace OpenPathologic.Formats.Motion;

/// <summary>One MOT sample. Time accumulates from zero, position is in scene units and rotation is XYZW.</summary>
public readonly record struct CameraKey(double TimeSeconds, Vector3 Position, Quaternion Rotation);

/// <summary>Headerless camera samples from Video/*.mot. The time delta in seconds and the orientation
/// convention are inferred from the fire sequence (ENG-33 D1-H2).</summary>
public sealed record CameraMotion(IReadOnlyList<CameraKey> Keys)
{
    private const int KeySize = 32;
    private const int MaxKeys = 65536;

    /// <summary>Maximum input size in bytes.</summary>
    public const int MaxSize = KeySize * MaxKeys;

    /// <summary>Reads complete little-endian keys, rejecting invalid times, positions and rotations.</summary>
    public static CameraMotion Parse(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty || bytes.Length % KeySize != 0)
            throw new MalformedDataException("Expected complete camera keys.");
        if (bytes.Length > MaxSize) throw new UnsupportedFormatException("Too many camera keys.");
        var keys = new CameraKey[bytes.Length / KeySize];
        double seconds = 0;
        for (int i = 0; i < keys.Length; i++)
        {
            ReadOnlySpan<byte> key = bytes.Slice(i * KeySize, KeySize);
            float delta = Single(key, 0);
            if (i == 0 ? delta != 0 : seconds + delta <= seconds)
                throw new MalformedDataException("Invalid camera key interval.");
            seconds += delta;
            var position = new Vector3(Single(key, 4), Single(key, 8), Single(key, 12));
            var rotation = new Quaternion(Single(key, 16), Single(key, 20), Single(key, 24), Single(key, 28));
            if (MathF.Abs(rotation.LengthSquared() - 1) > 0.001f)
                throw new MalformedDataException("Expected a unit camera quaternion.");
            keys[i] = new CameraKey(seconds, position, Quaternion.Normalize(rotation));
        }
        return new CameraMotion(keys);
    }

    private static float Single(ReadOnlySpan<byte> key, int offset)
    {
        float value = BinaryPrimitives.ReadSingleLittleEndian(key[offset..]);
        return float.IsFinite(value) ? value : throw new MalformedDataException("Non-finite camera value.");
    }
}
