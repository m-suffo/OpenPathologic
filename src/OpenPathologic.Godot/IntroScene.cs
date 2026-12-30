using Godot;
using static OpenPathologic.Godot.FilmStage;

namespace OpenPathologic.Godot;

/// <summary>What the original shows as <c>intro_danko.wmv</c> before the Bachelor's game, played live: Eva's house in the town, the rooms
/// of the people who talk about it, and the figures of the game. Times, cameras and lights are measured on the video; the poses are ours.
/// The town stays built, and one room at a time beside it, changed while the screen is black. Owns its own world. Not thread-safe.</summary>
internal sealed partial class IntroScene : Control
{
    /// <summary>The video that keeps the sound, and how long it lasts.</summary>
    internal const string Sound = "intro_danko.wmv";
    internal const double Seconds = 96.6;

    private enum Place { Town, Viktor, Alexandr, Georg, Eva, Nowhere }

    /// <summary>A light of one shot: a lamp, or a spot when it points somewhere. The video lights some arms and not the face over them.</summary>
    private sealed record Lamp(Vector3 At, Color Color, float Energy, float Range = 8, Vector3? To = null, float Angle = 30, float Fall = 0.6f,
        bool HasShadow = true, bool ReachesHeads = true, float Blur = 2.5f, bool ReachesSet = true, bool OnlyHeads = false, float Size = 0.03f, float Bias = 0.03f, bool ReachesBodies = true);

    /// <summary>One shot, until the next. It comes out of the dark (or cuts in, without <paramref name="EnterSeconds"/>) and goes back to
    /// it from <paramref name="LeaveAt"/>. The video moves the fence for some shots. <paramref name="OwnLamps"/> light a Bachelor of our own.</summary>
    private sealed record Shot(double Start, double EnterSeconds, double LeaveAt, Place Place, Eye[] Camera, Lamp[] Lamps, Color Ambient,
        Action<IntroScene, double>? Act = null, float Fov = 36, bool HasSmoke = false,
        Vector3 Fence = default, float FenceTurn = 0, Lamp[]? OwnLamps = null);

    private const double Never = double.MaxValue;
    private const int ShadowAtlasSize = 4096;

