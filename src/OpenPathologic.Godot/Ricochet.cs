using Godot;
using OpenPathologic.Formats.Vfs;

namespace OpenPathologic.Godot;

/// <summary>The puff of smoke where a bullet meets a wall (<c>richochet.xml</c>): 13 particles of <c>smoke.tex</c> that live 0.4 s, for half
/// a second. Their size, speed, colour and fading are ours. Silent: the actor names <c>ricochet.ogg</c>, but its script never plays it.</summary>
internal static class Ricochet
{
    private static StandardMaterial3D? _material;

    internal static CpuParticles3D Create(string directory, Vector3 normal)
    {
        _material ??= new StandardMaterial3D
        {
            AlbedoTexture = Smoke(directory),
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            BillboardMode = BaseMaterial3D.BillboardModeEnum.Particles,
            VertexColorUseAsAlbedo = true,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha
        };
        var puff = new CpuParticles3D
        {
            Mesh = new QuadMesh { Size = new Vector2(0.25f, 0.25f), Material = _material },
            Amount = 13,
            Lifetime = 0.4,
            OneShot = true,
            // All at once: those still to come would show as a black spot.
            Explosiveness = 1,
            LocalCoords = false,
            Direction = normal,
            Spread = 35,
            Gravity = Vector3.Up * 0.5f,
            InitialVelocityMin = 0.2f,
            InitialVelocityMax = 1.4f,
            ColorRamp = new Gradient { Offsets = [0, 1], Colors = [new Color(1.7f, 1.65f, 1.55f, 0.6f), new Color(1.7f, 1.65f, 1.55f, 0)] },
            Emitting = true
        };
        puff.Finished += puff.QueueFree;
        return puff;
    }

    private static ImageTexture Smoke(string directory)
    {
        using var textures = VfsArchive.Open(Path.Combine(directory, "Textures.vfs"), useCp1251: true);
        int remaining = RoomBuilder.MaxTextureSize;
        return RoomTexture.Load(RoomBuilder.Read(textures, textures.GetEntry("smoke.tex"), RoomBuilder.MaxTextureSize, ref remaining)).Texture;
    }
}
