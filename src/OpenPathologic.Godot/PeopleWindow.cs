using Godot;
using OpenPathologic.Formats.Scripts;
using OpenPathologic.Formats.Vfs;
using OpenPathologic.Runtime;
using System.Globalization;
using System.Xml.Linq;

namespace OpenPathologic.Godot;

/// <summary>The list of the Bound, as <c>ui_people_text.bin</c> draws it in <c>people_1920x1080.xml</c> (ENG-43o, ENG-80): a text, the
/// volunteers of the day with another text and a line under them, and the Bound, the infected ones with the bird mask. Who they are
/// comes from the <c>vol_&lt;id&gt;</c> world variables (<see cref="PeopleList"/>). Without anybody it stays empty. Not thread-safe.</summary>
internal sealed partial class PeopleWindow : CanvasLayer
{
    // ui_people_text.bin, in pixels: a row and its portrait, the space over the volunteers and around their line, and how much higher
    // the names of the Bound are.
    private const float RowHeight = 140, PortraitWidth = 152, PortraitHeight = 126, VolunteersTop = 15, LineSpace = 7, BoundNameLift = 15;
    private const string TextScript = "ui_people_text.bin", Scrollbar = "scrollbar";
    // Its grey for the names.
    private static readonly Color NameColor = new(0.6f, 0.6f, 0.6f);
    private readonly PlayerArt _art;
    private readonly IReadOnlyDictionary<int, string> _texts;
    private readonly PeopleTable? _table;
    private readonly Func<IReadOnlyDictionary<string, object?>?> _variables;
    private readonly UiForm _form;
    private readonly XElement _part;
    private readonly Control _view = new() { ClipContents = true };
    private readonly Control _rows = new() { MouseFilter = Control.MouseFilterEnum.Ignore };
    private readonly List<string> _names = [];
    private readonly List<string> _headings = [];
    private readonly int _nameSize;
    private readonly int _textSize;
    private float _height;

