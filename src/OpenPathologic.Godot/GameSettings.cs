using Godot;

namespace OpenPathologic.Godot;

/// <summary>The choices of the settings window, with the limits of <c>ui_options.bin</c>.</summary>
/// <param name="Fov">The original's angle: 70 to 110, 80 in the GOG version. The checks and captures use the 100 of the views ours was fitted to.</param>
/// <param name="Music">The volumes are those of the <c>config.ini</c> the GOG version comes with.</param>
/// <param name="Keys">The keys changed by the player, as <see cref="KeyMap"/> writes them.</param>
/// <param name="Hints">Whether the keys are explained while playing, which is ours.</param>
/// <param name="SeenHints">The <see cref="KeyHint"/> names already shown, with commas.</param>
/// <param name="Anisotropy">Samples of the texture filter, 1 for none.</param>
/// <param name="Fullscreen">Fills the screen: a smaller size is then the one the picture is drawn at. The original only has it in
/// <c>config.ini</c>.</param>
/// <param name="Dof">What is far goes out of focus, and what is behind the face in a conversation.</param>
/// <param name="Msaa">Samples that smooth the edges of the geometry, 1 for none. Ours.</param>
/// <param name="SunShadows">The shadows of the sun and the moon. With <paramref name="LampShadows"/>, <paramref name="Grass"/> and
/// <paramref name="RenderScale"/> it is ours: the original only turns the shadows on or off. <see cref="VideoQuality"/> says what each level is.</param>
/// <param name="Grass">Never off.</param>
/// <param name="RenderScale">The share of the picture's size the scene is drawn at, in percent. The windows and texts stay sharp.</param>
/// <param name="Upscaling">Ours. FSR 2 takes the place of <paramref name="Msaa"/> and <paramref name="Fxaa"/>.</param>
/// <param name="FrameLimit">The most frames in a second, 0 for no limit of ours. Ours: the vertical sync alone follows the screen, up to 144 or more.</param>
/// <param name="White">How bright white is drawn, 1 for as bright as the screen gives. Ours.</param>
/// <param name="AskedBrightness">Whether the player has seen the <see cref="BrightnessPage"/> of the first start.</param>
/// <param name="GamepadPointer">How fast the gamepad moves the pointer over the windows.</param>
internal sealed record SettingValues(float Gamma = 1, float Fov = 80, bool VSync = true, QualityLevel SunShadows = QualityLevel.High, bool Fxaa = true,
    bool Ssao = true, bool Bloom = true, float Master = 1, float Music = 0.45f, float Voice = 0.6f, float Sounds = 0.6f,
    float MouseSensitivity = 1, bool InvertMouse = false, int Width = 1280, int Height = 720, string Keys = "", bool Hints = true, string SeenHints = "",
    int Anisotropy = 16, bool Fullscreen = false, float GamepadSensitivity = 1, float GamepadPointer = 1, bool InvertGamepad = false, bool GamepadRumble = true,
    bool Dof = true, bool MotionBlur = false, int Msaa = 4, QualityLevel LampShadows = QualityLevel.High, QualityLevel Grass = QualityLevel.High, int RenderScale = 100, int FrameLimit = 0,
    Upscaling Upscaling = Upscaling.Plain, float White = 1, bool AskedBrightness = false)
{
    internal const float MinGamma = 0.5f, GammaRange = 0.75f, MinWhite = 0.5f, MinFov = 70, FovRange = 40, MinSensitivity = 0.1f, SensitivityRange = 4.9f;
    internal static readonly IReadOnlyList<int> Anisotropies = [1, 2, 4, 8, 16], Smoothings = [1, 2, 4, 8], FrameLimits = [0, 30, 60, 90, 120, 144];
    // The vertical angle fitted to Classic HD views (ENG-31) belongs to the original's default of 100.
    internal const float DefaultVerticalFov = 83.27f;

    /// <summary>The camera's vertical angle in degrees.</summary>
    internal float VerticalFov
    {
        get
        {
            float fitted = Mathf.Tan(Mathf.DegToRad(DefaultVerticalFov / 2)) / Mathf.Tan(Mathf.DegToRad(50));
            return Fov == 100 ? DefaultVerticalFov : Mathf.RadToDeg(2 * Mathf.Atan(Mathf.Tan(Mathf.DegToRad(Fov / 2)) * fitted));
        }
    }
}

