using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using OpenPathologic.Formats.Meshes;
using static OpenPathologic.Formats.Tests.TestRunner;

namespace OpenPathologic.Formats.Tests;

/// <summary>Tests for Formats/Meshes: StaticMeshParser, using synthetic meshes.</summary>
internal static class MeshTests
{
    private const int TrailerSize = 201;

    // A made-up triangle (-1,0,0), (1,0,0), (0,2,0): no original names, geometry or texture data.
    // Optional second group of layout 0, as observed only after a textured group.
    private static byte[] Mesh(uint layout = 1, byte vertexMode = 1, ushort lastIndex = 2, float firstU = -0.25f,
        float firstX = -1f, bool hasLayer = false, ushort layerRecordIndex = 2, ushort layerTriangleIndex = 0,
        ushort auxiliaryVertexIndex = 1, bool hasSecondGroup = false, uint leadingWord = 0, byte extraDataFlag = 0,
        string textureName = "cloth.tex", uint trailerRecordCount = 0)
    {
        using var data = new MemoryStream();
        using var writer = new BinaryWriter(data, Encoding.ASCII, leaveOpen: true);
        writer.Write(leadingWord);
        writer.Write(hasSecondGroup ? 2u : 1u);
        WriteHeader(writer, 5, layout, extraDataFlag, textureName, hasLayer, layerRecordIndex, layerTriangleIndex);
        if (hasSecondGroup) WriteHeader(writer, 9, 0, 0, textureName, false, 0, 0);
        WriteGeometry(writer, layout, vertexMode, lastIndex, firstU, firstX, hasLayer, auxiliaryVertexIndex, extraDataFlag == 1);
        if (hasSecondGroup) WriteGeometry(writer, 0, 1, 2, 0, -1f, false, 0);
        writer.Write(new byte[196]);
        writer.Write(trailerRecordCount);
        writer.Write((byte)1);
        writer.Flush();
        return data.ToArray();
    }

    private static void WriteHeader(BinaryWriter writer, uint groupId, uint layout, byte extraDataFlag,
        string textureName, bool hasLayer, ushort layerRecordIndex, ushort layerTriangleIndex)
    {
        writer.Write(groupId);
        writer.Write(layout);
        if (layout is 0 or 1 or 17) writer.Write(extraDataFlag);
        if (layout == 0) writer.Write(new byte[24]);
        else
        {
            writer.Write((byte)textureName.Length);
            writer.Write(Encoding.ASCII.GetBytes(textureName));
            if (layout is not (17 or 64)) writer.Write((byte)0);
            if (layout == 5) writer.Write(new byte[16]);
        }
        writer.Write(3u);
        writer.Write(1u);
        writer.Write(new byte[76]);
        if (layout is 33 or 64) return;
        writer.Write(hasLayer ? 1u : 0u);
        if (!hasLayer) return;
        writer.Write(7u);
        writer.Write(new byte[60]);
        writer.Write(1u);
        writer.Write(4u); writer.Write(4u);
        writer.Write(1u); writer.Write((byte)7);
        writer.Write(2u); writer.Write((ushort)0x0908);
        writer.Write(3u); writer.Write(1u);
        writer.Write((ushort)0); writer.Write((ushort)1); writer.Write(layerRecordIndex);
        writer.Write(layerTriangleIndex);
        writer.Write(0u);
    }

    private static void WriteGeometry(BinaryWriter writer, uint layout, byte vertexMode, ushort lastIndex,
        float firstU, float firstX, bool hasLayer, ushort auxiliaryVertexIndex, bool hasExtra = false)
    {
        writer.Write(vertexMode);
        if (vertexMode == 1) { writer.Write(12f); writer.Write(-3f); writer.Write(8f); }
        (float X, float Y, uint Normal, float U, float V)[] vertices =
            [(firstX, 0, 0x201, firstU, 0), (1, 0, 511u << 20, 1, 0), (0, 2, 511u << 20, 0, 1)];
        foreach (var (x, y, normal, u, v) in vertices)
        {
            if (vertexMode == 1) { writer.Write((short)(x * 10)); writer.Write((short)(y * 10)); writer.Write((short)0); }
            else { writer.Write(x); writer.Write(y); writer.Write(0f); }
            if (layout != 33) writer.Write(normal);
            if (layout != 0) { writer.Write(u); writer.Write(v); }
            if (hasExtra) writer.Write(0xff112233u);
        }
        writer.Write((ushort)0); writer.Write((ushort)1); writer.Write(lastIndex);
        if (!hasLayer) return;
        foreach (ushort vertexIndex in new[] { auxiliaryVertexIndex, (ushort)0, (ushort)2 })
        {
            writer.Write(vertexIndex); writer.Write(0.5f); writer.Write(0.25f);
            if (hasExtra) writer.Write(0xff445566u);
        }
    }

    private static byte[] RawMesh(bool textured, int faces = 1)
    {
        using var data = new MemoryStream();
        using var writer = new BinaryWriter(data);
        writer.Write(3);
        for (int i = 0; i < 3; i++)
        {
            writer.Write((float)i); writer.Write(2f); writer.Write((float)(i * i));
            if (textured) { writer.Write(0.5f); writer.Write((float)i); }
        }
        writer.Write(faces);
        writer.Write((ushort)2); writer.Write((ushort)0); writer.Write((ushort)1);
        if (textured) writer.Write("leaf.tex");
        writer.Write(new byte[textured ? 36 : 61]);
        return data.ToArray();
    }

