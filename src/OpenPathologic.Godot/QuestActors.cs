using Godot;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Meshes;
using OpenPathologic.Formats.Motion;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Formats.Vfs;
using OpenPathologic.Runtime;
using System.Text;
using System.Text.Json;
using Position = System.Numerics.Vector3;

namespace OpenPathologic.Godot;

// One projection of the shared quest world per scene. The town stays resident across visits.
internal sealed partial class QuestActors : Node3D
{
    internal const uint ConversationLayer = 16;
    internal static readonly StringName HandleMeta = "quest_actor_handle";
    internal static readonly StringName Group = nameof(QuestActors);
    private readonly List<(QuestActor Actor, OmniLight3D Light, Color Base)> _lights = [];
    private bool _useRequested;
    private readonly QuestWorld _quests;
    private readonly string _directory;
    private readonly RoomPlayer _player;
    private readonly Dictionary<int, Node3D> _nodes = [];
    private readonly Dictionary<int, QuestWalk> _walkers = [];
    // People of the street too far to be seen on arrival. They get their figures in the next frames, one each (ENG-156).
    private readonly List<QuestActor> _waiting = [];
    internal Dictionary<int, MeshInstance3D> Bodies { get; } = [];
    private bool _checkCorpseCollision;
    private readonly string _scene;
    private readonly SceneNavigation? _navigation;
    // Only in the street, and only while it is in the tree.
    private StreetFloor? _floor;
    internal StreetFrameTrace? StreetTrace { get; set; }
    private TimeSpan _lastTick;
    private Dialogue? _roomDialogue;
    // Gives a character placed by the interior's own script to the room, which runs its script (ENG-77).
    private Action<QuestActor, MeshInstance3D>? _bindRoomCharacter;
    private RoomDialogue? _panel;
    private readonly Dictionary<int, TriggerArea> _areas = [];
    private readonly Dictionary<int, (RootMotion Track, Vector3 Standing)> _roots = [];
    private readonly HashSet<int> _entered = [];
    private readonly List<string> _notes = [];
    // The bodies of the people shown so far, by geometry, for the next ones.
    private readonly Dictionary<string, CharacterModel> _models;

    internal Cutscene? Playback { get; private set; }
    internal Camera3D? BurnCamera { get; private set; }
    private CameraMotion? _burnMotion;
    private Camera3D? _previousCamera;
    private CanvasLayer? _burnTint;
    private double _burnSeconds;
    private int _burnKey;
    private bool _walk;
    private bool _look;
    private bool _skipBurn;

    private QuestActors(QuestWorld quests, string directory, RoomPlayer player, string scene, SceneNavigation? navigation,
        Dictionary<string, CharacterModel>? models)
    {
        _quests = quests;
        _directory = directory;
        _player = player;
        _scene = scene;
        _navigation = navigation;
        _models = models ?? new(StringComparer.OrdinalIgnoreCase);
        Name = nameof(QuestActors);
    }

    /// <summary>Nodes created for drawn actors, by actor handle. Asking for them places at once whoever still waits.</summary>
    internal IReadOnlyDictionary<int, Node3D> Nodes
    {
        get
        {
            PlaceWaiting(float.PositiveInfinity);
            return _nodes;
        }
    }

    /// <summary>Unconditional quest triggers by actor handle.</summary>
    internal IReadOnlyDictionary<int, TriggerArea> Areas => _areas;

    /// <summary>Timed town trigger. Entering it before the morning event does not consume it.</summary>
    internal (int Handle, TriggerArea Area)? BurnArea { get; private set; }
    private bool _insideBurn;

    /// <summary>Handles of the areas the player has entered, in the order they were entered.</summary>
    internal IReadOnlySet<int> Entered => _entered;

    /// <summary>One line per actor that was not drawn, with the reason.</summary>
    internal IReadOnlyList<string> Notes => _notes;

    private static SceneNavigation? ReadNavigation(string directory, string scene)
    {
        using var scenes = VfsArchive.Open(Path.Combine(directory, "Scenes.vfs"), useCp1251: true);
        return SceneNavigation.Read(scenes, scene);
    }

    /// <summary>What <see cref="Show"/> needs to know of the streets, for reading it before.</summary>
    internal static TownPlan ReadPlan(string directory, Protagonist hero, IReadOnlyList<ScenePoint> points) => TownPlan.Read(directory, hero, points,
#if IMPORTED_SCENE
        Imported.Quests.ContainsKey);
#else
        _ => false);
