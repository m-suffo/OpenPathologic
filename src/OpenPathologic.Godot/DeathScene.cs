using Godot;
using static OpenPathologic.Godot.FilmStage;

namespace OpenPathologic.Godot;

/// <summary>What the original shows as <c>death.wmv</c> after the player's fall, played live on the stage of the theatre
/// (<c>theater_base.isc</c>): the executor leans over the mime who lies on a table, between the two painted women. Cameras, lights and
/// times are measured on the video; the poses are ours. Owns its own world. Not thread-safe.</summary>
internal sealed partial class DeathScene : Control
{
    private const float FloorY = -6.12f, TableTop = 0.872f, WallZ = -4.83f;
    // Render layers: the stage, the executor, the table, the painted walls and the mime.
    private const uint StageLayer = 1, ExecutorLayer = 2, TableLayer = 4, PaintedLayer = 8, MimeLayer = 16;

    private static readonly Vector3 TableCentre = new(-0.02f, FloorY + TableTop, 0);

    /// <summary>One stretch of a film: a shot from a time of its own, at a pace (negative runs it backwards). It dissolves from the
    /// stretch before, or comes out of the dark, and may go back to it.</summary>
    internal sealed record Cut(double Start, int Shot, double From, double Pace, double EnterSeconds, bool IsFromDark = false,
        double VanishAt = double.MaxValue, double VanishSeconds = 1);

    /// <summary>A video of the original as cuts of the same four shots, with the file that keeps its sound.</summary>
    internal sealed record Film(string Sound, double Seconds, Cut[] Cuts);

    /// <summary>The player's death.</summary>
    internal static readonly Film Death = new("death.wmv", 16,
    [
        new(1, 0, 1, 1, 0.55, IsFromDark: true),
        new(4.25, 1, 4.25, 1, 0.65),
        new(7.27, 2, 7.27, 1, 0.75),
        new(10.45, 3, 10.45, 1, 0.85, VanishAt: 13.5, VanishSeconds: 0.9)
    ]);

    /// <summary>A day whose main quest was not done: the same shots at half the pace, the table once backwards.</summary>
    internal static readonly Film Failure = new("death_fail.wmv", 36,
    [
        new(0.4, 1, 4.2, 0.5, 1.15, IsFromDark: true),
        new(7.8, 3, 10.46, 0.5, 0.8),
        new(13.9, 0, 1.99, 0.5, 1, VanishAt: 18.65, VanishSeconds: 1.35),
        new(20.6, 3, 14.38, -0.5, 0.7, IsFromDark: true),
        new(28, 2, 8.52, 0.5, 0.65, VanishAt: 30.95, VanishSeconds: 1.35)
    ]);

    private static readonly Eye[][] Shots =
    [
        [
            new(1, new(2.27f, -5.51f, 3.47f), new(14.0f, 42.4f, 0.4f)),
            new(1.6, new(2.16f, -5.50f, 3.77f), new(12.6f, 37.4f, 0.2f)),
            new(2.4, new(2.15f, -5.48f, 4.36f), new(11.0f, 32.2f, 0.1f)),
            new(3.2, new(2.20f, -5.49f, 5.10f), new(9.6f, 28.3f, 0.2f)),
            new(4, new(2.27f, -5.52f, 5.89f), new(8.7f, 25.1f, 0.2f)),
            new(5, new(2.23f, -5.63f, 6.85f), new(8.2f, 21.4f, 0.1f))
        ],
        [new(4.4, new(-6.6f, -2.12f, 10.76f), new(-0.4f, 0, 0)), new(8, new(-6.92f, -2.09f, 10.76f), new(-0.4f, 0, 0))],
        [new(7.7, new(6.5f, -1.83f, 10.44f), new(-1.5f, 0, 0)), new(10.7, new(6.24f, -1.82f, 10.44f), new(-1.5f, 0, 0))],
        [
            new(10.4, new(1.20f, -3.62f, 2.69f), new(-37.0f, 22.0f, -2.1f)),
            new(11.2, new(2.26f, -1.61f, 4.46f), new(-40.6f, 25.5f, -1.3f)),
            new(12, new(3.41f, 1.15f, 6.07f), new(-45.0f, 28.2f, -1.8f)),
            new(12.8, new(4.55f, 4.57f, 7.54f), new(-49.6f, 29.9f, -2.5f)),
            new(13.6, new(5.56f, 8.58f, 8.90f), new(-53.7f, 30.6f, -2.4f)),
            new(14.4, new(6.32f, 13.12f, 10.16f), new(-56.4f, 30.2f, -0.4f))
        ]
    ];

