using Godot;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Heads;
using OpenPathologic.Formats.Meshes;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Runtime;
using System.Buffers.Binary;
using Position = System.Numerics.Vector3;
using UV = System.Numerics.Vector2;

namespace OpenPathologic.Godot;

internal static class RoomSelfCheck
{
    internal static void CheckScript(Node3D parent)
    {
        CheckCopies();
        CheckShapes();
        var point = new ScenePoint("test", new Position(100, 0, 200), Position.UnitZ);
        var services = new RoomScriptServices(parent, "test.isc", [point]);
        ScriptHost host = services.Host;
        int handle = 0;
        host.Run(new SceneScript(() =>
        {
            ScenePoint locator = services.GetLocator(services.Self, point.Name)
                ?? throw new InvalidOperationException("Missing synthetic locator.");
            handle = services.AddActor("test", services.Self, locator.Position, locator.Direction, "test.xml");
            host.SetTimeEvent(1, 1);
            host.Hold();
        }, (id, hours) =>
        {
            if (id != 1 || hours != 1) throw new InvalidOperationException("Unexpected synthetic time event.");
            services.RemoveActor(handle);
            host.AddMessage(1, 2, hours);
            host.SendWorldWndMessage(3);
        }));
        Node3D marker = parent.GetChild<Node3D>(-1);
        if (marker.Position != new Vector3(1, 0, -2) ||
            marker.GetChild<MeshInstance3D>(0).Mesh is not CapsuleMesh ||
            marker.GetChild<Label3D>(1).Text != "test")
            throw new InvalidOperationException("Unexpected actor marker.");
        services.Advance(TimeSpan.FromHours(1));
        if (GodotObject.IsInstanceValid(marker)) throw new InvalidOperationException("Actor removal failed.");
        services.RemoveActor(services.AddBlankActor(services.Self, point.Name, "test.bin"));
    }

    // ENG-175: a model that was only turned and moved is found with its place; one that was mirrored or bent is another shape.
    private static void CheckShapes()
    {
        Vector3[] points = [Vector3.Zero, new(4, 0, 0), new(0, 2, 0), new(0, 0, 1)];
        Vector3[] normals = [Vector3.Up, Vector3.Right, Vector3.Up, Vector3.Back];
        var place = new Transform3D(new Basis(Vector3.Up, 2.1f), new Vector3(150, 9, -210));
        if (TownShapes.Fit(Model(p => p, n => n), Model(p => place * p, n => place.Basis * n)) is not { } found || !points.All(p => (found * p).DistanceTo(place * p) < 0.001f))
            throw new InvalidOperationException("A copy of a model was not found in its place.");
        if (TownShapes.Fit(Model(p => p, n => n), Model(p => p * new Vector3(-1, 1, 1), n => n * new Vector3(-1, 1, 1))) != null ||
            TownShapes.Fit(Model(p => p, n => n), Model(p => p.Z > 0 ? p + Vector3.Up * 0.05f : p, n => n)) != null ||
            TownShapes.Fit(Model(p => p, n => n), Model(p => p, n => n == Vector3.Back ? Vector3.Forward : n)) != null)
            throw new InvalidOperationException("A different model was taken for a copy.");

        TownFiles.Surface[] Model(Func<Vector3, Vector3> point, Func<Vector3, Vector3> normal) =>
            [new TownFiles.Surface(null!, new RoomGeometry.SurfaceArrays([.. points.Select(point)], [.. normals.Select(normal)], [], [0, 1, 2, 0, 2, 3]))];
    }

