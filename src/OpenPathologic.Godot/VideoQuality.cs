using Godot;

namespace OpenPathologic.Godot;

/// <summary>How well one part of the picture is drawn. High is how the game has always looked.</summary>
internal enum QualityLevel { Off, Low, Medium, High }

/// <summary>How the low plants of the town are thinned. Distances are in metres from the eye; between each pair every plant has its own.</summary>
/// <param name="Share">The share of them that is drawn, evenly spread.</param>
/// <param name="ThinsFrom">Where the first ones go.</param>
/// <param name="EndsAt">Where the last ones go.</param>
/// <param name="ShadowThinsFrom">Where their shadow begins to be simpler: a share of them casts one, larger.</param>
/// <param name="ShadowThinAt">Where all of it is simpler.</param>
internal sealed record GroundCover(float Share, float ThinsFrom, float EndsAt, float ShadowThinsFrom, float ShadowThinAt, float CasterShare, float CasterGrowth);

/// <summary>What the quality levels and the presets of the video page stand for. Every number a level changes is in the tables here.
/// Main thread only.</summary>
internal static class VideoQuality
{
    /// <summary>The share of the picture's size the scene is drawn at, in percent.</summary>
    internal static readonly IReadOnlyList<int> RenderScales = [50, 67, 75, 85, 100];

    /// <summary>The shadows of the sun and the moon.</summary>
    /// <param name="AtlasSize">The side of the shadow map, in texels: each split has a part of it.</param>
    /// <param name="Reach">Where the shadows end, in metres.</param>
    /// <param name="Splits">Where each split but the last ends, as a share of the reach. Two splits only use the first number.</param>
    /// <param name="CasterReach">Buildings, objects and plants farther than this from the eye cast none, in metres.</param>
    private sealed record SunShadows(int AtlasSize, RenderingServer.ShadowQuality Filter, DirectionalLight3D.ShadowMode Mode, float Reach, Vector3 Splits,
        bool HasBlendedSplits, float CasterReach);

    /// <summary>The shadows of the lamps, the fires and the hand lamp. Their filter is one for every picture of Godot, the films included, so no
    /// level changes it.</summary>
    /// <param name="Reach">Where they begin to fade, in metres from the eye, or 0 when they never do.</param>
    private sealed record LampShadows(int AtlasSize, float Reach);

    // Tuned for a 60 m shadow distance (street scale): finer first split near the player, less acne on walls and roofs and no
    // peter-panning at the foot of the façades. Each split is blurrier than the one before: without the blend the change is a line on
    // the ground that goes with the player.
    // Medium is measured (ENG-135): 0.85 ms less by day and 1.2 by night at 2560×1440 on a RTX 3070 Ti.
    private static readonly Dictionary<QualityLevel, SunShadows> Suns = new()
    {
        [QualityLevel.High] = new(4096, RenderingServer.ShadowQuality.SoftLow, DirectionalLight3D.ShadowMode.Parallel4Splits, 60, new(0.07f, 0.2f, 0.5f), true, float.PositiveInfinity),
        [QualityLevel.Medium] = new(4096, RenderingServer.ShadowQuality.SoftVeryLow, DirectionalLight3D.ShadowMode.Parallel4Splits, 60, new(0.07f, 0.2f, 0.5f), true, 45),
        [QualityLevel.Low] = new(2048, RenderingServer.ShadowQuality.SoftVeryLow, DirectionalLight3D.ShadowMode.Parallel2Splits, 40, new(0.25f, 0.5f, 0.75f), false, 35)
    };

    // Medium only gives up shadows the fog covers. A map of 4096 already blurs those of a room at arm's length.
    private static readonly Dictionary<QualityLevel, LampShadows> Lamps = new()
    {
        [QualityLevel.High] = new(8192, 0),
        [QualityLevel.Medium] = new(8192, 40),
        [QualityLevel.Low] = new(2048, 15)
    };

    // High is all of it. Medium is measured (ENG-135): 0.3 ms less by day and 0.45 by night. Low keeps a shadow under the grass, the simpler
    // one from the start: without any it looks ugly (2026-12-28).
    private static readonly Dictionary<QualityLevel, GroundCover> Grass = new()
    {
        [QualityLevel.Medium] = new(1, 30, 40, 20, 26, 0.33f, 1.5f),
        [QualityLevel.Low] = new(0.6f, 15, 30, 0, 1, 0.33f, 1.5f)
    };

    // How long the shadow of a lamp takes to fade away, in metres. A sudden end would turn whole walls light with one step.
    private const float LampFadeMeters = 10;

