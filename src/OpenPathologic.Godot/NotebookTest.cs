#if IMPORTED_SCENE
using System.Diagnostics;
using System.Text.Json;
using Godot;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Formats.Vfs;
using OpenPathologic.Runtime;
using static OpenPathologic.Godot.CheckTools;

namespace OpenPathologic.Godot;

/// <summary>notebook-test: one part of the test that <c>OpenPathologic.exe measure</c> runs on other computers (ENG-139). It measures a preset
/// as the game is played, or each setting by itself in a stopped picture, and writes a line of JSON as soon as each thing is measured: what
/// was written stays if the game is closed, hangs or breaks. Also the notice on the screen. Main thread only.</summary>
internal sealed partial class NotebookTest : CanvasLayer
{
    /// <summary>The part that measures the settings one by one.</summary>
    private const string Settings = "settings";
    private const string House = "shouse1_kabak_danko.isc", Reference = "High";
    private const int StreetPlaces = 6, SettledFrames = 15, SettingFrames = 60, FewestSettingFrames = 12;
    private const double PlaceSeconds = 4, WalkSeconds = 10, SettledSeconds = 0.3, SettingSeconds = 1.5, StepSeconds = 1.0 / 60;

    // Each changes one thing of the high preset; the two presets are here too because the same stopped picture compares better. The last
    // ones also change how far the town is drawn, with the fog in proportion, which no setting of the player does (ENG-143).
    private static readonly Picture[] Changes =
    [
        new("Medium", VideoQuality.Presets[1].Set),
        new("Low", VideoQuality.Presets[2].Set),
        // For a laptop with a slow card (ENG-144).
        new("medium_67", values => VideoQuality.Presets[1].Set(values) with { RenderScale = 67, Msaa = 1 }),
        new("medium_67_plain", values => VideoQuality.Presets[1].Set(values) with { RenderScale = 67, Msaa = 1, Dof = false, Ssao = false }),
        new("low_85", values => VideoQuality.Presets[2].Set(values) with { RenderScale = 85 }),
        new("scale_75", values => values with { RenderScale = 75 }),
        new("scale_50", values => values with { RenderScale = 50 }),
        new("sun_medium", values => values with { SunShadows = QualityLevel.Medium }),
        new("sun_low", values => values with { SunShadows = QualityLevel.Low }),
        new("sun_off", values => values with { SunShadows = QualityLevel.Off }),
        new("grass_medium", values => values with { Grass = QualityLevel.Medium }),
        new("grass_low", values => values with { Grass = QualityLevel.Low }),
        new("msaa_off", values => values with { Msaa = 1 }),
        new("ssao_off", values => values with { Ssao = false }),
        new("glow_off", values => values with { Bloom = false }),
        new("dof_off", values => values with { Dof = false }),
        new("draw_40", values => values, 40),
        new("draw_50", values => values, 50),
        new("draw_80", values => values, 80),
        new("draw_120", values => values, 120),
        new("draw_200", values => values, 200),
        new("fog_off", values => values, HasFog: false),
        new("medium_draw_40", VideoQuality.Presets[1].Set, 40),
        new("low_draw_40", VideoQuality.Presets[2].Set, 40)
    ];

    private sealed record Picture(string Name, Func<SettingValues, SettingValues> Set, float DrawMeters = TownEnvironment.DrawMeters, bool HasFog = true);

    private readonly StreamWriter _output;
    private readonly string _part, _title;
    private readonly double _seconds, _secondsLeft;
    private readonly string[] _skipped;
    // What an earlier start of this part already measured, as place/hour/setting.
    private readonly HashSet<string> _done;
    private readonly SettingValues _values;
    private readonly Label _notice = new(), _pace = new();
    // What the number on the screen counts, apart from what is measured.
    private long _paceStart = Stopwatch.GetTimestamp(), _paceLast = Stopwatch.GetTimestamp();
    private int _paceFrames;
    private double _paceWorst;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly List<(double Frame, double Cpu, double Gpu)> _frames = new(20_000);
    private readonly Stopwatch _measuring = new();
    private Rid _viewport;
    private RoomView _view = null!;
    private RoomScriptServices _services = null!;
    private PlayerSession _session = null!;
    private RoomPlayer _player = null!;
    private int _step;