    private readonly string _directory;
    private readonly SubViewport _view = new() { OwnWorld3D = true, Msaa3D = Viewport.Msaa.Msaa4X, RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
    private readonly Camera3D _camera = new() { Near = 0.05f, Far = 400 };
    private readonly ColorRect _dark = new() { Color = Colors.Black, MouseFilter = MouseFilterEnum.Ignore };
    private readonly Node3D _lamps = new();
    private readonly Node3D _town;
    private readonly global::Godot.Environment _environment;
    private Node3D? _room;
    private Place _place;
    private int _shot = -1;

    internal IntroScene(string directory)
    {
        _directory = directory;
        MouseFilter = MouseFilterEnum.Ignore;
        _environment = new global::Godot.Environment
        {
            Sky = new Sky { SkyMaterial = SkyMaterial(directory) },
            AmbientLightSource = global::Godot.Environment.AmbientSource.Color,
            ReflectedLightSource = global::Godot.Environment.ReflectionSource.Disabled,
            // The haze that greys the house in the video.
            FogLightColor = new Color(0.36f, 0.23f, 0.22f),
            FogSkyAffect = 0
        };
        var frame = new SubViewportContainer { Stretch = true, MouseFilter = MouseFilterEnum.Ignore };
        foreach (Control each in new Control[] { this, frame, _dark }) each.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(frame);
        AddChild(_dark);
        frame.AddChild(_view);
        _view.PositionalShadowAtlasSize = ShadowAtlasSize;
        _view.AddChild(new WorldEnvironment { Environment = _environment });
        _view.AddChild(_camera);
        _view.AddChild(_lamps);
        _town = Town();
        _view.AddChild(_town);
    }

    /// <summary>How many shots the film has.</summary>
    internal static int ShotCount => Shots.Length;

    /// <summary>The index of the shot on screen, -1 in the dark before the first.</summary>
    internal int CurrentShot => _shot;

    /// <summary>Shows the film as it stands at a time from its start.</summary>
    internal void ShowAt(double seconds)
    {
        int index = Array.FindLastIndex(Shots, each => seconds >= each.Start);
        if (index < 0) return;
        Shot shot = Shots[index];
        if (index != _shot)
        {
            _shot = index;
            Enter(shot);
        }
        double end = index + 1 < Shots.Length ? Shots[index + 1].Start : Seconds;
        double entered = shot.EnterSeconds > 0 ? Part(seconds, shot.Start, shot.EnterSeconds) : 1;
        double left = shot.LeaveAt < end ? Part(seconds, shot.LeaveAt, end - shot.LeaveAt) : 0;
        _dark.Color = Colors.Black with { A = (float)Math.Max(1 - entered, left) };
        (_camera.Position, _camera.RotationDegrees) = At(shot.Camera, seconds);
        shot.Act?.Invoke(this, seconds);
    }

    // The set, the lights and the lens of a shot.
    private void Enter(Shot shot)
    {
        // A shot of the town already builds the room that follows it: it starts in the dark, and the room may come with a hard cut.
        Place place = Shots.Skip(_shot).First(each => each.Place != Place.Town).Place;
        if (_room == null || place != _place)
        {
            _room?.QueueFree();
            _room = Room(place);
            _view.AddChild(_room);
            _place = place;
        }
        bool isOutside = shot.Place == Place.Town;
        _town.Visible = isOutside;
        _room.Visible = !isOutside;
        // Nobody walks past his gate alone.
        _bachelor.Root.Visible = shot.Act != null;
        // It turns about the pillar next to the gate.
        var pillar = new Vector3(-141.7f, 0, -7.8f);
        _fence.Transform = new Transform3D(new Basis(Vector3.Up, Mathf.DegToRad(shot.FenceTurn)), pillar + shot.Fence) * new Transform3D(Basis.Identity, -pillar);
        _house.Visible = _tree.Visible = shot.HasSmoke;
        _environment.BackgroundMode = isOutside ? global::Godot.Environment.BGMode.Sky : global::Godot.Environment.BGMode.Color;
        _environment.BackgroundColor = Colors.Black;
        ((ShaderMaterial)_environment.Sky.SkyMaterial).SetShaderParameter("has_smoke", shot.HasSmoke);
        _environment.AmbientLightColor = shot.Ambient;
        _environment.FogEnabled = isOutside;
        _environment.FogDensity = shot.HasSmoke ? 0.008f : 0.0035f;
        _camera.Fov = shot.Fov;
        foreach (Node each in _lamps.GetChildren()) each.QueueFree();
        Lamp[] lamps = _bachelor.IsOurs && shot.OwnLamps != null ? shot.OwnLamps : shot.Lamps;
        // At the usual size the shadow of our Bachelor's collar falls on his chest in steps.
        _view.PositionalShadowAtlasSize = lamps == shot.OwnLamps ? 2 * ShadowAtlasSize : ShadowAtlasSize;
        foreach (Lamp lamp in lamps) _lamps.AddChild(Light(lamp));
    }

    private static Light3D Light(Lamp lamp)
    {
        Light3D light = lamp.To is { } to
            ? new SpotLight3D
            {
                SpotRange = lamp.Range,
                SpotAngle = lamp.Angle,
                SpotAngleAttenuation = 0.5f,
                SpotAttenuation = lamp.Fall,
                Transform = new Transform3D(Basis.LookingAt(to - lamp.At, Vector3.Up), lamp.At)
            }
            : new OmniLight3D { OmniRange = lamp.Range, OmniAttenuation = lamp.Fall, Position = lamp.At };
        light.LightColor = lamp.Color;
        light.LightEnergy = lamp.Energy;
        light.LightSpecular = 0;
        light.LightSize = lamp.Blur < 1 ? 0 : lamp.Size;
        light.ShadowEnabled = lamp.HasShadow;
        if (!lamp.ReachesHeads) light.LightCullMask &= ~FilmFigure.HeadLayer;
        if (!lamp.ReachesBodies) light.LightCullMask &= ~FilmFigure.BodyLayer;
        if (!lamp.ReachesSet) light.LightCullMask &= FilmFigure.HeadLayer | FilmFigure.BodyLayer;
        if (lamp.OnlyHeads) light.LightCullMask &= FilmFigure.HeadLayer;
        light.ShadowBias = lamp.Bias;
        light.ShadowNormalBias = lamp.Bias * 20;
        light.ShadowBlur = lamp.Blur;
        return light;
    }
}
