using Godot;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Heads;
using OpenPathologic.Formats.Meshes;
using OpenPathologic.Formats.Motion;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Formats.Vfs;
using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Position = System.Numerics.Vector3;
using UV = System.Numerics.Vector2;

namespace OpenPathologic.Godot;

internal static class RoomCharacter
{
    private const int MaxXmlSize = 1024 * 1024;

    /// <summary>Meta on every figure this class builds (skinned or static), for checks that sweep all characters.</summary>
    internal const string CharacterMeta = "character_figure";

    // Script entry point. The caller parents the returned instance and owns its lifetime. With models, a body without a separate head
    // is prepared once and kept there by the name of its geometry.
    internal static MeshInstance3D? Build(string directory, string name, Position position, Position direction, string extras,
        Dictionary<string, CharacterModel>? models = null, StreetFrameTrace? trace = null)
    {
        using var actors = VfsArchive.Open(Path.Combine(directory, "Actors.vfs"), useCp1251: true);
        using var geometries = VfsArchive.Open(Path.Combine(directory, "Geometries.vfs"), useCp1251: true);
        using var textures = VfsArchive.Open(Path.Combine(directory, "Textures.vfs"), useCp1251: true);
        int remainingSize = RoomBuilder.MaxRoomSize;
        VfsEntry entry = actors.GetEntry(name);
        SceneActor actor = SceneActorParser.Parse(RoomBuilder.Read(actors, entry, StaticMeshParser.MaxSize, ref remainingSize));
        var declaration = new SceneActorDeclaration(name, actor) { Location = new ScenePoint(name, position, direction) };
        return Build(declaration, actors, geometries, MaterialFor, ref remainingSize, extras, models, trace: trace);

        StandardMaterial3D MaterialFor(string? key)
        {
            using var scope = trace?.Measure("texture", key);
            return RoomTexture.Material(key == null ? null :
                RoomTexture.Load(RoomBuilder.Read(textures, textures.GetEntry(key), RoomBuilder.MaxTextureSize, ref remainingSize)));
        }
    }

    internal static MeshInstance3D? Build(SceneActorDeclaration declaration, VfsArchive actors, VfsArchive geometries,
        Func<string?, StandardMaterial3D> materialFor, ref int remainingSize, string? extras = null,
        Dictionary<string, CharacterModel>? models = null, bool isGroundedOnEntry = true, StreetFrameTrace? trace = null)
    {
        MeshInstance3D? figure = BuildFigure(declaration, actors, geometries, materialFor, ref remainingSize, extras, models, trace);
        figure?.SetMeta(CharacterMeta, true);
        if (figure != null && isGroundedOnEntry)
        {
            bool grounded = false;
            figure.TreeEntered += () =>
            {
                if (grounded) return;
                grounded = true;
                Ground(figure);
            };
        }
        return figure;
    }

    // ENG-33 float fix. Hypothesis: the original engine drops a character onto the floor, because several interior
    // locators (pt_Georg 35 cm, pt_katerina 13 cm) lie above the floor while the model's feet are exactly at its origin.
    // Move the figure straight down onto the highest mostly horizontal surface under it, never up and at most MaxDrop.
    internal const float MaxDrop = 0.6f;
    /// <summary>How far over the feet a floor still counts.</summary>
    internal const float FloorReach = 0.05f;
    private const float QuestSlack = 0.05f;

    internal static void Ground(MeshInstance3D figure)
    {
        // Cutscene locators move along their own trajectory and are never snapped.
        if (figure.GetNodeOrNull("Model") != null) return;
        if (figure.GetParent() is not Node3D parent) return;
        Vector3 origin = World(figure).Origin;
        // Quest actors hang under QuestActors, which holds no level mesh: look for the floor in the scene around it. Their script point
        // is also the position the quest checks compare with (1 mm), so only a drop larger than QuestSlack is applied: a smaller one
        // is the locator's own slack, below what a player can see.
        var people = parent as QuestActors;
        float? found = people != null ? people.FloorUnder(figure, origin) : FloorUnder(parent, figure, origin);
        if (found is { } floor && floor < origin.Y && (people == null || origin.Y - floor > QuestSlack))
            figure.Position += Vector3.Down * (origin.Y - floor);
    }

    /// <summary>Height of the highest upward-facing triangle under <paramref name="origin"/> within
    /// <paramref name="maxDrop"/> below it, among the meshes of <paramref name="root"/> other than characters.</summary>
    internal static float? FloorUnder(Node3D root, Node3D figure, Vector3 origin, float maxDrop = MaxDrop) => FloorUnder([root], figure, origin, maxDrop);

