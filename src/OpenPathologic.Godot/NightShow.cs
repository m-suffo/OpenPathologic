using Godot;
using static OpenPathologic.Godot.FilmStage;

namespace OpenPathologic.Godot;

/// <summary>What the original shows as <c>NightMasks1.wmv</c> when the first night at the theatre ends (ENG-64), played live on its stage
/// (<c>theater_base.isc</c>): the executor and the mime on either side of a covered body, seen in ten shots. Cameras, cuts, lights and
/// places are measured on the video; the sound is the video's own. The game stands still meanwhile, and a key skips it, which is ours.
/// Not thread-safe.</summary>
internal sealed partial class NightShow : CanvasLayer
{
    /// <summary>The only night that is staged. The others keep their part in the hall.</summary>
    internal const string Movie = "NightMasks1.wmv";

    /// <summary>Length of the video, whose sound goes on over the last five dark seconds.</summary>
    internal const double Seconds = 32.4;

    private const float FloorY = -6.12f, TableTop = 0.872f, WallZ = -4.83f;
    // The picture comes out of the dark at the start and goes back to it, and two shots dissolve into the next.
    private const double DawnAt = 1.25, DawnSeconds = 0.55, DuskAt = 26.6, DuskSeconds = 0.55;
    // Ours: a key counts only after a moment, so that the one that opened the door does not skip the show.
    private const double SkipAfter = 0.5;

    /// <summary>One shot: when it starts, how long it takes to cover the one before, and its way.</summary>
    private sealed record Shot(double Start, double EnterSeconds, Eye[] Path);

    private static readonly double[][] Cuts = [[1.2, 0], [2.92, 0], [4.48, 0], [6.38, 0], [7.68, 0], [9.58, 0], [10.3, 0.6], [14.6, 0.65], [15.68, 0], [21.48, 0]];

