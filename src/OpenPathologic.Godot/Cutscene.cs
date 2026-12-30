using Godot;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Motion;
using OpenPathologic.Runtime;

namespace OpenPathologic.Godot;

// One host-side playback. The player keeps its own camera and pose throughout.
internal sealed class Cutscene
{
    private static readonly string[] Known = ["cs_d1q01.mot", "cs_b1q01.mot", "cs_b1q02.mot", "cs_k1q01.mot",
        .. Protagonist.All.SelectMany(hero => Enumerable.Range(1, 11).Select(night => $"cs_mask_{hero.Key}{night}.mot"))];
    // Ours (2026-12-26): the first two shots of the Bachelor's first night stand so close that the model looks stiff.
    // Until the second cut the camera steps back.
    private const string CloseMotion = "cs_mask_danko1.mot";
    private const float StepBackMeters = 0.5f, CutMeters = 0.3f;
    private const int CloseShots = 2;
    private readonly RoomPlayer _player;
    private readonly Camera3D _previous;
    private readonly bool _walk;
    private readonly bool _look;
    private readonly CanvasLayer _tint;
    private readonly List<AnimationPlayer> _models = [];
    private double _seconds;
    private int _index;
    private readonly int _closeUntil;
    private string? _skip;

    internal double Seconds => _seconds;
    internal CameraMotion Motion { get; }
    internal Camera3D Camera { get; }

    internal Cutscene(Node3D parent, RoomPlayer player, string directory, QuestWorld quests)
    {
        // Only these loose files are established. Never use a script string as a filesystem path.
        string name = Known.FirstOrDefault(known => known == quests.CameraMotion)
            ?? throw new UnsupportedFormatException("Unsupported camera motion.");
        Formats.Vfs.ResourceLog.FileExists(directory, $"Video/{name}");
        using var file = File.OpenRead(Path.Combine(directory, "Video", name));
        if (file.Length > CameraMotion.MaxSize) throw new UnsupportedFormatException("Camera motion is too large.");
        var bytes = new byte[file.Length];
        file.ReadExactly(bytes);
        Motion = CameraMotion.Parse(bytes);
        if (name == CloseMotion)
            for (int cuts = 0; cuts < CloseShots && _closeUntil + 1 < Motion.Keys.Count;)
                if (RoomGeometry.PositionMeters(Motion.Keys[++_closeUntil].Position)
                    .DistanceTo(RoomGeometry.PositionMeters(Motion.Keys[_closeUntil - 1].Position)) > CutMeters) cuts++;

        _player = player;
        _previous = player.GetViewport().GetCamera3D();
        _walk = player.IsPhysicsProcessing();
        _look = player.IsProcessingUnhandledInput();
        _tint = Tint(quests.Sepia);
        Camera = new Camera3D { Fov = _previous.Fov, Far = _previous.Far };
        parent.AddChild(Camera);
        parent.AddChild(_tint);
        if (parent is QuestActors shown)
        {
            foreach ((int handle, Node3D node) in shown.Nodes)
                if (quests.Get(handle) is { IsAnimationRequested: true } actor &&
                    QuestActors.PlayRecord(node, actor) &&
                    node.GetNodeOrNull<AnimationPlayer>("Model/Playback") is { } playback)
                    _models.Add(playback);
        }
        ApplyKey();
        foreach (AnimationPlayer model in _models)
        {
            // The skin is placed in town space by its root bone; the locator follows the old root offset.
            var rig = model.GetNode<Skeleton3D>("../Rig");
            Vector3 root = rig.GlobalTransform * rig.GetBoneGlobalPose(0).Origin;
            Vector3 locator = model.GetParent().GetParent<Node3D>().GlobalPosition;
            GD.Print($"cutscene_model bones={rig.GetBoneCount()} root_to_locator_xz_m={new Vector2(root.X - locator.X, root.Z - locator.Z).Length():F3}");
        }
        player.SetPhysicsProcess(false);
        player.SetProcessUnhandledInput(false);
        Camera.MakeCurrent();
        GD.Print($"cutscene_start keys={Motion.Keys.Count} seconds={Motion.Keys[^1].TimeSeconds:F3} sepia={quests.Sepia}");
    }

    internal void Skip() => _skip = "space";

    internal bool Advance(double delta, QuestWorld quests)
    {
        // Leave the final pose on screen for one tick before handing back the camera.
        if (_index == Motion.Keys.Count - 1)
        {
            try
            {
                if (!quests.FinishCamera(_skip) || quests.CameraMotion != null)
                    throw new InvalidOperationException("Camera wait did not switch back to normal.");
            }
            finally
            {
                _previous.MakeCurrent();
                _player.SetPhysicsProcess(_walk);
                _player.SetProcessUnhandledInput(_look);
                _tint.Visible = false;
                _tint.QueueFree();
                Camera.QueueFree();
            }
            return true;
        }
        _seconds = _skip == null ? _seconds + delta : Motion.Keys[^1].TimeSeconds;
        // Hold each sampled pose. Interpolating between adjacent keys would sweep through five shot cuts.
        while (_index + 1 < Motion.Keys.Count && Motion.Keys[_index + 1].TimeSeconds <= _seconds) _index++;
        ApplyKey();
        return false;
    }

    private void ApplyKey()
    {
        foreach (AnimationPlayer model in _models) model.Seek(_seconds, update: true);
        CameraKey key = Motion.Keys[_index];
        System.Numerics.Quaternion q = key.Rotation;
        // After reflecting position Z, the stored XYZW already aims Godot's -Z at the two figures.
        Camera.GlobalTransform = new Transform3D(new Basis(new Quaternion(q.X, q.Y, q.Z, q.W)),
            RoomGeometry.PositionMeters(key.Position));
        if (_index < _closeUntil) Camera.TranslateObjectLocal(Vector3.Back * StepBackMeters);
    }

    private static CanvasLayer Tint((float First, float Second) sepia)
    {
        // Provisional mix and letterbox from Classic HD capture 13. The script supplies both scalar values.
        var shader = new Shader
        {
            Code = """
                shader_type canvas_item;
                uniform sampler2D frame : hint_screen_texture, filter_nearest, repeat_disable;
                uniform float strength;
                uniform float green;
                void fragment() {
                    vec3 c = texture(frame, SCREEN_UV).rgb;
                    float luma = dot(c, vec3(0.299, 0.587, 0.114));
                    vec3 warm = luma * vec3(1.12, green, 0.58);
                    vec3 color = mix(c, warm, strength);
                    COLOR = vec4(abs(SCREEN_UV.y - 0.5) > 0.35 ? vec3(0.0) : color, 1.0);
                }
                """
        };
        var material = new ShaderMaterial { Shader = shader };
        material.SetShaderParameter("strength", sepia.First);
        material.SetShaderParameter("green", sepia.Second);
        var rect = new ColorRect { Material = material, MouseFilter = Control.MouseFilterEnum.Ignore };
        rect.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        var layer = new CanvasLayer { Layer = 90 };
        layer.AddChild(rect);
        return layer;
    }
}
