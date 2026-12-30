using Godot;

namespace OpenPathologic.Godot;

/// <summary>How the bodies of our own (<see cref="OwnModel"/>) take the light: skin, hair, leather and embroidery (ENG-119). Main thread only.</summary>
internal static class OwnLook
{
    // The materials of the file that ask for more than a plain one.
    private const string SkinName = "Skin", ClothName = "Ropa";
    // By eye, in the talk with Burah: the lamps of the rooms are stronger than those of the films.
    private const float RoomShare = 0.8f;

    // The light of the films (FilmFigure), with the relief of its textures and the shine of its leather. The lamps of the
    // film ask for no shine, so it is worked out here.
    // Only what has a relief asks for one: on the thin triangles of the hair it gave white lines.
    private const string Relief = "NORMAL_MAP = texture(relief, UV).rgb;\n                NORMAL_MAP_DEPTH = depth;";
    // Ours: skin lets some light through, so its shade begins softly and red, and it shines a little at the edges. Hair shines in bands across
    // the strands, which run along V, broken by their own color. With the light of the original both looked like painted clay.
    private const string FleshLight = """
                float before = smoothstep(-0.3, 0.3, dot(LIGHT, VIEW)), wrap = 0.12 * before;
                float angle = (dot(NORMAL, LIGHT) + wrap) / (1.0 + wrap);
                // A lamp from behind has no shadow: it only reaches the edge.
                angle *= mix(1.0 - smoothstep(0.2, 0.55, dot(NORMAL, VIEW)), 1.0, before);
                vec3 through = mix(vec3(1.0, 0.74, 0.64), vec3(1.0), smoothstep(0.0, 0.4, angle));
                DIFFUSE_LIGHT += 1.35 * pow(max(angle, 0.0), 1.6) * through * ATTENUATION * LIGHT_COLOR / PI;
                vec3 middle = normalize(LIGHT + VIEW);
                float edge = 0.03 + 0.5 * pow(1.0 - max(dot(VIEW, middle), 0.0), 5.0);
                float glint = 4.0 * pow(max(dot(NORMAL, middle), 0.0), 18.0) + 5.0 * pow(max(dot(NORMAL, middle), 0.0), 70.0);
                SPECULAR_LIGHT += edge * glint * before * max(angle, 0.0) * ATTENUATION * LIGHT_COLOR / PI;
        """;
    // The paler skin must not turn the dark hairs of the brows blue.
    private const string Brows = "\n                ALBEDO = mix(color.rgb * vec3(0.95, 0.72, 0.58), ALBEDO, smoothstep(0.02, 0.1, color.r - color.b));";
    private const string Strand = "strand = normalize(BINORMAL);\n                float hair = UV.x * 300.0;\n                float own = mix(fract(sin(floor(hair) * 12.9898) * 43758.5453), fract(sin(floor(hair + 1.0) * 12.9898) * 43758.5453), smoothstep(0.0, 1.0, fract(hair)));\n                lock = mix(own * own * 2.6, 0.85, smoothstep(0.4, 1.6, fwidth(hair)));";
    private const string HairLight = """
                float angle = max(dot(NORMAL, LIGHT), 0.0);
                float before = smoothstep(-0.3, 0.3, dot(LIGHT, VIEW));
                DIFFUSE_LIGHT += mix(0.35, 1.3, before) * pow(angle, 1.6) * ATTENUATION * LIGHT_COLOR / PI;
                float along = dot(strand, normalize(LIGHT + VIEW));
                float across = sqrt(max(1.0 - along * along, 0.0));
                float band = 0.045 * pow(across, 220.0) + 0.005 * pow(across, 20.0);
                SPECULAR_LIGHT += band * lock * mix(0.12, 1.0, before) * vec3(1.0, 0.66, 0.46) * smoothstep(-0.1, 0.5, dot(NORMAL, LIGHT)) * ATTENUATION * LIGHT_COLOR;
        """;
    private const string LeatherLight = """
                float angle = max(dot(NORMAL, LIGHT), 0.0);
                DIFFUSE_LIGHT += 1.5 * pow(angle, 2.2) * ATTENUATION * LIGHT_COLOR / PI;
                float edge = 2.0 / pow(rough, 4.0) - 2.0;
                float glint = pow(max(dot(NORMAL, normalize(LIGHT + VIEW)), 0.0), edge) * (edge + 2.0) / 8.0;
                SPECULAR_LIGHT += shine * glint * angle * ATTENUATION * LIGHT_COLOR / PI;
        """;
    private static readonly Shader Made = Own(Relief), Smooth = Own("");
    private static readonly Shader Flesh = Own(Relief + Brows, FleshLight), Cap = Own(Strand, HairLight);
    private static readonly Shader Cut = Own(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"""
        {Strand}
                ALPHA = color.a;
                ALPHA_SCISSOR_THRESHOLD = {OwnModel.HairCut};
                ALPHA_ANTIALIASING_EDGE = 0.6;
                ALPHA_TEXTURE_COORDINATE = UV * vec2(textureSize(image, 0));
        """), HairLight, ", alpha_to_coverage");

    private static Shader Own(string more, string light = LeatherLight, string mode = "") => new()
    {
        Code = $$"""
            shader_type spatial;
            render_mode cull_disabled{{mode}};
            uniform sampler2D image : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
            uniform sampler2D relief : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
            uniform float depth;
            uniform vec3 base = vec3(1.0);
            uniform float tint;
            uniform float rough = 1.0;
            uniform float shine;
            varying vec3 strand;
            varying float lock;
            void fragment() {
                vec4 color = texture(image, UV);
                ALBEDO = base * color.rgb * mix(vec3(1.0), COLOR.rgb, tint);
                {{more}}
            }
            void light() {
                {{light}}
            }
            """
    };

    /// <summary>For the game: skin and hair as in the films, the rest with the engine's own light.</summary>
    internal static void Dress(MeshInstance3D part)
    {
        for (int i = 0; i < part.Mesh.GetSurfaceCount(); i++)
        {
            if (part.Mesh.SurfaceGetMaterial(i) is not StandardMaterial3D material) continue;
            if (material.ResourceName == ClothName) material.AlbedoColor = new Color(1.4f, 1.35f, 1.3f);
            if (material.ResourceName != SkinName && part.Name != OwnModel.Hair) continue;
            ShaderMaterial lit = Lit(material, 0);
            if (material.ResourceName == SkinName) lit.SetShaderParameter("base", lit.GetShaderParameter("base").AsVector3() * RoomShare);
            part.SetSurfaceOverrideMaterial(i, lit);
        }
    }

    /// <summary>The material as the films show it.</summary>
    internal static ShaderMaterial Lit(StandardMaterial3D material, float shine)
    {
        bool hasRelief = material.NormalEnabled && material.NormalTexture != null;
        Shader shader = material.ResourceName switch { SkinName => Flesh, "Pelo casquete" => Cap, _ => hasRelief ? Made : Smooth };
        if (material.Transparency != BaseMaterial3D.TransparencyEnum.Disabled) shader = Cut;
        var lit = new ShaderMaterial { Shader = shader };
        if (material.AlbedoTexture is { } image) lit.SetShaderParameter("image", image);
        if (hasRelief)
        {
            lit.SetShaderParameter("relief", material.NormalTexture!);
            lit.SetShaderParameter("depth", material.NormalScale);
        }
        // The skin of the video is paler than ours looks in the same light (measured on the cheek at 71 s). The eyes stand out from it (by eye).
        Color color = material.AlbedoColor.SrgbToLinear() * material.ResourceName switch
        {
            SkinName => new Color(1.62f, 1.72f, 1.85f),
            "Skin hands" => new Color(1.4f, 1.4f, 1.4f),
            "Eyes" => new Color(1.9f, 1.9f, 1.9f),
            // The embroidery and the brass, lost in the shade of the coat.
            ClothName => new Color(3.2f, 3.1f, 3),
            // His shirt: as grey as in the video.
            "Camisa" => new Color(2.6f, 2.6f, 2.6f),
            _ => Colors.White
        };
        lit.SetShaderParameter("base", new Vector3(color.R, color.G, color.B));
        lit.SetShaderParameter("tint", material.VertexColorUseAsAlbedo ? 1 : 0);
        lit.SetShaderParameter("rough", material.Roughness);
        // Dull things do not shine at all, nor does the head: the thin strands turned into white lines, and the eyes have their glint painted.
        lit.SetShaderParameter("shine", shine * (1 - Mathf.SmoothStep(0.5f, 0.75f, material.Roughness)));
        return lit;
    }
}
