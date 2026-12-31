#if IMPORTED_SCENE
using Godot;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Runtime;

namespace OpenPathologic.Godot;

// A detached subtree neither draws nor collides. Keep Eva's live scene script and the town's
// quest actors, including the trigger history. Release other interiors on return.
internal sealed class SceneChange
{
    private const double FadeSeconds = 0.25;
    private readonly RoomView _view;
    private readonly string _directory;
    private readonly RoomScriptServices _services;
    private readonly RoomPlayer _player;
    private readonly Node3D _home;
    private readonly float _indoorFar;
    internal RoomPlayer? TownPlayer => IsTown ? _player : null;
    private Node3D? _town;
    private GradualTown? _building;
    private Task<TownPlan>? _plan;
    private Task<TownAmbience.Prepared>? _ambience;
    // The town is whole, with its people: the player has been there.
    private bool _isTownReady;
    // The scene the player is in and its own script, while that is running.
    private (string Scene, string Script)? _visited;

    internal Node3D Active { get; private set; }
    internal bool IsTown => Active == _town;
    internal bool IsChanging { get; private set; }
    /// <summary>For the test for other computers (ENG-144): told how long each part of the first way out took, as soon as it is known.
    /// The last one, <c>people</c>, ends the work of that frame.</summary>
    internal Action<string, double>? TownLoadPhase { get; set; }
    /// <summary>What the town gave the graphics card, once it is whole (<see cref="TownMeshes.Uploaded"/>).</summary>
    internal string TownUploaded { get; private set; } = "";

