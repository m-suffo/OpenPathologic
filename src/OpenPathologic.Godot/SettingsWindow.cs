using Godot;
using OpenPathologic.Formats;
using System.Globalization;

namespace OpenPathologic.Godot;

/// <summary>The settings: <c>options.xml</c> with its video, audio and control pages. A change works at once, "Apply" keeps it and
/// "Cancel" takes everything back, as in <c>ui_options.bin</c>. Not thread-safe.</summary>
internal sealed partial class SettingsWindow : Control
{
    internal const string Preset = "preset", FrameLimit = "frame_limit", RenderScale = "render_scale", SunShadows = "sun_shadows", LampShadows = "lamp_shadows", Grass = "grass", More = "more", Quality = "quality", Enlarging = "upscaling", Brightness = "brightness";
    private const string Video = "video", Audio = "audio", Controls = "controls", KeyScroll = "scrollbar", Hints = "hints", Fullscreen = "fullscreen", Smoothing = "msaa", Anisotropy = "anisotropic_scrollbar";
    // ui_options_page_*.bin: texts start at 15 and values end at 305 of a page 332 wide.
    private const float TextX = 15, ValueEnd = 305;
    // ui_key_action_list.bin: rows of 17, in a list 272 wide.
    private const float KeyRow = 17;
    private const float HintsY = 234;
    // The preset has the line of the original's box for the shadows. The others are under the last check box of the video page.
    private const float PresetY = 249, FullscreenY = 401, MoreY = 426;
    // Our own page starts like the original's and keeps the distance between its boxes.
    private const float QualityY = 12, QualityRow = 25;
    private const int PressKey = 108, Off = 124;
    private static readonly Color Dim = new(0.251f, 0.251f, 0.251f);
    private readonly PlayerArt _art;
    private readonly GameSettings _settings;
    private readonly SettingValues _before;
    private readonly UiForm _form;
    private readonly Dictionary<string, Label> _values = new(StringComparer.Ordinal);
    private UiForm? _page;
    private Control? _text;
    private Action? _showKeys, _showValues;
    private string? _picking;

    internal SettingsWindow(PlayerArt art, GameSettings settings)
    {
        (_art, _settings, _before) = (art, settings, settings.Values);
        Size = new Vector2(1920, 1080);
        MouseFilter = MouseFilterEnum.Ignore;
        _form = new UiForm(art, "options_1920x1080.xml");
        AddChild(_form);
        AddChild(new UiForm(art, "options_border_1920x1080.xml"));
        _form.Pressed += Press;
        ShowPage(Video);
    }

    /// <summary>Raised when the window is done, with the settings kept or taken back.</summary>
    internal event Action? Closed;

    /// <summary>The page on screen: <c>video</c>, <c>audio</c>, <c>controls</c> or <c>quality</c>, our second page of the video one.</summary>
    internal string Page { get; private set; } = "";

    /// <summary>The page that fits the picture to the screen, while it covers this window.</summary>
    internal BrightnessPage? BrightnessPage { get; private set; }

    /// <summary>The parts of the page on screen. The quality page only has lines.</summary>
    internal UiForm Parts => _page!;

    /// <summary>Presses a tab, "apply" or "cancel", or goes to a page.</summary>
    internal void Press(string name)
    {
        switch (name)
        {
            case Video or Audio or Controls or Quality:
                ShowPage(name);
                break;
            case "apply":
                _settings.Save();
                Closed?.Invoke();
                break;
            case "cancel":
                Cancel();
                break;
        }
    }

    /// <summary>Takes the changes back and closes.</summary>
    internal void Cancel()
    {
        _settings.Apply(_before);
        Closed?.Invoke();
    }

    /// <summary>The action that waits for its new key, or null.</summary>
    internal string? Picking
    {
        get => _picking;
        set
        {
            _picking = value;
            _showKeys?.Invoke();
        }
    }

    // While an action waits, the next key or button is its own, whatever is under the pointer. Escape leaves it as it was.
    public override void _Input(InputEvent @event)
    {
        if (_picking == null || @event is not (InputEventKey or InputEventMouseButton)) return;
        GetViewport().SetInputAsHandled();
        if (!@event.IsPressed() || @event.IsEcho()) return;
        if (@event is InputEventKey { PhysicalKeycode: Key.Escape }) Picking = null;
        else if (KeyMap.Rebind(_settings.Values.Keys, _picking, @event) is { } keys)
        {
            _settings.Apply(_settings.Values with { Keys = keys });
            Picking = null;
        }
    }

