using System.Buffers.Binary;
using System.Collections.ObjectModel;
using System.Numerics;
using System.Text;

namespace OpenPathologic.Formats.Meshes;

/// <summary>Geometry of one static mesh file, as stored. Coordinates, units, handedness and
/// winding are the file's own; no engine convention is applied.</summary>
/// <param name="Groups">Groups in file order. Levels can have no render geometry.</param>
public sealed record StaticMesh(IReadOnlyList<MeshGroup> Groups)
{
    /// <summary>Candidate collision leaves in ordinal order. Empty for object meshes.</summary>
    public IReadOnlyList<MeshLeaf> Collision { get; init; } = [];
}

/// <summary>One level plane-tree leaf in file coordinates.</summary>
/// <param name="References">Zero-based render group and triangle pairs, independent of the leaf triangles.</param>
/// <param name="Center">Stored center, without a coordinate conversion.</param>
/// <param name="DataLength">Byte length of the skipped opaque leaf data.</param>
/// <param name="ObjectIds">Stored ids in order. Most match StaticID values in the level's scene.</param>
/// <param name="Triangles">Candidate collision faces in stored order, including degenerate faces.</param>
public sealed record MeshLeaf(IReadOnlyList<(uint GroupId, uint TriangleIndex)> References,
    Vector3 Center, int DataLength, IReadOnlyList<uint> ObjectIds, IReadOnlyList<LeafTriangle> Triangles);

/// <summary>Three finite file-space corners in stored order and the corresponding uninterpreted byte.</summary>
public sealed record LeafTriangle(Vector3 A, Vector3 B, Vector3 C, byte Flag);

/// <summary>One group of triangles with its own vertices and at most one texture.</summary>
/// <param name="GroupId">Stored object id, level group ordinal or zero for a single raw array.</param>
/// <param name="Layout">Stored layout, or uint.MaxValue for arrays without a layout field;
/// the meaning of its bits is not established.</param>
/// <param name="TextureName">Logical key of the texture, ending in <c>.tex</c>; null when absent.</param>
/// <param name="HasQuantizedPositions">True when positions are stored as a float origin plus signed
/// 16-bit tenths (vertex mode 1); false when stored as three floats (vertex mode 0).</param>
/// <param name="Positions">Decoded positions, all finite.</param>
/// <param name="Normals">Candidate normals decoded from three signed 10-bit fields divided by 511,
/// one per vertex; empty when absent.</param>
/// <param name="UVs">Primary texture coordinates exactly as stored, one per vertex: not clamped,
/// not flipped, and possibly non-finite. Empty when absent.</param>
/// <param name="Indices">Three per triangle in file order. Sequential for unindexed level triangles.</param>
public sealed record MeshGroup(uint GroupId, uint Layout, string? TextureName, bool HasQuantizedPositions,
    IReadOnlyList<Vector3> Positions, IReadOnlyList<Vector3> Normals, IReadOnlyList<Vector2> UVs,
    IReadOnlyList<ushort> Indices)
{
    /// <summary>Number of triangles, including degenerate ones.</summary>
    public int TriangleCount => Indices.Count / 3;
}

/// <summary>
/// Parses static objects, terrain, raw arrays and plane-tree levels in GOG Classic HD <c>.mesh</c> files.
/// Pure: no I/O, no state. Group bounds, per-face auxiliary
/// layers and the trailer are validated and skipped, not interpreted. A zlib-compressed mesh is
/// inflated once, within limits, and its content parsed as one of these families.
/// </summary>
public static partial class StaticMeshParser
{
    /// <summary>Largest mesh accepted, in bytes. The largest observed entry is about 5 MB.</summary>
    public const int MaxSize = 16 * 1024 * 1024;

    /// <summary>Most groups accepted in one mesh. The observed maximum is 47.</summary>
    public const int MaxGroupCount = 256;

    /// <summary>Most vertices accepted in one group: every one is addressable by a 16-bit index.</summary>
    public const int MaxVertexCount = 65536;

    private const int MaxBlockCount = 256;
    private const int MaxLayerCount = 256;
    private const int Layout0ParameterSize = 24;
    // Nineteen floats; the values look like a bounding sphere and an oriented box (not verified).
    private const int GroupBoundsSize = 76;
    private const int BlockHeaderSize = 64;
    private const int LayerHeaderSize = 8;
    private const int LayerFooterSize = 4;
    private const int AuxiliaryRecordSize = 10;
    private const int TriangleSize = 6;
    // Bounds, then a u32 record count, then one byte.
    private const int TrailerBoundsSize = 196;
    private const int TrailerSize = TrailerBoundsSize + 5;
    // Lower bounds used only to reject counts that cannot fit before allocating anything.
    private const int MinGroupHeaderSize = 8 + GroupBoundsSize;
    private const int MinBlockSize = BlockHeaderSize + 4;
    private const int MinLayerSize = LayerHeaderSize + 16 + LayerFooterSize;

