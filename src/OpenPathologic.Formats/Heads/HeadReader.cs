using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace OpenPathologic.Formats.Heads;

/// <summary>Bounded little-endian reads over one head, face library or face clip. Errors carry the file position.</summary>
internal ref struct HeadReader(ReadOnlySpan<byte> bytes, string? path, long offset)
{
    private static readonly Encoding Cp1251 = CodePagesEncodingProvider.Instance.GetEncoding(1251)
        ?? throw new PlatformNotSupportedException("Windows-1251 encoding is unavailable.");
    private const int MaxNameLength = 256;
    private const int MaxMilliseconds = 3_600_000;
    private readonly ReadOnlySpan<byte> _bytes = bytes;
    private int _position;

    public readonly MalformedDataException Malformed(string message) => new(message, path, offset + _position);
    public readonly UnsupportedFormatException Unsupported(string message) => new(message, path, offset + _position);

    public readonly void Require(int size)
    {
        if (size > _bytes.Length - _position) throw Malformed("Head data is truncated.");
    }

    public readonly void RequireEnd()
    {
        if (_position != _bytes.Length) throw Malformed("Unexpected bytes follow head data.");
    }

    public ReadOnlySpan<byte> Take(int size)
    {
        Require(size);
        ReadOnlySpan<byte> result = _bytes.Slice(_position, size);
        _position += size;
        return result;
    }

    public ReadOnlySpan<byte> Name() => Take(Take(1)[0]);
    public uint UInt32() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));

    public float Single()
    {
        float value = BinaryPrimitives.ReadSingleLittleEndian(Take(4));
        return float.IsFinite(value) ? value : throw Malformed("Head coordinate is not finite.");
    }

    public int Count(int limit, int stride)
    {
        uint count = UInt32();
        if (count > (_bytes.Length - _position) / stride) throw Malformed("Head count exceeds remaining data.");
        if (count > limit) throw Unsupported("Head count exceeds the supported limit.");
        return (int)count;
    }

    /// <summary>A length of 32 bits, then that many printable characters in Windows-1251 (two sounds have Russian names).</summary>
    public string LongName()
    {
        ReadOnlySpan<byte> name = Take(Count(MaxNameLength, 1));
        if (name.IsEmpty || name.ContainsAnyInRange((byte)0, (byte)31)) throw Unsupported("Face data name is not plain text.");
        return Cp1251.GetString(name);
    }

    /// <summary>All first coordinates, then all second ones.</summary>
    public Vector2[] CurveSlots(int count)
    {
        var keys = new Vector2[count];
        for (int i = 0; i < count; i++) keys[i].X = Single();
        for (int i = 0; i < count; i++) keys[i].Y = Single();
        return keys;
    }

    /// <summary>The same, when every slot is in use and the first coordinates never decrease. Seven installed clips step back
    /// by 0.0001, which is read as standing still.</summary>
    public Vector2[] Curve(int count)
    {
        Vector2[] keys = CurveSlots(count);
        for (int i = 1; i < count; i++)
        {
            if (keys[i].X < keys[i - 1].X - 0.001f) throw Malformed("Face curve keys are out of order.");
            keys[i].X = Math.Max(keys[i].X, keys[i - 1].X);
        }
        return keys;
    }

    public int Milliseconds()
    {
        uint value = UInt32();
        return value <= MaxMilliseconds ? (int)value : throw Unsupported("Face clip time exceeds the supported limit.");
    }

    public void Zeros(int count)
    {
        for (int i = 0; i < count; i++)
            if (UInt32() != 0) throw Unsupported("Unknown face clip field.");
    }

    public HeadReader Part(int size)
    {
        long start = offset + _position;
        return new HeadReader(Take(size), path, start);
    }

    public HeadReader Block(uint tag)
    {
        int size = Count(HeadParser.MaxSize, 1);
        HeadReader block = Part(size);
        if (block.UInt32() != tag) throw block.Unsupported("Unknown head block tag.");
        return block;
    }
}
