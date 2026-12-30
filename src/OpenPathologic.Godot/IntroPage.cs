using Godot;
using OpenPathologic.Runtime;
using System.Xml.Linq;

namespace OpenPathologic.Godot;

/// <summary>The page between the choice of the character and his film (ENG-82), <c>intro_1920x1080.xml</c>: his text goes up while his voice
/// reads it and pictures come and go in the corners (<c>ui_intro.bin</c> in modes 1 and 2, <c>ui_intro_picture.bin</c>). Up makes the text four
/// times faster and Down four times slower. Any other key or a click skips it: the original takes Escape and the space bar. Not
/// thread-safe.</summary>
internal sealed partial class IntroPage : CanvasLayer
{
    // ui.txt: 204 for the Bachelor (mode 1), 207 for the Haruspex (mode 2). The voice of the form is intro_danko or intro_burah.
    private const int FirstText = 204, TextStep = 3;
    private const float PixelsPerSecond = 16, KeyFactor = 4, Margin = 4;
    // Seconds that the whole text stays once the voice is over.
    private const double LastSeconds = 1;
    private static readonly Vector2 Design = new(1920, 1080);
    // The order in which ui_intro.bin calls the corners, again and again.
    private static readonly string[] Order = ["ul", "ur", "br", "ul", "br", "ul", "bl", "ul"];

    private readonly Control _canvas = new() { Size = Design, MouseFilter = Control.MouseFilterEnum.Ignore };
    private readonly Label _text = new() { AutowrapMode = TextServer.AutowrapMode.WordSmart, MouseFilter = Control.MouseFilterEnum.Ignore };
    private readonly Dictionary<string, Corner> _corners = new(StringComparer.Ordinal);
    private readonly AudioStreamPlayer? _voice;
    private readonly float _height;
    private float _textHeight, _scroll;
    private double _seconds, _last;
    private int _turn = -1;

    internal IntroPage(PlayerArt art, Protagonist hero)
    {
        // Over the main menu.
        Layer = 31;
        var back = new ColorRect { Color = Colors.Black, MouseFilter = Control.MouseFilterEnum.Ignore };
        back.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        AddChild(back);
        AddChild(_canvas);
        XElement form = art.Form("intro_1920x1080.xml");
        if (UiForm.ImageOf(form, "default") is { } page) _canvas.AddChild(UiForm.Picture(art.Slice(page), new Rect2(Vector2.Zero, Design)));
        foreach (XElement part in form.Elements("form"))
        {
            Rect2 rect = UiForm.RectOf(part);
            string name = (string?)part.Attribute("name") ?? "";
            if (name == "intro")
            {
                var window = new Control { Position = rect.Position, Size = rect.Size, ClipContents = true, MouseFilter = Control.MouseFilterEnum.Ignore };
                _canvas.AddChild(window);
                window.AddChild(_text);
                _height = rect.Size.Y;
                _text.Size = new Vector2(rect.Size.X - 2 * Margin, 0);
                _text.Text = art.Strings.GetValueOrDefault(FirstText + TextStep * hero.Branch, "");
                _text.AddThemeFontSizeOverride("font_size", (int?)part.Element("font")?.Attribute("size") ?? 20);
                _text.AddThemeColorOverride("font_color", new Color(0.243f, 0.1216f, 0.1176f));
                _voice = Voice(art, part, "intro_" + hero.Key);
                continue;
            }
            TextureRect[] pictures = [.. part.Elements("image").Select(image => UiForm.Picture(art.Slice(image), rect))];
            if (pictures.Length == 0) continue;
            foreach (TextureRect picture in pictures)
            {
                picture.Visible = false;
                _canvas.AddChild(picture);
            }
            _corners.Add(name, new Corner(pictures));
        }
        if (_voice != null) AddChild(_voice);
    }

    /// <summary>Raised once, when the page ends or is skipped.</summary>
    internal event Action? Finished;

    /// <summary>Whether it is over.</summary>
    internal bool IsOver { get; private set; }

    /// <summary>Seconds of the voice, or zero without one.</summary>
    internal double VoiceSeconds => _voice?.Stream.GetLength() ?? 0;

    /// <summary>How far the text has gone up, and its height, in pixels of the form.</summary>
    internal (float Scroll, float TextHeight) Text => (_scroll, _textHeight);

