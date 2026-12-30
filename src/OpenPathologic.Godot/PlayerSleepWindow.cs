using Godot;
using OpenPathologic.Formats;
using OpenPathologic.Runtime;
using System.Globalization;
using System.Xml.Linq;

namespace OpenPathologic.Godot;

/// <summary>The sleep window, laid out from <c>dream_1920x1080.xml</c> (ENG-33 D1-F). Forms are placed at their XML
/// rectangles and images are cut from the named atlases. The layout is drawn at the form's own size, scaled by height only.
/// Not thread-safe.</summary>
internal sealed partial class PlayerSleepWindow : CanvasLayer
{
    private readonly PlayerArt _art;
    private readonly PlayerState _state;
    private readonly PlayerSleep _sleep;
    private readonly Control _canvas = new();
    private readonly Dictionary<string, (TextureRect Fill, AtlasTexture Slice, float Width)> _bars = [];
    private readonly Dictionary<string, Label> _labels = [];
    private readonly Label _time = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly ColorRect _progress = new() { Color = new Color("c4c4c4") };
    private readonly Label _hours = new() { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextureRect _sleepFace = new();
    private readonly Dictionary<string, Rect2> _hits = [];
    private AtlasTexture? _start, _stop;
    private float _progressWidth;
    private GameClock? _clock;

    internal PlayerSleepWindow(PlayerArt art, PlayerState state, PlayerSleep sleep)
    {
        _art = art;
        _state = state;
        _sleep = sleep;
        Layer = 20;
        Visible = false;
        AddChild(_canvas);
        Build(art.Form("dream_1920x1080.xml"));
    }

    /// <summary>Raised when the window asks to close: the player stopped a sleep or finished it.</summary>
    internal event Action? Closed;

    /// <summary>The five bar widths in design units, in XML order: health, immunity, hunger, tiredness, infection.</summary>
    internal IEnumerable<float> BarWidths => _bars.Values.Select(bar => bar.Fill.Size.X);

    /// <summary>The text of a stat label ("health_text" and so on).</summary>
    internal string StatLabel(string name) => _labels[name].Text;

    /// <summary>The time line, for example "6 : 21 Day 1".</summary>
    internal string TimeText => _time.Text;

    /// <summary>The number in the hour box.</summary>
    internal string HoursText => _hours.Text;

    /// <summary>The progress fill width in design units.</summary>
    internal float ProgressFill => _progress.Size.X;

    /// <summary>Whether the button shows its stop face.</summary>
    internal bool ShowsStop => _sleepFace.Texture == _stop;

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
                case "ui_dream_time.bin":
                    _time.AddThemeFontSizeOverride("font_size", FontSize(form, 14));
                    // Capture 18: the text starts 20 pixels inside, and the hours end 38 before the edge.
                    Place(_time, new Rect2(rect.Position + new Vector2(20, 0), rect.Size));
                    break;
                case "ui_dream_button.bin": AddSleepButton(form, rect); break;
                case "ui_button.bin": AddStepper(name, form, rect); break;
                case "ui_dream_progress.bin": AddProgress(form, rect); break;
                default:
                    // Plain forms with a default image: frames, backgrounds and the dimming texel.
                    if (form.Elements("image").FirstOrDefault(image => (string?)image.Attribute("name") == "default") is { } image)
                        Place(new TextureRect
                        {
                            Texture = _art.Slice(image),
                            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                            StretchMode = TextureRect.StretchModeEnum.Scale,
                            TextureFilter = CanvasItem.TextureFilterEnum.Nearest,
                            MouseFilter = Control.MouseFilterEnum.Ignore
                        }, rect);
                    break;
            }
        }
        // The hours selector box shows a count over six, drawn on a black field.
        _hours.MouseFilter = Control.MouseFilterEnum.Ignore;
    }

    private static float Number(XElement form, string name) =>
        float.TryParse((string?)form.Attribute(name), NumberStyles.Float, CultureInfo.InvariantCulture, out float value)
            ? value : throw new MalformedDataException("A UI form lacks its rectangle.");

    private static int FontSize(XElement form, int fallback) =>
        int.TryParse((string?)form.Element("font")?.Attribute("size"), NumberStyles.None, CultureInfo.InvariantCulture, out int size)
            ? size : fallback;

    private void Place(Control control, Rect2 rect)
    {
        _canvas.AddChild(control);
        control.Position = rect.Position;
        control.Size = rect.Size;
    }

    private void AddBar(string name, XElement form, Rect2 rect)
    {
        XElement Image(string imageName) => form.Elements("image").First(i => (string?)i.Attribute("name") == imageName);
        Place(new TextureRect
        {
            Texture = _art.Slice(Image("default")),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            TextureFilter = CanvasItem.TextureFilterEnum.Nearest
        }, rect);
        AtlasTexture slice = _art.Slice(Image("r1"));
        var fill = new TextureRect
        {
            Texture = slice,
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.Scale,
            TextureFilter = CanvasItem.TextureFilterEnum.Nearest
        };
        Place(fill, new Rect2(rect.Position, new Vector2(0, rect.Size.Y)));
        _bars[name] = (fill, slice, rect.Size.X);
    }

    private void AddLabel(string name, XElement form, Rect2 rect)
    {
        var label = new Label { VerticalAlignment = VerticalAlignment.Top };
        label.AddThemeFontSizeOverride("font_size", FontSize(form, 10));
        Place(label, rect);
        _labels[name] = label;
    }

    private void AddSleepButton(XElement form, Rect2 rect)
    {
        XElement Image(string imageName) => form.Elements("image").First(i => (string?)i.Attribute("name") == imageName);
        Place(new TextureRect { Texture = _art.Slice(Image("default")), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize },
            rect);
        _start = _art.Slice(Image("start"));
        _stop = _art.Slice(Image("stop"));
        _sleepFace.Texture = _start;
        _sleepFace.ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize;
        Place(_sleepFace, rect);
        _hits["sleep"] = rect;
    }

    private void AddStepper(string name, XElement form, Rect2 rect)
    {
        XElement Image(string imageName) => form.Elements("image").First(i => (string?)i.Attribute("name") == imageName);
        Place(new TextureRect { Texture = _art.Slice(Image("default")), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize }, rect);
        Place(new TextureRect { Texture = _art.Slice(Image("text")), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize }, rect);
        _hits[name] = rect;
    }

    private void AddProgress(XElement form, Rect2 rect)
    {
        Place(new ColorRect { Color = Colors.Black }, rect);
        Place(_progress, new Rect2(rect.Position, new Vector2(0, rect.Size.Y)));
        _progressWidth = rect.Size.X;
        _hours.AddThemeFontSizeOverride("font_size", FontSize(form, 10));
        _hours.AddThemeColorOverride("font_color", Colors.Black);
        Place(_hours, new Rect2(rect.Position, new Vector2(rect.Size.X - 38, rect.Size.Y)));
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
        // The XML panel is centred on 960, 540 of the 1920×1080 design; keep that point at the screen centre.
        _canvas.Position = size / 2 - new Vector2(960, 540) * scale;
    }

    /// <summary>Opens the window for the current clock.</summary>
    internal void Open(GameClock clock)
    {
        _clock = clock;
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

    /// <summary>Redraws the bars, labels, time and hour box from the player state and the clock.</summary>
    internal void Refresh()
    {
        string[] names = ["health", "immunity", "hunger", "tiredness", "infection"];
        double[] values = [_state.Health, _state.Immunity, _state.Hunger, _state.Tiredness, _state.Disease];
        for (int i = 0; i < names.Length; i++)
        {
            (TextureRect fill, AtlasTexture slice, float width) = _bars[names[i]];
            float visible = (float)(values[i] * width);
            fill.Size = new Vector2(visible, fill.Size.Y);
            // Cut the strip instead of squeezing it.
            slice.Region = new Rect2(slice.Region.Position, new Vector2(visible, slice.Region.Size.Y));
            _labels[names[i] + "_text"].Text = _art.Strings[701 + i];
        }
        if (_clock != null)
            _time.Text = string.Create(CultureInfo.InvariantCulture,
                $"{_clock.TimeOfDay.Hour} : {_clock.TimeOfDay.Minute:00} {_art.Strings[4]} {_clock.Day}");
        _hours.Text = _sleep.Hours.ToString(CultureInfo.InvariantCulture);
        // The grey field is the hour count out of six; while sleeping it shows the hours still to sleep (hypothesis).
        double shown = _sleep.IsSleeping ? _sleep.Hours - _sleep.SleptHours : _sleep.Hours;
        _progress.Size = new Vector2((float)(shown / PlayerSleep.MaxHours) * _progressWidth, _progress.Size.Y);
        _sleepFace.Texture = _sleep.IsSleeping ? _stop : _start;
    }

    internal void Press(string name)
    {
        switch (name)
        {
            case "button_plus": _sleep.Increase(); break;
            case "button_minus": _sleep.Decrease(); break;
            case "sleep":
                if (_sleep.IsSleeping)
                {
                    _sleep.Stop();
                    Refresh();
                    Close();
                    return;
                }
                _sleep.Start();
                break;
        }
        Refresh();
    }

    public override void _Input(InputEvent @event)
    {
        if (!Visible) return;
        if (@event is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true } click)
        {
            Vector2 local = (click.Position - _canvas.Position) / _canvas.Scale.X;
            foreach ((string name, Rect2 rect) in _hits)
                if (rect.HasPoint(local))
                {
                    Press(name);
                    GetViewport().SetInputAsHandled();
                    return;
                }
        }
        else if (@event is InputEventKey { PhysicalKeycode: Key.Escape, Pressed: true, Echo: false } && !_sleep.IsSleeping)
        {
            Close();
            GetViewport().SetInputAsHandled();
        }
    }
}