/// <summary>Applies the player's settings and keeps them in <c>user://settings.cfg</c>. One node under the tree's root, so it outlives
/// the scene restarts of a load or a new game. Checks and captures run without it and always see the defaults.</summary>
internal sealed partial class GameSettings : Node
{
    internal const string MusicBus = "Music", VoiceBus = "Voice", SoundsBus = "Sounds";
    // Kept: it is asked for in every frame.
    private static readonly NodePath Path = NodeName;
    private const string NodeName = "GameSettings", Section = "settings", BloomMeta = "had_bloom", SsaoMeta = "had_ssao";
    private static readonly Vector2I[] WindowSizes = [new(1280, 720), new(1366, 768), new(1600, 900), new(1920, 1080), new(2560, 1440), new(3840, 2160)];
    // IndoorDOF, OutdoorDOF and DialogDOF in the original's program: in focus up to the first, all blurred from the second. The amounts are ours.
    internal const float FarFocusMeters = 23, FarBlurMeters = 35, TalkFocusMeters = 1.1f, TalkBlurMeters = 1.5f;
    internal const float FarBlur = 0.02f, TalkBlur = 0.06f;
    // Tuned (ENG-165): 0 is the sharpest and 2 the softest. With the default of 0.2 a walk through the town flickered more than in the high quality.
    private const float FsrSoftness = 0.6f;
    private readonly string _path;
    private MotionBlur? _motionBlur;

    private GameSettings(string path)
    {
        Name = NodeName;
        _path = path;
        ProcessMode = ProcessModeEnum.Always;
    }

    /// <summary>The values in use.</summary>
    internal SettingValues Values { get; private set; } = new();

    /// <summary>The settings of this run, or null in checks.</summary>
    internal static GameSettings? Of(SceneTree tree) => tree.Root.GetNodeOrNull<GameSettings>(Path);

    /// <summary>Whether the game starts with the low preset instead of the high one: only the very first time, on a card that shares the
    /// computer's memory (ENG-145).</summary>
    internal static bool StartsLow(RenderingDevice.DeviceType card, bool hasFile) => !hasFile && card == RenderingDevice.DeviceType.IntegratedGpu;

    /// <summary>Reads the file and applies it, once per run.</summary>
    /// <param name="card">The card that draws, for the first start of a player (<see cref="StartsLow"/>). Checks leave it out: they do not
    /// depend on the computer.</param>
    internal static GameSettings Install(SceneTree tree, string path = "user://settings.cfg", RenderingDevice.DeviceType card = RenderingDevice.DeviceType.Other)
    {
        if (Of(tree) is { } present) return present;
        var settings = new GameSettings(path);
        settings.Values = settings.Read();
        if (StartsLow(card, global::Godot.FileAccess.FileExists(path)))
        {
            settings.Values = VideoQuality.Presets[2].Set(settings.Values);
            settings.Save();
        }
        settings.AddChild(new Gamepad(settings));
        // Not AddChild: the root is still adding the scene that asks for this.
        tree.Root.CallDeferred(Node.MethodName.AddChild, settings);
        foreach (string bus in new[] { MusicBus, VoiceBus, SoundsBus })
        {
            if (AudioServer.GetBusIndex(bus) >= 0) continue;
            AudioServer.AddBus();
            AudioServer.SetBusName(AudioServer.BusCount - 1, bus);
        }
        return settings;
    }

    public override void _EnterTree()
    {
        GetTree().NodeAdded += Fit;
        Apply(Values, resize: true);
    }

    public override void _ExitTree()
    {
        GetTree().NodeAdded -= Fit;
        _motionBlur?.Release();
        _motionBlur = null;
    }

    /// <summary>The window sizes the screen can hold, the whole screen last.</summary>
    internal static IReadOnlyList<Vector2I> Sizes()
    {
        Vector2I screen = DisplayServer.ScreenGetSize();
        return [.. WindowSizes.Where(size => size.X < screen.X && size.Y < screen.Y), screen];
    }

