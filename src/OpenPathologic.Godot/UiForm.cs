using Godot;
using OpenPathologic.Formats;
using System.Globalization;
using System.Xml.Linq;

namespace OpenPathologic.Godot;

/// <summary>The parts of an original form that work by themselves: its pictures, scrollbars, check boxes and buttons, told apart by the
/// script each one names. The owner writes the texts, as the original's page scripts do. Placed in 1920×1080 design units; the owner
/// scales it. Not thread-safe.</summary>
internal sealed partial class UiForm : Control
{
    // The grey of every text the menu scripts print (0.557), and white for the big one.
    internal static readonly Color Grey = new(0.557f, 0.557f, 0.557f);
    private readonly PlayerArt _art;
    private readonly Dictionary<string, Slider> _sliders = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (TextureRect Mark, bool IsOn)> _checks = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TextureRect> _pressed = new(StringComparer.Ordinal);

    internal UiForm(PlayerArt art, string form)
    {
        _art = art;
        Size = new Vector2(1920, 1080);
        MouseFilter = MouseFilterEnum.Ignore;
        Root = art.Form(form);
        AddPart(Root, null);
    }

    internal XElement Root { get; }

    /// <summary>How far a scrollbar's arrow moves it, 0 to 1.</summary>
    internal double ArrowStep { get; set; } = 0.05;

    /// <summary>Raised with the name of a button that was pressed.</summary>
    internal event Action<string>? Pressed;

    /// <summary>Raised with a check box's name and its new state.</summary>
    internal event Action<string, bool>? Checked;

    /// <summary>Raised with a scrollbar's name and its new place, 0 to 1.</summary>
    internal event Action<string, double>? Moved;

    internal static string NameOf(XElement part) => (string?)part.Attribute("name") ?? string.Empty;

    internal static XElement? ImageOf(XElement part, string state) =>
        part.Elements("image").FirstOrDefault(image => (string?)image.Attribute("name") == state);

    internal static Rect2 RectOf(XElement part)
    {
        float Number(string name) => float.TryParse((string?)part.Attribute(name), NumberStyles.Float, CultureInfo.InvariantCulture, out float value)
            ? value : throw new MalformedDataException("A UI form lacks its rectangle.");
        return new Rect2(Number("x"), Number("y"), Number("w"), Number("h"));
    }

    /// <summary>The rectangle of the form that runs a script.</summary>
    internal Rect2 Area(string script) => RectOf(Root.DescendantsAndSelf("form").FirstOrDefault(part => (string?)part.Attribute("script") == script)
        ?? throw new MalformedDataException("A UI form lacks an expected part."));

    /// <summary>Puts a scrollbar at a place from 0 to 1, without raising <see cref="Moved"/>.</summary>
    internal void SetSlider(string name, double place)
    {
        Slider slider = _sliders[name];
        slider.Place = Math.Clamp(place, 0, 1);
        Vector2 room = slider.Track.Size - slider.Knob.Size;
        slider.Knob.Position = slider.IsUpright ? new Vector2(room.X / 2, (float)(room.Y * slider.Place)) : new Vector2((float)(room.X * slider.Place), room.Y / 2);
    }

    /// <summary>Shows or hides a scrollbar's knob: a list that fits has none.</summary>
    internal void ShowKnob(string name, bool visible) => _sliders[name].Knob.Visible = visible;

    internal double SliderPlace(string name) => _sliders[name].Place;

    /// <summary>Moves a scrollbar as the mouse does.</summary>
    internal void MoveSlider(string name, double place)
    {
        SetSlider(name, place);
        Moved?.Invoke(name, _sliders[name].Place);
    }

    internal void SetCheck(string name, bool on)
    {
        _checks[name] = _checks[name] with { IsOn = on };
        _checks[name].Mark.Visible = on;
    }

    /// <summary>The box itself, for checks that point at it.</summary>
    internal Control CheckBox(string name) => _checks[name].Mark.GetParent<Control>();

    internal bool IsChecked(string name) => _checks[name].IsOn;

    /// <summary>Clicks a check box.</summary>
    internal void Toggle(string name)
    {
        SetCheck(name, !_checks[name].IsOn);
        Checked?.Invoke(name, _checks[name].IsOn);
    }

    /// <summary>Clicks a button.</summary>
    internal void Press(string name) => Pressed?.Invoke(name);

    /// <summary>Shows a tab as pressed.</summary>
    internal void SetPressed(string name, bool pressed)
    {
        if (_pressed.TryGetValue(name, out TextureRect? look)) look.Visible = pressed;
    }

    /// <summary>Writes one line at a place of <paramref name="parent"/>; <paramref name="right"/> aligns its end there.</summary>
    internal static Label Write(Control parent, string text, Vector2 at, Color color, int size = 10, float right = 0)
    {
        var label = new Label { Text = text, Position = at, MouseFilter = MouseFilterEnum.Ignore };
        label.AddThemeFontSizeOverride("font_size", size);
        label.AddThemeColorOverride("font_color", color);
        if (right > 0)
        {
            label.HorizontalAlignment = HorizontalAlignment.Right;
            label.Position = new Vector2(0, at.Y);
            label.Size = new Vector2(right, 0);
        }
        parent.AddChild(label);
        return label;
    }

