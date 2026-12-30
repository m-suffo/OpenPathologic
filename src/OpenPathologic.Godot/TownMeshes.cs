using Godot;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Meshes;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Formats.Vfs;
using System.Globalization;
using System.Text.Json;

namespace OpenPathologic.Godot;

/// <summary>The meshes and materials of a town being built (<see cref="TownBuild"/>), each texture loaded once, within one limit of bytes.
/// Borrows the archive and the files. Main thread only.</summary>
internal sealed class TownMeshes(VfsArchive textures, TownFiles files, TownSubsetView subsets)
{
    private const int MaxTownSize = 384 * 1024 * 1024;

    private int _remainingSize = MaxTownSize;
    private readonly Dictionary<string, StandardMaterial3D> _materials = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, StandardMaterial3D> _lampGlass = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Image.Format, (int Count, long Bytes)> _uploaded = [];
    private long _meshBytes;

    /// <summary>The windows and disease decals taken out of the house meshes.</summary>
    internal TownSubsetView Subsets { get; } = subsets;
    /// <summary>What is left of the limit, which the readers take by reference.</summary>
    internal ref int RemainingSize => ref _remainingSize;
    /// <summary>Where people can stand, of every mesh but the plants.</summary>
    internal TownFloors Floors { get; } = new() { Name = "TownFloors" };
    internal List<StandardMaterial3D> GroundCover { get; } = [];
    internal IReadOnlyCollection<StandardMaterial3D> LampGlasses => _lampGlass.Values;
    internal int LampGlassSurfaceCount { get; private set; }
    internal int TextureCount { get; private set; }
    internal int MissingTextureCount { get; private set; }
    internal int LoadedBytes => MaxTownSize - _remainingSize;
    /// <summary>The bytes of the copies of the plants.</summary>
    internal long InstanceBytes { get; set; }

