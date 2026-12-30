#if IMPORTED_SCENE
using System.Diagnostics;
using System.Globalization;
using Godot;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Runtime;
using static OpenPathologic.Godot.CheckTools;

namespace OpenPathologic.Godot;

/// <summary>pace-check: measures how the game runs in houses and in the street, by day, asleep and by night: the length of the frames, the
/// longest wait of each scene change and the memory. It runs in real time with a window, without <c>--fixed-fps</c>, and passes or fails on
/// nothing but having measured: the numbers belong to the computer. Send its output to a file with <c>--log-file</c> and never through
/// a pipe, which costs up to 2 ms a line (ENG-84).</summary>
internal sealed class PaceCheck
{
    private const int StreetPlaces = 8;
    private const double PlaceSeconds = 3, StepSeconds = 1.0 / 60;
    private static readonly string[] Houses = ["shouse1_kabak_danko.isc", "cot_lara_danko.isc", "House6_01.isc"];
    private readonly RoomView _view;
    private readonly RoomScriptServices _services;
    private readonly PlayerSession _session;
    private readonly RoomPlayer _player;
    private readonly Rid _viewport;
    private readonly List<(double Frame, double Cpu, double Gpu)> _frames = new(200_000);
    private bool _isWalking;

    private PaceCheck(RoomView view, RoomScriptServices services, PlayerSession session, RoomPlayer player)
    {
        (_view, _services, _session, _player) = (view, services, session, player);
        _viewport = view.GetViewport().GetViewportRid();
    }

    internal static Task Run(RoomView view, RoomScriptServices services, PlayerSession session, RoomPlayer player) =>
        new PaceCheck(view, services, session, player).Run();

    private async Task Run()
    {
        Require(DisplayServer.GetName() != "headless", "pace-check needs a window.");
        // The picture of the default settings. Installing them would move the window to the middle of the screen.
        var settings = new SettingValues();
        DisplayServer.WindowSetVsyncMode(DisplayServer.VSyncMode.Disabled);
        Viewport root = _view.GetViewport();
        root.Msaa3D = Viewport.Msaa.Msaa4X;
        root.ScreenSpaceAA = Viewport.ScreenSpaceAAEnum.Fxaa;
        root.AnisotropicFilteringLevel = Viewport.AnisotropicFiltering.Anisotropy16X;
        _player.Eyes.Fov = settings.VerticalFov;
        _player.Eyes.Attributes = GameSettings.Focus(GameSettings.FarFocusMeters, GameSettings.FarBlurMeters, GameSettings.FarBlur);
        RenderingServer.ViewportSetMeasureRenderTime(_viewport, true);
        SceneTree tree = _view.GetTree();
        tree.PhysicsFrame += Step;
        GD.Print($"pace size={root.GetVisibleRect().Size} gpu={RenderingServer.GetVideoAdapterName()}");
        // The view moves the clock and the people by itself from here on, as in play.
        _view.Change!.BeginTown(RoomView.TownMillisecondsAtStart);
        _view.SetProcess(true);
        using (var process = Process.GetCurrentProcess())
            GD.Print(string.Create(CultureInfo.InvariantCulture,
                $"pace_first_house process_start_to_ready_ms={(DateTime.UtcNow - process.StartTime.ToUniversalTime()).TotalMilliseconds:F1}"));
        _services.Advance(TimeSpan.FromHours(10) - _services.Host.Clock.Elapsed);

        await Watch("eva");
        foreach (string house in Houses)
        {
            ScenePoint point = _services.World!.GetLocator(house, "pt_door1") ?? throw new InvalidOperationException($"No arrival point in {house}.");
            await Change($"enter_{house}", () => _view.Enter(new PlayerPlacement(house, point.Position, point.Direction)));
            await Watch(house);
        }
        await Change("enter_town_first", _view.EnterTown);
        IReadOnlyList<ScenePoint> places = Places(_services);
        await Street("day", places);

        _session.OpenWindow();
        while (_session.Sleep.Hours > 1) _session.Window.Press("button_minus");
        _session.Window.Press("sleep");
        await Measure("sleep_street", async () => { while (_session.Window.Visible) await Frame(); });

        while (_services.Host.Clock.Elapsed.TotalHours < 21) _services.Advance(TimeSpan.FromHours(1));
        await Street("night", places);
        tree.PhysicsFrame -= Step;
        _view.SetProcess(false);
        Require(!_session.IsOver, "The player died while the game was being measured.");
        GD.Print("Pace check passed.");
    }

    // Eight house doors as far from one another as they can be, the first one Eva's.
    internal static List<ScenePoint> Places(RoomScriptServices services)
    {
        var doors = services.World!.Quests!.OutdoorPoints.Where(point => point.Name.Contains("@door", StringComparison.OrdinalIgnoreCase)).ToList();
        var chosen = new List<ScenePoint> { doors.First(point => point.Name.Contains("cot_eva@", StringComparison.OrdinalIgnoreCase)) };
        while (chosen.Count < StreetPlaces) chosen.Add(doors.MaxBy(point => chosen.Min(each => (each.Position - point.Position).Length()))!);
        return chosen;
    }

