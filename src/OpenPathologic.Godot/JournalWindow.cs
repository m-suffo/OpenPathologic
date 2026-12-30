using Godot;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Runtime;
using System.Globalization;
using System.Xml.Linq;

namespace OpenPathologic.Godot;

// One modal surface for the diary (diary_1920x1080.xml), the letters (message_1920x1080.xml) and the map. All game text is plain, never BBCode.
internal sealed partial class JournalWindow : CanvasLayer
{
    // map_1920x1080.xml: the map form is 1916x1029 at (2, 38) on a 1920x1080 screen.
    private static readonly Rect2 MapView = new(2, 38, 1916, 1029);
    private readonly PlayerArt _art;
    private readonly QuestWorld _quests;
    private static readonly string[] DiaryTabs = ["button_mission", "button_daytasks", "button_othertasks"];
    // The two greys of the letters in ui_message_text.bin.
    private static readonly Color LetterTitle = new(0.804f, 0.804f, 0.804f), LetterText = new(0.698f, 0.659f, 0.647f);
    private readonly Control _panel = new() { Size = new Vector2(1920, 1080), MouseFilter = Control.MouseFilterEnum.Ignore };
    private readonly UiPage _diaryPage;
    private readonly UiPage _letterPage;
    private readonly Control _mapRoot = new() { Size = new Vector2(1920, 1080), Visible = false };
    private TownMapView? _view;
    private TextureRect? _drawing;
    private Action _showTavro = () => { };
    private RichTextLabel _body;
    private int _letterDay;
    private int _day;
    private int _count;
    private bool _letters;

    internal JournalWindow(PlayerArt art, QuestWorld quests)
    {
        _art = art;
        _quests = quests;
        Layer = 20;
        Visible = false;
        AddChild(_panel);
        _diaryPage = new UiPage(art, "diary_1920x1080.xml");
        _letterPage = new UiPage(art, "message_1920x1080.xml");
        _panel.AddChild(_diaryPage);
        _panel.AddChild(_letterPage);
        _body = _diaryPage.Body;
        _diaryPage.TabPicked += tab =>
        {
            ShowSection(Array.IndexOf(DiaryTabs, tab));
        };
        _letterPage.TabPicked += tab => ShowDay(int.Parse(tab.AsSpan("button_day".Length), CultureInfo.InvariantCulture));
        AddChild(_mapRoot);
        _mapRoot.AddChild(new ColorRect { Color = new Color("191919"), Size = _mapRoot.Size, MouseFilter = Control.MouseFilterEnum.Stop });
    }

    /// <summary>Raised with the original scene X and Z of a point clicked on the map (see <see cref="DevTools"/>).</summary>
    internal event Action<Vector2>? MapPicked;

    /// <summary>The map, once it was opened.</summary>
    internal TownMapView? TownMap => _view;

    internal bool IsMap => _mapRoot.Visible;
    internal bool IsLetters => _letters;
    internal string Contents => _body.GetParsedText();

    public override void _Ready()
    {
        Resize();
        GetViewport().SizeChanged += Resize;
    }

    public override void _ExitTree() => GetViewport().SizeChanged -= Resize;

    private void Resize()
    {
        Vector2 size = GetViewport().GetVisibleRect().Size;
        _panel.Scale = Vector2.One * Math.Min(size.X / 1920, size.Y / 1080);
        _panel.Position = (size - _panel.Size * _panel.Scale) / 2;
        _mapRoot.Scale = Vector2.One * Math.Min(size.X / _mapRoot.Size.X, size.Y / _mapRoot.Size.Y);
        _mapRoot.Position = (size - _mapRoot.Size * _mapRoot.Scale) / 2;
    }

    internal void Open(bool map, bool letters = false)
    {
        _letters = letters && !map;
        _day = _quests.Host.Clock.Day;
        _count = Count(map);
        _mapRoot.Visible = map;
        _panel.Visible = !map;
        _diaryPage.Visible = !_letters;
        _letterPage.Visible = _letters;
        _body = _letters ? _letterPage.Body : _diaryPage.Body;
        _body.Clear();
        if (map) ShowMap();
        else if (_letters) ShowDay(_day);
        else ShowDiary();
        _body.ScrollToLine(0);
        Visible = true;
    }

