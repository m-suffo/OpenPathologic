using Godot;
using static OpenPathologic.Godot.FilmStage;

namespace OpenPathologic.Godot;

// The sets of the introduction: the rooms and the corner of the town as the game has them, with what the video places elsewhere.
internal sealed partial class IntroScene
{
    // What the cameras see around Eva's house. The ground never shows.
    private static readonly string[] TownMeshes =
    [
        "kotedg_eva.mesh", "cot_Eva@door1.mesh", "fence_grille_22.mesh", "fence_grille_21.mesh", "fence_grille_25.mesh", "fence_grille_29.mesh",
        "fence_grille_28.mesh", "tree3_60.mesh", "tree3_31.mesh", "tree3_59.mesh", "tree3_30.mesh", "tree3_29.mesh", "lc_house3_03.mesh",
        "lc_house_2_02.mesh", "lc_house3_03.mesh", "lc_house7_04.mesh", "tree3_60.mesh"
    ];

    // The surface of her house with the curtains.
    private const int HerCurtains = 6;

    // How much of the height of the collars stays, matched by eye.
    private const float CollarKept = 0.2f;

    private FilmFigure _bachelor = null!, _speaker = null!, _second = null!;
    private MeshInstance3D _armchair = null!, _table = null!, _chair = null!, _papers = null!, _fence = null!, _house = null!, _tree = null!;