    private void ShowPage(string name)
    {
        if (Page == name) return;
        Page = name;
        foreach (string tab in new[] { Video, Audio, Controls }) _form.SetPressed(tab, tab == (name == Quality ? Video : name));
        _values.Clear();
        (_picking, _showKeys, _showValues) = (null, null, null);
        if (_page != null)
        {
            RemoveChild(_page);
            _page.QueueFree();
            _page = null;
        }
        if (_text != null)
        {
            RemoveChild(_text);
            _text.QueueFree();
            _text = null;
        }
        if (name == Quality)
        {
            FillQuality();
            return;
        }
        _page = new UiForm(_art, name switch { Video => "video_page_1920x1080.xml", Audio => "audio_page_1920x1080.xml", _ => "control_page_1920x1080.xml" });
        AddChild(_page);
        Rect2 area = _page.Area(name switch { Video => "ui_options_page_video.bin", Audio => "ui_options_page_audio.bin", _ => "ui_options_page_controls.bin" });
        var text = new Control { Position = area.Position, Size = area.Size, MouseFilter = MouseFilterEnum.Ignore };
        _page.AddChild(text);
        SettingValues now = _settings.Values;
        switch (name)
        {
            case Video:
                FillVideo(text, now);
                break;
            case Audio:
                Volume("master_scrollbar", 104, 15, now.Master, (v, x) => v with { Master = x });
                Volume("music_scrollbar", 105, 98, now.Music, (v, x) => v with { Music = x });
                Volume("voice_scrollbar", 106, 182, now.Voice, (v, x) => v with { Voice = x });
                Volume("sounds_scrollbar", 107, 265, now.Sounds, (v, x) => v with { Sounds = x });
                break;
            default:
                FillControls(text, now);
                break;
        }

        void Volume(string bar, int id, float y, float value, Func<SettingValues, float, SettingValues> change) =>
            AddSlider(text, bar, id, y, value, place => Percent(place), change);
    }

    private void FillVideo(Control text, SettingValues now)
    {
        Write(text, 110, 12);
        Label size = Value(text, "resolution", 29);
        ShowSize();
        _page!.Pressed += name =>
        {
            IReadOnlyList<Vector2I> sizes = GameSettings.Sizes();
            int at = Math.Max(0, sizes.ToList().IndexOf(new Vector2I(_settings.Values.Width, _settings.Values.Height)));
            Vector2I next = sizes[(at + (name == "resolution_button_next" ? 1 : sizes.Count - 1)) % sizes.Count];
            _settings.Apply(_settings.Values with { Width = next.X, Height = next.Y });
            ShowSize();
        };
        IReadOnlyList<int> samples = SettingValues.Anisotropies;
        AddSlider(text, Anisotropy, 112, 62, samples.ToList().IndexOf(now.Anisotropy) / (samples.Count - 1f),
            Filter, (v, x) => v with { Anisotropy = Samples(x) });
        AddSlider(text, "gamma_scrollbar", 103, 112, (now.Gamma - SettingValues.MinGamma) / SettingValues.GammaRange, place => Decimal(Gamma(place)), (v, x) => v with { Gamma = Gamma(x) });
        AddSlider(text, "fov_scrollbar", 113, 162, (now.Fov - SettingValues.MinFov) / SettingValues.FovRange,
            place => Fov(place).ToString("F0", CultureInfo.InvariantCulture), (v, x) => v with { Fov = Fov(x) });
        _showValues += () =>
        {
            if (Samples((float)_page.SliderPlace(Anisotropy)) == _settings.Values.Anisotropy) return;
            float place = samples.ToList().IndexOf(_settings.Values.Anisotropy) / (samples.Count - 1f);
            _page.SetSlider(Anisotropy, place);
            _values[Anisotropy].Text = Filter(place);
        };
        AddCheck(text, "vsync_check", 114, 223, v => v.VSync, (v, on) => v with { VSync = on });
        // Ours: a preset, and a page with the levels of the shadows, take the place of the box that turned the shadows on or off.
        _page.CheckBox("shadow_check").Hide();
        AddPreset(text, PresetY);
        AddCheck(text, "fxaa_check", 111, 275, v => v.Fxaa, (v, on) => v with { Fxaa = on });
        AddCheck(text, "dof_check", 115, 300, v => v.Dof, (v, on) => v with { Dof = on });
        AddCheck(text, "ssao_check", 116, 325, v => v.Ssao, (v, on) => v with { Ssao = on });
        AddCheck(text, "bloom_check", 117, 351, v => v.Bloom, (v, on) => v with { Bloom = on });
        AddCheck(text, "motionblur_check", 118, 375, v => v.MotionBlur, (v, on) => v with { MotionBlur = on });
        // Ours: the original only has it in config.ini.
        AddSwitch(text, Fullscreen, "Fullscreen", FullscreenY, () => OnOff(_settings.Values.Fullscreen), ToggleFullscreen);
        AddSwitch(text, More, "More video options", MoreY, () => "More", () => Press(Quality));

        // Centred between the two arrows, where the original puts it.
        void ShowSize()
        {
            size.HorizontalAlignment = HorizontalAlignment.Center;
            size.Size = new Vector2(332, 0);
            size.Text = $"{_settings.Values.Width}x{_settings.Values.Height}";
        }

        string Filter(float place) => Samples(place) == 1 ? Text(Off) : $"{Samples(place)}x";
        static int Samples(float place) => SettingValues.Anisotropies[(int)MathF.Round(place * (SettingValues.Anisotropies.Count - 1))];
        static float Gamma(float place) => SettingValues.MinGamma + place * SettingValues.GammaRange;
        static float Fov(float place) => MathF.Round(SettingValues.MinFov + place * SettingValues.FovRange);
    }