    internal void Refresh()
    {
        if (Visible && (_day != _quests.Host.Clock.Day || _count != Count(IsMap)))
        {
            if (IsMap) _view!.Keep();
            Open(IsMap, _letters);
        }
    }

    private int Count(bool map) => map ? _quests.World.Marks.Count : _letters ? _quests.Host.Messages.Count : _quests.Diary.Entries.Count;

    /// <summary>The day whose letters show.</summary>
    internal int LetterDay => _letterDay;

    /// <summary>Shows the letters of one day, as the form's day tabs do. It opens on the current day.</summary>
    internal void ShowDay(int day)
    {
        _letterDay = day;
        _letterPage.Select(string.Create(CultureInfo.InvariantCulture, $"button_day{day}"));
        _body.Clear();
        foreach (ScriptMessage letter in _quests.Host.Messages.Where(letter => (int)Math.Floor(letter.Hours / 24) + 1 == day))
        {
            Write(letter.FirstText ?? $"[{letter.FirstId}]", LetterTitle, 0);
            Write((letter.SecondText ?? $"[{letter.SecondId}]") + "\n", LetterText, 1);
        }
        _body.ScrollToLine(0);
    }

    private void Write(string text, Color color, int indent)
    {
        _body.PushColor(color);
        if (indent > 0) _body.PushIndent(indent);
        _body.AddText(text + "\n");
        if (indent > 0) _body.Pop();
        _body.Pop();
    }

    /// <summary>Opens the diary on one of its three tabs and remembers it, as the original does.</summary>
    internal void ShowSection(int section)
    {
        _quests.Diary.SelectSection(section);
        Open(map: false);
    }

    // The section of the pressed tab: each quest's title, then its entries a step further in, all white as ui_diary_text.bin prints them.
    private void ShowDiary()
    {
        Diary diary = _quests.Diary;
        int section = Math.Clamp(diary.SelectedSection ?? 0, 0, DiaryTabs.Length - 1);
        _diaryPage.Select(DiaryTabs[section]);
        foreach (DiaryEntry entry in diary.Entries.Where(entry => entry.Section == section).GroupBy(entry => entry.QuestId).SelectMany(quest => quest))
        {
            bool title = entry.Id == entry.QuestId;
            Write((entry.Text ?? $"[{entry.TextId}]") + (title && section != 0 ? "" : "\n"), Colors.White, title ? 0 : 1);
        }
    }

    // map_chertez_force: a quest that changed the drawing wants it seen the next time the map opens.
    private const string DrawingState = "map_chertez_state", DrawingForced = "map_chertez_force";

    private void ShowMap()
    {
        if (_view == null) BuildMapLayout();
        _view!.Open();
        if (_quests.World.Variables.GetValueOrDefault(DrawingForced) is not (null or 0 or 0f or false))
        {
            _quests.World.SetVariable(DrawingForced, 0);
            ShowDrawing(true);
        }
        else ShowDrawing(DrawingShown);
    }

    internal bool DrawingShown => _drawing?.Visible == true;

    /// <summary>Changes between the map and the protagonist's drawing of what he found, as the sign in the corner does.</summary>
    internal void ShowDrawing(bool shown)
    {
        int stage = _quests.World.Variables.GetValueOrDefault(DrawingState) is int state ? state : 0;
        if (shown) _drawing!.Texture = new AtlasTexture
        {
            Atlas = _art.Texture($"ui/ui_chertez_{_quests.World.Hero.Key}_{(stage is >= 1 and <= 6 ? stage.ToString(CultureInfo.InvariantCulture) : "bg")}.tex"),
            Region = new Rect2(0, 0, 1024, 768)
        };
        _drawing!.Visible = shown;
        _showTavro();
    }

    /// <summary>Closes the window and remembers how the map was left.</summary>
    internal void Close()
    {
        if (Visible && IsMap) _view!.Keep();
        Visible = false;
    }