    private sealed record GroupHeader(uint GroupId, uint Layout, string? TextureName, int VertexCount,
        int TriangleCount, long AuxiliaryRecordCount, bool HasExtraData = false);

    /// <summary>Parses one whole mesh file.</summary>
    /// <param name="bytes">The complete mesh data, from its first byte to its last.</param>
    /// <param name="resourcePath">Logical path reported in exceptions, if known.</param>
    /// <param name="dataOffset">Offset of <paramref name="bytes"/> in its containing file: the
    /// archive entry's offset, or 0 for a loose file. Added to positions reported in exceptions.</param>
    /// <exception cref="ArgumentOutOfRangeException">The file offset or end is outside the signed 64-bit range.</exception>
    /// <exception cref="MalformedDataException">The data is truncated, has bytes after its trailer,
    /// an index outside its range, a count that cannot fit, or a non-finite position; or a
    /// compressed stream is corrupt or does not end exactly at its stored length. Errors inside
    /// inflated data report the offset of the compressed stream.</exception>
    /// <exception cref="UnsupportedFormatException">An unknown mesh family, plane tag, group layout
    /// or vertex mode, an unknown vertex flag, a texture key that is not a plain
    /// <c>.tex</c> name, a size or count above this parser's limits, or a compressed mesh whose
    /// inflated data is in none of these families or would exceed the inflation limits.</exception>
    public static StaticMesh Parse(ReadOnlySpan<byte> bytes, string? resourcePath = null, long dataOffset = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(dataOffset);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(dataOffset, long.MaxValue - bytes.Length);
        return ParseData(bytes, new Reader(bytes, resourcePath, dataOffset));
    }

    private static StaticMesh ParseData(ReadOnlySpan<byte> bytes, Reader reader)
    {
        if (bytes.Length > MaxSize)
            throw reader.Unsupported("Meshes larger than 16 MiB are not supported.", 0);
        Reader start = reader;
        uint leadingWord = reader.ReadUInt32();
        if (leadingWord != 0) return ReadOtherFamily(bytes, start, leadingWord);
        MeshGroup[] groups = ReadGroups(ref reader);
        if (reader.RemainingSize < TrailerSize)
            throw reader.Malformed("Mesh ends inside its trailer.", reader.Position);
        reader.Skip(TrailerBoundsSize);
        ReadTrailerRecords(ref reader);
        reader.Skip(1);
        return FinishMesh(ref reader, groups);
    }

    private static MeshGroup[] ReadGroups(ref Reader reader, bool hasBlocks = true)
    {
        int groupCount = reader.ReadCount(MaxGroupCount, MinGroupHeaderSize, "Group count");
        if (groupCount == 0) throw reader.Malformed("Mesh has no groups.", reader.Position - 4);

        var headers = new GroupHeader[groupCount];
        for (int i = 0; i < groupCount; i++) headers[i] = ReadGroupHeader(ref reader, hasBlocks);
        var groups = new MeshGroup[groupCount];
        for (int i = 0; i < groupCount; i++) groups[i] = ReadGroupGeometry(ref reader, headers[i]);

        return groups;
    }

    private static StaticMesh FinishMesh(ref Reader reader, MeshGroup[] groups)
    {
        if (reader.RemainingSize != 0)
            throw reader.Malformed("Unexpected bytes follow the trailer.", reader.Position);
        return new StaticMesh(Array.AsReadOnly(groups));
    }

