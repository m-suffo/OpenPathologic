using System.Numerics;

namespace OpenPathologic.Formats.Meshes;

public static partial class StaticMeshParser
{
    // A leaf has at least a tag,
    // an ordinal, four counts and a center. The largest observed tree has 537 leaves.
    private const int MinLeafSize = 33;
    private const int MaxLeafCount = 65536;
    private const int LevelLayerFaceSize = 3 * (2 + 16);
    private const int LeafTriangleSize = 3 * 12 + 1;

    private static MeshLeaf[] ReadLevelTree(ref Reader reader, uint leafCount, (uint TriangleIndex, int Offset)[] maxima)
    {
        // Other families also start with counts. In particular an object group id can
        // start with 02, so require a unit plane normal as well as the first tag.
        int pendingCount = 1;
        int leafIndex = 0;
        MeshLeaf[] leaves = [];
        while (pendingCount > 0)
        {
            int nodeOffset = reader.Position;
            byte tag = reader.ReadByte();
            pendingCount--;
            if (nodeOffset == 4 && tag is not (2 or 3))
                throw reader.Unsupported(UnrecognizedFamilyMessage(reader), 0);
            if (tag == 0)
            {
                if (leafIndex >= leafCount || reader.ReadUInt32() != leafIndex)
                    throw reader.Malformed("Level leaf ordinal is inconsistent.", nodeOffset + 1);
                leaves[leafIndex++] = ReadLeaf(ref reader, maxima);
                continue;
            }
            if (tag is not (2 or 3))
                throw reader.Unsupported($"Level plane tag {tag} is not supported.", nodeOffset);
            var normal = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            float length = normal.Length();
            if (!float.IsFinite(length) || MathF.Abs(length - 1) > 0.001f)
            {
                if (nodeOffset == 4)
                    throw reader.Unsupported(UnrecognizedFamilyMessage(reader), 0);
                throw reader.Malformed("Level plane normal is invalid.", nodeOffset + 1);
            }
            if (!float.IsFinite(reader.ReadSingle()))
                throw reader.Malformed("Level plane distance is not finite.", nodeOffset + 13);
            if (nodeOffset == 4)
            {
                if (leafCount > reader.RemainingSize / MinLeafSize)
                    throw reader.Malformed("Leaf count exceeds the remaining data.", 0);
                if (leafCount > MaxLeafCount)
                    throw reader.Unsupported("Level has too many leaves.", 0);
                leaves = new MeshLeaf[leafCount];
            }
            // Preorder traversal without recursion, including long chains of single children.
            pendingCount += tag == 3 ? 2 : 1;
        }
        if (leafIndex != leafCount)
            throw reader.Malformed("Level leaf count is inconsistent.", 0);
        return leaves;
    }

    private static StaticMesh ReadLevel(ref Reader reader, uint leafCount)
    {
        var maxima = new (uint TriangleIndex, int Offset)[MaxGroupCount];
        MeshLeaf[] leaves = ReadLevelTree(ref reader, leafCount, maxima);
        int blockCount = reader.ReadCount(MaxBlockCount, 4, "Level block count");
        reader.Skip(blockCount * 4);
        int groupCount = reader.ReadCount(MaxGroupCount, 14, "Level group count");
        var groups = new MeshGroup[groupCount];
        for (int i = 0; i < groups.Length; i++)
        {
            uint firstCount = reader.ReadUInt32();
            uint layout = reader.ReadUInt32();
            if (layout is not (1 or 33))
                throw reader.Unsupported($"Level group layout {layout} is not supported.", reader.Position - 4);
            string textureName = ReadTextureName(ref reader);
            int triangleCount = reader.ReadCount(MaxVertexCount / 3, layout == 33 ? 42 : 54, "Level triangle count");
            if (firstCount == 0 || firstCount > triangleCount)
                throw reader.Malformed("Level triangle counts are inconsistent.", reader.Position - 4);
            var header = new GroupHeader((uint)i, layout, textureName, triangleCount * 3, triangleCount, 0);
            groups[i] = ReadGroupGeometry(ref reader, header, hasStoredIndices: false);
            if (layout == 33) continue;
            for (int block = 0; block < blockCount; block++)
                ReadLevelLayers(ref reader, triangleCount);
        }
        for (int i = 0; i < maxima.Length; i++)
        {
            var (triangleIndex, offset) = maxima[i];
            if (offset != 0 && (i >= groupCount || triangleIndex >= groups[i].TriangleCount))
                throw reader.Malformed("Leaf refers to a missing group or triangle.", i >= groupCount ? offset : offset + 4);
        }
        if (reader.RemainingSize != 0)
            throw reader.Malformed("Unexpected bytes follow the level groups.", reader.Position);
        return new StaticMesh(Array.AsReadOnly(groups)) { Collision = Array.AsReadOnly(leaves) };
    }

