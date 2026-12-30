using System.Buffers.Binary;
using System.Numerics;
using OpenPathologic.Formats;

namespace OpenPathologic.Runtime;

/// <summary>A convex prism stored by a type 11 actor record in Actors.vfs: bounding sphere centre and radius, then
/// unit-normal planes <c>n.p + d</c>. A point is inside when every plane value is non-negative. Evidence (ENG-33 D1-H1,
/// <c>d1q01_trigger</c>): the centre has positive values on all six planes and the sphere radius is within 0.2 percent of
/// the distance to the prism corners. Positions are in original scene units.</summary>
public sealed record TriggerArea(Vector3 Center, float Radius, IReadOnlyList<Vector4> Planes)
{
    private const int RecordType = 11;
    private const int MaxPlanes = 256;

    /// <summary>Reads one complete record. Trailing bytes, other record types and non-unit normals are errors.</summary>
    /// <exception cref="MalformedDataException">Truncation or invalid fields.</exception>
    /// <exception cref="UnsupportedFormatException">A record type other than 11.</exception>
    public static TriggerArea Parse(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 24) throw new MalformedDataException("Truncated trigger area.");
        if (BinaryPrimitives.ReadUInt32LittleEndian(bytes) != RecordType)
            throw new UnsupportedFormatException("Expected a type 11 actor record.");
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(bytes[20..]);
        if (count == 0 || count > MaxPlanes || bytes.Length != 24 + 16 * (long)count)
            throw new MalformedDataException("Invalid trigger plane count.");
        var center = new Vector3(Single(bytes, 4), Single(bytes, 8), Single(bytes, 12));
        float radius = Single(bytes, 16);
        if (radius <= 0) throw new MalformedDataException("Invalid trigger radius.");
        var planes = new Vector4[count];
        for (int i = 0; i < planes.Length; i++)
        {
            int offset = 24 + 16 * i;
            planes[i] = new Vector4(Single(bytes, offset), Single(bytes, offset + 4), Single(bytes, offset + 8), Single(bytes, offset + 12));
            if (MathF.Abs(new Vector3(planes[i].X, planes[i].Y, planes[i].Z).LengthSquared() - 1) > 0.001f)
                throw new MalformedDataException("Expected a unit trigger plane normal.");
        }
        return new TriggerArea(center, radius, planes);
    }

    /// <summary>True when the point lies on the inner side of every plane.</summary>
    public bool Contains(Vector3 point) =>
        Planes.All(plane => plane.X * point.X + plane.Y * point.Y + plane.Z * point.Z + plane.W >= 0);

    private static float Single(ReadOnlySpan<byte> bytes, int offset)
    {
        float value = BinaryPrimitives.ReadSingleLittleEndian(bytes[offset..]);
        return float.IsFinite(value) ? value : throw new MalformedDataException("Non-finite trigger value.");
    }
}