    // Ours, with the look of the lines we added to the original's pages. All of it works at once.
    private void FillQuality()
    {
        // The place of the video page, which this one goes on.
        Rect2 area = UiForm.RectOf(_art.Form("video_page_1920x1080.xml").Element("form") ?? throw new MalformedDataException("A UI form lacks an expected part."));
        _text = new Control { Position = area.Position, Size = area.Size, MouseFilter = MouseFilterEnum.Ignore };
        AddChild(_text);
        int row = 0;
        AddPreset(_text, NextY());
        AddSwitch(_text, Brightness, "Brightness", NextY(), () => "Adjust", OpenBrightness);
        Line(RenderScale, "Render scale", () => $"{_settings.Values.RenderScale}%");
        Line(Enlarging, "Upscaling (FSR)", () => _settings.Values.Upscaling switch { Upscaling.Fsr1 => "FSR 1", Upscaling.Fsr2 => "FSR 2", _ => Text(Off) });
        Line(SunShadows, "Sun and moon shadows", () => Level(_settings.Values.SunShadows));
        Line(LampShadows, "Lamp shadows", () => Level(_settings.Values.LampShadows));
        Line(Grass, "Grass", () => Level(_settings.Values.Grass));
        Line(Smoothing, "Edge smoothing (MSAA)", () => _settings.Values.Upscaling == Upscaling.Fsr2 ? "FSR 2" : _settings.Values.Msaa == 1 ? Text(Off) : $"{_settings.Values.Msaa}x");
        Line(FrameLimit, "Frame rate limit", () => _settings.Values.FrameLimit == 0 ? Text(Off) : $"{_settings.Values.FrameLimit}");
        AddSwitch(_text, More, "Other video options", MoreY, () => "Back", () => Press(Video));

        float NextY() => QualityY + QualityRow * row++;
        void Line(string name, string title, Func<string> show) => AddSwitch(_text, name, title, NextY(), show, () => Next(name));
        string Level(QualityLevel level) => level == QualityLevel.Off ? Text(Off) : level.ToString();
    }

    /// <summary>Covers the window with the brightness page, as a click on its line does. "Apply" and "Cancel" count for its changes too.</summary>
    internal void OpenBrightness()
    {
        if (BrightnessPage != null) return;
        var page = new BrightnessPage(_art, _settings);
        page.Closed += () =>
        {
            BrightnessPage = null;
            page.QueueFree();
        };
        BrightnessPage = page;
        AddChild(page);
    }

