using System.Globalization;
using System.Numerics;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Scenes;

namespace OpenPathologic.Runtime;

/// <summary>Native services for one scripted room object, owned by its <see cref="ObjectRoom"/>. Not thread-safe.
/// Arguments are the script's descriptors in declaration order and outputs are written back, as in <see cref="WorldStart"/>.
/// Unknown names or arities fail by name. ENG-33 D1-D.</summary>
public sealed partial class ObjectNatives
{
    private const int MaxLoopIterations = 1_000_000;
    private readonly ObjectRoom _room;
    private readonly Dictionary<string, int> _properties;
    private int _loopCount;
    private ItemNatives? _items;
    private bool _isContainerTaken;

    internal ObjectNatives(ObjectRoom room, SceneObject definition, int handle)
    {
        _room = room;
        Definition = definition;
        Handle = handle;
        _properties = new Dictionary<string, int>(definition.Properties, StringComparer.Ordinal);
    }

    /// <summary>Animation operations for this actor. The adapter owns the playback state.</summary>
    public ScriptAnimation Animation { get; } = new();

    /// <summary>Suspends a compiled handler at WaitForAnimEnd until the adapter completes playback.
    /// Without an adapter nothing plays or ends: the request is recorded and the continuation is dropped.</summary>
    public void WaitForAnimEnd(Action resume, params object?[] arguments)
    {
        if (Animation.Requested == null) Stub("WaitForAnimEnd");
        else Animation.WaitForEnd(resume, arguments);
    }

    /// <summary>Dialogue shared with the room's UI.</summary>
    public Dialogue Dialogue => _room.Dialogue;

    /// <summary>Records presentation-only operations without playing audio or moving the camera.</summary>
    public void Stub(string name) => Record($"Stub {name}");

    /// <summary>Declared actor and Extras.</summary>
    public SceneObject Definition { get; }

    /// <summary>Handle returned by FindActor for this object.</summary>
    public int Handle { get; }

    /// <summary>Actor name as declared by the scene.</summary>
    public string Name => Definition.Name;

    /// <summary>Door side set by Open and Close: 0 closed, 1 after Open(true), -1 after Open(false).</summary>
    public int OpenSide { get; private set; }

    /// <summary>Last SetVisibility value. Objects start visible.</summary>
    public bool IsVisible { get; private set; } = true;

    /// <summary>Adapter input returned by ClassifyActor for the next use. Hypothesis: which side of the door the user stands on.</summary>
    public bool IsActorClassified { get; set; }

    /// <summary>Whether Extras or a script gave this property a value.</summary>
    public bool HasProperty(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return _properties.ContainsKey(name) || Definition.Voices.ContainsKey(name);
    }

    /// <summary>Opcode 88. The receiver of a scripted object supports the property methods modelled by <see cref="Method"/>;
    /// any other method or receiver reads as unsupported, which makes the script skip its guarded call.
    /// Evidence: in all 214 HasProperty sites and 122 GetScriptProperty sites of the archive, a call of the same name and
    /// argument count follows the probe, guarded by its negated result (ENG-33 D1-G).</summary>
    public bool HasMethod(object? receiver, string name, int argumentCount)
    {
        ArgumentNullException.ThrowIfNull(name);
        // The player answers the property methods once the world has an inventory: the fountain probes hunger and tiredness.
        bool isSupported = receiver is int handle && (_room.Get(handle) != null || handle == ObjectRoom.PlayerHandle && Items != null) &&
            (name, argumentCount) is ("HasProperty" or "GetProperty" or "SetProperty", 2);
        Record(string.Create(CultureInfo.InvariantCulture, $"HasMethod {name}/{argumentCount} value={isSupported}"));
        return isSupported;
    }

    /// <summary>Current integer property, or zero when neither Extras nor a script set it.</summary>
    public int GetProperty(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (name == "locked" && _room.World?.DoorLocks.TryGetValue(Name, out int locked) == true) return locked;
        return _properties.GetValueOrDefault(name);
    }

