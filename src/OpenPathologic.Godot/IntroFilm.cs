using Godot;
using OpenPathologic.Runtime;

namespace OpenPathologic.Godot;

/// <summary>The introduction between the choice of the character and the game, with the sound of its video. The Bachelor's is played
/// live (<see cref="IntroScene"/>). The Haruspex's is not staged yet: over the sound of <c>intro_burah.wmv</c> the dark screen only has
/// his name, which is ours. Any key or click skips it. Not thread-safe.</summary>
internal sealed partial class IntroFilm : CanvasLayer
{
    private readonly AudioStreamPlayer? _sound;
    private double _seconds;
    // Ours: how long the name stays when the video gives no sound.
    private const double SilentSeconds = 20;
    private readonly double _length;

    internal IntroFilm(string directory, Protagonist hero)
    {
        // Over the main menu.
        Layer = 31;
        if (hero == Protagonist.Bachelor) AddChild(Scene = new IntroScene(directory));
        else AddChild(Card(new PlayerArt(directory), hero));
        _length = Scene != null ? IntroScene.Seconds : SilentSeconds;
        if (WindowsAudio.Load(Path.Combine(directory, "Video", $"intro_{hero.Key}.wmv")) is not { } sound) return;
        if (Scene == null) _length = sound.GetLength();
        _sound = new AudioStreamPlayer { Stream = sound, Bus = GameSettings.MusicBus, Autoplay = true };
        AddChild(_sound);
    }

    /// <summary>Raised once, when the film ends or is skipped.</summary>
    internal event Action? Finished;

    /// <summary>What the film shows, or null when it is only his name.</summary>
    internal IntroScene? Scene { get; }

    /// <summary>Whether it is over.</summary>
    internal bool IsOver { get; private set; }

    /// <summary>Whether the video gave its sound.</summary>
    internal bool HasSound => _sound != null;

    public override void _Ready() => Input.MouseMode = Input.MouseModeEnum.Hidden;

    public override void _Process(double delta) => Tick(delta);

    /// <summary>One frame of real time.</summary>
    internal void Tick(double seconds)
    {
        if (IsOver) return;
        _seconds += seconds;
        if (_seconds >= _length) Leave();
        else Scene?.ShowAt(_seconds);
    }

    /// <summary>Ends the film, as a key does.</summary>
    internal void Leave()
    {
        if (IsOver) return;
        IsOver = true;
        _sound?.Stop();
        Finished?.Invoke();
    }

    // ui.txt 205 or 208, the name MainMenu shows.
    private static ColorRect Card(PlayerArt art, Protagonist hero)
    {
        var black = new ColorRect { Color = Colors.Black };
        black.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        var text = new Label
        {
            Text = art.Strings.GetValueOrDefault(hero == Protagonist.Klara ? 208 : 205, ""),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Modulate = new Color(1, 1, 1, 0.7f)
        };
        text.AddThemeFontSizeOverride("font_size", 20);
        text.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        black.AddChild(text);
        return black;
    }

    public override void _Input(InputEvent @event)
    {
        if (IsOver) return;
        GetViewport().SetInputAsHandled();
        if (@event is InputEventKey { Pressed: true, Echo: false } or InputEventMouseButton { Pressed: true } or InputEventAction { Pressed: true }) Leave();
    }
}
