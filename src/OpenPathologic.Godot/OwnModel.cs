using Godot;
using OpenPathologic.Formats;

namespace OpenPathologic.Godot;

/// <summary>Bodies of our own over the original ones (ENG-114). The folder named by OPENPATHOLOGIC_MODELS may hold a glTF file named
/// like the original geometry (NPC_Bakalavr.glb), skinned to the same bones: a mesh named Body and, if the head is ours too, others named
/// Head and Hair. A head with the shapes of the muscles speaks (<see cref="OwnFace"/>). What they replace stays as it was, only unseen: it
/// still says where shots land and how tall the figure is.</summary>
internal static class OwnModel
{
    internal const string NodeName = "OwnModel", Head = "Head", Hair = "Hair";
    /// <summary>An extra render layer of these bodies, for lights that leave everything else out.</summary>
    internal const uint Layer = 1 << 18;
    private const string FolderVariable = "OPENPATHOLOGIC_MODELS";
    // How far a joint may be from the original's. Version 0.3 of the Bachelor is 3 mm off.
    private const float MaxJointError = 0.02f;
    // How much of a strand shows (matched by eye).
    internal const float HairCut = 0.35f;

    internal static Node3D? Of(Node3D figure) => figure.GetNodeOrNull<Node3D>(NodeName);

    internal static MeshInstance3D[] Parts(Node3D own) => [.. own.GetChildren().OfType<MeshInstance3D>()];

    internal static void Dress(MeshInstance3D figure, string geometry)
    {
        // An actor of a cutscene hangs its model from a locator.
        bool isCinematic = figure.HasNode("Model");
        if (isCinematic) figure = figure.GetNode<MeshInstance3D>("Model");
        string folder = OS.GetEnvironment(FolderVariable);
        if (folder.Length == 0 || figure.GetNodeOrNull<Skeleton3D>("Rig") is not { } rig) return;
        string path = Path.Combine(folder, Path.GetFileNameWithoutExtension(geometry) + ".glb");
        if (!File.Exists(path)) return;
        using var document = new GltfDocument();
        using var state = new GltfState();
        if (document.AppendFromFile(path, state) != Error.Ok || document.GenerateScene(state) is not { } scene)
            throw new UnsupportedFormatException($"Godot cannot read {path}.");
        try
        {
            MeshInstance3D[] skinned = [.. scene.FindChildren("*", nameof(MeshInstance3D), owned: false).OfType<MeshInstance3D>().Where(mesh => mesh.Skin != null)];
            if (skinned.Length == 0) throw new UnsupportedFormatException($"No skinned mesh in {path}.");
            var dressed = new Node3D { Name = NodeName };
            figure.AddChild(dressed);
            var textures = new Dictionary<Texture2D, Texture2D>();
            foreach (MeshInstance3D source in skinned)
            {
                Soften(source.Mesh, textures);
                dressed.AddChild(Fitted(source, rig, figure, path, isCinematic));
            }
            bool hasHead = dressed.HasNode(Head);
            using var unseen = new StandardMaterial3D
            {
                Transparency = BaseMaterial3D.TransparencyEnum.AlphaScissor,
                AlphaScissorThreshold = 0.5f,
                AlbedoColor = Colors.Transparent
            };
            if (hasHead && HeadFace.Of(figure) is { } face) face.Own = OwnFace.Attach(rig, dressed);
            for (int i = 0; i < (hasHead ? figure.GetSurfaceOverrideMaterialCount() : 1); i++) figure.SetSurfaceOverrideMaterial(i, unseen);
            GD.Print($"own_model geometry={geometry} parts={string.Join(",", skinned.Select(each => each.Name))}");
        }
        finally
        {
            scene.Free();
        }
    }

