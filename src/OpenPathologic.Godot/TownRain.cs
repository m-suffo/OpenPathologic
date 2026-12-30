using Godot;

namespace OpenPathologic.Godot;

/// <summary>Rain that falls through the town around the camera and splashes where it lands. Classic HD also has a particle generator
/// for its rain (class names in its binaries); the look and every number here are ours, with no original texture.</summary>
internal sealed partial class TownRain : Node3D
{
    private const float HalfWidthMeters = 17;
    private const float CloudMeters = 9;
    // The height map only covers the drops near the camera, and is drawn again each time the camera leaves a cell this big.
    private const float RoofStepMeters = 4;
    private const float RoofHeightMeters = 80;
    private const float JumpMeters = 15;
    private readonly ShaderMaterial _dropMaterial = new() { Shader = new Shader { Code = DropShader } };
    private readonly ShaderMaterial _splashMaterial = new() { Shader = new Shader { Code = SplashShader } };
    private readonly GpuParticles3D _drops;
    private readonly GpuParticlesCollisionHeightField3D _roofs;

    internal TownRain()
    {
        Name = "TownRain";
        TopLevel = true;
        Visible = false;
        var fall = new ShaderMaterial { Shader = new Shader { Code = FallShader } };
        fall.SetShaderParameter("half_width", HalfWidthMeters);
        var splashes = new GpuParticles3D
        {
            Name = "Splashes",
            Amount = 12000,
            Lifetime = 0.28,
            LocalCoords = false,
            FixedFps = 0,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            VisibilityAabb = new Aabb(-Vector3.One * 60, Vector3.One * 120),
            ProcessMaterial = new ParticleProcessMaterial { Gravity = Vector3.Zero, ScaleMin = 0.5f, ScaleMax = 1.2f },
            DrawPass1 = new QuadMesh { Size = Vector2.One, Material = _splashMaterial }
        };
        _drops = new GpuParticles3D
        {
            Name = "Drops",
            Emitting = false,
            Amount = 16000,
            Lifetime = 1.5,
            Preprocess = 1.5,
            LocalCoords = false,
            FixedFps = 0,
            CollisionBaseSize = 0.01f,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            VisibilityAabb = new Aabb(-Vector3.One * 60, Vector3.One * 120),
            ProcessMaterial = fall,
            DrawPass1 = new QuadMesh { Size = new Vector2(1, 1), Material = _dropMaterial }
        };
        AddChild(_drops);
        _drops.AddChild(splashes);
        _drops.SubEmitter = _drops.GetPathTo(splashes);
        _roofs = new GpuParticlesCollisionHeightField3D
        {
            Size = new Vector3(2 * (HalfWidthMeters + RoofStepMeters), RoofHeightMeters, 2 * (HalfWidthMeters + RoofStepMeters)),
            Resolution = GpuParticlesCollisionHeightField3D.ResolutionEnum.Resolution1024,
            UpdateMode = GpuParticlesCollisionHeightField3D.UpdateModeEnum.WhenMoved,
            TopLevel = true
        };
        // Grass would catch the drops above the ground.
        _roofs.HeightfieldMask &= ~TownEnvironment.GroundCoverLayer;
        AddChild(_roofs);
    }

    private static readonly StringName Air = "air";

    internal float Level { get; private set; }

    /// <summary>Sets how hard it rains, 0 to 1, and the colour of the air the drops are seen against.</summary>
    internal void Set(float level, Color air)
    {
        Level = level;
        Visible = level > 0;
        _drops.Emitting = level > 0;
        if (level > 0) _drops.AmountRatio = level;
        // Drops show the brighter sky above, so they stand out a little from the horizon at any hour.
        Color tint = air.SrgbToLinear();
        var rgb = new Vector3(tint.R, tint.G, tint.B) * 2.2f;
        _dropMaterial.SetShaderParameter(Air, rgb);
        _splashMaterial.SetShaderParameter(Air, rgb);
    }

    /// <summary>Keeps the rain over the camera. Drops already falling stay where they are in the world.</summary>
    internal void Follow(Vector3 camera)
    {
        if (!Visible) return;
        Vector3 cloud = camera + Vector3.Up * CloudMeters;
        bool jumped = cloud.DistanceTo(GlobalPosition) > JumpMeters;
        GlobalPosition = cloud;
        Vector3 cell = (camera / RoofStepMeters).Round() * RoofStepMeters;
        if (_roofs.GlobalPosition != cell) _roofs.GlobalPosition = cell;
        if (jumped) _drops.Restart();
    }

