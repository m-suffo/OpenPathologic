using System.Buffers.Binary;
using System.Numerics;

namespace OpenPathologic.Formats.Meshes;

public static partial class StaticMeshParser
{
    private const int BoxSize = 60;
    private const int RawBoundsSize = 36;
    private const int MinTrailerRecordSize = 12 + GroupBoundsSize;

    // These families have no magic. Use structural discriminators, never the resource name.
    private static StaticMesh ReadOtherFamily(ReadOnlySpan<byte> bytes, Reader reader, uint count)
    {
        Reader afterCount = reader;
        afterCount.Skip(4);
        if (bytes.Length >= 17 && bytes[4] is 2 or 3)
        {
            Reader plane = afterCount;
            plane.Skip(1);
            var normal = new Vector3(plane.ReadSingle(), plane.ReadSingle(), plane.ReadSingle());
            if (MathF.Abs(normal.Length() - 1) <= 0.001f)
                return ReadLevel(ref afterCount, count);
        }

        if (HasRawTexture(bytes, count)) return ReadRawGroup(ref reader, hasUVs: true);
        if (count is >= 3 and <= MaxVertexCount && bytes.Length >= 8 + 12 * count + BoxSize &&
            bytes[8..12].SequenceEqual(bytes[20..24]) && bytes[8..12].SequenceEqual(bytes[32..36]))
            return ReadRawGroup(ref reader, hasUVs: false);

        if (bytes.Length >= 14 && count is 1 or 2 or 4 &&
            BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]) <= 2 &&
            ((count == 4 && BinaryPrimitives.ReadUInt32LittleEndian(bytes[8..]) == 0) ||
                (BinaryPrimitives.ReadUInt32LittleEndian(bytes[8..]) == 1 && bytes[13] != 0)) &&
            bytes[12] == 0)
        {
            MeshGroup[] groups = ReadGroups(ref reader, hasBlocks: false);
            reader.Skip(BoxSize);
            return FinishMesh(ref reader, groups);
        }

        if (bytes.Length >= 34 && BinaryPrimitives.ReadUInt32LittleEndian(bytes[20..]) is > 0 and <= MaxGroupCount &&
            BinaryPrimitives.ReadUInt32LittleEndian(bytes[28..]) == 1 && bytes[32] == 0 && bytes[33] > 0 &&
            BinaryPrimitives.ReadSingleLittleEndian(bytes[12..]) > 0 &&
            BinaryPrimitives.ReadSingleLittleEndian(bytes[16..]) > 0)
            return ReadTerrain(ref reader);

        // A level's first node tag is 2 or 3, so this byte never reached an accepted level.
        if (IsZlibHeader(bytes)) return ReadCompressed(bytes, reader, count);
        return ReadLevel(ref afterCount, count);
    }

    private static bool HasRawTexture(ReadOnlySpan<byte> bytes, uint count)
    {
        // Check both directions so a damaged count or truncated bounds still
        // reaches the checked reader. No count is trusted for a slice.
        if (bytes.Length >= RawBoundsSize + 4 &&
            bytes.Slice(bytes.Length - RawBoundsSize - 4, 4).SequenceEqual(".tex"u8))
            return true;
        if (count > MaxVertexCount || bytes.Length < 8 + 20 * count) return false;
        int offset = 4 + 20 * (int)count;
        uint faces = BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);
        offset += 4;
        if (faces > (bytes.Length - offset) / TriangleSize) return false;
        offset += (int)faces * TriangleSize;
        return offset < bytes.Length && bytes[offset] >= 4 && offset + bytes[offset] < bytes.Length &&
            bytes.Slice(offset + bytes[offset] - 3, 4).SequenceEqual(".tex"u8);
    }

    private static StaticMesh ReadTerrain(ref Reader reader)
    {
        int sectionCount = reader.ReadCount(MaxGroupCount, 20 + MinGroupHeaderSize, "Terrain section count");
        var groups = new List<MeshGroup>();
        for (int i = 0; i < sectionCount; i++)
        {
            reader.Skip(16); // X/Z center and half extents.
            MeshGroup[] section = ReadGroups(ref reader);
            if (groups.Count + section.Length > MaxGroupCount)
                throw reader.Unsupported("Terrain has too many groups.", reader.Position);
            groups.AddRange(section);
        }
        return FinishMesh(ref reader, groups.ToArray());
    }

    private static StaticMesh ReadRawGroup(ref Reader reader, bool hasUVs)
    {
        int count = reader.ReadCount(MaxVertexCount, hasUVs ? 20 : 12, "Vertex count");
        var positions = new Vector3[count];
        var uvs = new Vector2[hasUVs ? count : 0];
        for (int i = 0; i < count; i++)
        {
            positions[i] = reader.ReadPosition();
            if (hasUVs) uvs[i] = new Vector2(reader.ReadSingle(), reader.ReadSingle());
            else if (positions[i].Y != positions[0].Y)
                throw reader.Unsupported("Non-horizontal position-only arrays are not supported.", reader.Position - 8);
        }
        int triangleCount = reader.ReadCount(MaxSize / TriangleSize, TriangleSize, "Triangle count");
        if (triangleCount == 0) throw reader.Malformed("Group has no triangles.", reader.Position - 4);
        var indices = new ushort[3 * triangleCount];
        for (int i = 0; i < indices.Length; i++) indices[i] = reader.ReadIndex(count);
        string? texture = hasUVs ? ReadTextureName(ref reader) : null;
        reader.Skip(hasUVs ? RawBoundsSize : BoxSize + 1);
        var group = new MeshGroup(0, uint.MaxValue, texture, false, Array.AsReadOnly(positions), [],
            Array.AsReadOnly(uvs), Array.AsReadOnly(indices));
        return FinishMesh(ref reader, [group]);
    }

    private static void ReadTrailerRecords(ref Reader reader)
    {
        int count = reader.ReadCount(MaxSize / MinTrailerRecordSize, MinTrailerRecordSize, "Trailer record count");
        for (int i = 0; i < count; i++)
        {
            int pointCount = reader.ReadCount(MaxSize / 12, 12, "Trailer point count");
            reader.Skip(pointCount * 12);
            int planeCount = reader.ReadCount(MaxSize / 16, 16, "Trailer plane count");
            reader.Skip(planeCount * 16);
            int edgeCount = reader.ReadCount(MaxSize / 16, 16, "Trailer edge count");
            for (int edge = 0; edge < edgeCount; edge++)
            {
                reader.CheckWideIndex(pointCount);
                reader.CheckWideIndex(pointCount);
                reader.CheckWideIndex(planeCount);
                reader.CheckWideIndex(planeCount);
            }
            reader.Skip(GroupBoundsSize);
        }
    }

    private static MeshGroup ReadBumpGeometry(ref Reader reader, GroupHeader header, bool quantized, Vector3 origin)
    {
        // Only a quantized triangle list with a single layer is evidenced.
        if (!quantized)
            throw reader.Unsupported("Float bump geometry is not supported.", reader.Position - 1);
        if (header.VertexCount != 3 * header.TriangleCount || header.AuxiliaryRecordCount == 0)
            throw reader.Malformed("Inconsistent bump geometry counts.", reader.Position);
        int count = header.VertexCount;
        long size = count * (46 + 4 + 2) + header.AuxiliaryRecordCount * (50 + 4 + 2);
        if (size > reader.RemainingSize)
            throw reader.Malformed("Bump geometry extends past the end of the mesh.", reader.Position);
        var positions = new Vector3[count];
        var uvs = new Vector2[count];
        var normals = new Vector3[count];
        var indices = new ushort[count];
        for (int i = 0; i < count; i++)
        {
            positions[i] = origin + new Vector3(reader.ReadInt16(), reader.ReadInt16(), reader.ReadInt16()) / 10f;
            uvs[i] = new Vector2(reader.ReadSingle(), reader.ReadSingle());
            reader.Skip(32); // Second UV and two triples.
        }
        for (int i = 0; i < count; i++) normals[i] = DecodeNormal(reader.ReadUInt32());
        for (int i = 0; i < count; i++) indices[i] = reader.ReadIndex(count);
        int auxiliaryCount = (int)header.AuxiliaryRecordCount;
        for (int i = 0; i < auxiliaryCount; i++)
        {
            reader.ReadIndex(count);
            reader.Skip(48);
        }
        reader.Skip(4 * auxiliaryCount);
        for (int i = 0; i < auxiliaryCount; i++) reader.ReadIndex(auxiliaryCount);
        return new MeshGroup(header.GroupId, header.Layout, header.TextureName, true,
            Array.AsReadOnly(positions), Array.AsReadOnly(normals), Array.AsReadOnly(uvs), Array.AsReadOnly(indices));
    }
}