    // ENG-174: exact copies of a vertex are joined; one that differs in any of its three parts is not, and every corner stays as it was.
    private static void CheckCopies()
    {
        Vector3 a = Vector3.Zero, b = Vector3.Right, c = Vector3.Up, up = Vector3.Up, back = Vector3.Back;
        var source = new RoomGeometry.SurfaceArrays([a, b, c, a, b, a, a], [up, up, up, up, back, up, up],
            [Vector2.Zero, Vector2.Zero, Vector2.Zero, Vector2.Zero, Vector2.Zero, Vector2.One, Vector2.Zero], [0, 1, 2, 3, 4, 5, 6, 2, 1]);
        RoomGeometry.SurfaceArrays joined = RoomGeometry.JoinCopies(source);
        if (joined.Vertices.Length != 5 || joined.Normals.Length != 5 || joined.UVs.Length != 5 || !Corners(joined).SequenceEqual(Corners(source)))
            throw new InvalidOperationException("Joining the copies of a vertex changed the surface.");
        RoomGeometry.SurfaceArrays plain = RoomGeometry.JoinCopies(new RoomGeometry.SurfaceArrays([a, b, a], [], [], [0, 1, 2]));
        if (plain.Vertices.Length != 2 || plain.Normals.Length != 0 || plain.UVs.Length != 0 || !plain.Indices.SequenceEqual([0, 1, 0]))
            throw new InvalidOperationException("A surface without normals was joined wrongly.");

        static IEnumerable<(Vector3, Vector3, Vector2)> Corners(RoomGeometry.SurfaceArrays each) => each.Indices.Select(i => (each.Vertices[i], each.Normals[i], each.UVs[i]));
    }

    internal static void CheckRoom(Node3D parent)
    {
        RoomDoor door = parent.GetChildren().OfType<RoomDoor>().Single();
        Aabb box = door.Bounds;
        Vector3 center = box.GetCenter();
        GD.Print($"door_closed={door.Transform} min_m={box.Position} max_m={box.End}");
        if (!door.Basis.IsEqualApprox(Basis.Identity) ||
            door.Position.DistanceTo(new Vector3(-1.101912f, 4.768517f, 0.313613f)) > 0.0001f ||
            center.DistanceTo(new Vector3(-1.09445f, 4.74424f, 0.31361f)) > 0.0001f ||
            box.Size.DistanceTo(new Vector3(0.862f, 2.088f, 0.042f)) > 0.0001f)
            throw new InvalidOperationException("Unexpected closed door placement.");

        CheckFrame(RoomGeometry.LevelLayer, new Vector4(5.955f, 4.545f, 0.074f, 4.826f));
        CheckFrame(RoomGeometry.LevelLayer | RoomGeometry.ObjectLayer, new Vector4(0.205f, -0.105f, 0.074f, 0.036f));
        OmniLight3D[] lights = parent.GetChildren().OfType<OmniLight3D>().ToArray();
        var environment = parent.GetChildren().OfType<WorldEnvironment>().Single().Environment;
        GD.Print($"lights={lights.Length} ambient={environment.AmbientLightColor}");
        foreach (OmniLight3D light in lights)
            GD.Print($"light_m={light.Position} rgb={light.LightColor.ToHtml(false)} range_m={light.OmniRange}");
        if (lights.Length != 8 || environment.AmbientLightSource != global::Godot.Environment.AmbientSource.Color ||
            environment.AmbientLightEnergy != 0.65f || !environment.AmbientLightColor.IsEqualApprox(Color.Color8(15, 15, 15)) ||
            lights.Any(light => Math.Abs(light.OmniRange - 16.393597f) > 0.0001f || !light.ShadowEnabled ||
                light.LightEnergy != 0.5f || light.LightSize != 0 ||
                Math.Abs(light.OmniAttenuation - 0.399614f) > 0.00001f))
            throw new InvalidOperationException("Unexpected room lighting.");

        int shadedCount = 0;
        int emissiveCount = 0;
        int alphaTestedCount = 0;
        var instances = parent.FindChildren("*", nameof(MeshInstance3D), owned: false);
        foreach (MeshInstance3D instance in instances.OfType<MeshInstance3D>())
        {
            Mesh mesh = instance.Mesh;
            for (int i = 0; i < mesh.GetSurfaceCount(); i++)
            {
                if (mesh.SurfaceGetMaterial(i) is not StandardMaterial3D { ShadingMode: BaseMaterial3D.ShadingModeEnum.PerPixel } material)
                    throw new InvalidOperationException("Expected per-pixel room shading.");
                if (material.EmissionEnabled && material.EmissionTexture != null) emissiveCount++;
                if (material.Transparency == BaseMaterial3D.TransparencyEnum.AlphaScissor) alphaTestedCount++;
                shadedCount++;
            }
        }
        if (shadedCount != 214) throw new InvalidOperationException("Unexpected shaded surface count.");
        if (emissiveCount != 1) throw new InvalidOperationException("Expected one luminous lamp surface.");
        // The microscope's mostly transparent micro_s# overlay.
        if (alphaTestedCount != 1) throw new InvalidOperationException("Expected one alpha-tested surface.");

        // Match the independent archive survey within one millimetre, regardless of node order.
        // Layers follow actor order: chandelier, three sconces, then the kerosene lamp.
        Color groupColor = Color.Color8(150, 133, 103);
        CheckLight(new(-2.265f, 3.146f, -0.134f), Color.Color8(150, 122, 122), excludedLayer: 8);
        CheckLight(new(2.686f, 3.183f, -4.752f), groupColor, excludedLayer: 16);
        CheckLight(new(4.183f, 5.823f, -3.957f), groupColor);
        CheckLight(new(0.975f, 3.160f, 1.920f), groupColor, excludedLayer: 4);
        CheckLight(new(-3.767f, 4.906f, -4.205f), groupColor, excludedLayer: 32);
        CheckLight(new(-1.097f, 6.109f, -0.382f), groupColor);
        CheckLight(new(2.861f, 6.004f, 0.622f), groupColor);
        CheckLight(new(0.184f, 2.999f, -3.336f), Color.Color8(200, 177, 137), excludedLayer: 2);
        string[] fixtures = [.. instances.OfType<MeshInstance3D>().Where(instance => instance.Layers != 1)
            .Select(instance => $"{instance.Layers}:{instance.Mesh.GetSurfaceCount()}")];
        if (!fixtures.SequenceEqual(["2:3", "4:3", "8:3", "16:3", "32:2"]))
            throw new InvalidOperationException("Unexpected near-light caster layers.");

        void CheckLight(Vector3 position, Color color, uint excludedLayer = 0)
        {
            if (!lights.Any(light => light.Position.DistanceTo(position) < 0.001f &&
                light.LightColor.IsEqualApprox(color) && light.ShadowCasterMask == ~excludedLayer))
                throw new InvalidOperationException("Unexpected room light position, color or caster mask.");
        }

        void CheckFrame(uint mask, Vector4 expected)
        {
            var gaps = new Vector4(Gap(Vector3.Left, box.Size.X), Gap(Vector3.Right, box.Size.X),
                Gap(Vector3.Down, box.Size.Y), Gap(Vector3.Up, box.Size.Y));
            GD.Print($"frame_mask={mask} left_right_bottom_top_cm={gaps}");
            if ((gaps - expected).Length() > 0.05f)
                throw new InvalidOperationException("Unexpected door clearance.");

            float Gap(Vector3 direction, float size)
            {
                using var ray = PhysicsRayQueryParameters3D.Create(center, center + direction * 2, mask);
                using var hit = parent.GetWorld3D().DirectSpaceState.IntersectRay(ray);
                if (hit.Count == 0) throw new InvalidOperationException("Missing door frame.");
                return (center.DistanceTo(hit["position"].AsVector3()) - size / 2) * RoomGeometry.UnitsPerMeter;
            }
        }
    }

