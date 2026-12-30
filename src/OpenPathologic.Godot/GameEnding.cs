using System.Xml.Linq;
using Godot;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Motion;

namespace OpenPathologic.Godot;

/// <summary>What stands between the end of a game and the main menu: the player's fall (<c>play_death_danko.bin</c>: the camera path
/// <c>danko_death.mot</c> from the player's eyes, a light blur, darkness after a second and a half), or the picture of a day whose
/// main quest was not done (<c>gameover_fail.xml</c>). After the fall comes the scene of the masks, which the original keeps as
/// <c>death.wmv</c> (<see cref="DeathScene"/>), and before the picture the longer one of <c>death_fail.wmv</c>; a key skips either.
/// The end of the demo (<see cref="DemoEnd"/>), a text on black, is ours.
/// Not thread-safe.</summary>
internal sealed partial class GameEnding : CanvasLayer
{
    // play_death_danko.bin: ModBlurLevel(0.15), Sleep(1.5), then the darkening.
    private const float Blur = 0.15f;
    private const double DarkAfter = 1.5, DarkSeconds = 1.2;
    // Ours: how long the player's own pitch takes to give way to the path, the least height of the eye above the feet, and the time
    // the picture stays before a key counts.
    private const double PitchSeconds = 0.4, PictureSeconds = 1;
    private const float FloorMargin = 0.18f;
    // Ours too: how long the game takes to go dark at the end of the demo, and when its text gives way to the menu by itself.
    private const double ClosingFadeSeconds = 1.5, ClosingSeconds = 20;

