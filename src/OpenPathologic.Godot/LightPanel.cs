using Godot;
using OpenPathologic.Runtime;
using System.Globalization;

namespace OpenPathologic.Godot;

/// <summary>Development sliders over the lights, the hour and the rain of the sky, to tune them while
/// playing. The hour and the rain are only a look: the game clock, the quests and saves do not change. F10 frees the mouse and shows them at the bottom left; clicking the game hides them and the values stay for the session. Debug builds only.</summary>
internal sealed partial class LightPanel : CanvasLayer
{
    private const float MaxFactor = 5;
    // Debounce: the sky jumps once the hour slider rests, not at every step of a drag.
    private const double HourDelaySeconds = 0.25;
    private static readonly (string Name, float? Rain)[] Skies = [("Auto", null), ("Clear", 0), ("Light rain", 0.4f), ("Rain", 1)];
    private readonly List<(HSlider Slider, Label Value)> _rows = [];
    private readonly List<Button> _skyButtons = [];
    private readonly VBoxContainer _skyRows = new() { Visible = false };
    private readonly HSlider _hour;
    private readonly Label _hourText;
    private readonly Button _realTime;
    private readonly global::Godot.Timer _hourDelay = new() { OneShot = true, WaitTime = HourDelaySeconds };
    private TownWeather? _weather;