#endif

    /// <summary>Adds the node under <paramref name="parent"/>, shows the actors added so far and follows later ones. The street reads its
    /// <paramref name="plan"/> when it is not given. With an <paramref name="arrival"/>, the people far from it come in the next frames.</summary>
    internal static QuestActors Show(Node3D parent, string directory, QuestWorld quests, RoomPlayer player,
        string scene = WorldStart.OutdoorScene, Dialogue? roomDialogue = null, Action<QuestActor, MeshInstance3D>? bindRoomCharacter = null,
        TownPlan? plan = null, Dictionary<string, CharacterModel>? models = null, Vector3? arrival = null)
    {
        if (scene == WorldStart.OutdoorScene) plan ??= ReadPlan(directory, quests.World.Hero, quests.OutdoorPoints);
        if (scene == WorldStart.OutdoorScene) RoomScriptServices.BindTownCharacters(parent, directory, quests.World.Hero.Town);
#if IMPORTED_SCENE
        // Street corpses, tutorial masks and the fire lights in the referenced base scene. Added once per world.
        if (plan != null)
        {
            quests.AddSceneActors(plan.Actors);
            quests.BindCitizens(plan.Citizens);
        }
        else if (scene.Equals("r2_house_2_02_d1q04.isc", StringComparison.OrdinalIgnoreCase) && quests.Host.Clock.Day == 1)
        {
            using var scenes = VfsArchive.Open(Path.Combine(directory, "Scenes.vfs"), useCp1251: true);
            using var actors = VfsArchive.Open(Path.Combine(directory, "Actors.vfs"), useCp1251: true);
            using var scripts = VfsArchive.Open(Path.Combine(directory, "Scripts.vfs"), useCp1251: true);
            quests.AddSceneActors(SceneQuestActorReader.Dobermans(scenes, actors, scripts, scene)
                .Where(a => Imported.Quests.ContainsKey(a.Script)), scene);
        }
#endif
        var shown = new QuestActors(quests, directory, player, scene, plan != null ? plan.Navigation : ReadNavigation(directory, scene), models)
        { _roomDialogue = roomDialogue, _bindRoomCharacter = bindRoomCharacter };
        parent.AddChild(shown);
        shown.AddToGroup(nameof(QuestActors));
#if IMPORTED_SCENE
        // ENG-41a: the town's street citizens (the world's region table) are placed around the player from the district map.
        if (plan?.Streets != null && quests.Streets == null)
        {
            quests.Navigation = plan.Navigation;
            quests.Streets = plan.Streets;
        }
        if (scene == WorldStart.OutdoorScene)
        {
            shown.TreeEntered += () => quests.TownShown = true;
            shown.TreeExiting += () => quests.TownShown = false;
            quests.TownShown = true;
        }
#endif
        if (scene == WorldStart.OutdoorScene)
        {
            // Adopt the existing sources, including every member of a type-2 group. Creating a second
            // light at each position would leave the original static light shining underneath.
            var fires = quests.Actors.Where(a => a.Scene == scene && a.ScriptName == "light_fire.bin")
                .ToDictionary(a => a.Name, StringComparer.OrdinalIgnoreCase);
            foreach (Node3D group in parent.GetNode<Node3D>("TownLights").GetChildren().OfType<Node3D>())
            {
                if (!group.HasMeta(RoomBuilder.ActorMeta) ||
                    !fires.TryGetValue(group.GetMeta(RoomBuilder.ActorMeta).AsString(), out QuestActor? fire)) continue;
                if (fire.IsRemoved) group.QueueFree();
                else
                {
                    group.Reparent(shown);
                    shown._nodes.Add(fire.Handle, group);
                    foreach (OmniLight3D source in group.GetChildren().OfType<OmniLight3D>())
                        shown.KeepLight(fire, source);
                }
            }

            // TownBuilder's static meshes are unlabelled. Require a unique
            // bounds match, including on a return to town after a save with removed bodies.
            var meshes = parent.GetChildren().OfType<MeshInstance3D>().ToArray();
            foreach (QuestActor actor in quests.Actors.Where(a => a.IsStreetBody))
            {
                Vector3 center = RoomGeometry.PositionMeters(actor.Position!.Value);
                var matches = meshes.Where(m => (m.Transform * m.GetAabb()).GetCenter().DistanceTo(center) < 0.1f).ToArray();
                if (matches.Length != 1) shown.Note(actor, "no unique corpse mesh at bounds centre");
                else
                {
                    shown.Bodies.Add(actor.Handle, matches[0]);
                    matches[0].Visible = !actor.IsRemoved;
                }
            }
            if (shown.Bodies.Count != 0) shown._checkCorpseCollision = true;
            parent.ChildEnteredTree += shown.TownChildEntered;
        }
        if (scene == WorldStart.OutdoorScene)
        {
            // A scene actor whose script the import has (the tutorial masks at Eva's gate) is placed below as a quest actor, so
            // the unscripted model TownBuilder drew for the same declaration would stand next to it for ever.
            var declared = quests.Actors.Where(a => a.Kind == QuestActorKind.Placed && a.Scene == scene && a.ScriptName != null)
                .Select(a => a.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (MeshInstance3D drawn in parent.GetChildren().OfType<MeshInstance3D>().ToArray())
            {
                if (drawn.HasMeta(RoomBuilder.ActorMeta) && CharacterAnimation.Player(drawn) != null &&
                    declared.Contains(drawn.GetMeta(RoomBuilder.ActorMeta).AsString())) drawn.Free();
            }
        }
        QuestActor[] all = [.. quests.Actors.Where(actor => !actor.IsRemoved && !shown._nodes.ContainsKey(actor.Handle))];
        // The first of each kind reads its body, which takes the longest: those come while the picture still fades in.
        if (arrival is { } eye)
            shown._waiting.AddRange(shown.FarPeople(all, eye).GroupBy(actor => actor.Name, StringComparer.OrdinalIgnoreCase)
                .SelectMany(kind => kind.Select((actor, i) => (Actor: actor, IsFirst: i == 0))).OrderBy(each => !each.IsFirst).Select(each => each.Actor));
        foreach (QuestActor actor in all.Except(shown._waiting)) shown.Place(actor);
        quests.ActorAdded += shown.Place;
        quests.ActorRemoved += shown.Unplace;
        return shown;
    }

    public override void _EnterTree()
    {
        _lastTick = _quests.Host.Clock.Elapsed;
        _quests.CanSeePlayer = SeesPlayer;
        if (_scene == WorldStart.OutdoorScene)
        {
            _floor = new StreetFloor(GetParent<Node3D>());
            // While the picture is dark, and not when the first passer-by comes.
            _floor.Prepare();
            return;
        }
        _quests.HouseNavigation = _navigation;
    }

    private bool SeesPlayer(QuestActor actor)
    {
        if (!_nodes.TryGetValue(actor.Handle, out var model) || !model.IsVisibleInTree()) return false;
        Vector3 eye = model.GlobalPosition + Vector3.Up * 1.5f;
        Vector3 target = _player.GlobalPosition + Vector3.Up * 1.5f;
        if ((target - eye).Dot(-model.GlobalBasis.Z) <= 0) return false;
        using var ray = PhysicsRayQueryParameters3D.Create(eye, target, RoomGeometry.SolidLayers);
        using var wall = GetWorld3D().DirectSpaceState.IntersectRay(ray);
        return wall.Count == 0;
    }

    public override void _ExitTree()
    {
        if (_quests.CanSeePlayer == SeesPlayer) _quests.CanSeePlayer = null;
        _floor = null;
        // The detached town still receives placements from indoor conversations.
        if (_scene == WorldStart.OutdoorScene) return;
        if (_quests.HouseNavigation == _navigation) _quests.HouseNavigation = null;
        _quests.LeaveHouse(_scene);
        _quests.ActorAdded -= Place;
        _quests.ActorRemoved -= Unplace;
        foreach (QuestWalk walker in _walkers.Values) walker.Actor.Animation.Requested = null;
    }

    // World scripts can run before the first outdoor scene exists. Resolve the exact
    // actor on first use, never a handle from another world or a same-named model.
    internal static void Bind(QuestNatives natives)
    {
        // Ordinary characters bind at placement. Until then use the scheduler's timed
        // animation wait, so Entry cannot probe a missing model and cache zero clips.
        if (natives.Actor.Kind != QuestActorKind.Scripted || natives.Actor.Scene != WorldStart.OutdoorScene) return;
        natives.Animation.Requested = (name, args, resume) =>
        {
            QuestActor actor = natives.Actor;
            var tree = (SceneTree)Engine.GetMainLoop();
            foreach (QuestActors shown in tree.GetNodesInGroup(nameof(QuestActors)).OfType<QuestActors>())
            {
                if (shown._quests.Get(actor.Handle) != actor || !shown._nodes.TryGetValue(actor.Handle, out Node3D? node) ||
                    CharacterAnimation.Player(node) == null) continue;
                CharacterAnimation.Bind(natives.Animation, actor.Name, node);
                natives.Animation.Requested!(name, args, resume);
                return;
            }
            resume?.Invoke();
        };
    }

    internal static bool PlayRecord(Node3D node, QuestActor actor)
    {
        if (!actor.IsAnimationRequested || CharacterAnimation.Player(node) is not { } player || !player.HasAnimation(CharacterAnimation.Record)) return false;
        bool played = CharacterAnimation.Play(player, CharacterAnimation.Group, CharacterAnimation.Record);
        GD.Print($"script_animation actor={JsonSerializer.Serialize(actor.Name)} group=all clip=record played={played}");
        return played;
    }

    // Space, or A and X on the gamepad.
    private static bool IsSkip(InputEvent input) => input is InputEventKey { PhysicalKeycode: Key.Space, Pressed: true, Echo: false } ||
        input is InputEventAction && (KeyMap.IsPressed(input, KeyMap.Use) || KeyMap.IsPressed(input, KeyMap.Jump));

    public override void _UnhandledInput(InputEvent @event)
    {
        if (BurnCamera != null)
        {
            if (_quests.CameraKey == "space" && IsSkip(@event))
            {
                _skipBurn = true;
                GetViewport().SetInputAsHandled();
            }
            return;
        }
        if (Playback == null && !_quests.Dialogue.IsOpen && Input.MouseMode == Input.MouseModeEnum.Captured &&
            KeyMap.IsPressed(@event, KeyMap.Use))
            _useRequested = true;
        if (Playback != null && _quests.CameraKey == "space" &&
            IsSkip(@event))
        {
            Playback.Skip();
            GetViewport().SetInputAsHandled();
        }
    }

    // TownCollisions streams a separate, unnamed solid under a new town child. Check after
    // its shape has been added, including on re-entry and when loading a post-midnight save.
    private void TownChildEntered(Node child)
    {
        _checkCorpseCollision = true;
        _floor?.Add(child);
    }

    /// <summary>The floor under a person of this scene, as <see cref="RoomCharacter.FloorUnder"/> finds it.</summary>
    internal float? FloorUnder(Node3D figure, Vector3 origin, float maxDrop = RoomCharacter.MaxDrop) => _floor != null ?
        _floor.Under(figure, origin, maxDrop) : RoomCharacter.FloorUnder(GetParent<Node3D>(), figure, origin, maxDrop);

    private void RemoveCorpseCollision()
    {
        _checkCorpseCollision = false;
        using var query = new PhysicsShapeQueryParameters3D
        {
            Shape = new SphereShape3D { Radius = 0.25f },
            CollisionMask = RoomGeometry.ObjectLayer
        };
        foreach (MeshInstance3D mesh in Bodies.Values)
        {
            Aabb box = mesh.Transform * mesh.GetAabb();
            query.Transform = new Transform3D(Basis.Identity, box.GetCenter());
            foreach (var hit in GetWorld3D().DirectSpaceState.IntersectShape(query))
            {
                if (hit["collider"].AsGodotObject() is not StaticBody3D body || body.GetParent().GetParent() != GetParent() ||
                    body.GetChild<CollisionShape3D>(0).Shape is not ConcavePolygonShape3D shape) continue;
                Vector3[] faces = shape.GetFaces();
                var bounds = new Aabb(faces[0], Vector3.Zero);
                foreach (Vector3 point in faces) bounds = bounds.Expand(point);
                // Both original hulls extend less than 1 mm beyond their render mesh on each side.
                if (bounds.Position.DistanceTo(box.Position) < 0.002f && bounds.End.DistanceTo(box.End) < 0.002f)
                    body.Free();
            }
        }
    }

    public override void _PhysicsProcess(double delta)
    {
        if (!IsInstanceValid(_player)) return;
        PlaceWaiting(NearMeters);
        if (_checkCorpseCollision) RemoveCorpseCollision();
        if (BurnCamera != null)
        {
            AdvanceBurn(delta);
            return;
        }
        if (_panel is { Visible: false } && _roomDialogue != null)
        {
            _panel.Attach(_roomDialogue);
            _panel = null;
        }
        // Scene units: Godot metres times 100, with Z reflected.
        var feet = new Position(_player.GlobalPosition.X * 100, _player.GlobalPosition.Y * 100, -_player.GlobalPosition.Z * 100);
        _quests.PlayerPosition = feet;
        _quests.IsInView = InView;
        _quests.IsPlaceInView = InView;
        try
        {
            Tick();
            if (_quests.Movie != null) ShowMovie();
            if (_quests.Combat.IsPlayerDead)
            {
                _player.ProcessMode = ProcessModeEnum.Disabled;
                Input.MouseMode = Input.MouseModeEnum.Visible;
                return;
            }
            if (_useRequested)
            {
                _useRequested = false;
#if IMPORTED_SCENE
                // A window opened since the key: a trade over it would forget whom the first one stopped.
                if (GetParent().GetParent() is RoomView { HasOpenWindow: true }) return;
#endif
                TalkCamera.Finish(GetTree());
#if IMPORTED_SCENE
                if (Playback == null && _player.IsPhysicsProcessing() &&
                    GetParent().GetParent() is RoomView { DialogueUi: { Visible: false } panel })
                    TryUse(panel);
#endif
            }
        }
        catch (UnsupportedFormatException error)
        {
            GD.Print($"quest_actor_scripts_stopped reason={JsonSerializer.Serialize(error.Message)}");
        }
        // Laska starts a film from a reply, without entering a trigger or changing rooms.
        if (Playback == null && _quests.IsWaitingForCamera && _quests.CameraMotion == "cs_b1q02.mot" &&
            _roomDialogue is { IsOpen: false }) StartCamera();
        if (Playback != null)
        {
            if (Playback.Advance(delta, _quests))
            {
                Playback = null;
                FollowTeleport();
            }
            else UpdateRoots(Playback.Seconds);
            return;
        }
        if (BurnArea is { } burn && !_entered.Contains(burn.Handle))
        {
            bool inside = burn.Area.Contains(feet);
            bool entering = inside && !_insideBurn;
            _insideBurn = inside;
            if (entering && EnterArea(burn.Handle)) return;
        }
        foreach ((int handle, TriggerArea area) in _areas)
        {
            if (_entered.Contains(handle) || !area.Contains(feet)) continue;
            EnterArea(handle);
            break;
        }
    }

    private bool EnterArea(int handle)
    {
        GD.Print($"quest_area_entered actor={JsonSerializer.Serialize(_quests.Get(handle)?.Name)} handle={handle}");
        _quests.Enter(handle, ObjectRoom.PlayerHandle);
        if (!_quests.IsWaitingForCamera) return false;
        _entered.Add(handle);
        StartCamera();
        return true;
    }

    /// <summary>The night at the theatre while it is on, or null.</summary>
    internal NightShow? Night { get; private set; }

    // Only the first night is staged. A script that asks for another video goes on as if it had been skipped.
    private void ShowMovie()
    {
        if (Night != null) return;
        if (_quests.Movie != NightShow.Movie)
        {
            GD.Print($"movie_not_shown=\"{_quests.Movie}\"");
            _quests.FinishMovie();
            return;
        }
        Night = new NightShow(_directory);
        Night.Finished += () =>
        {
            Night = null;
            _quests.FinishMovie();
        };
        AddChild(Night);
    }

    /// <summary>Plays the camera sequence a script is waiting for.</summary>
    internal void StartCamera()
    {
        TalkCamera.Finish(GetTree());
        try
        {
            if (_quests.CameraMotion == "cs_cannibal.mot") StartBurn();
            else Playback = new Cutscene(this, _player, _directory, _quests);
            UpdateRoots(0);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or PathologicDataException)
        {
            GD.PushError($"Camera unavailable ({error.GetType().Name}), finishing without playback.");
            _quests.FinishCamera();
            FollowTeleport();
        }
    }

    // cs_b1q01 ends with the player inside another building (ENG-85).
    private void FollowTeleport()
    {
#if IMPORTED_SCENE
        if (_quests.TakeTeleport() is not { } placement || GetParent().GetParent() is not RoomView view) return;
        if (!placement.Scene.Equals(_scene, StringComparison.OrdinalIgnoreCase))
        {
            view.Teleport(placement);
            return;
        }
        // The film replaced the patient with the worker in this very room. Keep both the scene and its script alive.
        Transform3D target = RoomGeometry.CameraTransform(new ScenePoint(string.Empty, placement.Position, placement.Direction))
            ?? throw new UnsupportedFormatException("Invalid in-room teleport direction.");
        Vector3 angles = target.Basis.GetEuler();
        _player.Position = target.Origin;
        _player.Velocity = Vector3.Zero;
        _player.Rotation = Vector3.Up * angles.Y;
        _player.Eyes.Rotation = Vector3.Right * angles.X;
#endif
    }

    // Cutscene accepts the intro and the nights of the theatre. Keep this second loose path fixed too.
    private void StartBurn()
    {
        ResourceLog.FileExists(_directory, "Video/cs_cannibal.mot");
        using var file = File.OpenRead(Path.Combine(_directory, "Video", "cs_cannibal.mot"));
        if (file.Length > CameraMotion.MaxSize) throw new UnsupportedFormatException("Camera motion is too large.");
        var bytes = new byte[file.Length];
        file.ReadExactly(bytes);
        _burnMotion = CameraMotion.Parse(bytes);
        _previousCamera = GetViewport().GetCamera3D();
        _walk = _player.IsPhysicsProcessing();
        _look = _player.IsProcessingUnhandledInput();
        _player.SetPhysicsProcess(false);
        _player.SetProcessUnhandledInput(false);
        BurnCamera = new Camera3D { Fov = _previousCamera.Fov, Far = _previousCamera.Far };
        AddChild(BurnCamera);
        BurnCamera.MakeCurrent();
        var material = new ShaderMaterial
        {
            Shader = new Shader
            {
                Code = """
                    shader_type canvas_item;
                    uniform sampler2D frame : hint_screen_texture, filter_nearest, repeat_disable;
                    uniform vec2 sepia;
                    void fragment() {
                        vec3 c = texture(frame, SCREEN_UV).rgb;
                        float y = dot(c, vec3(0.299, 0.587, 0.114));
                        vec3 warm = y * vec3(1.12, sepia.y, 0.58);
                        COLOR = vec4(abs(SCREEN_UV.y - 0.5) > 0.35 ? vec3(0.0) : mix(c, warm, sepia.x), 1.0);
                    }
                    """
            }
        };
        material.SetShaderParameter("sepia", new Vector2(_quests.Sepia.First, _quests.Sepia.Second));
        var rect = new ColorRect { Material = material, MouseFilter = Control.MouseFilterEnum.Ignore };
        rect.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _burnTint = new CanvasLayer { Layer = 90 };
        _burnTint.AddChild(rect);
        AddChild(_burnTint);
        foreach (int handle in _roots.Keys)
            if (_quests.Get(handle) is { IsAnimationRequested: true } actor) PlayRecord(_nodes[handle], actor);
        AdvanceBurn(0);
        GD.Print($"burn_start keys={_burnMotion.Keys.Count} seconds={_burnMotion.Keys[^1].TimeSeconds:F3}");
    }

    private void AdvanceBurn(double delta)
    {
        var keys = _burnMotion!.Keys;
        if (_burnKey == keys.Count - 1)
        {
            _previousCamera!.MakeCurrent();
            _player.SetPhysicsProcess(_walk);
            _player.SetProcessUnhandledInput(_look);
            _burnTint!.QueueFree();
            BurnCamera!.QueueFree();
            BurnCamera = null;
            if (!_quests.FinishCamera(_skipBurn ? "space" : null) || _quests.CameraMotion != null)
                throw new InvalidOperationException("Burn camera did not finish.");
            return;
        }
        _burnSeconds = _skipBurn ? keys[^1].TimeSeconds : _burnSeconds + delta;
        while (_burnKey + 1 < keys.Count && keys[_burnKey + 1].TimeSeconds <= _burnSeconds) _burnKey++;
        CameraKey key = keys[_burnKey];
        var q = key.Rotation;
        BurnCamera!.GlobalTransform = new Transform3D(new Basis(new Quaternion(q.X, q.Y, q.Z, q.W)),
            RoomGeometry.PositionMeters(key.Position));
        foreach (int handle in _roots.Keys)
            if (_quests.Get(handle)?.IsAnimationRequested == true)
                _nodes[handle].GetNodeOrNull<AnimationPlayer>("Model/Playback")?.Seek(_burnSeconds, update: true);
        UpdateRoots(_burnSeconds);
    }

    // A standing figure, by its middle and its head. Walls do not count: what they hide may be seen a step later.
    private bool InView(QuestActor actor)
    {
        if (!_nodes.TryGetValue(actor.Handle, out Node3D? node) || GetViewport().GetCamera3D() is not { } camera) return false;
        return InView(camera, node.GlobalPosition);
    }

    private bool InView(System.Numerics.Vector3 place) =>
        GetViewport().GetCamera3D() is { } camera && InView(camera, RoomGeometry.PositionMeters(place));

    private static bool InView(Camera3D camera, Vector3 feet) =>
        camera.IsPositionInFrustum(feet + Vector3.Up * 0.8f) || camera.IsPositionInFrustum(feet + Vector3.Up * 1.7f);

    private void Tick()
    {
        // Sleep and timers use simulation seconds, while the clock runs at 12 game seconds per second.
        TimeSpan now = _quests.Host.Clock.Elapsed;
        double seconds = (now - _lastTick).TotalMinutes / GameClock.GameMinutesPerRealSecond;
        _lastTick = now;
        if (seconds <= 0) return;
        if (_quests.Combat.Enemy is { } enemy && _nodes.TryGetValue(enemy.Handle, out Node3D? model))
        {
            Vector3 from = model.GlobalPosition + Vector3.Up;
            Vector3 to = _player.GlobalPosition + Vector3.Up;
            using var ray = PhysicsRayQueryParameters3D.Create(from, to, RoomGeometry.SolidLayers);
            using var wall = GetWorld3D().DirectSpaceState.IntersectRay(ray);
            _quests.Combat.IsBlocked = wall.Count != 0;
            Vector3 facing = (to - from).Slide(Vector3.Up).Normalized();
            if (!facing.IsZeroApprox())
            {
                model.Basis = Basis.LookingAt(facing, Vector3.Up);
                enemy.UpdatePose(enemy.Position!.Value, new Position(facing.X, 0, -facing.Z));
            }
        }
        // ENG-33 D1-AH: citizens and dobermans. Solid geometry between a fighter and the player stops its approach and blows;
        // within a few metres a fighting actor turns to the player, as the butcher does.
        foreach (QuestActor fighter in _quests.Actors)
        {
            if (!fighter.IsFighter || fighter.IsDead || fighter.IsRemoved || !_nodes.TryGetValue(fighter.Handle, out Node3D? body)) continue;
            // A street citizen at peace needs no sight ray; a thief looks for the player.
            if (_scene == WorldStart.OutdoorScene && !fighter.IsFighting && fighter.ScriptName is not (Combat.ThiefScript or Combat.RunnerScript)) continue;
            Vector3 eye = body.GlobalPosition + Vector3.Up;
            Vector3 target = _player.GlobalPosition + Vector3.Up;
            using var sight = PhysicsRayQueryParameters3D.Create(eye, target, RoomGeometry.SolidLayers);
            using var block = GetWorld3D().DirectSpaceState.IntersectRay(sight);
            fighter.IsObstructed = block.Count != 0;
            Vector3 toward = (target - eye).Slide(Vector3.Up);
            if (fighter.Opponent is { } opponent && _nodes.TryGetValue(opponent, out Node3D? other))
                toward = (other.GlobalPosition - body.GlobalPosition).Slide(Vector3.Up);
            else if (!fighter.IsFightingPlayer || fighter.IsObstructed) continue;
            if (toward.Length() > 2.5f || toward.IsZeroApprox()) continue;
            Vector3 look = toward.Normalized();
            body.Basis = Basis.LookingAt(look, Vector3.Up);
            fighter.UpdatePose(fighter.Position!.Value, new Position(look.X, 0, -look.Z));
        }
        using (StreetTrace?.Measure("quest_scripts"))
            _quests.Advance(seconds);
        Vector3 camera = GetViewport().GetCamera3D()?.GlobalPosition ?? _player.GlobalPosition;
        foreach (QuestWalk walker in _walkers.Values)
        {
            walker.Advance((float)seconds, _quests.Dialogue.IsOpen || _quests.Trade.IsOpen || _quests.Repair.IsOpen, IsUnseen(walker.Actor, camera));
            if (!walker.Actor.IsDead) continue;
            Node3D fallen = _nodes[walker.Actor.Handle];
            fallen.GetNodeOrNull(PersonBody.NodeName)?.Free();
            if (fallen.GetNodeOrNull<Area3D>("StandingUse") is { } area) RemoveStandingVolume(area);
        }
        UpdateLooks();
        foreach (var (actor, light, color) in _lights)
        {
            Position scale = actor.LightScale;
            light.LightColor = color * new Color(scale.X, scale.Y, scale.Z);
        }
    }

    // A fire always casts shadows, as the street lamps do; the other lights are too faint to need them.
    private void KeepLight(QuestActor actor, OmniLight3D light)
    {
        _lights.Add((actor, light, light.LightColor));
        light.ShadowEnabled = actor.ScriptName == "light_fire.bin";
        light.ShadowCasterMask &= ~TownEnvironment.GroundCoverLayer;
    }

    // ENG-41s: the head of each character follows the look its script asked for with LookAsync "head" until UnlookAsync. The offset
    // is the target's eye height above its feet, in scene units.
    private void UpdateLooks()
    {
        foreach (QuestActor actor in _quests.Actors)
        {
            // Hardly anybody looks: ask for the head only then, and once more when the look ends.
            Vector3? target = actor.Look is { } look && !actor.IsRemoved && !actor.IsDead ? LookPoint(look) : null;
            if (target == null && !_looking.Remove(actor.Handle) || HeadLookOf(actor.Handle) is not { } head) continue;
            head.Target = target;
            if (target != null) _looking.Add(actor.Handle);
        }
    }

    private readonly HashSet<int> _looking = [];

    // A passer-by or a bull of the street, at peace, farther from the player and the camera than the eye reaches.
    private bool IsUnseen(QuestActor actor, Vector3 camera) => _scene == WorldStart.OutdoorScene && (actor.IsAmbient || actor.ScriptName == "bull.bin") &&
        !actor.IsFighting && !actor.IsFleeing && !actor.IsDead && actor.Position is { } position &&
        MathF.Min(RoomGeometry.PositionMeters(position).DistanceTo(_player.GlobalPosition), RoomGeometry.PositionMeters(position).DistanceTo(camera)) > UnseenMeters;

    private const float UnseenMeters = TownEnvironment.DrawMeters + 10;

    private Vector3? LookPoint(ActorLook look)
    {
        Vector3 offset = new Vector3(look.Offset.X, look.Offset.Y, -look.Offset.Z) / RoomGeometry.UnitsPerMeter;
        if (look.Target == ObjectRoom.PlayerHandle) return _player.GlobalPosition + offset;
        return _nodes.TryGetValue(look.Target, out Node3D? node) ? node.GlobalPosition + offset : null;
    }

    /// <summary>The head-look modifier of a drawn character, or null for an actor without a skinned figure.</summary>
    internal HeadLook? HeadLookOf(int handle) => _nodes.TryGetValue(handle, out Node3D? model) ? model.GetNodeOrNull<HeadLook>($"Rig/{HeadLook.NodeName}") : null;

    /// <summary>The head of who is talking and the view its script asked for, or null.</summary>
    internal (HeadLook Head, (Vector3 Place, Vector3 Look)? View)? Speaker() =>
        _quests.Speaker is { } handle && HeadLookOf(handle) is { } head
            ? (head, _quests.TalkView is { } view ? (RoomGeometry.PositionMeters(view.Place), RoomGeometry.ConvertVector(view.Look)) : null) : null;

    // RemoveRTEnvelope followed by SetRTEnvelope(50, 40) suggests a low target. The dimensions are
    // provisional. Keep the same handle on the ray-only layer while the corpse remains in the scene.
    private static void RemoveStandingVolume(Area3D area)
    {
        area.Name = "CorpseUse";
        area.Position = Vector3.Up * 0.2f;
        area.GetChild<CollisionShape3D>(0).Shape = new CylinderShape3D { Height = 0.4f, Radius = 0.5f };
    }

    // Same reach and query layer as room conversations. A name alone cannot identify the two guards.
    private int? Aim(float reachMeters)
    {
        Camera3D camera = GetViewport().GetCamera3D();
        return Aim(camera.GlobalPosition, camera.GlobalPosition - camera.GlobalBasis.Z * reachMeters);
    }

    private int? Aim(Vector3 from, Vector3 to)
    {
        using var ray = PhysicsRayQueryParameters3D.Create(from, to, RoomGeometry.SolidLayers | ConversationLayer);
        ray.CollideWithAreas = true;
        using var hit = GetWorld3D().DirectSpaceState.IntersectRay(ray);
        if (hit.Count == 0 || hit["collider"].AsGodotObject() is not Area3D area || !area.HasMeta(HandleMeta)) return null;
        return area.GetMeta(HandleMeta).AsInt32();
    }

    // GetVictimMaterialExact: the body the segment meets first, by its own triangles, unless a wall is before it.
    internal (int Handle, bool IsHead)? Meet(Vector3 from, Vector3 to, int? except = null, HashSet<int>? fallen = null)
    {
        (int Handle, bool IsHead)? found = null;
        float nearest = 1;
        using (var ray = PhysicsRayQueryParameters3D.Create(from, to, RoomGeometry.SolidLayers))
        using (var wall = GetWorld3D().DirectSpaceState.IntersectRay(ray))
            if (wall.Count > 0) nearest = from.DistanceTo(wall["position"].AsVector3()) / from.DistanceTo(to);
        foreach ((int handle, Node3D node) in _nodes)
        {
            if (handle == except || !node.IsVisibleInTree() || node.GetNodeOrNull<BodyShape>(BodyShape.NodeName) is not { } shape ||
                _quests.Get(handle) is not { } actor || actor.IsDead && fallen?.Contains(handle) != true) continue;
            Vector3 middle = node.GlobalPosition + Vector3.Up;
            if (Geometry3D.GetClosestPointToSegment(middle, from, to).DistanceTo(middle) > BodyRadius) continue;
            if (shape.Hit(from, to) is { } hit && hit.At < nearest) (nearest, found) = (hit.At, (handle, hit.IsHead));
        }
        return found;
    }

    // Around the middle of a body: more than any arm or head reaches.
    private const float BodyRadius = 1.8f;

    /// <summary>The handle of the use volume under the camera within conversation reach, without using it.</summary>
    // Ours: a thing on the ground is farther from the eyes than a person, so it has the reach of a dropped stack.
    internal int? Aimed() => Aim(1.8f) ?? (_scene == WorldStart.OutdoorScene && Aim(PlayerSession.GroundReachMeters) is int low && _quests.IsObjectEnabled(low) ? low : null);

    internal bool TryAttack() => _quests.World.Inventory is { } inventory &&
        _quests.Combat.Attack(Aim((float)inventory.State.AttackDistance / RoomGeometry.UnitsPerMeter), Look());

    /// <summary>Whether the player can raise the hands now: no cutscene, no dialogue and the player walks.</summary>
    internal bool CanFight => Playback == null && BurnCamera == null && !_quests.Dialogue.IsOpen && IsInstanceValid(_player) && _player.IsPhysicsProcessing();

    /// <summary>The blow of the player's hands at the end of its first clip (ENG-47c), or every bullet of a gun's shot, at any distance.
    /// <paramref name="condition"/> is the gun's.</summary>
    internal bool Strike(Firearm? gun, int condition = 100)
    {
        if (_quests.World.Inventory is not { } inventory) return false;
        Camera3D camera = GetViewport().GetCamera3D();
        Vector3 eye = camera.GlobalPosition, forward = -camera.GlobalBasis.Z.Normalized();
        if (gun == null)
        {
            Vector3 end = eye + forward * (float)inventory.State.AttackDistance / RoomGeometry.UnitsPerMeter;
            // The use volume forgives a blow that passes beside the body.
            (int Handle, bool IsHead)? met = Meet(eye, end) ?? (Aim(eye, end) is int near ? (near, false) : null);
            return _quests.Combat.Attack(met?.Handle, Look(), paced: true, head: met?.IsHead == true);
        }
        bool hit = false, marked = false;
        var fallen = new HashSet<int>();
        for (int i = 0; i < gun.Bullets; i++)
        {
            // RandVecCone3D: anywhere in the cone. Hypothesis: the angle is from its axis to its side.
            Vector3 way = forward.Rotated(camera.GlobalBasis.X.Normalized(), gun.SpreadAt(condition) * MathF.Sqrt(Random.Shared.NextSingle()))
                .Rotated(forward, Random.Shared.NextSingle() * MathF.Tau);
            Vector3 end = eye + way * ShotMeters;
            if (Meet(eye, end, fallen: fallen) is not { } first)
            {
                _quests.Combat.Attack(null, Look(), paced: true);
                // One puff for the whole shot.
                if (!marked) marked = Mark(eye, end);
                continue;
            }
            hit |= _quests.Combat.Attack(first.Handle, Look(), paced: true, head: first.IsHead);
            if (_quests.Get(first.Handle) is not { Health: <= 0 }) continue;
            // It goes on through whoever it kills, and the head of the first one counts for the next too.
            fallen.Add(first.Handle);
            if (Meet(eye, end, first.Handle) is { } second)
            {
                hit |= _quests.Combat.Attack(second.Handle, Look(), paced: true, head: first.IsHead, share: Firearm.PiercedShare);
                if (_quests.Get(second.Handle) is { Health: <= 0 }) fallen.Add(second.Handle);
            }
        }
        return hit;
    }

    /// <summary>Puffs of smoke the player's bullets left on the walls, for checks.</summary>
    internal int Ricochets { get; private set; }

    private bool Mark(Vector3 from, Vector3 to)
    {
        using var ray = PhysicsRayQueryParameters3D.Create(from, to, RoomGeometry.SolidLayers);
        using var wall = GetWorld3D().DirectSpaceState.IntersectRay(ray);
        if (wall.Count == 0) return false;
        Vector3 normal = wall["normal"].AsVector3();
        CpuParticles3D puff = Ricochet.Create(_directory, normal);
        // Placed first: the smoke leaves as soon as it is in the tree.
        puff.Position = ToLocal(wall["position"].AsVector3() + normal * 0.03f);
        AddChild(puff);
        Ricochets++;
        return true;
    }

    /// <summary>Whether somebody within reach has their back to the player.</summary>
    internal bool IsBehindTarget() => _quests.World.Inventory is { } inventory &&
        _quests.Combat.IsBehind(Aim((float)inventory.State.AttackDistance / RoomGeometry.UnitsPerMeter), Look());

    // R1825 of player_danko: 10000 units.
    private const float ShotMeters = 100;

    private Position Look()
    {
        Vector3 forward = -GetViewport().GetCamera3D().GlobalBasis.Z;
        return new Position(forward.X, forward.Y, -forward.Z);
    }

    internal int? TryUse(RoomDialogue panel)
    {
        if (Aimed() is not int handle) return null;
        if (!_quests.Use(handle, ObjectRoom.PlayerHandle)) return null;
        if (!_quests.Dialogue.IsOpen) return handle;
        panel.Attach(_quests.Dialogue);
        panel.Refresh();
        _panel = panel;
        return handle;
    }

    private void UpdateRoots(double seconds)
    {
        foreach (var (handle, root) in _roots)
        {
            if (_quests.Get(handle)?.IsAnimationRequested != true) continue;
            // The last sample is at standing hip height. Anchor that pose to the quest locator.
            Position offset = root.Track.PositionAt(seconds) - root.Track.Keys[^1].Position;
            _nodes[handle].Position = root.Standing + RoomGeometry.PositionMeters(offset);
        }
    }

    // Over what the eye reaches in the town.
    private const float NearMeters = TownEnvironment.DrawMeters + 20;

    private static float Distance(QuestActor actor, Vector3 from) => RoomGeometry.PositionMeters(actor.Position!.Value).DistanceTo(from);

    // Only figures wait. Areas, lights and things are cheap, and may reach farther than their own place.
    private IEnumerable<QuestActor> FarPeople(IEnumerable<QuestActor> all, Vector3 eye)
    {
        using var actors = VfsArchive.Open(Path.Combine(_directory, "Actors.vfs"), useCp1251: true);
        foreach (QuestActor actor in all)
        {
            if (!actor.Scene.Equals(_scene, StringComparison.OrdinalIgnoreCase) || actor.Kind is QuestActorKind.Scene or QuestActorKind.Scripted ||
                actor.Position == null || actor.Direction == null || _quests.IsObjectEnabled(actor.Handle) || Distance(actor, eye) <= NearMeters) continue;
            if (TypeOf(actor.Name) is 4 or 5) yield return actor;
        }

        uint? TypeOf(string name)
        {
            try
            {
                int limit = RoomBuilder.MaxRoomSize;
                return BitConverter.ToUInt32(RoomBuilder.Read(actors, actors.GetEntry(name), StaticMeshParser.MaxSize, ref limit), 0);
            }
            catch (KeyNotFoundException) { return null; }
        }
    }

    // Places whoever waits this near the player, and with nobody there the next one.
    private void PlaceWaiting(float meters)
    {
        if (_waiting.Count == 0) return;
        Vector3 eye = _player.GlobalPosition;
        QuestActor[] next = [.. _waiting.Where(actor => Distance(actor, eye) <= meters)];
        if (next.Length == 0) next = [_waiting[0]];
        foreach (QuestActor actor in next)
        {
            _waiting.Remove(actor);
            Place(actor);
        }
    }

    private void Place(QuestActor actor)
    {
        if (!actor.Scene.Equals(_scene, StringComparison.OrdinalIgnoreCase) || actor.Kind == QuestActorKind.Scene) return;
        // RoomItems draws the things on the tables, and those lying outdoors one by one.
        if (_quests.IsObjectEnabled(actor.Handle))
        {
            if (_scene == WorldStart.OutdoorScene) RoomItems.Place(this, _directory, [actor], _quests);
            return;
        }
        if (actor.Kind == QuestActorKind.Scripted)
        {
            PlaceCutsceneActor(actor);
            return;
        }
        if (actor.Position is not { } position || actor.Direction is not { } direction)
        {
            Note(actor, "no transform in the call");
            return;
        }
        if (actor is { ScriptName: "fire.bin", Extras: "fire.xml" } or { ScriptName: "bonfire.bin", Extras: "bonfire_big.xml" })
        {
            var fire = FireParticles.Create(_directory, RoomGeometry.PositionMeters(position),
                actor.ScriptName == "bonfire.bin" ? FirePreset.Pyre : FirePreset.Campfire);
            if (actor.Point == "pt_cs_d1_01_fire")
            {
                // Stolb01's streamed hull omits the platform under the cinematic figure.
                // The first surface follows the visible platform. Its vertices are in town space.
                using var archive = VfsArchive.Open(Path.Combine(_directory, "Actors.vfs"), useCp1251: true);
                int budget = RoomBuilder.MaxRoomSize;
                SceneActor stake = SceneActorParser.Parse(RoomBuilder.Read(archive, archive.GetEntry("Stolb01"), 1024 * 1024, ref budget));
                if (stake.CollisionSurfaceCount == 2)
                {
                    var support = new Node3D { Position = -fire.Position };
                    fire.AddChild(support);
                    RoomGeometry.AddCollision(support, stake.ReadCollisionSurface(0));
                }
            }
            // Tuned by ear: the original gives no reach for it.
            if (actor.Loop is { } loop && FireParticles.Loop(_directory, actor.Extras, loop.Key, RoomGeometry.PositionMeters(loop.Offset), 4, 50) is { } sound)
                fire.AddChild(sound);
            AddChild(fire);
            _nodes.Add(actor.Handle, fire);
            return;
        }
        // The actor definition shares the actor's name in Actors.vfs (ByType actors have none).
        using var actors = VfsArchive.Open(Path.Combine(_directory, "Actors.vfs"), useCp1251: true);
        VfsEntry entry;
        try
        {
            entry = actors.GetEntry(actor.Name);
        }
        catch (KeyNotFoundException)
        {
            Note(actor, "no actor definition of that name");
            return;
        }
        int remaining = RoomBuilder.MaxRoomSize;
        byte[] bytes = RoomBuilder.Read(actors, entry, StaticMeshParser.MaxSize, ref remaining);
        uint type = BitConverter.ToUInt32(bytes, 0);
        switch (type)
        {
            // A static model the town already draws (a street corpse): only its use volume is added here.
            case 0:
                if (!actor.CanUse || SceneActorParser.Parse(bytes).HalfExtents is not { } half) break;
                var volume = new Node3D { Position = RoomGeometry.PositionMeters(position) };
                var box = new Area3D { CollisionLayer = ConversationLayer, CollisionMask = 0 };
                box.SetMeta(HandleMeta, actor.Handle);
                // The record's axes are not applied: the horizontal half extent is the larger of the two, plus aiming tolerance; at least a metre tall so a body on the ground can be aimed at from standing height.
                float side = MathF.Max(half.X, half.Z) * 2 / RoomGeometry.UnitsPerMeter + 0.1f;
                box.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(side, MathF.Max(half.Y * 2 / RoomGeometry.UnitsPerMeter, 1f) + 0.1f, side) } });
                volume.AddChild(box);
                AddChild(volume);
                _nodes.Add(actor.Handle, volume);
                GD.Print($"quest_static_use actor={JsonSerializer.Serialize(actor.Name)} position_m={volume.Position}");
                break;
            case 11:
                TriggerArea trigger = TriggerArea.Parse(bytes);
                if (actor.ScriptName == "cutscene_d1_01.bin") BurnArea = (actor.Handle, trigger);
                else _areas[actor.Handle] = trigger;
                GD.Print($"quest_area actor={JsonSerializer.Serialize(actor.Name)} handle={actor.Handle} planes={trigger.Planes.Count}");
                break;
            case 1 or 2:
                SceneActor light = SceneActorParser.Parse(bytes);
                var node = new Node3D();
                foreach (Position lightPosition in light.LightPositions) RoomBuilder.AddLight(node, light.Light!, lightPosition);
                // The town's tuning: white street lamps and coloured local accents (TownBuilder).
                foreach (OmniLight3D omni in node.GetChildren().OfType<OmniLight3D>())
                {
                    KeepLight(actor, omni);
                    omni.LightEnergy = actor.ScriptName == "light_fire.bin" ? TownBuilder.FireEnergy : omni.LightColor == Colors.White ? 0.52f : 0.06f;
                }
                AddChild(node);
                _nodes.Add(actor.Handle, node);
                GD.Print($"quest_light actor={JsonSerializer.Serialize(actor.Name)} lights={light.LightPositions.Count}");
                break;
            case 4 or 5:
                MeshInstance3D? character;
                using (StreetTrace?.Measure("character_build", actor.Name))
                    character = RoomCharacter.Build(_directory, actor.Name, position, direction, actor.Extras ?? string.Empty, _models, StreetTrace);
                if (character == null)
                {
                    Note(actor, "unsupported character body");
                    return;
                }
                if (CharacterAnimation.Player(character) == null)
                    AttachRigidAnimation(character, SceneActorParser.Parse(bytes).GeometryName!);
                if (actor.ScriptName == "quest_d1_03_butcher.bin" && CharacterAnimation.Player(character) is { } player)
                {
                    using var geometries = VfsArchive.Open(Path.Combine(_directory, "Geometries.vfs"), useCp1251: true);
                    string key = SceneActorParser.Parse(bytes).GeometryName!;
                    byte[] mesh = RoomBuilder.Read(geometries, geometries.GetEntry(key), StaticMeshParser.MaxSize, ref remaining);
                    CharacterAnimation.AddHitClips(player, mesh);
                }
                AddChild(character);
                _nodes.Add(actor.Handle, character);
                if (_bindRoomCharacter != null && actor.ScriptName is { } script && _quests.IsRoomScript?.Invoke(script) == true)
                {
                    _bindRoomCharacter(actor, character);
                    break;
                }
                CharacterAnimation.Bind(actor.Animation, actor.Name, character, actor.IsDead);
                // The points of the rats hang 0.75 m over the floor of the cellar, more than any person's.
                if (actor.IsHouseRat && FloorUnder(character, character.Position, maxDrop: 1) is { } floor)
                    character.Position = character.Position with { Y = floor };
                var walk = new QuestWalk(actor, character, _quests, _navigation);
                if (!actor.IsHouseRat) walk.Stepped += feet => (GetTree()?.GetFirstNodeInGroup(FootSteps.Group) as FootSteps)?.StepOf(feet, _scene == WorldStart.OutdoorScene);
                _walkers.Add(actor.Handle, walk);
                if (!actor.IsHouseRat && !actor.IsDead) character.AddChild(new PersonBody { Position = Vector3.Up * 0.85f });
                if (Combat.IsFighterScript(actor.ScriptName) && actor.Extras != null) RegisterFighter(actors, actor);
                if (actor.CanUse || actor.IsFighter)
                {
                    var area = new Area3D
                    {
                        Name = "StandingUse",
                        CollisionLayer = ConversationLayer,
                        CollisionMask = 0,
                        Position = Vector3.Up * 0.85f
                    };
                    area.SetMeta(HandleMeta, actor.Handle);
                    area.AddChild(new CollisionShape3D { Shape = new CapsuleShape3D { Height = 1.7f, Radius = 0.3f } });
                    if (actor.IsDead) RemoveStandingVolume(area);
                    character.AddChild(area);
                }
                GD.Print($"quest_character actor={JsonSerializer.Serialize(actor.Name)} point={JsonSerializer.Serialize(actor.Point)} position_m={character.Position}");
                break;
            // A cutscene figure with a head of its own (the bachelor who watches the masks). Its record moves it in the scene's space.
            case 17:
                if (RoomCharacter.Build(_directory, actor.Name, position, direction, actor.Extras ?? string.Empty) is not { } figure)
                {
                    Note(actor, "unsupported character body");
                    return;
                }
                AddChild(figure);
                _nodes.Add(actor.Handle, figure);
                break;
            default:
                Note(actor, $"actor type {type} is not drawn");
                break;
        }
    }

    // The Extras name the health and armor; the common Extras they reference name the reach (ENG-33 D1-AH).
    private void RegisterFighter(VfsArchive actors, QuestActor actor)
    {
        try
        {
            string xml = ReadExtras(actors, actor.Extras!);
            string? common = Combat.CommonFile(xml);
            Combat.Register(actor, xml, common == null ? null : ReadExtras(actors, common));
        }
        catch (KeyNotFoundException)
        {
            Note(actor, "no Extras for the fighter");
        }
    }

    private static string ReadExtras(VfsArchive actors, string name)
    {
        int budget = 1024 * 1024;
        return Encoding.UTF8.GetString(RoomBuilder.Read(actors, actors.GetEntry(name), budget, ref budget));
    }

    // Some bind frames (two of the patrol's, the worker's) have nonuniform scale. Animation tracks are mesh-space
    // deltas. Choose rigid joint frames for both the rest pose and its inverse so the
    // constant scale cancels, without changing the vertices or accepting shear.
    private void AttachRigidAnimation(MeshInstance3D figure, string key)
    {
        using var geometries = VfsArchive.Open(Path.Combine(_directory, "Geometries.vfs"), useCp1251: true);
        int remaining = RoomBuilder.MaxRoomSize;
        byte[] bytes;
        SkinnedMesh body;
        using (StreetTrace?.Measure("rigid_body", key))
        {
            bytes = RoomBuilder.Read(geometries, geometries.GetEntry(key), StaticMeshParser.MaxSize, ref remaining);
            body = StaticMeshParser.ParseSkinned(bytes);
        }
        var bones = body.Bones.ToArray();
        for (int i = 0; i < bones.Length; i++)
        {
            if (bones[i].Matrix is not { } frame || frame.GetDeterminant() <= 0) return;
            Position x = System.Numerics.Vector3.Normalize(new(frame.M11, frame.M12, frame.M13));
            Position y = System.Numerics.Vector3.Normalize(new(frame.M21, frame.M22, frame.M23));
            Position z = System.Numerics.Vector3.Normalize(new(frame.M31, frame.M32, frame.M33));
            frame.M11 = x.X; frame.M12 = x.Y; frame.M13 = x.Z;
            frame.M21 = y.X; frame.M22 = y.Y; frame.M23 = y.Z;
            frame.M31 = z.X; frame.M32 = z.Y; frame.M33 = z.Z;
            Basis basis = RoomGeometry.DoorTransform(frame).Basis;
            if (!basis.IsEqualApprox(basis.Orthonormalized())) return;
            bones[i] = bones[i] with { Matrix = frame };
        }
        using var scope = StreetTrace?.Measure("rigid_clips_and_skin", key);
        var clips = SkeletalMotion.ParseClips(bytes.AsSpan(bytes.Length - body.TrailingDataLength), bones.Length, CharacterAnimation.Group);
        if (!clips.ContainsKey("idle")) return;
        CharacterModel model = _models[key] = CharacterAnimation.Prepare(figure.Mesh, body with { Bones = bones }, clips, "idle", null) with { IsRigid = true };
        CharacterAnimation.Copy(model, figure);
    }

    // A scripted actor has no transform in its call. Its record (type 16) stores animation tracks whose first sample is where it
    // starts: for cs_d1q01_morlok and cs_d1q01_worker that is within 0.1 m (horizontally) of pt_d1q01_morlok and pt_d1q01_worker.
    // The burn scene (R313) and the Haruspex's ambush supply no locator. These cinematic skins already use town space.
    private void PlaceCutsceneActor(QuestActor actor)
    {
        using var actors = VfsArchive.Open(Path.Combine(_directory, "Actors.vfs"), useCp1251: true);
        using var geometries = VfsArchive.Open(Path.Combine(_directory, "Geometries.vfs"), useCp1251: true);
        using var textures = VfsArchive.Open(Path.Combine(_directory, "Textures.vfs"), useCp1251: true);
        int remaining = RoomBuilder.MaxRoomSize;
        SceneActor record;
        RootMotion root;
        try
        {
            root = RootMotion.Parse(RoomBuilder.Read(actors, actors.GetEntry(actor.Name), 64 * 1024 * 1024, ref remaining), out record);
        }
        catch (Exception error) when (error is KeyNotFoundException or UnsupportedFormatException or MalformedDataException)
        {
            Note(actor, "no readable actor definition");
            return;
        }
        if (record is not { RecordType: 16, GeometryName: { } body, FirstSamplePosition: { } start })
        {
            Note(actor, "not a type 16 record with a first sample");
            return;
        }
        // Those of an interior also carry its space in their record: the customers of the tavern sit at its tables (ENG-77).
        bool indoors = _scene != WorldStart.OutdoorScene;
        bool placed = indoors || actor.Name.StartsWith("cs_cannibal_", StringComparison.Ordinal) || actor.Name.StartsWith("cs_b1q01_", StringComparison.Ordinal);
        ScenePoint? nearest = placed ? new ScenePoint(actor.Name, start, System.Numerics.Vector3.UnitZ) : _quests.OutdoorPoints
            .Where(point => new System.Numerics.Vector2(point.Position.X - start.X, point.Position.Z - start.Z).Length() < RoomGeometry.UnitsPerMeter)
            .OrderBy(point => new System.Numerics.Vector2(point.Position.X - start.X, point.Position.Z - start.Z).Length())
            .Cast<ScenePoint?>().FirstOrDefault();
        if (nearest is not { } at)
        {
            Note(actor, "no outdoor point near the first sample");
            return;
        }
        var declaration = new SceneActorDeclaration(actor.Name, new SceneActor(4, default, body, null, null, null, []))
        {
            Location = at with { Name = actor.Name }
        };
        MeshInstance3D? figure = RoomCharacter.Build(declaration, actors, geometries, MaterialFor, ref remaining);
        if (figure == null)
        {
            Note(actor, "the body is not a supported skinned mesh");
            return;
        }
        if (!indoors) _roots.Add(actor.Handle, (root, figure.Position));
        AddChild(figure);
        _nodes.Add(actor.Handle, figure);
        if (indoors && CharacterAnimation.Player(figure) is { } player)
        {
            player.CallbackModeProcess = AnimationMixer.AnimationCallbackModeProcess.Idle;
            CharacterAnimation.Bind(actor.Animation, actor.Name, figure);
            _quests.ShowModel(actor);
        }
        GD.Print($"quest_cutscene_actor actor={JsonSerializer.Serialize(actor.Name)} point={JsonSerializer.Serialize(at.Name)} position_m={figure.Position}");

        StandardMaterial3D MaterialFor(string? key) => RoomTexture.Material(key == null ? null :
            RoomTexture.Load(RoomBuilder.Read(textures, textures.GetEntry(key), RoomBuilder.MaxTextureSize, ref remaining)));
    }

    private void Unplace(QuestActor actor)
    {
        _looking.Remove(actor.Handle);
        if (Bodies.TryGetValue(actor.Handle, out var body)) body.Hide();
        _waiting.Remove(actor);
        if (_nodes.Remove(actor.Handle, out Node3D? node))
        {
            // QueueFree alone leaves the area in the physics space until the end of the frame.
            RemoveChild(node);
            node.QueueFree();
        }
        if (_walkers.Remove(actor.Handle)) actor.Animation.Requested = null;
        _lights.RemoveAll(item => item.Actor == actor);
        _areas.Remove(actor.Handle);
        if (BurnArea?.Handle == actor.Handle) BurnArea = null;
        _roots.Remove(actor.Handle);
    }

    private void Note(QuestActor actor, string reason)
    {
        string line = $"quest_not_drawn actor={JsonSerializer.Serialize(actor.Name)} kind={actor.Kind} reason={JsonSerializer.Serialize(reason)}";
        _notes.Add(line);
        GD.Print(line);
    }
}