    private static readonly Eye[][] Paths =
    [
        [
            new(1.53, new(9.03f, -1.89f, -1.74f), new(-16.1f, 134.9f, -0.1f)), new(2.23, new(8.34f, -2.66f, 1.35f), new(-7.9f, 116.8f, -0.1f)),
            new(2.83, new(7.38f, -2.72f, 3.36f), new(-8.1f, 103.6f, -0.1f))
        ],
        [
            new(2.93, new(-0.24f, -4.7f, 2.72f), new(-1.8f, 9.2f, 0.4f)), new(3.13, new(-0.12f, -4.69f, 2.7f), new(-1.8f, 9.4f, 0.4f)),
            new(3.33, new(0.14f, -4.67f, 2.77f), new(-2f, 9.8f, -0.1f)),
            new(3.53, new(0.68f, -4.67f, 2.76f), new(-2.1f, 7.5f, 0.1f)), new(3.93, new(1.32f, -4.64f, 2.75f), new(-2.3f, -0.1f, 0.1f)),
            new(4.13, new(1.45f, -4.64f, 2.75f), new(-2.3f, -3.7f, 0f)), new(4.43, new(1.38f, -4.64f, 2.76f), new(-2.3f, -4f, 0.1f))
        ],
        [
            new(4.63, new(3.44f, -2.39f, 6.71f), new(-15.7f, 67f, -0f)), new(5.13, new(1.4f, -2.65f, 6.97f), new(-10.9f, 56.7f, -0.1f)),
            new(5.83, new(-1.63f, -3.06f, 7.09f), new(-1.1f, 36.8f, -0f)), new(6.23, new(-3.12f, -3.1f, 7.07f), new(0.5f, 24.7f, -0.1f)),
            new(6.33, new(-3.35f, -3.04f, 6.94f), new(0.4f, 23f, -0.1f))
        ],
        [
            new(6.53, new(0.64f, -4.67f, 0.74f), new(-0.1f, 81.6f, 0f)), new(6.83, new(0.53f, -4.72f, 1.07f), new(0.1f, 71.2f, -0.1f)),
            new(7.23, new(0.25f, -4.65f, 1.67f), new(-0.3f, 51.1f, -0.2f)), new(7.63, new(-0.12f, -4.81f, 2.05f), new(0.7f, 34.1f, 0.3f))
        ],
        [
            new(7.83, new(-6.26f, -1.87f, 4.07f), new(1.8f, 13.3f, 0f)), new(8.03, new(-6.67f, -1.67f, 3.38f), new(2.1f, 11f, 0f)),
            new(8.53, new(-7.5f, -1.54f, 2.08f), new(0.8f, -5f, 0f)), new(8.83, new(-7.82f, -1.6f, 1.4f), new(-6.8f, -28.4f, -0f)),
            new(9.13, new(-8.03f, -1.66f, 0.76f), new(-17.3f, -58.2f, -0.1f)), new(9.33, new(-8.09f, -1.72f, 0.34f), new(-21.4f, -74.3f, -0.1f)),
            new(9.53, new(-8.16f, -1.69f, -0.05f), new(-23.7f, -85.5f, -0f))
        ],
        [
            new(9.63, new(1.4f, -4.16f, 1.12f), new(-26.2f, -18.1f, -0.3f)), new(9.73, new(1.36f, -3.81f, 1.23f), new(-36.3f, -17.2f, 0f)),
            new(9.93, new(1.36f, -3.13f, 1.67f), new(-44.9f, -12.3f, 0f)), new(10.13, new(1.42f, -2.38f, 2.42f), new(-45.2f, -7.3f, -0.6f)),
            new(10.33, new(1.4f, -1.63f, 3.3f), new(-43.8f, -5.3f, -0.3f))
        ],
        [
            new(10.93, new(-4.35f, -1.72f, -2.74f), new(-33.7f, 227f, -0.1f)), new(11.33, new(-2.24f, -1.7f, -3.28f), new(-37.7f, 205.8f, 0.1f)),
            new(11.53, new(-1.51f, -1.7f, -3.43f), new(-38.6f, 197.5f, 0.3f)), new(11.83, new(-0.94f, -1.73f, -3.49f), new(-39.2f, 190.2f, 0.3f)),
            new(12.63, new(-0.06f, -1.74f, -3.59f), new(-39.8f, 178f, 0.3f)), new(14.43, new(0.7f, -1.82f, -3.72f), new(-39.3f, 167.2f, 0.4f))
        ],
        [
            new(15.23, new(-3.4f, -4.98f, 1.38f), new(8.1f, -69.6f, -0.2f)), new(15.43, new(-3.39f, -4.75f, 1.4f), new(2f, -69.8f, 0.1f)),
            new(15.63, new(-3.36f, -4.54f, 1.43f), new(-2f, -69.8f, -0.1f))
        ],
        [
            new(15.73, new(1.27f, -1.86f, -3.73f), new(-38.2f, 160.9f, 0.3f)), new(15.93, new(1.47f, -1.91f, -3.72f), new(-37.3f, 159.1f, 0.3f)),
            new(16.23, new(1.91f, -2.35f, -3.67f), new(-30.6f, 157.3f, 0.1f)), new(16.53, new(2.5f, -2.97f, -3.63f), new(-19.6f, 156f, 0f)),
            new(16.73, new(2.94f, -3.59f, -3.34f), new(-11.4f, 153.6f, -0.1f)), new(17.13, new(3.72f, -4.25f, -2.74f), new(-1.8f, 145.1f, -0.1f)),
            new(17.63, new(4.47f, -4.27f, -1.39f), new(-1.5f, 119.6f, -0.1f)), new(18.03, new(4.98f, -4.25f, 0.03f), new(-1.5f, 92.3f, -0f)),
            new(18.33, new(5.22f, -4.25f, 1.1f), new(-1.3f, 76f, 0f)), new(18.53, new(5.26f, -4.26f, 1.73f), new(-1.2f, 68.1f, 0f)),
            new(18.93, new(4.55f, -4.29f, 2.94f), new(-1f, 50.4f, 0.2f)), new(19.43, new(2.64f, -4.3f, 4.38f), new(-0.9f, 20.2f, 0.2f)),
            new(19.63, new(1.89f, -4.32f, 4.8f), new(-0.8f, 9.7f, 0.2f)), new(19.93, new(1.06f, -4.31f, 5.17f), new(-0.8f, -0.2f, 0.1f)),
            new(20.23, new(0.39f, -4.31f, 5.36f), new(-0.7f, -4.6f, 0.1f)), new(21.03, new(-1.13f, -4.32f, 5.63f), new(-0.7f, -3.4f, -0f)),
            new(21.43, new(-1.68f, -4.3f, 5.68f), new(-0.8f, -0.4f, -0.1f))
        ],
        [
            new(21.73, new(2.9f, -2.68f, 6.79f), new(-20.5f, 21.3f, -0f)), new(22.03, new(4.56f, -2.33f, 6.09f), new(-21.6f, 35.8f, 0f)),
            new(22.33, new(6.4f, -1.88f, 4.09f), new(-23.3f, 53.8f, 0f)), new(22.73, new(7.05f, -1.74f, 1.54f), new(-25.4f, 72.4f, 0f)),
            new(22.93, new(6.36f, -2.04f, -0.05f), new(-26.7f, 86.3f, -0f)), new(23.23, new(4.28f, -2.83f, -2.7f), new(-25.1f, 122.6f, 0f)),
            new(23.43, new(2.55f, -3.27f, -4.13f), new(-20.2f, 151.5f, 0f)), new(23.63, new(0.85f, -3.54f, -4.78f), new(-16.5f, 173.9f, 0f)),
            new(23.83, new(-1.1f, -3.33f, -4.57f), new(-18.9f, 195f, -0.2f)), new(24.03, new(-3.3f, -2.71f, -3.83f), new(-24.5f, 219.9f, -0.1f)),
            new(24.33, new(-6.53f, -1.51f, -2.17f), new(-29.2f, 250.6f, 0f)), new(24.53, new(-7.92f, -0.89f, -0.94f), new(-30.1f, 263.5f, -0f)),
            new(24.73, new(-8.24f, -0.64f, 0.21f), new(-30.7f, 272.6f, -0f)), new(25.13, new(-7.02f, -0.59f, 2.8f), new(-31.7f, 292.9f, 0f)),
            new(25.43, new(-5.35f, -0.57f, 4.71f), new(-32.2f, 310.5f, -0f)), new(25.73, new(-3.55f, -0.46f, 6.04f), new(-33.2f, 328f, -0f)),
            new(26.43, new(1.72f, 0.44f, 7.05f), new(-37.5f, 373.8f, -0.2f)), new(26.63, new(2.98f, 0.73f, 7.06f), new(-37.4f, 383.3f, -0.2f)),
            new(26.83, new(3.98f, 1.04f, 6.86f), new(-37.8f, 391f, -0f))
        ]
    ];

