using Godot;
using OpenPathologic.Runtime;
using Environment = Godot.Environment;

namespace OpenPathologic.Godot;

/// <summary>One corona.tex sprite of a street lamp, in metres. The stored scalar is read as the radius (hypothesis).</summary>
internal readonly record struct TownCorona(Vector3 Position, float RadiusMeters);

/// <summary>Street lamp lights, their coronas and the night-lit glass materials of the lamp meshes.</summary>
internal sealed record TownLamps(OmniLight3D[] Lights, TownCorona[] Coronas, Texture2D? CoronaTexture, StandardMaterial3D[] Glass);

internal sealed partial class TownEnvironment : Node
{
    // Render layers (bit values). Layer 1 stays the default for every other instance.
    internal const string GroupName = "town_environment";
    internal const uint LampFixtureLayer = 1u << 1;
    internal const uint GroundCoverLayer = 1u << 2;
    internal static readonly Color LampColor = new(1, 0.9f, 0.72f);
    // Fallback corona radius when the data has none, in metres.
    private const float DefaultCoronaRadiusMeters = 0.3f;
    // Tuned (for visible outdoor shadows, 2026-12-22): sun energy, and the share of ambient it replaces in full sun.
    private const float SunEnergy = 1.5f;
    private const float SunAmbientCut = 0.45f;
    // Linear luma of the weather.bin day ambient (150, 140, 100).
    private const float DayAmbientLinear = 0.255f;
    // Tuned (for faint shadows in the rain, 2026-12-22): the share of sunlight the heaviest rain takes away, and the
    // share of SunAmbientCut it gives back. Chosen at street level: the shadow of a house is about 20 % darker than the lit street.
    private const float RainSunLoss = 0.45f;
    private const float RainAmbientReturn = 0.2f;
    // Tuned: the apparent size of the sun, and what the heaviest rain adds to it. With 3 more degrees the shadows vanish at eye level.
    private const float SunAngleDegrees = 0.6f;
    private const float ShadowReachMeters = 150;
    private const float RainSunAngleDegrees = 1.5f;
    // Deviation from the original: weather.bin has no moon (the sun is black at night). A cold, very dim moon gives night shadows.
    // Chosen against an original night capture (2026-12-22): dark enough for the hand lamp to matter.
    private const float MoonEnergy = 0.112f;
    // Tuned by eye with the light panel (2026-12-22): the share of the weather.bin ambient kept by day and at full night.
    private const float DayAmbient = 0.55f;
    private const float NightAmbient = 0.45f;
    // Tuned by eye with the light panel (2026-12-23): the share of that ambient left in full rain, at any hour.
    private const float RainAmbient = 0.8f;
    // Deviation from the original, our choice (2026-12-23): the weather.bin fog looked grey over the darker night ground.
    private const float NightSky = 0.63f;
    // Tuned with that capture: the light a street lamp throws at full night, and what is left of it when the lamp turns on.
    private const float LampNightEnergy = 0.357f;
    private const float LampDuskEnergy = 0.182f;
    // Tuned: a fainter halo around the street lamps (2026-12-22).
    private const float CoronaStrength = 0.42f;
    // Ours (2026-12-26): how far the town is drawn. The fog of weather.bin hides everything from 50 m on, so what
    // comes into the picture is already covered.
    internal const float DrawMeters = 60;
    private static readonly string[] Faces = ["bk", "ft", "lt", "rt", "up"];
    private readonly Dictionary<string, Texture2D> _textures = new(StringComparer.OrdinalIgnoreCase);
    private TownWeather? _weather;
    internal TownWeather? Weather => _weather;
    private TownRain? _rain;
    private bool _forceRain;
    private WeatherSample? _last;
    private LightTuning _tuning = new();
    /// <summary>Development factors over the lights (<see cref="LightPanel"/>); setting them relights the town on the next frame.</summary>
    internal LightTuning Tuning
    {
        get => _tuning;
        set
        {
            if (_tuning == value) return;
            _tuning = value;
            _last = null;
            _lampNight = -1;
        }
    }
    // Tuned: the sun turns in steps this small, so the shadow map does not shimmer on every frame.
    private const float SunStepDegrees = 0.1f;
    private readonly ShaderMaterial _sky = new() { Shader = new Shader { Code = SkyShader } };
    // Energy, aerial perspective and shadow cutoff retain the visual fits from ENG-12j.
    private readonly Environment _environment = new()
    {
        AmbientLightSource = Environment.AmbientSource.Color,
        AmbientLightEnergy = 1.22f,
        FogEnabled = true,
        FogMode = Environment.FogModeEnum.Depth,
        FogAerialPerspective = 0.85f,
        // Hypothesis: the original mixes the fog with the colors of the screen, evenly from its start to its end. Ours mixes linear light,
        // where a light fog wins over dark walls: it was seen to whiten what is behind (2026-12-26). This curve gives dark walls that mix.
        FogDepthCurve = 1.5f,
        FogDensity = 1,
        FogSkyAffect = 0,
        // Tuned: Classic HD looks dry and washed out (beige haze, low saturation). Subtle, weather.bin colours untouched.
        AdjustmentEnabled = true,
        AdjustmentSaturation = 0.84f,
        AdjustmentContrast = 1.06f
    };