    internal SceneChange(RoomView view, string directory, RoomScriptServices services, RoomPlayer player, Node3D home)
    {
        _view = view;
        _directory = directory;
        _services = services;
        _player = player;
        _indoorFar = view.GetViewport().GetCamera3D().Far;
        _home = Active = home;
        view.TreeExiting += () =>
        {
            // Finish archive reads before releasing the departing game. Failures surface at first use.
            Task.WhenAll(_plan ?? Task.CompletedTask, _ambience ?? Task.CompletedTask)
                .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing).GetAwaiter().GetResult();
            _plan = null;
            _ambience = null;
            _building?.Dispose();
            if (_home != Active) _home.Free();
            if (_town != Active) _town?.Free();
        };
    }

    /// <summary>Takes the player to a placement. A house, or the town the first time, is built behind the loading picture. When it cannot be
    /// built, the player stays where they were, the task fails and <see cref="IsChanging"/> is false again; after any other failure it stays true.</summary>
    internal Task<RoomPlayer> Start(PlayerPlacement placement)
    {
        if (IsChanging) throw new InvalidOperationException("Scene change already in progress.");
        Transform3D target = RoomGeometry.CameraTransform(new ScenePoint(string.Empty, placement.Position, placement.Direction))
            ?? throw new UnsupportedFormatException("Invalid door arrival direction.");
        return Switch(placement.Scene, target);
    }

    /// <summary>Begins the town behind the loading picture of the start of a game. <see cref="PrepareTown"/> goes on with it.</summary>
    internal void BeginTown(double milliseconds)
    {
        if (IsTown || _isTownReady) return;
        TryBuild(() => StartTown(milliseconds));
    }

    private void StartTown(double milliseconds)
    {
        bool hasRoom = HasRoomForStreets();
        var hero = _services.World?.Hero ?? Protagonist.Bachelor;
        if (hasRoom) ReadAmbience();
        if (_services.World?.Quests is { } quests)
        {
            IReadOnlyList<ScenePoint> points = quests.OutdoorPoints;
            _plan ??= Task.Run(() => QuestActors.ReadPlan(_directory, hero, points));
        }
        IEnumerable<string>? people = _services.World?.Regions.Values.SelectMany(region => region).Where(spawn => !spawn.ByType && spawn.Count > 0)
            .Select(spawn => spawn.Name);
        Building(hasRoom && people != null ? people.Append(NightAnimal).Concat(PlanBodies()) : null).Begin(milliseconds);
    }

    private void ReadAmbience()
    {
        var hero = _services.World?.Hero ?? Protagonist.Bachelor;
        bool weather = WorldStart.WeatherOf(_services.Town!.Room) != null;
        _ambience ??= Task.Run(() => TownAmbience.Read(_directory, hero, weather));
    }

    // The table of the regions only asks for it once it is night.
    private const string NightAnimal = "pers_dog";

    // Enumerated when GradualTown reaches the bodies. If the plan is late, Show builds its figures as usual.
    private IEnumerable<string> PlanBodies()
    {
        if (_plan is { IsCompletedSuccessfully: true } plan)
            foreach (var actor in plan.Result.Actors) yield return actor.Name;
    }

    // The bodies take about 50 MB ahead of time. A computer with little memory prepares each part when it is needed.
    private const long LeastMemoryForStreets = 12L << 30;

    private static bool HasRoomForStreets()
    {
        using var memory = OS.GetMemoryInfo();
        return memory["physical"].AsInt64() >= LeastMemoryForStreets;
    }

    /// <summary>Builds some of the town, for about this long, while the player is in a house: the first way out then waits less.</summary>
    internal void PrepareTown(double milliseconds)
    {
        if (!IsChanging && !IsTown && _building is { } building) TryBuild(() => building.Advance(milliseconds));
    }

    // The player is in a house and has not asked for the town: damaged files must not stop the game there. The way out tries again and says so.
    private void TryBuild(Action build)
    {
        try { build(); }
        catch (Exception error) when (error is PathologicDataException or IOException or KeyNotFoundException or UnauthorizedAccessException)
        {
            GD.PrintErr($"The town could not be prepared: {error.Message}");
            ForgetTown();
        }
    }

    // Lets go of a town that could not be finished, so that the next way out starts it again.
    private void ForgetTown()
    {
        _building?.Dispose();
        _building = null;
        Task.WhenAll(_plan ?? Task.CompletedTask, _ambience ?? Task.CompletedTask)
            .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing).GetAwaiter().GetResult();
        _plan = null;
        _ambience = null;
        _view.Collisions.Clear();
        _town?.Free();
        _town = null;
    }

    // Builds what is missing of the town and waits for all that is read for it, while the place the player is in is still whole.
    private void FinishTown()
    {
        double start = LoadingScreen.Done;
        (double fileSeconds, double meshSeconds, double skySeconds) = Building().Finish(part => LoadingScreen.Report(Mathf.Lerp(start, 0.9, part)));
        TownUploaded = _building!.Uploaded;
        TownLoadPhase?.Invoke("files", fileSeconds);
        TownLoadPhase?.Invoke("meshes", meshSeconds);
        TownLoadPhase?.Invoke("world", skySeconds);
        _plan?.GetAwaiter().GetResult();
        _ambience?.GetAwaiter().GetResult();
    }

    /// <summary>Whether <see cref="PrepareTown"/> has nothing left to do.</summary>
    internal bool IsTownPrepared => _isTownReady || _building?.IsPrepared == true;

    private GradualTown Building(IEnumerable<string>? streetActors = null) =>
        _building ??= new GradualTown(_town ??= new Node3D(), _directory, rainyDawn: false, _view.Collisions, entrances: _services.Town!.Room, streetActors: streetActors);

    private (Node3D Place, RoomScriptServices.Bindings Bindings) Prepare(string scene)
    {
        if (scene == WorldStart.OutdoorScene) return (_town ??= new Node3D(), _services.Town!);
        if (IsHome(scene)) return (_home, _services.Home!);
        var interior = new Node3D();
        try
        {
            return (interior, BuildInterior(_view, interior, _directory, scene, _services, _player));
        }
        catch
        {
            interior.Free();
            throw;
        }
    }

    private bool IsHome(string scene) => scene.Equals(_services.Self, StringComparison.OrdinalIgnoreCase);

    internal static RoomScriptServices.Bindings BuildInterior(RoomView view, Node3D interior, string directory,
        string scene, RoomScriptServices services, RoomPlayer player)
    {
        var room = RoomBuilder.Build(interior, directory, scene);
        LoadingScreen.Report(0.5);
        var bindings = services.BindExits(scene, room.Points, Imported.Objects);
        if (bindings.Triggers.Count != 0)
            interior.AddChild(new PlayerTriggers(view, services, bindings, player));
        string? script = RoomBuilder.SceneScript(directory, scene);
        if (script != null && !Imported.Quests.ContainsKey(script)) script = null;
        if (script != null) services.World?.Quests?.OpenScene(scene, script);
        RoomNpc.Bind(view, interior, directory, scene, services, bindings, player);
        if (services.World?.Quests is { } quests && (script != null || quests.Actors.Any(actor => !actor.IsRemoved &&
            actor.Scene.Equals(scene, StringComparison.OrdinalIgnoreCase))))
            QuestActors.Show(interior, directory, quests, player, scene, bindings.Room.Dialogue,
                (actor, figure) => RoomNpc.BindPlaced(directory, services, bindings, actor, figure));
        LoadingScreen.Report(0.9);
        return bindings with { SceneScript = script };
    }

    private async Task<RoomPlayer> Switch(string scene, Transform3D target)
    {
        IsChanging = true;
        TalkCamera.Finish(_view.GetTree());
        bool controlled = _player.IsPhysicsProcessing();
        _player.SetPhysicsProcess(false);
        _player.SetProcessUnhandledInput(false);
        Active.ProcessMode = Node.ProcessModeEnum.Disabled;
        var fade = new ColorRect { Color = new Color(0, 0, 0, 0), MouseFilter = Control.MouseFilterEnum.Ignore };
        fade.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        var layer = new CanvasLayer { Layer = 100 };
        layer.AddChild(fade);
        _view.AddChild(layer);
        // The sounds of the street are read while the town is finished, where they were not read before.
        bool hadAmbience = _ambience?.IsCompletedSuccessfully == true;
        if (scene == WorldStart.OutdoorScene && !_isTownReady) ReadAmbience();
        await Fade(_view, fade, 1);
        // The town is finished once, on the first way out. A house is built on every visit.
        // Once prepared it is so short that the picture would only blink.
        // Without its sounds read ahead (little memory) it is not short.
        bool isBuilt = scene == WorldStart.OutdoorScene ? _isTownReady || (IsTownPrepared && hadAmbience) : IsHome(scene);
        LoadingScreen? loading = isBuilt ? null : await LoadingScreen.Show(_view, _directory);
        Node3D destination;
        RoomScriptServices.Bindings bindings;
        var timer = System.Diagnostics.Stopwatch.StartNew();
        bool isFirstTown = scene == WorldStart.OutdoorScene && !_isTownReady;
        try
        {
            (destination, bindings) = Prepare(scene);
            if (isFirstTown) FinishTown();
        }
        catch
        {
            if (isFirstTown) ForgetTown();
            // Nothing of the place the player was in has been touched yet.
            loading?.QueueFree();
            Active.ProcessMode = Node.ProcessModeEnum.Inherit;
            await Fade(_view, fade, 0);
            layer.QueueFree();
            if (controlled) _player.EnableControls();
            IsChanging = false;
            throw;
        }

        if (_visited is { } left) _services.World?.Quests?.VisitScene(left.Scene, left.Script, isEntering: false);
        _visited = null;
        _view.RemoveChild(Active);
        if (Active != _town && Active != _home) Active.Free();
        Active = destination;
        long builtMilliseconds = timer.ElapsedMilliseconds;
        _view.AddChild(Active);
        // Fights, sight and the people of the street ask which scene the player is in. Eva's house has no interior events of its own.
        if (_services.World is { } world) world.PlayerScene = IsTown ? WorldStart.OutdoorScene : bindings.Room.Scene;
        // Most houses have nobody of the quests to move the world on: whoever waits for the player to be gone leaves now.
        if (!IsTown) _services.World?.Quests?.Advance(0);
        _player.Position = target.Origin;
        if (IsTown)
        {
            if (!_isTownReady)
            {
                if (_services.World?.Quests is { } quests)
                    QuestActors.Show(Active, _directory, quests, _player, roomDialogue: bindings.Room.Dialogue, plan: _plan?.GetAwaiter().GetResult(),
                        models: _building!.TakeStreetModels(), arrival: target.Origin);
                // Without quests the models stay with the building, which releases them.
                _building!.Dispose();
                _building = null;
                LoadingScreen.Report(0.95);
                Active.AddChild(new PlayerTriggers(_view, _services, bindings, _player));
                TownAmbience.Attach(Active, _directory, _player, _services.Host.Clock, _services.World?.Hero, _ambience?.GetAwaiter().GetResult());
                _ambience = null;
                _plan = null;
                _isTownReady = true;
                GD.Print($"first_town_build_ms={timer.ElapsedMilliseconds} streets_ms={builtMilliseconds}");
            }
            _view.Collisions.Update(Active, target.Origin);
            TownLoadPhase?.Invoke("people", (timer.ElapsedMilliseconds - builtMilliseconds) / 1000.0);
            TownLoadPhase = null;
        }
        _services.Activate(bindings);
        _view.DialogueUi?.Attach(bindings.Room.Dialogue);
        _player.Velocity = Vector3.Zero;
        Vector3 angles = target.Basis.GetEuler();
        _player.Rotation = Vector3.Up * angles.Y;
        Camera3D camera = _view.GetViewport().GetCamera3D();
        camera.Rotation = Vector3.Right * angles.X;
        camera.Far = IsTown ? TownEnvironment.DrawMeters : _indoorFar;
        Active.ProcessMode = Node.ProcessModeEnum.Inherit;
        await _view.ToSignal(_view.GetTree(), SceneTree.SignalName.PhysicsFrame);
        loading?.QueueFree();
        if (bindings.SceneScript is { } script && _services.World?.Quests is { } visited)
        {
            // Before the light comes back: a script may start with a camera sequence, which gives the controls back at its end.
            if (controlled) _player.EnableControls();
            controlled = false;
            _visited = (bindings.Room.Scene, script);
            visited.VisitScene(bindings.Room.Scene, script, isEntering: true);
            if (visited.IsWaitingForCamera) Active.GetChildren().OfType<QuestActors>().Single().StartCamera();
        }
        await Fade(_view, fade, 0);
        layer.QueueFree();
        if (controlled) _player.EnableControls();
        IsChanging = false;
        _services.Log($"Arrived {bindings.Room.Scene} player={_player.Position}");
        return _player;
    }

    private static async Task Fade(Node view, ColorRect fade, float alpha)
    {
        Tween tween = view.CreateTween();
        tween.TweenProperty(fade, "color:a", alpha, FadeSeconds);
        await view.ToSignal(tween, Tween.SignalName.Finished);
    }
}
#endif
