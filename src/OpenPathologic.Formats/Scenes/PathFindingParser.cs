using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;

namespace OpenPathologic.Formats.Scenes;

/// <summary>Walk polygons and directed crossings in scene units. The trailing PFD tables are not interpreted.</summary>
public sealed record PathFindingData(IReadOnlyList<WalkCell> Cells, IReadOnlyList<WalkPortal> Portals);

/// <summary>Ordered polygon vertices and indices of portals leading out of it.</summary>
public sealed record WalkCell(IReadOnlyList<Vector3> Vertices, IReadOnlyList<int> Exits);

/// <summary>Crossing AB into Cell, with the available onward links.</summary>
public sealed record WalkPortal(Vector3 A, Vector3 B, int Cell, IReadOnlyList<WalkLink> Links);

/// <summary>Index of the next crossing and its stored traversal cost.</summary>
public readonly record struct WalkLink(int Portal, float Cost);

/// <summary>Reads the compressed navigation graph in a scene's PathFinding DataFile.</summary>
public static class PathFindingParser
{
    /// <summary>Limit on compressed file size, including the length field.</summary>
    public const int MaxSize = 8 * 1024 * 1024;
    private const int MaxInflatedSize = 16 * 1024 * 1024;
    private const int MaxVertices = 65536;
    private const int MaxPortals = 160000;
    private const int MaxCells = 65536;
    private const int MaxSides = 16;

    /// <summary>Reads the graph prefix and checks the polygon and directed portal references.</summary>
    public static PathFindingData Parse(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 12 || BinaryPrimitives.ReadInt32LittleEndian(bytes) != bytes.Length - 4)
            throw new MalformedDataException("Invalid pathfinding block length.");
        if (bytes.Length > MaxSize) throw new UnsupportedFormatException("Pathfinding file exceeds the size limit.");
        ReadOnlySpan<byte> data = Inflate(bytes[4..]);
        var vertices = new Vector3[Count(ref data, 12, MaxVertices)];
        for (int i = 0; i < vertices.Length; i++)
        {
            var vertex = new Vector3(Single(ref data), Single(ref data), Single(ref data));
            if (!float.IsFinite(vertex.LengthSquared())) throw new MalformedDataException("Invalid pathfinding vertex.");
            vertices[i] = vertex;
        }

        int portalCount = Count(ref data, 16, MaxPortals);
        if (portalCount % 2 != 0) throw new MalformedDataException("Unpaired pathfinding portal.");
        var portals = new WalkPortal[portalCount];
        for (int i = 0; i < portalCount; i++)
        {
            Vector3 a = vertices[Index(ref data, vertices.Length)];
            Vector3 b = vertices[Index(ref data, vertices.Length)];
            int cell = Integer(ref data);
            if (i % 2 != 0 && (a != portals[i - 1].B || b != portals[i - 1].A))
                throw new MalformedDataException("Mismatched reverse pathfinding portal.");
            var links = new WalkLink[Count(ref data, 8, MaxSides)];
            for (int j = 0; j < links.Length; j++)
            {
                int target = Index(ref data, portalCount);
                float cost = Single(ref data);
                if (!float.IsFinite(cost) || cost <= 0) throw new MalformedDataException("Invalid pathfinding cost.");
                links[j] = new WalkLink(target, cost);
            }
            portals[i] = new WalkPortal(a, b, cell, Array.AsReadOnly(links));
        }

        int boundaryCount = Count(ref data, 12, MaxPortals);
        ReadOnlySpan<byte> boundaries = data[..(12 * boundaryCount)];
        data = data[boundaries.Length..];
        var cells = new WalkCell[Count(ref data, 64, MaxCells)];
        if (cells.Length == 0) throw new MalformedDataException("Missing walk polygons.");
        while (!boundaries.IsEmpty)
        {
            Index(ref boundaries, vertices.Length);
            Index(ref boundaries, vertices.Length);
            Index(ref boundaries, cells.Length);
        }
        var seen = new bool[portalCount];
        for (int i = 0; i < cells.Length; i++)
        {
            Integer(ref data); // Region field, unused for local paths.
            int sides = Count(ref data, 16, MaxSides);
            if (sides < 3) throw new MalformedDataException("Too few walk polygon vertices.");
            var polygon = new Vector3[sides];
            for (int j = 0; j < sides; j++) polygon[j] = vertices[Index(ref data, vertices.Length)];
            // One scalar and a float triple per side are redundant for vertex-based lookup.
            data = data[(12 * sides)..];
            Integer(ref data);
            var exits = new int[Count(ref data, 8, MaxSides)];
            for (int j = 0; j < exits.Length; j++) exits[j] = Index(ref data, portalCount);
            for (int j = 0; j < exits.Length; j++)
            {
                int incoming = Index(ref data, portalCount);
                WalkPortal portal = portals[incoming];
                if (seen[incoming] || incoming != (exits[j] ^ 1) || portal.Cell != i ||
                    !polygon.Contains(portal.A) || !polygon.Contains(portal.B) ||
                    portal.Links.Any(link => !exits.Contains(link.Portal)))
                    throw new MalformedDataException("Inconsistent walk polygon crossings.");
                seen[incoming] = true;
            }
            cells[i] = new WalkCell(Array.AsReadOnly(polygon), Array.AsReadOnly(exits));
        }
        if (seen.Contains(false)) throw new MalformedDataException("Unreferenced pathfinding portal.");
        return new PathFindingData(Array.AsReadOnly(cells), Array.AsReadOnly(portals));
    }

    private static int Count(ref ReadOnlySpan<byte> data, int stride, int limit)
    {
        int value = Integer(ref data);
        if (value < 0 || value > data.Length / stride) throw new MalformedDataException("Invalid pathfinding count.");
        if (value > limit) throw new UnsupportedFormatException("Too many pathfinding elements.");
        return value;
    }

    private static int Index(ref ReadOnlySpan<byte> data, int count)
    {
        int value = Integer(ref data);
        if (value < 0 || value >= count) throw new MalformedDataException("Invalid pathfinding index.");
        return value;
    }

    private static float Single(ref ReadOnlySpan<byte> data) => BitConverter.Int32BitsToSingle(Integer(ref data));

    private static int Integer(ref ReadOnlySpan<byte> data)
    {
        if (data.Length < 4) throw new MalformedDataException("Truncated pathfinding data.");
        int value = BinaryPrimitives.ReadInt32LittleEndian(data);
        data = data[4..];
        return value;
    }

    private static byte[] Inflate(ReadOnlySpan<byte> bytes)
    {
        using var input = new MemoryStream(bytes.ToArray(), writable: false);
        using var zlib = new ZLibStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        Span<byte> buffer = stackalloc byte[8192];
        uint low = 1, high = 0;
        try
        {
            int count;
            while ((count = zlib.Read(buffer)) > 0)
            {
                if (output.Length + count > MaxInflatedSize)
                    throw new UnsupportedFormatException("Inflated pathfinding file exceeds the size limit.");
                output.Write(buffer[..count]);
                foreach (byte value in buffer[..count])
                {
                    low = (low + value) % 65521;
                    high = (high + low) % 65521;
                }
            }
        }
        catch (InvalidDataException)
        {
            throw new MalformedDataException("Corrupt compressed pathfinding data.");
        }
        // ZLibStream may return all bytes despite a missing trailer.
        if (input.Position != bytes.Length || BinaryPrimitives.ReadUInt32BigEndian(bytes[^4..]) != ((high << 16) | low))
            throw new MalformedDataException("Invalid pathfinding stream trailer.");
        return output.ToArray();
    }
}