    /// <summary>The same among the meshes of several roots.</summary>
    internal static float? FloorUnder(IEnumerable<Node> roots, Node3D figure, Vector3 origin, float maxDrop)
    {
        float? best = null;
        var pending = new Stack<Node>(roots);
        while (pending.Count != 0)
        {
            Node node = pending.Pop();
            if (node == figure) continue;
            // The town has thousands of nodes and hardly any has children, so ask the cheap questions first (ENG-93).
            for (int i = 0, count = node.GetChildCount(); i < count; i++) pending.Push(node.GetChild(i));
            if (node is MeshInstance3D instance && FloorOf(instance, origin, maxDrop) is { } y && (best == null || y > best)) best = y;
        }
        return best;
    }

    /// <summary>Whether a surface with this normal, of any length, is flat enough to stand on.</summary>
    internal static bool IsFloor(Vector3 normal) => MathF.Abs(normal.Y) >= 0.5f * normal.Length();

    /// <summary>Whether a mesh with this box can be the floor under <paramref name="origin"/>.</summary>
    internal static bool IsNear(Aabb box, Vector3 origin, float maxDrop) =>
        !(origin.X < box.Position.X || origin.X > box.End.X || origin.Z < box.Position.Z || origin.Z > box.End.Z ||
            box.End.Y < origin.Y - maxDrop || box.Position.Y > origin.Y + FloorReach);

    private static readonly NodePath Rig = "Rig";

    /// <summary>Height of the floor one mesh gives under <paramref name="origin"/>: none when it is hidden or a character.</summary>
    internal static float? FloorOf(MeshInstance3D instance, Vector3 origin, float maxDrop)
    {
        if (instance is not { Mesh: { } mesh, Visible: true }) return null;
        Transform3D transform = World(instance);
        if (!IsNear(transform * mesh.GetAabb(), origin, maxDrop) || instance.GetNodeOrNull(Rig) != null) return null;
        // Godot keeps the triangle tree of a mesh. Its arrays come back from the graphics card, the whole terrain each time.
        if (mesh.GenerateTriangleMesh() is not { } triangles) return null;
        Transform3D local = transform.AffineInverse();
        Vector3 top = origin + Vector3.Up * FloorReach, bottom = origin + Vector3.Down * maxDrop;
        while (top.Y > bottom.Y)
        {
            using var hit = triangles.IntersectSegment(local * top, local * bottom);
            if (hit.Count == 0) break;
            float y = (transform * hit["position"].AsVector3()).Y;
            Vector3 normal = transform.Basis * hit["normal"].AsVector3();
            if (IsFloor(normal)) return y;
            // Too steep to stand on: look under it.
            top.Y = y - 0.001f;
        }
        return null;
    }

    /// <summary>Where a node is in the world, also when it is out of the tree.</summary>
    internal static Transform3D World(Node3D node)
    {
        Transform3D transform = node.Transform;
        for (Node? parent = node.GetParent(); parent is Node3D ancestor; parent = parent.GetParent())
            transform = ancestor.Transform * transform;
        return transform;
    }

