using System.Collections.ObjectModel;
using System.Numerics;

namespace OpenPathologic.Formats.Heads;

/// <summary>Reads Classic HD .mma face libraries.</summary>
public static class FaceLibraryParser
{
    /// <summary>Maximum input size in bytes. Observed files are below 124 KB.</summary>
    public const int MaxSize = 4 * 1024 * 1024;
    private const int MaxDepth = 24;
    private const int MaxKeyCount = 256;
    private const uint Signature = 0x464c4d4d; // MMLF
    private const int HeaderSize = 32;

    private sealed record Node(string? Name, uint Type, FaceAxis Axis, uint Target, Vector2[] Curve,
        float Maximum, float Minimum, List<uint> Children);

    /// <summary>Reads the first of the file's two sections. The second is about textures and is skipped by length.</summary>
    public static FaceLibrary Parse(ReadOnlySpan<byte> bytes, string? resourcePath = null, long dataOffset = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(dataOffset);
        if (bytes.Length > MaxSize) throw new UnsupportedFormatException("Face library exceeds the size limit.", resourcePath, dataOffset);
        var nodes = new Dictionary<uint, Node>();
        var reader = new HeadReader(bytes, resourcePath, dataOffset);
        int end = ReadHeader(ref reader);
        reader.Take(end - HeaderSize);
        reader.Take(ReadHeader(ref reader) - HeaderSize);
        reader.RequireEnd();

        uint position = HeaderSize;
        while (position < end) position += ReadNode(bytes[(int)position..end], position, nodes, null, 0, resourcePath, dataOffset);

        var units = new Dictionary<uint, FaceUnit>();
        var named = new Dictionary<string, FaceUnit>(StringComparer.OrdinalIgnoreCase);
        foreach ((uint offset, Node node) in nodes)
        {
            if (node.Target != 0 || node.Type != 1) continue;
            FaceUnit unit = Build(offset, 0);
            if (!named.TryAdd(unit.Name, unit)) throw new MalformedDataException("Face library repeats a unit name.", resourcePath, dataOffset + offset);
        }
        return new FaceLibrary(new ReadOnlyDictionary<string, FaceUnit>(named));

        // A node without a name stands for the one at its target offset, driven through its own curve.
        FaceUnit Build(uint offset, int depth)
        {
            if (units.TryGetValue(offset, out FaceUnit? done)) return done;
            if (depth > MaxDepth) throw new MalformedDataException("Face library nests units too deeply.", resourcePath, dataOffset + offset);
            Node node = nodes[offset];
            var children = new List<FaceEdge>();
            foreach (uint childOffset in node.Children)
            {
                Node edge = nodes[childOffset];
                uint target = edge.Target == 0 ? childOffset : edge.Target;
                if (!nodes.TryGetValue(target, out Node? definition) || definition.Name == null)
                    throw new MalformedDataException("Face library reference has no named target.", resourcePath, dataOffset + childOffset);
                if (definition.Type is not (1 or 3 or 4)) throw new UnsupportedFormatException("Unknown face unit type.", resourcePath, dataOffset + target);
                children.Add(new FaceEdge(Build(target, depth + 1), Array.AsReadOnly(edge.Curve), edge.Minimum, edge.Maximum));
            }
            return units[offset] = new FaceUnit(node.Name!,
                node.Type switch { 3 => FaceUnitKind.Muscle, 4 => FaceUnitKind.Joint, _ => FaceUnitKind.Group }, node.Axis, children.AsReadOnly());
        }
    }

    // Returns the section's whole length.
    private static int ReadHeader(ref HeadReader reader)
    {
        if (reader.UInt32() != Signature || reader.UInt32() != 4) throw reader.Unsupported("Unknown face library header.");
        reader.Take(20);
        return reader.Count(MaxSize, 1) + HeaderSize;
    }

    // Returns the node's whole length. Its header gives the size of its own data and of that data with its descendants.
    private static uint ReadNode(ReadOnlySpan<byte> bytes, uint position, Dictionary<uint, Node> nodes, Node? parent, int depth,
        string? resourcePath, long dataOffset)
    {
        var reader = new HeadReader(bytes, resourcePath, dataOffset + position);
        uint type = reader.UInt32();
        reader.Take(4); // Flags: sibling, children and reference bits, all visible in the other fields.
        uint curveSize = reader.UInt32(), dataSize = reader.UInt32(), totalSize = reader.UInt32(), target = reader.UInt32();
        if (reader.UInt32() != 0 || reader.UInt32() != 0) throw reader.Unsupported("Unknown face unit header.");
        if (totalSize < dataSize || totalSize > bytes.Length - HeaderSize) throw reader.Malformed("Face unit extends past its container.");
        if (depth > MaxDepth) throw reader.Malformed("Face library nests units too deeply.");

        var data = new HeadReader(bytes.Slice(HeaderSize, (int)dataSize), resourcePath, dataOffset + position + HeaderSize);
        Vector2[] curve = [];
        float maximum = 0, minimum = 0;
        if (curveSize != 0)
        {
            data.UInt32(); // 0 to 2. Meaning open.
            int count = data.Count(MaxKeyCount, 8);
            if (count == 0 || curveSize != 16 + 8 * count) throw data.Malformed("Face unit curve size disagrees with its key count.");
            curve = data.Curve(count);
            maximum = data.Single();
            minimum = data.Single();
            if (minimum > maximum) throw data.Malformed("Face unit limits are reversed.");
        }
        string? name = target == 0 ? data.LongName() : null;
        var axis = FaceAxis.None;
        if (type == 4 && name != null)
        {
            data.Take(8);
            axis = (FaceAxis)data.UInt32();
            if (axis == FaceAxis.None || !Enum.IsDefined(axis)) throw data.Unsupported("Unknown joint axis.");
        }
        var node = new Node(name, type, axis, target, curve, maximum, minimum, []);
        nodes.Add(position, node);
        parent?.Children.Add(position);

        uint childOffset = HeaderSize + dataSize;
        while (childOffset < HeaderSize + totalSize)
            childOffset += ReadNode(bytes[(int)childOffset..(int)(HeaderSize + totalSize)], position + childOffset, nodes, node, depth + 1,
                resourcePath, dataOffset);
        return HeaderSize + totalSize;
    }
}