    /// <summary>Uses the values now, without writing them.</summary>
    internal void Apply(SettingValues values, bool resize = false)
    {
        bool resized = resize || (values.Width, values.Height, values.Fullscreen) != (Values.Width, Values.Height, Values.Fullscreen);
        Values = values;
        KeyMap.Apply(values.Keys);
        SetVolume("Master", values.Master);
        SetVolume(MusicBus, values.Music);
        SetVolume(VoiceBus, values.Voice);
        SetVolume(SoundsBus, values.Sounds);
        DisplayServer.WindowSetVsyncMode(values.VSync ? DisplayServer.VSyncMode.Enabled : DisplayServer.VSyncMode.Disabled);
        Engine.MaxFps = values.FrameLimit;
        Viewport root = GetTree().Root;
        // FSR 2 smooths the edges itself, and the engine does not let it work with MSAA.
        bool isFsr2 = values.Upscaling == Upscaling.Fsr2;
        root.ScreenSpaceAA = values.Fxaa && !isFsr2 ? Viewport.ScreenSpaceAAEnum.Fxaa : Viewport.ScreenSpaceAAEnum.Disabled;
        root.AnisotropicFilteringLevel = values.Anisotropy switch
        {
            >= 16 => Viewport.AnisotropicFiltering.Anisotropy16X,
            >= 8 => Viewport.AnisotropicFiltering.Anisotropy8X,
            >= 4 => Viewport.AnisotropicFiltering.Anisotropy4X,
            >= 2 => Viewport.AnisotropicFiltering.Anisotropy2X,
            _ => Viewport.AnisotropicFiltering.Disabled
        };
        root.Msaa3D = (isFsr2 ? 1 : values.Msaa) switch
        {
            >= 8 => Viewport.Msaa.Msaa8X,
            >= 4 => Viewport.Msaa.Msaa4X,
            >= 2 => Viewport.Msaa.Msaa2X,
            _ => Viewport.Msaa.Disabled
        };
        VideoQuality.FitShadowMaps(root, values.SunShadows, values.LampShadows);
        root.Scaling3DScale = DrawnShare(values);
        root.FsrSharpness = FsrSoftness;
        root.Scaling3DMode = values.Upscaling switch
        {
            Upscaling.Fsr2 => Viewport.Scaling3DModeEnum.Fsr2,
            Upscaling.Fsr1 when root.Scaling3DScale < 1 => Viewport.Scaling3DModeEnum.Fsr,
            _ => Viewport.Scaling3DModeEnum.Bilinear
        };
        if (resized) Resize(new Vector2I(values.Width, values.Height), values.Fullscreen);
        foreach (Node node in root.FindChildren("*", owned: false)) Fit(node);
    }

    /// <summary>Uses a brightness now, without writing it. Nothing else is touched, so that a bar can be dragged with the street behind it.</summary>
    internal void Brighten(float gamma, float white)
    {
        if (Values.Gamma == gamma && Values.White == white) return;
        Values = Values with { Gamma = gamma, White = white };
        foreach (Node node in GetTree().Root.FindChildren("*", nameof(WorldEnvironment), owned: false)) Fit(node);
    }

    /// <summary>Whether a hint has to be shown still.</summary>
    internal bool Needs(KeyHint hint) => Values.Hints && !Values.SeenHints.Split(',').Contains(hint.ToString());

    /// <summary>Keeps that a hint was shown. The file is written at once: it belongs to the player, not to the saved game.</summary>
    internal void MarkSeen(KeyHint hint)
    {
        if (!Needs(hint)) return;
        Values = Values with { SeenHints = Values.SeenHints.Length == 0 ? hint.ToString() : $"{Values.SeenHints},{hint}" };
        Save();
    }

    /// <summary>Writes the values in use.</summary>
    internal void Save()
    {
        using var file = new ConfigFile();
        foreach ((string key, Variant value) in Pairs(Values)) file.SetValue(Section, key, value);
        if (file.Save(_path) != Error.Ok) GD.PrintErr("The settings could not be written.");
    }

    // Things that appear later (another scene, a new camera) get the same values.
    private void Fit(Node node)
    {
        switch (node)
        {
            case WorldEnvironment { Environment: { } environment } when node.GetViewport() == GetTree().Root:
                Fit(environment);
                break;
            case TownEnvironment town:
                town.Fit(Values.SunShadows, Values.Grass);
                break;
            case DirectionalLight3D sun when sun.GetParent() is not TownEnvironment:
                sun.ShadowEnabled = Values.SunShadows != QualityLevel.Off;
                break;
            case OmniLight3D or SpotLight3D when node.GetViewport() == GetTree().Root:
                VideoQuality.FitLamp((Light3D)node, Values.LampShadows);
                break;
            case TalkCamera { IsActive: true } talk:
                talk.Fit(Values.VerticalFov, Values.Dof);
                break;
            case Camera3D camera when camera.GetParent() is RoomPlayer:
                camera.Fov = Values.VerticalFov;
                camera.Attributes = Values.Dof ? Focus(FarFocusMeters, FarBlurMeters, FarBlur) : null;
                camera.Compositor = Values.MotionBlur ? new Compositor { CompositorEffects = [_motionBlur ??= new MotionBlur()] } : null;
                break;
        }
    }

