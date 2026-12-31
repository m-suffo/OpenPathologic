using Godot;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Runtime;
using System.Globalization;
using System.Text.Json;

namespace OpenPathologic.Godot;

public sealed partial class RoomView : Node3D
{
    private const string DefaultScene = "cot_eva_danko.isc";
    // ENG-92, our choice: the room where the game starts was too dark, so it stands halfway to the full strength of the data
    // (lamps at 0.5 of it and ambient at 0.65 in every other room).
    private const float FirstRoomLamps = 1.5f, FirstRoomAmbient = 1.25f;
    // What the street takes of the loading picture of a game that starts in a house, and then of each frame there.
    internal const double TownMillisecondsAtStart = 250, TownMillisecondsPerFrame = TownPreparationBudget.MinimumMilliseconds;
    private GameClock _clock = GameClock.NewGame();
    private PlayerSession? _playerSession;
    internal StreetFrameTrace? StreetTrace { get; set; }

    public override void _Process(double delta)
    {
        try
        {
#if IMPORTED_SCENE
            // Only the game as a player starts it is the demo; "room" and "town" go on, and a check asks by itself.
            if (IsDemo) TryEndDemo();
#endif
            AdvanceFrame(delta);
#if IMPORTED_SCENE
            OfferHints(delta);
            _change?.PrepareTown(TownPreparationBudget.Milliseconds(delta));
            // Only live play has music: checks do not run this frame, and the menu and the films pause it or come before it.
            _services?.Music?.Tick(delta, TownPlayer?.GlobalPosition, isQuiet: _playerSession?.IsOver == true);
#endif
        }
        catch (Exception exception)
        {
            GiveUp(exception.Message, 1);
        }
    }

    internal void AdvanceFrame(double realSeconds) => Advance(_clock.FrameDuration(realSeconds));

    private void Advance(TimeSpan duration)
    {
        // ENG-33 D1-F: the player's stats follow every advance of the game clock, including the sleep window's.
        _playerSession?.Advance(duration);
#if IMPORTED_SCENE
        if (_services != null)
        {
            using var scope = StreetTrace?.Measure("advance");
            // RoomScriptServices.Advance also writes the time to the overlay. Only redraw it on minute changes.
            if (_clock.Elapsed.Ticks / TimeSpan.TicksPerMinute != (_clock.Elapsed + duration).Ticks / TimeSpan.TicksPerMinute)
                _services.Advance(duration);
            else
            {
                _worldHost?.Advance(duration);
                _services.Host.Advance(duration);
            }
            return;
        }
#endif
        _clock.Advance(duration);
    }

#if IMPORTED_SCENE
    private static readonly bool IsDemo = OS.GetCmdlineUserArgs() is ["play" or "demo-end-check", ..];
    private ScriptHost? _worldHost;
    private RoomScriptServices? _services;
    private RoomScriptServices? _interactive;
    private bool _useRequested;
    private RoomDialogue? _dialogue;
    private readonly TownCollisions _collisions = new();
    private SceneChange? _change;

    /// <summary>The scene change a used exit door started, if any. Checks await it; play reports its failure itself.</summary>
    internal Task<RoomPlayer>? PendingChange { get; private set; }

    /// <summary>The player in the town once a room exit has completed.</summary>
    internal RoomPlayer? TownPlayer => _change?.TownPlayer;

    internal bool HasOpenWindow => _playerSession?.HasOpenWindow == true;

    internal bool IsGameOver => _playerSession?.IsOver == true;

    /// <summary>The scene change of a game with a world. Checks use it to build the town before going out, as play does.</summary>
    internal SceneChange? Change => _change;
    internal Node3D Active => _change!.Active;
    internal TownCollisions Collisions => _collisions;

    /// <summary>The world's script host, which owns the text table, or null without a world start.</summary>
    internal ScriptHost? WorldHost => _worldHost;

    /// <summary>The dialogue window, shown for whichever room is active.</summary>
    internal RoomDialogue? DialogueUi => _dialogue;

    /// <summary>Whether a door is taking the player to another scene.</summary>
    internal bool IsChangingScene =>
#if IMPORTED_SCENE
        _change?.IsChanging == true;
#else
        false;
#endif

    /// <summary>Starts a scene change to a placement, as a used door does. Checks use it to arrive by teleport.</summary>
    internal Task<RoomPlayer> Enter(PlayerPlacement placement) => PendingChange = _change!.Start(placement);