    // Godot's own material leaves the splash where the drop was found, up to 25 cm under the ground at this speed. This one lifts it
    // to the surface, and lets drops end without a splash on leaves, branches and railings.
    private const string FallShader = """
        shader_type particles;
        uniform float half_width;

        float random(uint n, uint seed) {
            n = (n ^ seed) * 747796405u + 2891336453u;
            n = ((n >> ((n >> 28u) + 4u)) ^ n) * 277803737u;
            return float((n >> 22u) ^ n) / 4294967295.0;
        }

        void start() {
            uint n = NUMBER * 5u;
            vec3 place = vec3(random(n, RANDOM_SEED), random(n + 1u, RANDOM_SEED), random(n + 2u, RANDOM_SEED)) * 2.0 - 1.0;
            vec3 along = normalize(vec3(0.07 + 0.03 * random(n + 3u, RANDOM_SEED), -1.0, 0.03));
            VELOCITY = along * mix(13.0, 17.0, random(n + 4u, RANDOM_SEED));
            vec3 side = normalize(cross(along, vec3(0.0, 0.0, 1.0)));
            TRANSFORM = mat4(vec4(side, 0.0), vec4(along, 0.0), vec4(cross(side, along), 0.0),
                EMISSION_TRANSFORM * vec4(place * vec3(half_width, 3.0, half_width), 1.0));
        }

        void process() {
            if (COLLIDED) {
                // A height map's normal points into the ground and its depth is negative, so only their product is used with a sign.
                if (abs(COLLISION_NORMAL.y) > 0.8 && abs(COLLISION_DEPTH) < 1.0) {
                    mat4 landing = mat4(1.0);
                    landing[3].xyz = TRANSFORM[3].xyz + COLLISION_NORMAL * COLLISION_DEPTH;
                    emit_subparticle(landing, vec3(0.0), vec4(1.0), vec4(0.0), FLAG_EMIT_POSITION);
                    emit_subparticle(landing, vec3(0.0), vec4(1.0), vec4(0.0), FLAG_EMIT_POSITION);
                }
                ACTIVE = false;
            }
        }
        """;

    // A streak along the fall that always faces the camera. Far streaks keep the width of a pixel and fade instead of flickering.
    private const string DropShader = """
        shader_type spatial;
        render_mode blend_mix, depth_draw_never, cull_disabled, shadows_disabled, fog_disabled, ambient_light_disabled, skip_vertex_transform;
        uniform vec3 air;
        const float WIDTH = 0.003;
        const float LENGTH = 0.5;
        varying float fade;

        void vertex() {
            vec3 centre = MODEL_MATRIX[3].xyz;
            vec3 along = normalize(MODEL_MATRIX[1].xyz);
            vec3 view = CAMERA_POSITION_WORLD - centre;
            float dist = length(view);
            float pixel = 2.0 * dist / (abs(PROJECTION_MATRIX[1][1]) * VIEWPORT_SIZE.y);
            float width = max(WIDTH, pixel * 1.3);
            vec3 side = normalize(cross(along, view));
            fade = sqrt(WIDTH / width) * smoothstep(0.8, 3.0, dist) * (1.0 - smoothstep(12.0, 17.0, dist));
            VERTEX = (VIEW_MATRIX * vec4(centre + side * VERTEX.x * width + along * VERTEX.y * LENGTH, 1.0)).xyz;
            NORMAL = vec3(0.0, 0.0, 1.0);
        }

        void fragment() {
            float across = 1.0 - abs(UV.x * 2.0 - 1.0);
            float ends = smoothstep(0.0, 0.35, UV.y) * smoothstep(1.0, 0.7, UV.y);
            ALBEDO = vec3(1.0);
            EMISSION = air;
            ALPHA = 0.7 * fade * across * ends;
        }

        void light() {
            DIFFUSE_LIGHT += LIGHT_COLOR * ATTENUATION * 0.12;
        }
        """;

    // One of the two particles of a landing drop is a ring that opens flat on the ground, the other a low burst of droplets.
    private const string SplashShader = """
        shader_type spatial;
        render_mode blend_mix, depth_draw_never, cull_disabled, shadows_disabled, fog_disabled, ambient_light_disabled, skip_vertex_transform;
        uniform vec3 air;
        varying float age;
        varying float fade;
        varying flat float burst;
        varying flat float seed;

        void vertex() {
            age = INSTANCE_CUSTOM.y;
            burst = float(INSTANCE_ID % 2);
            seed = fract(sin(float(INSTANCE_ID) * 12.9898) * 43758.5453);
            vec3 centre = MODEL_MATRIX[3].xyz;
            float size = length(MODEL_MATRIX[1].xyz);
            vec3 view = CAMERA_POSITION_WORLD - centre;
            fade = 1.0 - smoothstep(7.0, 14.0, length(view));
            vec3 side = normalize(cross(vec3(0.0, 1.0, 0.0), view));
            vec3 ahead = normalize(cross(side, vec3(0.0, 1.0, 0.0)));
            vec3 flat_ring = (side * VERTEX.x + ahead * VERTEX.y) * 0.13 + vec3(0.0, 0.012, 0.0);
            vec3 upright = side * VERTEX.x * 0.12 + vec3(0.0, (VERTEX.y + 0.5) * 0.09, 0.0);
            VERTEX = (VIEW_MATRIX * vec4(centre + mix(flat_ring, upright, burst) * size, 1.0)).xyz;
            NORMAL = vec3(0.0, 0.0, 1.0);
        }

        void fragment() {
            float shape;
            if (burst < 0.5) {
                float radius = length(UV * 2.0 - 1.0);
                shape = 0.32 * (1.0 - smoothstep(0.0, 0.13, abs(radius - 0.85 * sqrt(age))));
            } else {
                shape = 0.0;
                for (int i = 0; i < 4; i++) {
                    float k = fract(seed * 7.3 + float(i) * 0.37);
                    float x = (float(i) - 1.5) * 0.5 * (0.6 + 0.6 * k) * age;
                    float y = (1.3 + 1.2 * k) * age * (1.0 - age) * 1.4;
                    shape += 1.0 - smoothstep(0.02, 0.075, length(vec2((UV.x - 0.5) * 1.33 - x, 1.0 - UV.y - y)));
                }
            }
            ALBEDO = vec3(1.0);
            EMISSION = air;
            ALPHA = clamp(0.75 * shape * fade * (1.0 - age * age), 0.0, 1.0);
        }

        void light() {
            DIFFUSE_LIGHT += LIGHT_COLOR * ATTENUATION * 0.12;
        }
        """;
}
