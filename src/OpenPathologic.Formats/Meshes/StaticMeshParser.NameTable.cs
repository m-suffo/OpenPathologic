using System.Numerics;
using System.Text;

namespace OpenPathologic.Formats.Meshes;

/// <summary>A compressed name table: instances of other meshes on a horizontal grid of cells, as stored.
/// Coordinates are the file's own. Rendering policy, references and colours are not interpreted.</summary>
/// <param name="MeshNames">Referenced geometry names in stored order, without the <c>.mesh</c> extension.</param>
/// <param name="GridOrigin">X and Z of the grid's minimum corner.</param>
/// <param name="ColumnCount">Cells along X.</param>
/// <param name="RowCount">Cells along Z.</param>
/// <param name="CellSize">X and Z size of one cell.</param>
/// <param name="HeightCenter">Stored midpoint of the instance heights.</param>
/// <param name="HeightHalfExtent">Stored half range of the instance heights.</param>
/// <param name="ReferenceIds">Stored ids that instance references index; their meaning is not established.</param>
/// <param name="Instances">Instances in stored order: row by row, column by column, then within the cell.</param>
public sealed record MeshNameTable(IReadOnlyList<string> MeshNames, Vector2 GridOrigin, int ColumnCount,
    int RowCount, Vector2 CellSize, float HeightCenter, float HeightHalfExtent, IReadOnlyList<uint> ReferenceIds,
    IReadOnlyList<MeshNameTableInstance> Instances);

/// <summary>One placed instance of a name table. A value and not an object: a town has 681 thousand of them (ENG-134).</summary>
/// <param name="NameIndex">Index into <see cref="MeshNameTable.MeshNames"/>.</param>
/// <param name="Position">The cell's minimum corner plus the stored whole-unit X and Z offsets, and the stored
/// height. The model's origin goes here; no rotation from the scene actor is applied.</param>
/// <param name="References">Pairs of an index into <see cref="MeshNameTable.ReferenceIds"/> and a stored byte,
/// in stored order; meaning not established.</param>
/// <param name="Orientation">Four stored floats of unit length in the 24-byte instance variant, null otherwise.
/// They follow the terrain slope, but their convention is not established.</param>
/// <param name="Color">Stored 32-bit value when the instance's cell has a colour block, null otherwise.
/// Channel order is not established.</param>
public readonly record struct MeshNameTableInstance(int NameIndex, Vector3 Position,
    IReadOnlyList<(byte ReferenceIndex, byte Value)> References, Vector4? Orientation, uint? Color);

public static partial class StaticMeshParser
{
    /// <summary>Most names in one name table: instances index them with one byte. The observed maximum is 7.</summary>
    public const int MaxNameCount = 256;

    private const int NameTableCellSize = 3;
    private const int InstanceSize = 8;
    private const int OrientedInstanceSize = InstanceSize + 16;

    /// <summary>Parses one whole mesh file that holds a zlib-compressed name table. Such files are
    /// unsupported by <see cref="Parse"/>.</summary>
    /// <param name="bytes">The complete mesh data, from its first byte to its last.</param>
    /// <param name="resourcePath">Logical path reported in exceptions, if known.</param>
    /// <param name="dataOffset">Offset of <paramref name="bytes"/> in its containing file. Errors inside
    /// the inflated table report the offset of the compressed stream.</param>
    /// <exception cref="ArgumentOutOfRangeException">The file offset or end is outside the signed 64-bit range.</exception>
    /// <exception cref="MalformedDataException">The compressed framing is inconsistent, or the table is
    /// truncated, has an index outside its range, a non-finite value, or totals that do not match its counts.</exception>
    /// <exception cref="UnsupportedFormatException">The file is not compressed, its content does not start with
    /// printable names, the grid is empty, a cell flag is unknown, or a size is above the parser's limits.</exception>
    public static MeshNameTable ParseNameTable(ReadOnlySpan<byte> bytes, string? resourcePath = null,
        long dataOffset = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(dataOffset);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(dataOffset, long.MaxValue - bytes.Length);
        var reader = new Reader(bytes, resourcePath, dataOffset);
        if (bytes.Length > MaxSize)
            throw reader.Unsupported("Meshes larger than 16 MiB are not supported.", 0);
        uint streamSize = reader.ReadUInt32();
        if (streamSize == 0 || !IsZlibHeader(bytes))
            throw reader.Unsupported("Only compressed name tables are supported.", 0);
        byte[] inflated = InflateStream(bytes, reader, streamSize);
        MeshNameTable table = ReadNameTable(reader.ForInflated(inflated, StreamOffset));
        CheckStreamEnd(bytes.Length, reader, streamSize);
        return table;
    }