    /// <summary>Follows a script that moves the player, as a door does.</summary>
    internal void Teleport(PlayerPlacement placement) => _interactive!.EnterExit(placement);

    /// <summary>Ends the demo when it is due and nothing is going on: a talk, a fight, a sequence, a window or a door finish first.
    /// Sleep does not, or it would go on into the empty day.</summary>
    internal bool TryEndDemo()
    {
        if (_services?.World is not { } world || _playerSession is not { IsOver: false } session || !DemoEnd.IsDue(world, _clock.Elapsed) ||
            !session.Sleep.IsSleeping && SaveRefusal() != null) return false;
        session.EndDemo();
        return true;
    }

    internal Task<RoomPlayer> EnterTown()
    {
        // Standalone preview starts at the usual outdoor point without faking the conversation.
        ScenePoint outside = WorldStart.FindLocator(_services!.Home!.Room.OutdoorPoints!, TownBuilder.DoorPoint)
            ?? throw new UnsupportedFormatException("Missing town arrival point.");
        return _change!.Start(new PlayerPlacement(WorldStart.OutdoorScene, outside.Position, outside.Direction));
    }

    private async Task Observe(Task<RoomPlayer> change)
    {
        try { await change; }
        // A house or a town that cannot be built leaves the player where they were, and the game goes on.
        catch (Exception exception) when (_change?.IsChanging == false && exception is PathologicDataException or IOException or KeyNotFoundException or UnauthorizedAccessException)
        {
            _services!.Log($"Blocked entrance: {exception.Message}");
            _playerSession?.Hud.ShowUpdate(BlockedNotice);
        }
        catch (Exception exception)
        {
            GiveUp(exception.Message, 1);
        }
    }

    internal const string BlockedNotice = "That place could not be loaded.";
#endif

    // A game that cannot go on. The player gets the main menu, which says so; a check, or a menu that fails itself, ends the program.
    private void GiveUp(string message, int code)
    {
        SetProcess(false);
        GD.PrintErr(JsonSerializer.Serialize(message));
#if IMPORTED_SCENE
        if (_isPastMenu)
        {
            ReturnToMenu();
            return;
        }
#endif
        GetTree().Quit(code);
    }

    /// <summary>Saves what is on screen, as the original's F12 does, in its own folder beside the settings. The path, or null.</summary>
    internal string? TakeScreenshot()
    {
        string folder = ProjectSettings.GlobalizePath("user://screenshots");
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, $"{DateTime.Now:yyyy-MM-dd HH.mm.ss.fff}.png");
        using Image image = GetViewport().GetTexture().GetImage();
        return image?.SavePng(path) == Error.Ok ? path : null;
    }

    public override void _EnterTree() => GetWindow().WindowInput += CatchScreenshotKey;

    public override void _ExitTree() => GetWindow().WindowInput -= CatchScreenshotKey;

    // Before every node: the menus, the films and the windows keep the keys to themselves.
    private void CatchScreenshotKey(InputEvent @event)
    {
        if (!KeyMap.IsPressed(@event, KeyMap.Screenshot)) return;
        string? path = TakeScreenshot();
        GD.Print($"screenshot={path}");
#if IMPORTED_SCENE
        _playerSession?.Hud.ShowUpdate(path == null ? "The screenshot was not saved." : "Screenshot saved.");
#endif
    }

    public override void _UnhandledInput(InputEvent @event)
    {
#if IMPORTED_SCENE
        if (_playerSession != null && (KeyMap.IsPressed(@event, KeyMap.QuickSave) || KeyMap.IsPressed(@event, KeyMap.QuickLoad)))
        {
            if (KeyMap.IsPressed(@event, KeyMap.QuickSave)) QuickSave();
            else QuickLoad();
            GetViewport().SetInputAsHandled();
            return;
        }
        if (_change?.IsChanging == true || _services?.World?.Quests?.IsWaitingForCamera == true) return;
        if (_dialogue?.Visible == true)
        {
            // The map a dialogue shows is over it.
            if (_playerSession?.Journal?.Visible == true) return;
            if (_dialogue.IsShown && @event is InputEventKey { Pressed: true, Echo: false } key)
                _dialogue.SelectReply(key.PhysicalKeycode);
            return;
        }
        // RoomPlayer uses doors with the same key; static scripted objects are used here (ENG-33 D1-D).
        if (KeyMap.IsPressed(@event, KeyMap.Use) &&
            Input.MouseMode == Input.MouseModeEnum.Captured)
            _useRequested = _interactive != null;
#endif
        if (@event is InputEventKey { PhysicalKeycode: Key.F11, Pressed: true, Echo: false } && DevTools.AreOn && KeyMap.IsFree(Key.F11))
            Advance(TimeSpan.FromHours(1));
    }