    private async Task Street(string name, IReadOnlyList<ScenePoint> places)
    {
        var all = new List<(double, double, double)>();
        var trace = new StreetFrameTrace();
        foreach (ScenePoint place in places)
        {
            await Change(null, () => _view.Enter(new PlayerPlacement(WorldStart.OutdoorScene, place.Position, place.Direction)));
            QuestActors people = _view.Active.GetChildren().OfType<QuestActors>().Single();
            people.StreetTrace = _view.StreetTrace = trace;
            try { await Watch($"{name}_{place.Name}", trace); }
            finally { people.StreetTrace = _view.StreetTrace = null; }
            all.AddRange(_frames);
        }
        _frames.Clear();
        _frames.AddRange(all);
        Report($"street_{name}");
        Memory(name);
        trace.Report();
    }

    private Task Watch(string name, StreetFrameTrace? trace = null) => Measure(name, async () =>
    {
        _isWalking = true;
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed.TotalSeconds < PlaceSeconds) await Frame();
        _isWalking = false;
    }, trace);

    // Runs in a wide circle, so that the whole surroundings pass before the eyes.
    private void Step()
    {
        if (!_isWalking) return;
        _player.Turn((float)(Math.Tau * StepSeconds / PlaceSeconds), 0);
        _player.Walk(new Vector2(0, -1), (float)StepSeconds, run: true);
    }

    private async Task Change(string? name, Func<Task> change)
    {
        await Measure(name, change);
        // What a scene leaves for its first frames belongs to the change, not to the walk.
        for (int i = 0; i < 20; i++) await _view.ToSignal(_view.GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private async Task Frame() => await _view.ToSignal(_view.GetTree(), SceneTree.SignalName.ProcessFrame);

    private async Task Measure(string? name, Func<Task> pass, StreetFrameTrace? trace = null)
    {
        _frames.Clear();
        (int full, long bytes, TimeSpan pause) = (GC.CollectionCount(2), GC.GetTotalAllocatedBytes(), GC.GetTotalPauseDuration());
        long last = Stopwatch.GetTimestamp(), start = last;
        SceneTree tree = _view.GetTree();
        trace?.BeginPlace();
        tree.ProcessFrame += Note;
        try { await pass(); }
        finally { tree.ProcessFrame -= Note; }
        if (name == null) return;
        double seconds = Stopwatch.GetElapsedTime(start).TotalSeconds;
        Report(name, string.Create(CultureInfo.InvariantCulture, $" seconds={seconds:F2} alloc_mb_s={(GC.GetTotalAllocatedBytes() - bytes) / 1048576.0 / seconds:F1} " +
            $"gc_full={GC.CollectionCount(2) - full} gc_pause_ms={(GC.GetTotalPauseDuration() - pause).TotalMilliseconds:F0}"));

        void Note()
        {
            long now = Stopwatch.GetTimestamp();
            _frames.Add((Stopwatch.GetElapsedTime(last, now).TotalMilliseconds,
                RenderingServer.ViewportGetMeasuredRenderTimeCpu(_viewport) + RenderingServer.GetFrameSetupTimeCpu(), RenderingServer.ViewportGetMeasuredRenderTimeGpu(_viewport)));
            last = now;
            trace?.EndFrame(name!, _frames.Count, _frames[^1].Frame);
        }
    }

    // The median, the slowest hundredth and the worst: a mean hides the jerks.
    private void Report(string name, string more = "")
    {
        if (_frames.Count == 0) return;
        FrameStatistics frames = FrameStatistics.Of(_frames.Select(each => each.Frame));
        double draw = FrameStatistics.Of(_frames.Select(each => each.Cpu)).Median, gpu = FrameStatistics.Of(_frames.Select(each => each.Gpu)).Median;
        GD.Print(string.Create(CultureInfo.InvariantCulture, $"pace {name} frames={frames.FrameCount} median_ms={frames.Median:F2} p99_ms={frames.Percentile99:F2} " +
            $"worst_ms={frames.Worst:F1} over_33={frames.SlowCount} render_cpu_ms={draw:F2} gpu_ms={gpu:F2} " +
            $"draws={RenderingServer.GetRenderingInfo(RenderingServer.RenderingInfo.TotalDrawCallsInFrame)}{more}"));
    }

    private static void Memory(string name)
    {
        using var process = Process.GetCurrentProcess();
        GD.Print($"pace_memory {name} process_mb={process.WorkingSet64 >> 20} private_mb={process.PrivateMemorySize64 >> 20} managed_mb={GC.GetTotalMemory(false) >> 20} " +
            $"godot_mb={(long)Performance.GetMonitor(Performance.Monitor.MemoryStatic) >> 20} video_mb={RenderingServer.GetRenderingInfo(RenderingServer.RenderingInfo.VideoMemUsed) >> 20}");
    }
}
#endif