    private static MeshNameTable ReadNameTable(Reader reader)
    {
        uint nameCount = reader.ReadUInt32();
        if (nameCount is 0 or > MaxNameCount)
            throw reader.Unsupported("Compressed mesh is not a name table.", 0);
        var names = new string[nameCount];
        for (int i = 0; i < names.Length; i++)
        {
            int nameOffset = reader.Position;
            ReadOnlySpan<byte> name = reader.Take(reader.ReadByte());
            // Printable names are the discriminator: other compressed families fail here.
            if (name.IsEmpty || name.ContainsAnyExceptInRange((byte)0x20, (byte)0x7e) ||
                name.IndexOfAny("/\\:"u8) >= 0)
                throw reader.Unsupported("Compressed mesh is not a name table.", nameOffset);
            names[i] = Encoding.ASCII.GetString(name);
        }

        var origin = new Vector2(reader.ReadSingle(), reader.ReadSingle());
        int columnCount = reader.ReadCount(int.MaxValue, NameTableCellSize, "Column count");
        int rowCount = reader.ReadCount(int.MaxValue, NameTableCellSize, "Row count");
        var cellSize = new Vector2(reader.ReadSingle(), reader.ReadSingle());
        float heightCenter = reader.ReadSingle();
        float heightHalfExtent = reader.ReadSingle();
        if (!float.IsFinite(origin.X) || !float.IsFinite(origin.Y) ||
            !(float.IsFinite(cellSize.X) && cellSize.X > 0) || !(float.IsFinite(cellSize.Y) && cellSize.Y > 0))
            throw reader.Malformed("Name table grid is not finite and positive.", 0);
        if (columnCount == 0 || rowCount == 0)
            throw reader.Unsupported("Empty name table grids are not supported.", 0);

        var referenceIds = new uint[reader.ReadByte()];
        for (int i = 0; i < referenceIds.Length; i++) referenceIds[i] = reader.ReadUInt32();
        uint referenceTotal = reader.ReadUInt32();
        uint instanceTotal = reader.ReadUInt32();
        uint colorTotal = reader.ReadUInt32();
        reader.Skip(4); // Equals the largest cell count in 81 of 82 files; not validated.

        // No stored field selects the instance size (the linking scene actor carries a flag),
        // so it is the one size that makes the declared totals fill the table exactly.
        long variableSize = reader.RemainingSize - (long)columnCount * rowCount * NameTableCellSize -
            2L * referenceTotal - 4L * colorTotal;
        int instanceSize = variableSize == (long)InstanceSize * instanceTotal ? InstanceSize
            : variableSize == (long)OrientedInstanceSize * instanceTotal ? OrientedInstanceSize
            : throw reader.Malformed("Name table size does not match its counts.", 0);

        var instances = new MeshNameTableInstance[instanceTotal];
        int instanceCount = 0;
        long referenceCount = 0, colorCount = 0;
        for (int row = 0; row < rowCount; row++)
        {
            for (int column = 0; column < columnCount; column++)
            {
                int cellCount = reader.ReadUInt16();
                if (cellCount > instances.Length - instanceCount)
                    throw reader.Malformed("Name table has more instances than its count.", 0);
                var corner = new Vector2(origin.X + column * cellSize.X, origin.Y + row * cellSize.Y);
                for (int i = 0; i < cellCount; i++)
                {
                    MeshNameTableInstance instance = ReadInstance(ref reader, corner, names.Length,
                        referenceIds.Length, instanceSize == OrientedInstanceSize);
                    referenceCount += instance.References.Count;
                    instances[instanceCount++] = instance;
                }
                byte cellFlag = reader.ReadByte();
                if (cellFlag > 1) throw reader.Unsupported("Unknown name table cell flag.", 0);
                if (cellFlag == 0) continue;
                for (int i = instanceCount - cellCount; i < instanceCount; i++)
                    instances[i] = instances[i] with { Color = reader.ReadUInt32() };
                colorCount += cellCount;
            }
        }
        if (instanceCount != instances.Length || referenceCount != referenceTotal || colorCount != colorTotal ||
            reader.RemainingSize != 0)
            throw reader.Malformed("Name table totals do not match its counts.", 0);
        return new MeshNameTable(Array.AsReadOnly(names), origin, columnCount, rowCount, cellSize, heightCenter,
            heightHalfExtent, Array.AsReadOnly(referenceIds), Array.AsReadOnly(instances));
    }

    private static MeshNameTableInstance ReadInstance(ref Reader reader, Vector2 corner, int nameCount,
        int referenceIdCount, bool hasOrientation)
    {
        byte offsetX = reader.ReadByte();
        float height = reader.ReadSingle();
        byte offsetZ = reader.ReadByte();
        byte nameIndex = reader.ReadByte();
        var references = new (byte, byte)[reader.ReadByte()];
        if (nameIndex >= nameCount || !float.IsFinite(height))
            throw reader.Malformed("Name table instance has an invalid name index or height.", 0);
        for (int i = 0; i < references.Length; i++)
        {
            byte referenceIndex = reader.ReadByte();
            if (referenceIndex >= referenceIdCount)
                throw reader.Malformed("Index is outside its range.", 0);
            references[i] = (referenceIndex, reader.ReadByte());
        }
        Vector4? orientation = null;
        if (hasOrientation)
        {
            var value = new Vector4(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            if (!float.IsFinite(value.X) || !float.IsFinite(value.Y) || !float.IsFinite(value.Z) ||
                !float.IsFinite(value.W))
                throw reader.Malformed("Name table orientation is not finite.", 0);
            orientation = value;
        }
        var position = new Vector3(corner.X + offsetX, height, corner.Y + offsetZ);
        return new MeshNameTableInstance(nameIndex, position, Array.AsReadOnly(references), orientation, null);
    }
}