    private static GroupHeader ReadGroupHeader(ref Reader reader, bool hasBlocks)
    {
        uint groupId = reader.ReadUInt32();
        uint layout = reader.ReadUInt32();
        if (layout is not (0 or 1 or 3 or 5 or 17 or 33 or 64) ||
            (!hasBlocks && layout is not (0 or 1 or 17)))
            throw reader.Unsupported($"Group layout {layout} is not supported.", reader.Position - 4);
        byte flag = layout is 0 or 1 or 17 ? reader.ReadByte() : (byte)0;
        if (flag > 1 || (flag == 1 && (layout == 17 || !hasBlocks)))
            throw reader.Unsupported("Unknown extra vertex data flag.", reader.Position - 1);
        string? textureName = null;
        if (layout == 0)
            reader.Skip(Layout0ParameterSize);
        else
        {
            textureName = ReadTextureName(ref reader, layout);
            if (layout is not (17 or 64)) reader.Skip(1);
            if (layout == 5) reader.Skip(16);
            if (layout == 3) ReadTextureName(ref reader, isBump: true);
        }
        int vertexCount = reader.ReadCount(MaxVertexCount, 1, "Vertex count");
        int triangleCount = reader.ReadCount(int.MaxValue, TriangleSize, "Triangle count");
        if (vertexCount == 0 || triangleCount == 0)
            throw reader.Malformed("Group has no vertices or no triangles.", reader.Position - 8);
        reader.Skip(GroupBoundsSize);

        long auxiliaryRecordCount = 0;
        int blockCount = !hasBlocks || layout is 33 or 64 ? 0 : reader.ReadCount(MaxBlockCount, MinBlockSize, "Block count");
        for (int block = 0; block < blockCount; block++)
        {
            reader.Skip(BlockHeaderSize);
            int layerCount = reader.ReadCount(MaxLayerCount, MinLayerSize, "Layer count");
            for (int layer = 0; layer < layerCount; layer++)
            {
                reader.Skip(LayerHeaderSize);
                // Two opaque length-prefixed blobs.
                reader.Skip(reader.ReadCount(int.MaxValue, 1, "Blob length"));
                reader.Skip(reader.ReadCount(int.MaxValue, 1, "Blob length"));
                int recordCount = reader.ReadCount(int.MaxValue, AuxiliaryRecordSize, "Auxiliary record count");
                int faceCount = reader.ReadCount(int.MaxValue, 8, "Layer face count");
                if (faceCount > triangleCount)
                    throw reader.Malformed("Layer refers to more faces than its group has.", reader.Position - 4);
                if (layout == 3)
                {
                    // The single observed layer stores its indices after geometry.
                    if (blockCount != 1 || layerCount != 1 || recordCount != 3 * faceCount)
                        throw reader.Malformed("Inconsistent bump layer counts.", reader.Position - 8);
                }
                else
                {
                    for (int i = 0; i < faceCount * 3; i++) reader.ReadIndex(recordCount);
                    for (int i = 0; i < faceCount; i++) reader.ReadIndex(triangleCount);
                }
                reader.Skip(LayerFooterSize);
                auxiliaryRecordCount += recordCount;
            }
        }
        return new GroupHeader(groupId, layout, textureName, vertexCount, triangleCount, auxiliaryRecordCount, flag == 1);
    }

    private static string ReadTextureName(ref Reader reader, uint layout = 0, bool isBump = false)
    {
        int nameOffset = reader.Position;
        ReadOnlySpan<byte> name = reader.Take(reader.ReadByte());
        if (layout == 5 && name.IsEmpty)
            throw reader.Unsupported("Group layout 5 with a zero prefix is not supported.", nameOffset);
        if (name.IsEmpty || name.ContainsAnyExceptInRange((byte)0x20, (byte)0x7e))
            throw reader.Malformed("Texture name is empty or not printable ASCII.", nameOffset);
        string textureName = Encoding.ASCII.GetString(name);
        if (!textureName.EndsWith(isBump ? ".bump" : ".tex", StringComparison.OrdinalIgnoreCase) ||
            textureName.IndexOfAny(['/', '\\', ':']) >= 0)
            throw reader.Unsupported("Only plain texture keys with the expected extension are supported.", nameOffset);
        return textureName;
    }

    private static MeshGroup ReadGroupGeometry(ref Reader reader, GroupHeader header, bool hasStoredIndices = true)
    {
        byte vertexMode = reader.ReadByte();
        if (vertexMode > 1)
            throw reader.Unsupported($"Vertex mode {vertexMode} is not supported.", reader.Position - 1);
        bool hasQuantizedPositions = vertexMode == 1;
        bool hasNormals = header.Layout != 33;
        bool hasUVs = header.Layout != 0;
        Vector3 origin = hasQuantizedPositions ? reader.ReadPosition() : Vector3.Zero;
        int vertexSize = (hasQuantizedPositions ? 6 : 12) + (hasNormals ? 4 : 0) + (hasUVs ? 8 : 0);
        int extraSize = header.HasExtraData ? 4 : 0;
        if (header.Layout == 3) return ReadBumpGeometry(ref reader, header, hasQuantizedPositions, origin);
        vertexSize += extraSize;
        long geometrySize = (long)header.VertexCount * vertexSize +
            (hasStoredIndices ? (long)header.TriangleCount * TriangleSize : 0) +
            header.AuxiliaryRecordCount * (AuxiliaryRecordSize + extraSize);
        if (geometrySize > reader.RemainingSize)
            throw reader.Malformed("Group geometry extends past the end of the mesh.", reader.Position);

        var positions = new Vector3[header.VertexCount];
        var normals = new Vector3[hasNormals ? header.VertexCount : 0];
        var uvs = new Vector2[hasUVs ? header.VertexCount : 0];
        for (int i = 0; i < positions.Length; i++)
        {
            positions[i] = hasQuantizedPositions
                ? origin + new Vector3(reader.ReadInt16(), reader.ReadInt16(), reader.ReadInt16()) / 10f
                : reader.ReadPosition();
            if (hasNormals) normals[i] = DecodeNormal(reader.ReadUInt32());
            if (hasUVs) uvs[i] = new Vector2(reader.ReadSingle(), reader.ReadSingle());
            if (extraSize != 0) reader.Skip(extraSize);
        }
        var indices = new ushort[header.TriangleCount * 3];
        for (int i = 0; i < indices.Length; i++)
            indices[i] = hasStoredIndices ? reader.ReadIndex(header.VertexCount) : (ushort)i;
        for (long i = 0; i < header.AuxiliaryRecordCount; i++)
        {
            reader.ReadIndex(header.VertexCount);
            reader.Skip(8 + extraSize);
        }
        return new MeshGroup(header.GroupId, header.Layout, header.TextureName, hasQuantizedPositions,
            Array.AsReadOnly(positions), Array.AsReadOnly(normals), Array.AsReadOnly(uvs), Array.AsReadOnly(indices));
    }