    /// <summary>The bloom and the ambient occlusion of the town and the rooms.</summary>
    internal static void AddEffects(Environment environment)
    {
        // Tuned: soft halo only on what exceeds 1.0 (lit windows, lamp halos), never on the daylight sky.
        environment.GlowEnabled = true;
        environment.GlowIntensity = 0.8f;
        environment.GlowStrength = 1;
        environment.GlowBloom = 0;
        environment.GlowHdrThreshold = 1;
        environment.GlowBlendMode = Environment.GlowBlendModeEnum.Softlight;
        // Tuned: moderate ambient occlusion darkens corners and eaves so façades do not look flat.
        environment.SsaoEnabled = true;
        environment.SsaoRadius = 1.6f;
        environment.SsaoIntensity = 1.6f;
        environment.SsaoPower = 1.5f;
        environment.SsaoDetail = 0.5f;
        environment.SsaoLightAffect = 0.15f;
    }

    // The rest of their shadows, which the settings change, is in VideoQuality.
    private readonly DirectionalLight3D _sun = new()
    {
        LightEnergy = SunEnergy,
        // Tuned (2026-12-22): sharper and darker than ENG-41ad (1.2 / 1.8 / 0.8) so cast shadows read in daylight.
        LightAngularDistance = SunAngleDegrees,
        ShadowBlur = 1.0f,
        ShadowOpacity = 1.0f,
        // Tuned: how far toward the sun each split looks for casters, in metres. With the default 20 the split at the player's feet
        // missed the top of the Cathedral, and its shadow stopped at a line that moved with the camera.
        DirectionalShadowPancakeSize = ShadowReachMeters,
        ShadowBias = 0.05f,
        ShadowNormalBias = 1.4f
    };
    // Tuned: a second direction so the moon does not repeat the sun's shadows.
    private readonly DirectionalLight3D _moon = new()
    {
        RotationDegrees = new Vector3(-38, 135, 0),
        LightColor = new Color(0.62f, 0.7f, 0.9f),
        LightEnergy = 0,
        LightAngularDistance = 0.5f,
        ShadowBlur = 1.5f,
        ShadowOpacity = 0.9f,
        DirectionalShadowPancakeSize = ShadowReachMeters,
        ShadowBias = 0.05f,
        ShadowNormalBias = 1.4f,
        Visible = false
    };
    private TownLamps _lamps = new([], [], null, []);
    private StandardMaterial3D[] _groundCover = [];
    private (QualityLevel Sun, QualityLevel Grass) _levels = (QualityLevel.High, QualityLevel.High);
    private float _distanceShare = 1;
    private TownDetail? _detail;
    private MultiMeshInstance3D? _coronas;
    private readonly ShaderMaterial _coronaMaterial = new() { Shader = new Shader { Code = CoronaShader } };
    private float _lampNight = -1;