    private static float Number(XElement part, string name) =>
        float.TryParse((string?)part.Attribute(name), NumberStyles.Float, CultureInfo.InvariantCulture, out float value) ? value : 0;

    private static XElement? FormImage(XElement part, string name) => part.Elements("image").FirstOrDefault(i => (string?)i.Attribute("name") == name);

    // Frame, buttons and the tavro of map_1920x1080.xml. Child forms are placed from the screen origin, like the trade form.
    private void BuildMapLayout()
    {
        XElement form = _art.Form("map_1920x1080.xml");
        _view = new TownMapView(_art, _quests, form) { Position = MapView.Position, Size = MapView.Size };
        _view.Picked += spot => { if (DevTools.AreOn && IsMap) MapPicked?.Invoke(spot); };
        _mapRoot.AddChild(_view);
        // ui_map.bin stretches the drawing over the whole screen; the frame covers its edges.
        _drawing = AddPiece(null, new Rect2(0, 0, 1920, 1080));
        _drawing.MouseFilter = Control.MouseFilterEnum.Stop;
        _drawing.Visible = false;
        foreach (XElement part in form.Descendants("form"))
        {
            string name = (string?)part.Attribute("name") ?? string.Empty;
            XElement? image = FormImage(part, "default");
            if (name == "map" || image == null && name != "tavro") continue;
            // Buttons sit inside panel_left, which starts at the screen origin.
            var rect = new Rect2(Number(part, "x"), Number(part, "y"), Number(part, "w"), Number(part, "h"));
            if (name == "tavro")
            {
                BuildTavro(part, rect);
                continue;
            }
            bool plus = name == "button_plus";
            if (plus || name == "button_minus")
            {
                BuildZoomButton(part, rect, plus);
                continue;
            }
            AddPiece(_art.Slice(image!), rect);
        }
    }

    private TextureRect AddPiece(Texture2D? texture, Rect2 rect)
    {
        var piece = new TextureRect
        {
            Texture = texture,
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.Scale,
            Position = rect.Position,
            Size = rect.Size,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _mapRoot.AddChild(piece);
        return piece;
    }

    private void BuildZoomButton(XElement part, Rect2 rect, bool plus)
    {
        AtlasTexture normal = _art.Slice(FormImage(part, "default")!);
        AtlasTexture? down = FormImage(part, "pressed") is { } pressed ? _art.Slice(pressed) : null;
        TextureRect button = AddPiece(normal, rect);
        button.MouseFilter = Control.MouseFilterEnum.Stop;
        if (FormImage(part, "text") is { } glyph)
        {
            var label = new TextureRect
            {
                Texture = _art.Slice(glyph),
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.Scale,
                Size = rect.Size,
                MouseFilter = Control.MouseFilterEnum.Ignore
            };
            button.AddChild(label);
        }
        button.GuiInput += input =>
        {
            if (input is not InputEventMouseButton { ButtonIndex: MouseButton.Left } click) return;
            button.Texture = click.Pressed && down != null ? down : normal;
            if (!click.Pressed && !DrawingShown) _view!.ZoomBy(plus ? TownMapView.ButtonStep : 1 / TownMapView.ButtonStep);
        };
    }

    private void BuildTavro(XElement part, Rect2 rect)
    {
        AtlasTexture Slice(string name) => _art.Slice(FormImage(part, name)!);
        AtlasTexture quest = Slice("to_quest"), questLit = Slice("to_quest_h"), map = Slice("to_map"), mapLit = Slice("to_map_h");
        TextureRect tavro = AddPiece(quest, rect);
        tavro.MouseFilter = Control.MouseFilterEnum.Stop;
        bool hovered = false;
        void Refresh() => tavro.Texture = DrawingShown ? (hovered ? mapLit : map) : (hovered ? questLit : quest);
        _showTavro = Refresh;
        tavro.MouseEntered += () => { hovered = true; Refresh(); };
        tavro.MouseExited += () => { hovered = false; Refresh(); };
        tavro.GuiInput += input =>
        {
            if (input is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left }) return;
            ShowDrawing(!DrawingShown);
        };
    }
}
