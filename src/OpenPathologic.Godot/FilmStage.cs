using Godot;
using OpenPathologic.Formats.Meshes;
using OpenPathologic.Formats.Vfs;

namespace OpenPathologic.Godot;

/// <summary>A place on a way through a film: a camera's or a spot's position and turn (degrees) at a time of the video.</summary>
internal sealed record Eye(double Time, Vector3 At, Vector3 Turn);

/// <summary>What the films made in the game share (<see cref="DeathScene"/>, <see cref="IntroScene"/>, <see cref="NightShow"/>): ways through measured places,
/// meshes out of their rooms, and figures posed bone by bone.</summary>
internal static class FilmStage
{
    // A smooth way through the eyes, straight on before the first and after the last.
    internal static (Vector3 At, Vector3 Turn) At(Eye[] path, double time)
    {
        int next = 1;
        while (next < path.Length - 1 && path[next].Time < time) next++;
        Eye a = path[next - 1], b = path[next];
        double length = b.Time - a.Time;
        float part = (float)((time - a.Time) / length);
        if (part is < 0 or > 1 || path.Length == 2) return (a.At.Lerp(b.At, part), a.Turn.Lerp(b.Turn, part));
        Eye before = next > 1 ? path[next - 2] : new(a.Time - length, a.At * 2 - b.At, a.Turn * 2 - b.Turn);
        Eye after = next < path.Length - 1 ? path[next + 1] : new(b.Time + length, b.At * 2 - a.At, b.Turn * 2 - a.Turn);
        return (Smooth(a.At, b.At, before.At, after.At), Smooth(a.Turn, b.Turn, before.Turn, after.Turn));

        Vector3 Smooth(Vector3 from, Vector3 to, Vector3 previous, Vector3 following) => from.CubicInterpolateInTime(to, previous, following, part,
            (float)length, (float)(before.Time - a.Time), (float)(after.Time - a.Time));
    }

    internal static double Part(double seconds, double from, double length) => Math.Clamp((seconds - from) / length, 0, 1);

    /// <summary>Loads meshes by name, with one material per texture.</summary>
    internal static ArrayMesh[] LoadMeshes(string directory, IReadOnlyList<string> names)
    {
        using var geometries = VfsArchive.Open(Path.Combine(directory, "Geometries.vfs"), useCp1251: true);
        using var textures = VfsArchive.Open(Path.Combine(directory, "Textures.vfs"), useCp1251: true);
        var materials = new Dictionary<string, StandardMaterial3D>(StringComparer.OrdinalIgnoreCase);
        int remaining = RoomBuilder.MaxRoomSize;
        return [.. names.Select(Load)];

        ArrayMesh Load(string name)
        {
            VfsEntry entry = geometries.GetEntry(name);
            StaticMesh geometry = StaticMeshParser.Parse(RoomBuilder.Read(geometries, entry, StaticMeshParser.MaxSize, ref remaining), entry.Path, entry.Offset);
            var mesh = new ArrayMesh();
            // A house also carries its lit windows (100) and the marks of the disease (200). The town shows them only when a script asks.
            foreach (MeshGroup group in geometry.Groups.Where(each => each.GroupId is not (100 or 200))) RoomGeometry.AddSurface(mesh, group, MaterialFor(group.TextureName));
            return mesh;
        }

        StandardMaterial3D MaterialFor(string? name)
        {
            if (materials.TryGetValue(name ?? "", out StandardMaterial3D? material)) return material;
            material = RoomTexture.Material(name == null ? null : RoomTexture.Load(
                RoomBuilder.Read(textures, textures.GetEntry(name), RoomBuilder.MaxTextureSize, ref remaining)));
            materials.Add(name ?? "", material);
            return material;
        }
    }