    // Where the shadows of the sun and the moon begin to fade, as a share of their reach.
    private const float SunFadeStart = 0.6f;

    /// <summary>The presets of the video page, the best first. Each sets only what costs time: never the brightness, the field of view, the
    /// vertical sync or the size.</summary>
    internal static readonly IReadOnlyList<(string Name, Func<SettingValues, SettingValues> Set)> Presets =
    [
        ("High", v => v with
        {
            RenderScale = 100, SunShadows = QualityLevel.High, LampShadows = QualityLevel.High, Grass = QualityLevel.High,
            Msaa = 4, Anisotropy = 16, Fxaa = true, Ssao = true, Bloom = true, Dof = true, MotionBlur = false
        }),
        ("Medium", v => v with
        {
            RenderScale = 85, SunShadows = QualityLevel.Medium, LampShadows = QualityLevel.Medium, Grass = QualityLevel.Medium,
            Msaa = 2, Anisotropy = 8, Fxaa = true, Ssao = true, Bloom = true, Dof = true, MotionBlur = false
        }),
        ("Low", v => v with
        {
            RenderScale = 67, SunShadows = QualityLevel.Low, LampShadows = QualityLevel.Low, Grass = QualityLevel.Low,
            Msaa = 1, Anisotropy = 4, Fxaa = true, Ssao = false, Bloom = false, Dof = false, MotionBlur = false
        })
    ];

    /// <summary>The name of the preset the values match, or "Custom".</summary>
    internal static string PresetOf(SettingValues values) => Presets.FirstOrDefault(preset => preset.Set(values) == values).Name ?? "Custom";

    /// <summary>The values with the next preset. After values of the player's own comes the first one.</summary>
    internal static SettingValues NextPreset(SettingValues values)
    {
        int at = Presets.ToList().FindIndex(preset => preset.Set(values) == values);
        return Presets[(at + 1) % Presets.Count].Set(values);
    }

    /// <summary>Sizes the shadow maps of the game's picture and sets the filter of the sun's, which no film has.</summary>
    internal static void FitShadowMaps(Viewport root, QualityLevel sun, QualityLevel lamps)
    {
        if (Suns.TryGetValue(sun, out SunShadows? suns))
        {
            RenderingServer.DirectionalShadowAtlasSetSize(suns.AtlasSize, true);
            RenderingServer.DirectionalSoftShadowFilterSetQuality(suns.Filter);
        }
        root.PositionalShadowAtlasSize = Lamps.TryGetValue(lamps, out LampShadows? lit) ? lit.AtlasSize : 0;
    }

    /// <summary>Gives the sun or the moon of the town its shadows.</summary>
    internal static void FitSun(DirectionalLight3D sun, QualityLevel level)
    {
        sun.ShadowEnabled = Suns.TryGetValue(level, out SunShadows? shadows);
        if (shadows == null) return;
        sun.DirectionalShadowMode = shadows.Mode;
        sun.DirectionalShadowMaxDistance = shadows.Reach;
        sun.DirectionalShadowSplit1 = shadows.Splits.X;
        sun.DirectionalShadowSplit2 = shadows.Splits.Y;
        sun.DirectionalShadowSplit3 = shadows.Splits.Z;
        sun.DirectionalShadowBlendSplits = shadows.HasBlendedSplits;
        sun.DirectionalShadowFadeStart = SunFadeStart;
    }

    /// <summary>Lets the shadow of a lamp fade with the distance, or not. The light itself stays.</summary>
    internal static void FitLamp(Light3D lamp, QualityLevel level)
    {
        float reach = Lamps.TryGetValue(level, out LampShadows? shadows) ? shadows.Reach : 0;
        if (lamp.DistanceFadeEnabled == reach > 0 && (reach == 0 || lamp.DistanceFadeShadow == reach)) return;
        lamp.DistanceFadeEnabled = reach > 0;
        // Farther than anything is drawn: only the shadow has to go.
        lamp.DistanceFadeBegin = 1000;
        lamp.DistanceFadeShadow = reach;
        lamp.DistanceFadeLength = LampFadeMeters;
    }

    /// <summary>How far from the eye the things of the town cast shadows, in metres; infinite for all of them.</summary>
    internal static float CasterReach(QualityLevel sun) => Suns.TryGetValue(sun, out SunShadows? shadows) ? shadows.CasterReach : float.PositiveInfinity;

    /// <summary>How the grass is thinned, or null when all of it is drawn.</summary>
    internal static GroundCover? Cover(QualityLevel grass) => Grass.GetValueOrDefault(grass);
}
