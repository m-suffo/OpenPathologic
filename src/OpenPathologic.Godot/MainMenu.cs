using Godot;
using OpenPathologic.Formats;
using OpenPathologic.Runtime;
using System.Globalization;
using System.Xml.Linq;

namespace OpenPathologic.Godot;

/// <summary>The main menu and the character choice, from the 1920×1080 forms <c>game</c>, <c>game_logo</c>, <c>game_buttons</c> and
/// <c>game_choose_pers</c> (<c>ui_game.bin</c>, <c>ui_choose_pers.bin</c>), scaled by height. The same menu follows the player's death:
/// <c>gameover_1920x1080.xml</c> is this one. Escape during the game opens it with the entries of
/// <c>ingame_buttons.xml</c> (<c>ui_ingame.bin</c>). The original offers the three characters from the first game on. Optional campaigns
/// say "Coming soon" without their local import or in the demo. Not thread-safe.</summary>
internal sealed partial class MainMenu : CanvasLayer
{
    internal const string NotYet = "Coming soon";
    private const string NewGame = "newgame", LoadGame = "loadgame", QuitGame = "quitgame", Continue = "continue", Save = "savegame", Options = "gameoptions";
    private static readonly Vector2 Design = new(1920, 1080);
    // ui.txt: name and description, by the form name of the portrait (handler 200 of ui_choose_pers.bin).
    private static readonly Dictionary<string, (int Name, int Text)> Characters = new(StringComparer.Ordinal)
    {
        ["danko"] = (202, 203),
        ["burah"] = (205, 206),
        ["klara"] = (208, 209)
    };

    private readonly PlayerArt _art;
    private readonly bool _inGame, _isDemo;
    private readonly string _saveFolder;
    private readonly TextureRect _picture = new()
    {
        ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
        StretchMode = TextureRect.StretchModeEnum.Scale,
        MouseFilter = Control.MouseFilterEnum.Stop
    };
    private readonly Control _canvas = new() { Size = Design, MouseFilter = Control.MouseFilterEnum.Ignore };
    private readonly Control _buttons = new() { Size = Design, MouseFilter = Control.MouseFilterEnum.Ignore };
    private readonly Control _choice = new() { Size = Design, MouseFilter = Control.MouseFilterEnum.Ignore, Visible = false };
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly Label _soon = new() { Text = NotYet, MouseFilter = Control.MouseFilterEnum.Ignore, Visible = false };
    private readonly Label _name = new() { MouseFilter = Control.MouseFilterEnum.Ignore };
    private readonly Label _text = new() { MouseFilter = Control.MouseFilterEnum.Ignore, AutowrapMode = TextServer.AutowrapMode.WordSmart };
    private AudioStreamPlayer? _music;
    private readonly Label _notice = new() { MouseFilter = Control.MouseFilterEnum.Ignore, HorizontalAlignment = HorizontalAlignment.Center };
    private bool _canLoad;
    private bool _done;

    /// <param name="saveFolder">Where the saved games are.</param>
    /// <param name="inGame">Whether this is the menu Escape opens over a running game.</param>
    /// <param name="isDemo">Whether only the Bachelor can be chosen; without it, as this run says.</param>
    internal MainMenu(PlayerArt art, string saveFolder, bool inGame = false, bool? isDemo = null)
    {
        (_art, _saveFolder, _inGame, _isDemo) = (art, saveFolder, inGame, isDemo ?? !DevTools.AreOn);
        // The game under it waits.
        ProcessMode = ProcessModeEnum.Always;
        Layer = 30;
        Visible = false;
        if (Image(art.Form(inGame ? "ingame_1920x1080.xml" : "game_1920x1080.xml"), "default") is { } picture) _picture.Texture = art.Slice(picture);
        AddChild(_picture);
        AddChild(_canvas);
        _canvas.AddChild(_buttons);
        _canvas.AddChild(_choice);
        BuildButtons();
        BuildChoice();
        // Ours: why the game could not be saved, under the list.
        _notice.ZIndex = 1;
        _notice.Position = new Vector2(560, 790);
        _notice.Size = new Vector2(800, 30);
        _notice.AddThemeFontSizeOverride("font_size", 18);
        _canvas.AddChild(_notice);
    }

    /// <summary>What "New game" does instead of opening the character choice, which must come in the end.</summary>
    internal Action? BeforeChoice { get; set; }

    /// <summary>Raised once when the player starts a new game as one of the characters.</summary>
    internal event Action<Protagonist>? Started;

    /// <summary>Requests the chosen save. The receiver returns a refusal message, or null on success.</summary>
    internal Func<string, string?>? Loading { get; set; }

    /// <summary>Raised with the file to write. The receiver returns why it could not, or null.</summary>
    internal Func<string, string?>? Saving { get; set; }

