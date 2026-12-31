using Godot;
using System.Globalization;

namespace OpenPathologic.Godot;

/// <summary>Our page to fit the picture to the screen: how light the dark parts are (the original's gamma) and how bright white gets. It
/// opens before the main menu the first time, and from the video options. A change works at once. In 1920×1080 design units; the owner
/// scales it. Not thread-safe.</summary>
internal sealed partial class BrightnessPage : Control
{
    internal const string Gamma = "gamma", White = "white";
    private const float Left = 460, PageWidth = 1000, MarksY = 660, SliderY = 800, SliderRow = 80;
    // Tuned: on black, the first is lost on a well fitted screen, the second is barely there and the third is clear.
    private static readonly float[] Marks = [6 / 255f, 16 / 255f, 34 / 255f];
    // The same curve GameSettings gives the scene, so the samples change as the game does.
    private const string CurveShader = """
        shader_type canvas_item;
        uniform float gamma = 1.0;
        uniform float white = 1.0;
        void fragment() { COLOR.rgb = white * pow(COLOR.rgb, vec3(1.0 / gamma)); }
        """;
    private readonly GameSettings _settings;
    private readonly SettingValues _before;
    private readonly ShaderMaterial _curve = new() { Shader = new Shader { Code = CurveShader } };
    private readonly Dictionary<string, Bar> _bars = new(StringComparer.Ordinal);

    internal BrightnessPage(PlayerArt art, GameSettings settings)
    {
        (_settings, _before) = (settings, settings.Values);
        Size = new Vector2(1920, 1080);
        // Black to the sides of any screen: what is around the marks changes how they look.
        AddChild(new ColorRect { Color = Colors.Black, Position = new Vector2(-4000, 0), Size = new Vector2(9920, 1080), MouseFilter = MouseFilterEnum.Stop });
        Centred("Brightness", 60, Colors.White, 25);
        TextureRect picture = UiForm.Picture(art.Texture("loading_wide_bk01.tex"), new Rect2(Left, 115, PageWidth, 500));
        picture.StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered;
        picture.ClipContents = true;
        picture.Material = _curve;
        AddChild(picture);
        for (int i = 0; i < Marks.Length; i++) Sample(new Color(Marks[i], Marks[i], Marks[i]), Left + 40 + i * 170);
        Sample(Colors.White, Left + PageWidth - 260);
        UiForm.Write(this, "The first square should be hidden and the second barely seen.", new Vector2(Left + 40, MarksY + 72), UiForm.Grey, 14);
        UiForm.Write(this, "White should not tire your eyes.", new Vector2(Left + PageWidth - 260, MarksY + 72), UiForm.Grey, 14);
        AddBar(Gamma, "Dark parts", SliderY, place => _settings.Values with { Gamma = SettingValues.MinGamma + place * SettingValues.GammaRange },
            values => (values.Gamma - SettingValues.MinGamma) / SettingValues.GammaRange, values => values.Gamma.ToString("F2", CultureInfo.InvariantCulture));
        AddBar(White, "Maximum brightness", SliderY + SliderRow, place => _settings.Values with { White = SettingValues.MinWhite + place * (1 - SettingValues.MinWhite) },
            values => (values.White - SettingValues.MinWhite) / (1 - SettingValues.MinWhite), values => (values.White * 100).ToString("F0", CultureInfo.InvariantCulture) + "%");
        AddButton("Default", Left + 250, Reset);
        AddButton("Done", Left + 550, () => Closed?.Invoke());
        Show(_settings.Values);
    }

    /// <summary>Raised when the page is done. The values are in use, not written.</summary>
    internal event Action? Closed;

    /// <summary>Moves a bar to a place from 0 to 1, as the mouse does.</summary>
    internal void Move(string name, float place) => Use(_bars[name].Set(Math.Clamp(place, 0, 1)));

    /// <summary>Goes back to the picture as it is made.</summary>
    internal void Reset() => Use(_settings.Values with { Gamma = 1, White = 1 });

    /// <summary>Closes with the changes, as its button does.</summary>
    internal void Accept() => Closed?.Invoke();

    /// <summary>Takes the changes back and closes.</summary>
    internal void Cancel()
    {
        Use(_settings.Values with { Gamma = _before.Gamma, White = _before.White });
        Closed?.Invoke();
    }

    private void Use(SettingValues values)
    {
        _settings.Brighten(values.Gamma, values.White);
        Show(values);
    }

    private void Show(SettingValues values)
    {
        _curve.SetShaderParameter("gamma", values.Gamma);
        _curve.SetShaderParameter("white", values.White);
        foreach (Bar bar in _bars.Values)
        {
            bar.Knob.Position = new Vector2(bar.Place(values) * (bar.Track.Size.X - bar.Knob.Size.X), 0);
            bar.Value.Text = bar.Text(values);
        }
    }

    private void Sample(Color color, float x) =>
        AddChild(new ColorRect { Color = color, Position = new Vector2(x, MarksY), Size = new Vector2(110, 60), Material = _curve, MouseFilter = MouseFilterEnum.Ignore });

    private void Centred(string text, float y, Color color, int size)
    {
        Label label = UiForm.Write(this, text, Vector2.Zero, color, size, right: PageWidth);
        label.Position = new Vector2(Left, y);
        label.HorizontalAlignment = HorizontalAlignment.Center;
    }

    private void AddBar(string name, string title, float y, Func<float, SettingValues> set, Func<SettingValues, float> place, Func<SettingValues, string> text)
    {
        UiForm.Write(this, title, new Vector2(Left + 40, y - 5), UiForm.Grey, 18);
        var track = new Control { Position = new Vector2(Left + 330, y), Size = new Vector2(500, 26), MouseFilter = MouseFilterEnum.Stop };
        track.AddChild(new ColorRect { Color = new Color(0.25f, 0.25f, 0.25f), Position = new Vector2(0, 11), Size = new Vector2(500, 4), MouseFilter = MouseFilterEnum.Ignore });
        var knob = new ColorRect { Color = UiForm.Grey, Size = new Vector2(14, 26), MouseFilter = MouseFilterEnum.Ignore };
        track.AddChild(knob);
        AddChild(track);
        Label value = UiForm.Write(this, "", new Vector2(Left + 860, y - 5), UiForm.Grey, 18);
        _bars[name] = new Bar(track, knob, value, set, place, text);
        track.GuiInput += input =>
        {
            if (input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } or InputEventMouseMotion { ButtonMask: MouseButtonMask.Left })
                Move(name, (((InputEventMouse)input).Position.X - knob.Size.X / 2) / (track.Size.X - knob.Size.X));
        };
    }

    private void AddButton(string text, float x, Action press)
    {
        var area = new ColorRect { Color = new Color(0.12f, 0.12f, 0.12f), Position = new Vector2(x, 980), Size = new Vector2(200, 46), MouseFilter = MouseFilterEnum.Stop };
        Label label = UiForm.Write(area, text, Vector2.Zero, UiForm.Grey, 20, right: 200);
        label.HorizontalAlignment = HorizontalAlignment.Center;
        label.Position = new Vector2(0, 5);
        area.MouseEntered += () => label.AddThemeColorOverride("font_color", Colors.White);
        area.MouseExited += () => label.AddThemeColorOverride("font_color", UiForm.Grey);
        area.GuiInput += input =>
        {
            if (input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left }) press();
        };
        AddChild(area);
    }

    private sealed record Bar(Control Track, ColorRect Knob, Label Value, Func<float, SettingValues> Set, Func<SettingValues, float> Place, Func<SettingValues, string> Text);
}