    private static readonly Shot[] Shots = [.. Cuts.Zip(Paths, (cut, path) => new Shot(cut[0], cut[1], path))];

    // Where the red, green and blue spots point, and with the blue one two weak ones. They make one pool on the stage, and twice they
    // come to it over the back wall, each by itself.
    private static readonly Vector3 Red = new(1.28f, FloorY, -2.18f), Green = new(-0.03f, FloorY, -0.86f), Blue = new(0.31f, FloorY, -1.48f);
    private static readonly Eye[][] RedPaths =
    [
        [Spot(2.88, Red), Spot(4.48, Red)],
        [Spot(6.38, new(-7.9f, 0.2f, WallZ)), Spot(6.9, new(-6.4f, -1.1f, WallZ)), Spot(7.2, new(-4.6f, -2.4f, WallZ)), Spot(7.45, new(-1.8f, -4.6f, WallZ)), Spot(7.6, Red)],
        [Spot(21.48, new(-2.2f, -2.2f, WallZ)), Spot(21.7, new(-1, -3.2f, WallZ)), Spot(21.95, Red)]
    ];
    private static readonly Eye[][] GreenPaths =
    [
        [Spot(2.88, Green), Spot(4.48, Green)],
        [Spot(7.3, new(4, -2, WallZ)), Spot(7.55, Green)],
        [Spot(21.48, new(2.6f, -2.2f, WallZ)), Spot(21.65, new(2.2f, -2.8f, WallZ)), Spot(21.85, Green)]
    ];
    private static readonly Eye[][] BluePaths =
    [
        [Spot(2.88, Blue), Spot(4.48, Blue)],
        [Spot(7, new(2, -3, WallZ)), Spot(7.2, Blue)],
        [Spot(21.48, new(0.3f, -3.6f, WallZ)), Spot(21.75, Blue)]
    ];