    /// <summary>Raised when the player goes back to the running game.</summary>
    internal event Action? Continued;

    /// <summary>Raised when the player quits.</summary>
    internal event Action? Quitting;

    /// <summary>Whether the character choice shows instead of the entries.</summary>
    internal bool IsChoosing => _choice.Visible;

#if IMPORTED_SCENE
    /// <summary>The list of saved games, while it shows.</summary>
    internal SaveWindow? Slots { get; private set; }
#endif

    /// <summary>The settings, while they show.</summary>
    internal SettingsWindow? Settings { get; private set; }

    /// <summary>The brightness page of the first start, while it shows.</summary>
    internal BrightnessPage? Brightness { get; private set; }

    /// <summary>The message under the list of saved games.</summary>
    internal string Notice => _notice.Text;

    /// <summary>Shows a message of the game on the main page, until a window opens or closes.</summary>
    internal void Notify(string text) => _notice.Text = text;

    /// <summary>Whether "Load game" can be used (a saved game exists).</summary>
    internal bool CanLoad => _canLoad;

    /// <summary>The entry under the pointer or the keys, or empty.</summary>
    internal string Selected { get; private set; } = "";

    /// <summary>The name and the text under the portraits.</summary>
    internal string Description => $"{_name.Text}|{_text.Text}";

    /// <summary>The entries of the page that shows, from the form.</summary>
    internal IEnumerable<string> Entries => _entries.Where(entry => entry.Value.IsPortrait == IsChoosing).Select(entry => entry.Key);

    /// <summary>Shows the menu with its music.</summary>
    internal void Open()
    {
        _canLoad = HasSaves();
        _done = false;
        CloseWindow();
        ShowPage(choosing: false);
        foreach (Entry entry in _entries.Values) entry.SetHot(false);
        Visible = true;
        Input.MouseMode = Input.MouseModeEnum.Visible;
        PlayMusic();
    }

    /// <summary>Hides the menu and stops its music.</summary>
    internal void Close()
    {
        CloseWindow();
        _music?.Stop();
        Visible = false;
    }

    private bool HasSaves() =>
#if IMPORTED_SCENE
        SaveSlots.Any(_saveFolder);
#else
        false;
#endif

    // ui_ingame.bin: a window takes the place of the logo and the entries, which come back when it closes.
    private void OpenWindow(Control window)
    {
        ShowPage(choosing: false);
        _buttons.Visible = false;
        _canvas.AddChild(window);
    }

    private void CloseWindow()
    {
        _notice.Text = "";
        Control? window = (Control?)Settings ?? Brightness;
        Settings = null;
        Brightness = null;
#if IMPORTED_SCENE
        window ??= Slots;
        Slots = null;
#endif
        if (window == null) return;
        _canvas.RemoveChild(window);
        window.QueueFree();
        _canLoad = HasSaves();
        ShowPage(choosing: false);
        foreach (Entry entry in _entries.Values) entry.SetHot(false);
    }

    private bool HasWindow =>
#if IMPORTED_SCENE
        Slots != null ||
#endif
        Settings != null || Brightness != null;

#if IMPORTED_SCENE
    private void OpenSlots(bool saves)
    {
        Slots = new SaveWindow(_art, _saveFolder, saves);
        Slots.Picked += slot =>
        {
            if (_done) return;
            if (!saves)
            {
                _done = true;
                if (Loading?.Invoke(slot!.Path) is { } refusal)
                {
                    _done = false;
                    _notice.Text = refusal;
                }
                return;
            }
            if (Saving?.Invoke(slot?.Path ?? SaveSlots.NewPath(_saveFolder)) is { } reason) _notice.Text = reason;
            else GoOn();
        };
        OpenWindow(Slots);
    }
#endif

    private void OpenSettings(GameSettings settings)
    {
        Settings = new SettingsWindow(_art, settings);
        Settings.Closed += () => Callable.From(CloseWindow).CallDeferred();
        OpenWindow(Settings);
    }

    /// <summary>Lets the player fit the picture to the screen, once: the first time the game opens with these settings.</summary>
    internal void AskBrightness(GameSettings settings)
    {
        if (settings.Values.AskedBrightness || HasWindow) return;
        Brightness = new BrightnessPage(_art, settings);
        Brightness.Closed += () =>
        {
            settings.Apply(settings.Values with { AskedBrightness = true });
            settings.Save();
            Callable.From(CloseWindow).CallDeferred();
        };
        OpenWindow(Brightness);
    }

    private void GoOn()
    {
        _done = true;
        Continued?.Invoke();
    }