    /// <summary>Creates the window. <paramref name="table"/> is null without the script (the list stays empty);
    /// <paramref name="variables"/> returns the world variables, or null before a world exists.</summary>
    internal PeopleWindow(PlayerArt art, IReadOnlyDictionary<int, string> texts, PeopleTable? table,
        Func<IReadOnlyDictionary<string, object?>?> variables)
    {
        _art = art;
        _texts = texts;
        _table = table;
        _variables = variables;
        Layer = 20;
        Visible = false;
        _form = new UiForm(art, "people_1920x1080.xml");
        AddChild(_form);
        _part = _form.Root.Descendants("form").First(part => (string?)part.Attribute("script") == TextScript);
        _textSize = FontSize(_part, "default", 20);
        _nameSize = FontSize(_part, "name", 24);
        Rect2 area = _form.Area(TextScript);
        (_view.Position, _view.Size) = (area.Position, area.Size);
        _view.AddChild(_rows);
        _form.AddChild(_view);
        _form.Moved += (_, place) => _rows.Position = Vector2.Up * (float)Math.Round(Hidden * place);
        _view.GuiInput += input =>
        {
            if (input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelUp or MouseButton.WheelDown } wheel)
                _form.MoveSlider(Scrollbar, _form.SliderPlace(Scrollbar) + (wheel.ButtonIndex == MouseButton.WheelUp ? -_form.ArrowStep : _form.ArrowStep));
        };
    }

    // How much of the list does not fit.
    private float Hidden => Math.Max(0, _height - _view.Size.Y);

    /// <summary>Raised when the window closes (Escape).</summary>
    internal event Action? Closed;

    /// <summary>The names listed, one per line, in display order. Empty when no one is known.</summary>
    internal string Contents => string.Join('\n', _names);

    /// <summary>The names listed, in display order.</summary>
    internal IReadOnlyList<string> Names => _names;

    /// <summary>The two texts of the list, as far as they are shown.</summary>
    internal IReadOnlyList<string> Headings => _headings;

    /// <summary>Reads <c>ui_people_text.bin</c> from Scripts.vfs; null when the data has no such script.</summary>
    internal static PeopleTable? ReadTable(string directory)
    {
        using var scripts = VfsArchive.Open(Path.Combine(directory, "Scripts.vfs"), useCp1251: true);
        VfsEntry entry;
        try { entry = scripts.GetEntry("ui_people_text.bin"); }
        catch (KeyNotFoundException) { return null; }
        int budget = ScriptReader.MaxSize;
        return PeopleTable.Read(ScriptReader.Parse(RoomBuilder.Read(scripts, entry, budget, ref budget)));
    }

    private static int FontSize(XElement form, string name, int fallback) =>
        int.TryParse(form.Elements("font").FirstOrDefault(f => (string?)f.Attribute("name") == name)?.Attribute("size")?.Value,
            NumberStyles.None, CultureInfo.InvariantCulture, out int size) ? size : fallback;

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
        _form.Scale = Vector2.One * scale;
        _form.Position = new Vector2((size.X - 1920 * scale) / 2, 0);
    }

    /// <summary>Rebuilds the list from the world variables, then opens the window.</summary>
    internal void Open()
    {
        Refresh();
        Visible = true;
    }

    /// <summary>Rebuilds the rows from the current world variables.</summary>
    internal void Refresh()
    {
        foreach (Node row in _rows.GetChildren())
        {
            _rows.RemoveChild(row);
            row.QueueFree();
        }
        _names.Clear();
        _headings.Clear();
        _height = 0;
        if (_table != null && PeopleList.Build(_table, _variables()) is var page && page.Volunteers.Count + page.Bound.Count > 0)
        {
            AddText(PeopleList.HeadingTextId);
            if (page.Volunteers.Count > 0)
            {
                _height += VolunteersTop;
                foreach (PersonEntry person in page.Volunteers) AddPerson(person, isBound: false);
                AddText(PeopleList.VolunteersTextId);
                _height += LineSpace;
                if (UiForm.ImageOf(_part, "separator") is { } line) _rows.AddChild(UiForm.Picture(_art.Slice(line), new Rect2(0, _height, _view.Size.X, 1)));
                _height += LineSpace;
            }
            foreach (PersonEntry person in page.Bound) AddPerson(person, isBound: true);
        }
        _form.ArrowStep = Hidden > 0 ? RowHeight / Hidden : 0;
        _form.ShowKnob(Scrollbar, Hidden > 0);
        _form.MoveSlider(Scrollbar, 0);
    }

    private void AddText(int id)
    {
        string text = _art.Strings.GetValueOrDefault(id, "");
        _headings.Add(text);
        float height = Measure(text, _textSize, _view.Size.X);
        Write(text, _textSize, Colors.White, new Rect2(0, _height, _view.Size.X, height));
        _height += height;
    }

    private void AddPerson(PersonEntry person, bool isBound)
    {
        string name = _texts.GetValueOrDefault(person.NameTextId, "");
        _names.Add(name);
        if (Portrait(person.Portrait) is { } portrait)
            _rows.AddChild(UiForm.Picture(portrait, new Rect2(0, _height, PortraitWidth, PortraitHeight)));
        if (isBound && person.IsDiseased && UiForm.ImageOf(_part, "birdmask") is { } image)
        {
            AtlasTexture mask = _art.Slice(image);
            _rows.AddChild(UiForm.Picture(mask, new Rect2(new Vector2(0, _height), mask.GetSize())));
        }
        // The name takes the last two fifths of the row, at its foot.
        float width = _view.Size.X * 2 / 5, height = Measure(name, _nameSize, width);
        Write(name, _nameSize, NameColor, new Rect2(_view.Size.X * 3 / 5, _height + RowHeight - height - (isBound ? BoundNameLift : 0), width, height));
        _height += isBound ? RowHeight : Math.Max(RowHeight, height);
    }

    private Texture2D? Portrait(string? texture)
    {
        if (texture == null) return null;
        try { return _art.Texture(texture); }
        catch (KeyNotFoundException) { return null; }
    }

    private static float Measure(string text, int size, float width) =>
        ThemeDB.GetDefaultTheme().DefaultFont.GetMultilineStringSize(text, HorizontalAlignment.Left, width, size).Y;

    private void Write(string text, int size, Color color, Rect2 rect)
    {
        var label = new Label { Text = text, AutowrapMode = TextServer.AutowrapMode.WordSmart, MouseFilter = Control.MouseFilterEnum.Ignore };
        label.AddThemeFontSizeOverride("font_size", size);
        label.AddThemeColorOverride("font_color", color);
        _rows.AddChild(label);
        (label.Position, label.Size) = (rect.Position, rect.Size);
    }

    /// <summary>Hides the window. Reports through <see cref="Closed"/>.</summary>
    internal void Close()
    {
        if (!Visible) return;
        Visible = false;
        Closed?.Invoke();
    }

    public override void _Input(InputEvent @event)
    {
        if (!Visible || @event is not InputEventKey { PhysicalKeycode: Key.Escape, Pressed: true, Echo: false }) return;
        Close();
        GetViewport().SetInputAsHandled();
    }
}