    private static MeshInstance3D? BuildFigure(SceneActorDeclaration declaration, VfsArchive actors, VfsArchive geometries,
        Func<string?, StandardMaterial3D> materialFor, ref int remainingSize, string? extras,
        Dictionary<string, CharacterModel>? models, StreetFrameTrace? trace)
    {
        if (declaration.Actor is not { RecordType: 4 or 5 or 17, GeometryName: { } key } ||
            declaration.Location is not { } point) return null;
        // Characters stand upright even if the locator direction has a vertical component.
        var horizontal = point with { Direction = point.Direction with { Y = 0 } };
        if (RoomGeometry.CameraTransform(horizontal) is not { } transform) return null;

        if (declaration.Actor.RecordType != 4) models = null;
        if (models != null && models.TryGetValue(key, out CharacterModel? known))
        {
            MeshInstance3D copy = CharacterAnimation.Copy(known, new MeshInstance3D { Transform = transform });
            return known.IsRigid ? copy : Present(copy, known.Play, known.Names, known.Body.Bones.Count);
        }

        VfsEntry entry = geometries.GetEntry(key);
        byte[] bytes;
        SkinnedMesh body;
        using (trace?.Measure("body", key))
        {
            bytes = RoomBuilder.Read(geometries, entry, StaticMeshParser.MaxSize, ref remainingSize);
            try { body = StaticMeshParser.ParseSkinned(bytes, entry.Path, entry.Offset); }
            catch (UnsupportedFormatException) { return null; }
        }

        // Type 4 includes the head in the body. Types 5 and 17 use separate Extras and LSH resources.
        HeadMesh? head = null;
        HeadFiles? files = null;
        if (declaration.Actor.RecordType is 5 or 17)
        {
            string xml = string.IsNullOrEmpty(extras) ? declaration.Name + ".xml" : extras;
            files = ReadHead(actors, xml, hasFit: declaration.Actor.HeadTransform != null, ref remainingSize);
            VfsEntry headEntry = geometries.GetEntry(files.Head);
            head = HeadParser.Parse(RoomBuilder.Read(geometries, headEntry, HeadParser.MaxSize, ref remainingSize),
                headEntry.Path, headEntry.Offset);
        }
        MeshInstance3D figure = Create(body, head, files?.EyeHeight ?? 0, transform, materialFor, declaration.Actor.HeadTransform);
        if (files != null) HeadFace.Of(figure)!.Files = files with { ArchivePath = geometries.FilePath };
        try
        {
            // A scripted cutscene actor's own type 16 record is its animation: its trigger script calls
            // PlayAnimation() without names. Other characters start with PlayAnimation("all", "idle"), the first
            // call of their behaviour scripts (masks, Eva and every NPC_* script), and may switch clips later.
            using var scope = trace?.Measure("clips_and_skin", key);
            IReadOnlyDictionary<string, SkeletalMotion> clips;
            string play;
            if (ReadRecord(actors, declaration.Name, ref remainingSize) is { } record)
            {
                SkeletalMotion motion = SkeletalMotion.Parse(record, out SceneActor model);
                if (model.GeometryName != key || motion.Tracks.Count != body.Bones.Count) return figure;
                clips = new Dictionary<string, SkeletalMotion> { [CharacterAnimation.Record] = motion };
                models = null;
                play = CharacterAnimation.Record;
            }
            else
            {
                if (ReadClips(key, bytes, body, out clips) is not { } resting) return figure;
                play = resting;
            }
            if (models == null)
                return Present(CharacterAnimation.Attach(figure, body, clips, play, declaration.Actor.HeadTransform), play, clips.Keys, body.Bones.Count);
            CharacterModel prepared = models[key] = CharacterAnimation.Prepare(figure.Mesh, body, clips, play, declaration.Actor.HeadTransform);
            return Present(CharacterAnimation.Copy(prepared, figure), play, prepared.Names, body.Bones.Count);
        }
        catch (PathologicDataException error)
        {
            GD.PushWarning($"Using the static character pose ({error.GetType().Name}) mesh={System.Text.Json.JsonSerializer.Serialize(entry.Path)} {error.Message}");
        }
        return figure;

        MeshInstance3D Present(MeshInstance3D animated, string play, IEnumerable<string> clips, int bones)
        {
            animated.SetMeta(RoomBuilder.ActorMeta, declaration.Name);
            OwnModel.Dress(animated, key);
            GD.Print($"character_animation actor={System.Text.Json.JsonSerializer.Serialize(declaration.Name)} " +
                $"play={play} clips={string.Join(",", clips)} bones={bones}");
            return animated;
        }
    }

    internal static string? ReadClips(string key, ReadOnlySpan<byte> bytes, SkinnedMesh body, out IReadOnlyDictionary<string, SkeletalMotion> clips)
    {
        clips = SkeletalMotion.ParseClips(bytes[^body.TrailingDataLength..], body.Bones.Count, CharacterAnimation.Group);
        // Prefer a resting pose over the first entry, which can be a walk or an attack.
        if (clips.ContainsKey("idle")) return "idle";
        else if (clips.ContainsKey("stand")) return "stand";
        else if (clips.Count == 1) return clips.Keys.Single();
        else if (key == "pers_dog.mesh" && clips.TryGetValue("walk_start", out var start))
        {
            // The dog has no idle. Hold its pre-step pose while stopped, keeping both walk steps available.
            var tracks = start.Tracks.Select(track => new BoneTrack(track.BoneIndex,
                [track.Keys[0] with { TimeSeconds = 0 }, track.Keys[0] with { TimeSeconds = 1 }])).ToArray();
            clips = new Dictionary<string, SkeletalMotion>(clips) { ["idle"] = new(tracks, [], Position.Zero) };
            return "idle";
        }
        return null;
    }

    // The type 16 or 17 record of the same name, if any. Type 4/5 definitions are small and skipped.
    private static byte[]? ReadRecord(VfsArchive actors, string name, ref int remainingSize)
    {
        VfsEntry entry;
        try
        {
            entry = actors.GetEntry(name);
        }
        catch (KeyNotFoundException)
        {
            return null;
        }
        byte[] record = RoomBuilder.Read(actors, entry, 64 * 1024 * 1024, ref remainingSize);
        return record.Length >= 4 && BitConverter.ToUInt32(record, 0) is 16 or 17 ? record : null;
    }