    private static MeshLeaf ReadLeaf(ref Reader reader, (uint TriangleIndex, int Offset)[] maxima)
    {
        // Geometry comes later. The largest triangle index per group suffices for bounds checks.
        int referenceCount = reader.ReadCount(MaxSize / 8, 8, "Leaf reference count");
        var references = new (uint GroupId, uint TriangleIndex)[referenceCount];
        for (int i = 0; i < referenceCount; i++)
        {
            uint groupId = reader.ReadUInt32();
            uint triangleIndex = reader.ReadUInt32();
            if (groupId >= MaxGroupCount)
                throw reader.Malformed("Leaf reference is out of range.", reader.Position - 8);
            references[i] = (groupId, triangleIndex);
            if (maxima[groupId].Offset == 0 || triangleIndex > maxima[groupId].TriangleIndex)
                maxima[groupId] = (triangleIndex, reader.Position - 8);
        }
        Vector3 center = reader.ReadPosition();
        int dataLength = reader.ReadCount(MaxSize, 1, "Leaf data length");
        reader.Skip(dataLength);
        int objectCount = reader.ReadCount(MaxSize / 4, 4, "Leaf object count");
        var objectIds = new uint[objectCount];
        for (int i = 0; i < objectCount; i++) objectIds[i] = reader.ReadUInt32();
        int triangleCount = reader.ReadCount(MaxSize / LeafTriangleSize, LeafTriangleSize, "Leaf triangle count");
        // The flags follow the entire position array. Walk both spans in step.
        Reader positions = reader;
        reader.Skip(triangleCount * (LeafTriangleSize - 1));
        var triangles = new LeafTriangle[triangleCount];
        for (int i = 0; i < triangleCount; i++)
            triangles[i] = new LeafTriangle(positions.ReadPosition(), positions.ReadPosition(), positions.ReadPosition(),
                reader.ReadByte());
        return new MeshLeaf(Array.AsReadOnly(references), center, dataLength, Array.AsReadOnly(objectIds),
            Array.AsReadOnly(triangles));
    }

    private static void ReadLevelLayers(ref Reader reader, int triangleCount)
    {
        int layerCount = reader.ReadCount(MaxLayerCount, 24, "Level layer count");
        if (layerCount == 0) return;
        Span<int> faceCounts = stackalloc int[layerCount];
        for (int i = 0; i < layerCount; i++)
        {
            reader.Skip(LayerHeaderSize);
            reader.Skip(reader.ReadCount(int.MaxValue, 1, "Blob length"));
            reader.Skip(reader.ReadCount(int.MaxValue, 1, "Blob length"));
            int faceCount = reader.ReadCount(int.MaxValue, LevelLayerFaceSize, "Level layer face count");
            faceCounts[i] = faceCount;
            for (int vertex = 0; vertex < faceCount * 3; vertex++)
            {
                reader.ReadIndex(triangleCount * 3);
                reader.Skip(16); // Primary UV and a second coordinate pair.
            }
            reader.Skip(LayerFooterSize);
        }
        for (int i = 0; i < triangleCount; i++)
        {
            uint layerIndex = reader.ReadUInt32();
            uint faceIndex = reader.ReadUInt32();
            if (layerIndex == uint.MaxValue && faceIndex == uint.MaxValue) continue;
            if (layerIndex >= layerCount || faceIndex >= faceCounts[(int)layerIndex])
                throw reader.Malformed("Level layer mapping is out of range.", reader.Position - 8);
        }
    }
}
