using Godot;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Meshes;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Formats.Textures;
using OpenPathologic.Formats.Vfs;
using OpenPathologic.Runtime;
using System.Text.Json;

namespace OpenPathologic.Godot;

/// <summary>Builds the outdoor town at once, with <see cref="GradualTown"/>, and holds what in it is ours.</summary>
internal static class TownBuilder
{
    /// <summary>Tuned: energy of the lights of the fires (light_fire.bin), a little above a street lamp at night.</summary>
    internal const float FireEnergy = 0.5f;

    internal const string DoorPoint = "pt_cot_eva@door1";

    // The staggered crates have vertical faces up to 46 cm high. Bridge their
    // leading edges over one crate width, retaining the original sides and props.
    private static void AddWagonRamp(Node3D parent, ScenePoint point)
    {
        Vector3 outward = (RoomGeometry.ConvertVector(point.Direction) with { Y = 0 }).Normalized();
        Vector3 side = outward.Cross(Vector3.Up) * 0.35f;
        // Both landings are at the same height. Mishka's locator floats 25 cm above it.
        Vector3 landing = RoomGeometry.PositionMeters(point.Position) with { Y = 13.203f };
        Vector3 top = landing + outward * 0.96f;
        Vector3 middle = landing + outward * 1.67f + Vector3.Down * 0.46f;
        // Mishka has an extra high box. Its top already carries the player between the two slopes.
        float edgeMeters = point.Name == "pt_vagon_mishka@door1" ? 2.48f : 1.67f;
        Vector3 edge = landing + outward * edgeMeters + Vector3.Down * 0.46f;
        Vector3 foot = edge + outward * 0.95f + Vector3.Down * 1.12f;
        var shape = new ConcavePolygonShape3D { BackfaceCollision = true };
        shape.SetFaces([
            top - side, top + side, middle - side, middle - side, top + side, middle + side,
            edge - side, edge + side, foot - side, foot - side, edge + side, foot + side
        ]);
        var body = new StaticBody3D { CollisionLayer = RoomGeometry.ObjectLayer };
        body.AddChild(new CollisionShape3D { Shape = shape });
        parent.AddChild(body);
    }

    /// <summary>Drops the arrival marker onto the floor below it and spawns the player there, keeping the marker's facing.
    /// The outdoor marker floats above the steps. Requires a floor, with no fallback to the town center.</summary>
    internal static RoomPlayer SpawnPlayer(Node3D parent, Transform3D marker)
    {
        using var ray = PhysicsRayQueryParameters3D.Create(marker.Origin + Vector3.Up * 0.15f,
            marker.Origin + Vector3.Down * 1.8f, RoomGeometry.SolidLayers);
        using var hit = parent.GetWorld3D().DirectSpaceState.IntersectRay(ray);
        if (hit.Count == 0 || hit["normal"].AsVector3().Y < 0.7f)
            throw new UnsupportedFormatException("No walkable floor at Eva's door.");
        marker.Origin = hit["position"].AsVector3();
        return RoomPlayer.Spawn(parent, [], default, marker);
    }

