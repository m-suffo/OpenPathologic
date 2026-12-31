using Godot;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Meshes;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Formats.Vfs;
using OpenPathologic.Runtime;
using System.Text.Json;

namespace OpenPathologic.Godot;

/// <summary>Places the terrain and the actors of one town under <paramref name="parent"/>, for <see cref="TownBuilder.Build"/>: the terrain
/// first, then each actor in file order, then what needs them all (the lights, the environment and the totals). Main thread only.</summary>
internal sealed class TownBuild(Node3D parent, SceneDeclarations scene, string scenePath, VfsArchive actors, VfsArchive geometries,
    TownFiles files, TownMeshes meshes, TownCollisions collisions, Node3D lights, Material water)
{
    private const int MaxLightCount = 4096;
    private const int MaxInstanceCount = 1_000_000;
    private const int MaxBatchCount = 8192;
    // How far from the eye a batch of grass is drawn.
    internal const float GroundCoverMeters = 120;

    private readonly Dictionary<string, (ArrayMesh Mesh, int Triangles)> _models = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<TownCorona> _coronas = [];
    private readonly Dictionary<uint, int> _skipped = [];
    private int _terrainTriangles, _staticCount, _tableCount, _batchCount, _instanceCount;
    private long _staticTriangles, _instanceTriangles, _characterTriangles;
    private int _waterCount, _waterTriangles, _characterCount;
    private int _lightCount, _otherCoronaCount, _lampFixtureCount;

    /// <summary>Lays the terrain. Goes before any actor.</summary>
    internal void PlaceTerrain()
    {
        parent.AddChild(lights);
        parent.AddChild(meshes.Subsets);
        parent.AddChild(meshes.Floors);
        _terrainTriangles = AddSolid(scene.Lands[0].GeometryName, null);
    }

    /// <summary>Places one actor. <paramref name="script"/> is its script when it is a fire or a barricade, and
    /// <paramref name="entrance"/> its name when the player can use it. Each item is a place to stop until the next frame: a table of plants
    /// has dozens of batches.</summary>
    internal IEnumerable<int> Place(SceneActorDeclaration declaration, ScenePlacedActor? script, string? entrance)
    {
        SceneActor actor = declaration.Actor;
        switch (actor.RecordType)
        {
            // barricade.bin R28/R38 hides the post and unblocks its polygons before hour 198.
            // This builder loads the day-one town. Skip both the model and its streamed collision.
            case 0 when script?.Script == "barricade.bin":
                break;
            case 0:
                // The railing01-40 actors are the railway track segments: rails on sleepers about 0.3 m above the bed.
                _staticTriangles += AddSolid(actor.GeometryName!, declaration, entrance,
                    declaration.Name.StartsWith("railing", StringComparison.Ordinal));
                _staticCount++;
                if (declaration.Name == "pond") TownBuilder.ClosePool(parent, actor);
                break;
            case 20:
                collisions.Add(actor);
                break;
            case 1 or 2:
                AddLights(declaration, script is { Script: "light_fire.bin" } ? script : null);
                break;
            case 4 or 5:
                AddCharacter(declaration);
                break;
            case 7:
                _waterTriangles += AddWater(actor.GeometryName!, actor.PlanarBounds!);
                _waterCount++;
                break;
            case 15:
                foreach (int batch in AddTable(actor.GeometryName!)) yield return batch;
                _tableCount++;
                break;
            default:
                Skip(actor.RecordType);
                break;
        }
    }

    /// <summary>Tunes the lights once they are all placed and returns those of the street lamps with their coronas.</summary>
    internal TownLamps FinishLights()
    {
        // No per-caster exclusions outdoors. Street lamps otherwise shadow themselves.
        foreach (OmniLight3D light in lights.FindChildren("*", "OmniLight3D", owned: false).OfType<OmniLight3D>())
        {
            light.ShadowEnabled = false;
            // White street lamps and coloured local accents, tuned at the gate.
            light.LightEnergy = light.GetParent().HasMeta(RoomBuilder.ActorMeta) ? TownBuilder.FireEnergy : light.LightColor == Colors.White ? 0.52f : 0.06f;
        }
        // The white lights are the street lamps (CentralArea, LoftyCity, Group08: 67 positions beside the *_streetlamp_* meshes).
        // The environment lights them only at night.
        OmniLight3D[] lamps = [.. lights.FindChildren("*", "OmniLight3D", owned: false).OfType<OmniLight3D>()
            .Where(light => light.LightColor == Colors.White)];
        Texture2D? coronaTexture = meshes.LoadCoronaTexture();
        GD.Print($"street_lamps={lamps.Length} coronas={_coronas.Count} other_coronas={_otherCoronaCount} " +
            $"corona_radius_m={(_coronas.Count == 0 ? "none" : $"{_coronas.Min(c => c.RadiusMeters)}..{_coronas.Max(c => c.RadiusMeters)}")} " +
            $"corona_texture={(coronaTexture == null ? "missing" : "corona.tex")} lamp_fixtures={_lampFixtureCount} " +
            $"lamp_glass_surfaces={meshes.LampGlassSurfaceCount}");
        return new TownLamps(lamps, [.. _coronas], coronaTexture, [.. meshes.LampGlasses]);
    }

    /// <summary>Prints what was placed and what was skipped. Fails when a texture was missing.</summary>
    internal void Report(bool rainyDawn)
    {
        GD.Print($"collision_surfaces={collisions.SurfaceCount} surface_triangles={collisions.SurfaceTriangleCount}");
        GD.Print($"water_meshes={_waterCount} water_triangles={_waterTriangles}");
        GD.Print($"characters={_characterCount} character_triangles={_characterTriangles}");
        GD.Print($"lights={_lightCount} rainy_dawn={rainyDawn}");
        foreach ((uint type, int count) in _skipped.OrderBy(pair => pair.Key))
            GD.Print($"skipped actor type={type} count={count} ({SkipReason(type)})");
        foreach (var group in scene.TypedActors.GroupBy(actor => actor.Type))
            GD.Print($"skipped typed={JsonSerializer.Serialize(group.Key)} count={group.Count()} (no scripts or audio)");
        foreach (var group in scene.MissingReferences.GroupBy(reference => reference.Kind))
            GD.Print($"skipped reference={JsonSerializer.Serialize(group.Key)} count={group.Count()} (missing target)");

        long staticTriangles = _staticTriangles + meshes.Subsets.TriangleCount;
        long solidTriangles = _terrainTriangles + staticTriangles;
        GD.Print($"scene={scenePath} actors={scene.Actors.Count} terrain={JsonSerializer.Serialize(scene.Lands[0].GeometryName)} " +
            $"statics={_staticCount} meshes={1 + _staticCount + _models.Count + _waterCount + _characterCount + meshes.Subsets.Surfaces.Count} collision_shapes={1 + collisions.ActiveCount} " +
            $"terrain_triangles={_terrainTriangles} static_triangles={staticTriangles} solid_triangles={solidTriangles}");
        GD.Print($"tables={_tableCount} models={_models.Count} multimeshes={_batchCount} multimesh_instances={_instanceCount} " +
            $"instance_triangles={_instanceTriangles} triangles={solidTriangles + _instanceTriangles + _waterTriangles + _characterTriangles} " +
            $"textures_loaded={meshes.TextureCount} textures_missing={meshes.MissingTextureCount} shared_meshes={meshes.SharedMeshCount} resource_bytes={meshes.LoadedBytes}");
        if (meshes.MissingTextureCount != 0) throw new KeyNotFoundException("Missing town textures.");
    }

    private void AddLights(SceneActorDeclaration declaration, ScenePlacedActor? fire)
    {
        SceneActor actor = declaration.Actor;
        if (actor.LightPositions.Count > MaxLightCount - _lightCount)
            throw new UnsupportedFormatException("Too many town lights.", scenePath);
        Node3D target = lights;
        if (fire != null)
        {
            // Keep a static fallback for viewers without a quest world. Show takes over this group.
            target = new Node3D();
            // World R7691 switches off the numbered bonfires at startup. R8576/R7614 only
            // light them on day 7. WorldStart cannot resolve outdoor locators yet.
            if (fire.Extras == "light_fire_id.xml" && fire.Name.StartsWith("bonfire_light", StringComparison.Ordinal))
                target.Hide();
            target.SetMeta(RoomBuilder.ActorMeta, declaration.Name);
            lights.AddChild(target);
        }
        foreach (System.Numerics.Vector3 position in actor.LightPositions)
            RoomBuilder.AddLight(target, actor.Light!, position);
        _lightCount += actor.LightPositions.Count;
        // The street lamps are the white lights; their corona.tex extras replace the old 2.4 m halo.
        if (target == lights && (actor.Light!.PackedColor & 0xFFFFFF) == 0xFFFFFF)
        {
            foreach (SceneLightCorona corona in actor.Coronas)
                _coronas.Add(new TownCorona(RoomGeometry.PositionMeters(corona.Position), corona.Size / RoomGeometry.UnitsPerMeter));
        }
        else _otherCoronaCount += actor.Coronas.Count;
    }

    private void AddCharacter(SceneActorDeclaration declaration)
    {
        SceneActor actor = declaration.Actor;
        MeshInstance3D? character = RoomCharacter.Build(declaration, actors, geometries, meshes.MaterialFor, ref meshes.RemainingSize,
            isGroundedOnEntry: false);
        if (character == null)
        {
            GD.Print($"Skipped character {JsonSerializer.Serialize(declaration.Name)} body={JsonSerializer.Serialize(actor.GeometryName)}");
            Skip(actor.RecordType);
            return;
        }
        parent.AddChild(character);
        // Now, and not when the town enters the tree: its floor is what the file places before it, whenever the player goes out.
        RoomCharacter.Ground(character);
        _characterCount++;
        var mesh = (ArrayMesh)character.Mesh;
        for (int i = 0; i < mesh.GetSurfaceCount(); i++)
            _characterTriangles += mesh.SurfaceGetArrayIndexLen(i) / 3;
    }

    private void Skip(uint type) => _skipped[type] = _skipped.GetValueOrDefault(type) + 1;

    private int AddSolid(string name, SceneActorDeclaration? declaration, string? entrance = null, bool isTrack = false)
    {
        SceneActor? actor = declaration?.Actor;
        // What the player uses, and what collides with its own mesh, keeps it in the coordinates of the world.
        MeshInstance3D instance = meshes.LoadSolid(name, out int triangles, declaration, canShare: entrance == null && actor is { CollisionSurfaceCount: > 0 });
        var mesh = (ArrayMesh)instance.Mesh;
        if (TownBuilder.IsStreetLamp(declaration))
        {
            // Its own light would otherwise project the lamp head and pole over the street (TownEnvironment).
            instance.Layers = TownEnvironment.LampFixtureLayer;
            _lampFixtureCount++;
        }
        parent.AddChild(instance);
        // Keep the small door, bin, urn and water bodies resident so streaming cannot drop their interaction metadata. The resident
        // body is their only collision: a second, streamed copy of the same surface would be hit first by the use ray and carries no name.
        if (entrance != null)
        {
            if (actor is { CollisionSurfaceCount: > 0 })
                RoomGeometry.AddCollision(parent, actor.ReadCollisionSurface(actor.CollisionSurfaceCount - 1));
            else RoomGeometry.AddCollision(parent, mesh);
            parent.GetChild(-1).SetMeta(RoomBuilder.ActorMeta, entrance);
        }
        if (entrance == null)
        {
            if (actor is { CollisionSurfaceCount: > 0 }) collisions.Add(actor, isTrack);
            else if (actor != null) collisions.Add(mesh, triangles, isTrack);
            else if (RoomGeometry.AddCollision(parent, mesh, isLevel: true) != triangles)
                throw new InvalidOperationException("Terrain collision triangle count differs from the mesh.");
            else FootSteps.MarkGround(parent.GetChild(-1), Enumerable.Range(0, mesh.GetSurfaceCount()).Select(surface =>
                (meshes.TextureOf(mesh.SurfaceGetMaterial(surface)), mesh.SurfaceGetArrayIndexLen(surface) / 3)));
        }
        return triangles;
    }

    private int AddWater(string name, ScenePlanarBounds bounds)
    {
        // The river only fills part of its oriented box. Use the actual triangles
        // for shorelines and Y, and the actor box for culling at that height.
        VfsEntry entry = geometries.GetEntry(name);
        byte[] bytes = RoomBuilder.Read(geometries, entry, StaticMeshParser.MaxSize, ref meshes.RemainingSize);
        StaticMesh geometry = StaticMeshParser.Parse(bytes, entry.Path, entry.Offset);
        if (geometry.Groups is not [var group] || group.TriangleCount == 0)
            throw new UnsupportedFormatException("Expected one planar water surface.", name);
        float height = group.Positions[0].Y;
        foreach (var vertex in group.Positions)
        {
            var delta = new System.Numerics.Vector2(vertex.X, vertex.Z) - bounds.Center;
            if (vertex.Y != height ||
                MathF.Abs(System.Numerics.Vector2.Dot(delta, bounds.FirstAxis)) > bounds.HalfExtents.X + 0.1f ||
                MathF.Abs(System.Numerics.Vector2.Dot(delta, bounds.SecondAxis)) > bounds.HalfExtents.Y + 0.1f)
                throw new UnsupportedFormatException("Water geometry exceeds its planar bounds.", name);
        }
        var center = RoomGeometry.PositionMeters(new(bounds.Center.X, height, bounds.Center.Y));
        var radius = (System.Numerics.Vector2.Abs(bounds.FirstAxis) * bounds.HalfExtents.X +
            System.Numerics.Vector2.Abs(bounds.SecondAxis) * bounds.HalfExtents.Y) / RoomGeometry.UnitsPerMeter;
        var extent = new Vector3(radius.X, 0.01f, radius.Y);
        using var mesh = new ArrayMesh();
        RoomGeometry.AddSurface(mesh, group.Positions,
            Enumerable.Repeat(System.Numerics.Vector3.UnitY, group.Positions.Count).ToArray(),
            group.UVs, group.Indices, meshes.MaterialFor(null));
        parent.AddChild(new MeshInstance3D
        {
            Mesh = mesh,
            MaterialOverride = water,
            CustomAabb = new Aabb(center - extent, 2 * extent),
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        });
        return group.TriangleCount;
    }

    private IEnumerable<int> AddTable(string name)
    {
        TownFiles.Table table = files.TakeTable(name);
        meshes.Charge(table.Entry);
        if (table.InstanceCount > MaxInstanceCount - _instanceCount)
            throw new UnsupportedFormatException("Too many town instances.", table.Entry.Path, table.Entry.Offset);
        _instanceCount += table.InstanceCount;
        foreach ((string key, int count, float[] buffer) in table.Batches)
        {
            if (_batchCount >= MaxBatchCount)
                throw new UnsupportedFormatException("Too many town batches.", table.Entry.Path, table.Entry.Offset);
            if (!_models.TryGetValue(key, out var model))
            {
                ArrayMesh mesh = meshes.LoadPlant(key, out int triangles);
                model = (mesh, triangles);
                _models.Add(key, model);
            }
            using var batch = new MultiMesh
            {
                TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
                Mesh = model.Mesh,
                InstanceCount = count,
                Buffer = buffer
            };
            // Ground cover keeps the sun and moon shadows but stays out of the street lamp shadow passes (cost).
            parent.AddChild(new MultiMeshInstance3D
            {
                Multimesh = batch,
                VisibilityRangeEnd = GroundCoverMeters,
                Layers = TownEnvironment.GroundCoverLayer
            });
            _instanceTriangles += (long)model.Triangles * count;
            meshes.InstanceBytes += count * 48L;
            _batchCount++;
            yield return _batchCount;
        }
    }

    private static string SkipReason(uint type) => type switch
    {
        4 or 5 => "unsupported character body or placement",
        6 => "moving door",
        11 => "volume without render geometry",
        _ => "unsupported actor"
    };
}
