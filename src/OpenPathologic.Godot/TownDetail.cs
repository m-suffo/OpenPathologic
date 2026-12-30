using Godot;

namespace OpenPathologic.Godot;

/// <summary>What a town leaves out far from the eye when its shadows or its grass are under the high level (ENG-135, ENG-138): the plants
/// that shrink away and the shadows of what stands far. <see cref="TownEnvironment"/> makes it the first time a level asks for it, so the
/// high level costs nothing. The nodes and the meshes belong to the town. Main thread only.</summary>
internal sealed class TownDetail
{
    // Reeds and other tall plants show from afar: they always stay.
    private const float TallMeters = 1.2f;
    // The ground, which every shadow falls on, is one mesh of the whole town.
    private const float GroundMeters = 300;
    private const float StepMeters = 1;

    // One thing of the town that casts shadows. Only low plants have a batch.
    private sealed class Item(GeometryInstance3D node, Aabb box, MultiMesh? plants)
    {
        internal GeometryInstance3D Node { get; } = node;
        internal Aabb Box { get; } = box;
        internal MultiMesh? Plants { get; } = plants;
        internal bool IsShadowless { get; set; }
        internal bool IsHidden { get; set; }
    }

    private readonly List<Item> _items = [];
    private readonly List<(ArrayMesh Mesh, int Surface, StandardMaterial3D Own, ShaderMaterial Thin)> _surfaces = [];
    private float _casterMeters = float.PositiveInfinity;
    private GroundCover? _cover;
    private bool _isThin;
    private Vector3 _lastEye = Vector3.Inf;

    /// <summary>Finds the buildings, objects and plants of a town that is in the tree.</summary>
    internal TownDetail(Node town)
    {
        foreach (Node child in town.GetChildren())
            foreach (Node each in child is TownSubsetView ? child.GetChildren() : [child])
                if (each is GeometryInstance3D { CastShadow: GeometryInstance3D.ShadowCastingSetting.On } node && IsPart(node))
                    _items.Add(new Item(node, node.GlobalTransform * node.GetAabb(), LowPlants(node)));
        var materials = new Dictionary<StandardMaterial3D, ShaderMaterial>();
        Shader twoSided = new() { Code = GrassShader }, oneSided = new() { Code = GrassShader.Replace("cull_disabled", "cull_back", StringComparison.Ordinal) };
        foreach (ArrayMesh mesh in _items.Select(item => item.Plants?.Mesh).OfType<ArrayMesh>().Distinct())
            for (int i = 0; i < mesh.GetSurfaceCount(); i++)
            {
                if (mesh.SurfaceGetMaterial(i) is not StandardMaterial3D own) continue;
                if (!materials.TryGetValue(own, out ShaderMaterial? thin))
                    materials.Add(own, thin = Thin(own, own.CullMode == BaseMaterial3D.CullModeEnum.Disabled ? twoSided : oneSided));
                _surfaces.Add((mesh, i, own, thin));
            }
    }

    // People move, and what is not a mesh of the town has its own rules.
    private static bool IsPart(GeometryInstance3D node) => node switch
    {
        MultiMeshInstance3D => node.Layers == TownEnvironment.GroundCoverLayer,
        MeshInstance3D { Skin: null } mesh => !mesh.HasMeta(RoomBuilder.ActorMeta) && mesh.GetAabb().Size.Length() < GroundMeters,
        _ => false
    };

    private static MultiMesh? LowPlants(GeometryInstance3D node) =>
        node is MultiMeshInstance3D { Multimesh: { Mesh: { } mesh } batch } && Height(mesh) < TallMeters ? batch : null;

    // A plant that was cut has its whole box apart (TownMeshes): its own is smaller.
    private static float Height(Mesh mesh) => mesh is ArrayMesh { CustomAabb: { Size.Y: > 0 } box } ? box.Size.Y : mesh.GetAabb().Size.Y;

    /// <summary>Uses these limits from now on. <paramref name="casterMeters"/> is how far from the eye something still casts its shadow;
    /// without a <paramref name="cover"/> all the grass is there.</summary>
    internal void Set(float casterMeters, GroundCover? cover, Vector3 eye)
    {
        (_casterMeters, _cover) = (casterMeters, cover);
        foreach (Item item in _items)
        {
            // -1 is all of them.
            if (item.Plants is { } batch && GodotObject.IsInstanceValid(item.Node))
                batch.VisibleInstanceCount = cover is { Share: < 1 } ? Mathf.CeilToInt(batch.InstanceCount * cover.Share) : -1;
        }
        foreach (var (mesh, surface, own, thin) in _surfaces)
        {
            if (cover != null)
            {
                thin.SetShaderParameter("eye_from", cover.ThinsFrom);
                thin.SetShaderParameter("eye_to", cover.EndsAt);
                thin.SetShaderParameter("shade_from", cover.ShadowThinsFrom);
                thin.SetShaderParameter("shade_to", cover.ShadowThinAt);
                thin.SetShaderParameter("kept", cover.CasterShare);
                thin.SetShaderParameter("grown", cover.CasterGrowth);
                thin.SetShaderParameter("emission_energy", own.EmissionEnergyMultiplier);
            }
            if (_isThin != (cover != null)) mesh.SurfaceSetMaterial(surface, cover != null ? thin : own);
        }
        _isThin = cover != null;
        Look(eye);
    }