    private NotebookTest(string[] options)
    {
        string Option(string name) => Array.IndexOf(options, name) is >= 0 and var at && at + 1 < options.Length
            ? options[at + 1] : throw new ArgumentException($"notebook-test needs {name}.");
        _part = Option("--part");
        _title = Option("--title");
        _seconds = int.Parse(Option("--seconds"), System.Globalization.CultureInfo.InvariantCulture);
        _secondsLeft = int.Parse(Option("--left"), System.Globalization.CultureInfo.InvariantCulture);
        _done = [.. Option("--done").Split(',')];
        _skipped = Option("--skip").Split(',');
        bool isHidden = options.Contains("--hidden");
        Vector2I screen = isHidden ? new(1280, 720) : DisplayServer.ScreenGetSize();
        Func<SettingValues, SettingValues> preset = VideoQuality.Presets.FirstOrDefault(each => each.Name == _part, VideoQuality.Presets[0]).Set;
        _values = preset(new SettingValues { VSync = false, Fullscreen = !isHidden, Width = screen.X, Height = screen.Y, Master = 0, Hints = false });
        _output = new StreamWriter(new FileStream(Option("--output"), FileMode.CreateNew, System.IO.FileAccess.Write, FileShare.Read)) { AutoFlush = true };
        ProcessMode = ProcessModeEnum.Always;
        // Over the loading picture.
        Layer = 110;
    }

    /// <summary>Before anything is loaded: the whole screen, the notice and whether this card can draw the game.</summary>
    internal static async Task Prepare(RoomView view)
    {
        var test = new NotebookTest(OS.GetCmdlineUserArgs());
        SceneTree tree = view.GetTree();
        test.Write(new
        {
            kind = "start",
            method = RenderingServer.GetCurrentRenderingMethod(),
            driver = RenderingServer.GetCurrentRenderingDriverName(),
            card = RenderingServer.GetVideoAdapterName(),
            vendor = RenderingServer.GetVideoAdapterVendor(),
            card_type = RenderingServer.GetVideoAdapterType().ToString(),
            api = RenderingServer.GetVideoAdapterApiVersion()
        });
        if (RenderingServer.GetCurrentRenderingMethod() != "forward_plus")
        {
            test.Write(new { kind = "unsupported" });
            throw new Formats.UnsupportedFormatException("This card cannot run Forward+.");
        }
        test.AddNotice();
        // Not at once: the root is still adding the scene that asks for this.
        tree.Root.CallDeferred(Node.MethodName.AddChild, test);
        Input.MouseMode = Input.MouseModeEnum.Hidden;
        GameSettings.Install(tree);
        // Both join the tree at the end of this frame.
        await view.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        GameSettings.Of(tree)!.Apply(test._values);
        for (int i = 0; i < 10; i++) await view.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        Vector2I size = tree.Root.Size;
        test.Write(new { kind = "screen", width = size.X, height = size.Y, refresh_hz = DisplayServer.ScreenGetRefreshRate(), vsync = DisplayServer.WindowGetVsyncMode().ToString() });
    }

    /// <summary>Measures this part in the world that has just been opened.</summary>
    internal static async Task Run(RoomView view, RoomScriptServices services, PlayerSession session, RoomPlayer player)
    {
        NotebookTest test = view.GetTree().Root.GetChildren().OfType<NotebookTest>().Single();
        (test._view, test._services, test._session, test._player) = (view, services, session, player);
        test._viewport = view.GetViewport().GetViewportRid();
        RenderingServer.ViewportSetMeasureRenderTime(test._viewport, true);
        using var process = Process.GetCurrentProcess();
        test.Loaded("start", (DateTime.Now - process.StartTime).TotalMilliseconds, 0);
        await test.Measure();
        test.Write(new { kind = "done", measured_seconds = Math.Round(test._measuring.Elapsed.TotalSeconds, 1) });
    }

