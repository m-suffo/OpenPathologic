using Godot;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Formats.Vfs;

namespace OpenPathologic.Godot;

/// <summary>The theatre between "New game" and the choice of the character (ENG-68), as <c>world_intro.xml</c> starts it: the player walks in
/// <c>intro_theater.isc</c> while the three characters play their own recorded movement and the talk sounds, the lamps go out after it
/// (<c>world_intro.bin</c>), and the door leaves (<c>intro_exit.bin</c>). It has its own world, apart from any running game. Escape
/// skips it, which is ours. Not thread-safe.</summary>
internal sealed partial class IntroHall : CanvasLayer
{
    /// <summary>Seconds of the talk, after which the lamps go out (the Sleep of <c>world_intro.bin</c>).</summary>
    internal const double TalkSeconds = 188;

    private const string ScenePath = "intro_theater.isc", ExitDoor = "iintro_theater@door1", Talk = "intro.ogg";
    // The lamp that stays: the others have intro_light.bin.
    private const string DoorLamp = "intro_theater_light_door";
    // The hall is darker while they talk. Ours: how much is left of its lamps, and which ones stay whole, the two white
    // ones hanging over the three. The room's own ambient light is too weak to matter.
    private const float HallLight = 0.35f, StageLampHeight = -2;
    // Hypothesis from intro_light.bin: the color loses this part of itself each second.
    private const double FadePerSecond = 0.9;
    // As far as the use key reaches in the game.
    private const float ReachMeters = 1.8f;
    // The face clips have a key 30 times a second. Moving the three heads takes 1.3 ms, so it is not done more often.
    private const int FaceKeysPerSecond = 30;
    private const float SameLampMeters = 0.001f;
    // Ours (2026-12-26): two of the records stop in the middle of a step. Each of the two finishes it as he stood at
    // this time of his record. Klara ends sitting on the edge of the stage.
    private static readonly double?[] StandsAt = [184, 108, null];
    private const double SettleSeconds = 0.7;
    private static readonly string[] Speakers = ["cs_intro_danko", "cs_intro_burah", "cs_intro_klara"];

    private readonly string _directory;
    private readonly SubViewport _view = new() { OwnWorld3D = true, Msaa3D = Viewport.Msaa.Msaa4X, PositionalShadowAtlasSize = 4096 };
    private readonly Node3D _hall = new();
    private readonly List<AnimationPlayer> _figures = [];
    private readonly List<HeadFace> _faces = [];
    private readonly Dictionary<AnimationPlayer, (Transform3D[] From, Transform3D[] To, Vector3[] Joints)> _settling = [];
    private readonly List<(OmniLight3D Light, float Energy)> _lamps = [];
    private readonly (IReadOnlyList<ScenePoint> Points, Aabb Bounds) _room;
    private readonly AudioStreamPlayer? _talk;
    private FootSteps? _steps;
    private Vector3 _eyes;
    private bool _useRequested;
    private double _seconds;
    private long _faceKey = -1;

    internal IntroHall(string directory)
    {
        _directory = directory;
        // Over the main menu.
        Layer = 31;
        var screen = new SubViewportContainer { Stretch = true, MouseFilter = Control.MouseFilterEnum.Ignore };
        screen.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        AddChild(screen);
        screen.AddChild(_view);
        _view.AddChild(_hall);
        _room = RoomBuilder.Build(_hall, directory, ScenePath);
        foreach (string name in Speakers)
        {
            // The record of each one holds its way through the hall, so the place given here is not used.
            MeshInstance3D figure = RoomCharacter.Build(directory, name, System.Numerics.Vector3.Zero, System.Numerics.Vector3.UnitZ, name + ".xml")
                ?? throw new InvalidOperationException($"No figure for {name}.");
            _hall.AddChild(figure);
            _figures.Add(CharacterAnimation.Player(figure) ?? throw new InvalidOperationException($"No movement for {name}."));
            _faces.Add(HeadFace.Of(figure) ?? throw new InvalidOperationException($"No head for {name}."));
        }
        // Ours: his clip holds the head at 46 degrees near second 60, and our neck looks wrung there.
        _faces[Array.IndexOf(Speakers, "cs_intro_burah")].EasesTurn = true;
        FilmStage.Sharpen(_hall);
        FindLamps();
        // The door is a usable object without hinges: its picture stands before its body.
        StaticBody3D door = _hall.GetChildren().OfType<StaticBody3D>().Single(body => body.HasMeta(RoomBuilder.ActorMeta) && body.GetMeta(RoomBuilder.ActorMeta).AsString() == ExitDoor);
        Exit = _hall.GetChild<MeshInstance3D>(door.GetIndex() - 1).GetAabb();
        using SoundBank bank = SoundBank.Open(directory);
        if (!bank.HasFile(Talk)) return;
        long budget = 32 * 1024 * 1024;
        _talk = new AudioStreamPlayer { Stream = bank.LoadFile(Talk, ref budget), Bus = GameSettings.VoiceBus, Autoplay = true };
        AddChild(_talk);
    }