    private static HeadFiles ReadHead(VfsArchive actors, string key, bool hasFit, ref int remainingSize)
    {
        // Campaign Extras wrap the base declaration. Ignore nested voiceover and script references.
        for (int depth = 0; depth < 2; depth++)
        {
            VfsEntry entry = actors.GetEntry(key);
            byte[] bytes = RoomBuilder.Read(actors, entry, MaxXmlSize, ref remainingSize);
            XElement root;
            try
            {
                using var stream = new MemoryStream(bytes, writable: false);
                using var reader = XmlReader.Create(stream, new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null,
                    MaxCharactersInDocument = MaxXmlSize
                });
                root = XElement.Load(reader);
            }
            catch (XmlException error)
            {
                throw new MalformedDataException("Invalid character XML.", entry.Path, entry.Offset, error);
            }
            if (root.Name != "Extras") throw new MalformedDataException("Expected character Extras.", entry.Path, entry.Offset);
            if (root.Element("LSH") is { HasElements: false } head &&
                root.Element("EyesHeight") is { HasElements: false } eyes)
            {
                if (!float.TryParse(eyes.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float height) ||
                    !float.IsFinite(height) || height <= 0)
                    throw new MalformedDataException("Invalid character eye height.", entry.Path, entry.Offset);
                return Files(root, head.Value, height);
            }
            // Cutscene figures state no eye height. Theirs is needed only to guess where the head goes.
            if (hasFit && root.Element("LSH") is { HasElements: false } fitted) return Files(root, fitted.Value, 0);
            var references = root.Elements("reference").Where(e => (string?)e.Attribute("node") == "Extras").ToArray();
            if (references.Length != 1 || references[0].Attribute("filename") is not { } file) break;
            key = file.Value;
        }
        throw new UnsupportedFormatException("Expected a character head and eye height.", key);
    }

    // Expressions are ranges in seconds of the clip that comes with the head.
    private static HeadFiles Files(XElement root, string head, float eyeHeight)
    {
        var expressions = new Dictionary<string, (double Begin, double End)>(StringComparer.OrdinalIgnoreCase);
        foreach (XElement range in root.Element("Animations")?.Elements() ?? [])
            if (double.TryParse(range.Element("begin")?.Value, CultureInfo.InvariantCulture, out double begin) &&
                double.TryParse(range.Element("end")?.Value, CultureInfo.InvariantCulture, out double end) && begin >= 0 && begin < end && end < 3600)
                expressions[range.Name.LocalName] = (begin, end);
        return new HeadFiles(head.Trim(), eyeHeight, root.Element("MMA")?.Value.Trim(), root.Element("MMS")?.Value.Trim(), expressions);
    }

    internal static MeshInstance3D Create(SkinnedMesh body, HeadMesh? head, float eyeHeight,
        Transform3D transform, Func<string?, StandardMaterial3D> materialFor, SceneHeadTransform? fit = null)
    {
        using var mesh = new ArrayMesh();
        RoomGeometry.AddSurface(mesh, body.Positions, body.Normals, body.UVs, body.Indices, materialFor(body.TextureName));
        HeadFace? face = null;
        if (head != null)
        {
            fit ??= FallbackFit(body, eyeHeight);
            face = new HeadFace(head, fit) { Name = HeadFace.NodeName };
            face.AddSurfaces(mesh, materialFor);
        }
        var figure = new MeshInstance3D { Mesh = mesh, Transform = transform };
        if (face != null) figure.AddChild(face);
        return figure;
    }

    /// <summary>From the origin of a head to its eyes, in the units of its file: measured on Eva's.</summary>
    internal const float EyeOffset = 4.291f;

    private static SceneHeadTransform FallbackFit(SkinnedMesh body, float eyeHeight)
    {
        // ENG-23b Eva estimate only for callers without actor data (including self-check).
        const float headScale = 1.144f;
        const float neckOffset = 2f;
        Position neck = body.Bones.Where(bone => bone.Matrix.HasValue)
            .Select(bone => bone.Matrix!.Value.Translation).DefaultIfEmpty().MaxBy(position => position.Y);
        var affine = new System.Numerics.Matrix4x4(
            0, 0, 1, 0,
            0, 1, 0, 0,
            -1, 0, 0, 0,
            neck.X, eyeHeight - EyeOffset * headScale, neck.Z + neckOffset, 1);
        return new SceneHeadTransform(affine, headScale);
    }
}
