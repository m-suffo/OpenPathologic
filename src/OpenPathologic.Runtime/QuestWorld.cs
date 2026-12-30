using System.Globalization;
using System.Numerics;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Scenes;

namespace OpenPathologic.Runtime;

/// <summary>Compiled entry, text (26), area entry (23, one object), timer (7), use (0) and group-specific actor handlers.
/// <c>Locals</c> returns the slot arrays the handlers keep between calls (global, then each group), for saving.</summary>
public sealed record QuestScript(Action Entry, Action<string>? Receive = null, Action<int>? Enter = null, Action<int>? Timer = null,
    Action<int>? Use = null, Func<int, int, object?[], bool>? Dispatch = null,
    Func<IReadOnlyList<object?[]>>? Locals = null, int EntryGroup = 0);

/// <summary>Outdoor actors added by the world script and the quests it starts, with their scripts. Borrows the world
/// services, the script host and the compiled factories. Not thread-safe. The adapter shows the actors through
/// <see cref="ActorAdded"/> and <see cref="ActorRemoved"/>; nothing here draws or plays anything. ENG-33 D1-H1.</summary>
public sealed partial class QuestWorld
{
    private const int MaxActors = 8192;
    private const int MaxSendDepth = 16;
    private readonly List<QuestActor> _actors = [];
    private readonly HashSet<int> _enabledObjects = [];

    /// <summary>The script of a thing lying outdoors: its use gives the item its Extras name and removes it.</summary>
    internal const string ItemScript = "actor_item_stat.bin";

    internal bool IsTakenItem(int handle) => _actors.Any(actor => actor.Handle == handle && actor is { IsRemoved: true, ScriptName: ItemScript });

    /// <summary>Whether the actor enabled its Extras object geometry.</summary>
    public bool IsObjectEnabled(int handle) => _enabledObjects.Contains(handle);

    internal void EnableObject(int handle, bool enabled)
    {
        if (enabled) _enabledObjects.Add(handle);
        else _enabledObjects.Remove(handle);
    }
    /// <summary>Those the player already lost reputation for.</summary>
    internal HashSet<int> Wronged { get; } = [];

    private readonly List<string> _requests = [];
    private readonly Dictionary<string, int> _unknownNatives = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _missingScripts = new(StringComparer.OrdinalIgnoreCase);
    private readonly IReadOnlyDictionary<string, Func<ScriptHost, QuestNatives, QuestScript>> _scripts;
    private readonly Func<string, string?> _scriptOfExtras;
    private readonly Func<IReadOnlyList<ScenePoint>> _loadOutdoorPoints;
    private readonly Action<string> _trace;
    private readonly List<Coroutine> _coroutines = [];
    private readonly List<ActorTimer> _timers = [];
    private readonly HashSet<(int Handle, string Reason)> _stopped = [];
    private readonly RecordedRandom _random;
    private IReadOnlyList<ScenePoint>? _outdoorPoints;
    private Vector3? _playerPosition;
    private int _sendDepth;
    private Action? _afterCamera;
    private Coroutine? _fight;

    /// <summary>What the player finds while walking the town, or null where nothing tells the districts.</summary>
    public StreetFinds? Finds { get; set; }

    /// <summary>The day-one melee encounter in this world.</summary>
    public Combat Combat { get; }

    /// <summary>Seconds a WaitForAnimEnd lasts when no adapter plays the animation (the runner has no models).</summary>
    public const double DefaultAnimationSeconds = 2;

    /// <summary>Seconds of game time the actor scripts have run through <see cref="Advance"/>.</summary>
    public double Now { get; private set; }

    /// <summary>Names of the clips an actor's model has in the "all" group, when the host knows them and no adapter plays
    /// animations. HasAnimation answers from it; without it every clip is missing.</summary>
    public Func<QuestActor, IReadOnlyCollection<string>?>? ClipsOf { get; set; }

    /// <summary>The player's feet in scene units, which the host updates. Null until it does: the start placement stands in.</summary>
    public Vector3? PlayerPosition { get => _playerPosition ?? World.Placement?.Position; set => _playerPosition = value; }

    /// <summary>Requested motion resource until CameraSwitchToNormal.</summary>
    public string? CameraMotion { get; internal set; }

    /// <summary>Raw SetSepia arguments. Their visual interpretation belongs to the host.</summary>
    public (float First, float Second) Sepia { get; internal set; }

    /// <summary>Single registered key for the area camera sequence.</summary>
    public string? CameraKey { get; internal set; }

    /// <summary>Player noaccess property, null when absent or once a script releases control.</summary>
    public int? PlayerNoAccess { get; internal set; }

    /// <summary>True while handler 23 is suspended pending playback or a skip.</summary>
    public bool IsWaitingForCamera => _afterCamera != null;

    /// <summary>The video a script is showing, by its file name, until the host calls <see cref="FinishMovie"/>.</summary>
    public string? Movie { get; internal set; }

    /// <summary>Lets the script that asked for the video go on at the next step.</summary>
    public void FinishMovie() => Movie = null;

