using System.Numerics;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Meshes;
using OpenPathologic.Formats.Vfs;

namespace OpenPathologic.Cli;

// Measurements over parsed meshes. They describe the data; none of them rejects a mesh.
internal sealed class MeshAudit
{
    public int MeshCount { get; private set; }
    // Files that StaticMeshParser.Parse or StaticMeshParser.ParseSkinned read successfully.
    public int AcceptedCount => StaticCount + SkinnedCount;
    // Static meshes only; skinned meshes are counted in SkinnedCount.
    public int StaticCount { get; private set; }
    // Files that are not meshes but are a known format (name tables), with the reason for each category.
    // They are not accepted; they are the only non-accepted files that do not fail the audit.
    public int KnownNonMeshCount => NameTableCount;
    public SortedDictionary<string, int> KnownNonMeshReasons => KnownNonMeshCount == 0 ? [] : new(StringComparer.Ordinal)
    {
        ["name table: lists mesh instances by name, holds no geometry"] = NameTableCount
    };
    // Every file is accepted or in a known non-mesh category, and no static or skinned texture is missing.
    public bool Passed => MeshCount > 0 && AcceptedCount + KnownNonMeshCount == MeshCount && MissingTextureCount == 0
        && SkinnedMissingTextureCount == 0;
    public int UnsupportedCount { get; private set; }
    public int MalformedCount { get; private set; }
    public long GroupCount { get; private set; }
    public long QuantizedGroupCount { get; private set; }
    public long VertexCount { get; private set; }
    public long TriangleCount { get; private set; }
    public long DegenerateTriangleCount { get; private set; }
    public long UVCount { get; private set; }
    public long UVOutsideUnitSquareCount { get; private set; }
    public long NonFiniteUVCount { get; private set; }
    public long NormalCount { get; private set; }
    public long NearUnitNormalCount { get; private set; }
    // Triangles with nonzero area and a nonzero sum of vertex normals.
    public long TestableTriangleCount { get; private set; }
    // Testable triangles whose (b - a) x (c - a) points the same way as that sum.
    public long AlignedTriangleCount { get; private set; }
    public int TextureNameCount { get; private set; }
    public int MissingTextureCount { get; private set; }
    public SortedDictionary<string, int> LayoutCounts { get; } = new(StringComparer.Ordinal);
    public SortedDictionary<string, int> ErrorCounts { get; } = new(StringComparer.Ordinal);
    // First logical path per error message, to keep one local example of each category.
    public SortedDictionary<string, string> ErrorExamples { get; } = new(StringComparer.Ordinal);
    // Compressed name tables, which StaticMeshParser.Parse leaves unsupported. They are counted
    // here instead of in UnsupportedCount, and are not part of AcceptedCount (see KnownNonMeshCount).
    public int NameTableCount { get; private set; }
    public long NameTableInstanceCount { get; private set; }
    public long NameTableReferenceCount { get; private set; }
    public long NameTableOrientationCount { get; private set; }
    public long NameTableColorCount { get; private set; }
    // Instances per referenced name, and names with no name + ".mesh" entry in Geometries.vfs.
    public SortedDictionary<string, long> NameTableInstanceCounts { get; } = new(StringComparer.Ordinal);
    public int NameTableMissingMeshCount { get; private set; }
    public float[]? NameTableMinPosition { get; private set; }
    public float[]? NameTableMaxPosition { get; private set; }
    // Compressed skinned meshes in their bind pose, which StaticMeshParser.Parse leaves unsupported.
    // Counted here instead of in UnsupportedCount; they are part of AcceptedCount.
    public int SkinnedCount { get; private set; }
    public int SkinnedExtendedCount { get; private set; }
    public long SkinnedTrailingDataSize { get; private set; }
    public long SkinnedVertexCount { get; private set; }
    public long SkinnedTriangleCount { get; private set; }
    public long SkinnedNearUnitNormalCount { get; private set; }
    public long SkinnedInfluenceCount { get; private set; }
    public int SkinnedMaxInfluenceCount { get; private set; }
    // Vertices whose stored weights sum to 1 within 0.001.
    public long SkinnedUnitWeightVertexCount { get; private set; }
    public long SkinnedBoneCount { get; private set; }
    public int SkinnedMinBoneCount { get; private set; }
    public int SkinnedMaxBoneCount { get; private set; }
    public long SkinnedBoneBoxCount { get; private set; }
    public long SkinnedBoneMatrixCount { get; private set; }
    public long SkinnedAttachmentCount { get; private set; }
    public int SkinnedTextureNameCount { get; private set; }
    public int SkinnedMissingTextureCount { get; private set; }
    // Vertical extent (max Y - min Y) of the smallest and largest skinned mesh, in file units.
    public float? SkinnedMinHeight { get; private set; }
    public float? SkinnedMaxHeight { get; private set; }