    private async Task Measure()
    {
        // The view moves the clock and the people by itself from here on, as in play.
        _view.Change!.BeginTown(RoomView.TownMillisecondsAtStart);
        _view.SetProcess(true);
        _services.Advance(TimeSpan.FromHours(10) - _services.Host.Clock.Elapsed);
        // The settings in the street matter most: that part goes to the house last.
        if (_part != Settings) await Indoors();
        await FirstStreet();
        _measuring.Start();
        List<ScenePoint> places = [.. PaceCheck.Places(_services).Take(StreetPlaces)];
        await Street("day", places, _seconds / 2);
        while (_services.Host.Clock.Elapsed.TotalHours < 21) _services.Advance(TimeSpan.FromHours(1));
        await Street("night", places, _seconds);
        if (_part == Settings && !IsDone("house", "night")) await Indoors();
        Require(!_session.IsOver, "The player died while the game was being measured.");
    }

    private async Task Indoors()
    {
        ScenePoint door = _services.World!.GetLocator(House, "pt_door1") ?? throw new InvalidOperationException($"No arrival point in {House}.");
        await Change("house", () => _view.Enter(new PlayerPlacement(House, door.Position, door.Direction)));
        await Place("house", _services.Host.Clock.Elapsed.TotalHours < 21 ? "day" : "night");
    }

    // Every setting of this place was measured before the settings part broke.
    private bool IsDone(string place, string hour) =>
        Changes.All(each => _done.Contains($"{place}/{hour}/{each.Name}") || _skipped.Contains(each.Name) || place == "house" && IsDistance(each));

    private static bool IsDistance(Picture picture) => picture.DrawMeters != TownEnvironment.DrawMeters || !picture.HasFog;

    // Says where the seconds of the first way out go, up to the picture being steady (ENG-144).
    private async Task FirstStreet()
    {
        SceneTree tree = GetTree();
        double pipelines = Pipelines();
        long last = Stopwatch.GetTimestamp(), built = 0, drawn = 0;
        var after = new List<(long End, double Milliseconds)>(4_000);
        void Note()
        {
            long now = Stopwatch.GetTimestamp();
            if (drawn != 0) after.Add((now, Stopwatch.GetElapsedTime(last, now).TotalMilliseconds));
            else if (built != 0)
            {
                drawn = now;
                Phase("first_draw", Stopwatch.GetElapsedTime(built, now).TotalSeconds);
            }
            last = now;
        }
        _view.Change!.TownLoadPhase = (name, seconds) =>
        {
            Phase(name, seconds);
            if (name == "people") built = Stopwatch.GetTimestamp();
        };
        tree.ProcessFrame += Note;
        try
        {
            await Change("first_street", _view.EnterTown);
            // Until a second of frames in a row looks like the others, or half a minute.
            while (drawn != 0 && !IsSteady() && Stopwatch.GetElapsedTime(drawn).TotalSeconds < 30) await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        }
        finally { tree.ProcessFrame -= Note; }
        if (drawn == 0) return;
        Write(new { kind = "uploaded", name = _view.Change!.TownUploaded });
        double usual = FrameStatistics.Of(after.TakeLast(15).Select(each => each.Milliseconds)).Median;
        long steady = after.LastOrDefault(each => each.Milliseconds > 1.5 * usual + 5).End;
        using var process = Process.GetCurrentProcess();
        Write(new
        {
            kind = "phase",
            name = "steady",
            seconds = steady == 0 ? 0 : Math.Round(Stopwatch.GetElapsedTime(drawn, steady).TotalSeconds, 2),
            worst_ms = Math.Round(after.Count == 0 ? 0 : after.Max(each => each.Milliseconds)),
            pipelines = Pipelines() - pipelines,
            free_mb = FreeMegabytes(),
            process_mb = process.WorkingSet64 >> 20,
            private_mb = process.PrivateMemorySize64 >> 20,
            card_mb = CardMegabytes()
        });

        bool IsSteady()
        {
            if (after.Count < 15 || Stopwatch.GetElapsedTime(after[0].End).TotalSeconds < 1) return false;
            double[] some = [.. after.TakeLast(15).Select(each => each.Milliseconds)];
            return some.Max() <= 1.5 * FrameStatistics.Of(some).Median + 5;
        }
    }