    private readonly PlayerArt _art;
    private readonly ColorRect _haze = new() { MouseFilter = Control.MouseFilterEnum.Ignore };
    private readonly ShaderMaterial _shade = new()
    {
        Shader = new Shader
        {
            Code = """
                shader_type canvas_item;
                uniform sampler2D frame : hint_screen_texture, filter_linear, repeat_disable;
                uniform float blur;
                uniform float dark;
                void fragment() {
                    vec3 sum = vec3(0.0);
                    for (int x = -2; x <= 2; x++)
                        for (int y = -2; y <= 2; y++)
                            sum += texture(frame, SCREEN_UV + vec2(float(x), float(y)) * blur * 0.012 * vec2(SCREEN_PIXEL_SIZE.x / SCREEN_PIXEL_SIZE.y, 1.0)).rgb;
                    COLOR = vec4(sum / 25.0 * (1.0 - dark), 1.0);
                }
                """
        }
    };
    private readonly ColorRect _black = new() { Color = Colors.Black, MouseFilter = Control.MouseFilterEnum.Stop, Visible = false };
    private readonly TextureRect _picture = new()
    {
        ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
        StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
        MouseFilter = Control.MouseFilterEnum.Ignore
    };
    private readonly Label _closing = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        MouseFilter = Control.MouseFilterEnum.Ignore,
        Visible = false
    };
    private CameraMotion? _motion;
    private Camera3D? _camera;
    private Vector3 _eye;
    private Basis _yaw, _look;
    private float _floor;
    private double _seconds;
    private AudioStreamPlayer? _music;
    private DeathScene? _masks;

    internal GameEnding(PlayerArt art)
    {
        _art = art;
        Layer = 29;
        Visible = false;
        _haze.Material = _shade;
        foreach (Control each in new Control[] { _haze, _black }) each.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _picture.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        AddChild(_haze);
        AddChild(_black);
        _black.AddChild(_picture);
        _closing.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        AddChild(_closing);
    }

    /// <summary>Raised once when the ending is over and the menu follows.</summary>
    internal event Action? Finished;

    /// <summary>Whether an ending is on screen.</summary>
    internal bool IsPlaying { get; private set; }

    /// <summary>Whether it is the end of a failed day.</summary>
    internal bool IsFailure { get; private set; }

    /// <summary>The text of the end of the demo while it shows, or empty.</summary>
    internal string ClosingText => _closing.Visible ? _closing.Text : "";

    /// <summary>The scene of the masks while it plays, or null.</summary>
    internal DeathScene? Masks => _masks;

    /// <summary>Darkness of the fall, 0 to 1.</summary>
    internal float Darkness { get; private set; }

    /// <summary>The eye of the fall, or null.</summary>
    internal Camera3D? Camera => _camera;

    /// <summary>Lets the player fall from where the eyes are.</summary>
    internal void Fall(Camera3D eyes, float floorMeters)
    {
        string path = Path.Combine(_art.Directory, "Video", "danko_death.mot");
        if (!Formats.Vfs.ResourceLog.FileExists(_art.Directory, "Video/danko_death.mot")) { Begin(); End(); return; }
        if (new FileInfo(path).Length > CameraMotion.MaxSize) throw new UnsupportedFormatException("Camera motion is too large.");
        _motion = CameraMotion.Parse(File.ReadAllBytes(path));
        _eye = eyes.GlobalPosition;
        _look = eyes.GlobalBasis.Orthonormalized();
        Vector3 forward = (-_look.Z).Slide(Vector3.Up);
        _yaw = forward.IsZeroApprox() ? _look : Basis.LookingAt(forward, Vector3.Up);
        _floor = floorMeters;
        // Beside the player and not under them: their processing stops, and a new game frees the whole scene.
        _camera = new Camera3D { Fov = eyes.Fov, Near = eyes.Near, Far = eyes.Far, Environment = eyes.Environment, Attributes = eyes.Attributes, CullMask = eyes.CullMask };
        AddChild(_camera);
        IsFailure = false;
        _black.Visible = false;
        _shade.SetShaderParameter("blur", Blur);
        Begin();
        Pose();
        _camera.MakeCurrent();
    }

    /// <summary>Shows the end of a day whose main quest was left undone: the scene of the masks and the picture.</summary>
    internal void Fail()
    {
        IsFailure = true;
        _black.Visible = true;
        Begin();
        ShowMasks(DeathScene.Failure);
    }

    /// <summary>Goes dark over the running game and shows a text, until a key or its time.</summary>
    internal void Close(string text)
    {
        _closing.Text = text;
        _closing.AddThemeFontSizeOverride("font_size", Math.Max(1, (int)(GetViewport().GetVisibleRect().Size.Y / 36)));
        _closing.Visible = _black.Visible = true;
        _haze.Visible = false;
        Begin();
        Darken();
    }

    private void Darken()
    {
        Darkness = (float)Math.Clamp(_seconds / ClosingFadeSeconds, 0, 1);
        _black.Color = Colors.Black with { A = Darkness };
        _closing.Modulate = Colors.White with { A = (float)Math.Clamp(_seconds - ClosingFadeSeconds, 0, 1) };
    }

    // The picture stays with the menu's music until a key or a click.
    private void ShowPicture()
    {
        Clear();
        _seconds = 0;
        XElement form = _art.Form("gameover_fail.xml");
        if (form.Element("image") is { } image) _picture.Texture = _art.Slice(image);
        const string music = "mainmenu.ogg";
        using SoundBank bank = SoundBank.Open(_art.Directory);
        if (!bank.HasFile(music)) return;
        long budget = 32 * 1024 * 1024;
        AudioStreamOggVorbis stream = bank.LoadFile(music, ref budget);
        stream.Loop = true;
        _music = new AudioStreamPlayer { Stream = stream, Bus = GameSettings.MusicBus };
        AddChild(_music);
        _music.Play();
    }

    /// <summary>One frame of real time.</summary>
    internal void Tick(double seconds)
    {
        if (!IsPlaying) return;
        _seconds += seconds;
        if (_closing.Visible)
        {
            if (_seconds >= ClosingSeconds) End();
            else Darken();
            return;
        }
        if (_masks != null)
        {
            if (_seconds >= _masks.Seconds) Next();
            else _masks.ShowAt(_seconds);
            return;
        }
        if (_motion == null || _camera == null) return;
        Pose();
        Darkness = (float)Math.Clamp((_seconds - DarkAfter) / DarkSeconds, 0, 1);
        _shade.SetShaderParameter("dark", Darkness);
        if (_seconds >= _motion.Keys[^1].TimeSeconds) ShowMasks(DeathScene.Death);
    }

    /// <summary>Leaves the scene of the masks, the picture of the failed day or the end of the demo, as a key does. Returns false while it is too early.</summary>
    internal bool Leave()
    {
        if ((!IsFailure && _masks == null && !_closing.Visible) || _seconds < PictureSeconds + (_closing.Visible ? ClosingFadeSeconds : 0)) return false;
        Next();
        return true;
    }

    public override void _Input(InputEvent @event)
    {
        if (!IsPlaying) return;
        GetViewport().SetInputAsHandled();
        if (@event is InputEventKey { Pressed: true, Echo: false } or InputEventMouseButton { Pressed: true } or InputEventAction { Pressed: true }) Leave();
    }

    // Built while the screen is dark. The sound is the video's own.
    private void ShowMasks(DeathScene.Film film)
    {
        _masks = new DeathScene(_art.Directory, film);
        AddChild(_masks);
        _haze.Visible = false;
        _seconds = 0;
        if (WindowsAudio.Load(Path.Combine(_art.Directory, "Video", film.Sound)) is not { } sound) return;
        _music = new AudioStreamPlayer { Stream = sound, Bus = GameSettings.MusicBus };
        AddChild(_music);
        _music.Play();
    }

    private void Begin()
    {
        _seconds = 0;
        Darkness = 0;
        _shade.SetShaderParameter("dark", 0f);
        IsPlaying = true;
        Visible = true;
    }

    // The last frame stays behind the menu's picture.
    private void End()
    {
        IsPlaying = false;
        IsFailure = false;
        Finished?.Invoke();
        Visible = false;
        Clear();
    }

    // What follows the scene of the masks or the picture.
    private void Next()
    {
        if (IsFailure && _masks != null) ShowPicture();
        else End();
    }

    private void Clear()
    {
        _music?.QueueFree();
        _music = null;
        _masks?.QueueFree();
        _masks = null;
        _haze.Visible = true;
        _closing.Visible = false;
    }

    // Keys are relative to the eyes: offsets in scene units, Z reflected, and the rotation as Cutscene reads it.
    private void Pose()
    {
        IReadOnlyList<CameraKey> keys = _motion!.Keys;
        int next = 1;
        while (next < keys.Count - 1 && keys[next].TimeSeconds < _seconds) next++;
        CameraKey a = keys[next - 1], b = keys[next];
        float part = (float)Math.Clamp((_seconds - a.TimeSeconds) / (b.TimeSeconds - a.TimeSeconds), 0, 1);
        var turn = System.Numerics.Quaternion.Slerp(a.Rotation, b.Rotation, part);
        Vector3 offset = RoomGeometry.PositionMeters(System.Numerics.Vector3.Lerp(a.Position, b.Position, part));
        Basis from = _look.Slerp(_yaw, (float)Math.Clamp(_seconds / PitchSeconds, 0, 1));
        Vector3 at = _eye + _yaw * offset;
        at.Y = Math.Max(at.Y, Math.Min(_eye.Y, _floor + FloorMargin));
        _camera!.GlobalTransform = new Transform3D(from * new Basis(new Quaternion(turn.X, turn.Y, turn.Z, turn.W).Normalized()), at);
    }
}