    private Node3D Town()
    {
        var town = new Node3D();
        foreach (ArrayMesh mesh in LoadMeshes(_directory, TownMeshes)) town.AddChild(new MeshInstance3D { Mesh = mesh });
        foreach (Mesh mesh in town.GetChildren().OfType<MeshInstance3D>().Select(each => each.Mesh))
            for (int i = 0; i < mesh.GetSurfaceCount(); i++)
                // Bars and leaves end softly in the video.
                if (mesh.SurfaceGetMaterial(i) is StandardMaterial3D { Transparency: not BaseMaterial3D.TransparencyEnum.Disabled } material)
                    material.Transparency = BaseMaterial3D.TransparencyEnum.AlphaDepthPrePass;
        // Her windows give back the sky in the video. In the model a curtain fills them.
        Mesh hers = town.GetChild<MeshInstance3D>(0).Mesh;
        hers.SurfaceSetMaterial(HerCurtains, new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, AlbedoColor = new Color(0.4f, 0.27f, 0.26f) });
        _fence = town.GetChild<MeshInstance3D>(2);
        // A copy of the long house by the river, where the video has it behind his face, and a tree over its roof.
        _house = town.GetChild<MeshInstance3D>(14);
        Put(_house, new(-125.62f, 16.25f, -23.29f), 124.4f);
        _tree = town.GetChild<MeshInstance3D>(16);
        Put(_tree, new(-122.6f, 20.6f, -38), 0);
        Plaster((ArrayMesh)_house.Mesh);
        _bachelor = new FilmFigure(_directory, "NPC_Bakalavr", "NPC_Danko.xml") { Hair = Fringe };
        _bachelor.LowerCollar(0.5f);
        // Ours: the left tip of his cape stood off the shoulder, and the house showed under it.
        var tip = new Vector3(-0.131f, 1.4f, -0.055f);
        _bachelor.Reshape(point => point.Y > 1.39f && point.Z < -0.035f
            ? point + Vector3.Down * 0.024f * (1 - Mathf.SmoothStep(0, 0.07f, point.DistanceTo(tip))) : point);
        town.AddChild(_bachelor.Root);
        PoseBachelor();
        Sharpen(town);
        _bachelor.Light();
        return town;
    }

    // Puts the middle of a mesh of the town somewhere else.
    private static void Put(MeshInstance3D piece, Vector3 at, float turn) =>
        piece.Transform = new Transform3D(new Basis(Vector3.Up, Mathf.DegToRad(turn)), at) * new Transform3D(Basis.Identity, -piece.GetAabb().GetCenter());

    // Ours: the video shows this house with plain walls, not with the bricks the game gives it, and with darker corners.
    private static void Plaster(ArrayMesh house)
    {
        const int size = 256, roof = 0, corners = 1, walls = 3;
        using var noise = new FastNoiseLite { Seed = 3, Frequency = 0.35f, FractalOctaves = 3 };
        using var stains = new FastNoiseLite { Seed = 8, Frequency = 0.02f };
        using Image image = Image.CreateEmpty(size, size, false, Image.Format.Rgb8);
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float light = 0.8f + 0.5f * noise.GetNoise2D(x, y) + 0.15f * stains.GetNoise2D(x, y);
                image.SetPixel(x, y, new Color(0.74f * light, 0.58f * light, 0.51f * light));
            }
        image.GenerateMipmaps();
        if (house.SurfaceGetMaterial(walls) is StandardMaterial3D plain) plain.AlbedoTexture = ImageTexture.CreateFromImage(image);
        if (house.SurfaceGetMaterial(corners) is StandardMaterial3D stone) stone.AlbedoColor = new Color(0.8f, 0.68f, 0.65f);
        if (house.SurfaceGetMaterial(roof) is StandardMaterial3D tin) tin.AlbedoColor = new Color(0.72f, 0.62f, 0.58f);
    }

    private Node3D Room(Place place)
    {
        var room = new Node3D();
        switch (place)
        {
            case Place.Viktor:
                Build("cot_viktor_base.isc");
                Move(new(-3.27f, 1.32f, -3.06f), new(1.02f, 0, -0.14f));
                foreach (Vector3 each in new Vector3[] { new(-3.22f, 0.73f, -1.63f), new(-3.43f, 1.24f, -2.17f), new(-3.02f, 1.19f, -0.86f), new(-2.9f, 1.34f, -0.93f),
                    new(-3.14f, 1.27f, -0.92f), new(-3.04f, 1.27f, -0.78f) })
                    Move(each, new(0.42f, -0.14f, -0.15f));
                _table = Piece(new(-2.75f, 0.72f, -3.14f));
                _chair = Piece(new(-2.97f, 0.9f, -4.21f));
                _papers = Piece(new(-2.4f, 1.17f, -3.3f));
                _speaker = Add("NPC_Viktor");
                PoseViktor();
                break;
            case Place.Alexandr:
                Build("cot_alexandr_base.isc");
                _armchair = Piece(new(1.4f, -5.3f, 3.76f));
                _speaker = Add("NPC_Alexandr");
                _speaker.Refine(new FilmHand.Side(22, 23, 24, 25, IsLeft: false));
                _speaker.Refine(new FilmHand.Side(13, 15, 16, 17, IsLeft: true));
                PoseAlexandr();
                break;
            case Place.Georg:
                Build("cot_georg_base.isc");
                Move(new(-0.07f, 1.26f, 2.47f), new(-0.04f, 0, 0.03f), -26);
                Move(new(-0.95f, 1.3f, 2.29f), new(0.03f, 0, -0.13f), 10);
                Move(new(-0.578f, 1.29f, 2.615f), default, 140);
                // The end of one of his curtains goes to the next one, over the bricks between them.
                MeshInstance3D curtains = Piece(new(0.03f, 2.18f, 3.85f));
                curtains.Mesh = FilmFigure.Reshaped((ArrayMesh)curtains.Mesh, point =>
                    point.DistanceTo(new(3.594f, 2.111f, 4.904f)) < 0.01f ? new(3.752f, 2.121f, 4.785f) : point.DistanceTo(new(3.608f, 0.298f, 4.897f)) < 0.01f ? new(3.728f, 0.308f, 4.811f) : point);
                _speaker = Add("NPC_Maria");
                _second = Add("NPC_Georg");
                PoseMariaAndGeorg();
                break;
            case Place.Eva:
                Build("cot_eva_base.isc");
                _speaker = Add("NPC_Eva");
                _speaker.Hair = Strands;
                PoseEva();
                break;
            default:
                _speaker = Add("NPC_BigVlad");
                PoseBigVlad();
                break;
        }
        Sharpen(room);
        _speaker.Light();
        if (place == Place.Eva) _speaker.SlimNeck(0.16f);
        if (place == Place.Georg) _second.Light();
        return room;

        // The room without its own lights, glow and walls to bump into.
        void Build(string scene)
        {
            RoomBuilder.Build(room, _directory, scene);
            foreach (Node each in room.GetChildren())
                if (each is OmniLight3D or WorldEnvironment or StaticBody3D) each.Free();
            foreach (MeshInstance3D each in room.GetChildren().OfType<MeshInstance3D>())
                for (int i = 0; i < each.Mesh.GetSurfaceCount(); i++)
                    if (each.Mesh.SurfaceGetMaterial(i) is StandardMaterial3D material) material.EmissionEnabled = false;
        }

        // Takes the piece whose box stands closest to a place somewhere else, turned about itself.
        void Move(Vector3 at, Vector3 by, float turn = 0)
        {
            MeshInstance3D piece = Piece(at);
            Vector3 center = piece.GetAabb().GetCenter();
            piece.Transform = new Transform3D(new Basis(Vector3.Up, Mathf.DegToRad(turn)), center + by) * new Transform3D(Basis.Identity, -center);
        }

        MeshInstance3D Piece(Vector3 at) => room.GetChildren().OfType<MeshInstance3D>().MinBy(each => each.GetAabb().GetCenter().DistanceTo(at))!;

        FilmFigure Add(string name)
        {
            var figure = new FilmFigure(_directory, name);
            // Only his shirt: the fur comes up to his jaw in the video. Her neck is bare.
            if (name == "NPC_Maria") figure.SinkLid();
            else if (name == "NPC_BigVlad") figure.LowerCollar(CollarKept, sides: 0);
            else if (name != "NPC_Eva") figure.LowerCollar(CollarKept);
            room.AddChild(figure.Root);
            return figure;
        }
    }

    // The clouds of a rainy day in the reds of the video, whose own sky is not among the textures of the game.
    private static ShaderMaterial SkyMaterial(string directory)
    {
        var material = new ShaderMaterial { Shader = new Shader { Code = SkyShader } };
        using var textures = Formats.Vfs.VfsArchive.Open(Path.Combine(directory, "Textures.vfs"), useCp1251: true);
        int remaining = RoomBuilder.MaxRoomSize;
        foreach (string face in new[] { "ft", "rt", "bk", "lt", "up" })
            material.SetShaderParameter(face, RoomTexture.Load(
                RoomBuilder.Read(textures, textures.GetEntry($"day_rain_{face}.tex"), RoomBuilder.MaxTextureSize, ref remaining)).Texture);
        return material;
    }

    private const string SkyShader = """
        shader_type sky;
        uniform bool has_smoke;
        uniform sampler2D ft : repeat_disable, filter_linear;
        uniform sampler2D rt : repeat_disable, filter_linear;
        uniform sampler2D bk : repeat_disable, filter_linear;
        uniform sampler2D lt : repeat_disable, filter_linear;
        uniform sampler2D up : repeat_disable, filter_linear;
        vec3 clouds(vec3 to) {
            vec3 d = to / max(max(abs(to.x), abs(to.z)), abs(to.y));
            if (to.y >= max(abs(to.x), abs(to.z))) return texture(up, 0.5 - vec2(-d.x, d.z) * 0.5).rgb;
            if (abs(d.x) > abs(d.z)) return d.x > 0.0 ? texture(rt, vec2(0.5 + d.z * 0.5, 1.0 - d.y)).rgb : texture(lt, vec2(0.5 - d.z * 0.5, 1.0 - d.y)).rgb;
            return d.z < 0.0 ? texture(ft, vec2(0.5 + d.x * 0.5, 1.0 - d.y)).rgb : texture(bk, vec2(0.5 - d.x * 0.5, 1.0 - d.y)).rgb;
        }
        float grain(vec2 at) {
            uvec2 cell = uvec2(ivec2(at) + 4096);
            uint mixed = (cell.x * 1597334673u) ^ (cell.y * 3812015801u);
            mixed = (mixed ^ (mixed >> 15u)) * 2246822519u;
            return float((mixed ^ (mixed >> 13u)) & 65535u) / 65535.0;
        }
        // Noise of six sizes, from 0 to 1.
        float puffs(vec2 at) {
            float sum = 0.0, part = 0.5;
            for (int i = 0; i < 6; i++) {
                vec2 cell = floor(at), in_cell = fract(at);
                in_cell *= in_cell * (3.0 - 2.0 * in_cell);
                sum += part * mix(mix(grain(cell), grain(cell + vec2(1.0, 0.0)), in_cell.x), mix(grain(cell + vec2(0.0, 1.0)), grain(cell + 1.0), in_cell.x), in_cell.y);
                at = mat2(vec2(1.6, 1.2), vec2(-1.2, 1.6)) * at + 3.7;
                part *= 0.5;
            }
            return sum;
        }
        // Ours: the sky behind the bachelor, which the game does not have. Placed by eye, in degrees to the left and up: bright clouds
        // on the right, red smoke over the long house and in a column behind his head, and a red haze low on the left.
        vec3 smoke(vec2 at) {
            vec2 bend = vec2(puffs(at * 0.1), puffs(at * 0.1 + 9.0)) - 0.5;
            float puff = puffs(at * 0.16 + bend * 1.5), wisp = puffs(vec2(at.x + at.y, at.y - 0.6 * at.x) * vec2(0.22, 0.5) + bend * 2.0 + 20.0);
            float house = 23.0 - 0.06 * (at.x + 46.0) * (at.x + 46.0), haze = 12.0 * smoothstep(-34.0, -24.0, at.x);
            float red = smoothstep(-3.0, 3.0, max(house, haze) + (puff - 0.5) * 16.0 - at.y);
            red = max(red, 0.9 * smoothstep(6.0, 1.0, abs(at.x + 26.0 + 0.4 * (at.y - 24.0) + (puff - 0.5) * 12.0)) * smoothstep(15.0, 21.0, at.y));
            float right = smoothstep(-27.0, -36.0, at.x);
            vec3 cloud = mix(mix(vec3(0.52, 0.34, 0.33), vec3(0.7, 0.53, 0.54), smoothstep(0.2, 0.75, wisp)),
                mix(vec3(0.62, 0.51, 0.47), vec3(0.92, 0.87, 0.77), smoothstep(0.2, 0.7, wisp)), right);
            return mix(cloud, mix(vec3(0.25, 0.115, 0.1), vec3(0.47, 0.27, 0.245), smoothstep(0.2, 0.8, puffs(at * 0.25 + bend))), red);
        }
        void sky() {
            if (has_smoke) {
                COLOR = pow(smoke(degrees(vec2(atan(-EYEDIR.x, -EYEDIR.z), asin(EYEDIR.y)))), vec3(2.2));
            } else {
                // Soft clouds: twenty points of a spiral around the one asked for.
                vec3 sum = clouds(EYEDIR);
                for (int i = 1; i < 21; i++) {
                    float turn = float(i) * 2.4, away = 0.012 * sqrt(float(i));
                    sum += clouds(EYEDIR + vec3(cos(turn), sin(turn) * 0.7, sin(turn * 1.7)) * away);
                }
                float light = clamp((dot(sum / 21.0, vec3(0.333)) - 0.18) / 0.62, 0.0, 1.0);
                vec3 tint = mix(vec3(0.53, 0.34, 0.31), vec3(0.69, 0.5, 0.5), smoothstep(0.0, 0.55, light));
                COLOR = pow(mix(tint, vec3(0.93, 0.88, 0.8), smoothstep(0.42, 0.85, light)), vec3(2.2));
            }
        }
        """;
}