    private void Phase(string name, double seconds) => Write(new { kind = "phase", name, seconds = Math.Round(seconds, 2) });

    private static double Pipelines() => new[]
    {
        Performance.Monitor.PipelineCompilationsCanvas, Performance.Monitor.PipelineCompilationsMesh, Performance.Monitor.PipelineCompilationsSurface,
        Performance.Monitor.PipelineCompilationsDraw, Performance.Monitor.PipelineCompilationsSpecialization
    }.Sum(Performance.GetMonitor);

    private static long FreeMegabytes()
    {
        using var memory = OS.GetMemoryInfo();
        return memory["free"].AsInt64() >> 20;
    }

    private static long CardMegabytes() => (long)(RenderingServer.GetRenderingInfo(RenderingServer.RenderingInfo.VideoMemUsed) >> 20);

    // The first place and the walk come first: a slow computer leaves the last places out.
    private async Task Street(string hour, List<ScenePoint> places, double until)
    {
        for (int i = 0; i < places.Count && (i == 0 || _measuring.Elapsed.TotalSeconds < until); i++)
        {
            if (_part == Settings && IsDone($"street_{i + 1}", hour))
            {
                _step++;
                continue;
            }
            ScenePoint place = places[i];
            await Change(null, () => _view.Enter(new PlayerPlacement(WorldStart.OutdoorScene, place.Position, place.Direction)));
            await Place($"street_{i + 1}", hour);
            if (i == 0 && _part != Settings) await Walk(hour, places[1]);
        }
    }

    private async Task Place(string place, string hour)
    {
        int step = _step++;
        if (_part == Settings)
        {
            await Compare(place, hour, step);
            return;
        }
        // One whole turn whatever the pace, so that every computer and every preset sees the same.
        double turned = 0;
        await Watch(PlaceSeconds, 1, seconds =>
        {
            double angle = Math.Tau * Math.Min(1, seconds / PlaceSeconds);
            _player.Turn((float)(angle - turned), 0);
            turned = angle;
        });
        Report(_part, place, hour, step);
    }

    // Everything stands still: what differs between two settings is theirs.
    private async Task Compare(string place, string hour, int step)
    {
        await Watch(1, 1, null);
        SceneTree tree = GetTree();
        tree.Paused = true;
        var town = (TownEnvironment?)tree.GetFirstNodeInGroup(TownEnvironment.GroupName);
        Camera3D camera = _view.GetViewport().GetCamera3D();
        var reference = new Picture(Reference, values => values);
        foreach ((string name, Func<SettingValues, SettingValues> set, float drawMeters, bool hasFog) in Changes.Prepend(reference).Append(reference))
        {
            // Indoors there is no town to draw farther or nearer.
            bool isDistance = drawMeters != TownEnvironment.DrawMeters || !hasFog;
            if (_skipped.Contains(name) || isDistance && place == "house") continue;
            // The reference is measured again: what is left compares with it in this same start.
            if (name != Reference && _done.Contains($"{place}/{hour}/{name}")) continue;
            Write(new { kind = "begin", config = name, step });
            GameSettings.Of(tree)!.Apply(set(_values));
            if (isDistance) Draw(drawMeters, hasFog);
            await Watch(SettledSeconds, SettledFrames, null);
            await Watch(0, FewestSettingFrames, null, SettingFrames, SettingSeconds);
            Report(name, place, hour, step);
            if (isDistance) Draw(TownEnvironment.DrawMeters, true);
        }
        GameSettings.Of(tree)!.Apply(_values);
        tree.Paused = false;

        void Draw(float drawMeters, bool hasFog)
        {
            town!.Measure(drawMeters, hasFog);
            camera.Far = drawMeters;
        }
    }