    private static byte[] BumpMesh(int records = 3, ushort last = 2)
    {
        using var data = new MemoryStream();
        using var writer = new BinaryWriter(data);
        writer.Write(0); writer.Write(1); writer.Write(4); writer.Write(3);
        writer.Write("base.tex"); writer.Write((byte)0); writer.Write("detail.bump");
        writer.Write(3); writer.Write(1); writer.Write(new byte[76]);
        writer.Write(1); writer.Write(new byte[64]); writer.Write(1);
        writer.Write(new byte[16]); writer.Write(records); writer.Write(1); writer.Write(0);
        writer.Write((byte)1); writer.Write(new byte[12]);
        for (short i = 0; i < 3; i++)
        {
            writer.Write(i); writer.Write(i); writer.Write((short)(i * i));
            writer.Write(1f); writer.Write((float)i); writer.Write(new byte[32]);
        }
        for (int i = 0; i < 3; i++) writer.Write(511);
        writer.Write((ushort)2); writer.Write((ushort)1); writer.Write((ushort)0);
        for (ushort i = 0; i < 3; i++) { writer.Write(i); writer.Write(new byte[48]); }
        writer.Write(new byte[12]);
        writer.Write((ushort)0); writer.Write((ushort)1); writer.Write(last);
        writer.Write(new byte[TrailerSize]);
        return data.ToArray();
    }

    private static byte[] WithRecords(int points = 2, int plane = 1)
    {
        using var data = new MemoryStream();
        using var writer = new BinaryWriter(data);
        writer.Write(Mesh(trailerRecordCount: 2)[..^1]);
        for (int i = 0; i < 2; i++)
        {
            writer.Write(points); writer.Write(new byte[24]);
            writer.Write(2); writer.Write(new byte[32]);
            writer.Write(1); writer.Write(0); writer.Write(1); writer.Write(0); writer.Write(plane);
            writer.Write(new byte[76]);
        }
        writer.Write((byte)1);
        return data.ToArray();
    }

    private static byte[] Terrain(int sections = 2)
    {
        using var data = new MemoryStream();
        using var writer = new BinaryWriter(data);
        writer.Write(sections);
        for (int i = 0; i < 2; i++)
        {
            writer.Write(1f); writer.Write(2f); writer.Write(3f); writer.Write(4f);
            writer.Write(Mesh(vertexMode: 0)[4..^TrailerSize]);
        }
        return data.ToArray();
    }

    private static byte[] Compact(int vertices = 3)
    {
        using var data = new MemoryStream();
        using var writer = new BinaryWriter(data);
        writer.Write(1); writer.Write(2); writer.Write(1); writer.Write((byte)0);
        writer.Write("gate.tex"); writer.Write((byte)0);
        writer.Write(vertices); writer.Write(1); writer.Write(new byte[76]);
        WriteGeometry(writer, 1, 1, 2, 0, -1, false, 0);
        writer.Write(new byte[60]);
        return data.ToArray();
    }

    private static byte[] Level(uint layout = 1, byte mode = 1, uint groupId = 0, uint triangleIndex = 0,
        ushort cornerIndex = 2, uint layerIndex = 0, uint faceIndex = 0, bool hasGeometry = true,
        byte childTag = 2, uint leafCount = 2, float leafX = -1.25f)
    {
        using var data = new MemoryStream();
        using var writer = new BinaryWriter(data, Encoding.ASCII, leaveOpen: true);
        writer.Write(leafCount);
        foreach (byte tag in new byte[] { 3, childTag })
        {
            writer.Write(tag);
            writer.Write(0f); writer.Write(1f); writer.Write(0f); writer.Write(-5f);
        }
        for (int i = 0; i < 2; i++)
        {
            writer.Write((byte)0);
            writer.Write(i);
            writer.Write(hasGeometry ? 1 : 0);
            if (hasGeometry) { writer.Write(groupId); writer.Write(triangleIndex); }
            writer.Write(2f); writer.Write((float)i); writer.Write(-3f);
            writer.Write(1); writer.Write((byte)3);
            writer.Write(1); writer.Write(17 + i);
            writer.Write(i == 0 ? 3 : 0);
            if (i != 0) continue;
            for (int j = 0; j < 3; j++)
            {
                writer.Write(leafX); writer.Write(0f); writer.Write((float)j);
                writer.Write(1f); writer.Write(0f); writer.Write((float)j);
                writer.Write(0f); writer.Write(2f); writer.Write((float)j);
            }
            writer.Write(new byte[] { 1, 5, 255 });
        }
        writer.Write(1); writer.Write(7);
        writer.Write(hasGeometry ? 1 : 0);
        if (!hasGeometry) return data.ToArray();

        writer.Write(1);
        writer.Write(layout);
        writer.Write("tile.tex");
        writer.Write(1);
        writer.Write(mode);
        if (mode == 1) { writer.Write(10f); writer.Write(5f); writer.Write(-1f); }
        for (short i = 0; i < 3; i++)
        {
            if (mode == 1) { writer.Write((short)-4); writer.Write(i); writer.Write((short)(i * i)); }
            else { writer.Write(-4f); writer.Write((float)i); writer.Write((float)(i * i)); }
            if (layout != 33) writer.Write(511);
            writer.Write(-0.25f); writer.Write((float)i);
        }
        if (layout != 33)
        {
            writer.Write(1);
            writer.Write(8); writer.Write(8);
            writer.Write(1); writer.Write((byte)5);
            writer.Write(0);
            writer.Write(1);
            foreach (ushort index in new ushort[] { 0, 1, cornerIndex })
            {
                writer.Write(index); writer.Write(new byte[16]);
            }
            writer.Write(2f);
            writer.Write(layerIndex); writer.Write(faceIndex);
        }
        return data.ToArray();
    }

    // A stored stream length, then a zlib stream from the BCL encoder.
    private static byte[] Compressed(byte[] payload, CompressionLevel level = CompressionLevel.SmallestSize,
        int sizeDelta = 0)
    {
        using var data = new MemoryStream();
        using (var zlib = new ZLibStream(data, level, leaveOpen: true)) zlib.Write(payload);
        byte[] stream = data.ToArray();
        var size = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(size, stream.Length + sizeDelta);
        return [.. size, .. stream];
    }

    private static T Reject<T>(byte[] bytes, string? resourcePath = null, long dataOffset = 0)
        where T : PathologicDataException =>
        Throws<T>(() => StaticMeshParser.Parse(bytes, resourcePath, dataOffset));