    /// <summary>Sets an integer property, as a script's SetProperty method on this object's handle does.</summary>
    public void SetProperty(string name, int value)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (name == "locked" && _room.World != null && Name.Contains("@door", StringComparison.OrdinalIgnoreCase))
            _room.World.DoorLocks[Name] = value;
        _properties[name] = value;
        _room.Record(string.Create(CultureInfo.InvariantCulture, $"SetProperty {Name} {name}={value}"));
    }

    /// <summary>The lockpick on this object (<c>player_danko.bin</c> R2380 to R2403): a lock with <c>lp</c> opens, always, and stays open.
    /// False, and nothing changes, without <c>lp</c> or when it is not locked.</summary>
    public bool PickLock()
    {
        if (GetProperty("lp") == 0 || GetProperty("locked") == 0) return false;
        SetProperty("locked", 0);
        return true;
    }

    /// <summary>Runs one direct native for this object.</summary>
    public void Call(string name, object?[] arguments)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(arguments);
        object?[] a = arguments;
        if (Animation.TryCall(name, a))
        {
            if (Animation.Requested == null && name is "lshHasAnimation" or "lshHasSpeech") Stub($"{name} {Text(a[1])}");
            else if (Animation.Requested == null) Stub(name);
            else Record(name);
            return;
        }
        if (_urn != null && TryUrnCall(name, a)) return;
        if (Items?.TryCall(name, a) == true) return;
        switch (name, a.Length)
        {
            case ("CreateDialog", 1):
                Dialogue.Create();
                a[0] = Dialogue;
                Record(name);
                break;
            case ("DoDialog", 1) when ReferenceEquals(a[0], Dialogue):
                Dialogue.Open(Name);
                Record(name);
                break;
            case ("StopDialog", 1) when ReferenceEquals(a[0], Dialogue):
                Dialogue.Stop();
                Record(name);
                break;
            case ("self", 1): a[0] = Handle; break;
            case ("SetVariable", 2):
                _room.SetVariable(Text(a[0]), a[1]);
                Record($"SetVariable {Text(a[0])}={Show(a[1])}");
                break;
            case ("CameraSwitchToNormal", 1):
                Stub(name);
                break;
            case ("SetVisibility", 1):
                IsVisible = WorldStart.Truth(a[0]);
                Record($"SetVisibility {IsVisible}");
                break;
            case ("DisableUpdate", 0): Record("DisableUpdate"); break;
            // Presentation wait after a use (1 in the water scripts): the handlers run synchronously, so only the request is kept.
            case ("Sleep", 1): Stub("Sleep"); break;
            // No scripted override is modelled, so objects always take the normal path.
            case ("IsOverrideActive", 1):
                a[0] = false;
                Record("IsOverrideActive value=False");
                break;
            case ("ActivateSleepMode", 1): Record($"ActivateSleepMode user={Show(a[0])}"); break;
            case ("ShowWindow", 2):
                Record($"ShowWindow {Show(a[0])} {Show(a[1])}");
                _room.RequestWindow(Text(a[0]));
                break;
            case ("Barter", 1):
                Barter(a[0]);
                break;
            case ("GetVariable", 2):
                a[1] = _room.GetVariable(Text(a[0]));
                Record($"GetVariable {Text(a[0])} value={Show(a[1])}");
                break;
            case ("PlaySound" or "PlaySharedSound", 1):
                Record($"{name} {Text(a[0])} file={Show(Definition.Sounds.GetValueOrDefault(Text(a[0])))}");
                _room.RequestSound(new SoundRequest(Name, Text(a[0]), Definition.SoundTable, name == "PlaySharedSound"));
                break;
            case ("ClassifyActor", 2):
                a[0] = IsActorClassified;
                Record($"ClassifyActor {Show(a[1])} value={IsActorClassified}");
                break;
            case ("GetOpenSide", 1): a[0] = OpenSide; break;
            case ("Open", 1):
                OpenSide = WorldStart.Truth(a[0]) ? 1 : -1;
                Record($"Open side={OpenSide}");
                break;
            case ("Close", 0):
                OpenSide = 0;
                Record("Close");
                break;
            case ("SetProperty", 2) when Definition.Script == "burah_father_door.bin" && a is ["locked", bool locked]:
                SetProperty("locked", locked ? 1 : 0);
                break;
            case ("GetProperty", 2):
                a[1] = GetProperty(Text(a[0]));
                Record($"GetProperty {Text(a[0])} value={Show(a[1])}");
                break;
            case ("GetActorName", 1): a[0] = Name; break;
            case ("GetMainOutdoorScene", 1): a[0] = WorldStart.OutdoorScene; break;
            case ("GetScene", 1): a[0] = _room.Scene; break;
            case ("FindActor", 2): a[0] = _room.FindHandle(Text(a[1])); break;
            // Result first, then the text and a one-character needle: the index, or -1 (indoor_door compares with -1).
            case ("_strchr", 3) when a[2] is string { Length: 1 } needle:
                a[0] = Text(a[1]).IndexOf(needle, StringComparison.Ordinal);
                break;
            // Result first, then the text and a start index: the remainder of the text.
            case ("_strsub", 3) when a[2] is int start && start >= 0 && start <= Text(a[1]).Length:
                a[0] = Text(a[1])[start..];
                break;
            case ("_strsub", 4) when a[2] is int from && a[3] is int count &&
                from >= 0 && count >= 0 && count <= Text(a[1]).Length - from:
                a[0] = Text(a[1]).Substring(from, count);
                break;
            case ("GetSceneByName", 2): a[0] = _room.World?.GetSceneByName(Text(a[1])); break;
            case ("SendWorldWndMessage", 2) when a[1] is WorldVector messages:
                _room.World?.Quests?.Notify(a[0], messages);
                Record($"SendWorldWndMessage {Show(a[0])} {string.Join(',', Enumerable.Range(0, messages.Count).Select(i => Show(messages.Get(i))))}");
                break;
            case ("Teleport", 4):
                Record($"Teleport {string.Join(' ', a.Select(Show))}");
                // Only the player moves between scenes. The destination waits for the adapter to take it.
                if (a[0] is ObjectRoom.PlayerHandle && a[1] is string scene && a[2] is Vector3 position && a[3] is Vector3 direction)
                    _room.RequestTeleport(new PlayerPlacement(scene, position, direction));
                break;
            default:
                if (TryWorldCall(name, a)) break;
                throw new UnsupportedFormatException($"Unsupported object native {name}/{a.Length}.");
        }
    }

    /// <summary>Runs one method: the scene name, properties of objects found by handle, and the user's ground test.</summary>
    public void Method(string name, object? receiver, object?[] arguments)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(arguments);
        object?[] a = arguments;
        if (ReferenceEquals(receiver, Dialogue))
        {
            if (name == "ShowMap" && a.Length == 1 && a[0] != null && ReferenceEquals(a[0], _room.World?.Marks))
            {
                Stub(name);
                _room.World!.Quests?.RequestMap();
                return;
            }
            // Gorbun disables facial animation, leaving the emotion string at its default.
            if (Definition.Script == "NPC_Burah_Gorbun.bin" && name == "SetMessage" && a is [null, int]) a[0] = "";
            Dialogue.Method(name, a);
            Record($"{name} {string.Join(' ', a.Select(Show))}");
            return;
        }
        // Lara's powder reply removes map marks: FindMark on the marks and Remove on the mark found (ENG-33 D1-V).
        if ((name is ("GetMap" or "AddMark" or "FindMark") || receiver is MapMark && name == "Remove") && _room.World != null)
        {
            _room.World.Method(name, receiver, a);
            return;
        }
        // The father's door checks every category, like the repairer's inventory search.
        if (name == "GetSubContainerCount" && a.Length == 1 && receiver is ObjectRoom.PlayerHandle &&
            Definition.Script == "burah_father_door.bin" && _room.World?.Inventory is { } bag)
        {
            a[0] = bag.Catalog.Items.Max(item => item.Category) + 1;
            return;
        }
        if (Items?.TryMethod(name, receiver, a) == true) return;
        switch (receiver, name, a.Length)
        {
            case (_, "SetMapParams", 3) when ReferenceEquals(receiver, _room.World?.Marks) && receiver != null:
                Stub($"SetMapParams {string.Join(' ', a.Select(Show))}");
                _room.World!.Quests?.FocusMap(a);
                return;
            case (string scene, "GetName", 1) when scene == _room.Scene:
                a[0] = _room.SceneName;
                return;
            // The user is assumed to stand on the ground (container handler 0).
            case (ObjectRoom.PlayerHandle, "IsOnGround", 1):
                a[0] = true;
                return;
            case (int handle, "SetProperty", 2) when _room.Get(handle) is { } target:
                target.SetProperty(Text(a[0]), Integer(a[1]));
                return;
            case (int handle, "GetProperty", 2) when _room.Get(handle) is { } target:
                a[1] = target.Definition.Voices.TryGetValue(Text(a[0]), out string? voice) ? voice : target.GetProperty(Text(a[0]));
                return;
            case (int handle, "HasProperty", 2) when _room.Get(handle) is { } target:
                a[1] = target.HasProperty(Text(a[0]));
                return;
        }
        if (TryWorldMethod(name, receiver, a)) return;
        throw new UnsupportedFormatException($"Unsupported object method {name}/{a.Length}.");
    }

    /// <summary>Requests a point. Outdoor points read as missing unless the room was given the outdoor scene's points.</summary>
    public ScenePoint? GetLocator(string scene, string name)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(name);
        bool isOutdoor = scene == WorldStart.OutdoorScene;
        ScenePoint? point = scene == _room.Scene ? WorldStart.FindLocator(_room.Points, name) :
            isOutdoor ? _room.OutdoorPoints == null ? null : WorldStart.FindLocator(_room.OutdoorPoints, name) :
            _room.World?.GetLocator(scene, name);
        Record(isOutdoor && _room.OutdoorPoints == null
            ? $"GetLocator {name} found=False outdoor=unloaded" : $"GetLocator {name} found={point != null}");
        return point;
    }

    /// <summary>Opcodes 86 and 87: one word, a handler ID of the same file in 790 of 810 corpus sites.
    /// Recorded only. Hypothesis: 87 blocks the handler while its window is open and 86 releases it.</summary>
    public void Event(int opcode, int id) =>
        Record(string.Create(CultureInfo.InvariantCulture, $"Event{opcode} handler={id}"));

    /// <summary>Stops on an instruction form without corpus evidence.</summary>
    public bool Unproven(int index, int opcode)
    {
        string text = string.Create(CultureInfo.InvariantCulture, $"Unproven object operation {opcode} at instruction {index}.");
        Record(text);
        throw new UnsupportedFormatException(text);
    }

    /// <summary>Counts backward transfers so a wrong interpretation cannot hang a run.</summary>
    public void Loop()
    {
        if (++_loopCount > MaxLoopIterations) throw new UnsupportedFormatException("Too many object script loop iterations.");
    }

    // Item natives exist once the world has an inventory (ENG-33 D1-V). Created on first use.
    private ItemNatives? Items => _items ??= _room.World?.Inventory is { } inventory
        ? new ItemNatives(inventory, ObjectRoom.PlayerHandle, null, Record) : null;

    // The container window is not modelled: with an inventory, the first use moves everything the container's Extras list into
    // the player's items (hypothesis for the window's transfer; the original lets the player pick).
    private void Barter(object? user)
    {
        IReadOnlyList<ItemAmount> contents = _room.World?.Inventory?.ExtrasItems?.Invoke(Definition.Extras) ?? [];
        bool isTaking = _room.World?.Inventory is not null && !_isContainerTaken && contents.Count > 0;
        Record($"Barter user={Show(user)} capacity={Show(Definition.ContainerCapacity)} items={(_isContainerTaken ? 0 : contents.Count)}");
        if (!isTaking) return;
        _isContainerTaken = true;
        foreach (ItemAmount stack in contents)
            Record($"Take {stack.Name} x{stack.Count} result={_room.World!.Inventory!.Add(stack.Name, stack.Count)}");
    }

    private void Record(string text) => _room.Record($"{Name}: {text}");

    private static string Text(object? value) => value as string ??
        throw new UnsupportedFormatException("Expected a script string.");

    private static int Integer(object? value) => value switch
    {
        int i => i,
        bool b => b ? 1 : 0,
        _ => throw new UnsupportedFormatException("Expected a script integer.")
    };

    private static string Show(object? value) => value switch
    {
        null => "null",
        string s => s,
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? ""
    };
}