    // Reads only the data directory's Geometries.vfs and Textures.vfs. With readSelection, stdin
    // supplies logical geometry keys, one per line; they are looked up, never used as OS paths.
    internal static MeshAudit Scan(string dataDirectory, bool useCp1251, bool readSelection)
    {
        using var geometries = VfsArchive.Open(Path.Combine(dataDirectory, "Geometries.vfs"), useCp1251);
        using var textures = VfsArchive.Open(Path.Combine(dataDirectory, "Textures.vfs"), useCp1251);
        var result = new MeshAudit();
        var textureNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var tableMeshNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var skinnedTextureNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        IEnumerable<VfsEntry> entries = readSelection ? ReadSelection(geometries)
            : geometries.Entries.Where(e => e.Path.EndsWith(".mesh", StringComparison.OrdinalIgnoreCase));
        foreach (VfsEntry entry in entries)
        {
            result.MeshCount++;
            byte[]? bytes = null;
            try
            {
                bytes = ReadBytes(geometries, entry);
                StaticMesh mesh = StaticMeshParser.Parse(bytes, entry.Path, entry.Offset);
                result.StaticCount++;
                result.Measure(mesh);
                textureNames.UnionWith(mesh.Groups.Select(g => g.TextureName).OfType<string>());
            }
            catch (PathologicDataException staticError)
            {
                PathologicDataException exception = staticError;
                if (staticError is UnsupportedFormatException && bytes is not null)
                {
                    try
                    {
                        MeshNameTable table = StaticMeshParser.ParseNameTable(bytes, entry.Path, entry.Offset);
                        result.MeasureNameTable(table);
                        tableMeshNames.UnionWith(table.MeshNames);
                        continue;
                    }
                    catch (UnsupportedFormatException)
                    {
                        // Not a name table either: report the static reason.
                    }
                    catch (MalformedDataException tableError)
                    {
                        exception = tableError;
                    }
                    if (exception is UnsupportedFormatException)
                    {
                        try
                        {
                            SkinnedMesh skinned = StaticMeshParser.ParseSkinned(bytes, entry.Path, entry.Offset);
                            result.MeasureSkinned(skinned);
                            skinnedTextureNames.Add(skinned.TextureName);
                            continue;
                        }
                        catch (UnsupportedFormatException)
                        {
                            // Not skinned either: report the static reason.
                        }
                        catch (MalformedDataException skinnedError)
                        {
                            exception = skinnedError;
                        }
                    }
                }
                if (exception is UnsupportedFormatException) result.UnsupportedCount++;
                else result.MalformedCount++;
                string reason = $"{exception.GetType().Name}: {exception.Message}";
                result.ErrorCounts[reason] = result.ErrorCounts.GetValueOrDefault(reason) + 1;
                result.ErrorExamples.TryAdd(reason, entry.Path);
            }
        }
        var meshPaths = new HashSet<string>(geometries.Entries.Select(e => e.Path), StringComparer.OrdinalIgnoreCase);
        result.NameTableMissingMeshCount = tableMeshNames.Count(name => !meshPaths.Contains(name + ".mesh"));
        result.SkinnedTextureNameCount = skinnedTextureNames.Count;
        skinnedTextureNames.ExceptWith(textures.Entries.Select(e => e.Path));
        result.SkinnedMissingTextureCount = skinnedTextureNames.Count;
        result.TextureNameCount = textureNames.Count;
        textureNames.ExceptWith(textures.Entries.Select(e => e.Path));
        result.MissingTextureCount = textureNames.Count;
        return result;
    }