    internal static void Add(Node3D parent, bool forceRain, Func<string, Texture2D> texture, TownWeather? weather,
        TownLamps? lamps = null, StandardMaterial3D[]? groundCover = null)
    {
        var node = new TownEnvironment { _weather = weather, _forceRain = forceRain, _lamps = lamps ?? new([], [], null, []), _groundCover = groundCover ?? [] };
        node.AddToGroup(GroupName);
        VideoQuality.FitSun(node._sun, QualityLevel.High);
        VideoQuality.FitSun(node._moon, QualityLevel.High);
        // The settings, if there are any, fit it here.
        parent.AddChild(node);
        AddEffects(node._environment);
        node.AddChild(new WorldEnvironment { Environment = node._environment });
        node.AddChild(node._sun);
        node.AddChild(node._moon);
        foreach (OmniLight3D lamp in node._lamps.Lights)
        {
            // A lamp never shadows itself (lamp head, globe, pole) nor the vegetation (cost). All of them cast shadows, always: when only
            // the nearest did, whole walls went dark or light with one step. Godot skips the lamps out of the picture.
            lamp.ShadowCasterMask &= ~(LampFixtureLayer | GroundCoverLayer);
            lamp.ShadowEnabled = true;
        }
        if (weather == null)
        {
            // Standalone geometry checks and older imports have no weather script.
            node._environment.AmbientLightColor = Color.Color8(70, 70, 70);
            node._environment.FogEnabled = false;
            node._sun.Visible = false;
            return;
        }
        foreach (string name in SkyTextures(weather))
            node._textures.Add(name, texture(name));
        node.AddCoronas();
        node._environment.BackgroundMode = Environment.BGMode.Sky;
        node._environment.Sky = new Sky { SkyMaterial = node._sky };
        node._rain = new TownRain();
        node.AddChild(node._rain);
        node.UpdateWeather();
    }

    /// <summary>The textures <see cref="Add"/> asks for, each once.</summary>
    internal static IEnumerable<string> SkyTextures(TownWeather? weather) =>
        weather?.Presets.SelectMany(preset => preset.Sky).Distinct(StringComparer.OrdinalIgnoreCase) ?? [];

    // The town leaves the tree while the player is in a house.
    public override void _EnterTree() => ShareShadowMap(isStreet: true);

    public override void _ExitTree() => ShareShadowMap(isStreet: false);

    private void ShareShadowMap(bool isStreet)
    {
        if (GetViewport() == GetTree().Root) VideoQuality.ShareShadowMap(GetTree().Root, isStreet);
    }

    public override void _Process(double delta)
    {
        UpdateWeather();
        if (GetViewport()?.GetCamera3D() is not { } camera) return;
        _rain?.Follow(camera.GlobalPosition);
        _detail?.Follow(camera.GlobalPosition);
    }

    /// <summary>Gives the town the levels of the settings. It starts with the high ones.</summary>
    internal void Fit(QualityLevel sun, QualityLevel grass)
    {
        if (_levels == (sun, grass)) return;
        _levels = (sun, grass);
        VideoQuality.FitSun(_sun, sun);
        VideoQuality.FitSun(_moon, sun);
        float reach = VideoQuality.CasterReach(sun);
        GroundCover? cover = VideoQuality.Cover(grass);
        if (_detail == null && float.IsInfinity(reach) && cover == null) return;
        _detail ??= new TownDetail(GetParent());
        // At once: a menu over the game stops the town.
        _detail.Set(reach, cover, GetViewport().GetCamera3D()?.GlobalPosition ?? Vector3.Zero);
        if (float.IsInfinity(reach) && cover == null) _detail = null;
    }

    // Kept: the weather sets them in every frame in which it changes.
    private static readonly StringName SkyBlend = "blend", SkyRain = "rain", SkyHorizon = "horizon", SkyBrightness = "brightness", CoronaGlow = "strength";

