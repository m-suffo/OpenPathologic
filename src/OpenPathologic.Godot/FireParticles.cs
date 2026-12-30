using Godot;
using OpenPathologic.Formats.Vfs;
using OpenPathologic.Runtime;

namespace OpenPathologic.Godot;

/// <summary>Flames of one particle preset: size = <paramref name="Size"/> + <paramref name="Growth"/>·t + <paramref name="Bend"/>·t² metres.</summary>
internal sealed record FirePreset(float Size, float Growth, float Bend, float Rise, bool HasNineSources, int Count = 40)
{
    // fire.xml says 0.5, 1 and 3. Too big next to Eva's house, so all three are ours.
    internal static readonly FirePreset Campfire = new(0.3f, 0.6f, 0, 1.8f, false);
    internal static readonly FirePreset Bonfire = new(0.5f, 1, 0, 3, true, 50);
    internal static readonly FirePreset Pyre = new(0.8f, 5, -2, 6, true);
    internal static readonly FirePreset GreatPyre = new(0.8f, 10, -4, 15, true);
    internal static readonly FirePreset Fireplace = new(0.3f, 0.8f, 0, 2, true);
    internal static readonly FirePreset Torch = new(0.3f, 0.7f, 0, 3, false);
}

internal static class FireParticles
{
    // The presets of fire.xml, bonfire.xml, bonfire_big.xml, bonfire_very_big.xml, fireplace.xml and torch.xml. Their data array is read as ten groups of three (value, variation) pairs,
    // each a + b*t + c*t^2 over the second a particle lives: four colour channels, size, angle, rise, one unknown, atlas frame, one unknown.
    // That gives alpha t - t^2, size 50 + 100t (a pyre 80 + 500t - 200t^2, a great one 80 + 1000t - 400t^2, a fireplace 30 + 80t, a torch 30 + 70t) in centimetres and a frame drawn at random. The rise, 300 (600, 1500, 200, 300),
    // is an acceleration here: as a speed, the flames come out twice as tall as in Classic HD.
    internal static CpuParticles3D Create(string directory, Vector3 position, FirePreset preset) => Create(LoadMaterial(directory), position, preset);

    // The fires of one scene share their material.
    internal static StandardMaterial3D LoadMaterial(string directory) => LoadMaterial(ReadMaterial(directory));

    internal static byte[] ReadMaterial(string directory)
    {
        using var textures = VfsArchive.Open(Path.Combine(directory, "Textures.vfs"), useCp1251: true);
        int remaining = RoomBuilder.MaxRoomSize;
        return RoomBuilder.Read(textures, textures.GetEntry("fire.tex"), 1024 * 1024, ref remaining);
    }

    internal static StandardMaterial3D LoadMaterial(byte[] bytes)
    {
        // The additive blend is an estimate.
        return new StandardMaterial3D
        {
            AlbedoTexture = RoomTexture.Load(bytes).Texture,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            BillboardMode = BaseMaterial3D.BillboardModeEnum.Particles,
            BillboardKeepScale = true,
            ParticlesAnimHFrames = 2,
            ParticlesAnimVFrames = 2,
            ParticlesAnimLoop = false,
            VertexColorUseAsAlbedo = true,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            BlendMode = BaseMaterial3D.BlendModeEnum.Add
        };
    }

    internal static CpuParticles3D Create(StandardMaterial3D material, Vector3 position, FirePreset preset)
    {
        // fire.bin and torch.bin add one local source at zero pointing up; bonfire.bin and fireplace.bin nine, 10 cm apart in a square.
        float[] times = [0, 0.125f, 0.25f, 0.375f, 0.5f, 0.625f, 0.75f, 0.875f, 1];
        var size = new Curve { MinValue = 0, MaxValue = 8 };
        foreach (float t in times)
        {
            size.AddPoint(new Vector2(t, preset.Size + (preset.Growth * t) + (preset.Bend * t * t)));
        }
        return new CpuParticles3D
        {
            Position = position,
            Mesh = new QuadMesh { Size = Vector2.One, Material = material },
            Amount = preset.Count,
            Lifetime = 1,
            Preprocess = 1,
            Direction = Vector3.Up,
            Spread = 0,
            Gravity = Vector3.Up * preset.Rise,
            EmissionShape = preset.HasNineSources ? CpuParticles3D.EmissionShapeEnum.Box : CpuParticles3D.EmissionShapeEnum.Point,
            EmissionBoxExtents = new Vector3(0.1f, 0, 0.1f),
            AngleMin = -180,
            AngleMax = 180,
            AngularVelocityMin = -Mathf.RadToDeg(2),
            AngularVelocityMax = Mathf.RadToDeg(2),
            ScaleAmountCurve = size,
            AnimOffsetMin = 0,
            AnimOffsetMax = 1,
            ColorRamp = new Gradient { Offsets = times, Colors = [.. times.Select(t => new Color(1, 1, 1, t - (t * t)))] },
            Emitting = true
        };
    }

    /// <summary>The looped sound a fire's script asks for, or null when its Extras file has none. The reach is ours: the original gives none.</summary>
    internal static AudioStreamPlayer3D? Loop(string directory, string extras, string key, Vector3 offset, float unitMeters, float reachMeters)
    {
        using SoundBank bank = SoundBank.Open(directory);
        using var actors = VfsArchive.Open(Path.Combine(directory, "Actors.vfs"), useCp1251: true);
        if (QuestNatives.CitizenSound(actors, extras, key) is not { } file || !bank.HasFile(file)) return null;
        long remaining = 1024 * 1024;
        AudioStreamOggVorbis stream = bank.LoadFile(file, ref remaining);
        stream.Loop = true;
        return new AudioStreamPlayer3D
        {
            Name = "Loop",
            Stream = stream,
            Bus = GameSettings.SoundsBus,
            Position = offset,
            UnitSize = unitMeters,
            MaxDistance = reachMeters,
            Autoplay = true
        };
    }
}