    private static void CheckCharacter()
    {
        var joint = new SkinnedBone(-1, [], [], System.Numerics.Matrix4x4.CreateTranslation(3, 138, 5), null);
        var body = new SkinnedMesh("body.tex", [Position.Zero, Position.UnitX, Position.UnitY],
            [Position.UnitZ, Position.UnitZ, Position.UnitZ], [UV.Zero, UV.UnitX, UV.UnitY],
            [0, 1, 2], [], [joint], [], [], 0);
        var part = new HeadPart([new(0, 0, 4.291f), new(0, -1, 4.291f), new(0, 0, 5.291f), new(0, -1, 5.291f)],
            [UV.Zero, UV.UnitX, -UV.UnitY, new(1, -1)], [0, 1, 2, 2, 1, 3],
            [new(0, 1, "face.tex"), new(3, 0, null), new(3, 1, "hair.tex")], [], new HeadRig([], [], [], []));
        var pose = new Transform3D(Basis.Identity, Vector3.Right);
        var names = new List<string?>();
        MeshInstance3D character = RoomCharacter.Create(body, new HeadMesh([part]), 150, pose, key =>
        {
            names.Add(key);
            return RoomTexture.Material(null);
        });
        try
        {
            Mesh mesh = character.Mesh;
            if (character.Transform != pose || HeadFace.Of(character) == null || mesh.GetSurfaceCount() != 3 ||
                !names.SequenceEqual(["body.tex", "face.tex", "hair.tex"]))
                throw new InvalidOperationException("Unexpected character surfaces.");
            using var face = mesh.SurfaceGetArrays(1);
            using var hair = mesh.SurfaceGetArrays(2);
            Vector3[] vertices = face[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            Vector3 normal = face[(int)Mesh.ArrayType.Normal].AsVector3Array()[0];
            if (!vertices[0].IsEqualApprox(new Vector3(0.03f, 1.5f, -0.07f)) ||
                normal.Dot(Vector3.Forward) < 0.99f ||
                (vertices[1] - vertices[0]).Cross(vertices[2] - vertices[0]).Dot(normal) >= 0 ||
                !vertices.Contains(hair[(int)Mesh.ArrayType.Vertex].AsVector3Array()[0]) ||
                hair[(int)Mesh.ArrayType.TexUV].AsVector2Array()[0] != Vector2.Up)
                throw new InvalidOperationException("Unexpected character head placement, winding or UVs.");
        }
        finally
        {
            character.Free();
        }
    }

    internal static (IReadOnlyList<ScenePoint> Points, Aabb Bounds) Build(Node3D parent)
    {
        CheckCharacter();
        var start = new ScenePoint("pt_birth_test", new Position(100, 20, 300), Position.UnitZ);
        if (RoomGeometry.CameraTransform(start) is not { } camera ||
            camera.Origin != new Vector3(1, 0.2f, -3) || -camera.Basis.Z != Vector3.Forward)
            throw new InvalidOperationException("Unexpected camera transform.");

        RoomBuilder.AddAmbient(parent, new Position(1, 2, 3));
        RoomBuilder.AddLight(parent, new SceneLight(0xff123456, 0.0001f, 0.2f, 200, 1), start.Position);
        OmniLight3D light = parent.GetChildren().OfType<OmniLight3D>().Single();
        if (light.Position != camera.Origin || light.OmniRange != 2 || !light.ShadowEnabled ||
            light.LightEnergy != 0.5f || light.LightSize != 0 ||
            // ENG-31d: 8192 atlas and medium soft-shadow filtering (project.godot).
            ProjectSettings.GetSetting("rendering/lights_and_shadows/positional_shadow/atlas_size").AsInt32() != 8192 ||
            ProjectSettings.GetSetting("rendering/lights_and_shadows/positional_shadow/soft_shadow_filter_quality").AsInt32() != 3 ||
            Math.Abs(light.OmniAttenuation - 0.325877f) > 0.00001f ||
            !light.LightColor.IsEqualApprox(Color.Color8(18, 52, 86)) ||
            !parent.GetChildren().OfType<WorldEnvironment>().Single().Environment.AmbientLightColor
                .IsEqualApprox(Color.Color8(1, 2, 3)))
            throw new InvalidOperationException("Unexpected synthetic light or ambient.");

        var loaded = RoomTexture.Load(PartialDds());
        using ImageTexture texture = loaded.Texture;
        if (texture.GetWidth() != 8 || texture.GetHeight() != 8 || texture.HasMipmaps() || loaded.HasTransparentTexels)
            throw new InvalidOperationException("Unexpected texture dimensions, mip chain or transparency.");
        // Equal endpoints select the three-color block mode, where index 3 is transparent black.
        byte[] cutout = PartialDds();
        BinaryPrimitives.WriteUInt32LittleEndian(cutout.AsSpan(132), uint.MaxValue);
        var punched = RoomTexture.Load(cutout);
        punched.Texture.Dispose();
        if (!punched.HasTransparentTexels)
            throw new InvalidOperationException("Expected transparent DXT1 texels.");
        Vector3 x = Vector3.Right, z = Vector3.Back;
        if (!Mathf.IsEqualApprox(RoomBuilder.DistanceToTriangle(new Vector3(0.2f, 0.5f, 0.2f), Vector3.Zero, x, z), 0.5f) ||
            !Mathf.IsEqualApprox(RoomBuilder.DistanceToTriangle(2 * x, Vector3.Zero, x, z), 1) ||
            !Mathf.IsEqualApprox(RoomBuilder.DistanceToTriangle(x + Vector3.Up, Vector3.Zero, x, 2 * x), 1))
            throw new InvalidOperationException("Unexpected point to triangle distance.");
        using var material = new StandardMaterial3D { AlbedoTexture = texture };
        using var mesh = new ArrayMesh();
        var group = new MeshGroup(0, 1, "test.tex", false,
            [Position.UnitZ, Position.UnitZ + Position.UnitX, Position.UnitZ + Position.UnitY],
            [Position.UnitZ, Position.UnitZ, Position.UnitZ],
            [new UV(float.NaN, 2), new UV(-1, float.PositiveInfinity), UV.One], [0, 1, 2]);
        RoomGeometry.AddSurface(mesh, group, material);
        RoomGeometry.AddSurface(mesh, group, material);
        using var arrays = mesh.SurfaceGetArrays(1);
        Vector3[] vertices = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
        Vector3[] normals = arrays[(int)Mesh.ArrayType.Normal].AsVector3Array();
        Vector2[] coordinates = arrays[(int)Mesh.ArrayType.TexUV].AsVector2Array();
        int[] indices = arrays[(int)Mesh.ArrayType.Index].AsInt32Array();
        if (mesh.GetSurfaceCount() != 2 || mesh.SurfaceGetMaterial(1) != material ||
            !indices.SequenceEqual([0, 1, 2]) || vertices[0] != Vector3.Forward / 100 ||
            normals[0].Dot(Vector3.Forward) < 0.99f ||
            (vertices[1] - vertices[0]).Cross(vertices[2] - vertices[0]).Dot(normals[0]) >= 0 ||
            coordinates[0] != new Vector2(0, 2) || coordinates[1] != new Vector2(-1, 0))
            throw new InvalidOperationException("Unexpected mesh winding, coordinates or material.");

        // Two walls and a 10 cm step, in file coordinates.
        using var corridor = new ArrayMesh();
        AddQuad(200, 200, 200, 0);
        AddQuad(200, 0, 380, 0);
        AddQuad(380, 0, 380, 10);
        AddQuad(380, 10, 500, 10);
        AddQuad(500, 10, 500, 200);
        if (RoomGeometry.AddCollision(parent, corridor) != 10)
            throw new InvalidOperationException("Unexpected collision triangle count.");
        return ([start with { Name = "pt_door1", Direction = Position.UnitX }, start], corridor.GetAabb());

        void AddQuad(float startZ, float startY, float endZ, float endY)
        {
            var quad = new MeshGroup(0, 0, null, false,
                [new(0, startY, startZ), new(0, endY, endZ), new(200, endY, endZ), new(200, startY, startZ)],
                [], [], [0, 1, 2, 0, 2, 3]);
            RoomGeometry.AddSurface(corridor, quad, material);
        }
    }

    private static void CheckStarts(Node3D parent)
    {
        var bounds = new Aabb(new Vector3(0, 0, -5), new Vector3(2, 2, 3));
        var entry = new ScenePoint("PT_DOOR1", new Position(100, 10, 300), Position.UnitX);
        var outside = entry with { Name = "pt_birth_outside", Position = new Position(500, 10, 300) };
        var birth = entry with { Name = "birth", Position = new Position(100, 10, 250) };
        Transform3D marker = RoomPlayer.FindStart(parent, [birth, outside, entry], bounds);
        if (!marker.Origin.IsEqualApprox(new Vector3(1, 0, -3)) || !(-marker.Basis.Z).IsEqualApprox(Vector3.Right))
            throw new InvalidOperationException("Expected the first supported door entry.");
        if (!RoomPlayer.FindStart(parent, [birth], bounds).Origin.IsEqualApprox(new Vector3(1, 0, -2.5f)))
            throw new InvalidOperationException("Expected the generic birth point.");
        Transform3D center = RoomPlayer.FindStart(parent, [entry with { Direction = Position.UnitY }], bounds);
        if (!center.Origin.IsEqualApprox(new Vector3(1, 0, -3.5f)) || center.Basis != Basis.Identity)
            throw new InvalidOperationException("Expected a spawn below the center of the bounds.");
        try
        {
            RoomPlayer.FindStart(parent, [], new Aabb(Vector3.Zero, Vector3.One));
            throw new InvalidOperationException("Accepted a start without a floor.");
        }
        catch (UnsupportedFormatException)
        {
            // The corridor lies entirely at negative Z.
        }
    }

    internal static async Task CheckWalk(RoomPlayer player)
    {
        Node3D parent = player.GetParent<Node3D>();
        CheckStarts(parent);
        Camera3D camera = player.GetViewport().GetCamera3D();
        if (!player.Position.IsEqualApprox(new Vector3(1, 0, -3)) ||
            !camera.GlobalPosition.IsEqualApprox(new Vector3(1, 1.65f, -3)) || !Mathf.IsEqualApprox(camera.Fov, 83.27f) ||
            !(-camera.GlobalBasis.Z).IsEqualApprox(Vector3.Forward))
            throw new InvalidOperationException("Unexpected player spawn or eye position.");
        await RoomWalkCheck.Run(player);
        if (Math.Abs(player.Position.Y - 0.1f) > 0.01f)
            throw new InvalidOperationException("Player failed to climb the step.");

        // A quarter turn maps the long +Z edge to +X before the hinge moves.
        var matrix = System.Numerics.Matrix4x4.CreateRotationY(Mathf.Pi / 2);
        matrix.Translation = new Position(100, 100, 330);
        var actor = new SceneActor(6, matrix.Translation, "test.mesh", new Position(50, 2, 100), null, matrix, [])
        {
            Door = new SceneDoor(Position.UnitX, -Position.UnitZ, Position.UnitY, new Position(50, 0, 330),
                Position.UnitY, -Position.UnitZ, Mathf.Pi / 2, -Mathf.Pi / 2)
        };
        using var mesh = new BoxMesh { Size = new Vector3(0.04f, 2, 1) };
        var collapsed = actor with { DoorTransform = System.Numerics.Matrix4x4.CreateScale(1, 0, 1) };
        try
        {
            RoomDoor.Add(parent, mesh, new SceneActorDeclaration("collapsed", collapsed));
            throw new InvalidOperationException("Accepted a door with a collapsed basis.");
        }
        catch (UnsupportedFormatException)
        {
            // A degenerate transform cannot drive a solid body.
        }
        RoomDoor door = RoomDoor.Add(parent, mesh, new SceneActorDeclaration("test", actor));
        if (!door.Basis.X.IsEqualApprox(Vector3.Back) || !door.Basis.Z.IsEqualApprox(Vector3.Left) ||
            !door.Position.IsEqualApprox(new Vector3(1, 1, -3.3f)))
            throw new InvalidOperationException("Unexpected synthetic door transform.");
        Transform3D closed = door.Transform;
        var scaled = System.Numerics.Matrix4x4.CreateScale(1, 1, 1.25f) * matrix;
        scaled.Translation += new Position(500, 0, 0);
        RoomDoor other = RoomDoor.Add(parent, mesh, new SceneActorDeclaration("other", actor with { DoorTransform = scaled }));
        Transform3D otherClosed = other.Transform;
        // Look diagonally along the open side of the corridor. The end walls
        // would occlude a straight-on ray at this distance.
        player.Position = new Vector3(3, 0, -2.5f);
        player.LookAt(new Vector3(1, 0, -3.3f));
        await player.ToSignal(player.GetTree(), SceneTree.SignalName.PhysicsFrame);
        using var ray = PhysicsRayQueryParameters3D.Create(camera.GlobalPosition,
            camera.GlobalPosition - camera.GlobalBasis.Z * 3, RoomGeometry.SolidLayers);
        using var hit = player.GetWorld3D().DirectSpaceState.IntersectRay(ray);
        if (hit.Count == 0 || hit["collider"].AsGodotObject() != door)
            throw new InvalidOperationException("Expected a clear sightline to the distant door.");
        if (player.TryUseDoor()) throw new InvalidOperationException("Used a distant door.");
        player.Position = new Vector3(1, 0.01f, -2.5f);
        player.Velocity = Vector3.Zero;
        await RoomWalkCheck.CheckDoor(player, door);
        using var edgeRay = PhysicsRayQueryParameters3D.Create(other.Position + new Vector3(0.6f, 0, 1),
            other.Position + new Vector3(0.6f, 0, -1), RoomGeometry.DoorLayer);
        using var edge = player.GetWorld3D().DirectSpaceState.IntersectRay(edgeRay);
        if (!other.Transform.IsEqualApprox(otherClosed) || !Mathf.IsEqualApprox(other.Bounds.Size.X, 1.25f) ||
            !Mathf.IsEqualApprox(other.GetChild<MeshInstance3D>(0).Scale.Z, 1.25f) ||
            edge.Count == 0 || edge["collider"].AsGodotObject() != other)
            throw new InvalidOperationException("Unexpected placement or collision on the second door.");
        if (!door.Position.IsEqualApprox(new Vector3(0.5f, 1, -3.8f)))
            throw new InvalidOperationException("Door missed the expected hinge arc.");

        player.Position = new Vector3(1, 0, -2.5f);
        player.LookAt(new Vector3(door.Position.X, 0, door.Position.Z));
        if (!player.TryUseDoor()) throw new InvalidOperationException("Could not close the synthetic door.");
        int ticks = Engine.PhysicsTicksPerSecond;
        for (int i = 0; i < ticks; i++)
        {
            await player.ToSignal(player.GetTree(), SceneTree.SignalName.PhysicsFrame);
            // At 180 degrees per second the leaf should be halfway through the arc after 0.25 s.
            if (i + 1 == ticks / 4 && door.Position.DistanceTo(new Vector3(0.85355f, 1, -3.65355f)) > 0.04f)
                throw new InvalidOperationException("Unexpected intermediate door pose.");
        }
        if (!door.Transform.IsEqualApprox(closed))
            throw new InvalidOperationException("Door did not return to its closed pose.");

        // The near corridor wall at Z = -2 lies between the eye and a door within reach.
        player.Position = new Vector3(1, 0, -1.65f);
        player.Rotation = Vector3.Zero;
        if (player.TryUseDoor()) throw new InvalidOperationException("Used a door through a wall.");

        player.Position = new Vector3(1, 0.1f, -4.2f);
        player.Rotation = Vector3.Up * Mathf.Pi;
        if (!player.TryUseDoor()) throw new InvalidOperationException("Could not use the door from the other side.");
        for (int i = 0; i < Engine.PhysicsTicksPerSecond; i++)
            await player.ToSignal(player.GetTree(), SceneTree.SignalName.PhysicsFrame);
        if (!door.Position.IsEqualApprox(new Vector3(0.5f, 1, -2.8f)))
            throw new InvalidOperationException("Expected the opposite swing limit.");

        door.Free();
        RoomDoor lockedDoor = RoomDoor.Add(parent, mesh, new SceneActorDeclaration("locked", actor) { IsLocked = true });
        await player.ToSignal(player.GetTree(), SceneTree.SignalName.PhysicsFrame);
        ray.From = camera.GlobalPosition;
        ray.To = ray.From - camera.GlobalBasis.Z;
        using var lockedHit = player.GetWorld3D().DirectSpaceState.IntersectRay(ray);
        if (lockedHit.Count == 0 || lockedHit["collider"].AsGodotObject() != lockedDoor)
            throw new InvalidOperationException("Expected the locked door within one metre of the eye.");
        if (player.TryUseDoor()) throw new InvalidOperationException("Used a locked door.");
    }

    // 8x8 DXT1 with a 4x4 mip but no smaller levels.
    private static byte[] PartialDds()
    {
        byte[] bytes = new byte[128 + 32 + 8];
        void Put(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset), value);
        "DDS "u8.CopyTo(bytes);
        Put(4, 124); Put(8, 0xa1007); Put(12, 8); Put(16, 8); Put(20, 32); Put(28, 2);
        Put(76, 32); Put(80, 4); "DXT1"u8.CopyTo(bytes.AsSpan(84)); Put(108, 0x401008);
        return bytes;
    }
}