    /// <summary>Starts a file of the sound archive as music for a scene's script. An empty name stops it.</summary>
    public Action<string>? PlayMusic { get; set; }

    /// <summary>Tells the script of an interior that the player has come in (handler 5) or gone out (6). The script is started
    /// on the first visit. Does nothing when it is not imported.</summary>
    public void VisitScene(string scene, string script, bool isEntering)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(script);
        if (!_scripts.ContainsKey(script)) return;
        int handle = SceneActor(scene, script);
        // Handlers 5 and 6 of a house bring and send away its residents. PlaceCitizens and the dobermans' reader already place them.
        if (!Get(handle)!.IsHouse)
        {
            // A save inside the house already includes its rats. R59 creates the remaining ones on a fresh visit.
            if (script == "d2q01_house1.bin" && isEntering && _actors.Any(a => a.Scene == scene && a.IsQuestRat && !a.IsRemoved)) return;
            Dispatch(handle, script == "d2q01_house1.bin" ? 1 : 0, isEntering ? 5 : 6);
            if (!isEntering && script == "d2q01_house1.bin")
                foreach (QuestActor rat in _actors.Where(a => a.Scene == scene && a.IsQuestRat && !a.IsRemoved).ToArray())
                    Dispatch(rat.Handle, -1, 6);
        }
    }

    /// <summary>Starts the imported script of an interior before the host builds it, so that what a house has on its tables is there to
    /// be drawn with the rest. Later calls do nothing (ENG-79).</summary>
    public void OpenScene(string scene, string script)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(script);
        if (_scripts.ContainsKey(script)) SceneActor(scene, script);
    }

    /// <summary>The script an interior declares in its scene file, or null. The scripts of the interiors get the texts quests send
    /// them through it, also before the first visit (ENG-77).</summary>
    public Func<string, string?>? ScriptOfScene { get; set; }

    /// <summary>Whether the room runs the script of a character that an interior's own script places, as it does for the people the
    /// scene file declares (ENG-77).</summary>
    public Func<string, bool>? IsRoomScript { get; set; }

    /// <summary>Gives a text to the script of an interior, when that script is imported.</summary>
    public void SendScene(string scene, string text)
    {
        if (ScriptOfScene?.Invoke(scene) is { } script && _scripts.ContainsKey(script)) Send(SceneActor(scene, script), text);
    }

    // The interior as an actor, whose script starts at the first visit or the first text.
    private int SceneActor(string scene, string script) =>
        _actors.FirstOrDefault(actor => actor.Kind == QuestActorKind.Scene && !actor.IsRemoved &&
            actor.Scene.Equals(scene, StringComparison.OrdinalIgnoreCase))?.Handle ??
            Add(new QuestActor(World.NewHandle(), scene, QuestActorKind.Scene, scene) { ScriptName = script });

    /// <summary>The host has only now a model for an actor whose script already waits for its animation: the script goes on at the next
    /// step instead of after the time that stands for a clip nobody plays.</summary>
    public void ShowModel(QuestActor actor)
    {
        ArgumentNullException.ThrowIfNull(actor);
        foreach (Coroutine routine in _coroutines)
            if (routine.Natives.Actor == actor && !routine.IsPending) routine.Due = Now;
    }

    /// <summary>Delivers the entering object's handle to a live area's script.</summary>
    public void Enter(int areaHandle, int actorHandle)
    {
        if (Get(areaHandle)?.Script?.Enter is not { } enter) return;
        Record(FormattableString.Invariant($"Enter area={areaHandle} actor={actorHandle}"));
        enter(actorHandle);
    }

    /// <summary>Dialogue shared by the quest actors in this world.</summary>
    public Dialogue Dialogue { get; }

    /// <summary>The barter window a script opened with <c>DoTrade</c>.</summary>
    public QuestTrade Trade { get; }

    /// <summary>The repair window a script opened with <c>ChooseItem</c>.</summary>
    public QuestRepair Repair { get; }

    private ItemContainer? _loot;

    internal void RequestLoot(ItemContainer loot) => _loot = loot;

    /// <summary>The corpse stock a script asked to open with <c>Barter</c> (<c>WorkWithCorpse</c>), once; null when none is pending.
    /// The adapter shows it in the container window.</summary>
    public ItemContainer? TakeLootRequest()
    {
        ItemContainer? loot = _loot;
        _loot = null;
        return loot;
    }

    private PlayerPlacement? _teleport;

    internal void RequestTeleport(PlayerPlacement placement) => _teleport = placement;

    /// <summary>The place a quest script asked to move the player to, once; null when none is pending. The host changes the scene when it
    /// can: the request may come while a camera sequence is still closing (ENG-85).</summary>
    public PlayerPlacement? TakeTeleport()
    {
        PlayerPlacement? placement = _teleport;
        _teleport = null;
        return placement;
    }

    private QuestActor? _speaker;

    /// <summary>The outdoor or placed actor who talks, or null.</summary>
    public int? Speaker => _speaker?.Handle;

    /// <summary>Where the view goes for the talk and which way it looks, in scene units, as its script asked (CameraTransit).</summary>
    public (Vector3 Place, Vector3 Look)? TalkView { get; internal set; }

    internal void OpenDialogue(QuestActor actor)
    {
        _speaker = actor;
        Dialogue.Open();
    }

    internal void CloseDialogue()
    {
        Dialogue.Stop();
        _speaker = null;
        TalkView = null;
    }

    // The adapter discards the old clip's callback on StopAnimation. Resume the idle routine
    // after the conversation instead of leaving it suspended permanently.
    internal void InterruptAnimation(QuestActor actor)
    {
        foreach (Coroutine routine in _coroutines)
            if (routine.Natives.Actor == actor && routine != _fight && routine.IsPending && !routine.IsDialogue)
            {
                routine.IsPending = false;
                routine.Due = Now;
            }
    }

    /// <summary>Runs handler 0 of a live actor. The handle distinguishes actors with the same name.</summary>
    public bool Use(int handle, int user)
    {
        if (Dialogue.IsOpen || Trade.IsOpen || Get(handle) is not { CanUse: true, IsFighting: false } actor) return false;
        Record($"Use actor={handle} user={user}");
        if (actor is { IsDead: true, CorpseGroup: { } group }) return Dispatch(handle, group, 0, user);
        actor.Script!.Use!(user);
        return true;
    }

    /// <summary>Host outcome for actors without simulated health. Cannot bypass melee.</summary>
    public bool ResolvePlayerVictory(int handle)
    {
        if (Get(handle) is not { IsFightingPlayer: true, Health: null } actor) return false;
        actor.IsFightingPlayer = false;
        Record($"{actor.Name}: combat outcome=player_victory");
        return Dispatch(handle, -1, 41, ObjectRoom.PlayerHandle);
    }

    internal void FinishCombat(QuestActor actor, bool playerWon)
    {
        if (_fight == null || _fight.Natives.Actor != actor)
            throw new UnsupportedFormatException("No matching combat routine.");
        Coroutine fight = _fight;
        _fight = null;
        actor.IsFightingPlayer = false;
        actor.MovementTarget = null;
        fight.IsPending = false;
        fight.Due = Now;
        // R251 returns from R283 to the failure branch only when its opponent is gone.
        fight.IsFinished = playerWon;
        if (playerWon)
        {
            Record($"{actor.Name}: combat outcome=player_victory");
            if (!Dispatch(actor.Handle, -1, 41, ObjectRoom.PlayerHandle))
                throw new UnsupportedFormatException("Missing death handler.");
        }
        else Record($"{actor.Name}: combat outcome=player_defeat");
    }

    /// <summary>Delivers an event to one compiled handler table (-1 for outer handlers). Returns false for an
    /// absent actor, unknown binding or mismatched argument tags. No combat or group priority is inferred.</summary>
    public bool Dispatch(int handle, int group, int id, params object?[] arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        if (Get(handle)?.Script?.Dispatch is not { } dispatch) return false;
        Record($"Dispatch actor={handle} group={group} handler={id}");
        return dispatch(group, id, [.. arguments]);
    }

    internal void WaitForCamera(Action resume)
    {
        if (CameraMotion == null || IsWaitingForCamera)
            throw new UnsupportedFormatException("Expected a single playing camera.");
        _afterCamera = resume;
    }

    /// <summary>Resumes playback's caller once, on completion or on the registered key only.</summary>
    public bool FinishCamera(string? key = null)
    {
        if (_afterCamera is not { } resume || key != null && key != CameraKey) return false;
        _afterCamera = null;
        if (key != null) Record("Camera skipped");
        resume();
        return true;
    }

    /// <summary>Binds the factories by script file name. <paramref name="scriptOfExtras"/> returns the script an Extras
    /// file names, or null. <paramref name="loadOutdoorPoints"/> is called on the first outdoor locator request.</summary>
    public QuestWorld(WorldStart world, ScriptHost host, IReadOnlyDictionary<string, Func<ScriptHost, QuestNatives, QuestScript>> scripts,
        Func<string, string?> scriptOfExtras, Func<IReadOnlyList<ScenePoint>> loadOutdoorPoints, Action<string> trace)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(scripts);
        ArgumentNullException.ThrowIfNull(scriptOfExtras);
        ArgumentNullException.ThrowIfNull(loadOutdoorPoints);
        ArgumentNullException.ThrowIfNull(trace);
        Combat = new Combat(this);
        World = world;
        _random = new RecordedRandom(world.OtherSeed);
        Host = host;
        Dialogue = new Dialogue(host.Strings, trace, () => World.TalkInstead?.Invoke());
        Trade = new QuestTrade(this);
        Repair = new QuestRepair(this);
        Diary = new Diary(world, host);
        // ENG-43u: the codes the world and its quest actors send without values join the ones sent with values.
        host.WindowMessageSent += WindowMessages.Send;
        if (scripts.TryGetValue("weather.bin", out var weather))
            Weather = new TownWeather(this, weather);
        _scripts = scripts;
        _scriptOfExtras = scriptOfExtras;
        _loadOutdoorPoints = loadOutdoorPoints;
        _trace = trace;
    }

    /// <summary>The world weather script, absent from older local imports.</summary>
    public TownWeather? Weather { get; }

    /// <summary>The world services whose variables, doors and scene names the quests share.</summary>
    public WorldStart World { get; }

    /// <summary>The script host shared with the world.</summary>
    public ScriptHost Host { get; }

    /// <summary>Day-one quest entries shared with indoor NPCs.</summary>
    public Diary Diary { get; }

    /// <summary>The view of the map a script or the player left, or null before the first one.</summary>
    public MapFocus? MapView { get; set; }

    private bool _mapRequested;

    /// <summary>Whether a dialogue asked to show the map since the last call.</summary>
    public bool TakeMapRequest()
    {
        bool requested = _mapRequested;
        _mapRequested = false;
        return requested;
    }

    internal void RequestMap() => _mapRequested = true;

    internal void FocusMap(object?[] a)
    {
        // A locator the town lacks gives no position.
        if (a is [float x, float z, float or int]) MapView = new MapFocus(x, z, Convert.ToSingle(a[2], System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>Resolves the world's current marks, preserving missing positions and text as null.</summary>
    public IEnumerable<MapMarkLocation> LocateMarks()
    {
        foreach (MapMark mark in World.Marks.Values)
            yield return new MapMarkLocation(mark, WorldStart.FindLocator(OutdoorPoints, mark.Locator)?.Position,
                Host.Strings?.GetValueOrDefault(mark.TextId));
    }

    private readonly List<ItemChange> _itemMessages = [];

    /// <summary>Item notices requested by window messages 3 and 4, in delivery order.</summary>
    public IReadOnlyList<ItemChange> ItemMessages => _itemMessages;

    /// <summary>Every window message (item, stat, reputation, text, letter, diary, water and day notices), shared with ItemUse
    /// and fed by <see cref="Host"/> for the codes sent without values.</summary>
    public WindowMessageLog WindowMessages { get; } = new();

    internal void Notify(object? code, WorldVector values)
    {
        WindowMessages.Send(code, values);
        if (code is not (3 or 4) || values.Count != 2 || values.Get(1) is not int count || count <= 0) return;
        string? name = values.Get(0) switch
        {
            InventoryItem item => item.Name,
            int id => World.Inventory?.Catalog.FindById(id)?.Name,
            _ => null
        };
        if (name != null) _itemMessages.Add(new ItemChange(name, code is 3 ? count : -count));
    }

    /// <summary>Called after an actor was added and its script entry ran. The adapter shows it.</summary>
    public Action<QuestActor>? ActorAdded { get; set; }

    /// <summary>Called after a script removed an actor.</summary>
    public Action<QuestActor>? ActorRemoved { get; set; }

    /// <summary>Every actor ever added, in order, including removed ones.</summary>
    public IReadOnlyList<QuestActor> Actors => _actors;

    /// <summary>Every recorded request in order, while <see cref="KeepsRequests"/> is set.</summary>
    public IReadOnlyList<string> Requests => _requests;

    /// <summary>Whether <see cref="Requests"/> grows. Only checks and tests read it, so a played game turns it off: it would grow for
    /// as long as the game is open. The trace then loses only the routine steps of
    /// the scripts: rolls, waits and clips.</summary>
    public bool KeepsRequests { get; set; } = true;

    /// <summary>Natives a quest script called that are not modelled, by name and argument count, with their counts.
    /// Each also failed the run by name.</summary>
    public IReadOnlyDictionary<string, int> UnknownNatives => _unknownNatives;

    /// <summary>Script files named by an actor but not in the local import, with the number of actors that named them.</summary>
    public IReadOnlyDictionary<string, int> MissingScripts => _missingScripts;

    /// <summary>The live quest actor with this name, or null; the most recently added when several share it (the tutorial masks
    /// at Eva's gate and the pair <c>place_masks</c> adds later). Indoor residents, shopkeepers and idle people reuse model names and are keyed by handle.</summary>
    public QuestActor? Find(string name) =>
        _actors.LastOrDefault(actor => !actor.IsRemoved && !actor.IsCitizen && !actor.IsHouseholder && actor.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The live actor behind a handle, or null.</summary>
    public QuestActor? Get(int handle) => _actors.FirstOrDefault(actor => actor.Handle == handle && !actor.IsRemoved);

    /// <summary>Points of the main outdoor scene, read on first use.</summary>
    public IReadOnlyList<ScenePoint> OutdoorPoints => _outdoorPoints ??= _loadOutdoorPoints();

    /// <summary>Sends text to the text handler of a live actor, as the script's Trigger native does. A depth limit stops
    /// scripts that answer each other forever.</summary>
    public void Send(string name, string text)
    {
        ArgumentNullException.ThrowIfNull(name);
        QuestActor actor = Find(name) ?? throw new UnsupportedFormatException($"No outdoor actor named {name}.");
        Send(actor.Handle, text);
    }

    // Hypotheses for the original's streaming, in scene units: an actor behind the player's back unloads from the first distance on,
    // any actor from the second.
    private const float UnseenUnload = 2500;
    private const float FarUnload = 12000;

    /// <summary>Whether the player's camera can see an actor, from the host. Null while the host has no camera: only the distance
    /// counts then.</summary>
    public Func<QuestActor, bool>? IsInView { get; set; }

    /// <summary>Whether the player's camera can see somebody who stood at a place, from the host. Null while the host has no camera.</summary>
    public Func<Vector3, bool>? IsPlaceInView { get; set; }

    internal bool IsUnloaded(QuestActor actor)
    {
        if (World.PlayerScene is { } scene && !actor.Scene.Equals(scene, StringComparison.OrdinalIgnoreCase)) return true;
        if (PlayerPosition is not { } player || actor.Position is not { } at) return false;
        float distance = Flat(at - player);
        return distance > FarUnload || distance > UnseenUnload && IsInView?.Invoke(actor) == false;
    }

    // A quest removes its stationary actors when it is done with them (quest_d1_01 "remove_masks", as soon as the player has talked
    // to both). In sight, that would make them vanish in the player's face: they stay until they unload.
    internal void RemoveUnseen(int handle)
    {
        if (Get(handle) is { Kind: QuestActorKind.Stationary, IsScripted: true } actor && _playerPosition != null && !IsUnloaded(actor))
        {
            actor.IsLeaving = true;
            Record($"RemoveActor {actor.Name} handle={handle} waits_for_unload");
        }
        else Remove(handle);
    }

    // Methods of their own: a lambda inside the loop of Unload would ask for memory for every actor and step.
    private bool HasQuestMask(string name) =>
        _actors.Any(other => other.Name == name && other.ScriptName is "quest_d1_01_birdmask.bin" or "quest_d1_01_whitemask.bin");

    // The tutorial masks at Eva's gate run their own "cleanup" after the talk and then wait for handler 6, which removes them
    // (R508); so do the others that were told "cleanup" while loaded. The handler does nothing before that, so it is sent once
    // per absence.
    private void Unload()
    {
        for (int i = 0; i < _actors.Count; i++)
        {
            QuestActor actor = _actors[i];
            // Ours (2026-12-26): the pair at Eva's gate and the one Maria sends for are the same two. Whoever was not
            // spoken to at the gate waits there for ever in the original.
            if (!actor.IsRemoved && actor.ScriptName is "tutorial_mask1.bin" or "tutorial_mask2.bin" && IsUnloaded(actor) && HasQuestMask(actor.Name))
            {
                Remove(actor.Handle);
                if (Find($"tutorial_light_{actor.ScriptName[13]}") is { IsRemoved: false } light) Remove(light.Handle);
            }
            // Ours (2026-12-26): the two figures of the scene at the fire go when only that scene removes them and it can
            // play no more. The original leaves them for who reached the Kains by another way.
            if (!actor.IsRemoved && actor.Name is "cs_d1q01_morlok" or "cs_d1q01_worker" && IsUnloaded(actor) &&
                _actors.Any(other => other.Name == "d1q01_trigger" && other.IsRemoved)) Remove(actor.Handle);
            // Whoever leaves the tavern in the middle of the fight with the butcher loses him and the errand (his group 4, R945).
            if (!actor.IsRemoved && !actor.IsDead && _fight?.Natives.Actor == actor && World.PlayerScene != null && !Combat.IsPlayerDead &&
                !actor.Scene.Equals(World.PlayerScene, StringComparison.OrdinalIgnoreCase))
            {
                Dispatch(actor.Handle, 4, 6);
                continue;
            }
            // Handler 6 of the running Morlok (R1940) removes him: he is gone once the player has entered a house. Ours: not by distance
            // as the others, or he would leave behind whoever follows him slowly.
            if (!actor.IsRemoved && actor.ScriptName == Combat.RunnerScript && World.PlayerScene is { } place)
            {
                if (actor.Scene.Equals(place, StringComparison.OrdinalIgnoreCase)) actor.WasLoaded = true;
                else if (actor.WasLoaded)
                {
                    actor.WasLoaded = false;
                    Dispatch(actor.Handle, -1, 6);
                }
            }
            if (actor.IsRemoved || actor.IsAmbient || actor.Script == null || !actor.IsLeaving && !actor.IsCleanupRequested &&
                actor.ScriptName?.StartsWith("tutorial_mask", StringComparison.Ordinal) != true && !actor.IsBurnWitness) continue;
            if (!IsUnloaded(actor)) actor.IsUnloadSent = false;
            else if (actor.IsLeaving) Remove(actor.Handle);
            else if (!actor.IsUnloadSent)
            {
                actor.IsUnloadSent = true;
                // The agony script's inner unload handler also waits for a reload. Cleanup needs only its outer removal.
                if (actor.ScriptName == "quest_b1_02_agony.bin" || !Dispatch(actor.Handle, actor.Script.EntryGroup, 6))
                    Dispatch(actor.Handle, -1, 6);
            }
        }
    }

    /// <summary>Drops every routine of an actor, for its death.</summary>
    internal void StopRoutines(QuestActor actor)
    {
        foreach (Coroutine routine in _coroutines)
            if (routine.Natives.Actor == actor && routine != _fight) routine.IsFinished = true;
        _timers.RemoveAll(timer => timer.Actor == actor);
    }

    /// <summary>Lets an actor's routines go on after a fight, once the given seconds have passed. A wait for a clip that the fight
    /// replaced is over.</summary>
    internal void ResumeRoutines(QuestActor actor, double seconds)
    {
        InterruptAnimation(actor);
        foreach (Coroutine routine in _coroutines)
            if (routine.Natives.Actor == actor && !routine.IsPending) routine.Due = Math.Max(routine.Due, Now + seconds);
    }

    /// <summary>Runs every waiting actor script whose wait ends within <paramref name="seconds"/>, in time order. A wait for an
    /// animation ends when the adapter says so, or after <see cref="DefaultAnimationSeconds"/> when none plays it.</summary>
    public void Advance(double seconds)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(seconds);
        double end = Now + seconds;
        // A time skip only displays the last frame. Resume each due flicker once,
        // avoiding thousands of invisible colour changes against the script step limit.
        foreach (Coroutine routine in _coroutines)
            if (routine.Natives.Actor.ScriptName == "light_fire.bin" && routine.Due < end) routine.Due = end;
        Unload();
        // The timers of a fighting actor, and of the people of a house the player is not in, wait with their routines.
        foreach (ActorTimer paused in _timers)
            if ((paused.Actor.IsDiverted || IsAway(paused.Actor)) && paused.Due <= end) paused.Due = end + paused.Period;
        UpdateStreets();
        UpdateSense();
        Combat.UpdateReach();
        UpdateFright();
        FollowPlayer();
        Finds?.Walk();
        int steps = 0;
        while (true)
        {
            Coroutine? next = null;
            foreach (Coroutine candidate in _coroutines)
                if (!candidate.IsFinished && !candidate.IsPending && candidate.Natives.Actor != _speaker && !candidate.Natives.Actor.IsDiverted &&
                    (!candidate.Natives.Actor.IsDoberman || candidate.Natives.Actor.Scene.Equals(World.PlayerScene, StringComparison.OrdinalIgnoreCase)) &&
                    !IsAway(candidate.Natives.Actor) &&
                    (!candidate.IsWalking || candidate.Natives.Actor.MovementTarget == null) &&
                    candidate.Due <= end && (next == null || candidate.Due < next.Due)) next = candidate;
            ActorTimer? timer = null;
            foreach (ActorTimer candidate in _timers)
                if (candidate.Due <= end && (timer == null || candidate.Due < timer.Due)) timer = candidate;
            if (Combat.Due is double due && due <= end && (next == null || due < next.Due) && (timer == null || due < timer.Due))
            {
                Now = due;
                Combat.Step();
                continue;
            }
            if (next == null && timer == null) break;
            if (++steps > 100_000) throw new UnsupportedFormatException("Too many actor script steps in one advance.");
            // A coroutine due at the same time as a timer goes first.
            if (next != null && (timer == null || next.Due <= timer.Due))
            {
                Now = Math.Max(Now, next.Due);
                Step(next);
                continue;
            }
            Now = Math.Max(Now, timer!.Due);
            timer.Due += timer.Period;
            if (timer.Actor.IsRemoved) _timers.Remove(timer);
            else if (timer.Group is int group)
            {
                if (!Dispatch(timer.Actor.Handle, group, 7, timer.Id))
                    throw new UnsupportedFormatException("Missing actor group timer handler.");
            }
            else if (timer.Actor.Script?.Timer is { } fire)
            {
                Record($"{timer.Actor.Name}: Timer {timer.Id}");
                fire(timer.Id);
            }
        }
        Now = end;
        _coroutines.RemoveAll(c => c.IsFinished);
    }

    // The original unloads the people of a house with it: their handlers 6 and 5 stop the idle routine and start it again.
    // The bulls have the same two handlers. Seventeen of them idling unseen made nine tenths of the steps of a night indoors (ENG-84).
    private bool IsAway(QuestActor actor) =>
        (actor.IsHouseholder || actor.IsBull || actor.ScriptName is "quest_b1_02_agony.bin" or "quest_b1_02_worker.bin") && !actor.Scene.Equals(World.PlayerScene, StringComparison.OrdinalIgnoreCase);

    internal void SetTimer(QuestActor actor, int id, double period, int? group = null)
    {
        if (!double.IsFinite(period) || period <= 0) throw new UnsupportedFormatException("Expected a positive timer period.");
        _timers.RemoveAll(t => t.Actor == actor && t.Id == id);
        _timers.Add(new ActorTimer(actor, id, period) { Due = Now + period, Group = group });
    }

    internal void KillTimer(QuestActor actor, int id) => _timers.RemoveAll(t => t.Actor == actor && t.Id == id);

    internal void Start(QuestNatives natives, IEnumerable<QuestWait> routine)
    {
        var coroutine = new Coroutine(natives, routine.GetEnumerator()) { Due = Now };
        _coroutines.Add(coroutine);
        Step(coroutine);
    }

    // Runs to the next wait. A script that stops on an unmodelled form ends alone: the request log names why.
    private void Step(Coroutine coroutine)
    {
        coroutine.IsWalking = false;
        try
        {
            while (coroutine.Steps.MoveNext())
            {
                QuestWait wait = coroutine.Steps.Current;
                if (wait.UntilCombatOutcome)
                {
                    QuestActor actor = coroutine.Natives.Actor;
                    if (actor.ScriptName == "quest_d1_03_butcher.bin")
                    {
                        Combat.Start(actor);
                        _fight = coroutine;
                        coroutine.IsPending = true;
                    }
                    else coroutine.IsFinished = true;
                    actor.IsFightingPlayer = true;
                    return;
                }
                if (wait.UntilCameraEnd)
                {
                    coroutine.IsPending = true;
                    WaitForCamera(() =>
                    {
                        coroutine.IsPending = false;
                        Step(coroutine);
                    });
                    return;
                }
                if (wait.UntilArrival)
                {
                    coroutine.IsWalking = true;
                    return;
                }
                if (wait.DialogueReply is { } reply)
                {
                    coroutine.IsPending = true;
                    coroutine.IsDialogue = true;
                    Dialogue.Bind(reply, () =>
                    {
                        coroutine.IsPending = false;
                        coroutine.IsDialogue = false;
                        Step(coroutine);
                    });
                    return;
                }
                if (!wait.UntilAnimationEnd)
                {
                    if (wait.Seconds <= 0) continue;
                    coroutine.Due = Now + wait.Seconds;
                    return;
                }
                if (coroutine.Natives.Animation.Requested == null)
                {
                    coroutine.Due = Now + DefaultAnimationSeconds;
                    return;
                }
                coroutine.IsPending = true;
                coroutine.Natives.Animation.WaitForEnd(() =>
                {
                    coroutine.IsPending = false;
                    coroutine.Due = Now;
                }, wait.Arguments ?? []);
                if (coroutine.IsPending) return;
            }
            coroutine.IsFinished = true;
        }
        catch (UnsupportedFormatException error)
        {
            coroutine.IsFinished = true;
            if (coroutine.Natives.Actor == _speaker) CloseDialogue();
            // A timer repeats a stop every period: say each reason once per actor.
            if (_stopped.Add((coroutine.Natives.Actor.Handle, error.Message)))
                Record($"{coroutine.Natives.Actor.Name}: script stopped: {error.Message}");
        }
        finally
        {
            if (coroutine.IsFinished) coroutine.Natives.Actor.IsAlarmed = false;
        }
    }

    internal double NextRandom() => _random.NextDouble();

    private sealed class ActorTimer(QuestActor actor, int id, double period)
    {
        internal QuestActor Actor { get; } = actor;
        internal int Id { get; } = id;
        internal double Period { get; } = period;
        internal double Due { get; set; }
        internal int? Group { get; init; }
    }

    private sealed class Coroutine(QuestNatives natives, IEnumerator<QuestWait> steps)
    {
        internal QuestNatives Natives { get; } = natives;
        internal IEnumerator<QuestWait> Steps { get; } = steps;
        internal double Due { get; set; }
        internal bool IsPending { get; set; }
        internal bool IsWalking { get; set; }
        internal bool IsDialogue { get; set; }
        internal bool IsFinished { get; set; }
    }

    /// <summary>Adds placed actors once per scene, including across removals and restores. Returns the number added.</summary>
    public int AddSceneActors(IEnumerable<ScenePlacedActor> declared, string scene = WorldStart.OutdoorScene)
    {
        ArgumentNullException.ThrowIfNull(declared);
        ArgumentNullException.ThrowIfNull(scene);
        int added = 0;
        foreach (ScenePlacedActor item in declared)
        {
            // The idle people of a house share their name and their Extras: only the point tells them apart.
            if (_actors.Any(actor => actor.Name == item.Name && actor.Extras == item.Extras && actor.Scene == scene &&
                (!actor.IsHouseholder || actor.Point == item.Point))) continue;
            Add(new QuestActor(World.NewHandle(), item.Name, QuestActorKind.Placed, scene)
            {
                Point = item.Point,
                Extras = item.Extras,
                ScriptName = item.Script,
                Position = item.Position,
                Direction = item.Direction
            });
            added++;
        }
        return added;
    }

    internal int AddBlank(string scene, string name, string script)
    {
        // world_burah asks twice, at startup and at 11. Hypothesis: one named quest owns both requests.
        if (script == "quest_b1_05.bin" && Find(name) is { Kind: QuestActorKind.Blank } existing)
            return existing.Handle;
        return Add(new QuestActor(World.NewHandle(), name, QuestActorKind.Blank, scene) { ScriptName = script });
    }

    internal int Add(QuestActor actor)
    {
        if (_actors.Count >= MaxActors) throw new UnsupportedFormatException("Too many outdoor actors.");
        if (_restoring != null && Adopt(actor)) return actor.Handle;
        _actors.Add(actor);
        if (actor.Position is { } position && actor.Point == null && position != Vector3.Zero)
            actor.Point = OutdoorPoints.FirstOrDefault(point => point.Position == position)?.Name;
        if (!actor.IsAmbient)
            Record(string.Create(CultureInfo.InvariantCulture,
            $"Add {actor.Kind} {actor.Name} handle={actor.Handle} scene={actor.Scene} point={actor.Point ?? "none"} position={Show(actor.Position)} extras={actor.Extras ?? "none"} script={actor.ScriptName ?? "none"}"));
        if (actor.ScriptName is { } script)
        {
            if (script is QuestNatives.BurnScript or QuestNatives.BonfireScript)
            {
                var natives = new QuestNatives(this, actor);
                actor.Script = script == QuestNatives.BurnScript ? natives.CreateBurnScene() : natives.CreateBonfire();
                actor.Script.Entry();
            }
            else if (_scripts.TryGetValue(script, out var create))
            {
                actor.Script = create(Host, new QuestNatives(this, actor));
                // Indoor residents currently run the theft handler only, without the ambient AI loop.
                // The entry of a house draws lots for its tables: a save already has what it placed and what is left of it.
                if (!actor.IsCitizen && !(actor.IsHouse && _restoring != null)) actor.Script.Entry();
            }
            else if (IsRoomScript?.Invoke(script) == true) Record($"Script {script} of {actor.Name} runs in the room");
            else
            {
                _missingScripts[script] = _missingScripts.GetValueOrDefault(script) + 1;
                Record($"Script {script} of {actor.Name} is not imported");
            }
        }
        ActorAdded?.Invoke(actor);
        return actor.Handle;
    }

    /// <summary>The properties of an Extras file by name, for the scripts that ask for their own (ENG-74), or of a scene file (ENG-79).</summary>
    public Func<string, IReadOnlyDictionary<string, object>>? PropertiesOf { get; set; }

    internal string? ScriptOf(string extras) => _scriptOfExtras(extras);

    internal void Send(int handle, string text)
    {
        QuestActor? actor = Get(handle);
        Record($"Trigger actor={actor?.Name ?? handle.ToString(CultureInfo.InvariantCulture)} text={text}");
        // About thirty scripts send "cleanup" to the actors they placed. The actor's own handler then asks IsLoaded and removes
        // itself when the answer is false (see QuestNatives).
        // The figures of a cutscene leave the same way when they are told "remove" (ENG-85).
        if (actor != null && (text == "cleanup" || text == "remove" && actor.ScriptName is "cs_play_all.bin" or "cs_play_all_lsh.bin")) actor.IsCleanupRequested = true;
        // cs_play_all_trigger R4, through its first Hold. The importer cannot yet resume that
        // non-terminal Hold. Only bridge this request when the model script is absent from the import.
        if (actor is { Kind: QuestActorKind.Scripted, Script: null, ScriptName: "cs_play_all_trigger.bin" } &&
            text == "play" && !actor.IsAnimationRequested)
        {
            new QuestNatives(this, actor).Call("PlayAnimation", []);
            Host.Hold();
            return;
        }
        // The injured worker receives cleanup in the outer table, outside its animation group.
        if (actor?.ScriptName == "quest_b1_02_agony.bin" && text == "cleanup")
        {
            Dispatch(handle, -1, 26, text);
            return;
        }
        if (actor?.Script?.Receive is not { } receive) return;
        if (_sendDepth >= MaxSendDepth) throw new UnsupportedFormatException("Quest texts nest too deeply.");
        _sendDepth++;
        try { receive(text); }
        finally { _sendDepth--; }
    }

    internal void Remove(int handle)
    {
        if (Get(handle) is not { } actor)
        {
            Record($"RemoveActor handle={handle} found=False");
            return;
        }
        actor.IsRemoved = true;
        if (_fight?.Natives.Actor == actor)
        {
            _fight = null;
            actor.IsFightingPlayer = false;
        }
        _enabledObjects.Remove(handle);
        if (_speaker == actor) CloseDialogue();
        _timers.RemoveAll(t => t.Actor == actor);
        _coroutines.RemoveAll(c => c.Natives.Actor == actor);
        if (!actor.IsAmbient) Record($"RemoveActor {actor.Name} handle={handle}");
        ActorRemoved?.Invoke(actor);
    }

    // The people an interior's script places come and go with every visit: nothing refers to them afterwards.
    internal void Forget(int handle)
    {
        Remove(handle);
        _actors.RemoveAll(actor => actor.Handle == handle);
        _stopped.RemoveWhere(item => item.Handle == handle);
    }

    internal void NoteUnknown(string key) => _unknownNatives[key] = _unknownNatives.GetValueOrDefault(key) + 1;

    internal void Record(string text)
    {
        if (KeepsRequests) _requests.Add(text);
        _trace(text);
    }

    private static string Show(Vector3? value) => value is { } v ? FormattableString.Invariant($"{v}") : "none";
}