    private void UpdateWeather()
    {
        if (_weather == null) return;
        TurnSun(_weather.SkyHours);
        WeatherSample sample = _weather.Current;
        if (_forceRain) sample = sample with { RainLevel = 1 };
        if (_last == sample) return;
        if (_last?.From != sample.From || _last?.To != sample.To)
        {
            Bind("first_", sample.From);
            Bind("second_", sample.To);
        }
        _sky.SetShaderParameter(SkyBlend, sample.Blend);
        _sky.SetShaderParameter(SkyRain, sample.RainSkyBlend);
        _sky.SetShaderParameter(SkyHorizon, new Vector3(sample.Fog.X, sample.Fog.Y, sample.Fog.Z));
        // Visual hypotheses: clouds suppress direct light and darken ambient slightly.
        // The observed SetAmbientMod is a lightning tint, not sustained attenuation.
        _sun.LightColor = Rgb(sample.Sun);
        // Energy is linear light. Scaling the sRGB colour instead cut far more than its factor said.
        _sun.LightEnergy = _tuning.Sun * SunEnergy * (1 - RainSunLoss * sample.RainLevel);
        // Tuned: no shadow pass while the weather.bin sun is black (night).
        _sun.Visible = sample.Sun.X + sample.Sun.Y + sample.Sun.Z > 0.01f;
        // Tuned: an overcast sky also blurs the shadow edges. The wider sun melts them more the farther they fall from the caster.
        _sun.ShadowBlur = 1 + sample.RainLevel;
        _sun.LightAngularDistance = SunAngleDegrees + RainSunAngleDegrees * sample.RainLevel;
        _environment.AmbientLightColor = Rgb(sample.Ambient * (1 - 0.12f * sample.RainLevel) + sample.AmbientMod * 0.12f);
        float luma = 0.299f * sample.Ambient.X + 0.587f * sample.Ambient.Y + 0.114f * sample.Ambient.Z;
        // Tuned: in full sun the ambient gives up SunAmbientCut to the brighter sun, so shadowed sides read darker than lit ones.
        float sunLuma = 0.299f * sample.Sun.X + 0.587f * sample.Sun.Y + 0.114f * sample.Sun.Z;
        float daylight = Math.Clamp(sunLuma / 0.4f, 0, 1) * (1 - RainAmbientReturn * sample.RainLevel);
        float night = Math.Clamp((0.5f - luma) / 0.2f, 0, 1);
        float ambient = _tuning.Ambient * float.Lerp(DayAmbient, NightAmbient, night) * float.Lerp(1, RainAmbient, sample.RainLevel);
        _environment.AmbientLightEnergy = ambient * 1.22f * (1 - SunAmbientCut * daylight);
        // The grass fill was tuned by day. It stands for ambient light, so it dims with it instead of glowing at night.
        float fill = ambient * Math.Min(1, new Color(luma, luma, luma).SrgbToLinear().R / DayAmbientLinear);
        foreach (StandardMaterial3D material in _groundCover) material.EmissionEnergyMultiplier = fill;
        _detail?.Dim(fill);
        _moon.LightEnergy = _tuning.Moon * MoonEnergy * night * (1 - 0.7f * sample.RainLevel);
        _moon.Visible = _moon.LightEnergy > 0.01f;
        SetLampNight(night);
        // The fog colour paints the horizon and most of the sky, so both dim together.
        float sky = _tuning.Sky * float.Lerp(1, NightSky, night);
        _environment.FogLightColor = Rgb(sample.Fog * sky);
        _sky.SetShaderParameter(SkyBrightness, sky);
        _rain!.Set(sample.RainLevel, _environment.FogLightColor);
        FitFog(sample);
        _last = sample;
    }

    private void FitFog(WeatherSample sample)
    {
        _environment.FogDepthBegin = float.Lerp(sample.From.FogStart, sample.To.FogStart, sample.Blend) / RoomGeometry.UnitsPerMeter * _distanceShare;
        _environment.FogDepthEnd = float.Lerp(sample.From.FogEnd, sample.To.FogEnd, sample.Blend) / RoomGeometry.UnitsPerMeter * _distanceShare;
    }

