#if IMPORTED_SCENE
using Godot;
using static OpenPathologic.Godot.CheckTools;

namespace OpenPathologic.Godot;

/// <summary>Changes the quality in the middle of another check: with settings of its own, that it takes away at the end.</summary>
internal static class QualityCheck
{
    private static readonly string FilePath = Path.Combine(Path.GetTempPath(), $"openpathologic-quality-{Guid.NewGuid():N}.cfg");

    /// <summary>Starts settings that are never written, for checks that run without any.</summary>
    internal static async Task<GameSettings> Install(Node view)
    {
        Require(GameSettings.Of(view.GetTree()) == null, "The check already has settings.");
        GameSettings settings = GameSettings.Install(view.GetTree(), FilePath);
        await view.ToSignal(view.GetTree(), SceneTree.SignalName.ProcessFrame);
        return settings;
    }

    internal static void Remove(GameSettings settings)
    {
        settings.Apply(new SettingValues());
        settings.GetParent().RemoveChild(settings);
        settings.Free();
    }

    /// <summary>Uses a preset by its name.</summary>
    internal static void Use(GameSettings settings, string preset) =>
        settings.Apply(VideoQuality.Presets.Single(each => each.Name == preset).Set(settings.Values));

    /// <summary>The town of the scene has what the preset says: the splits of its sun, its lamps and its plants, near and far.</summary>
    internal static void RequireTown(Node town, string preset)
    {
        TownEnvironment environment = town.GetChildren().OfType<TownEnvironment>().Single();
        bool isLow = preset == "Low", isHigh = preset == "High";
        Require(environment.GetChildren().OfType<DirectionalLight3D>().All(sun => sun.ShadowEnabled && sun.DirectionalShadowMode ==
            (isLow ? DirectionalLight3D.ShadowMode.Parallel2Splits : DirectionalLight3D.ShadowMode.Parallel4Splits)), $"The sun of the town does not follow {preset}.");
        Require(town.FindChildren("*", "OmniLight3D", owned: false).OfType<OmniLight3D>().All(lamp => lamp.DistanceFadeEnabled != isHigh), $"The lamps of the town do not follow {preset}.");
        MultiMeshInstance3D[] plants = [.. town.GetChildren().OfType<MultiMeshInstance3D>().Where(node => node.Layers == TownEnvironment.GroundCoverLayer)];
        int thin = plants.Count(node => node.Multimesh.Mesh.SurfaceGetMaterial(0) is ShaderMaterial), fewer = plants.Count(node => node.Multimesh.VisibleInstanceCount >= 0);
        int hidden = plants.Count(node => !node.Visible), shadowless = plants.Count(node => node.CastShadow == GeometryInstance3D.ShadowCastingSetting.Off);
        // Without a window Godot keeps no bounds of a batch, so all of them seem to be in the middle of the town.
        bool hasBoxes = DisplayServer.GetName() != "headless";
        GD.Print($"quality_town preset={preset} plants={plants.Length} thin={thin} fewer={fewer} hidden={hidden} shadowless={shadowless}");
        Require(plants.Length > 1000 && (isHigh ? thin + fewer + hidden + shadowless == 0 : thin > 0 && fewer > 0 == isLow && (!hasBoxes || hidden > 0 && hidden < thin && shadowless > 0 && shadowless < plants.Length)),
            $"The plants of the town do not follow {preset}.");
    }
}
#endif