    internal static (Node3D Figure, Skeleton3D Rig) Figure(string directory, string name, uint layer = 1, string? extras = null)
    {
        MeshInstance3D built = RoomCharacter.Build(directory, name, System.Numerics.Vector3.Zero, System.Numerics.Vector3.UnitZ, extras!)
            ?? throw new InvalidOperationException($"No figure for {name}.");
        built.Transform = Transform3D.Identity;
        MeshInstance3D model = built.GetNodeOrNull<MeshInstance3D>("Model") ?? built;
        built.Layers = model.Layers = layer;
        // The pose leaves the box of the standing figure.
        model.CustomAabb = new Aabb(Vector3.One * -3, Vector3.One * 6);
        model.GetNode<AnimationPlayer>("Playback").Stop();
        var rig = model.GetNode<Skeleton3D>("Rig");
        rig.ResetBonePoses();
        var figure = new Node3D();
        figure.AddChild(built);
        return (figure, rig);
    }

    // The skeleton does not follow its own changes before it enters the tree.
    internal static Transform3D Pose(Skeleton3D rig, int bone) =>
        rig.GetBoneParent(bone) is >= 0 and var parent ? Pose(rig, parent) * rig.GetBonePose(bone) : rig.GetBonePose(bone);

    // Turns a bone, and what hangs from it, about an axis of the standing figure.
    internal static void Turn(Skeleton3D rig, int bone, Vector3 axis, float degrees)
    {
        Transform3D pose = Pose(rig, bone);
        Basis turned = new Basis(axis, Mathf.DegToRad(degrees)) * pose.Basis;
        int parent = rig.GetBoneParent(bone);
        Basis local = parent < 0 ? turned : Pose(rig, parent).Basis.Inverse() * turned;
        rig.SetBonePoseRotation(bone, local.Orthonormalized().GetRotationQuaternion());
    }

    // The same about the three axes, one after the other: right, up and forward.
    internal static void Turn(Skeleton3D rig, int bone, Vector3 degrees)
    {
        Turn(rig, bone, Vector3.Right, degrees.X);
        Turn(rig, bone, Vector3.Up, degrees.Y);
        Turn(rig, bone, Vector3.Forward, degrees.Z);
    }

    // Points a bone's child in a direction of the standing figure.
    internal static void Aim(Skeleton3D rig, int bone, int child, Vector3 to)
    {
        Vector3 from = (Pose(rig, child).Origin - Pose(rig, bone).Origin).Normalized();
        Vector3 axis = from.Cross(to.Normalized());
        if (!axis.IsZeroApprox()) Turn(rig, bone, axis.Normalized(), Mathf.RadToDeg(from.AngleTo(to)));
    }

    // Turns a hand about its own line until its knuckles, from the first finger to the last, go one way.
    internal static void Roll(Skeleton3D rig, int hand, Vector3 along, (int First, int Last) knuckles, Vector3 to)
    {
        Vector3 across = Pose(rig, knuckles.Last).Origin - Pose(rig, knuckles.First).Origin;
        Turn(rig, hand, along, Mathf.RadToDeg((across - across.Project(along)).SignedAngleTo(to - to.Project(along), along)));
    }

    // The original textures come without smaller levels here, and sparkle while the camera moves.
    internal static void Sharpen(Node root)
    {
        var done = new HashSet<Texture2D>();
        foreach (MeshInstance3D instance in root.FindChildren("*", nameof(MeshInstance3D), owned: false).OfType<MeshInstance3D>())
            for (int i = 0; i < (instance.Mesh?.GetSurfaceCount() ?? 0); i++)
            {
                if (instance.GetActiveMaterial(i) is not StandardMaterial3D material) continue;
                material.TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic;
                if (material.AlbedoTexture is not ImageTexture texture || !done.Add(texture) || texture.HasMipmaps()) continue;
                using Image? image = texture.GetImage();
                if (image == null || (image.IsCompressed() && image.Decompress() != Error.Ok) || image.GenerateMipmaps() != Error.Ok) continue;
                texture.SetImage(image);
            }
    }
}