    // A made-up name table: two invented names on a 2 x 1 grid with three instances. The first
    // cell holds two instances (the second with one reference pair), the second cell one.
    private static byte[] NameTable(bool hasOrientation = false, byte firstCellFlag = 0, uint nameCount = 2,
        byte nameIndex = 1, byte referenceIndex = 0, uint instanceTotal = 3, uint colorTotal = 0, string name = "plant_a")
    {
        using var data = new MemoryStream();
        using var writer = new BinaryWriter(data, Encoding.ASCII, leaveOpen: true);
        writer.Write(nameCount);
        foreach (string value in new[] { name, "plant_b" })
        {
            writer.Write((byte)value.Length);
            writer.Write(Encoding.ASCII.GetBytes(value));
        }
        writer.Write(100f); writer.Write(-50f); // Grid origin X, Z.
        writer.Write(2); writer.Write(1); // Columns, rows.
        writer.Write(200f); writer.Write(150f); // Cell size.
        writer.Write(10f); writer.Write(2f); // Height center and half extent.
        writer.Write((byte)1); writer.Write(77u); // One reference id.
        writer.Write(1u); writer.Write(instanceTotal); writer.Write(colorTotal); writer.Write(2u);
        void Instance(byte offsetX, float height, byte offsetZ, byte index, (byte, byte)[] pairs)
        {
            writer.Write(offsetX); writer.Write(height); writer.Write(offsetZ); writer.Write(index);
            writer.Write((byte)pairs.Length);
            foreach ((byte reference, byte value) in pairs) { writer.Write(reference); writer.Write(value); }
            if (hasOrientation) { writer.Write(0.6f); writer.Write(0f); writer.Write(0f); writer.Write(0.8f); }
        }
        writer.Write((ushort)2);
        Instance(5, 8f, 7, 0, []);
        Instance(199, 12f, 0, nameIndex, [(referenceIndex, 9)]);
        writer.Write(firstCellFlag);
        if (firstCellFlag == 1) { writer.Write(0xff102030u); writer.Write(0xff405060u); }
        writer.Write((ushort)1);
        Instance(0, 10f, 149, 1, []);
        writer.Write((byte)0);
        writer.Flush();
        return data.ToArray();
    }

    private static T RejectTable<T>(byte[] bytes, long dataOffset = 0) where T : PathologicDataException =>
        Throws<T>(() => StaticMeshParser.ParseNameTable(bytes, "t.mesh", dataOffset));

    // A made-up skinned triangle with two bones: bone 0 is the root with child slots [1, -1], bone 1
    // its child. Vertex 1 is shared by both bones. Extended adds the per-face flags, per-bone matrices
    // and face lists, and one attachment; the caller appends trailing bytes after the stream.
    private static byte[] Skinned(bool extended = false, uint boneCount = 2, uint vertexCountCopy = 3,
        uint weightBone = 1, uint firstInfluenceCount = 1, float weight = 0.5f, int weightPadding = 0,
        int parent = 0, int childSlot = -1, uint face = 0, uint attachmentBone = 1, byte boxFlag = 1,
        byte vertexMode = 1, byte skinFlag = 0, ushort lastIndex = 2)
    {
        using var runs = new MemoryStream();
        using (var w = new BinaryWriter(runs, Encoding.ASCII, leaveOpen: true))
        {
            w.Write(firstInfluenceCount);
            for (uint i = 0; i < firstInfluenceCount; i++) { w.Write(0u); w.Write(1f); }
            w.Write(2u); w.Write(0u); w.Write(weight); w.Write(weightBone); w.Write(1f - weight);
            w.Write(1u); w.Write(1u); w.Write(1f);
            w.Write(new byte[weightPadding]);
        }
        using var data = new MemoryStream();
        using var writer = new BinaryWriter(data, Encoding.ASCII, leaveOpen: true);
        writer.Write(boneCount);
        writer.Write(3u);
        writer.Write((uint)runs.Length);
        writer.Write(runs.ToArray());
        writer.Write(9u);
        writer.Write((byte)9); writer.Write(Encoding.ASCII.GetBytes("skin1.tex"));
        writer.Write(skinFlag);
        writer.Write(vertexCountCopy);
        writer.Write(vertexMode);
        writer.Write(10f); writer.Write(0f); writer.Write(-5f);
        foreach ((short x, short y) in new (short, short)[] { (-10, 0), (10, 0), (0, 20) })
        { writer.Write(x); writer.Write(y); writer.Write((short)0); }
        foreach (uint normal in new uint[] { 0x201, 0x1FF00000, 0x7FC00 }) writer.Write(normal);
        foreach ((float u, float v) in new[] { (0f, 0f), (1f, 0f), (0.5f, 1f) }) { writer.Write(u); writer.Write(v); }
        writer.Write(1u);
        writer.Write((ushort)0); writer.Write((ushort)1); writer.Write(lastIndex);
        if (extended) writer.Write((byte)4);
        void Bone(int boneParent, int[] children, float y)
        {
            if (extended)
            {
                foreach (float value in new[] { 1f, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, y, 0, 1 }) writer.Write(value);
            }
            writer.Write(boneParent);
            writer.Write(children.Length);
            foreach (int child in children) writer.Write(child);
            if (extended) { writer.Write(1u); writer.Write(face); }
            writer.Write(boxFlag);
            if (boxFlag != 1) return;
            foreach (float value in new[] { 0f, y, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 1, 2, 3 }) writer.Write(value);
        }
        Bone(-1, [1, childSlot], 0);
        Bone(parent, [-1], 1.5f);
        if (extended)
        {
            writer.Write(1u);
            writer.Write((byte)5); writer.Write(Encoding.ASCII.GetBytes("flame"));
            foreach (float value in new[] { 1f, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 2, 3, 4, 1 }) writer.Write(value);
            writer.Write(attachmentBone);
        }
        writer.Flush();
        return data.ToArray();
    }

    private static T RejectSkinned<T>(byte[] bytes, long dataOffset = 0) where T : PathologicDataException =>
        Throws<T>(() => StaticMeshParser.ParseSkinned(bytes, "s.mesh", dataOffset));