    /// <summary>A lens in focus up to a distance, that blurs all from another one on.</summary>
    internal static CameraAttributesPractical Focus(float sharp, float blurred, float amount) => new()
    {
        DofBlurFarEnabled = true,
        DofBlurFarDistance = sharp,
        DofBlurFarTransition = blurred - sharp,
        DofBlurAmount = amount
    };

    /// <summary>Gives one environment the values in use.</summary>
    internal void Fit(global::Godot.Environment environment)
    {
        if (!environment.HasMeta(BloomMeta))
        {
            environment.SetMeta(BloomMeta, environment.GlowEnabled);
            environment.SetMeta(SsaoMeta, environment.SsaoEnabled);
        }
        environment.GlowEnabled = Values.Bloom && environment.GetMeta(BloomMeta).AsBool();
        environment.SsaoEnabled = Values.Ssao && environment.GetMeta(SsaoMeta).AsBool();
        bool isPlain = Values is { Gamma: 1, White: 1 };
        if (isPlain && environment.AdjustmentColorCorrection == null) return;
        environment.AdjustmentEnabled = true;
        environment.AdjustmentColorCorrection = isPlain ? null : Curve(Values.Gamma, Values.White);
    }

    private static GradientTexture1D Curve(float gamma, float white)
    {
        const int points = 33;
        float[] offsets = new float[points];
        var colors = new Color[points];
        for (int i = 0; i < points; i++)
        {
            offsets[i] = i / (points - 1f);
            float value = white * MathF.Pow(offsets[i], 1 / gamma);
            colors[i] = new Color(value, value, value);
        }
        return new GradientTexture1D { Gradient = new Gradient { Offsets = offsets, Colors = colors }, Width = 256 };
    }

    private static void SetVolume(string bus, float volume)
    {
        int index = AudioServer.GetBusIndex(bus);
        AudioServer.SetBusVolumeDb(index, Mathf.LinearToDb(Math.Max(volume, 0.0001f)));
        AudioServer.SetBusMute(index, volume <= 0);
    }

    // A smaller size on the whole screen and the render scale both shrink the scene. The windows and texts keep the screen's own sharpness.
    private static float DrawnShare(SettingValues values)
    {
        int screen = DisplayServer.ScreenGetSize().Y;
        float size = values.Fullscreen && values.Height < screen ? values.Height / (float)screen : 1;
        return size * values.RenderScale / 100;
    }

    private static void Resize(Vector2I size, bool isFullscreen)
    {
        Vector2I screen = DisplayServer.ScreenGetSize();
        if (DisplayServer.GetName() == "headless") return;
        if (isFullscreen || size.X >= screen.X || size.Y >= screen.Y)
        {
            DisplayServer.WindowSetMode(isFullscreen ? DisplayServer.WindowMode.Fullscreen : DisplayServer.WindowMode.Maximized);
            return;
        }
        DisplayServer.WindowSetMode(DisplayServer.WindowMode.Windowed);
        DisplayServer.WindowSetSize(size);
        DisplayServer.WindowSetPosition(DisplayServer.ScreenGetPosition() + (screen - size) / 2);
    }