    // Runs through the streets, along the way a citizen would take.
    private async Task Walk(string hour, ScenePoint target)
    {
        using var scenes = VfsArchive.Open(Path.Combine(OS.GetCmdlineUserArgs()[1], "Scenes.vfs"), useCp1251: true);
        SceneNavigation navigation = SceneNavigation.Read(scenes, _services.World!.Hero.Town)!;
        List<System.Numerics.Vector3> cells = [.. navigation.Graph.Cells.Select(cell => cell.Vertices.Aggregate(System.Numerics.Vector3.Zero, (sum, each) => sum + each) / cell.Vertices.Count)];
        IEnumerable<System.Numerics.Vector3> Near(System.Numerics.Vector3 place) => cells.OrderBy(cell => System.Numerics.Vector3.DistanceSquared(cell, place)).Take(8).ToList();
        Vector3 feet = _player.GlobalPosition;
        System.Numerics.Vector3 here = new System.Numerics.Vector3(feet.X, feet.Y, -feet.Z) * RoomGeometry.UnitsPerMeter;
        var found = (from start in Near(here) from end in Near(target.Position) select navigation.FindPath(start, end).Prepend(start).ToList()).FirstOrDefault(way => way.Count > 1);
        if (found == null) return;
        var path = new Queue<Vector3>(found.Select(RoomGeometry.PositionMeters));
        double still = 0;
        float metres = 0;
        void Go()
        {
            while (path.Count > 1 && Away(path.Peek()).Length() < 0.4f) path.Dequeue();
            Vector3 to = Away(path.Peek());
            // The eyes follow the way without jumps.
            float turn = Mathf.AngleDifference(_player.Rotation.Y, MathF.Atan2(-to.X, -to.Z));
            _player.Turn(-Math.Clamp(turn, -0.12f, 0.12f), 0);
            Vector3 before = _player.GlobalPosition;
            _player.Walk(new Vector2(0, -1), (float)StepSeconds, run: true);
            float moved = before.DistanceTo(_player.GlobalPosition);
            metres += moved;
            still = moved < 0.02f ? still + StepSeconds : 0;
            if (still < 0.5) return;
            // A corner or somebody in the way: go on from the next point.
            still = 0;
            _player.GlobalPosition = path.Dequeue() + Vector3.Up * 0.2f;
            if (path.Count == 0) path.Enqueue(_player.GlobalPosition);
        }
        Vector3 Away(Vector3 point) => (point - _player.GlobalPosition).Slide(Vector3.Up);
        SceneTree tree = GetTree();
        tree.PhysicsFrame += Go;
        try { await Watch(WalkSeconds, 1, null); }
        finally { tree.PhysicsFrame -= Go; }
        Report(_part, "walk", hour, _step++, Math.Round(metres));
    }

    private async Task Change(string? name, Func<Task> change)
    {
        if (name != null) LoadingBegins(name);
        long start = Stopwatch.GetTimestamp(), last = start;
        _frames.Clear();
        SceneTree tree = GetTree();
        tree.ProcessFrame += Note;
        try { await change(); }
        finally { tree.ProcessFrame -= Note; }
        if (name != null) Loaded(name, Stopwatch.GetElapsedTime(start).TotalMilliseconds, _frames.Max(each => each.Frame));
        // What a scene leaves for its first frames belongs to the change.
        await Watch(0.3, 20, null);

        void Note()
        {
            long now = Stopwatch.GetTimestamp();
            _frames.Add((Stopwatch.GetElapsedTime(last, now).TotalMilliseconds, 0, 0));
            last = now;
        }
    }

    // Notes the frames until both the time and the count are reached, or either of the limits once there are enough.
    private async Task Watch(double seconds, int count, Action<double>? move, int mostFrames = int.MaxValue, double mostSeconds = double.MaxValue)
    {
        _frames.Clear();
        long start = Stopwatch.GetTimestamp(), last = start;
        SceneTree tree = GetTree();
        while (true)
        {
            await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            long now = Stopwatch.GetTimestamp();
            double passed = Stopwatch.GetElapsedTime(start, now).TotalSeconds;
            _frames.Add((Stopwatch.GetElapsedTime(last, now).TotalMilliseconds,
                RenderingServer.ViewportGetMeasuredRenderTimeCpu(_viewport) + RenderingServer.GetFrameSetupTimeCpu(), RenderingServer.ViewportGetMeasuredRenderTimeGpu(_viewport)));
            last = now;
            move?.Invoke(passed);
            if (_frames.Count < count || passed < seconds) continue;
            if (mostFrames == int.MaxValue || _frames.Count >= mostFrames || passed >= mostSeconds) return;
        }
    }

