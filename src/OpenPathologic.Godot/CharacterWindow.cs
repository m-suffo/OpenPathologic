using Godot;
using OpenPathologic.Formats;
using OpenPathologic.Runtime;
using System.Globalization;
using System.Xml.Linq;

namespace OpenPathologic.Godot;

/// <summary>The character sheet, laid out from <c>character_1920x1080.xml</c> (ENG-43e). Forms sit at their XML rectangles in the
/// 1920×1080 design, scaled by height and centred. As the form's scripts do, it shows the name (<c>ui.txt</c> 714, 713 or 715 by the
/// world's <c>branch</c>) and the photo, the time, the five stat bars, the reputation and the four armour bars with their labels
/// (700 to 712). Money and worn items are not in it. Armour: the player's own physical armour plus the fixed constants of the worn
/// clothes (PROVISIONAL, ENG-43t: no wear, the <c>OnSelect</c> scripts are not run), as fractions of 100. Not thread-safe.</summary>
internal sealed partial class CharacterWindow : CanvasLayer
{
    private static readonly string[] StatNames = ["health", "immunity", "hunger", "tiredness", "infection"];
    // Bar form, ui.txt label. Health to infection read the stats; reputation and the armours are ENG-43o.
    private static readonly (string Bar, int Text)[] ExtraBars =
        [("reputation", 700), ("armor_phys", 706), ("armor_bullet", 707), ("armor_fire", 708), ("armor_disease", 709)];
    // The three pool strings of ui_player_stats_photo.bin, in branch order 0, 1, other.
    private static readonly string[] Photos = ["ui/stat_Danko.png", "ui/stat_Burah.png", "ui/stat_Klara.png"];
    private static readonly int[] NameTexts = [714, 713, 715];
    // The greys ui_player_stats_name.bin and ui_player_stat_text.bin print with.
    private const float NameGrey = 0.655f, TitleGrey = 0.373f;
    private readonly PlayerArt _art;
    private readonly PlayerState _state;
    private readonly PlayerGear _gear;
    private readonly GameClock _clock;
    private readonly Func<IReadOnlyDictionary<string, object?>?> _variables;
    private readonly Control _canvas = new();
    private readonly Dictionary<string, (TextureRect Fill, AtlasTexture Slice, float Width)> _bars = [];
    private readonly Dictionary<string, Label> _labels = [];
    private readonly TextureRect _photo = new()
    {
        ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
        StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
        MouseFilter = Control.MouseFilterEnum.Ignore
    };
    private Rect2 _peopleButton;

    /// <summary>Creates the sheet. <paramref name="variables"/> returns the world variables (for <c>branch</c>), or null before a
    /// world exists.</summary>
    internal CharacterWindow(PlayerArt art, PlayerState state, PlayerGear gear, GameClock clock,
        Func<IReadOnlyDictionary<string, object?>?> variables)
    {
        _art = art;
        _state = state;
        _gear = gear;
        _clock = clock;
        _variables = variables;
        Layer = 20;
        Visible = false;
        AddChild(_canvas);
        Build(art.Form("character_1920x1080.xml"));
    }

    /// <summary>Raised when the window closes (Escape or the key).</summary>
    internal event Action? Closed;

    /// <summary>Raised when the player presses the people button.</summary>
    internal event Action? PeopleRequested;

    /// <summary>The five bar widths in design units: health, immunity, hunger, tiredness, infection.</summary>
    internal IEnumerable<float> BarWidths => StatNames.Select(name => _bars[name].Fill.Size.X);

    /// <summary>The width in design units of the bar with this form name ("reputation", "armor_phys" and so on).</summary>
    internal float BarWidth(string name) => _bars[name].Fill.Size.X;

    /// <summary>The player's name line.</summary>
    internal string NameText => _labels.TryGetValue("character_name", out Label? label) ? label.Text : "";

    /// <summary>The texture name of the photo now shown, or "" without one.</summary>
    internal string PhotoName { get; private set; } = "";

