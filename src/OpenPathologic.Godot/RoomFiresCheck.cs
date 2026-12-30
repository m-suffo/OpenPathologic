using Godot;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Formats.Vfs;

namespace OpenPathologic.Godot;

/// <summary>fires-check: the interiors of the whole game that burn are the ones listed here, and in each one built every fire has its
/// flames, a light of the scene beside it and, but for the torches, its crackle. Rooms without a fire get nothing.</summary>
internal static class RoomFiresCheck
{
    // From the scene files, without the suffix of the protagonist.
    private static readonly Dictionary<string, (int Hearths, int Torches, int Bonfires)> Expected = new(StringComparer.OrdinalIgnoreCase)
    {
        ["cot_anna"] = (1, 0, 0),
        ["cot_georg"] = (1, 0, 0),
        ["cot_lara"] = (1, 0, 0),
        ["cot_maria"] = (1, 0, 0),
        ["cot_viktor"] = (1, 0, 0),
        ["boiny"] = (0, 18, 1),
        ["boiny_arena"] = (0, 3, 0),
        ["house_vlad"] = (0, 19, 0),
        ["boiny_well"] = (0, 0, 3),
        ["termitnik"] = (0, 8, 1),
        ["termitnik_mat"] = (0, 0, 3)
    };

    private static readonly string[] Built = ["cot_anna_danko.isc", "cot_georg_danko.isc", "cot_lara_danko.isc", "cot_maria_danko.isc",
        "cot_viktor_danko.isc", "boiny_danko.isc", "boiny_arena.isc", "house_vlad_danko.isc", "termitnik_danko.isc",
        "termitnik_mat_danko.isc", "boiny_well.isc",
        "cot_eva_danko.isc", "cot_kapella_danko.isc", "shouse1_kabak_danko.isc"];

    // The light of a torch in MladVlad's cellar lies up to 1.95 m from its flames, as stored.
    private const float LightReachMeters = 2;

    // The pyre of the slaughterhouse is several metres tall and its light hangs 3.69 m from its foot.
    private const float PyreLightReachMeters = 4;

    // The rooms whose lights have light_fire.bin.
    private static readonly string[] Flickering = ["boiny_danko.isc", "boiny_arena.isc", "boiny_well.isc", "house_vlad_danko.isc", "termitnik_danko.isc"];

    internal static async Task Run(Node view, string directory)
    {
        using var scenes = VfsArchive.Open(Path.Combine(directory, "Scenes.vfs"), useCp1251: true);
        using var actors = VfsArchive.Open(Path.Combine(directory, "Actors.vfs"), useCp1251: true);
        int swept = 0;
        var burning = new List<string>();
        foreach (string path in scenes.Entries.Select(entry => entry.Path).Where(path => path.EndsWith(".isc", StringComparison.OrdinalIgnoreCase)))
        {
            (int, int, int) found = Count(new SceneReader(scenes, actors).Read(path));
            swept++;
            if (found != ExpectedIn(path)) throw new InvalidOperationException($"Unexpected fires in {path}: {found}.");
            if (found != (0, 0, 0)) burning.Add(path);
        }
        GD.Print($"fires_sweep scenes={swept} burning={burning.Count} {string.Join(',', burning)}");

        foreach (string path in Built)
        {
            (int hearths, int torches, int bonfires) = ExpectedIn(path);
            SceneDeclarations scene = new SceneReader(scenes, actors).Read(path);
            var room = new Node3D();
            view.AddChild(room);
            RoomBuilder.Build(room, directory, path);
            for (int i = 0; i < 3; i++) await view.ToSignal(view.GetTree(), SceneTree.SignalName.ProcessFrame);
            CpuParticles3D[] fires = [.. room.GetChildren().OfType<CpuParticles3D>()];
            OmniLight3D[] lights = [.. room.GetChildren().OfType<OmniLight3D>()];
            AudioStreamPlayer3D[] loops = [.. fires.SelectMany(fire => fire.GetChildren().OfType<AudioStreamPlayer3D>())];
            int stored = scene.Actors.Sum(actor => actor.Actor.Light == null ? 0 : actor.Actor.LightPositions.Count);
            float[] gaps = [.. fires.Select(fire => lights.Min(light => light.Position.DistanceTo(fire.Position)))];
            int unlit = gaps.Count(gap => gap >= LightReachMeters);
            bool isPyreLit = path == "boiny_danko.isc" && unlit == 1 && gaps.Max() < PyreLightReachMeters;
            int flickering = room.GetChildren().OfType<FireFlicker>().Sum(flicker => flicker.Lights.Count);
            GD.Print($"fires scene={path} flames={fires.Length} loops={loops.Length} lights={lights.Length} flickering={flickering} unlit={unlit} farthest_light_m={gaps.DefaultIfEmpty().Max():0.00}");
            if (fires.Length != hearths + torches + bonfires || fires.Any(fire => !fire.Emitting) || unlit != 0 && !isPyreLit)
                throw new InvalidOperationException($"A fire of {path} lacks its flames or its light.");
            if (loops.Length != hearths + bonfires || loops.Any(loop => !loop.Playing || loop.Stream is not AudioStreamOggVorbis { Loop: true }))
                throw new InvalidOperationException($"A hearth or bonfire of {path} does not crackle.");
            if (lights.Length != stored) throw new InvalidOperationException($"{path} has {lights.Length} lights, not its own {stored}.");
            if (Flickering.Contains(path) == (flickering == 0)) throw new InvalidOperationException($"Unexpected flicker in {path}.");
            foreach (FireFlicker flicker in room.GetChildren().OfType<FireFlicker>()) await CheckFlicker(view, flicker, path);
            room.Free();
        }
        GD.Print("Fires check passed.");
    }

    private static (int Hearths, int Torches, int Bonfires) Count(SceneDeclarations scene)
    {
        string[] fires = [.. RoomFires.Of(scene).Select(fire => fire.Extras)];
        return (fires.Count(extras => extras == RoomFires.FireplaceExtras), fires.Count(extras => extras == RoomFires.TorchExtras),
            fires.Count(extras => extras.StartsWith("bonfire", StringComparison.Ordinal)));
    }

    private static (int Hearths, int Torches, int Bonfires) ExpectedIn(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        foreach (string suffix in new[] { "_danko", "_burah", "_klara" })
            if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) name = name[..^suffix.Length];
        return Expected.GetValueOrDefault(name);
    }

    private static async Task CheckFlicker(Node view, FireFlicker flicker, string path)
    {
        var levels = new HashSet<float>();
        for (int i = 0; i < 30; i++)
        {
            await view.ToSignal(view.GetTree(), SceneTree.SignalName.ProcessFrame);
            levels.Add(flicker.Lights[0].LightColor.R);
        }
        if (levels.Count < 3 || levels.Min() < levels.Max() * 0.915f) throw new InvalidOperationException($"The lights of {path} do not flicker.");
    }
}
