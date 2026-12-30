using System.Globalization;
using System.Numerics;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Scenes;

namespace OpenPathologic.Runtime;

/// <summary>Native services for the script of one outdoor actor, owned by its <see cref="QuestWorld"/>. Not thread-safe.
/// Arguments are the script's descriptors in declaration order and outputs are written back, as in
/// <see cref="WorldStart"/>. Variables, doors and scene names go to the world services. A native without evidence is
/// counted in <see cref="QuestWorld.UnknownNatives"/> and fails by name; no effect is invented. ENG-33 D1-H1.</summary>
public sealed partial class QuestNatives
{
    private const int MaxLoopIterations = 1_000_000;
    private readonly QuestWorld _quests;
    private readonly QuestActor _actor;
    private readonly Random? _flicker;
    private IEnumerable<QuestWait>? _held;
    private int _loopCount;
    private ItemNatives? _items;
    internal TownWeather? Weather { get; init; }

    internal QuestNatives(QuestWorld quests, QuestActor actor)
    {
        _quests = quests;
        _actor = actor;
        // Two draws and a sleep every ~90 ms per ambient light would otherwise fill both
        // the saved gameplay random history and the request log with purely visual changes.
        // Fire lights and street citizens draw from their own sequence: the shared one is saved and drives the quests.
        // So do the people who live indoors: the hour of the first visit gives each shop goods of its own.
        if (actor.IsAmbientFireLight || actor.IsStroller) _flicker = new Random(actor.Handle);
        else if (actor.IsHouseholder || actor.IsHouse) _flicker = new Random(actor.Handle + (int)quests.Host.Clock.Elapsed.TotalSeconds);
    }

    /// <summary>CameraWaitForPlayFinish retains the compiled handler's continuation for the host.</summary>
    public void WaitForCamera(Action resume)
    {
        ArgumentNullException.ThrowIfNull(resume);
        _quests.WaitForCamera(resume);
        Record("CameraWaitForPlayFinish");
    }

    /// <summary>The CameraWaitForPlayFinish native of a coroutine. A conversation's camera (CameraTransit) does not move here, and
    /// there is nothing to wait for.</summary>
    public QuestWait AwaitCamera()
    {
        Record("CameraWaitForPlayFinish");
        return new QuestWait(0, UntilCameraEnd: _quests.CameraMotion != null);
    }

    /// <summary>Whether the video the script asked for is still on.</summary>
    public bool IsPlayingMovie => _quests.Movie != null;

    /// <summary>Quest actor that owns this script.</summary>
    public QuestActor Actor => _actor;

    /// <summary>Animation operations for this actor. The adapter owns the playback state.</summary>
    public ScriptAnimation Animation => _actor.Animation;

    /// <summary>Suspends the challenger until the fight ends.</summary>
    public QuestWait RequestCombat(object? player, object? enemy)
    {
        if (!Equals(player, ObjectRoom.PlayerHandle) || !Equals(enemy, Actor.Handle) ||
            Actor.IsFightingPlayer || Actor.IsDead)
            throw new UnsupportedFormatException("Expected a live enemy challenging the player.");
        Record($"SendPlayerEnemy player={Show(player)} enemy={Show(enemy)}");
        return new QuestWait(0, UntilCombatOutcome: true);
    }

    /// <summary>Schedules a timer in the calling group for actors with multiple handler 7 tables.</summary>
    public void SetGroupTimer(int group, int id, float periodSeconds) =>
        _quests.SetTimer(Actor, id, periodSeconds, group);

    /// <summary>Reports the available optional player methods probed by combat and death scripts.</summary>
    public bool HasMethod(object? receiver, string name, int argumentCount) =>
        Actor.IsSalesman && Equals(receiver, Actor.Handle) && (name, argumentCount) is ("HasProperty", 2) ||
        Equals(receiver, ObjectRoom.PlayerHandle) && (name, argumentCount) is ("@GetEyesHeight" or "IsDead", 1) or ("HasProperty", 2);

    /// <summary>Suspends a compiled handler at WaitForAnimEnd until the adapter completes playback.</summary>
    public void WaitForAnimEnd(Action resume, params object?[] arguments) => Animation.WaitForEnd(resume, arguments);

    /// <summary>Starts a compiled actor routine (the entry or a text handler) as a coroutine of the world scheduler. It runs
    /// to its first wait now and continues from <see cref="QuestWorld.Advance"/>.</summary>
    public void Run(IEnumerable<QuestWait> routine)
    {
        ArgumentNullException.ThrowIfNull(routine);
        _quests.Start(this, routine);
    }

