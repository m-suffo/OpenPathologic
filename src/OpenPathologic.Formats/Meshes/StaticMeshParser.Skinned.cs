using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace OpenPathologic.Formats.Meshes;

/// <summary>Bind-pose geometry of one compressed skinned mesh, as stored. Coordinates are the file's
/// own (Y up, about 100 units per metre in the observed bodies); no engine convention is applied and
/// no skinning is evaluated.</summary>
/// <param name="TextureName">Logical key of the single texture, ending in <c>.tex</c>.</param>
/// <param name="Positions">Decoded positions: a float origin plus signed 16-bit tenths.</param>
/// <param name="Normals">Candidate normals decoded like static normals, one per vertex.</param>
/// <param name="UVs">Texture coordinates exactly as stored, one per vertex.</param>
/// <param name="Indices">Three per triangle in file order.</param>
/// <param name="Weights">Per vertex, the stored bone index and weight pairs in stored order. Weights are
/// finite but neither normalized nor clamped here.</param>
/// <param name="Bones">Bones in stored order; parents precede their children.</param>
/// <param name="FaceFlags">One stored byte per triangle in the extended variant, empty otherwise.
/// Meaning not established.</param>
/// <param name="Attachments">Named points of the extended variant, empty otherwise.</param>
/// <param name="TrailingDataLength">Bytes after the compressed stream, which select the extended variant.
/// They begin with named bone sets and animation records and are not parsed.</param>
public sealed record SkinnedMesh(string TextureName, IReadOnlyList<Vector3> Positions,
    IReadOnlyList<Vector3> Normals, IReadOnlyList<Vector2> UVs, IReadOnlyList<ushort> Indices,
    IReadOnlyList<IReadOnlyList<(int Bone, float Weight)>> Weights, IReadOnlyList<SkinnedBone> Bones,
    IReadOnlyList<byte> FaceFlags, IReadOnlyList<SkinnedAttachment> Attachments, int TrailingDataLength)
{
    /// <summary>Number of triangles, including degenerate ones.</summary>
    public int TriangleCount => Indices.Count / 3;
}

/// <summary>One stored bone.</summary>
/// <param name="Parent">Index of the parent bone, lower than this bone's index, or -1 for a root.</param>
/// <param name="Children">Stored child slots in order: a child bone index, or -1 for an empty slot.</param>
/// <param name="Faces">Ascending triangle indices of the extended variant, empty otherwise. Lists overlap
/// and together cover every triangle; meaning not established.</param>
/// <param name="Matrix">Stored 4 x 4 matrix of the extended variant in System.Numerics row-vector order
/// (translation in the fourth row), null otherwise. A candidate bind transform in mesh space; not verified.</param>
/// <param name="Box">Stored oriented box, null when the bone's flag byte is 0.</param>
public sealed record SkinnedBone(int Parent, IReadOnlyList<int> Children, IReadOnlyList<int> Faces,
    Matrix4x4? Matrix, SkinnedBoneBox? Box);

/// <summary>An oriented box stored with a bone, in mesh space. The axes are stored unit rows; their use
/// (hit or culling volume) is not established.</summary>
public sealed record SkinnedBoneBox(Vector3 Center, Vector3 AxisX, Vector3 AxisY, Vector3 AxisZ,
    Vector3 HalfExtents);

/// <summary>A named point of the extended variant, such as a weapon muzzle or a hit location.</summary>
/// <param name="Name">Stored printable ASCII name.</param>
/// <param name="Matrix">Stored 4 x 4 matrix in System.Numerics row-vector order.</param>
/// <param name="Bone">Index of the bone it belongs to.</param>
public sealed record SkinnedAttachment(string Name, Matrix4x4 Matrix, int Bone);

public static partial class StaticMeshParser
{
    /// <summary>Most bones accepted in one skinned mesh. The observed maximum is 57.</summary>
    public const int MaxBoneCount = 256;