    // Reads at most one byte past the parser's limit, so an oversized entry is reported by the parser.
    internal static StaticMesh Read(VfsArchive archive, VfsEntry entry) =>
        StaticMeshParser.Parse(ReadBytes(archive, entry), entry.Path, entry.Offset);

    internal static SkinnedMesh ReadSkinned(VfsArchive archive, VfsEntry entry) =>
        StaticMeshParser.ParseSkinned(ReadBytes(archive, entry), entry.Path, entry.Offset);

    // A summary for checks of units and up axis: counts, bounds in file units and the bone tree.
    internal static object DescribeSkinned(SkinnedMesh mesh)
    {
        Vector3 low = mesh.Positions[0], high = low;
        foreach (Vector3 position in mesh.Positions)
        {
            low = Vector3.Min(low, position);
            high = Vector3.Max(high, position);
        }
        return new
        {
            mesh.TextureName,
            VertexCount = mesh.Positions.Count,
            mesh.TriangleCount,
            BoneCount = mesh.Bones.Count,
            BoneBoxCount = mesh.Bones.Count(b => b.Box is not null),
            BoneMatrixCount = mesh.Bones.Count(b => b.Matrix is not null),
            MaxInfluenceCount = mesh.Weights.Max(w => w.Count),
            Min = new[] { low.X, low.Y, low.Z },
            Max = new[] { high.X, high.Y, high.Z },
            Parents = mesh.Bones.Select(b => b.Parent),
            BoneTranslations = mesh.Bones.Select(b => b.Matrix is { } m ? new[] { m.M41, m.M42, m.M43 } : null),
            Attachments = mesh.Attachments.Select(a => new { a.Name, a.Bone }),
            mesh.TrailingDataLength
        };
    }

    private static byte[] ReadBytes(VfsArchive archive, VfsEntry entry)
    {
        byte[] bytes = new byte[Math.Min(entry.Size, StaticMeshParser.MaxSize + 1L)];
        archive.ReadPrefix(entry.Path, bytes);
        return bytes;
    }

    // Plain arrays for JSON: System.Text.Json does not serialize Vector2 and Vector3 fields.
    internal static object Describe(StaticMesh mesh) => mesh.Groups.Select(g => new
    {
        g.GroupId,
        g.Layout,
        g.TextureName,
        g.HasQuantizedPositions,
        Positions = g.Positions.Select(p => new[] { p.X, p.Y, p.Z }),
        Normals = g.Normals.Select(n => new[] { n.X, n.Y, n.Z }),
        UVs = g.UVs.Select(uv => new[] { uv.X, uv.Y }),
        g.Indices
    });

    internal static object DescribeWithCollision(StaticMesh mesh) => new
    {
        Groups = Describe(mesh),
        Collision = mesh.Collision.Select(leaf => new
        {
            References = leaf.References.Select(r => new[] { r.GroupId, r.TriangleIndex }),
            Center = new[] { leaf.Center.X, leaf.Center.Y, leaf.Center.Z },
            leaf.DataLength,
            leaf.ObjectIds,
            Triangles = leaf.Triangles.Select(t => new
            {
                A = new[] { t.A.X, t.A.Y, t.A.Z },
                B = new[] { t.B.X, t.B.Y, t.B.Z },
                C = new[] { t.C.X, t.C.Y, t.C.Z },
                t.Flag
            })
        })
    };