    // The cyan spot that wanders over the left of the back wall and, once, over the floor of the hall.
    private static readonly Eye[][] StrayPaths =
    [
        [Spot(8, new(-2.2f, -6.6f, WallZ)), Spot(8.25, new(-5.4f, -4.2f, WallZ)), Spot(8.6, new(-6.9f, -2.4f, WallZ)), Spot(9.5, new(-7.4f, -2f, WallZ))],
        [Spot(17.8, new(-9.6f, -2.8f, -0.8f)), Spot(18.6, new(-7.8f, -2.9f, -4.2f)), Spot(19.4, new(-7.5f, -2.8f, WallZ)), Spot(20.2, new(-7.8f, -2.4f, WallZ)), Spot(21, new(-7, -1.6f, WallZ)), Spot(21.48, new(-6.7f, -1.5f, WallZ))],
        [Spot(24.2, new(2, -7.1f, 7.6f)), Spot(25.2, new(1, -7.1f, 8f))]
    ];

    private static Eye Spot(double time, Vector3 at) => new(time, at, default);

    // Two views of the same stage: while a shot dissolves into the next, both go on.
    private readonly SubViewportContainer[] _screens;
    private readonly Camera3D[] _cameras;
    private readonly List<(SpotLight3D Light, Vector3 Offset, Eye[][] Paths)> _pool = [];
    private readonly SpotLight3D _stray;
    private readonly ColorRect _dark = new() { Color = Colors.Black, MouseFilter = Control.MouseFilterEnum.Ignore, ZIndex = 2 };
    private double _seconds;

    internal NightShow(string directory)
    {
        Layer = 28;
        ProcessMode = ProcessModeEnum.Always;
        Node3D stage = BuildStage(directory);
        _screens = [Screen(), Screen()];
        SubViewport first = _screens[0].GetChild<SubViewport>(0), second = _screens[1].GetChild<SubViewport>(0);
        first.World3D = second.World3D = new World3D();
        first.AddChild(stage);
        _cameras = [Camera(first), Camera(second)];
        AddLights(stage);
        _stray = Lamp(stage, new(-1.5f, 1.5f, 8), 14, new Color(0.25f, 0.95f, 1), 3);
        _dark.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        AddChild(_dark);

        if (WindowsAudio.Load(Path.Combine(directory, "Video", Movie)) is not { } sound) return;
        var player = new AudioStreamPlayer { Stream = sound, Bus = GameSettings.MusicBus, Autoplay = true };
        AddChild(player);
    }

    /// <summary>Raised once when the show is over or skipped.</summary>
    internal event Action? Finished;

    /// <summary>The index of the shot on screen, -1 in the dark before the first and after the last.</summary>
    internal int CurrentShot { get; private set; } = -1;

    public override void _Ready()
    {
        GetTree().Paused = true;
        ShowAt(0);
    }

    public override void _Process(double delta)
    {
        _seconds += delta;
        if (_seconds >= Seconds) End();
        else ShowAt(_seconds);
    }

    public override void _Input(InputEvent @event)
    {
        GetViewport().SetInputAsHandled();
        if (_seconds >= SkipAfter && @event is InputEventKey { Pressed: true, Echo: false } or InputEventMouseButton { Pressed: true } or InputEventAction { Pressed: true }) End();
    }

    /// <summary>Shows the stage as it stands at a time from the start of the video.</summary>
    internal void ShowAt(double seconds)
    {
        int shot = Array.FindLastIndex(Shots, each => seconds >= each.Start);
        double dark = Math.Max(1 - Part(seconds, DawnAt, DawnSeconds), Part(seconds, DuskAt, DuskSeconds));
        CurrentShot = dark < 1 ? shot : -1;
        _dark.Color = Colors.Black with { A = (float)dark };
        double entered = shot < 0 ? 0 : Shots[shot].EnterSeconds > 0 ? Part(seconds, Shots[shot].Start, Shots[shot].EnterSeconds) : 1;
        for (int i = 0; i < _screens.Length; i++)
        {
            // The new shot comes over the one before, which stays on the other screen.
            bool isNew = i == shot % 2;
            int shown = isNew ? shot : shot - 1;
            bool isShown = dark < 1 && shown >= 0 && (isNew || entered < 1);
            _screens[i].Visible = isShown;
            _screens[i].GetChild<SubViewport>(0).RenderTargetUpdateMode = isShown ? SubViewport.UpdateMode.Always : SubViewport.UpdateMode.Disabled;
            if (!isShown) continue;
            _screens[i].ZIndex = isNew ? 1 : 0;
            _screens[i].Modulate = Colors.White with { A = isNew ? (float)entered : 1 };
            // The last shot goes through a beam of the hall.
            _cameras[i].Near = shown == Shots.Length - 1 ? 1.5f : 0.15f;
            (_cameras[i].Position, _cameras[i].RotationDegrees) = At(Shots[shown].Path, seconds);
        }

        foreach ((SpotLight3D light, Vector3 offset, Eye[][] paths) in _pool) Point(light, Follow(paths, seconds, staysOn: true) + offset);
        Point(_stray, Follow(StrayPaths, seconds, staysOn: false));
    }

