using Godot;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Formats.Scripts;
using OpenPathologic.Formats.Sounds;
using OpenPathologic.Formats.Strings;
using OpenPathologic.Formats.Vfs;
using OpenPathologic.Formats;
using OpenPathologic.Runtime;
using System.Text.Json;
using System.Xml;
using Position = System.Numerics.Vector3;

namespace OpenPathologic.Godot;

/// <summary>A sound that was started: its table and key, the stream length, whether it follows an actor, and its player.</summary>
internal sealed record SoundPlay(string Table, string Key, double Seconds, bool IsPositional, Node Player);

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable",
    Justification = "The room's scene tree owns the log label through its CanvasLayer.")]
internal sealed class RoomScriptServices : IScriptServices
{
    private readonly ScriptHost? _worldHost;
    private const uint ConversationLayer = 16;
    private readonly WorldStart? _world;
    private readonly Node3D _parent;
    private readonly Node _view;
    private readonly IReadOnlyList<ScenePoint> _points;
    private readonly string? _directory;
    private readonly Dictionary<int, (string Name, Node3D? Marker, string? Extras)> _actors = [];
    private readonly Label _log = new() { Position = new Vector2(12, 12), Visible = false };
    private readonly Queue<string> _lines = new();
    internal sealed record Bindings(ObjectRoom Room, Dictionary<string, ObjectScript> Scripts)
    {
        internal IReadOnlyList<SceneTrigger> Triggers { get; init; } = [];

        /// <summary>The imported script of the interior itself, or null.</summary>
        internal string? SceneScript { get; init; }
    }

    private Bindings? _active;
    internal Bindings? Town { get; private set; }
    internal Bindings? Home { get; private set; }
    internal void Activate(Bindings bindings) => _active = bindings;
    private readonly Dictionary<string, RoomDoor> _doors = new(StringComparer.OrdinalIgnoreCase);
    private readonly CanvasLayer _logLayer = new();
    private readonly HashSet<string> _unresolvedSounds = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<SoundRequest> _pendingSounds = [];
    private SoundBank? _bank;
    private bool _isUsing;
    private int _nextHandle;

    internal RoomScriptServices(Node3D parent, string scene, IReadOnlyList<ScenePoint> points, ScriptHost? worldHost = null,
        string? directory = null, GameClock? clock = null, WorldStart? world = null, Node? logParent = null)
    {
        _worldHost = worldHost;
        _world = world;
        _directory = directory;
        _parent = parent;
        _view = logParent ?? parent;
        Self = scene;
        _points = points;
        _logLayer.AddChild(_log);
        (logParent ?? parent).AddChild(_logLayer);
        Host = new ScriptHost(clock ?? new GameClock(), Log);
        // ENG-43u: room objects may send codes without values too; they join the world's log once the world has quests.
        Host.WindowMessageSent += code => _world?.Quests?.WindowMessages.Send(code);
    }