    /// <summary>Whether the photo form drew a texture.</summary>
    internal bool HasPhoto => _photo.Texture != null;

    /// <summary>The text of a stat label ("health_text" and so on).</summary>
    internal string StatLabel(string name) => _labels[name].Text;

    /// <summary>The time line, "6 : 21 Day 1".</summary>
    internal string TimeText => _labels.TryGetValue("current_time", out Label? label) ? label.Text : "";

    private void Build(XElement root)
    {
        foreach (XElement form in root.DescendantsAndSelf("form"))
        {
            string name = (string?)form.Attribute("name") ?? string.Empty;
            string? script = (string?)form.Attribute("script");
            var rect = new Rect2(Number(form, "x"), Number(form, "y"), Number(form, "w"), Number(form, "h"));
            switch (script)
            {
                case "ui_player_stats_bar.bin": AddBar(name, form, rect); break;
                case "ui_dynamic_text.bin": AddLabel(name, form, rect); break;
                case "ui_button.bin":
                    Plain(form, rect, "default");
                    Plain(form, rect, "text");
                    if (name == "people_button") _peopleButton = rect;
                    break;
                case "ui_player_stats_name.bin": AddLabel(name, form, rect, NameGrey); break;
                case "ui_player_stats_time.bin": AddLabel(name, form, rect, 1); break;
                case "ui_player_stats_photo.bin": Place(_photo, rect); break;
                case "ui_player_stat_text.bin": AddLabel(name, form, rect, TitleGrey); break;
                default: Plain(form, rect, "default"); break;
            }
        }
    }

    private static float Number(XElement form, string name) =>
        float.TryParse((string?)form.Attribute(name), NumberStyles.Float, CultureInfo.InvariantCulture, out float value)
            ? value : throw new MalformedDataException("A UI form lacks its rectangle.");

    private static int FontSize(XElement form, int fallback) =>
        int.TryParse((string?)form.Element("font")?.Attribute("size"), NumberStyles.None, CultureInfo.InvariantCulture, out int size)
            ? size : fallback;

    private static XElement? Image(XElement form, string name) =>
        form.Elements("image").FirstOrDefault(i => (string?)i.Attribute("name") == name);

    private void Place(Control control, Rect2 rect)
    {
        _canvas.AddChild(control);
        control.Position = rect.Position;
        control.Size = rect.Size;
    }

    private void Plain(XElement form, Rect2 rect, string image)
    {
        if (Image(form, image) is { } element)
            Place(new TextureRect
            {
                Texture = _art.Slice(element),
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.Scale,
                TextureFilter = CanvasItem.TextureFilterEnum.Nearest,
                MouseFilter = Control.MouseFilterEnum.Ignore
            }, rect);
    }