    private void End()
    {
        if (!IsProcessing()) return;
        SetProcess(false);
        SetProcessInput(false);
        GetTree().Paused = false;
        Finished?.Invoke();
        QueueFree();
    }

    // The point of the path that has begun last, or null while the light is off. Those of the pool stay on once they have come to it.
    private static Vector3? Follow(Eye[][] paths, double seconds, bool staysOn)
    {
        if (paths.LastOrDefault(each => seconds >= each[0].Time) is not { } path) return null;
        if (seconds <= path[^1].Time) return At(path, seconds).At;
        return staysOn && path != paths[0] ? path[^1].At : null;
    }

    private static void Point(SpotLight3D light, Vector3? at)
    {
        light.Visible = at != null;
        if (at is { } target) light.Basis = Basis.LookingAt(target - light.Position, Vector3.Up);
    }

    private SubViewportContainer Screen()
    {
        var screen = new SubViewportContainer { Stretch = true, MouseFilter = Control.MouseFilterEnum.Ignore };
        screen.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        var view = new SubViewport { Msaa3D = Viewport.Msaa.Msaa4X, PositionalShadowAtlasSize = 4096 };
        for (int i = 0; i < 4; i++) view.SetPositionalShadowAtlasQuadrantSubdiv(i, Viewport.PositionalShadowAtlasQuadrantSubdiv.Subdiv4);
        screen.AddChild(view);
        AddChild(screen);
        return screen;
    }

    // The angle of the video: 45 degrees across a picture of 4:3. A wider screen shows more on the sides.
    private static Camera3D Camera(SubViewport view)
    {
        var camera = new Camera3D { Fov = 34.516f, Far = 80, Current = true };
        view.AddChild(camera);
        return camera;
    }

    // Three coloured spots side by side make a warm white: their edges and the shadows keep the colours. Two weak ones light the
    // painted town and the column beside it.
    private void AddLights(Node3D stage)
    {
        Pool(new(3.38f, 0.42f, 4.73f), default, 16.1f, new Color(1, 0.38f, 0.31f), 2.91f, RedPaths);
        Pool(new(1.04f, 2.59f, 4.87f), default, 15.7f, new Color(0.88f, 1, 0.33f), 3.13f, GreenPaths);
        Pool(new(-2.13f, 0.84f, 5.55f), default, 18.6f, new Color(0.31f, 0.84f, 1), 2.25f, BluePaths);
        Pool(new(4.07f, -1.79f, 6.35f), new(0.29f, 0.61f, -3.35f), 6, new Color(0.57f, 0.81f, 1), 0.67f, BluePaths);
        Pool(new(-4.22f, -1.6f, -0.5f), new(1.22f, 1.37f, -3.35f), 5.2f, new Color(0.7f, 0.83f, 1), 0.53f, BluePaths);

        void Pool(Vector3 at, Vector3 offset, float angle, Color color, float energy, Eye[][] paths) =>
            _pool.Add((Lamp(stage, at, angle, color, energy), offset, paths));
    }

    private static SpotLight3D Lamp(Node3D stage, Vector3 at, float angle, Color color, float energy)
    {
        var light = new SpotLight3D
        {
            Position = at,
            SpotRange = 40,
            SpotAngle = angle,
            SpotAngleAttenuation = 0.05f,
            SpotAttenuation = 0.1f,
            LightColor = color,
            LightEnergy = energy,
            LightSpecular = 0,
            LightSize = 0.03f,
            ShadowEnabled = true,
            ShadowBias = 0.04f,
            ShadowNormalBias = 0.6f,
            // They hang in the hall, whose beams would cut them.
            ShadowCasterMask = FigureLayer
        };
        stage.AddChild(light);
        return light;
    }