    /// <summary>Retains a single entry continuation until the timer handler explicitly calls StopGroup0.</summary>
    public void Hold(IEnumerable<QuestWait> continuation)
    {
        ArgumentNullException.ThrowIfNull(continuation);
        if (_held != null) throw new UnsupportedFormatException("An actor entry is already suspended.");
        _held = continuation;
        _quests.Host.Hold();
    }

    /// <summary>The Sleep native: a wait of the given seconds (the unit is a hypothesis; the second argument of Sleep/2 is ignored).</summary>
    public QuestWait Sleep(object? seconds)
    {
        double value = Convert.ToDouble(seconds, CultureInfo.InvariantCulture);
        if (RecordsSteps && _flicker == null) Record(FormattableString.Invariant($"Sleep {value:0.###}"));
        return new QuestWait(value);
    }

    /// <summary>sync/1 yields one simulation step and supplies the same interval to the caller in seconds.</summary>
    public static QuestWait Sync(out object? elapsed)
    {
        // Hypothesis: use a fixed frame for particle integration, independent of rendering and time skips.
        const float seconds = 1f / 60;
        elapsed = seconds;
        return new QuestWait(seconds);
    }

    /// <summary>The WaitForAnimEnd native of a coroutine: waits for the end of the animation the actor started.</summary>
    public QuestWait AwaitAnimation(params object?[] arguments)
    {
        if (RecordsSteps) Record("WaitForAnimEnd");
        return new QuestWait(0, UntilAnimationEnd: true, arguments);
    }

    /// <summary>Suspends the dialogue animation loop until the last reply sets its group flag.</summary>
    public QuestWait AwaitDialogue(Func<int, int, bool> reply)
    {
        ArgumentNullException.ThrowIfNull(reply);
        if (!_quests.Dialogue.IsOpen) throw new UnsupportedFormatException("Expected an open actor dialogue.");
        return new QuestWait(0, DialogueReply: reply);
    }

    /// <summary>Runs handler 11 synchronously, as required by the dialogue panel.</summary>
    public void Reply(IEnumerable<QuestWait> routine)
    {
        ArgumentNullException.ThrowIfNull(routine);
        if (Actor.IsRemoved) throw new UnsupportedFormatException("The speaker has been removed.");
        using IEnumerator<QuestWait> steps = routine.GetEnumerator();
        if (steps.MoveNext()) throw new UnsupportedFormatException("A dialogue reply cannot suspend.");
    }