    // ENG-75: among the rocks at the south edge there is a hollow nobody gets out of, walking or jumping. It was measured with
    // the player itself; the original's data puts nothing there, so this block of nothing is ours.
    private static void CloseSouthPit(Node3D parent)
    {
        var body = new StaticBody3D { Name = "SouthPit", CollisionLayer = RoomGeometry.LevelLayer, Position = new Vector3(146.6f, 18, 293.65f) };
        body.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(9.4f, 14, 9.5f) } });
        parent.AddChild(body);
    }

    // ENG-112: nobody walks into the pool behind Eva's house, 1.5 m deep. The river has its walls in the data and the pool has none, so
    // this one is ours, over the triangles of its bottom, whose byte is that of the swamp's too.
    internal static void ClosePool(Node3D parent, SceneActor pool)
    {
        const byte water = 4;
        CollisionSurface surface = pool.ReadCollisionSurface(0);
        Vector3[] bottom = [.. surface.Triangles.Where(triangle => triangle.Flag == water)
            .SelectMany(triangle => new[] { triangle.A, triangle.B, triangle.C }).Distinct().Select(index => RoomGeometry.PositionMeters(surface.Positions[index]))];
        if (bottom.Length == 0) throw new UnsupportedFormatException("Expected the bottom of the pool.", pool.GeometryName);
        var body = new StaticBody3D { Name = "Pool", CollisionLayer = RoomGeometry.PlayerOnlyLayer };
        body.AddChild(new CollisionShape3D { Shape = new ConvexPolygonShape3D { Points = [.. bottom.SelectMany(point => new[] { point, point + Vector3.Up * 5 })] } });
        parent.AddChild(body);
    }

    /// <summary>Builds the town under <paramref name="parent"/> and returns the arrival marker at Eva's door.</summary>
    internal static Transform3D Build(Node3D parent, string directory, bool rainyDawn, TownCollisions collisions,
        List<ScenePoint>? checkPoints = null, ObjectRoom? entrances = null, WorldStart? checkWorld = null, Action<double>? progress = null)
    {
        using var town = new GradualTown(parent, directory, rainyDawn, collisions, checkPoints, entrances, checkWorld);
        town.Finish(progress);
        return town.Marker;
    }

    /// <summary>The solid things the original's data lacks: the ramps of two wagons and a closed pit.</summary>
    internal static void AddOwnSolids(Node3D parent, SceneDeclarations scene)
    {
        foreach (ScenePoint point in scene.Points)
            if (point.Name is "pt_vagon_mishka@door1" or "pt_vagon_army@door1")
                AddWagonRamp(parent, point);
        CloseSouthPit(parent);
    }

    // 119 actors in city_danko.osc carry the *_streetlamp_* name.
    internal static bool IsStreetLamp(SceneActorDeclaration? declaration) =>
        declaration != null && (declaration.Name.Contains("streetlamp", StringComparison.OrdinalIgnoreCase) ||
            declaration.Actor.GeometryName?.Contains("streetlamp", StringComparison.OrdinalIgnoreCase) == true);

    internal static void PrepareOutdoorPicture(Image image, bool hasAlpha)
    {
        // Forward+ drew opaque black triangles for DXT1 cutouts. Supply explicit RGBA,
        // and generate mipmaps for distant surfaces when only the top level was retained.
        if (image.HasMipmaps() && !(hasAlpha && image.GetFormat() == Image.Format.Dxt1)) return;
        BlockFormat? format = image.GetFormat() switch
        {
            Image.Format.Dxt1 when !hasAlpha => BlockFormat.Dxt1,
            Image.Format.Dxt3 => BlockFormat.Dxt3,
            Image.Format.Dxt5 => BlockFormat.Dxt5,
            _ => null
        };
        byte[]? original = format == null ? null : image.GetData();
        if (image.IsCompressed() && image.Decompress() != Error.Ok)
            throw new UnsupportedFormatException("Could not decompress a town texture.");
        if (!image.HasMipmaps() && image.GenerateMipmaps() != Error.Ok)
            throw new UnsupportedFormatException("Could not generate town mipmaps.");
        if (format is { } blocks && image.GetFormat() == Image.Format.Rgba8) CompressMipmaps(image, original!, blocks);
    }

    // The first level stays as it was in the file. With only the smaller ones compressed again, the picture takes a quarter of the memory or
    // less (ENG-161): a card without memory of its own takes it from the computer.
    private static void CompressMipmaps(Image image, byte[] original, BlockFormat format)
    {
        (int width, int height, int count) = (image.GetWidth(), image.GetHeight(), image.GetMipmapCount());
        if (count == 0 || Math.Min(width, height) < 2) return;
        // The largest level is three quarters of the pixels, and nothing here needs it.
        image.ShrinkX2();
        byte[] pixels = image.GetData();
        var levels = new int[count + 1];
        for (int level = 0; level <= count; level++) levels[level] = BlockCompressor.SizeOf(Side(width, level), Side(height, level), format);
        if (original.Length != levels[0]) throw new UnsupportedFormatException("Unexpected size of a town texture.");
        var data = new byte[levels.Sum()];
        original.CopyTo(data, 0);
        for (int level = 1, next = levels[0]; level <= count; next += levels[level++])
        {
            (int across, int down) = (Side(width, level), Side(height, level));
            BlockCompressor.Compress(pixels.AsSpan((int)image.GetMipmapOffset(level - 1), across * down * 4), across, down, format, data.AsSpan(next, levels[level]));
        }
        Image.Format packed = format switch
        {
            BlockFormat.Dxt1 => Image.Format.Dxt1,
            BlockFormat.Dxt3 => Image.Format.Dxt3,
            _ => Image.Format.Dxt5
        };
        image.SetData(width, height, true, packed, data);
        if (image.GetFormat() != packed || image.GetMipmapCount() != count)
            throw new UnsupportedFormatException("Godot rejected the mipmaps of a town texture.");

        static int Side(int size, int level) => Math.Max(1, size >> level);
    }
}

internal sealed partial class TownSubsetView : Node3D
{
    internal sealed record Surface(string Actor, int? District, uint Subset, string? Texture, MeshInstance3D Node);

    internal List<Surface> Surfaces { get; } = [];
    internal long TriangleCount { get; private set; }
    private IReadOnlyDictionary<string, object?>? _variables;
    private TownSubsets? _applied;
    private StandardMaterial3D? _litCurtain;

    internal void Add(SceneActorDeclaration actor, MeshGroup group, RoomGeometry.SurfaceArrays arrays, StandardMaterial3D material)
    {
        var mesh = new ArrayMesh();
        RoomGeometry.AddSurface(mesh, arrays, material);
        var node = new MeshInstance3D { Mesh = mesh };
        AddChild(node);
        Surfaces.Add(new Surface(actor.Name, actor.GroupId, group.GroupId, group.TextureName, node));
        TriangleCount += arrays.Indices.Length / 3;
        if (group.GroupId == 100 && _litCurtain == null)
        {
            // A lit curtain shows its own texture at full brightness. Adding a white emission of the texture on top of the
            // shaded albedo pushed every lit window past white (2026-12-20). The exact glow of the original is open.
            _litCurtain = (StandardMaterial3D)material.Duplicate();
            _litCurtain.ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded;
            // Tuned: 1.35x puts the lit window over the glow threshold (1.0) so it gets a soft halo, without whitening it.
            _litCurtain.AlbedoColor = new Color(1.35f, 1.35f, 1.35f);
        }
    }

    internal void Bind(IReadOnlyDictionary<string, object?>? variables)
    {
        _variables = variables;
        Apply();
        SetProcess(variables != null);
    }

    public override void _Process(double delta) => Apply();

    private void Apply()
    {
        TownSubsets state = _variables == null ? default : TownSubsets.Read(_variables);
        if (_applied == state) return;
        foreach (Surface surface in Surfaces)
        {
            surface.Node.Visible = state.IsVisible(surface.Actor, surface.District, surface.Subset);
            if (surface.Subset == 100)
                surface.Node.MaterialOverride = state.IsLit(surface.District) ? _litCurtain : null;
        }
        _applied = state;
    }
}