    // Render layer of what throws shadows on the stage.
    private const uint FigureLayer = 2;

    // The stage with its table and figures, without lights.
    private static Node3D BuildStage(string directory)
    {
        var stage = new Node3D();
        RoomBuilder.Build(stage, directory, "theater_base.isc");
        foreach (Node each in stage.GetChildren())
            if (each is OmniLight3D or WorldEnvironment) each.Free();
        stage.AddChild(new WorldEnvironment
        {
            Environment = new global::Godot.Environment
            {
                BackgroundMode = global::Godot.Environment.BGMode.Color,
                BackgroundColor = Colors.Black,
                AmbientLightSource = global::Godot.Environment.AmbientSource.Color,
                AmbientLightColor = new Color(0.41f, 0.56f, 0.55f)
            }
        });
        MeshInstance3D table = Prop(directory, "intro_theater_stol.mesh", new(-0.136f, FloorY, -0.059f), -14.2f);
        for (int i = 0; i < table.Mesh.GetSurfaceCount(); i++) ((StandardMaterial3D)table.GetActiveMaterial(i)).AlbedoColor = new Color(0.66f, 0.57f, 0.6f);
        stage.AddChild(table);
        stage.AddChild(Prop(directory, "dtheater_Trup81.mesh", new(0.027f, FloorY + TableTop, 0.053f), -5.5f));
        stage.AddChild(Executor(directory));
        stage.AddChild(Mime(directory));
        Sharpen(stage);
        return stage;
    }

    // An object by the middle of its foot: these meshes keep the place they had in scenes of their own.
    private static MeshInstance3D Prop(string directory, string name, Vector3 foot, float degrees)
    {
        ArrayMesh mesh = LoadMeshes(directory, [name])[0];
        Aabb box = mesh.GetAabb();
        var turn = new Basis(Vector3.Up, Mathf.DegToRad(degrees));
        return new MeshInstance3D
        {
            Mesh = mesh,
            Layers = FigureLayer,
            Transform = new Transform3D(turn, foot + Vector3.Up * box.Size.Y / 2 - turn * box.GetCenter())
        };
    }

    // At the head of the table, looking down his beak.
    private static Node3D Executor(string directory)
    {
        (Node3D figure, Skeleton3D rig) = Figure(directory, "pers_birdmask", FigureLayer);
        figure.Position = new Vector3(-1.592f, FloorY, -0.037f);
        figure.RotationDegrees = new Vector3(0, 171.3f, 0);
        figure.Scale = Vector3.One * 1.02f;
        Turn(rig, 0, Vector3.Right, 5.2f);
        Turn(rig, 7, Vector3.Right, -61.6f);
        return figure;
    }

    // At its feet, the arms raised with the palms up and a knee bent.
    private static Node3D Mime(string directory)
    {
        const float scale = 0.918f, ankle = 0.116f;
        (Node3D figure, Skeleton3D rig) = Figure(directory, "pers_whitemask", FigureLayer);
        Aim(rig, 22, 23, new(0.63f, 0.11f, -0.32f));
        Aim(rig, 23, 24, new(0.33f, 0.88f, -0.37f));
        Turn(rig, 24, Vector3.Back, -60);
        Aim(rig, 13, 14, new(-0.64f, 0.28f, -0.56f));
        Aim(rig, 14, 15, new(-0.47f, 0.68f, -0.25f));
        Turn(rig, 15, Vector3.Back, 60);
        Aim(rig, 2, 3, new(0.04f, -2.45f, 0.29f));
        Aim(rig, 3, 6, new(-0.15f, -1.36f, 0.02f));
        Aim(rig, 1, 5, new(-0.26f, -1.03f, -0.22f));
        Aim(rig, 5, 9, new(-0.08f, -0.67f, 0.23f));
        float lower = Math.Min(Pose(rig, 6).Origin.Y, Pose(rig, 9).Origin.Y) - ankle;
        figure.Position = new Vector3(1.703f, FloorY - lower * scale, 0.23f);
        figure.RotationDegrees = new Vector3(0, 181.3f, 0);
        figure.Scale = Vector3.One * scale;
        return figure;
    }
}
