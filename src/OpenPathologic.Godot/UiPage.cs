using Godot;
using System.Globalization;
using System.Xml.Linq;

namespace OpenPathologic.Godot;

/// <summary>A scrolling text page of the original UI, built from its form: the frame, a row of tabs, the text and the form's own
/// scrollbar. The diary and the letters use it. Placed in 1920×1080 design units; the owner scales it. Not thread-safe.</summary>
internal sealed partial class UiPage : Control
{
    private const float WheelStep = 60;
    private readonly PlayerArt _art;
    private readonly Dictionary<string, TextureRect> _pressed = [];
    private readonly Dictionary<string, Control> _tabs = [];
    private readonly TextureRect _slider = new() { MouseFilter = MouseFilterEnum.Ignore, Visible = false };
    private Rect2 _track;

    internal UiPage(PlayerArt art, string form)
    {
        _art = art;
        Size = new Vector2(1920, 1080);
        MouseFilter = MouseFilterEnum.Ignore;
        XElement root = art.Form(form);
        // The slider and its buttons are children of the text, which comes before the scrollbar's frame in the form: draw them last.
        foreach (XElement part in root.DescendantsAndSelf("form").Where(part => !IsScroll(part))) AddPart(part);
        AddChild(Body);
        foreach (XElement part in root.Descendants("form").Where(IsScroll)) AddPart(part);
        AddChild(_slider);
        Body.GetVScrollBar().Modulate = Colors.Transparent;
        Body.GetVScrollBar().MouseFilter = MouseFilterEnum.Ignore;
    }

    /// <summary>The text. Plain game text only, never BBCode.</summary>
    internal RichTextLabel Body { get; } = new() { SelectionEnabled = true };

    /// <summary>Raised with the form name of a tab that was clicked.</summary>
    internal event Action<string>? TabPicked;

    /// <summary>Shows one tab as pressed.</summary>
    internal void Select(string tab)
    {
        foreach ((string name, TextureRect look) in _pressed) look.Visible = name == tab;
    }

    /// <summary>Shows only the tabs the filter accepts.</summary>
    internal void ShowTabs(Func<string, bool> visible)
    {
        foreach ((string name, Control tab) in _tabs) tab.Visible = visible(name);
    }

    private static string NameOf(XElement part) => (string?)part.Attribute("name") ?? string.Empty;

    private static bool IsScroll(XElement part) => NameOf(part).StartsWith("scrollbar", StringComparison.Ordinal) ||
        NameOf(part).StartsWith("scroll_button", StringComparison.Ordinal);

    private void AddPart(XElement part)
    {
        string name = NameOf(part);
        var rect = new Rect2(Number(part, "x"), Number(part, "y"), Number(part, "w"), Number(part, "h"));
        XElement? image = Image(part, "default");
        if (name == "text")
        {
            Body.Position = rect.Position;
            Body.Size = rect.Size;
            if (int.TryParse((string?)part.Element("font")?.Attribute("size"), NumberStyles.None, CultureInfo.InvariantCulture, out int size))
                Body.AddThemeFontSizeOverride("normal_font_size", size);
        }
        else if (name == "scrollbar")
        {
            _track = rect;
            if (Image(part, "slider") is { } knob)
            {
                _slider.Texture = _art.Slice(knob);
                _slider.Size = _slider.Texture.GetSize();
            }
            var track = new Control { Position = rect.Position, Size = rect.Size, MouseFilter = MouseFilterEnum.Stop };
            track.GuiInput += input =>
            {
                if (input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } or
                    InputEventMouseMotion { ButtonMask: MouseButtonMask.Left })
                    Bar.Value = (((InputEventMouse)input).Position.Y - _slider.Size.Y / 2) / Math.Max(1, _track.Size.Y - _slider.Size.Y) * Range;
            };
            AddChild(track);
        }
        else if (image != null)
        {
            bool tab = name.StartsWith("button_", StringComparison.Ordinal), arrow = name.StartsWith("scroll_button", StringComparison.Ordinal);
            TextureRect piece = Picture(image, rect);
            AddChild(piece);
            if (tab) AddTab(part, piece, name);
            if (arrow) AddArrow(part, piece, name.EndsWith("up", StringComparison.Ordinal) ? -1 : 1);
        }
    }

    private void AddTab(XElement part, TextureRect button, string name)
    {
        button.MouseFilter = MouseFilterEnum.Stop;
        var whole = new Rect2(Vector2.Zero, button.Size);
        if (Image(part, "pressed") is { } pressed)
        {
            _pressed[name] = Picture(pressed, whole);
            _pressed[name].Visible = false;
            button.AddChild(_pressed[name]);
        }
        if (Image(part, "text") is { } word) button.AddChild(Picture(word, whole));
        button.GuiInput += input =>
        {
            if (input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left }) TabPicked?.Invoke(name);
        };
        _tabs[name] = button;
    }

    private void AddArrow(XElement part, TextureRect button, int direction)
    {
        button.MouseFilter = MouseFilterEnum.Stop;
        Texture2D? normal = button.Texture, down = Image(part, "pressed") is { } pressed ? _art.Slice(pressed) : null;
        button.GuiInput += input =>
        {
            if (input is not InputEventMouseButton { ButtonIndex: MouseButton.Left } click) return;
            button.Texture = click.Pressed && down != null ? down : normal;
            if (click.Pressed) Bar.Value += direction * WheelStep;
        };
    }

    private VScrollBar Bar => Body.GetVScrollBar();
    private double Range => Math.Max(0, Bar.MaxValue - Bar.Page);

    public override void _Process(double delta)
    {
        if (!IsVisibleInTree()) return;
        _slider.Visible = Range > 0;
        if (Range > 0)
            _slider.Position = new Vector2(_track.Position.X + (_track.Size.X - _slider.Size.X) / 2,
                _track.Position.Y + (float)(Bar.Value / Range) * (_track.Size.Y - _slider.Size.Y));
    }

    private TextureRect Picture(XElement image, Rect2 rect) => new()
    {
        Texture = _art.Slice(image),
        ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
        StretchMode = TextureRect.StretchModeEnum.Scale,
        MouseFilter = MouseFilterEnum.Ignore,
        Position = rect.Position,
        Size = rect.Size
    };

    private static XElement? Image(XElement part, string state) =>
        part.Elements("image").FirstOrDefault(image => (string?)image.Attribute("name") == state);

    private static float Number(XElement part, string name) =>
        float.TryParse((string?)part.Attribute(name), NumberStyles.Float, CultureInfo.InvariantCulture, out float value)
            ? value : throw new OpenPathologic.Formats.MalformedDataException("A UI form lacks its rectangle.");
}
