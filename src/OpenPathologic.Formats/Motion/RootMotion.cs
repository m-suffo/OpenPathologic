using System.Buffers.Binary;
using System.Numerics;
using OpenPathologic.Formats.Scenes;

namespace OpenPathologic.Formats.Motion;

/// <summary>Leading type 16 track. Absolute seconds and root translation are inferred from the
/// two fire actors. Bone tracks and the intervening four floats per key are not applied.</summary>
public sealed record RootMotion(IReadOnlyList<RootKey> Keys)
{
    /// <summary>Reads the actor and its leading track, reusing the actor reader's counts and bounds.</summary>
    public static RootMotion Parse(ReadOnlySpan<byte> bytes, out SceneActor actor)
    {
        actor = SceneActorParser.Parse(bytes);
        if (actor.RecordType != 16) throw new UnsupportedFormatException("Expected a type 16 actor.");
        // Type word, length-prefixed geometry and counted track total precede the leading track.
        ReadOnlySpan<byte> track = bytes[(9 + bytes[4])..];
        int count = BinaryPrimitives.ReadInt32LittleEndian(track);
        var keys = new RootKey[count];
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> key = track.Slice(4 + 32 * i, 32);
            float seconds = BinaryPrimitives.ReadSingleLittleEndian(key);
            var position = new Vector3(BinaryPrimitives.ReadSingleLittleEndian(key[20..]),
                BinaryPrimitives.ReadSingleLittleEndian(key[24..]), BinaryPrimitives.ReadSingleLittleEndian(key[28..]));
            if (!float.IsFinite(seconds) || !float.IsFinite(position.LengthSquared()) ||
                (i == 0 ? seconds != 0 : seconds <= keys[i - 1].TimeSeconds))
                throw new MalformedDataException("Invalid root motion key.");
            keys[i] = new RootKey(seconds, position);
        }
        return new RootMotion(keys);
    }

    /// <summary>Interpolates the translation in scene units, holding the end poses outside the track.</summary>
    public Vector3 PositionAt(double seconds)
    {
        if (seconds <= 0) return Keys[0].Position;
        for (int i = 1; i < Keys.Count; i++)
        {
            RootKey next = Keys[i];
            if (seconds > next.TimeSeconds) continue;
            RootKey previous = Keys[i - 1];
            float fraction = (float)((seconds - previous.TimeSeconds) / (next.TimeSeconds - previous.TimeSeconds));
            return Vector3.Lerp(previous.Position, next.Position, fraction);
        }
        return Keys[^1].Position;
    }
}

/// <summary>One sparse leading-track sample, in scene units.</summary>
public readonly record struct RootKey(float TimeSeconds, Vector3 Position);