    internal static (PlayerPlacement Placement, ScriptHost Host, WorldStart World) StartWorld(string directory, WorldScript script,
        GameClock clock, IReadOnlyDictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>? quests = null, int seed = 0)
    {
        using var worlds = VfsArchive.Open(Path.Combine(directory, "World.vfs"), useCp1251: true);
        using var scenes = VfsArchive.Open(Path.Combine(directory, "Scenes.vfs"), useCp1251: true);
        using var strings = VfsArchive.Open(Path.Combine(directory, "Strings.vfs"), useCp1251: true);
        Protagonist hero = Protagonist.All.First(each => each.World.Equals(script.Path, StringComparison.OrdinalIgnoreCase));
        WorldDefinition world = WorldReader.Read(worlds, scenes, script.Path);
        if (!world.Script.Equals(script.Name, StringComparison.OrdinalIgnoreCase))
            throw new UnsupportedFormatException("World script differs from the local import.");
        var host = new ScriptHost(clock, text =>
            GD.Print($"world_day={clock.Day} {clock.TimeOfDay:HH:mm:ss} script_trace=" + JsonSerializer.Serialize(text)),
            MainStringsReader.Read(strings));
        var services = new WorldStart(world, LoadPoints, host.Trace, seed) { Hero = hero };
        // ENG-33 D1-H1: the quests the world starts place their outdoor actors; the town shows them after the exit.
        if (quests != null)
        {
            var factories = new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, create) in quests)
            {
                // Only the Haruspex's import supplies this house script, even when Klara is also installed.
                if (name == "d2q01_house1.bin" && hero != Protagonist.Haruspex) continue;
                factories.Add(name, (owner, natives) =>
                {
                    QuestActors.Bind(natives);
                    return create(owner, natives);
                });
            }
            services.Quests = new QuestWorld(services, host, factories, ScriptOfExtras, () => LoadPoints(hero.Town), host.Trace)
            {
                PropertiesOf = PropertiesOf,
#if IMPORTED_SCENE
                IsRoomScript = Imported.Objects.ContainsKey,
#endif
                ScriptOfScene = scene => RoomBuilder.SceneScript(directory, scene)
            };
        }
        host.Trace(world.Script);
        host.Run(script.Create(host, services));
        return (services.Placement ?? throw new UnsupportedFormatException("World start returned without a player teleport."), host, services);

        IReadOnlyDictionary<string, object> PropertiesOf(string file)
        {
            using var archive = VfsArchive.Open(Path.Combine(directory,
                file.EndsWith(".isc", StringComparison.OrdinalIgnoreCase) ? "Scenes.vfs" : "Actors.vfs"), useCp1251: true);
            return SceneQuestActorReader.Properties(archive, file);
        }

        string? ScriptOfExtras(string extras)
        {
            using var actors = VfsArchive.Open(Path.Combine(directory, "Actors.vfs"), useCp1251: true);
            return SceneObjectReader.ReadCharacter(actors, extras, extras).Script;
        }

        // A later callback must never borrow archives disposed when StartWorld returned.
        IReadOnlyList<ScenePoint> LoadPoints(string scene)
        {
            using var indoor = VfsArchive.Open(Path.Combine(directory, "Scenes.vfs"), useCp1251: true);
            using var actors = VfsArchive.Open(Path.Combine(directory, "Actors.vfs"), useCp1251: true);
            return new SceneReader(indoor, actors).Read(scene).Points;
        }
    }

    internal ScriptHost Host { get; }

    /// <summary>World services of this run, or null in a room opened without a world start.</summary>
    public WorldStart? World => _world;

    /// <summary>Layer of the script log. A scene change keeps it, so the script host keeps a live sink.</summary>
    internal CanvasLayer LogLayer => _logLayer;

    /// <summary>Called when a used object teleports the player to another scene (ENG-33 D1-G). Null records the request only.</summary>
    internal Action<PlayerPlacement>? Teleported { get; set; }

    /// <summary>Every sound started so far, kept for checks.</summary>
    internal List<SoundPlay> SoundPlays { get; } = [];

    /// <summary>The player's destination of the latest teleport request, kept for checks.</summary>
    internal PlayerPlacement? LastTeleport { get; private set; }
    public string Self { get; }

    /// <summary>Scripted room objects after <see cref="BindObjects"/>, otherwise null.</summary>
    internal ObjectRoom? Objects => _active?.Room;

    // ENG-33 D1-D: run each imported object entry and bind handler 0 to the use key. Doors keep their own collider.
    internal void BindObjects(string directory, IReadOnlyList<ScenePoint> points,
        IReadOnlyDictionary<string, Func<ScriptHost, ObjectNatives, ObjectScript>> factories)
    {
        using var scenes = VfsArchive.Open(Path.Combine(directory, "Scenes.vfs"), useCp1251: true);
        using var actors = VfsArchive.Open(Path.Combine(directory, "Actors.vfs"), useCp1251: true);
        SceneObjects definitions = SceneObjectReader.Read(scenes, actors, Self);
        var objects = definitions.Objects.ToList();
        foreach ((string name, Node3D? marker, string? extras) in _actors.Values)
        {
            if (marker == null || extras == null || _world == null || Host.Clock.Day != 1) continue;
            SceneObject character = SceneObjectReader.ReadCharacter(actors, name, extras);
            if (character.Script == null || !factories.ContainsKey(character.Script)) continue;
            objects.Add(character);
            var area = new Area3D { CollisionLayer = ConversationLayer, CollisionMask = 0, Position = Vector3.Up * 0.85f };
            area.SetMeta(RoomBuilder.ActorMeta, name);
            area.AddChild(new CollisionShape3D { Shape = new CapsuleShape3D { Height = 1.7f, Radius = 0.3f } });
            area.AddChild(new PersonBody());
            marker.AddChild(area);
        }
        if (_world != null && factories.ContainsKey("outdoor_door.bin") && factories.ContainsKey("outdoor_door_npc.bin"))
        {
            SceneObjects entrances = SceneObjectReader.ReadTown(scenes, actors, _world.Hero.Town);
            Town = Bind(new ObjectRoom(WorldStart.OutdoorScene, entrances, [], Log, _world), factories) with
            {
                Triggers = SceneQuestActorReader.ReadTriggers(scenes, actors, _world.Hero.Town).ToArray()
            };
            // The street bins, urns and water sources (no scene change): the inventory and the player session are looked up when one is used.
            RoomItems.BindTownObjects(directory, entrances, Town, Host.Clock, () => _world?.Inventory,
                () => _view.GetChildren().OfType<PlayerSession>().SingleOrDefault());
        }
        // The main outdoor scene is read on the first GetLocator that names it.
        IReadOnlyList<ScenePoint> LoadOutdoor()
        {
            if (_world?.Quests is { } quests) return quests.OutdoorPoints;
            using var outdoorScenes = VfsArchive.Open(Path.Combine(directory, "Scenes.vfs"), useCp1251: true);
            using var outdoorActors = VfsArchive.Open(Path.Combine(directory, "Actors.vfs"), useCp1251: true);
            return new SceneReader(outdoorScenes, outdoorActors).Read((_world?.Hero ?? Protagonist.Bachelor).Town).Points;
        }
        var room = new ObjectRoom(Self, definitions with { Objects = objects }, points, Log, _world, _worldHost?.Strings, LoadOutdoor, Town?.Room);
        if (_world == null)
            foreach (string locked in ObjectRoom.NewGameLockedDoors)
                room.Find(locked)?.SetProperty("locked", 1);
        foreach (RoomDoor door in _parent.GetChildren().OfType<RoomDoor>())
            _doors[door.ActorName] = door;
        _bank = SoundBank.Open(directory);
        _logLayer.TreeExited += _bank.Dispose;
        Music = new BackgroundMusic(this, _bank, directory);
        _logLayer.AddChild(Music);
        if (_world?.Quests is { } active)
        {
            // People ask for their idle voices every few seconds: open the archive once for each question.
            var voices = new Dictionary<(string Extras, string Key), string?>();
            active.CitizenSoundFile = (extras, key) =>
            {
                if (voices.TryGetValue((extras, key), out string? known)) return known;
                using var archive = VfsArchive.Open(Path.Combine(directory, "Actors.vfs"), useCp1251: true);
                string? file = QuestNatives.CitizenSound(archive, extras, key);
                return voices[(extras, key)] = file != null && _bank.HasFile(file) ? file : null;
            };
            active.PlayCitizenSound = PlayCitizenSound;
            active.PlayAttackMusic = _ => Music.Attack();
            active.PlayMusic = Music.PlayScript;
            active.RumbleRequested = Gamepad.Rumble;
            active.Finds = new StreetFinds(active, at => Music.DistrictAt(at.X, at.Z), Random.Shared);
        }
        if (_world != null) _world.SoundRequested = PlayWorldSound;
        Home = Bind(room, factories);
        Activate(Home);
    }

    internal Bindings BindExits(string scene, IReadOnlyList<ScenePoint> points,
        IReadOnlyDictionary<string, Func<ScriptHost, ObjectNatives, ObjectScript>> factories)
    {
        using var scenes = VfsArchive.Open(Path.Combine(_directory!, "Scenes.vfs"), useCp1251: true);
        using var actors = VfsArchive.Open(Path.Combine(_directory!, "Actors.vfs"), useCp1251: true);
        SceneObjects exits = SceneObjectReader.ReadDoors(scenes, actors, scene);
        var room = new ObjectRoom(scene, exits, points, Log, _world, loadOutdoorPoints: () => Home!.Room.OutdoorPoints!, outdoor: Town!.Room);
        SceneTrigger[] triggers = SceneQuestActorReader.ReadTriggers(scenes, actors, scene).ToArray();
        foreach (SceneTrigger trigger in triggers) room.Add(trigger.Definition);
        Bindings bindings = Bind(room, factories) with { Triggers = triggers };
        if (bindings.Scripts.Count == 0 && triggers.Length == 0) throw new UnsupportedFormatException("No imported exit script.");
        return bindings;
    }

    private Bindings Bind(ObjectRoom room, IReadOnlyDictionary<string, Func<ScriptHost, ObjectNatives, ObjectScript>> factories)
    {
        var scripts = new Dictionary<string, ObjectScript>(StringComparer.OrdinalIgnoreCase);
        foreach (ObjectNatives item in room.Objects)
        {
            // RoomItems.BindTownObjects owns street object entry and use.
            if (item.Definition.Script is not { } name || room.Scene == WorldStart.OutdoorScene && RoomItems.IsTownObject(name) ||
                !factories.TryGetValue(name, out Func<ScriptHost, ObjectNatives, ObjectScript>? create)) continue;
            if (room.Scene == Self)
            {
                Node3D? figure = _actors.Values.FirstOrDefault(actor => actor.Name == item.Name).Marker;
                figure ??= _parent.GetChildren().OfType<Node3D>().FirstOrDefault(child =>
                    child.HasMeta(RoomBuilder.ActorMeta) && child.GetMeta(RoomBuilder.ActorMeta).AsString() == item.Name);
                if (figure != null && CharacterAnimation.Player(figure) != null)
                {
                    CharacterAnimation.Bind(item.Animation, item.Name, figure);
                }
            }
            ObjectScript script = create(Host, item);
            script.Entry();
            scripts.Add(item.Name, script);
            if (_doors.TryGetValue(item.Name, out RoomDoor? door)) door.Use = eye => Use(item.Name, eye);
        }
        room.SoundRequested = request =>
        {
            // During a use the room may be left by the same call: decide where to play once that is known.
            if (_isUsing) _pendingSounds.Add(request);
            else PlaySound(request, positional: true);
        };
        Log($"objects={room.Objects.Count} scripted={scripts.Count}");
        return new Bindings(room, scripts);
    }

    // TownBuilder loads the models before QuestActors.Show. SceneReader exposes the
    // named actors but drops their Extras. Read only direct declarations in the day wrapper.
    internal static void BindTownCharacters(Node3D town, string directory, string townScene)
    {
        // city_burah.osc has three pers_morlok: the figures of a name are in the order of their declarations.
        var figures = town.GetChildren().OfType<MeshInstance3D>()
            .Where(node => node.HasMeta(RoomBuilder.ActorMeta) && CharacterAnimation.Player(node) != null)
            .GroupBy(node => node.GetMeta(RoomBuilder.ActorMeta).AsString(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(same => same.Key, same => new Queue<MeshInstance3D>(same), StringComparer.OrdinalIgnoreCase);
        if (figures.Count == 0) return;
        using var scenes = VfsArchive.Open(Path.Combine(directory, "Scenes.vfs"), useCp1251: true);
        using var actors = VfsArchive.Open(Path.Combine(directory, "Actors.vfs"), useCp1251: true);
        VfsEntry entry = scenes.GetEntry(townScene);
        int remaining = 1024 * 1024;
        using var stream = new MemoryStream(RoomBuilder.Read(scenes, entry, remaining, ref remaining), writable: false);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            ConformanceLevel = ConformanceLevel.Fragment
        });
        try
        {
            while (reader.Read())
            {
                if (reader.Depth == 0 && reader.NodeType == XmlNodeType.EndElement) break;
                if (reader.Depth != 1 || reader.NodeType != XmlNodeType.Element || reader.Name != "Actor" ||
                    reader.GetAttribute("Name") is not string name || !figures.TryGetValue(name, out Queue<MeshInstance3D>? same) || !same.TryDequeue(out MeshInstance3D? figure) ||
                    reader.GetAttribute("Extras") is not string extras) continue;
                SceneObject definition = SceneObjectReader.ReadCharacter(actors, name, extras);
                if (definition.Script is not string script) continue;
                var room = new ObjectRoom(WorldStart.OutdoorScene, new SceneObjects(null, [definition]), [], _ => { });
                ObjectNatives item = room.Objects.Single();
                CharacterAnimation.Bind(item.Animation, name, figure);
                StartIdle(item, directory, script);
            }
        }
        catch (XmlException error)
        {
            throw new MalformedDataException("Invalid town actor declaration.", entry.Path, entry.Offset, error);
        }
    }

    // The imported dialogue script starts its own idle loop from Entry. Town characters have no room, so run it here.
    internal static bool StartIdle(ObjectNatives item, string directory, string script)
    {
#if IMPORTED_SCENE
        if (!Imported.Objects.TryGetValue(script, out Func<ScriptHost, ObjectNatives, ObjectScript>? create)) return false;
        create(new ScriptHost(new GameClock(), _ => { }), item).Entry();
        return true;
#else
        return false;
#endif
    }

    /// <summary>Runs handler 0 of a scripted object for the player and applies a door's resulting side.</summary>
    internal bool Use(string actor, Vector3 eye)
    {
        if (Objects?.Dialogue.IsOpen == true || Objects?.Find(actor) is not { } item || !_active!.Scripts.TryGetValue(actor, out ObjectScript? script) ||
            script.Use == null) return false;
        _doors.TryGetValue(actor, out RoomDoor? door);
        // sdoor opens with the negated classification, so report "first limit is not away" to swing away.
        if (door != null) item.IsActorClassified = !door.IsFirstAway(eye);
        Log($"Use {actor}");
        _isUsing = true;
        PlayerPlacement? placement = null;
        // Street bins, urns and water sources share the town room with the entrances but never change scene.
        bool entering = _active == Town && !RoomItems.IsTownObject(item.Definition.Script);
        try
        {
            script.Use(ObjectRoom.PlayerHandle);
            placement = Objects!.TakeTeleport();
            if (placement != null) Teleported?.Invoke(placement);
            else if (entering && _pendingSounds.Count == 0)
                throw new UnsupportedFormatException("Missing destination scene or locator.");
        }
        catch (Exception error) when (entering && error is PathologicDataException or IOException or KeyNotFoundException or UnauthorizedAccessException)
        {
            placement = null;
            Log($"Blocked entrance {actor}: {error.Message}");
            _pendingSounds.Clear();
            item.Call("PlaySound", ["door_closed"]);
        }
        finally { _isUsing = false; }
        door?.SetSide(item.OpenSide);
        bool leaving = placement != null;
        foreach (SoundRequest request in _pendingSounds) PlaySound(request, positional: !leaving);
        _pendingSounds.Clear();
        if (placement != null)
        {
            LastTeleport = placement;
            Log($"Teleport {placement.Scene}");
        }
        return true;
    }

    internal void EnterExit(PlayerPlacement placement)
    {
        LastTeleport = placement;
        Teleported?.Invoke(placement);
    }

    internal void PlayLaughter(SceneObject tower, string key)
    {
        long remaining = 1024 * 1024;
        AudioStreamOggVorbis stream = _bank!.LoadFile(tower.Sounds[key], ref remaining);
        var player = new AudioStreamPlayer { Stream = stream, Bus = GameSettings.SoundsBus };
        _logLayer.AddChild(player);
        player.Finished += player.QueueFree;
        player.Play();
        SoundPlays.Add(new SoundPlay(tower.Extras, key, stream.GetLength(), false, player));
        Log($"Sound {tower.Extras}:{key} file={tower.Sounds[key]}");
    }

    /// <summary>The music of the place, the fights and the scripts, once the room's objects are bound.</summary>
    internal BackgroundMusic? Music { get; private set; }

    /// <summary>Keys of the world's own sounds that were heard, such as the bell of each hour.</summary>
    internal List<string> WorldSounds { get; } = [];

    private AudioStreamPlayer? _worldVoice;

    // Several hours of sleep pass in one step: a bell that is still ringing is not started again.
    private void PlayWorldSound(string key)
    {
        if (_worldVoice?.Playing == true && WorldSounds[^1] == key) return;
        if (_bank?.Resolve(key, SoundCatalog.WorldTablePath) == null)
        {
            if (_unresolvedSounds.Add(key)) Log($"Sound not found {key}");
            return;
        }
        if (_worldVoice == null) _logLayer.AddChild(_worldVoice = new AudioStreamPlayer { Bus = GameSettings.SoundsBus });
        _worldVoice.Stream = _bank.Load(key, SoundCatalog.WorldTablePath);
        _worldVoice.Play();
        WorldSounds.Add(key);
    }

    private void PlayCitizenSound(QuestActor actor, string key, string file, Position position)
    {
        long remaining = 1024 * 1024;
        AudioStreamOggVorbis stream = _bank!.LoadFile(file, ref remaining);
        var player = new AudioStreamPlayer3D { Stream = stream, Bus = GameSettings.SoundsBus, Position = RoomGeometry.PositionMeters(position) };
        _view.AddChild(player);
        player.Finished += player.QueueFree;
        player.Play();
        SoundPlays.Add(new SoundPlay(actor.Extras!, key, stream.GetLength(), true, player));
        Log($"Sound {actor.Extras}:{key} file={file}");
    }

    // ENG-34b: positional at the actor's node when it has one and the room stays; otherwise a non-positional player under
    // the script log layer, which a scene change keeps. An unresolved key is logged once.
    private void PlaySound(SoundRequest request, bool positional)
    {
        string id = $"{request.Table}:{request.Key}";
        if (_bank?.Resolve(request.Key, request.Table) == null)
        {
            if (_unresolvedSounds.Add(id)) Log($"Sound not found {id}");
            return;
        }
        AudioStreamOggVorbis stream = _bank.Load(request.Key, request.Table);
        Node3D? source = positional ? _doors.GetValueOrDefault(request.Actor) ??
            _actors.Values.FirstOrDefault(actor => actor.Name == request.Actor).Marker : null;
        Node player;
        if (source != null)
        {
            var spatial = new AudioStreamPlayer3D { Stream = stream, Bus = GameSettings.SoundsBus };
            source.AddChild(spatial);
            spatial.Finished += spatial.QueueFree;
            spatial.Play();
            player = spatial;
        }
        else
        {
            var flat = new AudioStreamPlayer { Stream = stream, Bus = GameSettings.SoundsBus };
            _logLayer.AddChild(flat);
            flat.Finished += flat.QueueFree;
            flat.Play();
            player = flat;
        }
        SoundPlays.Add(new SoundPlay(request.Table, request.Key, stream.GetLength(), source != null, player));
        Log($"Sound {id} positional={source != null}");
    }

    /// <summary>Uses the scripted character or static object in front of the camera, within the player's door reach.</summary>
    internal bool TryUse(Camera3D camera) => AimedActor(camera) is { } actor && Use(actor, camera.GlobalPosition);

    /// <summary>Uses the lockpick on the scripted object in front of the camera. Hypothesis: the reach is that of the use key.</summary>
    internal bool PickLock(Camera3D camera)
    {
        if (AimedActor(camera) is not { } actor || Objects?.Find(actor)?.PickLock() != true) return false;
        Log($"PickLock {actor}");
        return true;
    }

    /// <summary>Name of the scripted object in front of the camera, or null.</summary>
    internal static string? AimedActor(Camera3D camera)
    {
        const float reachMeters = 1.8f;
        Vector3 eye = camera.GlobalPosition;
        using var ray = PhysicsRayQueryParameters3D.Create(eye, eye - camera.GlobalBasis.Z * reachMeters, RoomGeometry.SolidLayers | ConversationLayer);
        ray.CollideWithAreas = true;
        using var hit = camera.GetWorld3D().DirectSpaceState.IntersectRay(ray);
        return hit.Count != 0 && hit["collider"].AsGodotObject() is CollisionObject3D body && body.HasMeta(RoomBuilder.ActorMeta)
            ? body.GetMeta(RoomBuilder.ActorMeta).AsString() : null;
    }

    internal void Log(string message)
    {
        string escaped = JsonSerializer.Serialize(message);
        GD.Print("script_trace=" + escaped);
        _lines.Enqueue(escaped.Length > 110 ? escaped[..107] + "..." : escaped);
        if (_lines.Count > 6) _lines.Dequeue();
        _log.Text = string.Join('\n', _lines);
    }

    internal void Advance(TimeSpan duration)
    {
        _worldHost?.Advance(duration);
        Host.Advance(duration);
        Log($"Day {Host.Clock.Day} {Host.Clock.TimeOfDay:HH:mm}");
    }

    public string GetMainOutdoorScene() => "outdoor";

    public ScenePoint? GetLocator(string scene, string name)
    {
        if (!scene.Equals(Self, StringComparison.OrdinalIgnoreCase)) return null;
        ScenePoint? found = WorldStart.FindLocator(_points, name);
        Log($"GetLocator {name} found={found != null}");
        return found;
    }

    public int AddActor(string name, string scene, Position position, Position direction, string extras)
    {
        Log($"AddActor {name} scene={scene} position={position} extras={extras}");
        if (scene != Self || _directory == null) return Add(name, scene == Self ? position : null);
        // Draw the actor's body and head; keep the capsule marker when the actor has no supported skinned body.
        MeshInstance3D? character = RoomCharacter.Build(_directory, name, position, direction, extras);
        if (character == null) return Add(name, position, extras);
        _parent.AddChild(character);
        _actors.Add(++_nextHandle, (name, character, extras));
        return _nextHandle;
    }

    public int AddBlankActor(string scene, string name, string script)
    {
        // Blank actors have no transform argument. Never invent an outdoor position in this room.
        Position? position = GetLocator(scene, name)?.Position;
        Log($"AddBlankActor {name} scene={scene} script={script} placed={position.HasValue}");
        return Add(name, position);
    }

    private int Add(string name, Position? position, string? extras = null)
    {
        Node3D? marker = null;
        if (position.HasValue)
        {
            marker = new Node3D { Position = RoomGeometry.PositionMeters(position.Value) };
            marker.AddChild(new MeshInstance3D
            {
                Mesh = new CapsuleMesh { Height = 1.7f, Radius = 0.25f },
                Position = Vector3.Up * 0.85f
            });
            marker.AddChild(new Label3D
            {
                Text = name,
                Position = Vector3.Up * 1.95f,
                Billboard = BaseMaterial3D.BillboardModeEnum.Enabled
            });
            _parent.AddChild(marker);
        }
        _actors.Add(++_nextHandle, (name, marker, extras));
        return _nextHandle;
    }

    public void RemoveActor(int handle)
    {
        if (!_actors.Remove(handle, out var actor))
            throw new MalformedDataException("Unknown script actor handle.");
        actor.Marker?.Free();
        Log($"RemoveActor {actor.Name}");
    }
}
