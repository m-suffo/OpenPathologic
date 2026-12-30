using OpenPathologic.Formats;
using OpenPathologic.Formats.Scenes;

namespace OpenPathologic.Runtime;

/// <summary>A script's request to play a sound. <paramref name="Table"/> is the owner's Extras file name, the sound table
/// that maps <paramref name="Key"/>. ENG-34b.</summary>
public sealed record SoundRequest(string Actor, string Key, string Table, bool IsShared);

/// <summary>Scripted objects of one room: handles, properties, door sides, variables and the log of native requests.
/// Borrows the trace sink. Not thread-safe. Windows, sounds, sleep and barter are recorded requests, not effects.</summary>
public sealed partial class ObjectRoom
{
    private const int MaxSendDepth = 16;
    private int _sendDepth;

    /// <summary>Handle passed as the user of an object. Zero means absent.</summary>
    public const int PlayerHandle = 1;

    // Outdoor entrances get their own range, clear of the world's quest actor handles: an interior that reached an outdoor
    // entrance as handle 14 would otherwise answer to a quest actor's handle 14 (ENG-33 D1-N).
    private const int OutdoorHandleBase = 1_000_000;

    /// <summary>Fallback for standalone runs without a world. In a new game world_danko locks Eva's exit
    /// and NPC_Danko_Eva (replies 4900 and 4915) releases it.</summary>
    public static readonly IReadOnlyList<string> NewGameLockedDoors = ["icot_eva@door1"];

    private readonly List<ObjectNatives> _objects = [];
    private readonly Dictionary<string, object?> _variables = new(StringComparer.Ordinal);
    private readonly List<string> _requests = [];
    private readonly List<string> _windows = [];
    private readonly Action<string> _trace;

