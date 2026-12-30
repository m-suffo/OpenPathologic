using Godot;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Meshes;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Formats.Vfs;
using System.Text.Json;
using System.Xml;

namespace OpenPathologic.Godot;

internal static class RoomBuilder
{
    internal const int MaxTextureSize = 64 * 1024 * 1024;
    private const int MaxLightCount = 4096;
    internal const int MaxRoomSize = 256 * 1024 * 1024;
    // ENG-31b: seven lamps lie 1.5 to 19.1 cm from their stored light in four surveyed scenes.
    // Other lamps lie up to 67 cm away and keep casting. A staircase at 15.7 cm is also caught.
    private const float NearCasterMeters = 0.2f;
    // Godot has 20 render layers. Layer 1 stays the default for every other instance.
    private const int MaxCasterLayerCount = 19;
    // ENG-31b: groups without stored normals are lamp glass, flames, lit curtains and sky.
    internal const uint SelfLitLayout = 33;
    // Metadata key holding the declared actor name of a static object's collision body.
    internal const string ActorMeta = "actor";

    // SceneReader already validated this ISC but does not expose the root Script element.
    internal static string? SceneScript(string directory, string scenePath)
    {
        if (!scenePath.EndsWith(".isc", StringComparison.OrdinalIgnoreCase)) return null;
        using var scenes = VfsArchive.Open(Path.Combine(directory, "Scenes.vfs"), useCp1251: true);
        VfsEntry entry = scenes.GetEntry(scenePath);
        if (entry.Size > 1024 * 1024) throw new UnsupportedFormatException("Scene XML exceeds the size limit.");
        byte[] bytes = new byte[entry.Size];
        scenes.ReadPrefix(entry.Path, bytes);
        using var stream = new MemoryStream(bytes, writable: false);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            ConformanceLevel = ConformanceLevel.Fragment
        });
        try
        {
            while (reader.Read())
            {
                if (reader.Depth == 0 && reader.NodeType == XmlNodeType.EndElement) break;
                if (reader.Depth == 1 && reader.NodeType == XmlNodeType.Element && reader.Name == "Script")
                    return reader.ReadElementContentAsString().Trim();
            }
            return null;
        }
        catch (XmlException error)
        {
            throw new MalformedDataException("Invalid scene script declaration.", entry.Path, entry.Offset, error);
        }
    }

    internal static void AddAmbient(Node3D parent, System.Numerics.Vector3 ambient)
    {
        var environment = new global::Godot.Environment
        {
            AmbientLightSource = global::Godot.Environment.AmbientSource.Color,
            AmbientLightColor = new Color(ambient.X / 255, ambient.Y / 255, ambient.Z / 255),
            AmbientLightEnergy = 0.65f
        };
        TownEnvironment.AddEffects(environment);
        parent.AddChild(new WorldEnvironment { Environment = environment });
    }

    internal static OmniLight3D AddLight(Node3D parent, SceneLight light, System.Numerics.Vector3 position)
    {
        uint color = light.PackedColor;
        // ENG-31: match the ratio of 1/(1+k*d²) at R/16 and R/2 with a power law.
        // At R/2 substitute k*R² = 1/cutoff - 1. Absolute energy is a visual fit.
        double near = light.Range / 16.0;
        double nearIntensity = 1 / (1 + light.Attenuation * near * near);
        double midpointIntensity = 4.0 * light.Cutoff / (1 + 3.0 * light.Cutoff);
        double exponent = Math.Log(nearIntensity / midpointIntensity, 8);
        var source = new OmniLight3D
        {
            Position = RoomGeometry.PositionMeters(position),
            LightColor = Color.Color8((byte)((color >> 16) & 255), (byte)((color >> 8) & 255), (byte)(color & 255)),
            OmniRange = light.Range / RoomGeometry.UnitsPerMeter,
            OmniAttenuation = (float)Math.Clamp(exponent, 0, 2),
            // ENG-31c: Forward+ fit; ENG-31's 0.4 was fitted under Compatibility.
            LightEnergy = 0.5f,
            ShadowEnabled = true,
            ShadowBias = 0.04f,
            ShadowNormalBias = 0.6f,
            ShadowBlur = 2,
            // Not ENG-31c's 0.1 m source: next to a wall its shadows had the edge of a staircase. The blur alone keeps them soft.
            LightSize = 0
        };
        parent.AddChild(source);
        return source;
    }

    /// <summary>Makes a built room lighter: the lamps and the ambient light by a factor each.</summary>
    internal static void Lighten(Node3D parent, float lamps, float ambient)
    {
        foreach (Node each in parent.GetChildren())
            if (each is OmniLight3D light) light.LightEnergy *= lamps;
            else if (each is WorldEnvironment { Environment: { } environment }) environment.AmbientLightEnergy *= ambient;
    }

    internal static float DistanceToTriangle(Vector3 point, Vector3 a, Vector3 b, Vector3 c)
    {
        // A degenerate triangle has a zero normal and reduces to its edges.
        var plane = new Plane(a, b, c);
        if (plane.Normal != Vector3.Zero)
        {
            Vector3 projected = plane.Project(point);
            Vector3 weights = Geometry3D.GetTriangleBarycentricCoords(projected, a, b, c);
            if (weights.X >= 0 && weights.Y >= 0 && weights.Z >= 0) return point.DistanceTo(projected);
        }
        return Math.Min(Edge(a, b), Math.Min(Edge(b, c), Edge(c, a)));

        float Edge(Vector3 from, Vector3 to) => point.DistanceTo(Geometry3D.GetClosestPointToSegment(point, from, to));
    }

    private static string SkipReason(uint type) => type switch
    {
        4 or 5 => "unsupported character geometry or placement",
        7 or 15 => "planar bounds without height",
        8 => "box, mesh frame unconfirmed",
        11 or 20 => "no geometry",
        16 or 17 => "animated tracks",
        _ => "unsupported"
    };

    internal static (IReadOnlyList<ScenePoint> Points, Aabb Bounds) Build(Node3D parent, string directory, string scenePath)
    {
        using var scenes = VfsArchive.Open(Path.Combine(directory, "Scenes.vfs"), useCp1251: true);
        using var actors = VfsArchive.Open(Path.Combine(directory, "Actors.vfs"), useCp1251: true);
        using var geometries = VfsArchive.Open(Path.Combine(directory, "Geometries.vfs"), useCp1251: true);
        using var textures = VfsArchive.Open(Path.Combine(directory, "Textures.vfs"), useCp1251: true);
        SceneDeclarations scene = new SceneReader(scenes, actors).Read(scenePath);
        var textureCache = new Dictionary<string, (ImageTexture Texture, bool HasTransparentTexels)?>(StringComparer.OrdinalIgnoreCase);
        var materials = new Dictionary<(string Name, bool IsSelfLit), StandardMaterial3D>();
        var objects = new List<(string Key, MeshInstance3D Instance)>();
        int selfLitCount = 0, alphaTestedCount = 0;
        int remainingSize = MaxRoomSize;
        int meshCount = 0, surfaceCount = 0, vertexCount = 0, triangleCount = 0;
        int loadedCount = 0, missingCount = 0, characterCount = 0;
        int collisionTriangleCount = 0, lightCount = 0, doorCount = 0;
        Aabb? bounds = null;
        var skipped = new Dictionary<uint, int>();

        if (scene.Ambient is { } ambient) AddAmbient(parent, ambient);
        foreach (SceneLevel level in scene.Levels) AddMesh(level.GeometryName, isLevel: true);
        foreach (SceneActorDeclaration declaration in scene.Actors)
        {
            SceneActor actor = declaration.Actor;
            if (actor.Light is { } light)
            {
                lightCount += actor.LightPositions.Count;
                if (lightCount > MaxLightCount)
                    throw new UnsupportedFormatException("Too many lights in the room.");
                OmniLight3D[] sources = [.. actor.LightPositions.Select(position => AddLight(parent, light, position))];
                if (declaration.Extras is { } extras && extras.Equals("light_fire.xml", StringComparison.OrdinalIgnoreCase))
                    parent.AddChild(new FireFlicker { Lights = sources });
            }
            else if (actor.RecordType == 0) AddMesh(actor.GeometryName!, actorName: declaration.Name);
            else if (actor.RecordType == 6) AddMesh(actor.GeometryName!, door: declaration);
            else
            {
                if (actor.RecordType is 4 or 5 && scenePath.EndsWith(".isc", StringComparison.OrdinalIgnoreCase) &&
                    TryAddCharacter(declaration)) continue;
                // Placement is not stored in scene coordinates (or not parsed yet): do not guess.
                skipped.TryGetValue(actor.RecordType, out int count);
                skipped[actor.RecordType] = count + 1;
            }
        }
        ExcludeNearCasters();
        RoomFires.Add(parent, directory, scene);
        foreach ((uint type, int count) in skipped.OrderBy(pair => pair.Key))
            GD.Print($"skipped actor type={type} ({SkipReason(type)}) count={count}");
        if (bounds == null) throw new UnsupportedFormatException("Scene has no render geometry.");
        GD.Print($"scene={JsonSerializer.Serialize(scenePath)} levels={scene.Levels.Count} actors={scene.Actors.Count} points={scene.Points.Count} " +
            $"lights={lightCount} doors={doorCount} characters={characterCount} " +
            $"meshes={meshCount} surfaces={surfaceCount} vertices={vertexCount} triangles={triangleCount} " +
            $"textures_loaded={loadedCount} textures_missing={missingCount} " +
            $"collision_shapes={meshCount - characterCount} static_collision_triangles={collisionTriangleCount}");
        GD.Print($"aabb_min={bounds.Value.Position} aabb_max={bounds.Value.End}");
        if (missingCount != 0) throw new KeyNotFoundException("Missing room textures.");
        return (scene.Points, bounds.Value);

        bool TryAddCharacter(SceneActorDeclaration declaration)
        {
            MeshInstance3D? character = RoomCharacter.Build(declaration, actors, geometries,
                name => MaterialFor(name, false), ref remainingSize);
            if (character == null) return false;
            parent.AddChild(character);
            // Keep spawn bounds tied to solid geometry. Characters have no collision yet.
            var mesh = (ArrayMesh)character.Mesh;
            for (int i = 0; i < mesh.GetSurfaceCount(); i++)
            {
                vertexCount += mesh.SurfaceGetArrayLen(i);
                triangleCount += mesh.SurfaceGetArrayIndexLen(i) / 3;
                if (mesh.SurfaceGetMaterial(i) is StandardMaterial3D { Transparency: BaseMaterial3D.TransparencyEnum.AlphaScissor })
                    alphaTestedCount++;
            }
            surfaceCount += mesh.GetSurfaceCount();
            meshCount++;
            characterCount++;
            return true;
        }

        void AddMesh(string key, bool isLevel = false, SceneActorDeclaration? door = null, string? actorName = null)
        {
            VfsEntry entry = geometries.GetEntry(key);
            byte[] bytes = Read(geometries, entry, StaticMeshParser.MaxSize, ref remainingSize);
            StaticMesh geometry = door == null
                ? StaticMeshParser.Parse(bytes, entry.Path, entry.Offset)
                : DoorMeshParser.Parse(bytes, entry.Path, entry.Offset);
            if (geometry.Groups.Count == 0) return;
            using var mesh = new ArrayMesh();
            foreach (MeshGroup group in geometry.Groups)
            {
                StandardMaterial3D material = MaterialFor(group.TextureName, group.Layout == SelfLitLayout);
                if (material.EmissionEnabled) selfLitCount++;
                if (material.Transparency == BaseMaterial3D.TransparencyEnum.AlphaScissor) alphaTestedCount++;
                RoomGeometry.AddSurface(mesh, group, material);
                vertexCount += group.Positions.Count;
                triangleCount += group.TriangleCount;
            }
            Aabb box = mesh.GetAabb();
            if (door == null)
            {
                var instance = new MeshInstance3D { Mesh = mesh };
                if (!isLevel) objects.Add((key, instance));
                parent.AddChild(instance);
                collisionTriangleCount += RoomGeometry.AddCollision(parent, mesh, isLevel);
                // ENG-33 D1-D: the use key finds scripted objects by the actor name on their collision body.
                if (actorName != null) parent.GetChild(parent.GetChildCount() - 1).SetMeta(ActorMeta, actorName);
            }
            else
            {
                RoomDoor body = RoomDoor.Add(parent, mesh, door);
                box = body.Bounds;
                doorCount++;
            }
            bounds = bounds?.Merge(box) ?? box;
            surfaceCount += mesh.GetSurfaceCount();
            meshCount++;
        }

        StandardMaterial3D MaterialFor(string? name, bool isSelfLit)
        {
            // Layout 0 has no key. Share one plain material across such groups.
            (string, bool) key = (name?.ToUpperInvariant() ?? string.Empty, isSelfLit);
            if (materials.TryGetValue(key, out StandardMaterial3D? existing)) return existing;
            var material = RoomTexture.Material(name == null ? null : TextureFor(name));
            materials.Add(key, material);
            if (isSelfLit && material.AlbedoTexture != null)
            {
                material.EmissionEnabled = true;
                // The default operator adds this color to the texture.
                material.Emission = Colors.Black;
                material.EmissionTexture = material.AlbedoTexture;
            }
            return material;
        }

        (ImageTexture Texture, bool HasTransparentTexels)? TextureFor(string name)
        {
            if (textureCache.TryGetValue(name, out var cached)) return cached;
            (ImageTexture, bool)? texture = null;
            try
            {
                VfsEntry entry = textures.GetEntry(name);
                texture = RoomTexture.Load(Read(textures, entry, MaxTextureSize, ref remainingSize));
                loadedCount++;
            }
            catch (KeyNotFoundException)
            {
                GD.Print($"Missing texture {JsonSerializer.Serialize(name)}");
                missingCount++;
            }
            textureCache.Add(name, texture);
            return texture;
        }

        // ENG-31b: a lamp would project giant silhouettes of itself from its own light. Each
        // object with a triangle within NearCasterMeters of a light stops casting that light's
        // shadows, and keeps casting for the others. Godot filters casters by render layer, so
        // each distinct set of nearby lights takes one layer. Objects beyond the available
        // layers cast no shadows at all.
        void ExcludeNearCasters()
        {
            OmniLight3D[] lights = [.. parent.GetChildren().OfType<OmniLight3D>()];
            var layers = new Dictionary<string, uint>(StringComparer.Ordinal);
            int nearCount = 0, shadowlessCount = 0;
            foreach ((string key, MeshInstance3D instance) in objects)
            {
                Aabb reach = instance.GetAabb().Grow(NearCasterMeters);
                Vector3[]? faces = null;
                var owners = new List<int>();
                for (int i = 0; i < lights.Length; i++)
                {
                    if (!reach.HasPoint(lights[i].Position)) continue;
                    faces ??= instance.Mesh.GetFaces();
                    if (IsNear(faces, lights[i].Position)) owners.Add(i);
                }
                if (owners.Count == 0) continue;
                nearCount++;
                string ownerKey = string.Join(',', owners);
                GD.Print($"near_light_caster mesh={JsonSerializer.Serialize(key)} lights={ownerKey}");
                if (!layers.TryGetValue(ownerKey, out uint layer))
                {
                    if (layers.Count == MaxCasterLayerCount)
                    {
                        instance.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
                        shadowlessCount++;
                        continue;
                    }
                    layer = 2u << layers.Count;
                    layers.Add(ownerKey, layer);
                    foreach (int i in owners) lights[i].ShadowCasterMask &= ~layer;
                }
                instance.Layers = layer;
            }
            GD.Print($"lighting self_lit_surfaces={selfLitCount} alpha_tested_surfaces={alphaTestedCount} " +
                $"near_light_casters={nearCount} caster_layers={layers.Count} shadowless_casters={shadowlessCount}");
        }

        static bool IsNear(Vector3[] faces, Vector3 point)
        {
            for (int i = 0; i + 2 < faces.Length; i += 3)
                if (DistanceToTriangle(point, faces[i], faces[i + 1], faces[i + 2]) <= NearCasterMeters) return true;
            return false;
        }
    }

    internal static byte[] Read(VfsArchive archive, VfsEntry entry, int limit, ref int remainingSize)
    {
        if (entry.Size > limit || entry.Size > remainingSize)
            throw new UnsupportedFormatException("Room data exceeds the size limit.", entry.Path, entry.Offset);
        remainingSize -= (int)entry.Size;
        var bytes = new byte[entry.Size];
        archive.ReadPrefix(entry.Path, bytes);
        return bytes;
    }
}
