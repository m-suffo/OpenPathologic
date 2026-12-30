using Godot;
using OpenPathologic.Formats.Scenes;

namespace OpenPathologic.Godot;

/// <summary>The hearths, torches and bonfires of an interior: flames, and the crackle of all but the torches. fireplace.bin, torch.bin and
/// bonfire.bin burn at any hour for as long as the scene is loaded, and add no light: the lights are among the scene's own actors, which
/// RoomBuilder places.</summary>
internal static class RoomFires
{
    internal const string FireplaceExtras = "fireplace.xml", TorchExtras = "torch.xml";

    // Metres to where each is heard are ours: a hearth across the room, not through the house, and a pyre as the one in the town.
    private static readonly Dictionary<string, (FirePreset Preset, float UnitMeters, float ReachMeters)> Kinds = new(StringComparer.Ordinal)
    {
        [FireplaceExtras] = (FirePreset.Fireplace, 1.5f, 12),
        [TorchExtras] = (FirePreset.Torch, 0, 0),
        ["bonfire.xml"] = (FirePreset.Bonfire, 1.5f, 12),
        ["bonfire_big.xml"] = (FirePreset.Pyre, 4, 50),
        ["bonfire_very_big.xml"] = (FirePreset.GreatPyre, 4, 50)
    };

    // These scripts put a fireplace.xml at pt_fireplace1, 2... until a point is missing. Only Viktor's rooms have such a point: those of
    // Kapella and the tavern have neither the point nor a hearth, so nothing burns there.
    private static readonly string[] HearthScripts =
        ["scene_cot_viktor.bin", "scene_cot_kapella.bin", "scene_kabak_danko.bin", "scene_kabak_burah.bin", "scene_kabak_klara.bin"];

    internal static IEnumerable<(string Extras, ScenePoint Location)> Of(SceneDeclarations scene)
    {
        foreach (SceneTypedActor actor in scene.TypedActors.Where(a => a.Type == "scripted" && Kinds.ContainsKey(a.Extras)))
            yield return (actor.Extras, actor.Location);
        if (!scene.Scripts.Any(script => HearthScripts.Contains(script, StringComparer.OrdinalIgnoreCase))) yield break;
        for (int i = 1; scene.Points.FirstOrDefault(p => p.Name == $"pt_fireplace{i}") is { } point; i++)
            yield return (FireplaceExtras, point);
    }

    internal static void Add(Node3D parent, string directory, SceneDeclarations scene)
    {
        StandardMaterial3D? flames = null;
        foreach ((string extras, ScenePoint location) in Of(scene))
        {
            flames ??= FireParticles.LoadMaterial(directory);
            (FirePreset preset, float unitMeters, float reachMeters) = Kinds[extras];
            CpuParticles3D fire = FireParticles.Create(flames, RoomGeometry.PositionMeters(location.Position), preset);
            // fireplace.bin and bonfire.bin loop fire_loop 10 units above the point; torch.bin asks for no sound.
            if (reachMeters > 0 && FireParticles.Loop(directory, extras, "fire_loop", Vector3.Up * 0.1f, unitMeters, reachMeters) is { } sound) fire.AddChild(sound);
            parent.AddChild(fire);
        }
    }
}

/// <summary>light_fire.bin: every 0.075 to 0.1 s the lights of one actor take between 92 and 100 % of their own colour, all the same.</summary>
internal sealed partial class FireFlicker : Node
{
    private Color[] _colors = [];
    private double _wait;

    internal required IReadOnlyList<OmniLight3D> Lights { get; init; }

    public override void _Ready() => _colors = [.. Lights.Select(light => light.LightColor)];

    public override void _Process(double delta)
    {
        _wait -= delta;
        if (_wait > 0) return;
        _wait = double.Lerp(0.075, 0.1, Random.Shared.NextDouble());
        float level = Mathf.Lerp(0.92f, 1, Random.Shared.NextSingle());
        for (int i = 0; i < Lights.Count; i++)
            Lights[i].LightColor = new Color(_colors[i].R * level, _colors[i].G * level, _colors[i].B * level);
    }
}