    public static void Run(TestRunner runner)
    {
        runner.Test("MESH quantized positions, normals, UVs and indices", () =>
        {
            MeshGroup group = StaticMeshParser.Parse(Mesh()).Groups.Single();
            Check(group.GroupId == 5 && group.Layout == 1 && group.TextureName == "cloth.tex");
            Check(group.HasQuantizedPositions);
            Check(group.Positions.SequenceEqual([new Vector3(11, -3, 8), new Vector3(13, -3, 8), new Vector3(12, -1, 8)]));
            Check(group.Normals.SequenceEqual([new Vector3(-1, 0, 0), new Vector3(0, 0, 1), new Vector3(0, 0, 1)]));
            Check(group.UVs.SequenceEqual([new Vector2(-0.25f, 0), new Vector2(1, 0), new Vector2(0, 1)]));
            Check(group.Indices.SequenceEqual<ushort>([0, 1, 2]) && group.TriangleCount == 1);
        });
        runner.Test("MESH float positions in layout 17", () =>
        {
            MeshGroup group = StaticMeshParser.Parse(Mesh(layout: 17, vertexMode: 0)).Groups.Single();
            Check(!group.HasQuantizedPositions && group.Positions[2] == new Vector3(0, 2, 0));
            Check(group.UVs.Count == 3 && group.Normals.Count == 3);
        });
        runner.Test("MESH layout 0 group has no texture and no UVs", () =>
        {
            StaticMesh mesh = StaticMeshParser.Parse(Mesh(hasSecondGroup: true));
            MeshGroup second = mesh.Groups[1];
            Check(mesh.Groups.Count == 2 && second.GroupId == 9 && second.Layout == 0);
            Check(second.TextureName == null && second.UVs.Count == 0 && second.Normals.Count == 3);
        });
        runner.Test("MESH layout 33 stores no normals", () =>
        {
            MeshGroup group = StaticMeshParser.Parse(Mesh(layout: 33)).Groups.Single();
            Check(group.Normals.Count == 0 && group.UVs.Count == 3);
        });
        runner.Test("MESH auxiliary layer is validated and skipped", () =>
            Check(StaticMeshParser.Parse(Mesh(hasLayer: true)).Groups.Single().Positions.Count == 3));
        runner.Test("MESH non-finite UV is kept as stored", () =>
            Check(float.IsNaN(StaticMeshParser.Parse(Mesh(firstU: float.NaN)).Groups[0].UVs[0].X)));
        runner.Test("MESH truncation at every byte boundary is malformed", () =>
        {
            byte[] bytes = Mesh(hasLayer: true, hasSecondGroup: true);
            for (int length = 0; length < bytes.Length; length++)
                Reject<MalformedDataException>(bytes[..length]);
        });
        runner.Test("MESH triangle index out of range reports resource and file offset", () =>
        {
            byte[] bytes = Mesh(lastIndex: 3);
            MalformedDataException exception = Reject<MalformedDataException>(bytes, "a.mesh", 1000);
            Check(exception.ResourcePath == "a.mesh" && exception.Offset == 1000 + bytes.Length - TrailerSize - 2);
        });
        runner.Test("MESH layer record index out of range", () =>
            Reject<MalformedDataException>(Mesh(hasLayer: true, layerRecordIndex: 3)));
        runner.Test("MESH layer triangle index out of range", () =>
            Reject<MalformedDataException>(Mesh(hasLayer: true, layerTriangleIndex: 1)));
        runner.Test("MESH auxiliary vertex index out of range", () =>
            Reject<MalformedDataException>(Mesh(hasLayer: true, auxiliaryVertexIndex: 3)));
        runner.Test("MESH non-finite float position", () =>
            Reject<MalformedDataException>(Mesh(vertexMode: 0, firstX: float.PositiveInfinity)));
        runner.Test("MESH zero groups", () =>
        {
            byte[] bytes = Mesh();
            bytes[4] = 0;
            Reject<MalformedDataException>(bytes);
        });
        runner.Test("MESH group count that cannot fit", () =>
        {
            byte[] bytes = Mesh();
            bytes.AsSpan(4, 4).Fill(0xff);
            Check(Reject<MalformedDataException>(bytes).Offset == 4);
        });
        runner.Test("MESH bytes after the trailer", () => Reject<MalformedDataException>([.. Mesh(), 0]));
        runner.Test("MESH texture name outside printable ASCII", () =>
            Reject<MalformedDataException>(Mesh(textureName: "a\u0007.tex")));
        runner.Test("MESH unrecognized family is unsupported", () =>
            Check(Reject<UnsupportedFormatException>(Mesh(leadingWord: 3)).Offset == 0));
        runner.Test("MESH unknown group layout is unsupported", () =>
            Check(Reject<UnsupportedFormatException>(Mesh(layout: 65), dataOffset: 10).Offset == 10 + 12));
        runner.Test("MESH unknown vertex flag is unsupported", () =>
            Reject<UnsupportedFormatException>(Mesh(extraDataFlag: 2)));
        runner.Test("MESH unknown vertex mode is unsupported", () =>
            Reject<UnsupportedFormatException>(Mesh(vertexMode: 2)));
        runner.Test("MESH trailer records validate counts and references", () =>
        {
            Check(StaticMeshParser.Parse(WithRecords()).Groups.Single().TriangleCount == 1);
            Reject<MalformedDataException>(WithRecords()[..^2]);
            Reject<MalformedDataException>(WithRecords(points: -1));
            Reject<MalformedDataException>(WithRecords(plane: 2));
            Reject<MalformedDataException>(Mesh(trailerRecordCount: 1));
        });
        runner.Test("MESH compact group with plane-like id", () =>
        {
            MeshGroup group = StaticMeshParser.Parse(Compact()).Groups.Single();
            Check(group.GroupId == 2 && group.TextureName == "gate.tex" && group.Positions[1].X == 13);
            Reject<MalformedDataException>(Compact()[..^1]);
            Reject<MalformedDataException>(Compact(-1));
        });
        runner.Test("MESH terrain sections keep order and local ids", () =>
        {
            StaticMesh mesh = StaticMeshParser.Parse(Terrain());
            Check(mesh.Groups.Count == 2 && mesh.Groups.All(g => g.GroupId == 5 && g.TriangleCount == 1));
            Reject<MalformedDataException>(Terrain()[..^1]);
            Reject<MalformedDataException>(Terrain(-1));
        });
        foreach (bool textured in new[] { true, false })
        {
            runner.Test($"MESH raw array with texture = {textured}", () =>
            {
                MeshGroup group = StaticMeshParser.Parse(RawMesh(textured)).Groups.Single();
                Check(group.Layout == uint.MaxValue && group.Normals.Count == 0);
                Check(group.TextureName == (textured ? "leaf.tex" : null) && group.UVs.Count == (textured ? 3 : 0));
                Check(group.Positions[2] == new Vector3(2, 2, 4) && group.Indices[0] == 2);
                Reject<MalformedDataException>(RawMesh(textured)[..^1]);
                Reject<MalformedDataException>(RawMesh(textured, -1));
            });
        }
        foreach (uint layout in new uint[] { 1, 5, 64 })
        {
            runner.Test($"MESH extended header or stride for layout {layout}", () =>
            {
                byte[] bytes = Mesh(layout, extraDataFlag: layout == 1 ? (byte)1 : (byte)0, hasLayer: layout != 64);
                MeshGroup group = StaticMeshParser.Parse(bytes).Groups.Single();
                Check(group.Layout == layout && group.UVs[2].Y == 1 && group.Normals[2] == Vector3.UnitZ);
                Reject<MalformedDataException>(bytes[..^1]);
                int countOffset = layout switch { 1 => 28, 5 => 43, _ => 26 };
                bytes.AsSpan(countOffset, 4).Fill(0xff);
                Check(Reject<MalformedDataException>(bytes).Offset == countOffset);
            });
        }
        runner.Test("MESH extended stride also applies without UVs", () =>
        {
            Check(StaticMeshParser.Parse(Mesh(layout: 0, extraDataFlag: 1)).Groups.Single().UVs.Count == 0);
            Reject<MalformedDataException>(Mesh(extraDataFlag: 1, hasLayer: true, auxiliaryVertexIndex: 3));
        });
        runner.Test("MESH bump arrays and deferred layer indices", () =>
        {
            MeshGroup group = StaticMeshParser.Parse(BumpMesh()).Groups.Single();
            Check(group.Positions[2].Z == 0.4f && group.Normals[1] == Vector3.UnitX && group.UVs[2].Y == 2);
            Check(group.TextureName == "base.tex" && group.Indices[0] == 2);
            Reject<MalformedDataException>(BumpMesh()[..^TrailerSize][..^1]);
            Reject<MalformedDataException>(BumpMesh(records: 2));
            Reject<MalformedDataException>(BumpMesh(last: 3));
        });
        runner.Test("MESH texture key that is not a plain .tex name is unsupported", () =>
        {
            Reject<UnsupportedFormatException>(Mesh(textureName: "cloth.bump"));
            Reject<UnsupportedFormatException>(Mesh(textureName: "sub/cloth.tex"));
        });
        runner.Test("MESH above the size limit is unsupported", () =>
            Reject<UnsupportedFormatException>(new byte[StaticMeshParser.MaxSize + 1]));
        runner.Test("MESH negative data offset is a caller error", () =>
            Throws<ArgumentOutOfRangeException>(() => StaticMeshParser.Parse(Mesh(), null, -1)));
        runner.Test("MESH level shared triangle is emitted once in vertex order", () =>
        {
            MeshGroup group = StaticMeshParser.Parse(Level()).Groups.Single();
            Check(group.GroupId == 0 && group.Layout == 1 && group.TextureName == "tile.tex");
            Check(group.HasQuantizedPositions && group.Positions[2] == new Vector3(9.6f, 5.2f, -0.6f));
            Check(group.Normals[0] == Vector3.UnitX && group.UVs[2] == new Vector2(-0.25f, 2));
            Check(group.Indices.SequenceEqual<ushort>([0, 1, 2]));
        });
        runner.Test("MESH level float layout 33 omits normals and layers", () =>
        {
            MeshGroup group = StaticMeshParser.Parse(Level(layout: 33, mode: 0)).Groups.Single();
            Check(!group.HasQuantizedPositions && group.Positions[2] == new Vector3(-4, 2, 4));
            Check(group.Normals.Count == 0 && group.UVs.Count == 3);
        });
        runner.Test("MESH object has no collision leaves", () =>
            Check(StaticMeshParser.Parse(Mesh()).Collision.Count == 0));
        runner.Test("MESH level preserves leaf order, render references and file-space triangles", () =>
        {
            IReadOnlyList<MeshLeaf> leaves = StaticMeshParser.Parse(Level()).Collision;
            Check(leaves.Count == 2 && leaves.All(leaf => leaf.References.Single() == (0u, 0u)));
            Check(leaves[0].Center == new Vector3(2, 0, -3) && leaves[1].Center == new Vector3(2, 1, -3));
            Check(leaves[0].DataLength == 1 && leaves[0].ObjectIds.Single() == 17 && leaves[1].ObjectIds.Single() == 18);
            Check(leaves[1].Triangles.Count == 0);
            Check(leaves[0].Triangles.Select(t => t.Flag).SequenceEqual<byte>([1, 5, 255]));
            LeafTriangle second = leaves[0].Triangles[1];
            Check(second.A == new Vector3(-1.25f, 0, 1) && second.B == new Vector3(1, 0, 1)
                && second.C == new Vector3(0, 2, 1));
        });
        runner.Test("MESH level non-finite leaf coordinate reports the position offset", () =>
        {
            MalformedDataException error = Reject<MalformedDataException>(Level(leafX: float.NaN), "a.mesh", 10);
            Check(error.ResourcePath == "a.mesh" && error.Offset == 10 + 4 + 34 + 17 + 12 + 5 + 8 + 4);
        });
        runner.Test("MESH level without render groups retains independent leaf geometry", () =>
        {
            StaticMesh mesh = StaticMeshParser.Parse(Level(hasGeometry: false));
            Check(mesh.Groups.Count == 0 && mesh.Collision[0].References.Count == 0);
            Check(mesh.Collision[0].Triangles.Count == 3);
        });
        runner.Test("MESH level truncation at every boundary and trailing data", () =>
        {
            byte[] bytes = Level();
            for (int length = 0; length < bytes.Length; length++)
                Reject<MalformedDataException>(bytes[..length]);
            Reject<MalformedDataException>([.. bytes, 0]);
        });
        runner.Test("MESH level leaf count must match tree", () =>
        {
            Reject<MalformedDataException>(Level(leafCount: 1));
            Reject<MalformedDataException>(Level(leafCount: 3));
            Reject<MalformedDataException>(Level(leafCount: uint.MaxValue));
        });
        runner.Test("MESH level leaf references are checked against later geometry", () =>
        {
            Reject<MalformedDataException>(Level(groupId: 1));
            Reject<MalformedDataException>(Level(groupId: uint.MaxValue));
            MalformedDataException error = Reject<MalformedDataException>(Level(triangleIndex: 1), "b.mesh", 50);
            Check(error.ResourcePath == "b.mesh" && error.Offset == 50 + 4 + 34 + 9 + 4);
        });
        runner.Test("MESH level layer indices and paired sentinel", () =>
        {
            Reject<MalformedDataException>(Level(cornerIndex: 3));
            Reject<MalformedDataException>(Level(layerIndex: 1));
            Reject<MalformedDataException>(Level(faceIndex: 1));
            Reject<MalformedDataException>(Level(faceIndex: uint.MaxValue));
            Check(StaticMeshParser.Parse(Level(layerIndex: uint.MaxValue, faceIndex: uint.MaxValue)).Groups.Count == 1);
        });
        runner.Test("MESH level unknown plane, layout and mode are unsupported", () =>
        {
            Reject<UnsupportedFormatException>(Level(childTag: 1));
            Reject<UnsupportedFormatException>(Level(layout: 17));
            Reject<UnsupportedFormatException>(Level(mode: 2));
        });
        runner.Test("MESH unrecognized prefixes remain unsupported including a tag collision", () =>
        {
            Reject<UnsupportedFormatException>([1, 0, 0, 0, 0x78]);
            Reject<UnsupportedFormatException>([1, 0, 0, 0, 0x78, 0]);    // Check value fails.
            Reject<UnsupportedFormatException>([1, 0, 0, 0, 0x78, 0xbb]); // Preset dictionary.
            Reject<UnsupportedFormatException>([3, 0, 0, 0, .. new byte[60]]);
            Reject<UnsupportedFormatException>([1, 0, 0, 0, 2, 0, 0, 0, 1, .. new byte[20]]);
        });
        foreach (CompressionLevel level in new[] { CompressionLevel.SmallestSize, CompressionLevel.Fastest })
        {
            runner.Test($"MESH compressed with {level} parses like the inflated mesh", () =>
            {
                byte[] payload = Mesh(hasLayer: true, hasSecondGroup: true);
                StaticMesh expected = StaticMeshParser.Parse(payload);
                StaticMesh mesh = StaticMeshParser.Parse(Compressed(payload, level));
                Check(mesh.Groups.Count == 2 && mesh.Collision.Count == 0);
                for (int i = 0; i < 2; i++)
                {
                    MeshGroup a = mesh.Groups[i], b = expected.Groups[i];
                    Check(a.GroupId == b.GroupId && a.Layout == b.Layout && a.TextureName == b.TextureName);
                    Check(a.Positions.SequenceEqual(b.Positions) && a.Normals.SequenceEqual(b.Normals));
                    Check(a.UVs.SequenceEqual(b.UVs) && a.Indices.SequenceEqual(b.Indices));
                }
            });
        }
        runner.Test("MESH compressed level keeps its collision leaves", () =>
            Check(StaticMeshParser.Parse(Compressed(Level())).Collision.Count == 2));
        runner.Test("MESH compressed truncation is malformed at every boundary", () =>
        {
            byte[] bytes = Compressed(Mesh());
            for (int length = 6; length < bytes.Length; length++)
                Reject<MalformedDataException>(bytes[..length]);
            // Shortened streams whose stored length matches what remains.
            for (int cut = 1; cut < bytes.Length - 4 - 8; cut++)
            {
                byte[] shortened = bytes[..^cut];
                BinaryPrimitives.WriteInt32LittleEndian(shortened, shortened.Length - 4);
                Reject<MalformedDataException>(shortened);
            }
        });
        runner.Test("MESH compressed stream length that does not match the stream", () =>
        {
            byte[] payload = Mesh();
            byte[] bytes = Compressed(payload, sizeDelta: -1);
            // The checksum is expected in the last four bytes inside the stored length.
            Check(Reject<MalformedDataException>(bytes, "c.mesh", 100).Offset == 100 + bytes.Length - 1 - 4);
            Reject<MalformedDataException>(Compressed(payload, sizeDelta: 1));
            Reject<MalformedDataException>([.. Compressed(payload, sizeDelta: 1), 0]);
            Check(Reject<MalformedDataException>(Compressed(payload, sizeDelta: -1_000_000)).Offset == 0);
            Reject<MalformedDataException>([.. Compressed(payload), 0]);
        });
        runner.Test("MESH corrupt compressed stream is malformed", () =>
        {
            byte[] bytes = Compressed(Mesh());
            bytes[^2] ^= 1; // Checksum.
            Reject<MalformedDataException>(bytes);
            bytes = Compressed(Mesh());
            bytes[6] = 0xff; // Reserved deflate block type.
            Reject<MalformedDataException>(bytes);
        });
        runner.Test("MESH decompression bomb is rejected by the ratio and size limits", () =>
        {
            byte[] bomb = Compressed(new byte[StaticMeshParser.MaxCompressionRatio * 1024]);
            Check(Reject<UnsupportedFormatException>(bomb, "z.mesh", 8).Offset == 8 + 4);
            // Below the ratio limit, so only the size limit applies.
            var sparse = new byte[StaticMeshParser.MaxSize + 1];
            for (int i = 0; i < sparse.Length; i += 16) sparse[i] = (byte)((i * 2654435761L >> 24) & 0xff);
            byte[] large = Compressed(sparse, CompressionLevel.Fastest);
            Check((long)(large.Length - 4) * StaticMeshParser.MaxCompressionRatio > StaticMeshParser.MaxSize);
            Reject<UnsupportedFormatException>(large);
        });
        runner.Test("MESH compressed content errors report the stream offset", () =>
        {
            Check(Reject<MalformedDataException>(Compressed(Mesh(lastIndex: 3)), "d.mesh", 30).Offset == 30 + 4);
            UnsupportedFormatException error = Reject<UnsupportedFormatException>(Compressed(Mesh(leadingWord: 3)), null, 30);
            Check(error.Offset == 30 + 4 && error.Message == "Unrecognized compressed mesh family.");
            Reject<UnsupportedFormatException>(Compressed(Compressed(Mesh())));
        });

        runner.Test("MESH name table names, grid, placements and references", () =>
        {
            MeshNameTable table = StaticMeshParser.ParseNameTable(Compressed(NameTable()));
            Check(table.MeshNames.SequenceEqual(["plant_a", "plant_b"]));
            Check(table.GridOrigin == new Vector2(100, -50) && table.ColumnCount == 2 && table.RowCount == 1);
            Check(table.CellSize == new Vector2(200, 150) && table.HeightCenter == 10 && table.HeightHalfExtent == 2);
            Check(table.ReferenceIds.SequenceEqual([77u]));
            Check(table.Instances.Select(i => i.Position).SequenceEqual(
                [new Vector3(105, 8, -43), new Vector3(299, 12, -50), new Vector3(300, 10, 99)]));
            Check(table.Instances.Select(i => i.NameIndex).SequenceEqual([0, 1, 1]));
            Check(table.Instances[0].References.Count == 0 && table.Instances[1].References.Single() == (0, 9));
            Check(table.Instances.All(i => i.Orientation is null && i.Color is null));
        });
        runner.Test("MESH name table orientation and colour variants", () =>
        {
            MeshNameTable oriented = StaticMeshParser.ParseNameTable(Compressed(NameTable(hasOrientation: true)));
            Check(oriented.Instances.All(i => i.Orientation == new Vector4(0.6f, 0, 0, 0.8f)));
            Check(oriented.Instances[2].Position == new Vector3(300, 10, 99));
            MeshNameTable colored = StaticMeshParser.ParseNameTable(
                Compressed(NameTable(firstCellFlag: 1, colorTotal: 2), CompressionLevel.Fastest));
            Check(colored.Instances.Select(i => i.Color).SequenceEqual([0xff102030u, 0xff405060u, null]));
            Check(colored.Instances[1].References.Single() == (0, 9));
        });
        runner.Test("MESH name tables stay unsupported as static meshes", () =>
        {
            UnsupportedFormatException error = Reject<UnsupportedFormatException>(Compressed(NameTable()));
            Check(error.Message == "Unrecognized compressed mesh family.");
            RejectTable<UnsupportedFormatException>(NameTable());
            RejectTable<UnsupportedFormatException>(Compressed(Mesh()));
            RejectTable<UnsupportedFormatException>(Compressed(Mesh(leadingWord: 3)));
            RejectTable<UnsupportedFormatException>(Compressed(NameTable(nameCount: 0)));
            RejectTable<UnsupportedFormatException>(Compressed(NameTable(nameCount: 300)));
            // A third name would start at the grid origin, whose first byte is 0: not a name table.
            RejectTable<UnsupportedFormatException>(Compressed(NameTable(nameCount: 3)));
            RejectTable<UnsupportedFormatException>(Compressed(NameTable(name: "dir/plant")));
            RejectTable<UnsupportedFormatException>(Compressed(NameTable(name: "pl\u0001nt")));
            RejectTable<UnsupportedFormatException>(Compressed(NameTable(firstCellFlag: 2)));
        });
        runner.Test("MESH name table truncation is malformed at every length", () =>
        {
            for (int variant = 0; variant < 2; variant++)
            {
                byte[] payload = NameTable(hasOrientation: variant == 1, firstCellFlag: 1, colorTotal: 2);
                // From one byte: the BCL encoder may write nothing for an empty payload.
                for (int length = 1; length < payload.Length; length++)
                    RejectTable<MalformedDataException>(Compressed(payload[..length]));
            }
            byte[] bytes = Compressed(NameTable());
            for (int length = 6; length < bytes.Length; length++)
                RejectTable<MalformedDataException>(bytes[..length]);
        });
        runner.Test("MESH name table bad counts and indices are malformed", () =>
        {
            RejectTable<MalformedDataException>(Compressed(NameTable(instanceTotal: 2)));
            RejectTable<MalformedDataException>(Compressed(NameTable(instanceTotal: 4)));
            RejectTable<MalformedDataException>(Compressed(NameTable(colorTotal: 2)));
            RejectTable<MalformedDataException>(Compressed(NameTable(firstCellFlag: 1)));
            RejectTable<MalformedDataException>(Compressed(NameTable(nameIndex: 2)));
            RejectTable<MalformedDataException>(Compressed(NameTable(referenceIndex: 1)));
            RejectTable<MalformedDataException>(Compressed([.. NameTable(), 0]));
            RejectTable<MalformedDataException>([.. Compressed(NameTable()), 0]);
            Check(RejectTable<MalformedDataException>(Compressed(NameTable(nameIndex: 2)), 30).Offset == 30 + 4);
        });
        runner.Test("MESH skinned bind pose, weights and bones", () =>
        {
            SkinnedMesh mesh = StaticMeshParser.ParseSkinned(Compressed(Skinned()));
            Check(mesh.TextureName == "skin1.tex" && mesh.TriangleCount == 1 && mesh.TrailingDataLength == 0);
            Check(mesh.Positions.SequenceEqual([new Vector3(9, 0, -5), new Vector3(11, 0, -5), new Vector3(10, 2, -5)]));
            Check(mesh.Normals.SequenceEqual([new Vector3(-1, 0, 0), new Vector3(0, 0, 1), new Vector3(0, 1, 0)]));
            Check(mesh.UVs.SequenceEqual([new Vector2(0, 0), new Vector2(1, 0), new Vector2(0.5f, 1)]));
            Check(mesh.Indices.SequenceEqual<ushort>([0, 1, 2]));
            Check(mesh.Weights[0].SequenceEqual([(0, 1f)]) && mesh.Weights[1].SequenceEqual([(0, 0.5f), (1, 0.5f)]));
            Check(mesh.Bones.Select(b => b.Parent).SequenceEqual([-1, 0]));
            Check(mesh.Bones[0].Children.SequenceEqual([1, -1]) && mesh.Bones[1].Children.SequenceEqual([-1]));
            Check(mesh.Bones.All(b => b.Matrix is null && b.Faces.Count == 0));
            Check(mesh.Bones[1].Box == new SkinnedBoneBox(new Vector3(0, 1.5f, 0), Vector3.UnitX, Vector3.UnitY,
                Vector3.UnitZ, new Vector3(1, 2, 3)));
            Check(mesh.FaceFlags.Count == 0 && mesh.Attachments.Count == 0);
            Check(StaticMeshParser.ParseSkinned(Compressed(Skinned(boxFlag: 0))).Bones.All(b => b.Box is null));
        });
        runner.Test("MESH skinned extended variant with trailing data", () =>
        {
            SkinnedMesh mesh = StaticMeshParser.ParseSkinned([.. Compressed(Skinned(extended: true)), 2, 0, 0, 0]);
            Check(mesh.TrailingDataLength == 4 && mesh.FaceFlags.SequenceEqual<byte>([4]));
            Check(mesh.Bones[1].Matrix is { } matrix && matrix.Translation == new Vector3(0, 1.5f, 0));
            Check(mesh.Bones.All(b => b.Faces.SequenceEqual([0])));
            SkinnedAttachment attachment = mesh.Attachments.Single();
            Check(attachment.Name == "flame" && attachment.Bone == 1 && attachment.Matrix.Translation == new Vector3(2, 3, 4));
            // Without trailing bytes the extended records do not fit the plain layout.
            RejectSkinned<MalformedDataException>(Compressed(Skinned(extended: true)));
            RejectSkinned<MalformedDataException>([.. Compressed(Skinned()), 0]);
        });
        runner.Test("MESH skinned meshes stay unsupported as static meshes and name tables", () =>
        {
            Check(Reject<UnsupportedFormatException>(Compressed(Skinned())).Message == "Unrecognized compressed mesh family.");
            RejectTable<UnsupportedFormatException>(Compressed(Skinned()));
            RejectSkinned<UnsupportedFormatException>(Skinned());
            RejectSkinned<UnsupportedFormatException>(Compressed(Mesh()));
            RejectSkinned<UnsupportedFormatException>(Compressed(NameTable()));
            RejectSkinned<UnsupportedFormatException>(Compressed(Skinned(boneCount: 0)));
            RejectSkinned<UnsupportedFormatException>(Compressed(Skinned(boneCount: 300)));
            RejectSkinned<UnsupportedFormatException>(Compressed(Skinned(firstInfluenceCount: 0)));
            RejectSkinned<UnsupportedFormatException>(Compressed(Skinned(firstInfluenceCount: 17)));
            RejectSkinned<UnsupportedFormatException>(Compressed(Skinned(boxFlag: 2)));
            RejectSkinned<UnsupportedFormatException>(Compressed(Skinned(vertexMode: 0)));
            RejectSkinned<UnsupportedFormatException>(Compressed(Skinned(skinFlag: 1)));
        });
        runner.Test("MESH skinned truncation is malformed after its tag", () =>
        {
            for (int variant = 0; variant < 2; variant++)
            {
                byte[] payload = Skinned(extended: variant == 1);
                int tagEnd = 12 + BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(8)) + 4;
                byte[] trailing = variant == 1 ? [0] : [];
                for (int length = 1; length < payload.Length; length++)
                {
                    byte[] bytes = [.. Compressed(payload[..length]), .. trailing];
                    if (length < tagEnd) RejectSkinned<UnsupportedFormatException>(bytes);
                    else RejectSkinned<MalformedDataException>(bytes);
                }
            }
            byte[] file = Compressed(Skinned());
            for (int length = 6; length < file.Length; length++) RejectSkinned<MalformedDataException>(file[..length]);
        });
        runner.Test("MESH skinned bad counts and indices are malformed", () =>
        {
            RejectSkinned<MalformedDataException>(Compressed(Skinned(vertexCountCopy: 4)));
            RejectSkinned<MalformedDataException>(Compressed(Skinned(weightPadding: 4)));
            RejectSkinned<MalformedDataException>(Compressed(Skinned(weightBone: 2)));
            RejectSkinned<MalformedDataException>(Compressed(Skinned(weight: float.NaN)));
            RejectSkinned<MalformedDataException>(Compressed(Skinned(lastIndex: 3)));
            RejectSkinned<MalformedDataException>(Compressed(Skinned(parent: 1)));
            RejectSkinned<MalformedDataException>(Compressed(Skinned(parent: -2)));
            RejectSkinned<MalformedDataException>(Compressed(Skinned(childSlot: 0)));
            RejectSkinned<MalformedDataException>(Compressed(Skinned(childSlot: 2)));
            RejectSkinned<MalformedDataException>(Compressed(Skinned(parent: -1)));
            RejectSkinned<MalformedDataException>([.. Compressed(Skinned(extended: true, face: 1)), 0]);
            RejectSkinned<MalformedDataException>([.. Compressed(Skinned(extended: true, attachmentBone: 2)), 0]);
            RejectSkinned<MalformedDataException>(Compressed([.. Skinned(), 0]));
            Check(RejectSkinned<MalformedDataException>(Compressed(Skinned(weightBone: 2)), 30).Offset == 30 + 4);
        });
    }
}
