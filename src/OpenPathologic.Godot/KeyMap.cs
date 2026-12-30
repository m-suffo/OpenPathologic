using Godot;

namespace OpenPathologic.Godot;

/// <summary>Which keys and mouse buttons do what, with the action names of <c>init.cfg</c>. The choices are kept as one text with only what
/// differs from the start: <c>use=G;map=N,Mouse3</c>. Main thread only.</summary>
internal static class KeyMap
{
    internal const string Forward = "forward", Back = "back", Left = "left", Right = "right", Use = "use", Flashlight = "flashlight", Shoot = "shoot",
        AltShoot = "altshoot", Jump = "jump", Finder = "visir", Holster = "holster", HandCombat = "handcombat", Screenshot = "screenshot", Sneak = "sneak", Reload = "reload", Inventory = "inventory", Map = "map", Diary = "diary",
        Message = "message", Stats = "stats", People = "rescue", QuickSave = "qsave", QuickLoad = "qload";
    private const string MousePrefix = "Mouse";

    /// <summary>The actions of <c>ui_key_action_list.bin</c> this game has, in its order: text id, action and starting keys.
    /// J for the diary, C for the sheet and F9 are ours. The screenshot is only in <c>init.cfg</c>, so its text is the unused 39.</summary>
    internal static readonly IReadOnlyList<(int Text, string Action, string Keys)> Actions =
    [
        (33, Forward, "W,Up"), (34, Back, "S,Down"), (35, Left, "A,Left"), (36, Right, "D,Right"), (37, Use, "E"), (38, Jump, "Space"), (40, Flashlight, "F"),
        (41, Finder, "V"), (42, Shoot, "Mouse1"), (43, AltShoot, "Mouse2"), (44, Holster, "Tab"), (54, Sneak, "Ctrl"), (55, Reload, "R"), (45, Inventory, "I"),
        (46, Map, "M"), (47, Diary, "Q,J"), (48, Message, "L"), (49, Stats, "P,C"), (50, People, "T"), (56, HandCombat, "X"), (39, Screenshot, "F12"), (52, QuickSave, "F5"), (53, QuickLoad, "F8,F9")
    ];

    private static Dictionary<string, Bound[]> _current = Read("");

    private readonly record struct Bound(Key Key, MouseButton Button)
    {
        public override string ToString() => Button == MouseButton.None ? Key.ToString() : $"{MousePrefix}{(int)Button}";
    }

    /// <summary>Uses these choices from now on.</summary>
    internal static void Apply(string choices) => _current = Read(choices);

    /// <summary>Whether the event is the first press of a key, or of the gamepad's button, of the action.</summary>
    internal static bool IsPressed(InputEvent input, string action) => input is InputEventAction { Pressed: true } button ? button.Action == action :
        input.IsPressed() && !input.IsEcho() && Of(input) is { } pressed && _current[action].Contains(pressed);

    /// <summary>Whether a key of the action is down.</summary>
    internal static bool IsHeld(string action) => Gamepad.IsHeld(action) || _current[action].Any(bound =>
        bound.Button == MouseButton.None ? Input.IsPhysicalKeyPressed(bound.Key) : Input.IsMouseButtonPressed(bound.Button));

    /// <summary>Whether no action took a key that has a fixed use of ours: Shift to run, F10 and F11.</summary>
    internal static bool IsFree(Key key) => !_current.Values.Any(keys => keys.Contains(new Bound(key, MouseButton.None)));

    /// <summary>Gives the pressed key to the action, as the original does: its other keys are forgotten, and so is the key in any other
    /// action. Null when it is not a key that can be given.</summary>
    internal static string? Rebind(string choices, string action, InputEvent input)
    {
        if (Of(input) is not { } pressed) return null;
        Dictionary<string, Bound[]> keys = Read(choices);
        foreach (string other in keys.Keys.ToList()) keys[other] = [.. keys[other].Where(bound => bound != pressed)];
        keys[action] = [pressed];
        return Write(keys);
    }

    /// <summary>The keys of an action as the player reads them.</summary>
    internal static string Names(string choices, string action) => string.Join(" , ", Read(choices)[action].Select(Name));

    /// <summary>The first key of an action now, or its button on a gamepad in use, as the player reads it, or empty.</summary>
    internal static string FirstName(string action) => Gamepad.IsInUse ? Gamepad.NameOf(action) : _current[action] is [var first, ..] ? Name(first) : "";

    /// <summary>The same choices without what cannot be understood, for a text that comes from a file.</summary>
    internal static string Clean(string choices) => Write(Read(choices));

    private static string Name(Bound bound)
    {
        if (bound.Button != MouseButton.None) return $"Mouse {(int)bound.Button}";
        // The letter printed on the player's keyboard.
        Key label = DisplayServer.GetName() == "headless" ? bound.Key : DisplayServer.KeyboardGetKeycodeFromPhysical(bound.Key);
        return OS.GetKeycodeString(label == Key.None ? bound.Key : label);
    }

    private static Bound? Of(InputEvent input) => input switch
    {
        InputEventKey { PhysicalKeycode: not (Key.None or Key.Escape) } key => new Bound(key.PhysicalKeycode, MouseButton.None),
        InputEventMouseButton { ButtonIndex: MouseButton.Left or MouseButton.Right or MouseButton.Middle or MouseButton.Xbutton1 or MouseButton.Xbutton2 } click =>
            new Bound(Key.None, click.ButtonIndex),
        _ => null
    };

    private static Dictionary<string, Bound[]> Read(string choices)
    {
        Dictionary<string, Bound[]> keys = Actions.ToDictionary(each => each.Action, each => Parse(each.Keys), StringComparer.Ordinal);
        var given = new Dictionary<string, Bound[]>(StringComparer.Ordinal);
        foreach (string choice in choices.Split(';'))
            if (choice.Split('=') is [var action, var chosen] && keys.ContainsKey(action)) given[action] = keys[action] = Parse(chosen);
        // A key the player gave away before an action had it at the start (Space, before jumping) stays where the player put it.
        foreach (string action in keys.Keys.Except(given.Keys).ToList())
            keys[action] = [.. keys[action].Where(bound => !given.Values.Any(others => others.Contains(bound)))];
        return keys;
    }

    private static Bound[] Parse(string keys) => [.. keys.Split(',').Select(Parsed).OfType<Bound>().Distinct()];

    private static Bound? Parsed(string name)
    {
        if (name.StartsWith(MousePrefix, StringComparison.Ordinal) && int.TryParse(name.AsSpan(MousePrefix.Length), out int button))
        {
            using var click = new InputEventMouseButton { ButtonIndex = (MouseButton)button };
            return Of(click);
        }
        return Enum.TryParse(name, out Key key) && Enum.IsDefined(key) && key is not (Key.None or Key.Escape) ? new Bound(key, MouseButton.None) : null;
    }

    private static string Write(Dictionary<string, Bound[]> keys) => string.Join(';', Actions
        .Where(each => !keys[each.Action].SequenceEqual(Parse(each.Keys))).Select(each => $"{each.Action}={string.Join(',', keys[each.Action])}"));
}