    /// <summary>Raised once, when the player leaves by the door or skips.</summary>
    internal event Action? Finished;

    /// <summary>Where the door is that leads to the choice of the character.</summary>
    internal Aabb Exit { get; }

    /// <summary>The player, once the hall has a floor to stand on.</summary>
    internal RoomPlayer? Player { get; private set; }

    /// <summary>Whether it is over.</summary>
    internal bool IsOver { get; private set; }

    /// <summary>Whether the talk can be heard.</summary>
    internal bool HasSound => _talk != null;

    /// <summary>The movement of the three characters.</summary>
    internal IReadOnlyList<AnimationPlayer> Figures => _figures;

    /// <summary>Their faces, whose clips only turn the heads. <see cref="IntroTalk"/> moves the lips.</summary>
    internal IReadOnlyList<HeadFace> Faces => _faces;

    /// <summary>How strong each of those lamps is now.</summary>
    internal IEnumerable<float> LampEnergies => _lamps.Select(lamp => lamp.Light.LightEnergy);

    /// <summary>How many lamps go out after the talk, and how many of them are still lit.</summary>
    internal (int Count, int LitCount) Lamps => (_lamps.Count, _lamps.Count(lamp => lamp.Light.Visible));

    public override async void _Ready()
    {
        // Started here and moved by ShowAt: these records do not advance on their own.
        foreach (AnimationPlayer figure in _figures) CharacterAnimation.Play(figure, CharacterAnimation.Group, CharacterAnimation.Record);
        ShowAt(0);
        GameSettings? settings = GameSettings.Of(GetTree());
        if (settings != null && _hall.GetChildren().OfType<WorldEnvironment>().FirstOrDefault()?.Environment is { } air) settings.Fit(air);
        // The floor answers only once the physics has seen it.
        await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
        await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
        if (IsOver) return;
        Player = RoomPlayer.Spawn(_hall, _room.Points, _room.Bounds);
        Camera3D eyes = Player.GetChildren().OfType<Camera3D>().Single();
        if (settings != null) eyes.Fov = settings.Values.VerticalFov;
        _eyes = eyes.Position;
        _steps = new FootSteps(_directory);
        _hall.AddChild(_steps);
        Player.EnableControls();
    }

    // Rays are cast between physics steps, as everywhere else.
    public override void _PhysicsProcess(double delta)
    {
        if (!_useRequested) return;
        _useRequested = false;
        TryUse();
    }

    public override void _Process(double delta) => Tick(delta);

    /// <summary>One frame of real time.</summary>
    internal void Tick(double seconds)
    {
        if (IsOver) return;
        _seconds += seconds;
        ShowAt(_seconds);
        if (Player == null || _steps == null) return;
        Camera3D eyes = Player.GetChildren().OfType<Camera3D>().Single();
        eyes.Position = _eyes + _steps.Tick(seconds, Player, KeyMap.IsHeld(KeyMap.Sneak), isOutdoors: false) with { Z = 0 };
    }

    /// <summary>Uses what the player looks at. Only the door answers.</summary>
    internal bool TryUse()
    {
        if (IsOver || _view.GetCamera3D() is not { } eyes) return false;
        using var ray = PhysicsRayQueryParameters3D.Create(eyes.GlobalPosition, eyes.GlobalPosition - eyes.GlobalBasis.Z * ReachMeters, RoomGeometry.SolidLayers);
        using var hit = eyes.GetWorld3D().DirectSpaceState.IntersectRay(ray);
        if (hit.Count == 0 || hit["collider"].AsGodotObject() is not Node body || !body.HasMeta(RoomBuilder.ActorMeta) ||
            body.GetMeta(RoomBuilder.ActorMeta).AsString() != ExitDoor) return false;
        Leave();
        return true;
    }

    /// <summary>Ends it, as the door does.</summary>
    internal void Leave()
    {
        if (IsOver) return;
        IsOver = true;
        _talk?.Stop();
        Finished?.Invoke();
    }

    public override void _Input(InputEvent @event)
    {
        if (IsOver) return;
        GetViewport().SetInputAsHandled();
        _useRequested |= KeyMap.IsPressed(@event, KeyMap.Use);
        // Only Escape, or the door: any other key would lose the scene by accident.
        if (@event is InputEventKey { PhysicalKeycode: Key.Escape, Pressed: true, Echo: false }) Leave();
        else _view.PushInput(@event);
    }