    private static IEnumerable<VfsEntry> ReadSelection(VfsArchive archive)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (Console.ReadLine() is { } line)
        {
            if (line.Length == 0) continue;
            VfsEntry entry = archive.GetEntry(line);
            if (seen.Add(entry.Path)) yield return entry;
        }
    }

    private void MeasureNameTable(MeshNameTable table)
    {
        NameTableCount++;
        NameTableInstanceCount += table.Instances.Count;
        if (table.Instances.Count == 0) return;
        Vector3 low = table.Instances[0].Position, high = low;
        foreach (MeshNameTableInstance instance in table.Instances)
        {
            string name = table.MeshNames[instance.NameIndex];
            NameTableInstanceCounts[name] = NameTableInstanceCounts.GetValueOrDefault(name) + 1;
            NameTableReferenceCount += instance.References.Count;
            if (instance.Orientation is not null) NameTableOrientationCount++;
            if (instance.Color is not null) NameTableColorCount++;
            low = Vector3.Min(low, instance.Position);
            high = Vector3.Max(high, instance.Position);
        }
        if (NameTableMinPosition is { } min) low = Vector3.Min(low, new Vector3(min[0], min[1], min[2]));
        if (NameTableMaxPosition is { } max) high = Vector3.Max(high, new Vector3(max[0], max[1], max[2]));
        NameTableMinPosition = [low.X, low.Y, low.Z];
        NameTableMaxPosition = [high.X, high.Y, high.Z];
    }

    private void MeasureSkinned(SkinnedMesh mesh)
    {
        SkinnedCount++;
        if (mesh.TrailingDataLength > 0) SkinnedExtendedCount++;
        SkinnedTrailingDataSize += mesh.TrailingDataLength;
        SkinnedVertexCount += mesh.Positions.Count;
        SkinnedTriangleCount += mesh.TriangleCount;
        SkinnedNearUnitNormalCount += mesh.Normals.Count(n => MathF.Abs(n.Length() - 1f) <= 0.005f);
        foreach (IReadOnlyList<(int Bone, float Weight)> influences in mesh.Weights)
        {
            SkinnedInfluenceCount += influences.Count;
            SkinnedMaxInfluenceCount = Math.Max(SkinnedMaxInfluenceCount, influences.Count);
            if (MathF.Abs(influences.Sum(i => i.Weight) - 1f) <= 0.001f) SkinnedUnitWeightVertexCount++;
        }
        SkinnedBoneCount += mesh.Bones.Count;
        SkinnedMinBoneCount = SkinnedCount == 1 ? mesh.Bones.Count : Math.Min(SkinnedMinBoneCount, mesh.Bones.Count);
        SkinnedMaxBoneCount = Math.Max(SkinnedMaxBoneCount, mesh.Bones.Count);
        SkinnedBoneBoxCount += mesh.Bones.Count(b => b.Box is not null);
        SkinnedBoneMatrixCount += mesh.Bones.Count(b => b.Matrix is not null);
        SkinnedAttachmentCount += mesh.Attachments.Count;
        float height = mesh.Positions.Max(p => p.Y) - mesh.Positions.Min(p => p.Y);
        SkinnedMinHeight = Math.Min(SkinnedMinHeight ?? height, height);
        SkinnedMaxHeight = Math.Max(SkinnedMaxHeight ?? height, height);
    }

    private void Measure(StaticMesh mesh)
    {
        foreach (MeshGroup group in mesh.Groups)
        {
            GroupCount++;
            if (group.HasQuantizedPositions) QuantizedGroupCount++;
            string layout = group.Layout.ToString(System.Globalization.CultureInfo.InvariantCulture);
            LayoutCounts[layout] = LayoutCounts.GetValueOrDefault(layout) + 1;
            VertexCount += group.Positions.Count;
            TriangleCount += group.TriangleCount;
            UVCount += group.UVs.Count;
            foreach (Vector2 uv in group.UVs)
            {
                if (!float.IsFinite(uv.X) || !float.IsFinite(uv.Y)) NonFiniteUVCount++;
                else if (uv.X is < 0 or > 1 || uv.Y is < 0 or > 1) UVOutsideUnitSquareCount++;
            }
            NormalCount += group.Normals.Count;
            NearUnitNormalCount += group.Normals.Count(n => MathF.Abs(n.Length() - 1f) <= 0.005f);
            for (int i = 0; i < group.Indices.Count; i += 3)
            {
                int a = group.Indices[i], b = group.Indices[i + 1], c = group.Indices[i + 2];
                if (a == b || b == c || a == c) DegenerateTriangleCount++;
                if (group.Normals.Count == 0) continue;
                Vector3 cross = Vector3.Cross(group.Positions[b] - group.Positions[a],
                    group.Positions[c] - group.Positions[a]);
                Vector3 normalSum = group.Normals[a] + group.Normals[b] + group.Normals[c];
                if (cross.LengthSquared() == 0 || normalSum.LengthSquared() == 0) continue;
                TestableTriangleCount++;
                if (Vector3.Dot(cross, normalSum) > 0) AlignedTriangleCount++;
            }
        }
    }
}