    /// <summary>Escape: out of a window, out of the character choice, or back to the game.</summary>
    internal void Back()
    {
        if (Settings?.BrightnessPage is { } page) page.Cancel();
        else if (Brightness != null) Brightness.Cancel();
        else if (Settings != null) Settings.Cancel();
        else if (HasWindow) CloseWindow();
        else if (IsChoosing) ShowPage(choosing: false);
        else if (_inGame && !_done) GoOn();
    }

    /// <summary>Points at an entry, as the mouse does; empty for none.</summary>
    internal void Select(string name)
    {
        if (Selected == name || name.Length > 0 && !Entries.Contains(name)) return;
        Selected = name;
        foreach ((string key, Entry entry) in _entries) entry.SetHot(key == name);
        bool usable = name.Length == 0 || IsUsable(name);
        _soon.Visible = !IsChoosing && !usable && name != LoadGame;
        if (_soon.Visible)
        {
            Rect2 place = _entries[name].Rect;
            _soon.Position = new Vector2(place.End.X + 16, place.Position.Y);
            _soon.Size = new Vector2(300, place.Size.Y);
        }
        bool known = Characters.TryGetValue(name, out (int Name, int Text) character);
        _name.Text = known ? _art.Strings.GetValueOrDefault(character.Name, "") : "";
        _text.Text = !known ? "" : usable ? _art.Strings.GetValueOrDefault(character.Text, "") : NotYet;
    }

    /// <summary>Presses an entry, as a click does. Returns false when it cannot be used.</summary>
    internal bool Press(string name)
    {
        if (_done || !Visible || HasWindow || !Entries.Contains(name) || !IsUsable(name)) return false;
        switch (name)
        {
            case NewGame when BeforeChoice != null:
                BeforeChoice();
                break;
            case NewGame:
                ShowPage(choosing: true);
                break;
            case var _ when Playable(name) is { } hero:
                _done = true;
                Started?.Invoke(hero);
                break;
            case Continue:
                GoOn();
                break;
#if IMPORTED_SCENE
            case LoadGame or Save:
                OpenSlots(saves: name == Save);
                break;
#endif
            case Options:
                OpenSettings(GameSettings.Of(GetTree())!);
                break;
            case QuitGame:
                Quitting?.Invoke();
                break;
        }
        return true;
    }

    private Protagonist? Playable(string name) => Protagonist.All.FirstOrDefault(hero => hero.Key == name && Imported.CanPlay(hero) &&
        (hero == Protagonist.Bachelor || !_isDemo));

    private bool IsUsable(string name) => name is NewGame or QuitGame or Continue or Save || Playable(name) != null || name == LoadGame && _canLoad ||
        name == Options && IsInsideTree() && GameSettings.Of(GetTree()) != null;

    /// <summary>Goes to the character choice, or back to the entries.</summary>
    internal void ShowPage(bool choosing)
    {
        Select("");
        _choice.Visible = choosing;
        _buttons.Visible = !choosing;
    }

    private void BuildButtons()
    {
        foreach (XElement part in _art.Form("game_logo_1920x1080.xml").Descendants("form"))
            if (Image(part, "default") is { } logo) _buttons.AddChild(Picture(logo, RectOf(part)));
        foreach (XElement part in _art.Form(_inGame ? "ingame_buttons_1920x1080.xml" : "game_buttons_1920x1080.xml").Elements("form"))
        {
            if (Image(part, "default") is not { } normal || Image(part, "highlight") is not { } lit) continue;
            string name = (string?)part.Attribute("name") ?? "";
            Rect2 rect = RectOf(part);
            TextureRect dark = Picture(normal, rect), bright = Picture(lit, rect);
            _buttons.AddChild(dark);
            _buttons.AddChild(bright);
            Add(name, isPortrait: false, rect, _buttons, hot =>
            {
                bright.Visible = hot && IsUsable(name);
                dark.Visible = !bright.Visible;
                dark.Modulate = IsUsable(name) ? Colors.White : new Color(1, 1, 1, 0.45f);
            });
        }
        _soon.VerticalAlignment = VerticalAlignment.Center;
        _soon.AddThemeFontSizeOverride("font_size", 20);
        _buttons.AddChild(_soon);
    }

    private void BuildChoice()
    {
        foreach (XElement part in _art.Form("game_choose_pers_1920x1080.xml").Descendants("form"))
        {
            string name = (string?)part.Attribute("name") ?? "";
            Rect2 rect = RectOf(part);
            if (name == "player_name") Write(_name, rect, 16);
            else if (name == "player_desc")
                Write(_text, rect with { Size = new Vector2(745, 300) }, 14);
            else if (Image(part, "default") is { } image)
            {
                _choice.AddChild(Picture(image, rect));
                if (!Characters.ContainsKey(name) || Image(part, "disabled") is not { } veil) continue;
                TextureRect shade = Picture(veil, rect);
                _choice.AddChild(shade);
                bool usable = IsUsable(name);
                Add(name, isPortrait: true, rect, _choice, hot => shade.Visible = !hot || !usable);
                if (!usable) Mark(rect);
            }
        }
    }

