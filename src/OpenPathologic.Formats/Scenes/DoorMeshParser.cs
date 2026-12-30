using System.Buffers.Binary;
using OpenPathologic.Formats.Meshes;

namespace OpenPathologic.Formats.Scenes;

/// <summary>Reads the single textured group and final box of a type-6 actor mesh.
/// The box is skipped. The placement and oriented bounds come from the actor.</summary>
public static class DoorMeshParser
{
    /// <summary>Parses a complete door mesh with optional archive context for errors.</summary>
    public static StaticMesh Parse(ReadOnlySpan<byte> bytes, string? resourcePath = null, long dataOffset = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(dataOffset);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(dataOffset, long.MaxValue - bytes.Length);
        const int prefixSize = 15; // Count, ID, layout, two flags and name length.
        const int headerSize = prefixSize + 8 + 76; // Excludes the texture name itself.
        const int boxSize = 60;
        const int paddingSize = 201 - boxSize;
        if (bytes.Length < headerSize + boxSize)
            throw new MalformedDataException("Truncated door mesh.", resourcePath, dataOffset);
        if (bytes.Length > StaticMeshParser.MaxSize - 8 - paddingSize ||
            BinaryPrimitives.ReadUInt32LittleEndian(bytes) != 1 ||
            BinaryPrimitives.ReadUInt32LittleEndian(bytes[8..]) != 1 || bytes[12] != 0)
            throw new UnsupportedFormatException("Unsupported door mesh layout.", resourcePath, dataOffset);
        int countOffset = prefixSize + bytes[13];
        int headerEnd = headerSize + bytes[13];
        if (bytes.Length < headerEnd + 1 + boxSize)
            throw new MalformedDataException("Truncated door group.", resourcePath, dataOffset);

        if (bytes[headerEnd] != 1)
            throw new UnsupportedFormatException("Expected quantized door vertices.", resourcePath, dataOffset + headerEnd);
        // Check the original byte budget before supplying synthetic framing.
        uint vertexCount = BinaryPrimitives.ReadUInt32LittleEndian(bytes[countOffset..]);
        uint triangleCount = BinaryPrimitives.ReadUInt32LittleEndian(bytes[(countOffset + 4)..]);
        long expectedSize = headerEnd + 13 + vertexCount * 18L + triangleCount * 6L + boxSize;
        if (bytes.Length != expectedSize)
            throw new MalformedDataException("Door geometry and trailer size mismatch.", resourcePath, dataOffset);

        // All seven keys share the static layout-1 header and indexed geometry.
        // Supply the missing leading zero and zero block count, then pad the
        // opaque trailer to reuse the checked static decoder without a second codec.
        int originalSize = bytes.Length;
        var framed = new byte[originalSize + 8 + paddingSize];
        bytes[..headerEnd].CopyTo(framed.AsSpan(4));
        bytes[headerEnd..].CopyTo(framed.AsSpan(headerEnd + 8));
        try
        {
            return StaticMeshParser.Parse(framed);
        }
        catch (MalformedDataException error)
        {
            throw new MalformedDataException(error.Message, resourcePath, OriginalOffset(error), error);
        }
        catch (UnsupportedFormatException error)
        {
            throw new UnsupportedFormatException(error.Message, resourcePath, OriginalOffset(error), error);
        }

        // The static decoder sees four extra bytes before the header and four
        // more before the vertices. Report offsets in the original archive.
        long OriginalOffset(PathologicDataException error)
        {
            long offset = error.Offset ?? 0;
            return dataOffset + Math.Clamp(offset - (offset >= headerEnd + 8 ? 8 : 4), 0, originalSize);
        }
    }
}