    private void ShowAt(double seconds)
    {
        for (int i = 0; i < _figures.Count; i++)
        {
            double end = _figures[i].GetAnimation(CharacterAnimation.Record).Length;
            _figures[i].Seek(Math.Min(seconds, end), update: true);
            if (seconds > end && StandsAt[i] is { } stands) Settle(_figures[i], end, stands, Math.Min((seconds - end) / SettleSeconds, 1));
        }
        long key = (long)(seconds * FaceKeysPerSecond);
        if (key != _faceKey)
            for (int i = 0; i < _faces.Count; i++)
            {
                IntroTalk.Voice voice = IntroTalk.Voices[i];
                if (voice.At(seconds) is { } lips) _faces[i].ShowClip(seconds, voice.Line, lips);
                else _faces[i].ShowClip(seconds);
            }
        _faceKey = key;
        float left = (float)Math.Clamp(1 - (seconds - TalkSeconds) * FadePerSecond, 0, 1);
        foreach ((OmniLight3D light, float energy) in _lamps) (light.LightEnergy, light.Visible) = (energy * left, left > 0);
    }

    // Goes from the last pose of the record to the one of another time, brought to where the figure is and turned as it is.
    private void Settle(AnimationPlayer figure, double end, double stands, double part)
    {
        var body = figure.GetParent<MeshInstance3D>();
        var rig = body.GetNode<Skeleton3D>("Rig");
        if (!_settling.TryGetValue(figure, out var poses))
        {
            Transform3D[] from = Poses();
            figure.Seek(stands, update: true);
            Transform3D[] to = Poses();
            figure.Seek(end, update: true);
            // The poses of these records move the mesh from where it was modelled, so its middle tells the place.
            Vector3 middle = body.Mesh.GetAabb().GetCenter(), here = from[0] * middle, there = to[0] * middle;
            Vector3 faces = (from[0].Basis * Vector3.Back).Slide(Vector3.Up), faced = (to[0].Basis * Vector3.Back).Slide(Vector3.Up);
            var turn = new Basis(Vector3.Up, faced.SignedAngleTo(faces, Vector3.Up));
            to[0] = new Transform3D(turn, here with { Y = 0 } - turn * (there with { Y = 0 })) * to[0];
            _settling[figure] = poses = (from, to, Joints(middle));
        }
        float eased = Mathf.SmoothStep(0, 1, (float)part);
        for (int bone = 0; bone < poses.From.Length; bone++)
        {
            Transform3D from = poses.From[bone], to = poses.To[bone];
            Vector3 joint = poses.Joints[bone];
            Basis turned = from.Basis.Orthonormalized().Slerp(to.Basis.Orthonormalized(), eased);
            rig.SetBonePose(bone, new Transform3D(turned, (from * joint).Lerp(to * joint, eased) - turned * joint));
        }

        Transform3D[] Poses() => [.. Enumerable.Range(0, rig.GetBoneCount()).Select(rig.GetBonePose)];

        // These meshes have no joint frames, but a joint is the one point its bone never moves: the least squares over the record. Without
        // it a limb that turns far would stretch on its way. The root has none and goes by the middle of the body.
        Vector3[] Joints(Vector3 middle)
        {
            var sum = new (Vector3 X, Vector3 Y, Vector3 Z, Vector3 Right)[rig.GetBoneCount()];
            for (double time = 0; time < end; time += end / 40)
            {
                figure.Seek(time, update: true);
                for (int bone = 0; bone < sum.Length; bone++)
                {
                    Transform3D pose = rig.GetBonePose(bone);
                    Basis moved = new(pose.Basis.X - Vector3.Right, pose.Basis.Y - Vector3.Up, pose.Basis.Z - Vector3.Back);
                    Basis square = moved.Transposed() * moved;
                    sum[bone].X += square.X;
                    sum[bone].Y += square.Y;
                    sum[bone].Z += square.Z;
                    sum[bone].Right -= moved.Transposed() * pose.Origin;
                }
            }
            figure.Seek(end, update: true);
            const float least = 1e-4f; // Keeps a bone that hardly turns solvable.
            return [.. sum.Select((s, bone) => rig.GetBoneParent(bone) < 0 ? middle :
                new Basis(s.X + Vector3.Right * least, s.Y + Vector3.Up * least, s.Z + Vector3.Back * least).Inverse() * s.Right)];
        }
    }

    // The room's lights have no names: they are told apart by their places.
    private void FindLamps()
    {
        using var scenes = VfsArchive.Open(Path.Combine(_directory, "Scenes.vfs"), useCp1251: true);
        using var actors = VfsArchive.Open(Path.Combine(_directory, "Actors.vfs"), useCp1251: true);
        Vector3[] places = [.. new SceneReader(scenes, actors).Read(ScenePath).Actors.Where(actor => actor.Actor.Light != null && actor.Name != DoorLamp)
            .SelectMany(actor => actor.Actor.LightPositions).Select(RoomGeometry.PositionMeters)];
        foreach (OmniLight3D light in _hall.GetChildren().OfType<OmniLight3D>())
            if (places.Any(place => place.DistanceTo(light.Position) < SameLampMeters)) _lamps.Add((light, light.LightEnergy * (IsOverStage(light) ? 1 : HallLight)));

        static bool IsOverStage(OmniLight3D light) => light.Position.Y > StageLampHeight && light.LightColor is { R: > 0, B: > 0 };
    }
}