    /// <summary>Most bone weights accepted per vertex. The observed maximum is 4.</summary>
    public const int MaxInfluenceCount = 16;

    /// <summary>Most attachments accepted in one skinned mesh. The observed maximum is 12.</summary>
    public const int MaxAttachmentCount = 256;

    private const uint SkinnedGeometryTag = 9;
    private const int BoneBoxSize = 60;
    private const int MatrixSize = 64;

    /// <summary>Parses one whole mesh file that holds a zlib-compressed skinned mesh, in its bind pose.
    /// Such files are unsupported by <see cref="Parse"/>. Bytes after the compressed stream select the
    /// extended bone layout and are counted, not parsed.</summary>
    /// <param name="bytes">The complete mesh data, from its first byte to its last.</param>
    /// <param name="resourcePath">Logical path reported in exceptions, if known.</param>
    /// <param name="dataOffset">Offset of <paramref name="bytes"/> in its containing file. Errors inside
    /// the inflated mesh report the offset of the compressed stream.</param>
    /// <exception cref="ArgumentOutOfRangeException">The file offset or end is outside the signed 64-bit range.</exception>
    /// <exception cref="MalformedDataException">The compressed framing is inconsistent, or the mesh is
    /// truncated, has an index outside its range, a non-finite value, an inconsistent bone hierarchy,
    /// or bytes left over.</exception>
    /// <exception cref="UnsupportedFormatException">The file is not compressed, its content is not a skinned
    /// mesh, or it uses an unobserved flag, vertex mode or a size above the parser's limits.</exception>
    public static SkinnedMesh ParseSkinned(ReadOnlySpan<byte> bytes, string? resourcePath = null, long dataOffset = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(dataOffset);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(dataOffset, long.MaxValue - bytes.Length);
        var reader = new Reader(bytes, resourcePath, dataOffset);
        if (bytes.Length > MaxSize)
            throw reader.Unsupported("Meshes larger than 16 MiB are not supported.", 0);
        uint streamSize = reader.ReadUInt32();
        if (streamSize == 0 || !IsZlibHeader(bytes))
            throw reader.Unsupported("Only compressed skinned meshes are supported.", 0);
        byte[] inflated = InflateStream(bytes, reader, streamSize);
        int trailingSize = bytes.Length - StreamOffset - (int)streamSize;
        return ReadSkinned(inflated, reader.ForInflated(inflated, StreamOffset), trailingSize);
    }