    // A glTF read while the game runs has its textures only at full size, and from afar the scales of the coat sparkled.
    private static void Soften(Mesh mesh, Dictionary<Texture2D, Texture2D> done)
    {
        for (int i = 0; i < mesh.GetSurfaceCount(); i++)
        {
            if (mesh.SurfaceGetMaterial(i) is not StandardMaterial3D material) continue;
            material.TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic;
            if (material.AlbedoTexture is { } color) material.AlbedoTexture = Reduced(color, false);
            if (material.NormalTexture is { } relief) material.NormalTexture = Reduced(relief, true);
        }

        Texture2D Reduced(Texture2D texture, bool isRelief)
        {
            if (done.TryGetValue(texture, out Texture2D? known)) return known;
            using Image image = texture.GetImage();
            if (image.HasMipmaps() || image.IsCompressed() || image.GenerateMipmaps(isRelief) != Error.Ok) return done[texture] = texture;
            return done[texture] = ImageTexture.CreateFromImage(image);
        }
    }

    private static MeshInstance3D Fitted(MeshInstance3D source, Skeleton3D rig, MeshInstance3D figure, string path, bool isCinematic)
    {
        if (source.GetNodeOrNull<Skeleton3D>(source.Skeleton) is not { } own) throw new UnsupportedFormatException($"A mesh without bones in {path}.");
        // The mesh of a cutscene has no joints: it is stored as the first frame has it, and the file must stand in that same place and pose.
        Transform3D turn = isCinematic ? Transform3D.Identity : Fit(rig, own, path);
        // From the vertices of the file to its standing skeleton, and from there to the original's joints, whose axes are others.
        var skin = new Skin();
        for (int i = 0; i < source.Skin!.GetBindCount(); i++)
        {
            string name = source.Skin.GetBindName(i);
            int joint = name.Length == 0 ? source.Skin.GetBindBone(i) : own.FindBone(name);
            int bone = joint < 0 ? -1 : rig.FindBone(own.GetBoneName(joint));
            if (bone < 0) throw new UnsupportedFormatException($"A bone of {path} is not in the original.");
            skin.AddBind(bone, rig.GetBoneGlobalRest(bone).AffineInverse() * turn * own.GetBoneGlobalRest(joint) * source.Skin.GetBindPose(i));
        }
        // The strands of the hair are cut out of its texture.
        for (int i = 0; source.Name == Hair && i < source.Mesh.GetSurfaceCount(); i++)
            if (source.Mesh.SurfaceGetMaterial(i) is StandardMaterial3D { Transparency: not BaseMaterial3D.TransparencyEnum.Disabled } strands)
                strands.Transparency = BaseMaterial3D.TransparencyEnum.AlphaScissor;
        var worn = new MeshInstance3D { Name = source.Name, Mesh = source.Mesh, Skin = skin, Skeleton = "../../Rig", ExtraCullMargin = figure.ExtraCullMargin, Layers = figure.Layers | Layer };
        OwnLook.Dress(worn);
        return worn;
    }

    internal static void Remove(MeshInstance3D figure)
    {
        if (Of(figure) is not { } own) return;
        own.Free();
        for (int i = 0; i < figure.GetSurfaceOverrideMaterialCount(); i++) figure.SetSurfaceOverrideMaterial(i, null);
    }

    // The file may face the same way as the original or the opposite one.
    private static Transform3D Fit(Skeleton3D rig, Skeleton3D own, string path)
    {
        float best = float.MaxValue;
        foreach (Transform3D turn in new[] { Transform3D.Identity, new Transform3D(new Basis(Vector3.Up, Mathf.Pi), Vector3.Zero) })
        {
            float worst = 0;
            for (int bone = 0; bone < rig.GetBoneCount(); bone++)
            {
                int same = own.FindBone(rig.GetBoneName(bone));
                worst = Math.Max(worst, same < 0 ? float.MaxValue : (turn * own.GetBoneGlobalRest(same).Origin).DistanceTo(rig.GetBoneGlobalRest(bone).Origin));
            }
            if (worst <= MaxJointError) return turn;
            best = Math.Min(best, worst);
        }
        throw new UnsupportedFormatException($"The joints of {path} are up to {best:0.###} m away from the original's.");
    }
}