    // The program that watches waits longer from here on; the memory stays if the load breaks the game.
    private void LoadingBegins(string name)
    {
        using var process = Process.GetCurrentProcess();
        Write(new
        {
            kind = "loading_begin",
            name,
            free_mb = FreeMegabytes(),
            process_mb = process.WorkingSet64 >> 20,
            private_mb = process.PrivateMemorySize64 >> 20,
            card_mb = CardMegabytes()
        });
    }

    private void Loaded(string name, double milliseconds, double worst) =>
        Write(new { kind = "loading", name, seconds = Math.Round(milliseconds / 1000, 2), worst_ms = Math.Round(worst) });

    private void Report(string config, string place, string hour, int step, double? metres = null)
    {
        FrameStatistics frames = FrameStatistics.Of(_frames.Select(each => each.Frame));
        using var process = Process.GetCurrentProcess();
        Write(new
        {
            kind = "measure",
            config,
            place,
            hour,
            step,
            frames = frames.FrameCount,
            median_ms = Math.Round(frames.Median, 2),
            p99_ms = Math.Round(frames.Percentile99, 2),
            worst_ms = Math.Round(frames.Worst, 1),
            over_33 = frames.SlowCount,
            cpu_ms = Math.Round(FrameStatistics.Of(_frames.Select(each => each.Cpu)).Median, 2),
            gpu_ms = Math.Round(FrameStatistics.Of(_frames.Select(each => each.Gpu)).Median, 2),
            draws = RenderingServer.GetRenderingInfo(RenderingServer.RenderingInfo.TotalDrawCallsInFrame),
            card_mb = RenderingServer.GetRenderingInfo(RenderingServer.RenderingInfo.VideoMemUsed) >> 20,
            process_mb = process.WorkingSet64 >> 20,
            metres
        });
    }

    private void Write(object line) => _output.WriteLine(JsonSerializer.Serialize(line));

    private void AddNotice()
    {
        var back = new PanelContainer { Position = new Vector2(24, 24), MouseFilter = Control.MouseFilterEnum.Ignore };
        using var box = new StyleBoxFlat { BgColor = new Color(0, 0, 0, 0.75f) };
        box.SetContentMarginAll(16);
        back.AddThemeStyleboxOverride("panel", box);
        var lines = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        foreach (Label line in (Label[])[_pace, _notice])
        {
            line.AddThemeFontSizeOverride("font_size", Math.Max(16, _values.Height / (line == _pace ? 30 : 48)));
            lines.AddChild(line);
        }
        _pace.Text = "FPS: -";
        back.AddChild(lines);
        AddChild(back);
        ShowNotice();
        var timer = new global::Godot.Timer { WaitTime = 5, Autostart = true };
        timer.Timeout += ShowNotice;
        AddChild(timer);
    }

    /// <summary>Shows the pace once a second: more often, writing it would weigh on what is measured.</summary>
    public override void _Process(double delta)
    {
        long now = Stopwatch.GetTimestamp();
        _paceWorst = Math.Max(_paceWorst, Stopwatch.GetElapsedTime(_paceLast, now).TotalMilliseconds);
        _paceLast = now;
        _paceFrames++;
        double seconds = Stopwatch.GetElapsedTime(_paceStart, now).TotalSeconds;
        if (seconds < 1) return;
        _pace.Text = $"FPS: {_paceFrames / seconds:F0}   (cuadro más lento: {_paceWorst:F0} ms)";
        (_paceStart, _paceFrames, _paceWorst) = (now, 0, 0);
    }

    private void ShowNotice()
    {
        double minutes = (_secondsLeft - _clock.Elapsed.TotalSeconds) / 60;
        string left = minutes < 1.5 ? "Falta alrededor de un minuto." : $"Faltan unos {Math.Ceiling(minutes):F0} minutos.";
        _notice.Text = $"PRUEBA EN MARCHA: NO TOQUES NADA\nAhora: {_title}\n{left}\nEsc: parar. Lo medido queda guardado.";
    }

    public override void _ExitTree() => _output.Dispose();
}
#endif