    private void AddBar(string name, XElement form, Rect2 rect)
    {
        Plain(form, rect, "default");
        if (Image(form, "r1") is not { } fillImage) return;
        AtlasTexture slice = _art.Slice(fillImage);
        var fill = new TextureRect
        {
            Texture = slice,
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.Scale,
            TextureFilter = CanvasItem.TextureFilterEnum.Nearest,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        Place(fill, new Rect2(rect.Position, new Vector2(0, rect.Size.Y)));
        _bars[name] = (fill, slice, rect.Size.X);
    }

    // The lines with a grey of their own stand centred in their box; the stat labels start at its top.
    private void AddLabel(string name, XElement form, Rect2 rect, float? grey = null)
    {
        var label = new Label { VerticalAlignment = grey == null ? VerticalAlignment.Top : VerticalAlignment.Center, MouseFilter = Control.MouseFilterEnum.Ignore, ClipText = true };
        label.AddThemeFontSizeOverride("font_size", FontSize(form, 20));
        if (grey is { } shade) label.Modulate = new Color(shade, shade, shade);
        Place(label, rect);
        // The original's boxes are lower than a line of text (ENG-180): what does not fit goes out evenly above and below.
        float excess = label.GetCombinedMinimumSize().Y - rect.Size.Y;
        if (grey != null && excess > 0) label.Position -= new Vector2(0, excess / 2);
        _labels[name] = label;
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
        float scale = size.Y / 1080;
        _canvas.Scale = Vector2.One * scale;
        _canvas.Position = new Vector2((size.X - 1920 * scale) / 2, 0);
    }

    /// <summary>Opens the window.</summary>
    internal void Open()
    {
        Visible = true;
        Refresh();
    }

    /// <summary>Hides the window. Reports through <see cref="Closed"/>.</summary>
    internal void Close()
    {
        if (!Visible) return;
        Visible = false;
        Closed?.Invoke();
    }

    /// <summary>Redraws the bars, labels and time from the player state.</summary>
    internal void Refresh()
    {
        double[] values = [_state.Health, _state.Immunity, _state.Hunger, _state.Tiredness, _state.Disease];
        for (int i = 0; i < StatNames.Length; i++) SetBar(StatNames[i], values[i], 701 + i);
        // Armour is a percentage (hypothesis: the bar spans 0 to 100). PROVISIONAL (ENG-43t): the worn clothes' fixed constants.
        ArmorTotals armor = _gear.Armor;
        double[] extra = [_state.Reputation, _gear.PhysicalArmor(_state) / 100, armor.Bullet / 100.0, armor.Fire / 100.0, armor.Disease / 100.0];
        for (int i = 0; i < ExtraBars.Length; i++) SetBar(ExtraBars[i].Bar, extra[i], ExtraBars[i].Text);
        int branch = PeopleList.Branch(_variables());
        int slot = branch is 0 or 1 ? branch : 2;
        if (_labels.TryGetValue("character_name", out Label? name)) name.Text = _art.Strings.GetValueOrDefault(NameTexts[slot], "");
        foreach ((string title, int text) in new[] { ("body_text", 710), ("clothes_text", 711), ("time_text", 712) })
            if (_labels.TryGetValue(title, out Label? line)) line.Text = _art.Strings.GetValueOrDefault(text, "");
        if (_labels.TryGetValue("current_time", out Label? time))
            time.Text = string.Create(CultureInfo.InvariantCulture,
                $"{_clock.TimeOfDay.Hour} : {_clock.TimeOfDay.Minute:00} {_art.Strings.GetValueOrDefault(4, "Day")} {_clock.Day}");
        if (PhotoName != Photos[slot])
        {
            PhotoName = Photos[slot];
            try { _photo.Texture = _art.Texture(PhotoName); }
            catch (KeyNotFoundException) { _photo.Texture = null; }
        }
    }

    private void SetBar(string name, double value, int textId)
    {
        if (!_bars.TryGetValue(name, out var bar)) return;
        float visible = (float)(Math.Clamp(value, 0, 1) * bar.Width);
        bar.Fill.Size = new Vector2(visible, bar.Fill.Size.Y);
        bar.Slice.Region = new Rect2(bar.Slice.Region.Position, new Vector2(visible, bar.Slice.Region.Size.Y));
        if (_labels.TryGetValue(name + "_text", out Label? label) && _art.Strings.TryGetValue(textId, out string? text))
            label.Text = text;
    }

    /// <summary>Presses the people button, as a click on it does.</summary>
    internal void PressPeople() => PeopleRequested?.Invoke();

    public override void _Input(InputEvent @event)
    {
        if (!Visible) return;
        if (@event is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true } click)
        {
            Vector2 local = (click.Position - _canvas.Position) / _canvas.Scale.X;
            if (_peopleButton.HasPoint(local))
            {
                GetViewport().SetInputAsHandled();
                PressPeople();
            }
        }
        else if (@event is InputEventKey { PhysicalKeycode: Key.Escape, Pressed: true, Echo: false })
        {
            Close();
            GetViewport().SetInputAsHandled();
        }
    }
}