    // Where the white spots fall on the wall. They leave the women's faces towards the middle of the stage, slower and slower, and
    // still move when the shot ends.
    private static readonly Eye[] BlondeSpot =
    [
        Spot(4.4, -7.47f, -1.12f), Spot(4.8, -7.39f, -1.11f), Spot(5.2, -7.27f, -1.17f), Spot(5.6, -7.07f, -1.25f), Spot(6, -6.83f, -1.37f),
        Spot(6.4, -6.54f, -1.51f), Spot(6.8, -6.28f, -1.68f), Spot(7.2, -6.03f, -1.8f), Spot(7.6, -5.83f, -1.92f), Spot(8, -5.68f, -2.01f)
    ];
    private static readonly Eye[] BrunetteSpot =
    [
        Spot(7.8, 7.15f, -0.45f), Spot(8.2, 6.88f, -0.7f), Spot(8.8, 6.56f, -1.04f), Spot(9.1, 6.37f, -1.23f), Spot(9.4, 6.19f, -1.41f),
        Spot(9.7, 6.02f, -1.6f), Spot(10, 5.87f, -1.75f), Spot(10.3, 5.76f, -1.92f)
    ];

    private static Eye Spot(double time, float x, float y) => new(time, new Vector3(x, y, WallZ), default);

    // A white spot and its strength at the start and the end of its way.
    private sealed record WhiteSpot(SpotLight3D Light, float First, float Last, Eye[] Path);

    private readonly Film _film;
    // Two takes of the same stage: while a shot dissolves into the next, both go on.
    private readonly Take[] _takes;
    private readonly ColorRect _dark = new() { Color = Colors.Black, MouseFilter = MouseFilterEnum.Ignore };
    // The darkest parts of the video never reach black.
    private readonly ColorRect _lift = new()
    {
        Color = Color.Color8(2, 2, 2),
        Material = new CanvasItemMaterial { BlendMode = CanvasItemMaterial.BlendModeEnum.Add },
        MouseFilter = MouseFilterEnum.Ignore
    };
    private int _cut = -1;

    internal DeathScene(string directory, Film film)
    {
        _film = film;
        MouseFilter = MouseFilterEnum.Ignore;
        Node3D stage = Stage(directory), copy = (Node3D)stage.Duplicate();
        _takes = [new Take(stage), new Take(copy)];
        foreach (Control each in new Control[] { this, _takes[0], _takes[1], _lift, _dark }) each.SetAnchorsPreset(LayoutPreset.FullRect);
        foreach (Take take in _takes) AddChild(take);
        AddChild(_lift);
        AddChild(_dark);
    }

    // The stage with its table and figures, without lights.
    private static Node3D Stage(string directory)
    {
        var stage = new Node3D();
        RoomBuilder.Build(stage, directory, "theater_base.isc");
        foreach (Node each in stage.GetChildren())
            if (each is OmniLight3D or WorldEnvironment) each.Free();
        foreach (MeshInstance3D each in stage.GetChildren().OfType<MeshInstance3D>()) SplitPaintedWalls(each);
        stage.AddChild(new WorldEnvironment
        {
            Environment = new global::Godot.Environment
            {
                BackgroundMode = global::Godot.Environment.BGMode.Color,
                BackgroundColor = Colors.Black,
                AmbientLightSource = global::Godot.Environment.AmbientSource.Color,
                AmbientLightColor = new Color(0.15f, 0.155f, 0.16f)
            }
        });
        stage.AddChild(Table(directory));
        stage.AddChild(Executor(directory));
        stage.AddChild(Mime(directory));
        Sharpen(stage);
        return stage;
    }