    // "Coming soon" across the foot of a portrait that cannot be chosen yet.
    private void Mark(Rect2 rect)
    {
        var mark = new Label
        {
            Text = NotYet,
            Position = new Vector2(rect.Position.X, rect.End.Y - 44),
            Size = new Vector2(rect.Size.X, 34),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        mark.AddThemeFontSizeOverride("font_size", 22);
        OriginalFont.Shade(mark);
        _choice.AddChild(mark);
    }

    private void Write(Label label, Rect2 rect, int size)
    {
        label.Position = rect.Position;
        label.Size = rect.Size;
        label.AddThemeFontSizeOverride("font_size", size);
        _choice.AddChild(label);
    }

    private void Add(string name, bool isPortrait, Rect2 rect, Control page, Action<bool> look)
    {
        var area = new Control { Position = rect.Position, Size = rect.Size, MouseFilter = Control.MouseFilterEnum.Stop };
        area.MouseEntered += () => Select(name);
        area.MouseExited += () => { if (Selected == name) Select(""); };
        area.GuiInput += input =>
        {
            if (input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left }) Press(name);
        };
        page.AddChild(area);
        _entries[name] = new Entry(isPortrait, rect, look);
        look(false);
    }

    private TextureRect Picture(XElement image, Rect2 rect) => new()
    {
        Texture = _art.Slice(image),
        ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
        StretchMode = TextureRect.StretchModeEnum.Scale,
        MouseFilter = Control.MouseFilterEnum.Ignore,
        Position = rect.Position,
        Size = rect.Size
    };

    private static XElement? Image(XElement part, string state) =>
        part.Elements("image").FirstOrDefault(image => (string?)image.Attribute("name") == state);

    private static Rect2 RectOf(XElement part)
    {
        float Number(string name) => float.TryParse((string?)part.Attribute(name), NumberStyles.Float, CultureInfo.InvariantCulture, out float value)
            ? value : throw new MalformedDataException("A menu form lacks its rectangle.");
        return new Rect2(Number("x"), Number("y"), Number("w"), Number("h"));
    }

    private void PlayMusic()
    {
        const string music = "mainmenu.ogg";
        if (_music == null)
        {
            using SoundBank bank = SoundBank.Open(_art.Directory);
            if (!bank.HasFile(music)) return;
            long budget = 32 * 1024 * 1024;
            AudioStreamOggVorbis stream = bank.LoadFile(music, ref budget);
            stream.Loop = true;
            _music = new AudioStreamPlayer { Stream = stream, Bus = GameSettings.MusicBus };
            AddChild(_music);
        }
        _music.Play();
    }

    public override void _Ready()
    {
        Resize();
        GetViewport().SizeChanged += Resize;
    }

    public override void _ExitTree() => GetViewport().SizeChanged -= Resize;

    private void Resize()
    {
        Vector2 size = GetViewport().GetVisibleRect().Size;
        if (size.Y <= 0) return;
        _picture.Size = size;
        _canvas.Scale = Vector2.One * (size.Y / Design.Y);
        _canvas.Position = new Vector2((size.X - Design.X * _canvas.Scale.X) / 2, 0);
    }

    public override void _Input(InputEvent @event)
    {
        if (!Visible || @event is not InputEventKey { Pressed: true, Echo: false } key) return;
        GetViewport().SetInputAsHandled();
        switch (key.PhysicalKeycode)
        {
            case Key.Escape:
                Back();
                break;
            case Key.Enter or Key.KpEnter when (Brightness ?? Settings?.BrightnessPage) is { } page:
                page.Accept();
                break;
            case var _ when HasWindow:
                break;
            case Key.Up or Key.Left:
                Step(-1);
                break;
            case Key.Down or Key.Right:
                Step(1);
                break;
            case Key.Enter or Key.KpEnter or Key.Space when Selected.Length > 0:
                Press(Selected);
                break;
        }
    }

    private void Step(int direction)
    {
        // By place, not by form order: the form lists "quit" before "credits".
        string[] names = [.. Entries.OrderBy(name => _entries[name].Rect.Position.Y).ThenBy(name => _entries[name].Rect.Position.X)];
        int at = Array.IndexOf(names, Selected);
        Select(names[at < 0 ? (direction > 0 ? 0 : names.Length - 1) : (at + direction + names.Length) % names.Length]);
    }

    private sealed record Entry(bool IsPortrait, Rect2 Rect, Action<bool> SetHot);
}