    /// <summary>Only for measuring (notebook-test): draws the town as if it were drawn up to <paramref name="drawMeters"/>, with the fog and
    /// the shadows of the sun and the moon in proportion. (<see cref="DrawMeters"/>, true) gives back the game's picture. The camera is the
    /// caller's. It works while the game is paused. Call it after the settings, which fit the shadows again.</summary>
    internal void Measure(float drawMeters, bool hasFog)
    {
        _distanceShare = drawMeters / DrawMeters;
        _environment.FogEnabled = hasFog && _weather != null;
        if (_last is { } sample) FitFog(sample);
        foreach (DirectionalLight3D light in new[] { _sun, _moon })
        {
            VideoQuality.FitSun(light, _levels.Sun);
            if (light.ShadowEnabled) light.DirectionalShadowMaxDistance *= _distanceShare;
        }
        // The grass has its own end, which would stop it short of a longer distance.
        foreach (Node batch in GetParent().FindChildren("*", nameof(MultiMeshInstance3D), owned: false))
            if (batch is MultiMeshInstance3D { Layers: GroundCoverLayer } grass)
                grass.VisibilityRangeEnd = TownBuild.GroundCoverMeters * Math.Max(1, _distanceShare);
    }

    // Godot looks along -Z, which is north on the town map, so yaw 0 puts the sun in the south and a positive yaw in the east.
    private void TurnSun(double hours)
    {
        SunPosition position = SunPosition.At(hours % 24);
        var rotation = new Vector3(-Mathf.Snapped(position.ElevationDegrees, SunStepDegrees),
            Mathf.Snapped(position.AzimuthDegrees, SunStepDegrees), 0);
        if (!_sun.RotationDegrees.IsEqualApprox(rotation)) _sun.RotationDegrees = rotation;
    }

    // Tuned: the street lamps are the white lights of the scene (always on in the data). Night factor 0..1 from the weather.bin ambient
    // brightness: lit only when it is dim, so day and dawn keep their old look and cost nothing. A warm tint and a billboard halo
    // (one MultiMesh draw) stand in for the lamp globe.
    private void SetLampNight(float night)
    {
        if (_lamps.Lights.Length == 0 || Math.Abs(night - _lampNight) < 0.002f) return;
        _lampNight = night;
        foreach (OmniLight3D lamp in _lamps.Lights)
        {
            lamp.Visible = night > 0;
            lamp.LightColor = LampColor;
            lamp.LightEnergy = _tuning.StreetLamps * float.Lerp(LampDuskEnergy, LampNightEnergy, night);
        }
        // Tuned: the glass of the lamp meshes glows only at night.
        foreach (StandardMaterial3D glass in _lamps.Glass) glass.EmissionEnergyMultiplier = 1.5f * night;
        if (_coronas != null) _coronas.Visible = night > 0;
        _coronaMaterial.SetShaderParameter(CoronaGlow, _tuning.Halo * CoronaStrength * night);
    }

