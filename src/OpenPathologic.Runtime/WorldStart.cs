using System.Globalization;
using System.Numerics;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Scenes;

namespace OpenPathologic.Runtime;

/// <summary>Local world import and the compiled start routine selected at import time.</summary>
public sealed record WorldScript(string Path, string Name, Func<ScriptHost, WorldStart, SceneScript> Create);

/// <summary>One scripted player placement in original scene units.</summary>
public sealed record PlayerPlacement(string Scene, Vector3 Position, Vector3 Direction);

/// <summary>One world map mark. The locator remains symbolic until outdoor points are imported.</summary>
public sealed record MapMark(string Name, string Locator, int Kind, int TextId, float Hours);

/// <summary>Native services for a single world and its timed events. Borrows the scene loader and trace sink. Not thread-safe.
/// Door locks are shared with scripted objects. Diary effects are records. Map marks and variables persist for this world.</summary>
public sealed partial class WorldStart
{
    /// <summary>Symbolic key returned for the main outdoor scene, whose points are not imported.</summary>
    public const string OutdoorScene = "outdoor";
    private const int PlayerHandle = 1;
    private const int MaxLoopIterations = 1_000_000;
    private readonly WorldDefinition _world;
    private readonly Func<string, IReadOnlyList<ScenePoint>> _load;
    private readonly Action<string> _trace;
    private readonly Dictionary<string, object?> _variables = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MapMark> _marks = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _doors = new(StringComparer.OrdinalIgnoreCase);
    internal Dictionary<string, int> DoorLocks { get; } = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<int> _diaryResults = [];
    private readonly RecordedRandom _random;
    private int _nextHandle = PlayerHandle + 1;
    private int _loopCount;