    private SettingValues Read()
    {
        var known = new SettingValues();
        using var file = new ConfigFile();
        if (file.Load(_path) != Error.Ok) return known;
        // A value of another type or outside the original's limits counts as absent or is brought back to them.
        float Number(string key, float fallback, float low, float high)
        {
            Variant value = file.GetValue(Section, key, fallback);
            return value.VariantType is Variant.Type.Float or Variant.Type.Int && float.IsFinite(value.AsSingle()) ? Math.Clamp(value.AsSingle(), low, high) : fallback;
        }
        bool Flag(string key, bool fallback)
        {
            Variant value = file.GetValue(Section, key, fallback);
            return value.VariantType == Variant.Type.Bool ? value.AsBool() : fallback;
        }
        QualityLevel Level(string key, QualityLevel fallback, QualityLevel lowest)
        {
            Variant value = file.GetValue(Section, key, "");
            int at = value.VariantType == Variant.Type.String ? Array.IndexOf(Enum.GetNames<QualityLevel>(), value.AsString()) : -1;
            return at >= (int)lowest ? (QualityLevel)at : fallback;
        }
        // Before there were levels, one box turned all the shadows on or off.
        QualityLevel shadows = Flag("shadows", true) ? known.SunShadows : QualityLevel.Off;
        int width = (int)Number("width", known.Width, 640, 16384), height = (int)Number("height", known.Height, 480, 16384);
        // Before there was a choice, the size of the screen meant the whole screen.
        Vector2I screen = DisplayServer.ScreenGetSize();
        bool fills = file.HasSectionKey(Section, "width") && (width >= screen.X || height >= screen.Y);
        // Before there was FSR 2, a box turned FSR 1 on.
        Upscaling upscaling = file.GetValue(Section, "upscaling", "") is { VariantType: Variant.Type.String } way &&
            Array.IndexOf(Enum.GetNames<Upscaling>(), way.AsString()) is >= 0 and var at ? (Upscaling)at : Flag("sharp", false) ? Upscaling.Fsr1 : known.Upscaling;
        return VideoQuality.FitScale(new SettingValues(
            Number("gamma", known.Gamma, SettingValues.MinGamma, SettingValues.MinGamma + SettingValues.GammaRange),
            Number("fov", known.Fov, SettingValues.MinFov, SettingValues.MinFov + SettingValues.FovRange),
            Flag("vsync", known.VSync), Level("sun_shadows", shadows, QualityLevel.Off), Flag("fxaa", known.Fxaa), Flag("ssao", known.Ssao), Flag("bloom", known.Bloom),
            Number("master", known.Master, 0, 1), Number("music", known.Music, 0, 1), Number("voice", known.Voice, 0, 1), Number("sounds", known.Sounds, 0, 1),
            Number("mouse", known.MouseSensitivity, SettingValues.MinSensitivity, SettingValues.MinSensitivity + SettingValues.SensitivityRange),
            Flag("invert_mouse", known.InvertMouse),
            width, height,
            file.GetValue(Section, "keys", "") is { VariantType: Variant.Type.String } keys ? KeyMap.Clean(keys.AsString()) : "",
            Flag("hints", known.Hints),
            file.GetValue(Section, "seen_hints", "") is { VariantType: Variant.Type.String } seen
                ? string.Join(',', Enum.GetNames<KeyHint>().Intersect(seen.AsString().Split(','))) : "",
            SettingValues.Anisotropies.Last(samples => samples <= Number("anisotropy", known.Anisotropy, 1, 16)), Flag("fullscreen", fills),
            Number("gamepad", known.GamepadSensitivity, SettingValues.MinSensitivity, SettingValues.MinSensitivity + SettingValues.SensitivityRange),
            Number("gamepad_pointer", known.GamepadPointer, SettingValues.MinSensitivity, SettingValues.MinSensitivity + SettingValues.SensitivityRange),
            Flag("invert_gamepad", known.InvertGamepad), Flag("gamepad_rumble", known.GamepadRumble),
            Flag("dof", known.Dof), Flag("motion_blur", known.MotionBlur), SettingValues.Smoothings.Last(samples => samples <= Number("msaa", known.Msaa, 1, 8)),
            Level("lamp_shadows", shadows, QualityLevel.Off), Level("grass", known.Grass, QualityLevel.Low),
            VideoQuality.RenderScales.Last(scale => scale <= Number("render_scale", known.RenderScale, VideoQuality.RenderScales[0], 100)),
            SettingValues.FrameLimits.Last(limit => limit <= Number("frame_limit", known.FrameLimit, 0, 144)), upscaling,
            Number("white", known.White, SettingValues.MinWhite, 1), Flag("asked_brightness", known.AskedBrightness)));
    }

    private static (string Key, Variant Value)[] Pairs(SettingValues v) =>
    [
        ("gamma", v.Gamma), ("fov", v.Fov), ("vsync", v.VSync), ("sun_shadows", v.SunShadows.ToString()), ("fxaa", v.Fxaa), ("ssao", v.Ssao), ("bloom", v.Bloom),
        ("master", v.Master), ("music", v.Music), ("voice", v.Voice), ("sounds", v.Sounds), ("mouse", v.MouseSensitivity),
        ("invert_mouse", v.InvertMouse), ("width", v.Width), ("height", v.Height), ("keys", v.Keys),
        ("hints", v.Hints), ("seen_hints", v.SeenHints), ("anisotropy", v.Anisotropy), ("fullscreen", v.Fullscreen),
        ("gamepad", v.GamepadSensitivity), ("gamepad_pointer", v.GamepadPointer), ("invert_gamepad", v.InvertGamepad), ("gamepad_rumble", v.GamepadRumble),
        ("dof", v.Dof), ("motion_blur", v.MotionBlur), ("msaa", v.Msaa), ("lamp_shadows", v.LampShadows.ToString()),
        ("grass", v.Grass.ToString()), ("render_scale", v.RenderScale), ("frame_limit", v.FrameLimit), ("upscaling", v.Upscaling.ToString()),
        ("white", v.White), ("asked_brightness", v.AskedBrightness)
    ];
}