#if IMPORTED_SCENE
    public override void _PhysicsProcess(double delta)
    {
        if (_change?.IsChanging == true) return;
        if (TownPlayer is { } player) _collisions.Update(Active, player.Position);
        ShowWindowsOfTalk();
        if (!_useRequested) return;
        _useRequested = false;
        if (Input.MouseMode != Input.MouseModeEnum.Captured) return;
        TalkCamera.Finish(GetTree());
        if (_interactive?.TryUse(GetViewport().GetCamera3D()) == true)
        {
            _dialogue?.Refresh();
            _playerSession?.AfterUse(_interactive.Objects!);
        }
    }
#endif

#if IMPORTED_SCENE
    private bool _hasTalked;

    // A character may ask for a window while talking (Maria, the list of people). It opens when the talk is over, after the map if that shows too.
    private void ShowWindowsOfTalk()
    {
        if (_dialogue?.Visible == true) _hasTalked = true;
        else if (_hasTalked && _playerSession is { HasOpenWindow: false } && _interactive?.Objects is { } room)
        {
            _hasTalked = false;
            _playerSession.AfterUse(room);
        }
    }
#endif

    public override async void _Ready()
    {
        // Scripted checks control their own time, including the exact timestamps across door fades.
        SetProcess(false);
        ResourceReport.Start();
        try
        {
            (string[] args, Transform3D? shotPose) = ShotPose(OS.GetCmdlineUserArgs());
            string scene = DefaultScene;
#if IMPORTED_SCENE
            if (args is ["play" or "room" or "town", ..] && GameSettings.Of(GetTree()) == null)
            {
                GameSettings.Install(GetTree(), card: RenderingServer.GetVideoAdapterType());
                // The node joins the tree at the end of this frame.
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            }
            // The game as a player starts it: the main menu, then the world. "room" with a scene or a time goes straight there.
            if (args is ["play" or "room", var data])
            {
                await ShowMenu(data);
                _isPastMenu = true;
                _loading = await LoadingScreen.Show(this, data);
                args = ["room", data];
            }
#endif
            // Requested opening time; without --time, the new-game start.
            GameClock start = _clock;
            int time = Array.IndexOf(args, "--time");
            if (time >= 2 && args[0] is "room" or "room-check" or "walk-check" or "room-shot")
            {
                if (time + 2 >= args.Length ||
                    !int.TryParse(args[time + 1], NumberStyles.None, CultureInfo.InvariantCulture, out int day) ||
                    !TimeOnly.TryParseExact(args[time + 2], "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out TimeOnly clock))
                    throw new ArgumentException("Expected --time <day> <HH:MM>.");
                start.Set(day, clock);
                args = [.. args[..time], .. args[(time + 3)..]];
            }
            if (args is ["room" or "room-check" or "walk-check", _, "--scene", _] or
                ["room-shot", _, _, "--scene", _])
            {
                scene = args[^1];
                args = args[..^2];
            }
            bool advanceHour = args is ["room-check", _, "--advance-hour"];
            if (advanceHour) args = args[..^1];
            bool isDefault = scene.Equals(DefaultScene, StringComparison.OrdinalIgnoreCase);
            async Task<RoomPlayer> OpenRoom(string directory)
            {
                Transform3D? teleport = null;
                Node3D root = this;
#if IMPORTED_SCENE
                bool interactive = args[0] is "room" or "town" or "exit-check" or "door-round-trip-check" || Checks.ContainsKey(args[0]);
                WorldStart? worldState = null;
                // Scripts start at the new-game time, or earlier when --time asks for it, then advance to --time.
                GameClock begin = start.Elapsed < GameClock.NewGame().Elapsed ? start : GameClock.NewGame();
                GameClock Begin()
                {
                    var clock = new GameClock();
                    clock.Set(begin.Day, begin.TimeOfDay);
                    return clock;
                }
                PlayerPlacement? outdoors = null;
                // The save decides whose world starts.
                SaveGame? loaded = interactive && _loadPath != null ? SaveGame.ReadFrom(_loadPath) : null;
                if (loaded != null) _hero = loaded.Hero;
                // Each new game of a player has its own chances: the weather, the food on the graves, what the dead carry. The checks repeat theirs.
                int seed = loaded?.Seed ?? (args[0] == "room" ? Random.Shared.Next(1, int.MaxValue) : 0);
                if (!Imported.CanPlay(_hero)) throw new UnsupportedFormatException($"A game as {_hero.Key} needs its local import.");
                if (isDefault && Imported.World(_hero) is { } world)
                {
                    (PlayerPlacement placement, _worldHost, worldState) = RoomScriptServices.StartWorld(directory, world, Begin(), Imported.Quests, seed);
                    if (args[0] is "room" or "pace-check" or "notebook-test" && worldState.Quests is { } played) played.KeepsRequests = false;
                    // A game that starts in the street still needs the house, which hosts the scripts (ENG-83).
                    if (placement.Scene == WorldStart.OutdoorScene) outdoors = placement;
                    scene = outdoors != null ? _hero.HomeScene : placement.Scene;
                    isDefault = scene.Equals(DefaultScene, StringComparison.OrdinalIgnoreCase);
                    if (outdoors == null) teleport = RoomGeometry.CameraTransform(new ScenePoint(string.Empty, placement.Position, placement.Direction))
                        ?? throw new UnsupportedFormatException("Invalid player teleport direction.");
                }
                if (interactive)
                {
                    root = new Node3D();
                    AddChild(root);
                    _homeRoot = root;
                }
#endif
                LoadingScreen.Report(0.15);
                var room = RoomBuilder.Build(root, directory, scene);
                LoadingScreen.Report(0.3);
                RoomPlayer player = await Spawn(room, teleport);
                // Check the original mesh count before adding script markers.
                if (isDefault && args[0] == "room-check") RoomSelfCheck.CheckRoom(this);
                if (isDefault) RoomBuilder.Lighten(root, FirstRoomLamps, FirstRoomAmbient);
#if IMPORTED_SCENE
                if (Imported.HomeScript(_hero).Equals(RoomBuilder.SceneScript(directory, scene), StringComparison.OrdinalIgnoreCase))
                {
                    var services = new RoomScriptServices(root, scene, room.Points, _worldHost, directory, Begin(), worldState, this);
                    SceneScript script = Imported.CreateHome(_hero, services.Host, services);
                    services.Log(Imported.HomeScript(_hero));
                    services.Host.Run(script);
                    // The Bachelor's house has its people from the start; the other campaigns place them on entry (ENG-85, ENG-118).
                    if (outdoors != null) script.Enter?.Invoke();
                    // Its script lets time pass before the player takes over. A later --time already includes it.
                    TimeSpan lead = start.Elapsed - begin.Elapsed, delay = worldState?.StartDelay ?? TimeSpan.Zero;
                    services.Advance(lead > delay ? lead : delay);
                    if (advanceHour) services.Advance(TimeSpan.FromHours(1));
                    LoadingScreen.Report(0.4);
                    services.BindObjects(directory, room.Points, Imported.Objects);
                    LoadingScreen.Report(0.5);
                    _services = services;
                    _clock = services.Host.Clock;
                    if (interactive)
                    {
                        if (services.Town == null)
                            throw new UnsupportedFormatException("Regenerate the local world import with both outdoor door scripts.");
                        _interactive = services;
                        _change = new SceneChange(this, directory, services, player, root);
                        if (IsDemo && worldState != null) worldState.TalkInstead = () => DemoEnd.Talk(worldState, _clock.Elapsed);
                        services.Teleported = placement =>
                        {
                            // The door opens onto the end of the demo, not onto the street.
                            if (IsDemo && worldState != null && DemoEnd.IsLeaving(worldState, placement.Scene) && _playerSession is { IsOver: false } session)
                            {
                                session.EndDemo();
                                return;
                            }
                            PendingChange = _change.Start(placement);
                            if (args[0] is "room" or "town") _ = Observe(PendingChange);
                        };
                    }
                    if (services.Objects != null && (interactive || args[0] is "room-check" or "self-check"))
                    {
                        _dialogue = new RoomDialogue(services.Objects.Dialogue, player, directory);
                        AddChild(_dialogue);
                        if (interactive) _playerSession = PlayerSession.Create(this, directory, _clock, Advance, manual: args[0] is not ("room" or "town"), worldState);
                        if (_playerSession?.Hands is { } hands) hands.PickLock = () => services.PickLock(GetViewport().GetCamera3D());
                        LoadingScreen.Report(0.7);
                        // A pending load (F9) is applied to the world this start has just made.
                        if (interactive && _playerSession != null && RoomView.PendingLoad != null) player = await ApplyPendingLoad(player);
                        else
                        {
                            if (interactive && outdoors != null) player = await Enter(outdoors);
                            if (args[0] is "room" or "town") _playerSession?.ShowMorning();
                        }
                    }
                }
                else if (advanceHour) throw new UnsupportedFormatException("No matching scene script to advance.");
#else
                if (advanceHour) throw new UnsupportedFormatException("Import a scene script before advancing the clock.");
#endif
                return player;
            }

            switch (args)
            {
                case ["self-check"]:
                    RoomPlayer testPlayer = await Spawn(RoomSelfCheck.Build(this));
                    await RoomSelfCheck.CheckWalk(testPlayer);
                    RoomSelfCheck.CheckScript(this);
                    await RoomDoorCheck.Run(this);
                    GD.Print("Synthetic room check passed.");
                    break;
#if IMPORTED_SCENE
                case ["town", var directory]:
                    RoomPlayer opened = await OpenRoom(directory);
                    SetProcess(true);
                    // A loaded game is already where it was saved; a new one leaves the house for the town.
                    (_loaded ? opened : await EnterTown()).EnableControls();
                    return;
                case [var name, var directory, .. var options] when Checks.TryGetValue(name, out GameCheck? check):
                    if (await RunCheck(name, check, directory, options, OpenRoom, isDefault)) return;
                    break;
#endif
                case ["fires-check", var directory]:
                    await RoomFiresCheck.Run(this, directory);
                    break;
                case ["room", var directory]:
                    (await OpenRoom(directory)).EnableControls();
#if IMPORTED_SCENE
                    _change?.BeginTown(TownMillisecondsAtStart);
                    CloseMenu();
#endif
                    SetProcess(true);
                    return;
                case ["self-check" or "room-check", var directory]:
                    await OpenRoom(directory);
#if IMPORTED_SCENE
                    if (isDefault && _services?.Objects != null && Imported.Objects.Count != 0)
                        await RoomDoorCheck.CheckRoom(this, _services, GetViewport().GetCamera3D(), _dialogue!,
                            requireDialogue: args[0] == "self-check" || Imported.Objects.ContainsKey("NPC_Danko_Eva.bin") &&
                                _services.Host.Clock.Day == 1);
                    else if (args[0] == "self-check") throw new UnsupportedFormatException("Missing room scripts.");
                    // The last door sound may still be playing when the check ends.
                    if (_services != null)
                    {
                        foreach (SoundPlay sound in _services.SoundPlays)
                            if (IsInstanceValid(sound.Player)) sound.Player.QueueFree();
                        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                    }
#else
                    if (args[0] == "self-check") throw new UnsupportedFormatException("Missing local import.");
#endif
                    break;
#if IMPORTED_SCENE
                case ["door-audit-check", var directory]:
                    await OpenRoom(directory);
                    DoorAuditCheck.Run(directory, _services!);
                    break;
#endif
                case ["exit-check" or "door-round-trip-check", var directory]:
                    await OpenRoom(directory);
#if IMPORTED_SCENE
                    if (!isDefault || _services?.Objects == null || !Imported.Objects.ContainsKey("NPC_Danko_Eva.bin"))
                        throw new UnsupportedFormatException("Missing room scripts.");
                    // One goes out with the town built, the other with a part of it. The rest of the checks build it on the way out.
                    _change!.BeginTown(TownMillisecondsAtStart);
                    while (args[0] == "exit-check" && !_change.IsTownPrepared)
                    {
                        _change.PrepareTown(TownMillisecondsPerFrame);
                        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                    }
                    await SceneChangeCheck.Run(this, _services, GetViewport().GetCamera3D(), _dialogue!);
                    if (args[0] == "door-round-trip-check") await DoorRoundTripCheck.Run(this, _services);
                    break;
#else
                    throw new UnsupportedFormatException("Missing local import.");
#endif
                case ["walk-check", var directory]:
                    RoomPlayer player = await OpenRoom(directory);
                    if (isDefault)
                    {
                        await RoomWalkCheck.Run(player);
                        await RoomWalkCheck.CheckRoomDoor(player, GetChildren().OfType<RoomDoor>().Single());
                    }
                    else await RoomWalkCheck.CheckForward(player);
                    break;
                case ["room-shot", var directory, var output]:
                    string path = ScreenshotPath(output);
                    if (DisplayServer.GetName() == "headless")
                        throw new UnsupportedFormatException("Room screenshots require a graphical display.");
                    await OpenRoom(directory);
                    if (shotPose is { } pose)
                    {
                        // Detach the eye from the player so the body cannot move it.
                        Camera3D camera = GetViewport().GetCamera3D();
                        camera.TopLevel = true;
                        camera.GlobalTransform = pose;
                    }
                    for (int i = 0; i < 3; i++)
                        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                    SaveScreenshot(path);
                    break;
                default:
                    throw new ArgumentException("Use play|room|room-check|fires-check|clock-check|music-check|player-check|exit-check|npc-talk-check|door-round-trip-check|door-audit-check|walk-check <data> or room-shot <data> <output.png> with optional --scene <isc> and --time <day> <HH:MM>, or self-check [<data>]. room-check also accepts --advance-hour. room-shot also takes --eye <x> <y> <z> --yaw <radians> --pitch <radians>.");
            }
            GetTree().Quit();
        }
        catch (Exception exception)
        {
            int code = exception switch
            {
                ArgumentException => 2,
                MalformedDataException => 3,
                UnsupportedFormatException => 4,
                KeyNotFoundException or FileNotFoundException or DirectoryNotFoundException => 5,
                IOException or UnauthorizedAccessException => 6,
                _ => 1
            };
            string message = exception.Message;
            if (exception is PathologicDataException error)
            {
                if (error.ResourcePath != null) message += $" path={error.ResourcePath}";
                if (error.Offset.HasValue) message += $" offset={error.Offset}";
            }
            GiveUp(message, code);
        }
    }

    // ENG-31b: compare renders with reference captures from a fitted eye. Godot global
    // metres and radians, applied as GlobalRotation (pitch, yaw, 0) after the room spawns.
    private static (string[] Args, Transform3D? Pose) ShotPose(string[] args)
    {
        int eye = Array.IndexOf(args, "--eye");
        if (eye < 0 || args[0] != "room-shot") return (args, null);
        if (eye + 7 >= args.Length || args[eye + 4] != "--yaw" || args[eye + 6] != "--pitch")
            throw new ArgumentException("Expected --eye <x> <y> <z> --yaw <radians> --pitch <radians>.");
        var basis = Basis.FromEuler(new Vector3(Value(7), Value(5), 0));
        return ([.. args[..eye], .. args[(eye + 8)..]], new Transform3D(basis, new Vector3(Value(1), Value(2), Value(3))));

        float Value(int offset) =>
            float.TryParse(args[eye + offset], NumberStyles.Float, CultureInfo.InvariantCulture, out float value) &&
            float.IsFinite(value) ? value : throw new ArgumentException("Expected finite camera coordinates.");
    }

    private async Task<RoomPlayer> Spawn((IReadOnlyList<ScenePoint> Points, Aabb Bounds) room, Transform3D? teleport = null)
    {
        // Query the physics space only once the static bodies have entered it.
        await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
        return RoomPlayer.Spawn(this, room.Points, room.Bounds, teleport);
    }

    // Godot changes the working directory to the project. Interpret relative
    // screenshot arguments from the repository root and never overwrite files.
    private static string ScreenshotPath(string output)
    {
        string root = Path.GetFullPath(Path.Combine(ProjectSettings.GlobalizePath("res://"), "..", ".."));
        string path = Path.GetFullPath(output, root);
        string relative = Path.GetRelativePath(root, path);
        if (!relative.StartsWith("output" + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
            !path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || relative.Contains(':'))
            throw new ArgumentException("Choose a PNG path under output/.");
        string directory = root;
        foreach (string part in Path.GetDirectoryName(relative)!.Split(Path.DirectorySeparatorChar))
        {
            directory = Path.Combine(directory, part);
            if (Directory.Exists(directory) && (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                throw new ArgumentException("Linked output directories are unsupported.");
        }
        return path;
    }

    private void SaveScreenshot(string path)
    {
        using Image image = GetViewport().GetTexture().GetImage();
        if (image == null || image.IsEmpty())
            throw new UnsupportedFormatException("The renderer returned no image.");
        byte[] png = image.SavePngToBuffer();
        if (png.Length == 0) throw new IOException("Could not encode the screenshot.");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var file = new FileStream(path, FileMode.CreateNew, System.IO.FileAccess.Write);
        file.Write(png);
        GD.Print($"Saved PNG {image.GetWidth()}x{image.GetHeight()}.");
    }
}
