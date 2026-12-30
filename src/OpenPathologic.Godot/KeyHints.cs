using Godot;

namespace OpenPathologic.Godot;

/// <summary>What a hint explains.</summary>
internal enum KeyHint { Skip, Walk, Use, Move, Map, Diary, Items, Save, Lockpick, Fight }

/// <summary>Short lines at the foot of the screen that name a key the first time it is needed (ENG-92). They are ours: the original has none.
/// One shows at a time and once per player: <see cref="GameSettings"/> keeps which ones, so checks and captures, which run without it,
/// have none. Not thread-safe.</summary>
internal sealed partial class KeyHints : CanvasLayer
{
    private const double ShowSeconds = 6, PauseSeconds = 1.5, FadeSeconds = 0.4;
    // Shown for this long, a hint counts as seen even if what it explains is done at once.
    private const double SeenSeconds = 2;

    private readonly Queue<KeyHint> _waiting = new();
    private readonly HashSet<KeyHint> _again = [];
    private readonly Label _label = new() { HorizontalAlignment = HorizontalAlignment.Center, MouseFilter = Control.MouseFilterEnum.Ignore, Visible = false };
    private KeyHint? _shown;
    private double _seconds, _pause;

    internal KeyHints(int layer)
    {
        Layer = layer;
        OriginalFont.Shade(_label);
        AddChild(_label);
    }

    /// <summary>Whether something is on screen that a hint must not cover.</summary>
    internal Func<bool> IsCovered { get; init; } = () => false;

    /// <summary>The hint on screen, or empty.</summary>
    internal string Text => _label.Visible ? _label.Text : "";

    /// <summary>Whether a hint was neither shown nor asked for.</summary>
    internal bool Needs(KeyHint hint) => GameSettings.Of(GetTree())?.Needs(hint) == true && _shown != hint && !_waiting.Contains(hint);

    /// <summary>Asks for a hint, which shows once in the life of the settings.</summary>
    internal void Offer(KeyHint hint)
    {
        if (Needs(hint)) _waiting.Enqueue(hint);
    }

    /// <summary>Shows a hint again, seen or not, before those that wait. An urgent one takes the place of the one on screen.</summary>
    internal void Remind(KeyHint hint, bool isUrgent = false)
    {
        if (GameSettings.Of(GetTree())?.Values.Hints != true || _shown == hint || !_again.Add(hint)) return;
        KeyHint[] others = [.. _waiting.Where(each => each != hint)];
        _waiting.Clear();
        foreach (KeyHint each in others.Prepend(hint)) _waiting.Enqueue(each);
        if (isUrgent) (_shown, _pause) = (null, 0);
    }

    public override void _Process(double delta) => Tick(delta, IsCovered());

    /// <summary>One frame of real time. A covered hint waits.</summary>
    internal void Tick(double seconds, bool isCovered = false)
    {
        _label.Visible = _shown != null && !isCovered;
        if (isCovered || GameSettings.Of(GetTree()) is not { } settings) return;
        if (_shown is not { } hint)
        {
            _pause -= seconds;
            if (_pause <= 0) Next(settings);
            return;
        }
        double before = _seconds;
        _seconds += seconds;
        if (before < SeenSeconds && _seconds >= SeenSeconds) settings.MarkSeen(hint);
        if (_seconds >= ShowSeconds)
        {
            (_shown, _pause, _label.Visible) = (null, PauseSeconds, false);
            return;
        }
        Fade();
    }

    private void Next(GameSettings settings)
    {
        while (_waiting.TryDequeue(out KeyHint hint))
        {
            string text = Describe(hint);
            bool again = _again.Remove(hint) && settings.Values.Hints;
            if (text.Length == 0 || !again && !settings.Needs(hint)) continue;
            (_shown, _seconds) = (hint, 0);
            Vector2 size = GetViewport().GetVisibleRect().Size;
            float scale = size.Y / 1080;
            _label.Text = text;
            _label.Position = new Vector2(0, 950 * scale);
            _label.Size = new Vector2(size.X, 40 * scale);
            _label.AddThemeFontSizeOverride("font_size", Math.Max(1, (int)MathF.Round(26 * scale)));
            _label.Visible = true;
            Fade();
            return;
        }
    }

    private void Fade() => _label.Modulate = Colors.White with { A = (float)Math.Clamp(Math.Min(_seconds, ShowSeconds - _seconds) / FadeSeconds, 0, 1) };

    // Empty when the player left the action without a key.
    private static string Describe(KeyHint hint) => hint switch
    {
        KeyHint.Skip => "Skip the film  [any key]",
        KeyHint.Walk when Gamepad.IsInUse => "Walk  [Left stick]      Look  [Right stick]",
        KeyHint.Move when Gamepad.IsInUse => Join("Walk  [Left stick]", Line("Run", Gamepad.Run), Line("Jump", KeyMap.Jump), Line("Sneak", KeyMap.Sneak)),
        KeyHint.Walk => Line("Walk", KeyMap.Forward, KeyMap.Left, KeyMap.Back, KeyMap.Right) is { Length: > 0 } walk ? $"{walk}      Look  [Mouse]" : "",
        KeyHint.Use => Line("Use", KeyMap.Use),
        KeyHint.Move => Join(Line("Walk", KeyMap.Forward, KeyMap.Left, KeyMap.Back, KeyMap.Right) + (KeyMap.IsFree(Key.Up) ? "" : "  [Arrows]"),
            KeyMap.IsFree(Key.Shift) ? "Run  [Shift]" : "", Line("Jump", KeyMap.Jump), Line("Sneak", KeyMap.Sneak)),
        KeyHint.Fight => Join(Line("Weapon out or away", KeyMap.Holster), Line("Strike", KeyMap.Shoot), Line("Fists", KeyMap.HandCombat)),
        KeyHint.Map => Line("Map", KeyMap.Map),
        KeyHint.Diary => Line("Diary", KeyMap.Diary),
        KeyHint.Items => Line("Items", KeyMap.Inventory),
        KeyHint.Save => Line("Save", KeyMap.QuickSave) is { Length: > 0 } save ? $"{save}      {Line("Load", KeyMap.QuickLoad)}".TrimEnd() : "",
        KeyHint.Lockpick => Line("Equip the lockpick", KeyMap.Inventory) is { Length: > 0 } equip && Line("Pick the lock", KeyMap.Shoot) is { Length: > 0 } pick
            ? $"{equip}      {pick}" : "",
        _ => ""
    };

    private static string Join(params string[] lines) => string.Join("      ", lines.Where(line => line.Length > 0));

    private static string Line(string what, params string[] actions)
    {
        string[] keys = [.. actions.Select(KeyMap.FirstName)];
        return keys.Contains("") ? "" : $"{what}  [{string.Join(' ', keys)}]";
    }
}