    internal LightPanel()
    {
        Name = "LightPanel";
        Layer = 15;
        Visible = false;
        var panel = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Stop, GrowVertical = Control.GrowDirection.Begin };
        panel.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.BottomLeft, Control.LayoutPresetMode.Minsize, 16);
        AddChild(panel);
        var column = new VBoxContainer();
        panel.AddChild(column);

        column.AddChild(_skyRows);
        var hourRow = new HBoxContainer();
        _skyRows.AddChild(hourRow);
        hourRow.AddChild(new Label { Text = "Sky hour", CustomMinimumSize = new Vector2(110, 0) });
        _hour = new HSlider
        {
            MaxValue = 23.75,
            Step = 0.25,
            CustomMinimumSize = new Vector2(200, 0),
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            FocusMode = Control.FocusModeEnum.None
        };
        hourRow.AddChild(_hour);
        _hourText = new Label { CustomMinimumSize = new Vector2(56, 0), HorizontalAlignment = HorizontalAlignment.Right };
        hourRow.AddChild(_hourText);
        _realTime = MakeButton("Game time", ShowGameTime);
        hourRow.AddChild(_realTime);
        _hour.ValueChanged += _ =>
        {
            ShowHour(_hour.Value);
            _hourDelay.Start();
        };
        AddChild(_hourDelay);
        _hourDelay.Timeout += ApplyHour;
        var skyRow = new HBoxContainer();
        _skyRows.AddChild(skyRow);
        skyRow.AddChild(new Label { Text = "Weather", CustomMinimumSize = new Vector2(110, 0) });
        var group = new ButtonGroup();
        foreach (var (name, rain) in Skies)
        {
            Button button = MakeButton(name, () => SetRain(rain));
            button.ToggleMode = true;
            button.ButtonGroup = group;
            button.ButtonPressed = rain == null;
            skyRow.AddChild(button);
            _skyButtons.Add(button);
        }

        foreach (string name in new[] { "Ambient", "Moon", "Sun", "Street lamps", "Halo", "Hand lamp", "Sky" })
        {
            var row = new HBoxContainer();
            column.AddChild(row);
            row.AddChild(new Label { Text = name, CustomMinimumSize = new Vector2(110, 0) });
            // No focus: the keys keep moving the player, not the last slider touched.
            var slider = new HSlider
            {
                MaxValue = MaxFactor,
                Step = 0.05,
                Value = 1,
                CustomMinimumSize = new Vector2(200, 0),
                SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
                FocusMode = Control.FocusModeEnum.None
            };
            row.AddChild(slider);
            var value = new Label { CustomMinimumSize = new Vector2(56, 0), HorizontalAlignment = HorizontalAlignment.Right };
            row.AddChild(value);
            slider.ValueChanged += _ => ReadSliders();
            _rows.Add((slider, value));
        }
        var buttons = new HBoxContainer();
        column.AddChild(buttons);
        buttons.AddChild(MakeButton("Copy values", () => DisplayServer.ClipboardSet(Describe())));
        buttons.AddChild(MakeButton("Reset", Reset));
        _realTime.Disabled = true;
        ReadSliders();
    }

    internal LightTuning Tuning { get; private set; } = new();

    internal IReadOnlyList<HSlider> Sliders => [.. _rows.Select(row => row.Slider)];

    internal HSlider Hour => _hour;

    internal IReadOnlyList<Button> SkyButtons => _skyButtons;

    /// <summary>The lights, and with a weather the hour and rain they were chosen under.</summary>
    internal string Describe()
    {
        string lights = string.Join(", ", _rows.Select(row => $"{row.Slider.GetParent().GetChild<Label>(0).Text} {row.Value.Text}"));
        if (_weather == null) return lights;
        return string.Create(CultureInfo.InvariantCulture,
            $"{lights}, Sky hour {FormatHour(_weather.SkyHours % 24)}, Rain {_weather.Current.RainLevel * 100:F0} %");
    }

    /// <summary>Gives the panel the world's weather. Without the local import there is none, and the sky rows stay hidden.</summary>
    internal void UseWeather(TownWeather? weather)
    {
        _weather = weather;
        _skyRows.Visible = weather != null;
    }

    internal void Reset()
    {
        foreach (var (slider, _) in _rows) slider.Value = 1;
        _skyButtons[0].ButtonPressed = true;
        SetRain(null);
        ShowGameTime();
    }

    // The mouse is captured only when no window or dialogue is open.
    public override void _Input(InputEvent @event)
    {
        if (@event is InputEventKey { PhysicalKeycode: Key.F10, Pressed: true, Echo: false } && KeyMap.IsFree(Key.F10) && Input.MouseMode == Input.MouseModeEnum.Captured)
        {
            Visible = true;
            Input.MouseMode = Input.MouseModeEnum.Visible;
        }
    }

    public override void _Process(double delta)
    {
        if (Visible && Input.MouseMode == Input.MouseModeEnum.Captured) Visible = false;
        // The slider follows the game until it is moved.
        if (_weather is { Preview.HourOfDay: null } && _hourDelay.IsStopped()) ShowHour(_weather.Hours % 24);
        Apply();
    }

    /// <summary>Shows the sky at the slider's hour. Called once the slider rests.</summary>
    internal void ApplyHour()
    {
        _hourDelay.Stop();
        if (_weather != null) _weather.Preview = _weather.Preview with { HourOfDay = _hour.Value };
        _realTime.Disabled = false;
    }

    private void ShowGameTime()
    {
        _hourDelay.Stop();
        if (_weather != null) _weather.Preview = _weather.Preview with { HourOfDay = null };
        _realTime.Disabled = true;
    }

    private void SetRain(float? level)
    {
        if (_weather != null) _weather.Preview = _weather.Preview with { RainLevel = level };
    }

    private void ShowHour(double hour)
    {
        _hour.SetValueNoSignal(hour);
        _hourText.Text = FormatHour(hour);
    }

    private static string FormatHour(double hour) => TimeSpan.FromHours(hour).ToString(@"hh\:mm", CultureInfo.InvariantCulture);

    /// <summary>Hands the values to the town in the tree, if any. A town that was away indoors gets them when it returns.</summary>
    internal void Apply()
    {
        if (GetTree().GetFirstNodeInGroup(TownEnvironment.GroupName) is TownEnvironment town) town.Tuning = Tuning;
    }

    private void ReadSliders()
    {
        foreach (var (slider, value) in _rows) value.Text = (slider.Value * 100).ToString("F0", CultureInfo.InvariantCulture) + " %";
        float Factor(int row) => (float)_rows[row].Slider.Value;
        Tuning = new LightTuning(Factor(0), Factor(1), Factor(2), Factor(3), Factor(4), Factor(5), Factor(6));
    }

    private static Button MakeButton(string text, Action pressed)
    {
        var button = new Button { Text = text, FocusMode = Control.FocusModeEnum.None };
        button.Pressed += pressed;
        return button;
    }
}