    // The original stores one corona.tex sprite per street lamp (light extras, ENG-11c). Each instance scale carries its radius.
    // Without coronas in the data, fall back to the lamp positions at a small fixed size.
    private void AddCoronas()
    {
        TownCorona[] coronas = _lamps.Coronas.Length > 0 ? _lamps.Coronas :
            [.. _lamps.Lights.Select(lamp => new TownCorona(lamp.GlobalPosition, DefaultCoronaRadiusMeters))];
        if (coronas.Length == 0) return;
        _coronaMaterial.SetShaderParameter("has_texture", _lamps.CoronaTexture != null);
        if (_lamps.CoronaTexture != null) _coronaMaterial.SetShaderParameter("corona", _lamps.CoronaTexture);
        var multi = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            Mesh = new QuadMesh { Size = new Vector2(2, 2), Material = _coronaMaterial },
            InstanceCount = coronas.Length
        };
        for (int i = 0; i < coronas.Length; i++)
        {
            float radius = coronas[i].RadiusMeters;
            multi.SetInstanceTransform(i, new Transform3D(Basis.FromScale(new Vector3(radius, radius, radius)), coronas[i].Position));
        }
        _coronas = new MultiMeshInstance3D
        {
            Multimesh = multi,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            CustomAabb = new Aabb(new Vector3(-1000, -100, -1000), new Vector3(2000, 300, 2000)),
            Visible = false
        };
        AddChild(_coronas);
    }

    // Camera-facing sprite of the instance radius, additive. It reads as a ball of glow, not a card: each pixel keeps the share of the
    // ball in front of the scene there, so walls hide it and the lamp post fades into it without a cut. Tuned: the tint, the strength
    // and the shrinking near the player, where the full radius filled the screen. The sprite colours come from corona.tex when present.
    private const string CoronaShader = """
        shader_type spatial;
        render_mode unshaded, blend_add, depth_draw_never, depth_test_disabled, cull_disabled, fog_disabled, shadows_disabled;
        uniform float strength = 0.0;
        uniform bool has_texture = false;
        uniform sampler2D corona : source_color, filter_linear, repeat_disable;
        uniform sampler2D scene_depth : hint_depth_texture, filter_nearest, repeat_disable;
        varying flat float lamp_distance;
        varying flat float lamp_radius;
        void vertex() {
            vec3 center = (VIEW_MATRIX * vec4(MODEL_MATRIX[3].xyz, 1.0)).xyz;
            float radius = length(MODEL_MATRIX[0].xyz);
            lamp_distance = length(center);
            radius *= clamp(lamp_distance / 6.0, 0.3, 1.0);
            lamp_radius = radius;
            POSITION = PROJECTION_MATRIX * vec4(center + vec3(VERTEX.xy * radius, 0.0), 1.0);
        }
        void fragment() {
            vec4 sprite = has_texture ? texture(corona, UV)
                : vec4(vec3(pow(clamp(1.0 - length(UV - vec2(0.5)) * 2.0, 0.0, 1.0), 2.2)), 1.0);
            vec4 scene = INV_PROJECTION_MATRIX * vec4(SCREEN_UV * 2.0 - 1.0, texture(scene_depth, SCREEN_UV).r, 1.0);
            float ahead = (length(scene.xyz / scene.w) - lamp_distance + lamp_radius) / (2.0 * lamp_radius);
            ALBEDO = sprite.rgb * sprite.a * vec3(1.0, 0.86, 0.62) * strength * clamp(ahead, 0.0, 1.0);
        }
        """;

    internal void CheckRain()
    {
        if (_weather == null) throw new InvalidOperationException("Missing weather on the town.");
        WeatherSample clear = _weather.Current;
        _forceRain = true;
        UpdateWeather();
        Verify(clear with { RainLevel = 1 });
        _forceRain = false;
        UpdateWeather();
        Verify(clear);

        void Verify(WeatherSample expected)
        {
            if (_rain!.Level != expected.RainLevel ||
                _sky.GetShaderParameter("rain").AsSingle() != expected.RainLevel ||
                !_environment.FogLightColor.IsEqualApprox(Rgb(expected.Fog * _sky.GetShaderParameter("brightness").AsSingle())))
                throw new InvalidOperationException("Unexpected rain sky, streaks or fog.");
        }
    }

    private static Color Rgb(System.Numerics.Vector3 rgb) => new(rgb.X, rgb.Y, rgb.Z);

    private void Bind(string prefix, WeatherPreset preset)
    {
        for (int i = 0; i < Faces.Length; i++)
        {
            _sky.SetShaderParameter(prefix + Faces[i], _textures[preset.Sky[i]]);
            _sky.SetShaderParameter("wet_" + prefix + Faces[i], _textures[preset.Sky[i + Faces.Length]]);
        }
    }

    internal static ShaderMaterial Water(bool rainyDawn)
    {
        // Tuned, static ripple highlights. More opaque at grazing angles so
        // the paving remains visible from above without exposing the riverbed.
        var material = new ShaderMaterial
        {
            Shader = new Shader
            {
                Code = """
                    shader_type spatial;
                    render_mode unshaded, cull_disabled;
                    uniform float reflection;
                    varying vec2 position;
                    void vertex() {
                        position = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xz;
                    }
                    void fragment() {
                        float grazing = clamp(1.0 - abs(dot(NORMAL, VIEW)), 0.0, 1.0);
                        vec2 p = position + 0.38 * sin(position.yx * 2.1 + sin(position.xy * 1.7));
                        float wave = sin(p.y * 8.0 + p.x * 3.5) * sin(p.x * 5.2 - p.y * 4.6);
                        ALBEDO = vec3(0.009, 0.004, 0.003) +
                            reflection * (1.0 + 0.24 * wave) * pow(grazing, 3.0) * vec3(0.072, 0.043, 0.023);
                        ALPHA = mix(0.65, 0.99, smoothstep(0.18, 0.83, grazing));
                    }
                    """
            }
        };
        material.SetShaderParameter("reflection", rainyDawn ? 1f : 0.04f);
        return material;
    }

    // The four 2:1 textures stop at the horizon. The bottom edge of the
    // square cap matches the top of ft. Blend in display space like the fog.
    private const string SkyShader = """
        shader_type sky;
        uniform vec3 horizon;
        uniform float blend;
        uniform float haze = 0.6;
        uniform float brightness = 1.0;
        uniform sampler2D first_ft : repeat_disable, filter_linear;
        uniform sampler2D first_rt : repeat_disable, filter_linear;
        uniform sampler2D first_bk : repeat_disable, filter_linear;
        uniform sampler2D first_lt : repeat_disable, filter_linear;
        uniform sampler2D first_up : repeat_disable, filter_linear;
        uniform sampler2D second_ft : repeat_disable, filter_linear;
        uniform sampler2D second_rt : repeat_disable, filter_linear;
        uniform sampler2D second_bk : repeat_disable, filter_linear;
        uniform sampler2D second_lt : repeat_disable, filter_linear;
        uniform sampler2D second_up : repeat_disable, filter_linear;

        uniform float rain;
        uniform sampler2D wet_first_bk : repeat_disable, filter_linear;
        uniform sampler2D wet_first_ft : repeat_disable, filter_linear;
        uniform sampler2D wet_first_lt : repeat_disable, filter_linear;
        uniform sampler2D wet_first_rt : repeat_disable, filter_linear;
        uniform sampler2D wet_first_up : repeat_disable, filter_linear;
        uniform sampler2D wet_second_bk : repeat_disable, filter_linear;
        uniform sampler2D wet_second_ft : repeat_disable, filter_linear;
        uniform sampler2D wet_second_lt : repeat_disable, filter_linear;
        uniform sampler2D wet_second_rt : repeat_disable, filter_linear;
        uniform sampler2D wet_second_up : repeat_disable, filter_linear;

        vec3 face(sampler2D a, sampler2D b, sampler2D c, sampler2D e, vec2 uv) {
            return mix(mix(texture(a, uv).rgb, texture(b, uv).rgb, blend),
                mix(texture(c, uv).rgb, texture(e, uv).rgb, blend), rain);
        }

        void sky() {
            vec3 d = EYEDIR / max(max(abs(EYEDIR.x), abs(EYEDIR.z)), abs(EYEDIR.y));
            vec3 clouds;
            // Not d.y >= 1.0: rounding in the division above sent part of the top face to the sides, as noise.
            if (EYEDIR.y >= max(abs(EYEDIR.x), abs(EYEDIR.z))) {
                clouds = face(first_up, second_up, wet_first_up, wet_second_up, 0.5 - vec2(-d.x, d.z) * 0.5);
            } else if (abs(d.x) > abs(d.z)) {
                clouds = d.x > 0.0 ? face(first_rt, second_rt, wet_first_rt, wet_second_rt, vec2(0.5 + d.z * 0.5, 1.0 - d.y))
                                   : face(first_lt, second_lt, wet_first_lt, wet_second_lt, vec2(0.5 - d.z * 0.5, 1.0 - d.y));
            } else {
                clouds = d.z < 0.0 ? face(first_ft, second_ft, wet_first_ft, wet_second_ft, vec2(0.5 + d.x * 0.5, 1.0 - d.y))
                                   : face(first_bk, second_bk, wet_first_bk, wet_second_bk, vec2(0.5 - d.x * 0.5, 1.0 - d.y));
            }
            // Hypothesis (2026-12-21): the original veils the whole sky in the fog colour; its day-one noon capture
            // shows a flat sky close to the fog. The amount is tuned, not read from the data.
            clouds = mix(clouds, horizon, haze);
            // Horizon fade tuned against the gate and canal views.
            COLOR = pow(brightness * mix(horizon, clouds, smoothstep(0.0, 0.95, EYEDIR.y)), vec3(2.2));
        }
        """;
}