    internal static TextureRect Picture(Texture2D texture, Rect2 rect) => new()
    {
        Texture = texture,
        ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
        StretchMode = TextureRect.StretchModeEnum.Scale,
        MouseFilter = MouseFilterEnum.Ignore,
        Position = rect.Position,
        Size = rect.Size
    };

    private void AddPart(XElement part, string? scrollbar)
    {
        string name = NameOf(part), script = (string?)part.Attribute("script") ?? string.Empty;
        Rect2 rect = RectOf(part);
        switch (script)
        {
            case "ui_scrollbar.bin" or "ui_scrollbar_hor.bin":
                AddSlider(part, name, rect, script == "ui_scrollbar.bin");
                scrollbar = name;
                break;
            case "ui_checkbox.bin":
                AddCheck(part, name, rect);
                break;
            case "ui_button.bin" or "ui_tab_button.bin" or "ui_trade_button.bin" or "ui_scrollbar_button.bin":
                AddButton(part, name, rect, script == "ui_tab_button.bin", scrollbar);
                break;
            default:
                if (ImageOf(part, "default") is { } image) AddChild(Picture(_art.Slice(image), rect));
                break;
        }
        foreach (XElement child in part.Elements("form")) AddPart(child, scrollbar);
    }

    private void AddSlider(XElement part, string name, Rect2 rect, bool isUpright)
    {
        var track = new Control { Position = rect.Position, Size = rect.Size, MouseFilter = MouseFilterEnum.Stop };
        AtlasTexture normal = _art.Slice(ImageOf(part, "slider") ?? throw new MalformedDataException("A UI scrollbar lacks its slider."));
        Texture2D held = ImageOf(part, "slider_pressed") is { } pressed ? _art.Slice(pressed) : normal;
        TextureRect knob = Picture(normal, new Rect2(Vector2.Zero, normal.GetSize()));
        track.AddChild(knob);
        AddChild(track);
        _sliders[name] = new Slider(track, knob, isUpright);
        SetSlider(name, 0);
        track.GuiInput += input =>
        {
            if (input is InputEventMouseButton { ButtonIndex: MouseButton.Left } click) knob.Texture = click.Pressed ? held : normal;
            if (input is not (InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } or InputEventMouseMotion { ButtonMask: MouseButtonMask.Left })) return;
            Vector2 at = ((InputEventMouse)input).Position - knob.Size / 2, room = track.Size - knob.Size;
            MoveSlider(name, isUpright ? at.Y / room.Y : at.X / room.X);
        };
    }

    private void AddCheck(XElement part, string name, Rect2 rect)
    {
        if (ImageOf(part, "default") is not { } empty || ImageOf(part, "checked") is not { } full)
            throw new MalformedDataException("A UI check box lacks its pictures.");
        TextureRect box = Picture(_art.Slice(empty), rect), mark = Picture(_art.Slice(full), new Rect2(Vector2.Zero, rect.Size));
        box.MouseFilter = MouseFilterEnum.Stop;
        box.AddChild(mark);
        AddChild(box);
        _checks[name] = (mark, false);
        SetCheck(name, false);
        box.GuiInput += input =>
        {
            if (input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left }) Toggle(name);
        };
    }

    private void AddButton(XElement part, string name, Rect2 rect, bool isTab, string? scrollbar)
    {
        if (ImageOf(part, "default") is not { } image) return;
        var whole = new Rect2(Vector2.Zero, rect.Size);
        TextureRect button = Picture(_art.Slice(image), rect);
        button.MouseFilter = MouseFilterEnum.Stop;
        AddChild(button);
        TextureRect? down = ImageOf(part, "pressed") is { } pressed ? Picture(_art.Slice(pressed), whole) : null;
        if (down != null)
        {
            down.Visible = false;
            button.AddChild(down);
            if (isTab) _pressed[name] = down;
        }
        if (ImageOf(part, "text") is { } word) button.AddChild(Picture(_art.Slice(word), whole));
        button.GuiInput += input =>
        {
            if (input is not InputEventMouseButton { ButtonIndex: MouseButton.Left } click) return;
            if (!isTab && down != null) down.Visible = click.Pressed;
            // Pressed on release inside, so the look is seen and a slip can be taken back; tabs and arrows act at once.
            bool acts = isTab || scrollbar != null ? click.Pressed : !click.Pressed && whole.HasPoint(click.Position);
            if (!acts) return;
            if (scrollbar == null) Press(name);
            else MoveSlider(scrollbar, _sliders[scrollbar].Place + (name.EndsWith("up", StringComparison.Ordinal) ? -ArrowStep : ArrowStep));
        };
    }

    private sealed class Slider(Control track, TextureRect knob, bool isUpright)
    {
        internal Control Track { get; } = track;
        internal TextureRect Knob { get; } = knob;
        internal bool IsUpright { get; } = isUpright;
        internal double Place { get; set; }
    }
}