    private void AddPreset(Control text, float y) => AddSwitch(text, Preset, "Quality preset", y, () => VideoQuality.PresetOf(_settings.Values), () => Next(Preset));

    /// <summary>Goes to the next value of a line of ours that has several, as a click on it does.</summary>
    internal void Next(string name)
    {
        SettingValues now = _settings.Values;
        Change(name switch
        {
            Preset => VideoQuality.NextPreset(now),
            RenderScale => now with { RenderScale = After(VideoQuality.ScalesOf(now.Upscaling), now.RenderScale, -1) },
            Enlarging => VideoQuality.FitScale(now with { Upscaling = (Upscaling)(((int)now.Upscaling + 1) % Enum.GetValues<Upscaling>().Length) }),
            SunShadows => now with { SunShadows = Lower(now.SunShadows, QualityLevel.Off) },
            LampShadows => now with { LampShadows = Lower(now.LampShadows, QualityLevel.Off) },
            Grass => now with { Grass = Lower(now.Grass, QualityLevel.Low) },
            // FSR 2 does it: the line says so and waits.
            Smoothing when now.Upscaling == Upscaling.Fsr2 => now,
            Smoothing => now with { Msaa = After(SettingValues.Smoothings, now.Msaa, 1) },
            FrameLimit => now with { FrameLimit = After(SettingValues.FrameLimits, now.FrameLimit, 1) },
            _ => throw new ArgumentException("The settings have no such line.", nameof(name))
        });

        static int After(IReadOnlyList<int> all, int value, int step) => all[(all.ToList().IndexOf(value) + step + all.Count) % all.Count];
        // From the best to the lowest and around, as the presets.
        static QualityLevel Lower(QualityLevel level, QualityLevel lowest) => level == lowest ? QualityLevel.High : level - 1;
    }

    // A value can change others on the page: a preset sets several, and any of them can make it "Custom".
    private void Change(SettingValues values)
    {
        _settings.Apply(values);
        _showValues?.Invoke();
    }

    private void FillControls(Control text, SettingValues now)
    {
        Speed("sensivity_scrollbar", 101, 12, now.MouseSensitivity, (v, x) => v with { MouseSensitivity = x });
        Speed("gamepad_scrollbar", 120, 64, now.GamepadSensitivity, (v, x) => v with { GamepadSensitivity = x });
        Speed("gamepad_ui_scrollbar", 121, 112, now.GamepadPointer, (v, x) => v with { GamepadPointer = x });
        AddCheck(text, "invert_mouse_check", 100, 164, v => v.InvertMouse, (v, on) => v with { InvertMouse = on });
        AddCheck(text, "invert_gamepad_check", 122, 186, v => v.InvertGamepad, (v, on) => v with { InvertGamepad = on });
        AddCheck(text, "rumble_gamepad_check", 123, 210, v => v.GamepadRumble, (v, on) => v with { GamepadRumble = on });

        // Ours, in the free line over the keys: a click turns the hints off, or on, and then they all show again.
        AddSwitch(text, Hints, "Key hints", HintsY, () => OnOff(_settings.Values.Hints), ToggleHints);

        Rect2 area = _page!.Area("ui_key_action_list.bin");
        var view = new Control { Position = area.Position, Size = area.Size, ClipContents = true };
        var rows = new Control { MouseFilter = MouseFilterEnum.Ignore };
        view.AddChild(rows);
        _page.AddChild(view);
        for (int i = 0; i < KeyMap.Actions.Count; i++)
        {
            (int id, string action, _) = KeyMap.Actions[i];
            Label title = UiForm.Write(rows, Text(id), new Vector2(1, i * KeyRow), UiForm.Grey);
            Label keys = UiForm.Write(rows, "", new Vector2(0, i * KeyRow), UiForm.Grey, right: area.Size.X - 1);
            var bar = new ColorRect { Color = UiForm.Grey, Position = new Vector2(0, i * KeyRow), Size = new Vector2(area.Size.X, KeyRow), MouseFilter = MouseFilterEnum.Ignore };
            rows.AddChild(bar);
            Label prompt = UiForm.Write(bar, Text(PressKey), Vector2.Zero, Dim, right: area.Size.X);
            prompt.HorizontalAlignment = HorizontalAlignment.Center;
            _values[action] = keys;
            _showKeys += () =>
            {
                bar.Visible = _picking == action;
                title.Visible = keys.Visible = !bar.Visible;
                keys.Text = KeyMap.Names(_settings.Values.Keys, action);
            };
        }
        _showKeys!();
        float room = Math.Max(1, KeyMap.Actions.Count * KeyRow + 4 - area.Size.Y);
        _page.Moved += (name, place) =>
        {
            if (name == KeyScroll) rows.Position = Vector2.Up * (float)Math.Round(room * place);
        };
        view.GuiInput += input =>
        {
            if (input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click &&
                (int)((click.Position.Y - rows.Position.Y) / KeyRow) is var row && row < KeyMap.Actions.Count)
                Picking = KeyMap.Actions[row].Action;
            if (input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelUp or MouseButton.WheelDown } wheel)
                _page.MoveSlider(KeyScroll, _page.SliderPlace(KeyScroll) + (wheel.ButtonIndex == MouseButton.WheelUp ? -KeyRow : KeyRow) / room);
        };

