using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;

namespace OpenPathologic.Formats.Scenes;

/// <summary>Actor surface positions in scene units and triangles in stored order.</summary>
public sealed record CollisionSurface(IReadOnlyList<Vector3> Positions, IReadOnlyList<CollisionTriangle> Triangles);

/// <summary>Zero-based vertex indices and an uninterpreted byte.</summary>
public readonly record struct CollisionTriangle(ushort A, ushort B, ushort C, byte Flag);

/// <summary>Decodes the first zlib block of a static or type-20 actor surface pair.</summary>
public static class CollisionSurfaceParser
{
    private const int MaxVertexCount = 65536;
    private const int MaxTriangleCount = 131072;
    internal const int MaxSize = 8 + MaxVertexCount * 12 + MaxTriangleCount * 7;

    /// <summary>Reads a single compressed geometry block without its length prefix.</summary>
    public static CollisionSurface Parse(ReadOnlySpan<byte> bytes)
    {
        ReadOnlySpan<byte> data = Inflate(bytes);
        if (data.Length < 8) throw new MalformedDataException("Truncated surface header.");
        uint vertexCount = BinaryPrimitives.ReadUInt32LittleEndian(data);
        if (vertexCount == 0 || vertexCount > (data.Length - 8) / 12)
            throw new MalformedDataException("Invalid surface vertex count.");
        if (vertexCount > MaxVertexCount)
            throw new UnsupportedFormatException("Too many surface vertices.");
        int offset = 4 + (int)vertexCount * 12;
        uint triangleCount = BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
        if (triangleCount == 0 || triangleCount * 7L != data.Length - offset - 4)
            throw new MalformedDataException("Invalid surface triangle count.");
        if (triangleCount > MaxTriangleCount)
            throw new UnsupportedFormatException("Too many surface triangles.");

        var positions = new Vector3[vertexCount];
        for (int i = 0; i < positions.Length; i++)
        {
            ReadOnlySpan<byte> vertex = data[(4 + i * 12)..];
            var position = new Vector3(BinaryPrimitives.ReadSingleLittleEndian(vertex),
                BinaryPrimitives.ReadSingleLittleEndian(vertex[4..]), BinaryPrimitives.ReadSingleLittleEndian(vertex[8..]));
            if (!float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(position.Z))
                throw new MalformedDataException("Non-finite surface vertex.");
            positions[i] = position;
        }
        var triangles = new CollisionTriangle[triangleCount];
        for (int i = 0; i < triangles.Length; i++)
        {
            ReadOnlySpan<byte> face = data[(offset + 4 + i * 7)..];
            var triangle = new CollisionTriangle(BinaryPrimitives.ReadUInt16LittleEndian(face),
                BinaryPrimitives.ReadUInt16LittleEndian(face[2..]), BinaryPrimitives.ReadUInt16LittleEndian(face[4..]), face[6]);
            if (triangle.A >= vertexCount || triangle.B >= vertexCount || triangle.C >= vertexCount)
                throw new MalformedDataException("Surface index exceeds the vertex range.");
            triangles[i] = triangle;
        }
        return new CollisionSurface(Array.AsReadOnly(positions), Array.AsReadOnly(triangles));
    }

    private static byte[] Inflate(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 8) throw new MalformedDataException("Truncated compressed surface.");
        if (bytes.Length > MaxSize) throw new UnsupportedFormatException("Compressed surface exceeds the size limit.");
        using var input = new MemoryStream(bytes.ToArray(), writable: false);
        using var zlib = new ZLibStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        Span<byte> buffer = stackalloc byte[4096];
        try
        {
            int count;
            while ((count = zlib.Read(buffer)) > 0)
            {
                if (output.Length + count > MaxSize)
                    throw new UnsupportedFormatException("Inflated surface exceeds the size limit.");
                output.Write(buffer[..count]);
            }
        }
        catch (InvalidDataException)
        {
            throw new MalformedDataException("Corrupt compressed surface.");
        }
        // As for compressed meshes, check the final Adler-32 explicitly. ZLibStream
        // can return all geometry bytes even when its trailer was truncated.
        byte[] data = output.ToArray();
        uint low = 1, high = 0;
        foreach (byte value in data)
        {
            low = (low + value) % 65521;
            high = (high + low) % 65521;
        }
        if (input.Position != bytes.Length || BinaryPrimitives.ReadUInt32BigEndian(bytes[^4..]) != ((high << 16) | low))
            throw new MalformedDataException("Compressed surface does not end at its stored length.");
        return data;
    }
}