    /// <summary>What the town has given the graphics card, for the test for other computers (ENG-144). The sizes of the meshes are those of
    /// their data, not read from the card.</summary>
    internal string Uploaded => string.Create(CultureInfo.InvariantCulture,
        $"texturas {Megabytes(_uploaded.Values.Sum(each => each.Bytes)):F1} MB ({string.Join(", ", _uploaded.OrderByDescending(each => each.Value.Bytes)
            .Select(each => string.Create(CultureInfo.InvariantCulture, $"{each.Value.Count} {each.Key} {Megabytes(each.Value.Bytes):F1}")))}); mallas {Megabytes(_meshBytes):F1} MB (posición 3 floats, normal comprimida, UV 2 floats, índices de 16 o 32 bits); copias de plantas {Megabytes(InstanceBytes):F1} MB (12 floats)");

    private static double Megabytes(long bytes) => bytes / 1048576.0;

    /// <summary>The least opaque point of a plant's picture that shows.</summary>
    internal const float PlantCutoff = 0.55f;

    internal ArrayMesh LoadMesh(string name, out int triangles, bool isGroundCover = false, SceneActorDeclaration? declaration = null)
    {
        TownFiles.Model model = isGroundCover ? files.Plant(name) : files.TakeModel(name);
        Charge(model.Entry);
        var mesh = new ArrayMesh();
        triangles = 0;
        var solid = new List<RoomGeometry.SurfaceArrays>();
        foreach ((MeshGroup group, RoomGeometry.SurfaceArrays arrays) in model.Surfaces)
        {
            StandardMaterial3D material = MaterialFor(group.TextureName);
            int vertices = arrays.Vertices.Length;
            _meshBytes += vertices * (arrays.Normals.Length > 0 || isGroundCover ? 24L : 20L) + arrays.Indices.Length * (vertices <= ushort.MaxValue ? 2L : 4L);
            if (declaration != null && group.GroupId is 100 or 200)
            {
                // Windows and disease decals share the house mesh, but not its collision hull.
                Subsets.Add(declaration, group, arrays, material);
                Floors.Add(Subsets.Surfaces[^1].Node.Mesh, [arrays]);
                continue;
            }
            if (isGroundCover && arrays.Normals.Length == 0)
            {
                // Keep these tuned cutout and fill settings local to the instanced
                // models even when a static mesh uses the same texture.
                material = (StandardMaterial3D)material.Duplicate();
                material.CullMode = BaseMaterial3D.CullModeEnum.Disabled;
                material.AlbedoColor = Color.Color8(255, 224, 186);
                material.AlphaScissorThreshold = PlantCutoff;
                material.EmissionEnabled = true;
                material.EmissionOperator = BaseMaterial3D.EmissionOperatorEnum.Multiply;
                material.EmissionTexture = material.AlbedoTexture;
                material.Emission = Color.Color8(127, 96, 74);
                GroundCover.Add(material);
                // Ground cover without normals takes the slope of the instance.
                RoomGeometry.AddSurface(mesh, arrays with { Normals = [.. Enumerable.Repeat(Vector3.Up, arrays.Vertices.Length)] }, material);
            }
            else
            {
                // ENG-31b rule: layout-33 groups are lamp glass. On street lamps they glow at night only.
                if (TownBuilder.IsStreetLamp(declaration) && group.Layout == RoomBuilder.SelfLitLayout)
                {
                    material = LampGlass(group.TextureName, material);
                    LampGlassSurfaceCount++;
                }
                RoomGeometry.AddSurface(mesh, arrays, material);
                solid.Add(arrays);
            }
            triangles += arrays.Indices.Length / 3;
        }
        // The distance at which a square of plants goes, and which plants are low, do not change with the cut.
        if (model.Box is { } box) mesh.CustomAabb = box;
        if (!isGroundCover) Floors.Add(mesh, solid);
        return mesh;
    }

    /// <summary>Takes the bytes of a file from what is left of the limit.</summary>
    internal void Charge(VfsEntry entry)
    {
        if (entry.Size > _remainingSize) throw new UnsupportedFormatException("Town data exceeds the size limit.", entry.Path, entry.Offset);
        _remainingSize -= (int)entry.Size;
    }

    /// <summary>The texture name of a material made here, or null.</summary>
    internal string? TextureOf(Material material) => _materials.FirstOrDefault(entry => entry.Value.GetInstanceId() == material.GetInstanceId()).Key;

    internal Texture2D? LoadCoronaTexture()
    {
        // Optional: without it the coronas use a procedural falloff. Not counted as a missing town texture.
        try
        {
            VfsEntry entry = textures.GetEntry("corona.tex");
            return RoomTexture.Load(RoomBuilder.Read(textures, entry, RoomBuilder.MaxTextureSize, ref _remainingSize)).Texture;
        }
        catch (KeyNotFoundException)
        {
            return null;
        }
        catch (UnsupportedFormatException error)
        {
            GD.Print($"corona_texture_unsupported={JsonSerializer.Serialize(error.Message)}");
            return null;
        }
    }

    internal StandardMaterial3D MaterialFor(string? name)
    {
        string key = name ?? string.Empty;
        if (_materials.TryGetValue(key, out StandardMaterial3D? material)) return material;
        (ImageTexture Texture, bool HasTransparentTexels)? texture = null;
        if (name != null)
        {
            if (files.PictureOf(name) is { } picture)
            {
                Charge(picture.Entry);
                using (picture.Image)
                {
                    texture = (RoomTexture.Upload(picture.Image), picture.HasTransparentTexels);
                    // After the upload, which may still change the format or add the smaller sizes.
                    (int count, long bytes) = _uploaded.GetValueOrDefault(picture.Image.GetFormat());
                    _uploaded[picture.Image.GetFormat()] = (count + 1, bytes + picture.Image.GetDataSize());
                }
                TextureCount++;
            }
            else
            {
                GD.Print($"Missing texture {JsonSerializer.Serialize(name)}");
                MissingTextureCount++;
            }
        }
        material = RoomTexture.Material(texture);
        if (IsGroundStain(key))
        {
            // Before the water, the fires and the smoke, which are above.
            (material.Transparency, material.RenderPriority) = (BaseMaterial3D.TransparencyEnum.Alpha, -10);
        }
        _materials.Add(key, material);
        return material;
    }

    // The mud, the leaves and the paths laid over the ground: more than half of each picture is half transparent, so it fades out over what is
    // under it. A cut at one half gave it a torn edge (ENG-168).
    private static readonly string[] GroundStains = ["street_mud", "leaves_street_mud", "oak_mud", "path#", "path_end#", "race_sand", "fonar_shadow"];

    internal static bool IsGroundStain(string texture) => GroundStains.Any(stain => texture.StartsWith(stain, StringComparison.OrdinalIgnoreCase));

    private StandardMaterial3D LampGlass(string? name, StandardMaterial3D shaded)
    {
        string key = name ?? string.Empty;
        if (_lampGlass.TryGetValue(key, out StandardMaterial3D? glass)) return glass;
        glass = (StandardMaterial3D)shaded.Duplicate();
        glass.EmissionEnabled = true;
        glass.Emission = TownEnvironment.LampColor;
        glass.EmissionTexture = glass.AlbedoTexture;
        glass.EmissionEnergyMultiplier = 0;
        _lampGlass.Add(key, glass);
        return glass;
    }
}