    /// <summary>The corner whose picture shows now, the number of the picture and how visible it is.</summary>
    internal (string Corner, int Number, float Alpha) Picture =>
        _turn < 0 ? ("", 0, 0) : (Order[_turn], _corners[Order[_turn]].Number, _corners[Order[_turn]].Alpha);

    public override void _Ready()
    {
        Input.MouseMode = Input.MouseModeEnum.Hidden;
        _textHeight = _text.GetThemeFont("font").GetMultilineStringSize(_text.Text, HorizontalAlignment.Left, _text.Size.X, _text.GetThemeFontSize("font_size")).Y;
        Resize();
        GetViewport().SizeChanged += Resize;
        Tick(0);
    }

    public override void _ExitTree() => GetViewport().SizeChanged -= Resize;

    public override void _Process(double delta) =>
        Tick(delta, Input.IsPhysicalKeyPressed(Key.Up) || Gamepad.Move.Y < 0, Input.IsPhysicalKeyPressed(Key.Down) || Gamepad.Move.Y > 0);

    /// <summary>One frame of real time.</summary>
    internal void Tick(double seconds, bool isFaster = false, bool isSlower = false)
    {
        if (IsOver) return;
        _seconds += seconds;
        _scroll += (float)seconds * PixelsPerSecond * (isFaster ? KeyFactor : 1) / (isSlower ? KeyFactor : 1);
        _text.Position = new Vector2(Margin, _height - _scroll);
        if (_turn < 0 || !_corners[Order[_turn]].Advance(seconds))
        {
            _turn = (_turn + 1) % Order.Length;
            _corners[Order[_turn]].Start();
        }
        if (_scroll > _textHeight && _seconds >= VoiceSeconds && (_last += seconds) > LastSeconds) Leave();
    }

    /// <summary>Ends the page, as a key does.</summary>
    internal void Leave()
    {
        if (IsOver) return;
        IsOver = true;
        _voice?.Stop();
        Finished?.Invoke();
    }

    public override void _Input(InputEvent @event)
    {
        if (IsOver) return;
        GetViewport().SetInputAsHandled();
        if (@event is InputEventKey { Pressed: true, Echo: false, PhysicalKeycode: not (Key.Up or Key.Down) } or InputEventMouseButton { Pressed: true } or InputEventAction { Pressed: true }) Leave();
    }

    private static AudioStreamPlayer? Voice(PlayerArt art, XElement part, string name)
    {
        string? file = part.Elements("voice").FirstOrDefault(voice => (string?)voice.Attribute("name") == name)?.Value.Trim();
        using SoundBank bank = SoundBank.Open(art.Directory);
        if (file == null || !bank.HasFile(file)) return null;
        long budget = 32 * 1024 * 1024;
        return new AudioStreamPlayer { Stream = bank.LoadFile(file, ref budget), Bus = GameSettings.VoiceBus, Autoplay = true };
    }

    private void Resize()
    {
        Vector2 size = GetViewport().GetVisibleRect().Size;
        if (size.Y <= 0) return;
        _canvas.Scale = Vector2.One * Math.Min(size.X / Design.X, size.Y / Design.Y);
        _canvas.Position = (size - Design * _canvas.Scale) / 2;
    }

    // One corner: dark for a second, a second to appear, 6 to 9 in all, and a second to go. Each turn shows its next picture.
    private sealed class Corner(TextureRect[] pictures)
    {
        private double _wait, _left;
        private int _index;

        internal int Number => _index + 1;

        internal float Alpha { get; private set; }

        internal void Start()
        {
            _index = (_index + 1) % pictures.Length;
            _wait = 1;
            _left = 6 + 3 * Random.Shared.NextDouble();
            Alpha = 0;
        }

        /// <summary>Returns false when the picture is gone.</summary>
        internal bool Advance(double seconds)
        {
            _wait -= seconds;
            if (_wait > 0) return true;
            _left -= seconds;
            Alpha = (float)Math.Clamp(_left < 0 ? 1 + _left : -_wait, 0, 1);
            pictures[_index].Visible = _left >= -1;
            pictures[_index].Modulate = new Color(1, 1, 1, Alpha);
            return _left >= -1;
        }
    }
}