    private static readonly StringName Emission = "emission_energy";

    /// <summary>The grass follows the ambient light, as its own materials do.</summary>
    internal void Dim(float fill)
    {
        if (!_isThin) return;
        foreach (var (_, _, _, thin) in _surfaces) thin.SetShaderParameter(Emission, fill);
    }

    /// <summary>Looks again at what is too far, once the eye has moved a metre.</summary>
    internal void Follow(Vector3 eye)
    {
        if (eye.DistanceTo(_lastEye) >= StepMeters) Look(eye);
    }

    // What the shader would shrink to nothing, or no shadow may come from, leaves the lists of the engine: it costs no draw.
    private void Look(Vector3 eye)
    {
        _lastEye = eye;
        foreach (Item item in _items)
        {
            if (!GodotObject.IsInstanceValid(item.Node)) continue;
            // The next look comes after a step.
            float away = eye.DistanceTo(eye.Clamp(item.Box.Position, item.Box.End)) - StepMeters;
            bool isShadowless = away > _casterMeters, isHidden = item.Plants != null && _cover != null && away > _cover.EndsAt;
            if (isShadowless != item.IsShadowless)
                item.Node.CastShadow = isShadowless ? GeometryInstance3D.ShadowCastingSetting.Off : GeometryInstance3D.ShadowCastingSetting.On;
            if (isHidden != item.IsHidden) item.Node.Visible = !isHidden;
            (item.IsShadowless, item.IsHidden) = (isShadowless, isHidden);
        }
    }

    private static ShaderMaterial Thin(StandardMaterial3D own, Shader shader)
    {
        var material = new ShaderMaterial { Shader = shader };
        material.SetShaderParameter("albedo_texture", own.AlbedoTexture);
        material.SetShaderParameter("albedo", own.AlbedoColor);
        material.SetShaderParameter("emission", own.EmissionEnabled ? own.Emission : Colors.Black);
        material.SetShaderParameter("cutoff", own.Transparency == BaseMaterial3D.TransparencyEnum.AlphaScissor ? own.AlphaScissorThreshold : 0f);
        return material;
    }

    // The look of the plants' own material. The place of each plant decides, between two distances, where it shrinks away in the last metre;
    // another draw of the same place decides where its shadow becomes simpler: some plants cast a larger one and the others none.
    private const string GrassShader = """
        shader_type spatial;
        render_mode blend_mix, depth_draw_opaque, cull_disabled, diffuse_burley, specular_schlick_ggx;
        uniform sampler2D albedo_texture : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
        uniform vec4 albedo : source_color;
        uniform vec4 emission : source_color;
        uniform float emission_energy;
        uniform float cutoff;
        uniform float eye_from;
        uniform float eye_to;
        uniform float shade_from;
        uniform float shade_to;
        uniform float kept;
        uniform float grown;

        float chance(vec2 place, float seed) {
            return fract(sin(dot(place, vec2(12.9898, 78.233)) + seed) * 43758.5453);
        }

        void vertex() {
            vec2 place = MODEL_MATRIX[3].xz;
            // The eye of the picture, in the shadow maps too.
            float away = distance(MODEL_MATRIX[3].xyz, MAIN_CAM_INV_VIEW_MATRIX[3].xyz);
            float end = mix(eye_from + 1.0, eye_to, chance(place, 0.0));
            float size = 1.0 - smoothstep(end - 1.0, end, away);
            if (IN_SHADOW_PASS) {
                float start = mix(shade_from, shade_to - 1.0, chance(place, 1.7));
                size *= mix(1.0, chance(place, 3.1) < kept ? grown : 0.0, smoothstep(start, start + 1.0, away));
            }
            VERTEX *= size;
        }

        void fragment() {
            vec4 color = texture(albedo_texture, UV);
            ALBEDO = albedo.rgb * color.rgb;
            METALLIC = 0.0;
            SPECULAR = 0.5;
            ROUGHNESS = 1.0;
            EMISSION = emission.rgb * color.rgb * emission_energy;
            ALPHA = albedo.a * color.a;
            ALPHA_SCISSOR_THRESHOLD = cutoff;
        }
        """;
}