    // Bits 0-9, 10-19 and 20-29 are X, Y and Z in two's complement. Bits 30-31 are 0 in every
    // accepted file and are ignored.
    private static Vector3 DecodeNormal(uint packed)
    {
        static float Component(uint bits) => (((int)(bits & 0x3ff) ^ 0x200) - 0x200) / 511f;
        return new Vector3(Component(packed), Component(packed >> 10), Component(packed >> 20));
    }

    // Bounds every read by the mesh data, never by an enclosing archive, and reports file offsets.
    // Inflated data has no file offsets, so its errors report the compressed stream's offset.
    private ref struct Reader(ReadOnlySpan<byte> bytes, string? resourcePath, long dataOffset, bool isInflated = false)
    {
        private readonly ReadOnlySpan<byte> _bytes = bytes;
        private readonly string? _resourcePath = resourcePath;
        private readonly long _dataOffset = dataOffset;

        public readonly bool IsInflated { get; } = isInflated;

        public int Position { get; private set; }

        public readonly int RemainingSize => _bytes.Length - Position;

        public readonly Reader ForInflated(ReadOnlySpan<byte> inflated, int streamOffset) =>
            new(inflated, _resourcePath, _dataOffset + streamOffset, isInflated: true);

        public ReadOnlySpan<byte> Take(int size)
        {
            if (size > RemainingSize) throw Malformed("Mesh data is truncated.", Position);
            ReadOnlySpan<byte> data = _bytes.Slice(Position, size);
            Position += size;
            return data;
        }

        public void Skip(int size) => Take(size);

        public byte ReadByte() => Take(1)[0];

        public short ReadInt16() => BinaryPrimitives.ReadInt16LittleEndian(Take(2));

        public ushort ReadUInt16() => BinaryPrimitives.ReadUInt16LittleEndian(Take(2));

        public uint ReadUInt32() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));

        public int ReadInt32() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));

        public float ReadSingle() => BinaryPrimitives.ReadSingleLittleEndian(Take(4));

        public Vector3 ReadPosition()
        {
            int positionOffset = Position;
            var value = new Vector3(ReadSingle(), ReadSingle(), ReadSingle());
            return float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z) ? value
                : throw Malformed("Vertex position or origin is not finite.", positionOffset);
        }

        // A count whose elements cannot fit in the remaining data is malformed; one that fits
        // but exceeds this parser's limit is unsupported.
        public int ReadCount(int maxCount, int minElementSize, string kind)
        {
            int countOffset = Position;
            uint count = ReadUInt32();
            if (count > (uint)(RemainingSize / minElementSize))
                throw Malformed($"{kind} exceeds the remaining data.", countOffset);
            if (count > (uint)maxCount)
                throw Unsupported($"{kind} above {maxCount} is not supported.", countOffset);
            return (int)count;
        }

        public void CheckWideIndex(int count)
        {
            if (ReadUInt32() >= count) throw Malformed("Index is outside its range.", Position - 4);
        }

        public ushort ReadIndex(int count)
        {
            int indexOffset = Position;
            ushort index = BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
            return index < count ? index : throw Malformed("Index is outside its range.", indexOffset);
        }

        public readonly MalformedDataException Malformed(string message, int position) =>
            new(message, _resourcePath, IsInflated ? _dataOffset : _dataOffset + position);

        public readonly UnsupportedFormatException Unsupported(string message, int position) =>
            new(message, _resourcePath, IsInflated ? _dataOffset : _dataOffset + position);
    }
}