        void Speed(string bar, int id, float y, float value, Func<SettingValues, float, SettingValues> change) =>
            AddSlider(text, bar, id, y, (value - SettingValues.MinSensitivity) / SettingValues.SensitivityRange, place => Decimal(Sensitivity(place)), (v, x) => change(v, Sensitivity(x)));

        static float Sensitivity(float place) => SettingValues.MinSensitivity + place * SettingValues.SensitivityRange;
    }

    /// <summary>Turns the hints of the keys on or off, as a click on their line does.</summary>
    internal void ToggleHints()
    {
        Picking = null;
        bool on = !_settings.Values.Hints;
        Change(_settings.Values with { Hints = on, SeenHints = on ? "" : _settings.Values.SeenHints });
    }

    /// <summary>Fills the screen or goes back to a window, as a click on its line does.</summary>
    internal void ToggleFullscreen() => Change(_settings.Values with { Fullscreen = !_settings.Values.Fullscreen });

    private static string OnOff(bool on) => on ? "On" : "Off";

    // A line of ours, for what the original's page has no box for.
    private void AddSwitch(Control text, string name, string title, float y, Func<string> show, Action toggle)
    {
        UiForm.Write(text, title, new Vector2(TextX, y), UiForm.Grey);
        Label value = Value(text, name, y);
        value.Text = show();
        _showValues += () => value.Text = show();
        var line = new Control { Position = new Vector2(TextX, y), Size = new Vector2(ValueEnd - TextX, KeyRow), MouseFilter = MouseFilterEnum.Stop };
        line.GuiInput += input =>
        {
            if (input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left }) toggle();
        };
        text.AddChild(line);
    }

    private void AddSlider(Control text, string bar, int id, float y, float place, Func<float, string> show, Func<SettingValues, float, SettingValues> change)
    {
        Write(text, id, y);
        Label value = Value(text, bar, y);
        value.Text = show(place);
        _page!.SetSlider(bar, place);
        _page.Moved += (name, at) =>
        {
            if (name != bar) return;
            value.Text = show((float)at);
            Change(change(_settings.Values, (float)at));
        };
    }

    private void AddCheck(Control text, string box, int id, float y, Func<SettingValues, bool> value, Func<SettingValues, bool, SettingValues> change)
    {
        Write(text, id, y);
        _page!.SetCheck(box, value(_settings.Values));
        _showValues += () => _page.SetCheck(box, value(_settings.Values));
        _page.Checked += (name, now) =>
        {
            if (name == box) Change(change(_settings.Values, now));
        };
    }

    private Label Value(Control text, string name, float y) => _values[name] = UiForm.Write(text, "", new Vector2(0, y), UiForm.Grey, right: ValueEnd);

    /// <summary>The value shown over a scrollbar, or the keys of an action.</summary>
    internal string ValueText(string name) => _values[name].Text;

    private void Write(Control text, int id, float y) => UiForm.Write(text, Text(id), new Vector2(TextX, y), UiForm.Grey);

    private string Text(int id) => _art.Strings.GetValueOrDefault(id, "").Trim();

    private static string Percent(float place) => (place * 100).ToString("F0", CultureInfo.InvariantCulture) + "%";

    private static string Decimal(float value) => value.ToString("F2", CultureInfo.InvariantCulture);
}