    private static SkinnedMesh ReadSkinned(ReadOnlySpan<byte> inflated, Reader reader, int trailingSize)
    {
        if (inflated.Length < 16) throw reader.Unsupported("Compressed mesh is not a skinned mesh.", 0);
        uint boneCount = reader.ReadUInt32();
        uint vertexCount = reader.ReadUInt32();
        uint weightSize = reader.ReadUInt32();
        // The fixed tag after the weight runs is the discriminator: other compressed families fail here.
        if (boneCount is 0 or > MaxBoneCount || weightSize > (uint)(reader.RemainingSize - 4) ||
            BinaryPrimitives.ReadUInt32LittleEndian(inflated[(12 + (int)weightSize)..]) != SkinnedGeometryTag)
            throw reader.Unsupported("Compressed mesh is not a skinned mesh.", 0);
        if (vertexCount == 0 || vertexCount > weightSize / 4)
            throw reader.Malformed("Skinned vertex count does not fit its bone weights.", 0);
        if (vertexCount > MaxVertexCount)
            throw reader.Unsupported($"Vertex count above {MaxVertexCount} is not supported.", 0);
        int bones = (int)boneCount, vertices = (int)vertexCount;

        var weights = new IReadOnlyList<(int, float)>[vertices];
        for (int i = 0; i < vertices; i++)
        {
            int influenceCount = reader.ReadCount(MaxInfluenceCount, 8, "Bone weight count");
            if (influenceCount == 0)
                throw reader.Unsupported("Vertices without bone weights are not supported.", 0);
            var influences = new (int, float)[influenceCount];
            for (int j = 0; j < influenceCount; j++)
            {
                int bone = ReadBoneIndex(ref reader, bones);
                float weight = reader.ReadSingle();
                if (!float.IsFinite(weight)) throw reader.Malformed("Bone weight is not finite.", 0);
                influences[j] = (bone, weight);
            }
            weights[i] = Array.AsReadOnly(influences);
        }
        if (reader.Position != 12 + (int)weightSize)
            throw reader.Malformed("Bone weight runs do not fill their stored length.", 0);

        reader.Skip(4); // The tag checked above.
        string textureName = ReadTextureName(ref reader);
        if (reader.ReadByte() != 0) throw reader.Unsupported("Unknown skinned mesh flag.", 0);
        if (reader.ReadUInt32() != vertexCount)
            throw reader.Malformed("Skinned vertex counts disagree.", 0);
        byte vertexMode = reader.ReadByte();
        if (vertexMode != 1)
            throw reader.Unsupported($"Vertex mode {vertexMode} is not supported in skinned meshes.", 0);
        Vector3 origin = reader.ReadPosition();
        if ((long)vertices * 18 > reader.RemainingSize)
            throw reader.Malformed("Skinned geometry extends past the end of the mesh.", 0);
        // Unlike static groups, positions, normals and UVs are stored as three separate arrays.
        var positions = new Vector3[vertices];
        var normals = new Vector3[vertices];
        var uvs = new Vector2[vertices];
        for (int i = 0; i < vertices; i++)
            positions[i] = origin + new Vector3(reader.ReadInt16(), reader.ReadInt16(), reader.ReadInt16()) / 10f;
        for (int i = 0; i < vertices; i++) normals[i] = DecodeNormal(reader.ReadUInt32());
        for (int i = 0; i < vertices; i++) uvs[i] = new Vector2(reader.ReadSingle(), reader.ReadSingle());
        int triangleCount = reader.ReadCount(int.MaxValue, TriangleSize, "Triangle count");
        if (triangleCount == 0) throw reader.Malformed("Skinned mesh has no triangles.", 0);
        var indices = new ushort[triangleCount * 3];
        for (int i = 0; i < indices.Length; i++) indices[i] = reader.ReadIndex(vertices);

        bool isExtended = trailingSize > 0;
        byte[] faceFlags = isExtended ? reader.Take(triangleCount).ToArray() : [];
        var boneList = new SkinnedBone[bones];
        for (int i = 0; i < bones; i++) boneList[i] = ReadBone(ref reader, i, bones, triangleCount, isExtended);
        CheckHierarchy(reader, boneList);
        SkinnedAttachment[] attachments = isExtended ? ReadAttachments(ref reader, bones) : [];
        if (reader.RemainingSize != 0)
            throw reader.Malformed("Unexpected bytes follow the skinned mesh.", 0);
        return new SkinnedMesh(textureName, Array.AsReadOnly(positions), Array.AsReadOnly(normals),
            Array.AsReadOnly(uvs), Array.AsReadOnly(indices), Array.AsReadOnly(weights), Array.AsReadOnly(boneList),
            Array.AsReadOnly(faceFlags), Array.AsReadOnly(attachments), trailingSize);
    }