    /// <summary>Creates one native binding per declared object. Handles start after the player handle.</summary>
    public ObjectRoom(string scene, SceneObjects objects, IReadOnlyList<ScenePoint> points, Action<string> trace,
        WorldStart? world = null, IReadOnlyDictionary<int, string>? strings = null, Func<IReadOnlyList<ScenePoint>>? loadOutdoorPoints = null,
        ObjectRoom? outdoor = null)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(objects);
        ArgumentNullException.ThrowIfNull(points);
        ArgumentNullException.ThrowIfNull(trace);
        World = world;
        _outdoor = outdoor;
        _loadOutdoorPoints = loadOutdoorPoints;
        Dialogue = new Dialogue(strings, Record, () => World?.TalkInstead?.Invoke());
        Scene = scene;
        SceneName = objects.SceneName;
        Points = points;
        _trace = trace;
        foreach (SceneObject item in objects.Objects)
            _objects.Add(new ObjectNatives(this, item, PlayerHandle + 1 + _objects.Count));
    }

    /// <summary>Called for every PlaySound or PlaySharedSound after its request line is recorded. The host plays it.</summary>
    public Action<SoundRequest>? SoundRequested { get; set; }

    /// <summary>Called for every ShowWindow with the window's file name (<c>people.xml</c>) after its request line is recorded. The host
    /// opens the window.</summary>
    public Action<string>? WindowRequested { get; set; }

    /// <summary>The windows scripts asked for, in order, so a host that is not listening yet can catch up.</summary>
    public IReadOnlyList<string> WindowRequests => _windows;

    /// <summary>Dialogue state shared by the room's scripted actors.</summary>
    public Dialogue Dialogue { get; private set; }

    internal WorldStart? World { get; }

    /// <summary>Points of the main outdoor scene, read on first use, or null while no loader was given.</summary>
    public IReadOnlyList<ScenePoint>? OutdoorPoints => _outdoorPoints ??= _loadOutdoorPoints?.Invoke();

    private readonly Func<IReadOnlyList<ScenePoint>>? _loadOutdoorPoints;
    private IReadOnlyList<ScenePoint>? _outdoorPoints;

    private readonly ObjectRoom? _outdoor;
    private PlayerPlacement? _teleport;

    internal void RequestTeleport(PlayerPlacement placement) => _teleport = placement;

    /// <summary>Returns the player's destination set by a script's Teleport since the last call, and clears it.</summary>
    public PlayerPlacement? TakeTeleport()
    {
        PlayerPlacement? placement = _teleport;
        _teleport = null;
        return placement;
    }

    /// <summary>ISC key returned by GetScene.</summary>
    public string Scene { get; }

    /// <summary>Declared scene name returned by the scene's GetName method, or null.</summary>
    public string? SceneName { get; }

    /// <summary>Named points of this room for GetLocator.</summary>
    public IReadOnlyList<ScenePoint> Points { get; }

    /// <summary>Objects in declaration order.</summary>
    public IReadOnlyList<ObjectNatives> Objects => _objects;

    /// <summary>Every recorded native request, in order.</summary>
    public IReadOnlyList<string> Requests => _requests;

    /// <summary>Variables read by GetVariable. Unset names read as zero, as in the world services.</summary>
    public IReadOnlyDictionary<string, object?> Variables => World?.Variables ?? _variables;

    /// <summary>Sets a variable read by object scripts.</summary>
    public void SetVariable(string name, object? value)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (World != null) World.Call("SetVariable", [name, value]);
        else _variables[name] = value;
    }

    /// <summary>Returns the object with this name, or null.</summary>
    public ObjectNatives? Find(string name) =>
        _objects.FirstOrDefault(item => item.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Returns the object behind a handle from FindActor, or null for the player and unknown handles.</summary>
    public ObjectNatives? Get(int handle) =>
        handle <= PlayerHandle ? null : handle - PlayerHandle - 1 < _objects.Count ? _objects[handle - PlayerHandle - 1] :
            handle >= OutdoorHandleBase ? _outdoor?.Get(handle - OutdoorHandleBase) : null;

    internal int FindHandle(string name)
    {
        int handle = name.Equals("player", StringComparison.OrdinalIgnoreCase) ? PlayerHandle : Find(name)?.Handle ?? 0;
        // Outdoor handles have their own range, so indoor_door can operate on the actual entrance.
        if (handle == 0 && _outdoor?.Find(name) is { } entrance) handle = OutdoorHandleBase + entrance.Handle;
        if (handle == 0) handle = FindQuestHandle(name);
        Record($"FindActor {name} handle={handle}");
        return handle;
    }

    /// <summary>Whether the handle names a live outdoor quest actor and no room object. ENG-33 D1-K.</summary>
    internal bool IsQuestHandle(int handle) =>
        handle != PlayerHandle && Get(handle) == null && World?.Quests?.Get(handle) != null;

    // An NPC dialogue addresses the quest script that owns the town actors (Trigger of place_masks). World handles and room
    // handles share one number range, so a collision fails by name instead of reaching the wrong actor.
    private int FindQuestHandle(string name)
    {
        if (World?.Quests?.Find(name) is not { } actor) return 0;
        if (actor.Handle == PlayerHandle || Get(actor.Handle) != null)
            throw new UnsupportedFormatException($"Outdoor actor {name} has handle {actor.Handle}, which a room object also uses.");
        return actor.Handle;
    }

    internal void Record(string text)
    {
        _requests.Add(text);
        _trace(text);
    }

    internal void RequestWindow(string name)
    {
        _windows.Add(name);
        WindowRequested?.Invoke(name);
    }

    internal void RequestSound(SoundRequest request) => SoundRequested?.Invoke(request);

    /// <summary>Adds an object the scene declares with Extras the reader refuses (a character, ENG-33 D1-N). Its handle follows
    /// the existing local ones.</summary>
    public ObjectNatives Add(SceneObject item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (Find(item.Name) != null) throw new InvalidOperationException($"Object {item.Name} already exists.");
        var natives = new ObjectNatives(this, item, PlayerHandle + 1 + _objects.Count);
        _objects.Add(natives);
        return natives;
    }

    /// <summary>Gives the room the text table of its dialogue, replacing the dialogue: call before any conversation.</summary>
    public void UseStrings(IReadOnlyDictionary<int, string> strings)
    {
        ArgumentNullException.ThrowIfNull(strings);
        if (Dialogue.IsOpen) throw new InvalidOperationException("A dialogue is open.");
        Dialogue = new Dialogue(strings, Record, () => World?.TalkInstead?.Invoke());
    }

    /// <summary>Models mtrigger_actor handler 23. Only the player entering the area sends its own name
    /// to the actor named by the area's Extras. The host detects the crossing.</summary>
    public void EnterActorTrigger(string areaName, string targetName, int actorHandle)
    {
        ArgumentNullException.ThrowIfNull(areaName);
        ArgumentNullException.ThrowIfNull(targetName);
        Record(FormattableString.Invariant($"Enter area={areaName} actor={actorHandle}"));
        if (actorHandle != PlayerHandle) return;
        int target = FindHandle(targetName);
        if (Get(target) is { } actor) Send(actor, areaName);
    }

    internal void Send(ObjectNatives actor, string text)
    {
        Record($"Trigger actor={actor.Name} text={text}");
        if (actor.Script?.Receive is not { } receive) return;
        if (_sendDepth >= MaxSendDepth) throw new UnsupportedFormatException("Object texts nest too deeply.");
        _sendDepth++;
        try { receive(text); }
        finally { _sendDepth--; }
    }

    internal object? GetVariable(string name) => Variables.GetValueOrDefault(name, 0);
}
