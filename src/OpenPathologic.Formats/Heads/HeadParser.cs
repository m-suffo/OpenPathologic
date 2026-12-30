using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace OpenPathologic.Formats.Heads;

/// <summary>Static geometry in file coordinates, with the face first and optional second part.</summary>
public sealed record HeadMesh(IReadOnlyList<HeadPart> Parts);

/// <summary>Positions and UVs share one index space per part. No normals are stored. Seams pairs the vertices that a
/// texture seam splits, which share one normal.</summary>
public sealed record HeadPart(IReadOnlyList<Vector3> Positions, IReadOnlyList<Vector2> UVs,
    IReadOnlyList<ushort> Indices, IReadOnlyList<HeadMaterial> Materials, IReadOnlyList<(int First, int Second)> Seams, HeadRig Rig);

/// <summary>A consecutive triangle range. FirstIndex counts indices, not bytes.
/// TextureName is null for an untextured range. Empty ranges are preserved.</summary>
public sealed record HeadMaterial(int FirstIndex, int TriangleCount, string? TextureName);

/// <summary>Reads Classic HD .lsh geometry at rest and the controls that move it, without a body transform.</summary>
public static class HeadParser
{
    /// <summary>Maximum input size in bytes. Observed files are below 67 KB.</summary>
    public const int MaxSize = 4 * 1024 * 1024;
    private const int MaxPartCount = 2;
    private const int MaxVertexCount = 65536;
    private const int MaxIndexCount = 3 * 262144;
    private const int MaxMaterialCount = 256;
    private const int MaxControlCount = 256;
    private const int MaxSetCount = 256;
    private const int ControlSize = 112;
    private const int RotationSize = 104;
    private const int MaxFalloffCount = 10;
    private static readonly SearchValues<byte> TextureCharacters =
        SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_"u8);

    /// <summary>Reads one complete head. Optional path and starting byte offset locate errors
    /// in an archive. UVs and triangle order are unchanged.</summary>
    public static HeadMesh Parse(ReadOnlySpan<byte> bytes, string? resourcePath = null, long dataOffset = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(dataOffset);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(dataOffset, long.MaxValue - bytes.Length);
        if (bytes.Length > MaxSize)
            throw new UnsupportedFormatException("Head exceeds the size limit.", resourcePath, dataOffset);

        var reader = new HeadReader(bytes, resourcePath, dataOffset);
        int partCount = reader.Count(MaxPartCount, 4);
        if (partCount == 0) throw reader.Malformed("Head has no parts.");
        var parts = new HeadPart[partCount];
        for (int i = 0; i < partCount; i++) parts[i] = ReadPart(ref reader);
        reader.Take(24); // Six values, not reliable bounds.
        reader.RequireEnd();
        return new HeadMesh(Array.AsReadOnly(parts));
    }

    private static HeadPart ReadPart(ref HeadReader reader)
    {
        int vertexCount = reader.Count(MaxVertexCount, 8);
        if (vertexCount == 0) throw reader.Malformed("Head part has no vertices.");
        var uvs = new Vector2[vertexCount];
        for (int i = 0; i < vertexCount; i++) uvs[i] = new Vector2(reader.Single(), reader.Single());

        int indexCount = reader.Count(MaxIndexCount, 2);
        if (indexCount == 0 || indexCount % 3 != 0)
            throw reader.Malformed("Head indices do not form a triangle list.");
        var indices = new ushort[indexCount];
        for (int i = 0; i < indexCount; i++)
        {
            indices[i] = BinaryPrimitives.ReadUInt16LittleEndian(reader.Take(2));
            if (indices[i] >= vertexCount) throw reader.Malformed("Head index is out of range.");
        }

        HeadMaterial[] materials = ReadMaterials(ref reader, indexCount);
        HeadReader pairs = reader.Block(0x45e77ffa);
        int pairCount = pairs.Count(MaxVertexCount, 12);
        var seams = new (int First, int Second)[pairCount];
        for (int i = 0; i < pairCount; i++)
        {
            if (pairs.UInt32() != 2) throw pairs.Unsupported("Unknown head vertex group size.");
            uint first = pairs.UInt32(), second = pairs.UInt32();
            if (first >= vertexCount || second >= vertexCount) throw pairs.Malformed("Head vertex pair is out of range.");
            seams[i] = ((int)first, (int)second);
        }
        pairs.RequireEnd();

        HeadReader geometry = reader.Block(0x37d30dc0);
        Vector3[] positions = ReadPositions(ref geometry, vertexCount, out HeadRig rig);
        geometry.RequireEnd();
        return new HeadPart(Array.AsReadOnly(positions), Array.AsReadOnly(uvs),
            Array.AsReadOnly(indices), Array.AsReadOnly(materials), Array.AsReadOnly(seams), rig);
    }

    private static HeadMaterial[] ReadMaterials(ref HeadReader reader, int indexCount)
    {
        var materials = new HeadMaterial[reader.Count(MaxMaterialCount, 13)];
        int firstIndex = 0;
        for (int i = 0; i < materials.Length; i++)
        {
            if (reader.UInt32() != firstIndex) throw reader.Malformed("Head material ranges are not consecutive.");
            uint triangleCount = reader.UInt32();
            if (triangleCount > (indexCount - firstIndex) / 3)
                throw reader.Malformed("Head material extends past the index array.");
            uint layout = reader.UInt32();
            if (reader.Take(1)[0] != 0 || layout is not (0 or 512 or 1536))
                throw reader.Unsupported("Unknown head material layout.");

            string? textureName = null;
            if (layout == 0)
                reader.Take(24);
            else
            {
                ReadOnlySpan<byte> name = reader.Name();
                if (name.Length <= 4 || !name.EndsWith(".tex"u8) ||
                    name[..^4].ContainsAnyExcept(TextureCharacters))
                    throw reader.Unsupported("Head texture is not a plain texture name.");
                textureName = Encoding.ASCII.GetString(name);
                reader.Take(2);
            }
            if (layout != 1536) reader.Take(1);
            materials[i] = new HeadMaterial(firstIndex, (int)triangleCount, textureName);
            firstIndex += (int)triangleCount * 3;
        }
        if (firstIndex != indexCount) throw reader.Malformed("Head materials do not cover the index array.");
        return materials;
    }