    private static SkinnedBone ReadBone(ref Reader reader, int index, int boneCount, int triangleCount,
        bool isExtended)
    {
        Matrix4x4? matrix = isExtended ? ReadMatrix(ref reader) : null;
        int parent = reader.ReadInt32();
        if (parent < -1 || parent >= index)
            throw reader.Malformed("Bone parent does not precede the bone.", 0);
        var children = new int[reader.ReadCount(MaxBoneCount, 4, "Child count")];
        for (int i = 0; i < children.Length; i++)
        {
            children[i] = reader.ReadInt32();
            if (children[i] < -1 || children[i] >= boneCount)
                throw reader.Malformed("Index is outside its range.", 0);
        }
        int[] faces = [];
        if (isExtended)
        {
            faces = new int[reader.ReadCount(int.MaxValue, 4, "Bone face count")];
            for (int i = 0; i < faces.Length; i++)
            {
                uint face = reader.ReadUInt32();
                if (face >= (uint)triangleCount) throw reader.Malformed("Index is outside its range.", 0);
                faces[i] = (int)face;
            }
        }
        byte flag = reader.ReadByte();
        if (flag > 1) throw reader.Unsupported("Unknown bone box flag.", 0);
        SkinnedBoneBox? box = null;
        if (flag == 1)
        {
            ReadOnlySpan<byte> data = reader.Take(BoneBoxSize);
            var values = new float[BoneBoxSize / 4];
            for (int i = 0; i < values.Length; i++)
            {
                values[i] = BinaryPrimitives.ReadSingleLittleEndian(data[(4 * i)..]);
                if (!float.IsFinite(values[i])) throw reader.Malformed("Bone box is not finite.", 0);
            }
            box = new SkinnedBoneBox(new Vector3(values[0], values[1], values[2]),
                new Vector3(values[3], values[4], values[5]), new Vector3(values[6], values[7], values[8]),
                new Vector3(values[9], values[10], values[11]), new Vector3(values[12], values[13], values[14]));
        }
        return new SkinnedBone(parent, Array.AsReadOnly(children), Array.AsReadOnly(faces), matrix, box);
    }

    // Every filled child slot names a bone whose parent is this bone, and every bone with a parent
    // is in that parent's slots. Holds in all 161 local files.
    private static void CheckHierarchy(in Reader reader, SkinnedBone[] bones)
    {
        for (int i = 0; i < bones.Length; i++)
        {
            foreach (int child in bones[i].Children)
            {
                if (child != -1 && bones[child].Parent != i)
                    throw reader.Malformed("Bone child does not name its parent.", 0);
            }
            if (bones[i].Parent != -1 && !bones[bones[i].Parent].Children.Contains(i))
                throw reader.Malformed("Bone is missing from its parent's children.", 0);
        }
    }

    private static SkinnedAttachment[] ReadAttachments(ref Reader reader, int boneCount)
    {
        var attachments = new SkinnedAttachment[reader.ReadCount(MaxAttachmentCount, 1 + MatrixSize + 4,
            "Attachment count")];
        for (int i = 0; i < attachments.Length; i++)
        {
            ReadOnlySpan<byte> name = reader.Take(reader.ReadByte());
            if (name.IsEmpty || name.ContainsAnyExceptInRange((byte)0x20, (byte)0x7e))
                throw reader.Malformed("Attachment name is empty or not printable ASCII.", 0);
            Matrix4x4 matrix = ReadMatrix(ref reader);
            attachments[i] = new SkinnedAttachment(Encoding.ASCII.GetString(name), matrix,
                ReadBoneIndex(ref reader, boneCount));
        }
        return attachments;
    }

    private static int ReadBoneIndex(ref Reader reader, int boneCount)
    {
        uint bone = reader.ReadUInt32();
        return bone < (uint)boneCount ? (int)bone : throw reader.Malformed("Index is outside its range.", 0);
    }

    private static Matrix4x4 ReadMatrix(ref Reader reader)
    {
        ReadOnlySpan<byte> data = reader.Take(MatrixSize);
        Span<float> m = stackalloc float[16];
        for (int i = 0; i < m.Length; i++)
        {
            m[i] = BinaryPrimitives.ReadSingleLittleEndian(data[(4 * i)..]);
            if (!float.IsFinite(m[i])) throw reader.Malformed("Bone matrix is not finite.", 0);
        }
        return new Matrix4x4(m[0], m[1], m[2], m[3], m[4], m[5], m[6], m[7],
            m[8], m[9], m[10], m[11], m[12], m[13], m[14], m[15]);
    }
}
