using Godot;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Scenes;

namespace OpenPathologic.Godot;

internal sealed partial class RoomDoor : AnimatableBody3D
{
    // Extras supplies a lock flag but no speed or initial angle. Start at the stored pose.
    private const float SpeedRadiansPerSecond = Mathf.Pi;
    private Transform3D _closed;
    private Vector3 _pivot;
    private Vector3 _axis;
    private Aabb _localBounds;
    private float _firstAngleRadians;
    private float _secondAngleRadians;
    private bool _isLocked;
    private float _angleRadians;
    private float _targetRadians;

    internal Aabb Bounds => Transform * _localBounds;

    /// <summary>Declared actor name, used to bind the door's script.</summary>
    internal string ActorName { get; private set; } = string.Empty;

    /// <summary>ENG-33 D1-D: the door's handler 0. When set, use runs the script instead of the built-in swing.</summary>
    internal Func<Vector3, bool>? Use { get; set; }

    internal static RoomDoor Add(Node3D parent, Mesh mesh, SceneActorDeclaration declaration)
    {
        SceneActor actor = declaration.Actor;
        SceneDoor door = actor.Door!;
        Transform3D closed = RoomGeometry.DoorTransform(actor.DoorTransform!.Value);
        Vector3 axis = RoomGeometry.ConvertVector(door.HingeAxis).Normalized();
        // Keep the physics body rigid. Some leaves have an independent scale along local Z.
        Basis basis = closed.Basis;
        var scale = new Vector3(basis.X.Length(), basis.Y.Length(), basis.Z.Length());
        closed.Basis = new Basis(basis.X.Normalized(), basis.Y.Normalized(), basis.Z.Normalized());
        Aabb local = mesh.GetAabb();
        var box = new Aabb(local.Position * scale, local.Size * scale);
        if (!axis.IsNormalized() || !box.IsFinite() || !Mathf.IsEqualApprox(closed.Basis.Determinant(), 1) ||
            !(closed.Basis.Transposed() * closed.Basis).IsEqualApprox(Basis.Identity) ||
            !box.HasVolume())
            throw new UnsupportedFormatException("Expected orthogonal door axes, a hinge and a solid mesh.");
        var body = new RoomDoor
        {
            Transform = closed,
            CollisionLayer = RoomGeometry.DoorLayer,
            _closed = closed,
            _pivot = RoomGeometry.PositionMeters(door.Pivot),
            _axis = axis,
            _localBounds = box,
            // Reflection reverses the sense of rotation around the converted axis.
            // A missing stop mirrors the other, so a single-limit leaf can also open away from the far side.
            _firstAngleRadians = door.FirstAngleRadians == 0 ? door.SecondAngleRadians : -door.FirstAngleRadians,
            _secondAngleRadians = door.SecondAngleRadians == 0 ? door.FirstAngleRadians : -door.SecondAngleRadians,
            _isLocked = declaration.IsLocked == true,
            ActorName = declaration.Name
        };
        body.AddChild(new MeshInstance3D { Mesh = mesh, Scale = scale });
        body.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = box.Size }, Position = box.GetCenter() });
        parent.AddChild(body);
        return body;
    }

    internal bool Toggle(Vector3 eye)
    {
        if (Use != null) return Use(eye);
        if (_isLocked || (_firstAngleRadians == 0 && _secondAngleRadians == 0)) return false;
        // Choose the limit that swings away from the player.
        if (_targetRadians != 0) _targetRadians = 0;
        else _targetRadians = IsFirstAway(eye) ? _firstAngleRadians : _secondAngleRadians;
        return true;
    }

    /// <summary>True when the first limit leaves the leaf farther from the eye than the second.</summary>
    internal bool IsFirstAway(Vector3 eye) =>
        eye.DistanceSquaredTo(Pose(_firstAngleRadians) * _localBounds.GetCenter()) >
        eye.DistanceSquaredTo(Pose(_secondAngleRadians) * _localBounds.GetCenter());

    /// <summary>Script door side: 0 closed, 1 the first limit, -1 the second. A door without limits stays shut.</summary>
    internal void SetSide(int side) =>
        _targetRadians = side switch { 0 => 0, > 0 => _firstAngleRadians, _ => _secondAngleRadians };

    private Transform3D Pose(float angleRadians)
    {
        var rotation = new Basis(_axis, angleRadians);
        return new Transform3D(rotation * _closed.Basis, _pivot + rotation * (_closed.Origin - _pivot));
    }

    public override void _PhysicsProcess(double delta)
    {
        if (_angleRadians == _targetRadians) return;
        _angleRadians = Mathf.MoveToward(_angleRadians, _targetRadians, SpeedRadiansPerSecond * (float)delta);
        Transform = Pose(_angleRadians);
    }
}