    private static Vector3[] ReadPositions(ref HeadReader reader, int vertexCount, out HeadRig rig)
    {
        int controlCount = reader.Count(MaxControlCount, ControlSize + 1);
        if (reader.UInt32() != vertexCount) throw reader.Malformed("Head vertex counts disagree.");
        int weightedCount = reader.Count(MaxVertexCount, 20);
        if (weightedCount > vertexCount) throw reader.Malformed("Too many weighted head vertices.");
        int rotationCount = reader.Count(MaxControlCount, RotationSize + 5);
        if (reader.UInt32() != 0) throw reader.Unsupported("Unknown head geometry layout.");
        int setCount = reader.Count(MaxSetCount, 9);
        if (reader.UInt32() != 0 || reader.UInt32() != 1)
            throw reader.Unsupported("Unknown head geometry flags.");

        var controls = new HeadControl[controlCount];
        for (int i = 0; i < controlCount; i++) controls[i] = ReadControl(ref reader);

        // Weighted and plain records are interleaved in vertex ID space, not in the stream.
        reader.Require(vertexCount * 16);
        var positions = new Vector3[vertexCount];
        var seen = new bool[vertexCount];
        var links = new List<HeadLink>();
        for (int i = 0; i < weightedCount; i++)
        {
            int vertex = ReadPosition(ref reader, positions, seen);
            int count = reader.Count(MaxControlCount, 8);
            for (int j = 0; j < count; j++) links.Add(new HeadLink(vertex, Index(ref reader, controlCount), reader.Single()));
        }
        var rotations = new HeadRotation[rotationCount];
        for (int i = 0; i < rotationCount; i++)
        {
            string name = Encoding.ASCII.GetString(reader.Name());
            int count = reader.Count(MaxControlCount, 4);
            int parent = unchecked((int)reader.UInt32());
            if (parent < -1 || parent >= rotationCount || parent == i) throw reader.Malformed("Head joint has an invalid parent.");
            reader.Take(36); // Axes, the unit frame but for small skews.
            var center = new Vector3(reader.Single(), reader.Single(), reader.Single());
            reader.Take(RotationSize - 52); // The inverse transform and flags.
            var turned = new int[count];
            for (int j = 0; j < count; j++) turned[j] = Index(ref reader, controlCount);
            rotations[i] = new HeadRotation(name, parent, center, Array.AsReadOnly(turned));
        }
        for (int i = weightedCount; i < vertexCount; i++) ReadPosition(ref reader, positions, seen);
        var sets = new HeadVertexSet[setCount];
        for (int i = 0; i < setCount; i++)
        {
            string name = Encoding.ASCII.GetString(reader.Name());
            var vertices = new List<int>();
            if (reader.UInt32() != vertexCount) throw reader.Malformed("Head set vertex counts disagree.");
            uint count = reader.UInt32();
            if (count == uint.MaxValue)
            {
                for (int first = 0; first < vertexCount; first += 32)
                {
                    uint mask = reader.UInt32();
                    for (int bit = 0; bit < 32 && first + bit < vertexCount; bit++)
                        if ((mask >> bit & 1) != 0) vertices.Add(first + bit);
                }
            }
            else
            {
                if (count > vertexCount) throw reader.Malformed("Head vertex set is too large.");
                for (int j = 0; j < count; j++) vertices.Add(Index(ref reader, vertexCount));
            }
            sets[i] = new HeadVertexSet(name, vertices.AsReadOnly());
        }
        rig = new HeadRig(Array.AsReadOnly(controls), links.AsReadOnly(), Array.AsReadOnly(rotations), Array.AsReadOnly(sets));
        return positions;
    }

    private static HeadControl ReadControl(ref HeadReader reader)
    {
        string name = Encoding.ASCII.GetString(reader.Name());
        var fixedEnd = new Vector3(reader.Single(), reader.Single(), reader.Single());
        var movingEnd = new Vector3(reader.Single(), reader.Single(), reader.Single());
        reader.Take(4); // Always zero.
        Vector2[] keys = reader.CurveSlots(MaxFalloffCount);
        uint count = reader.UInt32();
        if (count is 0 or > MaxFalloffCount) throw reader.Malformed("Head control has an invalid falloff.");
        for (int i = 1; i < count; i++)
            if (keys[i].X < keys[i - 1].X) throw reader.Malformed("Head control falloff is out of order.");
        return new HeadControl(name, fixedEnd, movingEnd, Array.AsReadOnly(keys[..(int)count]));
    }

    private static int Index(ref HeadReader reader, int count)
    {
        uint index = reader.UInt32();
        return index < count ? (int)index : throw reader.Malformed("Head index is out of range.");
    }

    private static int ReadPosition(ref HeadReader reader, Vector3[] positions, bool[] seen)
    {
        uint index = reader.UInt32();
        if (index >= positions.Length || seen[index])
            throw reader.Malformed("Head vertex identifier is invalid or duplicated.");
        seen[index] = true;
        positions[index] = new Vector3(reader.Single(), reader.Single(), reader.Single());
        return (int)index;
    }
}