    /// <summary>Runs one direct native.</summary>
    public void Call(string name, object?[] arguments)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(arguments);
        object?[] a = arguments;
        if (Weather != null)
        {
            Weather.Call(name, a);
            return;
        }
        // No root displacement for the backward jump. The clip adapter may supply a real offset.
        if (name == "GetAnimationOffset" && a is [_, "all", "bjump"]) a[0] = Vector3.Zero;
        if (name == "HasAnimation" && a.Length == 3 && Animation.Requested == null && _quests.ClipsOf?.Invoke(_actor) is { } clips)
        {
            a[0] = a[1] is "all" && a[2] is string clip && clips.Contains(clip);
            if (RecordsSteps) Record($"HasAnimation {Show(a[2])} result={a[0]}");
            return;
        }
        if (name == "GetSecondaryAnimationType" && a.Length == 1) a[0] = 0;
        if (Animation.TryCall(name, a))
        {
            if (name == "PlayAnimation") _actor.IsAnimationRequested = true;
            if (name == "StopAnimation") _quests.InterruptAnimation(_actor);
            if (RecordsSteps) Record(name is "PlayAnimation" && a.Length > 0 ? $"PlayAnimation {string.Join('/', a.Select(Show))}" : name);
            // Only the single-group timer pattern binds a continuation. Consume it before
            // running the script, even if another signal arrives during its final sleep.
            if (name == "StopGroup0" && _held is { } continuation)
            {
                _held = null;
                if (!Actor.IsRemoved) Run(continuation);
            }
            return;
        }
        if (Items?.TryCall(name, a) == true) return;
        if (TryTradeCall(name, a) || TryRepairCall(name, a)) return;
        if (TrySoundCall(name, a)) return;
        if (TryMovementCall(name, a) || TryTalkCall(name, a) || TryFightCall(name, a) || TryActorsCall(name, a)) return;
        switch (name, a.Length)
        {
            case ("ClearSubContainer", 1) when (Actor.IsDoberman || Actor.IsFighter) && a[0] is 0:
                _items = null; // These Extras have no initial stock. Recreate the empty stock on the next call.
                Record("ClearSubContainer 0");
                break;
            case ("AddItem", 3 or 4) when (Actor.IsDoberman || Actor.IsFighter) && a[1] is string item && a[2] is 0 && Items is { } stock:
                object?[] named = [null, item];
                stock.TryCall("GetInvItemByName", named);
                object?[] add = [false, named[0], 0, a.Length == 4 ? a[3] : 1];
                stock.TryCall("AddItem", add);
                a[0] = add[0];
                break;
            // Street citizens (ENG-41a): a random point of the town's walk graph around the citizen (output point, centre, radius,
            // output flag), and the path to it. The host walks the actor over the graph; the path only has to exist.
            // A street citizen carries no loot here (hypothesis: the original drops it on death; not implemented).
            case ("ClearSubContainer", 1) or ("AddItem", 3 or 4) when Actor.IsStroller:
                break;
            case ("GetBrightness", 1) when Actor.IsAmbient && Actor.ScriptName == "grabitel.bin":
                a[0] = 1f;
                break;
            // Each call returns an independent set of actor handles through its sole output slot.
            case ("CreateObjectSet", 1):
                a[0] = new HashSet<int>();
                break;
            case ("IsExisting3DSound", 2):
                a[0] = false; // No combat audio bank bound.
                RecordSound($"IsExisting3DSound {Show(a[1])} result=False");
                break;
            case ("PlayGlobalMusic", 1) when Actor.Kind == QuestActorKind.Scene:
                RecordSound($"PlayGlobalMusic {Show(a[0])}");
                _quests.PlayMusic?.Invoke(Text(a[0]));
                break;
            // The store's counters and achievements do not exist here: a counter always reads zero.
            case ("GetStat", 2): a[1] = 0; break;
            case ("SetStat", 2): Record($"SetStat {Show(a[0])} {Show(a[1])}"); break;
            case ("UnlockAchievement", 1): _quests.World.Call(name, a); break;
            // Result, value and count of bits to the left.
            case ("shift", 3) when a[1] is int bits && a[2] is int count and >= 0 and < 32:
                a[0] = bits << count;
                break;
            case ("PlayGlobalMusic", 1):
                RecordSound($"PlayGlobalMusic {Show(a[0])}");
                break;
            case ("GetProperty", 2) when a[0] is "health" && Actor.Health is float health:
                a[1] = health;
                break;
            case ("HasProperty", 2) when Actor.IsHouseRat && a[0] is string probed:
                a[1] = Properties?.ContainsKey(probed) == true;
                break;
            case ("GetProperty", 2) when (Actor.IsSalesman || Actor.IsHouseRat) && a[0] is string asked && Properties?.GetValueOrDefault(asked) is { } known:
                a[1] = known;
                break;
            case ("GetProperty", 2) when Actor.ScriptName == QuestWorld.ItemScript && a[0] is "Item":
                a[1] = Properties?.GetValueOrDefault("Item") as string ?? throw new UnsupportedFormatException("An outdoor item names no item.");
                break;
            case ("GetProperty", 2) when Actor.IsHouse && a[0] is string asked && _quests.PropertiesOf?.Invoke(Actor.Scene).GetValueOrDefault(asked) is { } known:
                a[1] = known;
                break;
            case ("CreateIntVector" or "CreateFloatVector" or "CreateObjectVector" or "CreateStringVector", 1):
                _quests.World.Call(name, a);
                break;
            case ("RumblePlay", 2):
                _quests.RumbleRequested?.Invoke(Convert.ToSingle(a[0], CultureInfo.InvariantCulture), Convert.ToInt32(a[1], CultureInfo.InvariantCulture));
                break;
            // The item notice (kind 3 received, 4 removed; item ID and count). The inventory log already says what changed.
            case ("SendWorldWndMessage", 2) when a[1] is WorldVector messages:
                _quests.Notify(a[0], messages);
                Record($"SendWorldWndMessage {Show(a[0])} {string.Join(',', Enumerable.Range(0, messages.Count).Select(i => Show(messages.Get(i))))}");
                break;
            // The particle handle and base colour are symbolic. SetColor records a multiplier of the original light.
            case ("FindParticleSystem", 2):
                a[1] = new ParticleSystem(Text(a[0]));
                Record($"FindParticleSystem {Show(a[0])}");
                break;
            case ("GetColor", 1):
                a[0] = Vector3.One;
                Record(name);
                break;
            case ("SetColor", 1) when a[0] is Vector3 color:
                _actor.LightScale = color;
                break;
            case ("PlayAnimation", 0):
                _actor.IsAnimationRequested = true;
                Record(name);
                break;
            // Result and bound: an integer below the bound, or a real number between the bounds (none: below one). The seed is fixed.
            case ("irand", 2):
                a[0] = (int)((_flicker?.NextDouble() ?? _quests.NextRandom()) * Math.Max(Convert.ToInt32(a[1], CultureInfo.InvariantCulture), 1));
                if (RecordsSteps) Record($"irand {Show(a[1])} value={Show(a[0])}");
                break;
            // Result, weights and names: one of the names, as often as its weight says (hypothesis, from the name and the arguments).
            case ("RandOneOf", >= 3) when a.Length % 2 == 1:
                a[0] = WorldStart.Choose(a.AsSpan(1), _flicker?.NextDouble() ?? _quests.NextRandom());
                Record($"RandOneOf value={Show(a[0])}");
                break;
            // Two results: a direction of length one on the floor (hypothesis).
            case ("RandVec2D", 2):
                (float z, float x) = MathF.SinCos((float)(_flicker?.NextDouble() ?? _quests.NextRandom()) * MathF.Tau);
                (a[0], a[1]) = (x, z);
                break;
            case ("rand", 1 or 2 or 3):
                float low = a.Length == 3 ? Convert.ToSingle(a[1], CultureInfo.InvariantCulture) : 0;
                float high = a.Length == 1 ? 1 : Convert.ToSingle(a[^1], CultureInfo.InvariantCulture);
                a[0] = low + (float)(_flicker?.NextDouble() ?? _quests.NextRandom()) * (high - low);
                if (RecordsSteps && _flicker == null) Record($"rand {low:0.###} {high:0.###} value={Show(a[0])}");
                break;
            case ("IsPlayerActor", 2):
                a[1] = a[0] is int actor && actor == ObjectRoom.PlayerHandle;
                Record($"IsPlayerActor result={a[1]}");
                break;
            case ("sync", 0):
                Record(name);
                break;
            // The container window is not modelled (as for ObjectNatives): the first use moves everything the actor's Extras list
            // into the player's items. Hypothesis for the window's transfer; the original lets the player pick.
            case ("Barter" or "WorkWithCorpse", 1):
                Barter(a[0]);
                break;
            // Every idle iteration of the masks and the patrol ends with it; no effect is known beyond the name.
            // The ID and the period in seconds. The timer repeats until KillTimer, and fires the actor's handler 7 with the ID
            // (patrol: ID 10, period 1, killed when the player leaves).
            case ("SetTimer", 2):
                _quests.SetTimer(_actor, Convert.ToInt32(a[0], CultureInfo.InvariantCulture), Convert.ToDouble(a[1], CultureInfo.InvariantCulture));
                Record($"SetTimer {Show(a[0])} {Show(a[1])}");
                break;
            case ("KillTimer", 1):
                _quests.KillTimer(_actor, Convert.ToInt32(a[0], CultureInfo.InvariantCulture));
                Record($"KillTimer {Show(a[0])}");
                break;
            // The name of a geometry of the actor's own model and the result (powder: "object", then Enable on the result;
            // the literal is pushed after the result slot, so it is the first descriptor). The runner has no model for it, so
            // the name is returned as a handle and the requests on it are recorded.
            case ("FindGeometry", 2):
                a[1] = new Geometry(Text(a[0]));
                Record($"FindGeometry {Text(a[0])}");
                break;
            case ("GetVariable" or "SetVariable" or "TriggerWorld", 2): _quests.World.Call(name, a); break;
            case ("GetDiaryRoot", 1) or ("CreateDiaryEntry", 4) or ("SetDiarySection", 1): _quests.Diary.Call(name, a); break;
            default:
                _quests.NoteUnknown(string.Create(CultureInfo.InvariantCulture, $"{name}/{a.Length}"));
                throw new UnsupportedFormatException($"Unsupported quest native {name}/{a.Length}.");
        }
    }

    /// <summary>Runs one method: a scene adds a stationary actor, an outdoor handle is removed or sets a property, and
    /// everything else (door properties, scene state) goes to the world services.</summary>
    public void Method(string name, object? receiver, object?[] arguments)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(arguments);
        object?[] a = arguments;
        if (_quests.Diary.TryMethod(name, receiver, a)) return;
        if (a is ["noaccess", ..] && receiver is int id && id == ObjectRoom.PlayerHandle)
        {
            switch (name, a.Length)
            {
                case ("HasProperty", 2): a[1] = _quests.PlayerNoAccess.HasValue; break;
                case ("GetProperty", 2): a[1] = _quests.PlayerNoAccess ?? 0; break;
                case ("SetProperty", 2) when a[1] is int count: _quests.PlayerNoAccess = count; break;
                case ("RemoveProperty", 1): _quests.PlayerNoAccess = null; break;
                default: throw new UnsupportedFormatException("Unsupported player access operation.");
            }
            Record(FormattableString.Invariant($"{name} player noaccess={_quests.PlayerNoAccess}"));
            return;
        }
        if (name == "IsWeaponHolstered" && a.Length == 1 && Equals(receiver, ObjectRoom.PlayerHandle))
        {
            a[0] = _quests.IsWeaponOut?.Invoke() != true;
            return;
        }
        if (TryStockMethod(name, receiver, a) || TryRepairMethod(name, receiver, a) || Items?.TryMethod(name, receiver, a) == true) return;
        // Result only. The user of the powder is the player; every other receiver is left to the world.
        if (name == "GetScene" && a.Length == 1 && receiver is int user && user == ObjectRoom.PlayerHandle &&
            _quests.World.PlayerScene is { } playerScene)
        {
            a[0] = playerScene;
            return;
        }
        if (ReferenceEquals(receiver, _quests.Dialogue))
        {
            if (name == "ShowMap" && a.Length == 1 && ReferenceEquals(a[0], _quests.World.Marks))
            {
                Record(name);
                _quests.RequestMap();
            }
            else
            {
                // Without lsh, the emotion helper returns before writing the string slot.
                if (name == "SetMessage" && a is [null, int]) a[0] = "";
                _quests.Dialogue.Method(name, a);
            }
            return;
        }
        if (ReferenceEquals(receiver, _quests.World.Marks) && name == "SetMapParams" && a.Length == 3)
        {
            Record($"SetMapParams {string.Join(' ', a.Select(Show))}");
            _quests.FocusMap(a);
            return;
        }
        switch (receiver, name, a.Length)
        {
            case (HashSet<int> set, "in", 2) when a[1] is int member:
                a[0] = set.Contains(member);
                return;
            case (HashSet<int> set, "add", 1) when a[0] is int member && member > 0:
                set.Add(member);
                return;
            // A shopkeeper asks its Extras which kinds of goods it sells and what reputation it wants, and the helper that adds the
            // medicines calls it as a method (ENG-74).
            case (int handle, "HasProperty", 2) when handle == Actor.Handle && Actor.IsSalesman && a[0] is string asked:
                a[1] = Properties?.ContainsKey(asked) == true;
                return;
            case (int handle, "AddItem", 3 or 4) when handle == Actor.Handle && Actor.IsSalesman && TryTradeCall(name, a):
                return;
            case (int handle, "IsDead", 1) when Actor.IsQuestRat && handle == Actor.Handle:
                a[0] = Actor.IsDead;
                return;
            case (int handle, "HasProperty", 2) when handle == Actor.Handle &&
                Actor.ScriptName == "quest_b1_05_spi4ka.bin" && a[0] is "c1" or "d1m1":
                a[1] = false;
                return;
            // Rubin probes his Extras for common and day-specific voice lines. No voice bank bound.
            case (int handle, "HasProperty", 2) when handle == Actor.Handle &&
                Actor.ScriptName == "quest_d1_01_rubin.bin" && a[0] is "c1" or "d1m1":
                a[1] = false;
                Record($"HasProperty {Show(a[0])} result=False");
                return;
            // Result, position, direction, name, Extras: slots 1, 3, 2, 10, 9 of R309, as R291 passes them to AddActor.
            // quest_b1_01 passes a sixth argument, always true. Its meaning is not known (ENG-85).
            case (string scene, "AddStationaryActor", 5 or 6) when a.Length == 5 || a[5] is true:
                a[0] = AddPlaced(QuestActorKind.Stationary, Text(a[3]), scene, (Vector3)a[1]!, (Vector3)a[2]!, Text(a[4]), null);
                return;
            // The script needs the live actor behind a patrol placement to send it "attack".
            case (int handle, "GetActor", 1) when Actor.ScriptName == "quest_b1_05.bin":
                a[0] = _quests.Get(handle) is { IsDead: false } ? handle : null;
                return;
            case (int handle, "Remove", 0) when _quests.Actors.Any(a => a.Handle == handle):
                _quests.RemoveUnseen(handle);
                return;
            // Its script calls RemoveActor right after, which finds nothing left.
            case (string, "RemoveStationaryActor", 1) when a[0] is int taken:
                // When combat starts the fighter detaches itself from its stationary placement.
                if (taken != Actor.Handle || !(Actor.IsGrifFighter || Actor.IsQuestPatrol || Actor.ScriptName == "quest_b1_03_doberman.bin"))
                    _quests.Remove(taken);
                return;
            case (int, "ForceGeometryLoad", 0): return; // Every model is loaded when it is placed.
            // A group slot the script never filled: nothing to remove.
            case (null, "Remove", 0):
                Record("Remove receiver=none");
                return;
            case (int handle, "GetPosition" or "GetPFPosition", 1) when handle == ObjectRoom.PlayerHandle && _quests.PlayerPosition is { } feet:
                a[0] = feet;
                return;
            case (int handle, "GetPosition", 1) when _quests.Get(handle)?.Position is { } position:
                a[0] = position;
                return;
            case (int handle, "IsDead", 1) when handle == ObjectRoom.PlayerHandle:
                a[0] = _quests.Combat.IsPlayerDead;
                return;
            // The woman's look routine reads the player's reputation (0 to 1, the scale ReportReputationChange moves).
            case (int handle, "GetProperty", 2) when handle == ObjectRoom.PlayerHandle && a[0] is "reputation" &&
                _quests.World.Inventory is { } reputation:
                a[1] = (float)reputation.State.Reputation;
                return;
            // R2034 of the thief: the killer's reputation goes up by the amount, clamped by the script itself.
            case (int handle, "HasProperty", 2) when handle == ObjectRoom.PlayerHandle:
                a[1] = a[0] is "reputation" && _quests.World.Inventory != null;
                return;
            case (int handle, "SetProperty", 2) when handle == ObjectRoom.PlayerHandle && a[0] is "reputation" && a[1] is float value &&
                _quests.World.Inventory is { } changed:
                changed.State.Reputation = Math.Clamp(value, 0, 1);
                Record(FormattableString.Invariant($"SetProperty player reputation={value:0.###}"));
                return;
            case (int handle, "GetEyesHeight", 1) when handle == ObjectRoom.PlayerHandle:
                a[0] = 160f;
                return;
            // The user is assumed to stand on the ground, as in ObjectNatives (corpse use handler).
            case (int handle, "IsOnGround", 1) when handle == ObjectRoom.PlayerHandle:
                a[0] = true;
                return;
            case (ParticleSystem particles, _, _) when (name, a.Length) is ("AddSource", 3) or ("Enable", 0) ||
                name == "Fade" && a is [bool]:
                Record($"{name} {particles.Name} {string.Join(' ', a.Select(Show))}");
                return;
            case (Geometry geometry, "Enable", 1):
                if (geometry.Name == "object") _quests.EnableObject(_actor.Handle, WorldStart.Truth(a[0]));
                Record($"Enable {geometry.Name} {Show(a[0])}");
                return;
            case (int handle, "SetProperty", 2) when _quests.Get(handle) is { } target:
                Record($"SetProperty {target.Name} {Text(a[0])}={(a[1] is bool b ? b : a[1])}");
                return;
        }
        try
        {
            _quests.World.Method(name, receiver, a);
        }
        catch (UnsupportedFormatException)
        {
            _quests.NoteUnknown(string.Create(CultureInfo.InvariantCulture, $"method {name}/{a.Length}"));
            throw;
        }
    }

    /// <summary>Requests a point of the outdoor scene or, through the world, of a declared indoor scene.</summary>
    public ScenePoint? GetLocator(string scene, string name)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(name);
        ScenePoint? point = scene == WorldStart.OutdoorScene ? WorldStart.FindLocator(_quests.OutdoorPoints, name)
            : _quests.World.GetLocator(scene, name);
        Record($"GetLocator {name} found={point != null}");
        return point;
    }

    /// <summary>Arms the actor's own handler 9 in absolute game hours.</summary>
    public void SetTimeEvent(int id, float hours)
    {
        _quests.SetTimeEvent(Actor, id, hours);
        Record(FormattableString.Invariant($"SetTimeEvent {id} {hours}"));
    }

    internal const string BurnScript = "cutscene_d1_01.bin";
    internal const string BonfireScript = "bonfire.bin";

    // Manual binding: the importer has no layout for a script whose only handler is 5. Its nine particle sources are the host's
    // fire; what is left is the sound that repeats while the fire burns.
    internal QuestScript CreateBonfire() => new(() =>
    {
        Call("PlayLoopedGlobalSound", ["fire_loop", new Vector3(0, 10, 0)]);
        _quests.Host.Hold();
    });

    // Manual binding of the two-group script. The actor importer emits R202's wait as a
    // synchronous call, so R56 would remove the entire cast before the first camera frame.
    internal QuestScript CreateBurnScene()
    {
        string[] names = ["cs_cannibal_alkash1", "cs_cannibal_grabitel1", "cs_cannibal_unosha1",
            "cs_cannibal_unosha2", "cs_cannibal_woman1", "cs_cannibal_worker1", "cs_cannibal_nudegirl"];
        // Keep R111's vector as individual handles so the ordinary script save can restore it.
        var figures = new object?[names.Length];
        object?[] fire = [null];
        return new QuestScript(Entry, Enter: Enter, Dispatch: Dispatch, Locals: () => [figures, fire]);

        void Entry()
        {
            SetTimeEvent(0, 7);
            SetTimeEvent(1, 18);
            _quests.Host.Hold();
        }

        bool Dispatch(int group, int id, object?[] args)
        {
            if (group != 0 || id != 9 || args is not [int timeId, float]) return false;
            // No district streaming. Take R32's unloaded branch at both absolute times.
            if (timeId == 0)
            {
                for (int i = 0; i < names.Length; i++)
                {
                    if (i == names.Length - 1)
                        fire[0] = Place("AddActorByType", "pt_cs_d1_01_fire", "scripted", "bonfire_big.xml");
                    object?[] add = [null, names[i], "cs_play_all_trigger.bin", Actor.Scene, Vector3.Zero, Vector3.UnitZ];
                    Call("AddScriptedActor", add);
                    figures[i] = add[0];
                }
            }
            else
            {
                RemoveFigures();
                Call("RemoveActor", fire);
                Call("RemoveActor", [Actor.Handle]);
            }
            return true;
        }

        object? Place(string native, string locator, string name, string extras)
        {
            if (GetLocator(Actor.Scene, locator) is not { } at) return null;
            object?[] add = [null, name, Actor.Scene, at.Position, at.Direction, extras];
            Call(native, add);
            return add[0];
        }

        void RemoveFigures()
        {
            foreach (object? handle in figures)
                if (handle != null) Call("RemoveActor", [handle]);
            Array.Clear(figures);
        }

        void Enter(int player)
        {
            if (figures[0] == null || _quests.IsWaitingForCamera || player != ObjectRoom.PlayerHandle) return;
            Call("SetVariable", ["cutscene_burn_d1", 1]);
            foreach (object? handle in figures) Call("Trigger", [handle, "play"]);
            Call("SetSepia", [0.5f, 0.886f]);
            Method("SetProperty", player, ["noaccess", (_quests.PlayerNoAccess ?? 0) + 1]);
            Call("RegisterKeyCallback", ["space"]);
            Call("CameraPlay", ["cs_cannibal.mot"]);
            WaitForCamera(() =>
            {
                Call("UnregisterKeyCallback", ["space"]);
                Method("SetProperty", player, ["noaccess", (_quests.PlayerNoAccess ?? 1) - 1]);
                Call("SetSepia", [0, 0]);
                Call("CameraSwitchToNormal", []);
                Place("AddActor", "pt_cs_d1_01_worker", "pers_worker", "cutscene_d1_01_worker.xml");
                Place("AddActor", "pt_cs_d1_01_woman", "pers_woman", "cutscene_d1_01_woman.xml");
                Place("AddActor", "pt_cs_d1_01_alkash", "pers_alkash", "cutscene_d1_01_alkash.xml");
                RemoveFigures();
            });
        }
    }

    // The actor's items (a corpse: its Extras list; a dead fighter: what its death handler stocked) go into a container kept in the
    // inventory, seeded once, and the window is requested (ENG-43m). The player takes from it; what stays is saved. An actor with
    // nothing to give opens nothing.
    private void Barter(object? user)
    {
        IReadOnlyList<ItemAmount> contents = Actor.IsFighter ? Stock() :
            _actor.Extras == null ? [] : _quests.World.Inventory?.ExtrasItems?.Invoke(_actor.Extras) ?? [];
        if (_quests.World.Inventory is not { } inventory || contents.Count == 0)
        {
            Record($"Barter user={Show(user)} items=0");
            return;
        }
        // Several patrolmen, thieves, residents and workers share the same model. Each carries his own inventory.
        string owner = Actor.IsGrifFighter || Actor.IsQuestPatrol || Actor is { IsCitizen: true, Point: not null }
            ? $"{Actor.Name}@{Actor.Point}" : Actor.Name;
        if (Actor is { IsCitizen: true, IsAmbient: false, Point: not null }) inventory.Rename(_actor.Scene, Actor.Name, owner);
        // Street citizens have no place of their own and are not saved: their things go with them.
        ItemContainer loot = Actor.IsAmbient ? Actor.Loot ??= new ItemContainer(inventory, _actor.Scene, Actor.Name, contents)
            : inventory.Stash(_actor.Scene, owner, contents);
        Record($"Barter user={Show(user)} items={loot.Items.Count}");
        _quests.RequestLoot(loot);
    }

    // What a fighter's death handler put in its own stock (its Extras items first), read through the item natives.
    private List<ItemAmount> Stock()
    {
        var stock = new List<ItemAmount>();
        if (Items is not { } items) return stock;
        object?[] count = [0];
        if (!items.TryCall("GetItemCount", count)) return stock;
        for (int i = 0; i < Convert.ToInt32(count[0], CultureInfo.InvariantCulture); i++)
        {
            object?[] item = [null, i];
            object?[] amount = [0, i];
            if (items.TryCall("GetItem", item) && items.TryCall("GetItemAmount", amount) && item[0] is InventoryItem { Name: { } name })
                stock.Add(new ItemAmount(name, Convert.ToInt32(amount[0], CultureInfo.InvariantCulture)));
        }
        return stock;
    }

    /// <summary>Opcode 87 (and 86): a handler ID. Recorded only, as in <see cref="ObjectNatives.Event"/>.</summary>
    public void Event(int opcode, int id) => Record(string.Create(CultureInfo.InvariantCulture, $"Event{opcode} handler={id}"));

    /// <summary>Stops on an instruction form without corpus evidence.</summary>
    public bool Unproven(int index, int opcode)
    {
        if (Weather != null && index == 695 && opcode == 50)
        {
            Weather.MissingDifference();
            return false;
        }
        string text = string.Create(CultureInfo.InvariantCulture, $"Unproven quest operation {opcode} at instruction {index}.");
        Record(text);
        throw new UnsupportedFormatException(text);
    }

    /// <summary>Counts backward transfers so a wrong interpretation cannot hang a run.</summary>
    public void Loop()
    {
        if (++_loopCount > MaxLoopIterations) throw new UnsupportedFormatException("Too many quest script loop iterations.");
    }

    // Item natives exist once the world has an inventory (ENG-33 D1-V). The actor's own items are the Extras it was placed with.
    private ItemNatives? Items => _items ??= _quests.World.Inventory is { } inventory
        ? new ItemNatives(inventory, ObjectRoom.PlayerHandle,
            OwnItems(inventory), Record) : null;

    private IReadOnlyList<ItemAmount> OwnItems(Inventory inventory)
    {
        if (_actor.Extras == null || inventory.ExtrasItems?.Invoke(_actor.Extras) is not { } items) return [];
        // The patrol also has a separate burah_father_key. No definition exists for b1q05_key.
        if (_actor.Extras == "b1q05_patrol_key.xml" && inventory.Catalog.Find("b1q05_key") == null)
            return [.. items.Where(item => item.Name != "b1q05_key")];
        return items;
    }

    private IReadOnlyDictionary<string, object>? Properties => Actor.Extras is { } extras ? _quests.PropertiesOf?.Invoke(extras) : null;

    private int AddPlaced(QuestActorKind kind, string name, string scene, Vector3 position, Vector3 direction, string extras, string? point) =>
        _quests.Add(new QuestActor(_quests.World.NewHandle(), name, kind, scene)
        {
            Position = position,
            Direction = direction,
            Extras = extras,
            Point = point,
            ScriptName = _quests.ScriptOf(extras)
        });

    private sealed record DirectPath(Vector3 Target);

    private sealed record ParticleSystem(string Name);

    private sealed record Geometry(string Name);

    private static string Show(object? value) => value switch
    {
        null => "none",
        float f => f.ToString("0.###", CultureInfo.InvariantCulture),
        Vector3 v => FormattableString.Invariant($"({v.X:0.#},{v.Y:0.#},{v.Z:0.#})"),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "none"
    };

    // A street citizen would fill the request log with its own wandering.
    // A sound request is always recorded, also for a street citizen, so a check can tell that a script asked for none.
    private void RecordSound(string text) => _quests.Record($"{_actor.Name}: {text}");

    // What every script does over and over (rolls, waits, clips) is most of the trace. A played game leaves it out, before writing the text.
    private bool RecordsSteps => _quests.KeepsRequests && !_actor.IsAmbient;

    private void Record(string text)
    {
        if (!_actor.IsAmbient) _quests.Record($"{_actor.Name}: {text}");
    }

    private static string Text(object? value) => value as string ??
        throw new UnsupportedFormatException("Expected a script string.");
}