    // The painted walls are the flat ones at the back. The white spots light them and leave the columns before them dark.
    private static void SplitPaintedWalls(MeshInstance3D stage)
    {
        if (stage.Mesh is not ArrayMesh mesh) return;
        var walls = new ArrayMesh();
        for (int i = mesh.GetSurfaceCount() - 1; i >= 0; i--)
        {
            global::Godot.Collections.Array surface = mesh.SurfaceGetArrays(i);
            Vector3[] corners = surface[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            if (corners.Any(each => Math.Abs(each.Z - WallZ) > 0.01f)) continue;
            RoomGeometry.AddTriangles(walls, surface);
            walls.SurfaceSetMaterial(walls.GetSurfaceCount() - 1, mesh.SurfaceGetMaterial(i));
            mesh.SurfaceRemove(i);
        }
        if (walls.GetSurfaceCount() > 0) stage.AddChild(new MeshInstance3D { Mesh = walls, Layers = PaintedLayer });
    }

    /// <summary>How long the whole film lasts.</summary>
    internal double Seconds => _film.Seconds;

    /// <summary>The index of the cut on screen, -1 in the dark before the first.</summary>
    internal int CurrentCut => _cut;

    /// <summary>Shows the scene as it stands at a time from its start.</summary>
    internal void ShowAt(double seconds)
    {
        int cut = Array.FindLastIndex(_film.Cuts, each => seconds >= each.Start);
        if (cut < 0) return;
        Cut now = _film.Cuts[cut];
        Take take = _takes[cut % 2], other = _takes[1 - cut % 2];
        if (cut != _cut)
        {
            _cut = cut;
            // The new shot comes over the one before.
            MoveChild(take, 1);
        }
        double entered = Part(seconds, now.Start, now.EnterSeconds);
        _dark.Color = Colors.Black with { A = (float)Math.Max(now.IsFromDark ? 1 - entered : 0, Part(seconds, now.VanishAt, now.VanishSeconds)) };
        take.Modulate = Colors.White with { A = now.IsFromDark ? 1 : (float)entered };
        Run(take, now, _dark.Color.A < 1);
        Run(other, cut > 0 ? _film.Cuts[cut - 1] : now, cut > 0 && !now.IsFromDark && entered < 1);

        void Run(Take shown, Cut shot, bool isShown)
        {
            shown.Visible = isShown;
            if (isShown) shown.ShowAt(shot.Shot, shot.From + (seconds - shot.Start) * shot.Pace);
            else shown.Rest();
        }
    }

    // The table of the introduction, whose mesh stands turned in its own scene.
    private static MeshInstance3D Table(string directory)
    {
        ArrayMesh mesh = LoadMeshes(directory, ["intro_theater_stol.mesh"])[0];
        Aabb box = mesh.GetAabb();
        var turn = new Basis(Vector3.Up, Mathf.DegToRad(-16.8f));
        return new MeshInstance3D
        {
            Mesh = mesh,
            Layers = TableLayer,
            Transform = new Transform3D(turn, new Vector3(TableCentre.X, FloorY + box.Size.Y / 2, TableCentre.Z) - turn * box.GetCenter())
        };
    }

    private static Node3D Executor(string directory)
    {
        (Node3D figure, Skeleton3D rig) = Figure(directory, "pers_birdmask", ExecutorLayer);
        figure.Position = new Vector3(0.33f, FloorY, -1.23f);
        figure.RotationDegrees = new Vector3(0, 175, 0);
        figure.Scale = Vector3.One * 1.12f;
        Turn(rig, 0, Vector3.Right, -17);
        Turn(rig, 7, Vector3.Right, 2);
        return figure;
    }

    // On the back, the head hanging over the near edge, an arm down and a knee up.
    private static Node3D Mime(string directory)
    {
        (Node3D figure, Skeleton3D rig) = Figure(directory, "pers_whitemask", MimeLayer);
        figure.Position = new Vector3(-0.48f, FloorY + TableTop + 0.06f, -0.71f);
        figure.Scale = Vector3.One * 0.9f;
        figure.RotationDegrees = new Vector3(87, 28, 0);
        Turn(rig, 11, Vector3.Right, 12);
        Turn(rig, 32, Vector3.Right, 68);
        Turn(rig, 32, Vector3.Back, -10);
        Aim(rig, 13, 14, new(-0.64f, 0.56f, 0.35f));
        Aim(rig, 14, 15, new(-0.3f, 0.15f, 0.9f));
        Aim(rig, 22, 23, new(0.9f, 0.4f, 0.24f));
        Aim(rig, 23, 24, new(0.8f, 0.6f, 0.2f));
        Aim(rig, 1, 5, new(-0.78f, -0.4f, -0.36f));
        Aim(rig, 5, 9, new(-0.95f, -0.1f, 0.45f));
        Aim(rig, 9, 10, new(-0.9f, 0, -0.1f));
        Aim(rig, 2, 3, new(-0.1f, -1, -0.12f));
        Aim(rig, 3, 6, new(-0.1f, -0.9f, 0.5f));
        return figure;
    }

    // A stage with its own world, lights and camera, which shows one shot.
    private sealed partial class Take : SubViewportContainer
    {
        private readonly SubViewport _view = new() { OwnWorld3D = true, Msaa3D = Viewport.Msaa.Msaa4X, RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled };
        private readonly Camera3D _camera = new() { Fov = 17.5f, Far = 60 };
        private readonly List<(Light3D Light, int[] Shots)> _lights = [];
        private readonly WhiteSpot[] _spots;

        internal Take(Node3D stage)
        {
            Stretch = true;
            MouseFilter = MouseFilterEnum.Ignore;
            AddChild(_view);
            // The lamp stands far from the wall: at the default size the executor's shadow has steps.
            _view.PositionalShadowAtlasSize = 4096;
            for (int i = 0; i < 4; i++) _view.SetPositionalShadowAtlasQuadrantSubdiv(i, Viewport.PositionalShadowAtlasQuadrantSubdiv.Subdiv4);
            _view.AddChild(stage);
            stage.AddChild(_camera);

            // A pink lamp low before the table throws the executor's shadow on the wall. The figures have lamps of their own, without
            // shadows, which would draw the edge of the table on the executor. Two narrow ones light the mime's face, white from
            // above and pink from below, and a white spot each painted woman.
            Color pink = new(1, 0.565f, 0.67f), warm = new(1, 0.93f, 0.78f), pale = new(1, 0.97f, 0.92f);
            Vector3 above = new(0.4f, -2, 6), chest = new(0.2f, -5, 0.4f), face = new(0.24f, -5.21f, 0.6f);
            Lamp(new(1.93f, -5.27f, 1.96f), pink, 0.82f, [0, 1], StageLayer | PaintedLayer | TableLayer);
            Lamp(new(2.67f, -5.22f, 1.77f), pale, 0.83f, [0], ExecutorLayer).ShadowEnabled = false;
            Lamp(new(3.6f, -5.4f, 2.4f), pink, 0.77f, [2]);
            Lamp(new(2.28f, -5.5f, 2.5f), pink, 0.59f, [3], StageLayer | PaintedLayer | TableLayer);
            Lamp(new(1.6f, -5.6f, 2.5f), pale, 0.7f, [3], ExecutorLayer).ShadowEnabled = false;
            Spot(above, chest, warm, 0.27f, 24, ExecutorLayer | MimeLayer | TableLayer, [0]).ShadowEnabled = false;
            Spot(above, chest, pale, 1, 24, ExecutorLayer, [3]).ShadowEnabled = false;
            Spot(above, chest, warm, 0.3f, 24, MimeLayer | TableLayer, [3]);
            Spot(new(-0.5f, -3.9f, 3.8f), face, pale, 0.75f, 5, MimeLayer, [0, 3]);
            Spot(new(2.6f, -6.4f, 1.5f), face, new Color(1, 0.45f, 0.5f), 0.8f, 7, MimeLayer, [0, 3]).ShadowEnabled = false;
            Spot(new(0.77f, 2.4f, 2.55f), new(0.77f, FloorY, 2.25f), new Color(1, 0.96f, 0.91f), 0.68f, 23, StageLayer, [3]).ShadowEnabled = false;
            _spots = [White(new(-4.4f, 1, 7), 1, 0.46f, BlondeSpot, [0, 1]), White(new(4.2f, 1, 7), 1.35f, 0.66f, BrunetteSpot, [2])];

            OmniLight3D Lamp(Vector3 at, Color color, float energy, int[] shots, uint lit = StageLayer | PaintedLayer | ExecutorLayer | MimeLayer | TableLayer)
            {
                var light = new OmniLight3D { Position = at, OmniRange = 24, OmniAttenuation = 0.4f };
                Add(light, color, energy, lit, shots);
                return light;
            }

            WhiteSpot White(Vector3 at, float first, float last, Eye[] path, int[] shots)
            {
                const float radius = 1.17f, cone = 1.5f;
                float angle = Mathf.RadToDeg(Mathf.Atan(cone / at.DistanceTo(path[0].At)));
                SpotLight3D light = Spot(at, path[0].At, new Color(1, 0.94f, 0.9f), first, angle, PaintedLayer, shots);
                light.SpotAngleAttenuation = 0.02f;
                light.LightProjector = Disc(radius / cone, path[^1].At.X > path[0].At.X);
                // It comes from the back of the hall, whose beams would cut it. Its projector needs the shadows on.
                light.ShadowCasterMask = 0;
                return new WhiteSpot(light, first, last, path);
            }

            SpotLight3D Spot(Vector3 at, Vector3 to, Color color, float energy, float angle, uint lit, int[] shots)
            {
                var light = new SpotLight3D { SpotRange = 30, SpotAngle = angle, SpotAngleAttenuation = 0.5f, SpotAttenuation = 0.4f };
                Add(light, color, energy, lit, shots);
                light.Transform = new Transform3D(Basis.LookingAt(to - at, Vector3.Up), at);
                return light;
            }

            void Add(Light3D light, Color color, float energy, uint lit, int[] shots)
            {
                light.LightColor = color;
                light.LightEnergy = energy;
                light.LightCullMask = lit;
                light.LightSpecular = 0;
                light.LightSize = 0.03f;
                light.ShadowEnabled = true;
                light.ShadowBias = 0.04f;
                light.ShadowNormalBias = 0.6f;
                stage.AddChild(light);
                _lights.Add((light, shots));
            }
        }

        // A disc with a short soft edge, measured on the video, that weakens to under half on the side it goes to.
        private static ImageTexture Disc(float radius, bool isToTheRight)
        {
            const int size = 256;
            const float edge = 0.07f, far = 0.45f;
            using Image image = Image.CreateEmpty(size, size, false, Image.Format.Rgb8);
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    Vector2 at = (new Vector2(x + 0.5f, y + 0.5f) / size * 2 - Vector2.One) / radius;
                    float across = Math.Clamp((isToTheRight ? at.X : -at.X) / 2 + 0.5f, 0, 1);
                    float strength = Mathf.Lerp(1, far, across) * (1 - Mathf.SmoothStep(1 - edge, 1 + edge, at.Length()));
                    image.SetPixel(x, y, new Color(strength, strength, strength).LinearToSrgb());
                }
            return ImageTexture.CreateFromImage(image);
        }

        internal void ShowAt(int shot, double time)
        {
            _view.RenderTargetUpdateMode = SubViewport.UpdateMode.Always;
            foreach ((Light3D light, int[] shots) in _lights) light.Visible = shots.Contains(shot);
            (_camera.Position, _camera.RotationDegrees) = At(Shots[shot], time);
            // The far eyes stand in the hall, whose beams and boxes the video leaves out.
            _camera.Near = 0.75f * _camera.Position.DistanceTo(TableCentre);
            foreach (WhiteSpot spot in _spots)
            {
                double at = Math.Clamp(time, spot.Path[0].Time, spot.Path[^1].Time);
                spot.Light.Basis = Basis.LookingAt(At(spot.Path, at).At - spot.Light.Position, Vector3.Up);
                spot.Light.LightEnergy = Mathf.Lerp(spot.First, spot.Last, (float)Part(at, spot.Path[0].Time, spot.Path[^1].Time - spot.Path[0].Time));
            }
        }

        internal void Rest() => _view.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
    }
}