    /// <summary>Uses declared indoor names and requests points only for a selected ISC.
    /// The seed drives irand and RandOneOf and is written to the trace.</summary>
    public WorldStart(WorldDefinition world, Func<string, IReadOnlyList<ScenePoint>> load, Action<string> trace, int seed = 0)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(load);
        ArgumentNullException.ThrowIfNull(trace);
        _world = world;
        _load = load;
        _trace = trace;
        _random = new RecordedRandom(seed);
        Seed = seed;
    }

    /// <summary>Whose campaign this world is.</summary>
    public Protagonist Hero { get; init; } = Protagonist.Bachelor;

    /// <summary>Game time the script asked to pass before the player gets control (<c>AdvanceGameTime</c>). The host applies it.</summary>
    public TimeSpan StartDelay { get; private set; }

    /// <summary>Destination supplied by the script, absent until Teleport succeeds.</summary>
    public PlayerPlacement? Placement { get; private set; }

    /// <summary>Seed of the deterministic random source.</summary>
    public int Seed { get; private set; }

    /// <summary>World variables set by SetVariable, in insertion order of first assignment.</summary>
    public IReadOnlyDictionary<string, object?> Variables => _variables;

    /// <summary>Sets a variable as a window of the original does.</summary>
    public void SetVariable(string name, object? value) => _variables[name] = value;

    /// <summary>Active marks keyed by the script name.</summary>
    public IReadOnlyDictionary<string, MapMark> Marks => _marks;

    /// <summary>True once GameOver was called.</summary>
    public bool IsGameOver { get; private set; }

    /// <summary>Outdoor actors of the quests the world starts. While null, AddBlankActor only records a marker.</summary>
    public QuestWorld? Quests { get; set; }

    // Save v1 already persists integer world variables. Keep weather draws independent of quest RNG.
    internal int WeatherSeed => _variables.GetValueOrDefault("op.weather.seed") is int seed ? seed : Seed;

    internal void SaveWeatherSeed() => _variables["op.weather.seed"] = Seed;

    /// <summary>Weather shared by a room's world, including its outdoor entrances.</summary>
    public static TownWeather? WeatherOf(ObjectRoom? room) => room?.World?.Quests?.Weather;

    /// <summary>The quests of a room's world, or null in a room opened without a world or before its quests exist.</summary>
    public static QuestWorld? QuestsOf(ObjectRoom? room) => room?.World?.Quests;

    /// <summary>Whose campaign a room belongs to, or null in a room opened without a world.</summary>
    public static Protagonist? HeroOf(ObjectRoom? room) => room?.World?.Hero;

    private string? _playerScene;

    /// <summary>The player's items and money, shared by room objects and quest actors (ENG-33 D1-V). While null the item
    /// natives are unsupported, as before.</summary>
    public Inventory? Inventory
    {
        get => _inventory;
        set
        {
            _inventory = value;
            value?.Reseed(OtherSeed);
        }
    }

    private Inventory? _inventory;

    // Of the quests and the containers, which draw apart from the world. A game of seed 0, as all were before ENG-168, keeps its 1.
    internal int OtherSeed => unchecked(Seed + 1);

    /// <summary>Called with the key of every sound the world's script plays for the player, such as the bell of each hour.</summary>
    public Action<string>? SoundRequested { get; set; }

    /// <summary>What everybody says now in place of their own lines, or null. Asked each time a conversation opens.</summary>
    public Func<FixedTalk?>? TalkInstead { get; set; }

    /// <summary>The scene key the player is in, for the scripts' <c>GetScene</c> method on the player handle (the powder asks
    /// whether the user stands in its scene). The host sets it when the player changes scene; until then the scene of the
    /// start placement. ENG-33 D1-V.</summary>
    public string? PlayerScene { get => _playerScene ?? Placement?.Scene; set => _playerScene = value; }

    /// <summary>Looks up a live quest actor for a scene notice. Zero means absent, even if the world has no quests.</summary>
    public int FindSceneActor(string name)
    {
        int handle = Quests?.Find(name)?.Handle ?? 0;
        _trace($"FindActor {name} handle={handle}");
        return handle;
    }

    /// <summary>Delivers the scene's text to the actor selected by FindActor.</summary>
    public void TriggerSceneActor(int handle, string text) => Quests?.Send(handle, text);

    /// <summary>Resolves the player and symbolic door handles for recording property requests. Zero means absent.</summary>
    public int FindActor(string name)
    {
        int handle = string.Equals(name, "player", StringComparison.OrdinalIgnoreCase) ? PlayerHandle : 0;
        if (TownSubsets.SpecialHouse.Equals(name, StringComparison.OrdinalIgnoreCase)) handle = TownSubsets.SpecialHandle;
        int separator = name.LastIndexOf("@door", StringComparison.OrdinalIgnoreCase);
        if (separator > 0 && int.TryParse(name.AsSpan(separator + 5), NumberStyles.None, CultureInfo.InvariantCulture, out _) &&
            !_doors.TryGetValue(name, out handle))
        {
            handle = _nextHandle++;
            _doors.Add(name, handle);
        }
        _trace($"FindActor {name} handle={handle}");
        return handle;
    }

    /// <summary>Returns the ISC key for a declared name, or null for a missing scene.</summary>
    public string? GetSceneByName(string name)
    {
        string? scene = _world.IndoorScenes.GetValueOrDefault(name);
        _trace($"GetSceneByName {name} scene={scene}");
        return scene;
    }

    /// <summary>Requests the named point in the selected scene. Outdoor points come from the town once quests are bound;
    /// before that they read as missing.</summary>
    public ScenePoint? GetLocator(string scene, string name)
    {
        if (scene == OutdoorScene && Quests != null)
        {
            ScenePoint? outdoor = FindLocator(Quests.OutdoorPoints, name);
            _trace($"GetLocator {name} found={outdoor != null}");
            return outdoor;
        }
        if (scene == OutdoorScene)
        {
            _trace($"GetLocator {name} found=False outdoor=unloaded");
            return null;
        }
        RequireIndoor(scene);
        ScenePoint? point = FindLocator(_load(scene), name);
        _trace($"GetLocator {name} found={point != null}");
        return point;
    }

    /// <summary>Finds a unique point by name for world and scene scripts.</summary>
    public static ScenePoint? FindLocator(IReadOnlyList<ScenePoint> points, string name)
    {
        ArgumentNullException.ThrowIfNull(points);
        ScenePoint? found = null;
        foreach (ScenePoint point in points)
        {
            if (!point.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
            if (found != null) throw new UnsupportedFormatException("Ambiguous scene locator.");
            found = point;
        }
        return found;
    }

    /// <summary>Records the player's destination without changing its coordinates or facing.</summary>
    public void Teleport(int actor, string scene, Vector3 position, Vector3 direction)
    {
        if (actor != PlayerHandle) throw new UnsupportedFormatException("Expected the world player handle.");
        // The Haruspex starts in the street.
        if (scene != OutdoorScene) RequireIndoor(scene);
        if (Placement != null) throw new UnsupportedFormatException("Multiple start teleports are unsupported.");
        Placement = new PlayerPlacement(scene, position, direction);
        _trace(FormattableString.Invariant($"Teleport actor={actor} scene={scene} position={position} direction={direction}"));
    }

    /// <summary>Runs one direct native. Arguments are the script's descriptors in declaration order;
    /// outputs are written back into the array. Unknown names or arities fail by name.</summary>
    public void Call(string name, object?[] arguments)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(arguments);
        object?[] a = arguments;
        switch (name, a.Length)
        {
            case ("FindActor", 2): a[0] = FindActor(Text(a[1])); break;
            case ("GetSceneByName", 2): a[0] = GetSceneByName(Text(a[1])); break;
            case ("Teleport", 4): Teleport(Integer(a[0]), Text(a[1]), (Vector3)a[2]!, (Vector3)a[3]!); break;
            case ("GetMainOutdoorScene", 1): a[0] = OutdoorScene; break;
            case ("SetVariable", 2):
                _variables[Text(a[0])] = a[1];
                Record($"SetVariable {Text(a[0])}={Show(a[1])}");
                break;
            case ("GetVariable", 2):
                // R138 reads an integer. An unset quest flag must compare equal to zero for the initial reminders.
                a[1] = _variables.GetValueOrDefault(Text(a[0]), 0);
                Record($"GetVariable {Text(a[0])} value={Show(a[1])}");
                break;
            // Only world_burah, once, as the last call of its start.
            case ("AdvanceGameTime", 1) when a[0] is >= 0f and < 24f:
                StartDelay += TimeSpan.FromHours((float)a[0]!);
                Record($"AdvanceGameTime {Show(a[0])}");
                break;
            case ("SetSaveProperty", 2): Record($"SetSaveProperty {Show(a[0])} {Show(a[1])}"); break;
            case ("CreateStringVector", 1): a[0] = new WorldVector("String"); break;
            case ("CreateObjectVector", 1): a[0] = new WorldVector("Object"); break;
            case ("CreateFloatVector", 1): a[0] = new WorldVector("Float"); break;
            case ("CreateIntVector", 1): a[0] = new WorldVector("Int"); break;
            case ("ReplaceScene", 2): Record($"ReplaceScene {Show(a[0])} {Show(a[1])}"); break;
            case ("AddActor", 6): a[0] = Marker($"AddActor {Show(a[1])} scene={Show(a[2])} extras={Show(a[5])}"); break;
            case ("AddBlankActor", 4) when Quests != null && a[1] is string scene && a[2] is string actor && a[3] is string script:
                a[0] = Quests.AddBlank(scene, actor, script);
                break;
            case ("AddBlankActor", 4): a[0] = Marker($"AddBlankActor {Show(a[2])} scene={Show(a[1])} script={Show(a[3])}"); break;
            case ("AddBlankActorFromXml", 4):
                a[0] = Marker($"AddBlankActorFromXml {Show(a[2])} scene={Show(a[1])} xml={Show(a[3])}");
                break;
            case ("AddScriptedActor", 5):
                a[0] = Marker($"AddScriptedActor {Show(a[1])} script={Show(a[2])} scene={Show(a[3])} position={Show(a[4])}");
                break;
            case ("AddActorByType", 6):
                a[0] = Marker($"AddActorByType {Show(a[1])} {Show(a[2])} {Show(a[3])} {Show(a[4])} {Show(a[5])}");
                break;
            case ("RemoveActor", 1):
                Record($"RemoveActor {Show(a[0])}");
                a[0] = null;
                break;
            case ("Trigger", 2 or 3): Record($"Trigger actor={Show(a[0])} text={string.Join(' ', a[1..].Select(Show))}"); break;
            case ("GetDiaryRoot", 1): a[0] = Marker("GetDiaryRoot"); break;
            case ("CreateDiaryEntry", 4):
                a[0] = Marker($"CreateDiaryEntry {Show(a[1])} {Show(a[2])} {Show(a[3])}");
                break;
            case ("SetDiarySection", 1): Record($"SetDiarySection {Show(a[0])}"); break;
            // world_danko handler 26, R7474: two strings, command then argument.
            // Only its sound branch is reached by the imported day-one quests.
            case ("TriggerWorld", 2) when a is ["playsound", string sound]:
                Record($"TriggerWorld playsound {sound}");
                Call("PlaySound", [sound]);
                break;
            case ("PlaySound", 1):
                Record($"PlaySound {Show(a[0])}");
                if (a[0] is string played) SoundRequested?.Invoke(played);
                break;
            case ("irand", 2):
                a[0] = _random.Next(Math.Max(Integer(a[1]), 1));
                Record($"irand {Show(a[1])} value={Show(a[0])}");
                break;
            case ("RandOneOf", >= 3) when a.Length % 2 == 1:
                a[0] = Choose(a.AsSpan(1), _random.NextDouble());
                Record($"RandOneOf {a.Length / 2} value={Show(a[0])}");
                break;
            case ("UnlockAchievement", 1): Record($"UnlockAchievement {Show(a[0])}"); break;
            case ("GameOver", 1):
                IsGameOver = true;
                Record($"GameOver {Show(a[0])}");
                break;
            default:
                throw new UnsupportedFormatException($"Unsupported world native {name}/{a.Length}.");
        }
    }

    /// <summary>Runs one method on a script value. Vectors are evidenced; other receivers fail by name.</summary>
    public void Method(string name, object? receiver, object?[] arguments)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(arguments);
        object?[] a = arguments;
        if (receiver is WorldVector vector)
        {
            switch (name, a.Length)
            {
                case ("add", 1): vector.Add(a[0]); return;
                // Hypothesis: a reference to a removed actor reads as none. The start fills a grave or a plant point again only then (R8829).
                case ("get", 2): a[0] = vector.Get(Integer(a[1])) is { } held && !(held is int kept && Quests?.IsTakenItem(kept) == true) ? held : null; return;
                case ("set", 2): vector.Set(Integer(a[0]), a[1]); return;
                case ("size", 1): a[0] = vector.Count; return;
                case ("resize", 1): vector.Resize(Integer(a[0])); return;
                case ("clear", 0): vector.Clear(); return;
            }
        }
        if (ReferenceEquals(receiver, _marks))
        {
            switch (name, a.Length)
            {
                case ("AddMark", 5) when a[4] is float hours:
                    var mark = new MapMark(Text(a[0]), Text(a[1]), Integer(a[2]), Integer(a[3]), hours);
                    _marks[mark.Name] = mark;
                    Record($"AddMark {mark.Name} {mark.Locator} kind={mark.Kind} text={mark.TextId} hours={Show(hours)}");
                    return;
                case ("FindMark", 2):
                    a[0] = _marks.GetValueOrDefault(Text(a[1]));
                    Record($"FindMark {Text(a[1])} found={a[0] != null}");
                    return;
            }
        }
        if (receiver is MapMark found && name == "Remove" && a.Length == 0 &&
            ReferenceEquals(_marks.GetValueOrDefault(found.Name), found))
        {
            _marks.Remove(found.Name);
            Record($"RemoveMark {found.Name}");
            return;
        }
        if (receiver is string scene)
        {
            switch (name, a.Length)
            {
                case ("GetMap", 1) when scene == OutdoorScene: a[0] = _marks; return;
                case ("RemoveAllRegionActors" or "SetRegionActorCount" or "SetRegionActorCountByType", _) when TryRegionMethod(name, a): return;
                // Name, then the success flag tested by the next negation (15 of 15 corpus sites).
                case ("GetLocator", 2): a[1] = GetLocator(scene, Text(a[0])) != null; return;
                // Output, position, direction, name, extras; the same actor QuestNatives places (the Termite Mound guards).
                // ByType adds the bread and milk on the graves and the plants too, whose script gives the item (ENG-109).
                case ("AddStationaryActor" or "AddStationaryActorByType", 5) when scene == OutdoorScene && Quests != null &&
                    a[1] is Vector3 position && a[2] is Vector3 direction && a[4] is string extras &&
                    (name == "AddStationaryActor" || Quests.ScriptOf(extras) == QuestWorld.ItemScript):
                    a[0] = Quests.Add(new QuestActor(NewHandle(), Text(a[3]), QuestActorKind.Stationary, scene)
                    {
                        Position = position,
                        Direction = direction,
                        Extras = extras,
                        ScriptName = Quests.ScriptOf(extras)
                    });
                    return;
                case ("AddStationaryActor", 5):
                    a[0] = Marker($"AddStationaryActor {Show(a[3])} scene={scene} position={Show(a[1])} extras={Show(a[4])}");
                    return;
                // Fog emitters (fog_stat.xml) are now reachable because outdoor points resolve; recorded, not placed.
                case ("AddStationaryActorByType", 5):
                    a[0] = Marker($"AddStationaryActorByType {Show(a[3])} scene={scene} position={Show(a[1])} extras={Show(a[4])}");
                    return;
                case ("EnableSubsets", 4) when scene == OutdoorScene && a is [_, _, bool enabled, bool light]:
                    TownSubsets.Set(_variables, Integer(a[0]), Integer(a[1]), enabled, light);
                    Record($"{name} scene={scene} {string.Join(' ', a.Select(Show))}");
                    return;
                case ("EnableSubsets" or "EnableSubset" or "SwitchLights" or "RemoveOnUnload" or "RemoveAllRegionActors"
                    or "SetRegionActorCount" or "SetRegionActorCountByType", _):
                    Record($"{name} scene={scene} {string.Join(' ', a.Select(Show))}");
                    return;
                // Output first, then the group number. Outdoor groups are not loaded, so the result is absent.
                case ("GetGroupActors", 2):
                    a[0] = null;
                    Record($"GetGroupActors scene={scene} group={Show(a[1])} result=null");
                    return;
            }
        }
        if (receiver is int handle && name == "SetProperty" && a is ["locked", bool locked] &&
            _doors.FirstOrDefault(pair => pair.Value == handle).Key is string door)
        {
            DoorLocks[door] = locked ? 1 : 0;
            Record($"Door {door} locked={locked}");
            return;
        }
        // Actor handles from FindActor or the Add* markers.
        if (receiver is int actor && name is "EnableSubset" or "Switch" or "SetProperty")
        {
            if (actor == TownSubsets.SpecialHandle && name == "EnableSubset" && a is [200, bool isEnabled])
                TownSubsets.SetSpecial(_variables, isEnabled);
            Record($"{name} actor={actor} {string.Join(' ', a.Select(Show))}");
            return;
        }
        // Diary records: lookup input first, output second.
        if (receiver is int node)
        {
            switch (name, a.Length)
            {
                case ("Find", 2):
                    int result = Marker($"DiaryFind node={node} id={Show(a[0])}");
                    _diaryResults.Add(result);
                    a[1] = result;
                    return;
                case ("Remove", 0) when _diaryResults.Remove(node): Record($"DiaryRemove node={node}"); return;
                case ("AddChild", 1): Record($"DiaryAddChild node={node} child={Show(a[0])}"); return;
                case ("GetCategory", 1):
                    a[0] = null;
                    Record($"DiaryGetCategory node={node} result=null");
                    return;
            }
        }
        _trace($"Unsupported method {name}/{a.Length}");
        throw new UnsupportedFormatException($"Unsupported world method {name}/{a.Length}.");
    }

    /// <summary>Stops on an instruction form without corpus evidence.</summary>
    public bool Unproven(int index, int opcode)
    {
        string text = string.Create(CultureInfo.InvariantCulture, $"Unproven world operation {opcode} at instruction {index}.");
        _trace(text);
        throw new UnsupportedFormatException(text);
    }

    /// <summary>Counts backward transfers so a wrong interpretation cannot hang a headless run.</summary>
    public void Loop()
    {
        if (++_loopCount > MaxLoopIterations) throw new UnsupportedFormatException("Too many world script loop iterations.");
    }

    /// <summary>Opcode 49: integer sum for two integers, single-precision sum for other numbers,
    /// and invariant concatenation when either operand is text (ENG-33 D1-B evidence).</summary>
    public static object Add(object? left, object? right) => (left, right) switch
    {
        (string, _) or (_, string) => Show(left) + Show(right),
        (int x, int y) => (object)(x + y),
        _ => Convert.ToSingle(left, CultureInfo.InvariantCulture) + Convert.ToSingle(right, CultureInfo.InvariantCulture)
    };

    /// <summary>Opcode 50: integer difference for two integers, otherwise single precision.</summary>
    public static object Subtract(object? left, object? right) => (left, right) switch
    {
        (int x, int y) => (object)(x - y),
        _ => Convert.ToSingle(left, CultureInfo.InvariantCulture) - Convert.ToSingle(right, CultureInfo.InvariantCulture)
    };

    /// <summary>Opcodes 33 and 51: integer product for two integers, otherwise single precision.</summary>
    public static object Multiply(object? left, object? right) => (left, right) switch
    {
        (int x, int y) => (object)(x * y),
        (Vector3 direction, _) => direction * Convert.ToSingle(right, CultureInfo.InvariantCulture),
        _ => Convert.ToSingle(left, CultureInfo.InvariantCulture) * Convert.ToSingle(right, CultureInfo.InvariantCulture)
    };

    /// <summary>Opcode 37 on integer state flags only. Vector forms remain unproven.</summary>
    public static int CombineFlags(object? left, object? right) => left is int bits && right is int mask
        ? bits | mask : throw new UnsupportedFormatException("Unsupported world operation 37 operands.");

    /// <summary>Opcode 52: the dispatchers split positive hours into whole days and hours within a day. Into a float
    /// destination it divides single-precision numbers (the street citizens' turn-toward-the-player routine, R4549, divides a
    /// dot product by a product of lengths); a zero divisor gives zero (hypothesis, ENG-41s).</summary>
    public static object Divide(object? left, object? right, object? destination)
    {
        if (destination is int && right is int divisor && divisor > 0)
        {
            if (left is int i) return i / divisor;
            if (left is float f && f >= 0 && f < int.MaxValue) return (int)(f / divisor);
        }
        if (destination is float && left is int or float && right is int or float)
        {
            float denominator = Convert.ToSingle(right, CultureInfo.InvariantCulture);
            return denominator == 0 ? 0f : Convert.ToSingle(left, CultureInfo.InvariantCulture) / denominator;
        }
        throw new UnsupportedFormatException("Unsupported world operation 52 operands.");
    }

    /// <summary>Opcode 53: integer remainder for two integers, otherwise single precision. A zero integer divisor fails.</summary>
    public static object Remainder(object? left, object? right) => (left, right) switch
    {
        (int x, int y) => (object)(x % y),
        _ => Convert.ToSingle(left, CultureInfo.InvariantCulture) % Convert.ToSingle(right, CultureInfo.InvariantCulture)
    };

    /// <summary>The choice of RandOneOf: as many weights as values, in that order, and a number from 0 to 1.</summary>
    internal static object? Choose(ReadOnlySpan<object?> choices, double drawn)
    {
        int count = choices.Length / 2, total = 0;
        foreach (object? weight in choices[..count])
            total += weight is int and >= 0 ? (int)weight : throw new UnsupportedFormatException("Expected a weight.");
        double left = drawn * total;
        for (int i = 0; i < count; i++)
            if ((left -= (int)choices[i]!) < 0) return choices[count + i];
        throw new UnsupportedFormatException("Expected a choice with a weight.");
    }

    /// <summary>Truth used by opcodes 15 and 48: Booleans as stored, numbers when nonzero, texts when not empty, other references when present.</summary>
    public static bool Truth(object? value) => value switch
    {
        null => false,
        bool b => b,
        int i => i != 0,
        float f => f != 0,
        // The start draws "" for a point where no plant grows and tests the name (R8754).
        string s => s.Length > 0,
        _ => true
    };

    /// <summary>Opcode 45: true for a null reference or a zero handle.</summary>
    public static bool IsAbsent(object? value) => value is null or 0;

    /// <summary>Opcode 60 stores the strict numeric comparison of opcode 42: <c>bomber.bin</c> asks for a disease over 0.</summary>
    public static bool Greater(object? left, object? right) => left is int or float && right is int or float
        ? Convert.ToSingle(left, CultureInfo.InvariantCulture) > Convert.ToSingle(right, CultureInfo.InvariantCulture)
        : throw new UnsupportedFormatException("Unsupported world operation 60 operands.");

    /// <summary>Opcode 62 stores the inclusive one of opcode 44: Mlad Vlad's offer of 1000 is open to who has 1000.</summary>
    public static bool GreaterOrEqual(object? left, object? right) => left is int or float && right is int or float
        ? Convert.ToSingle(left, CultureInfo.InvariantCulture) >= Convert.ToSingle(right, CultureInfo.InvariantCulture)
        : throw new UnsupportedFormatException("Unsupported world operation 62 operands.");

    /// <summary>Opcode 39: numeric equality across integer and float operands, otherwise ordinal equality.</summary>
    public static bool Same(object? left, object? right)
    {
        // Evidence: barrel_water and kolonka_water compare GetItemID with GetInvItemByName, so an item named by catalog entry
        // equals its ID.
        left = left is InventoryItem { Id: int leftId } ? leftId : left;
        right = right is InventoryItem { Id: int rightId } ? rightId : right;
        return left is int or float && right is int or float
            ? Convert.ToSingle(left, CultureInfo.InvariantCulture) == Convert.ToSingle(right, CultureInfo.InvariantCulture)
            : Equals(left, right);
    }

    /// <summary>Allocates a handle for an outdoor actor, from the same sequence as the markers.</summary>
    internal int NewHandle() => _nextHandle++;

    private int Marker(string text)
    {
        int handle = _nextHandle++;
        Record($"{text} handle={handle}");
        return handle;
    }

    private void Record(string text) => _trace(text);

    private static string Text(object? value) => value as string ??
        throw new UnsupportedFormatException("Expected a script string.");

    private static int Integer(object? value) => value switch
    {
        int i => i,
        float f when f == MathF.Floor(f) && f >= int.MinValue && f <= int.MaxValue => (int)f,
        bool b => b ? 1 : 0,
        _ => throw new UnsupportedFormatException("Expected a script integer.")
    };

    private static string Show(object? value) => value switch
    {
        null => "null",
        string s => s,
        float f => f.ToString("R", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        WorldVector v => $"vector<{v.Kind}>[{v.Count}]",
        _ => value.ToString() ?? ""
    };

    private void RequireIndoor(string scene)
    {
        if (!_world.IndoorScenes.Values.Contains(scene, StringComparer.OrdinalIgnoreCase))
            throw new UnsupportedFormatException("Unknown world start scene.");
    }
}
