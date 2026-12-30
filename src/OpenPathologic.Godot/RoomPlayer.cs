using Godot;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Runtime;
using System.Text.Json;

namespace OpenPathologic.Godot;

internal sealed partial class RoomPlayer : CharacterBody3D
{
    internal const float RadiusMeters = 0.28f;
    private const float HeightMeters = 1.8f;
    private const float EyeHeightMeters = 1.65f;
    // Provisional speeds. The player scripts specify an eye height ratio, no movement rates.
    private const float WalkSpeed = 2.1f;
    private const float RunSpeed = 3.6f;
    private const float StepMeters = 0.15f;
    // ENG-35e: 0.2713 m between the Polyhedron blocks and 0.2754 m at the food shop.
    // Allow a few mm of contact tolerance but stay below the capsule radius.
    private const float MaxStepMeters = 0.278f;
    // Sleepers by the warehouses stand up to 0.56 m above the bed at their ends (rails 0.79 m). Allow that step onto a track segment.
    private const float MaxTrackStepMeters = 0.62f;
    // Keep the existing snap angle and distance. A taller lift must not turn walls into floors.
    private const float MaxSnapMeters = 0.22f;
    private const float MinEdgeNormalY = (RadiusMeters - MaxSnapMeters) / RadiusMeters;
    // ENG-75. Hypothesis: init.cfg binds the jump, no data says how high. A modest hop, about 0.4 m of rise.
    private const float JumpSpeed = 2.8f;
    private const float RadiansPerPixel = 0.002f;
    // Vertical angle fitted to three 16:9 Classic HD views (ENG-31).
    private readonly Camera3D _camera = new() { Current = true, Fov = 83.27f };

    private bool _useRequested, _jumpRequested;
    private Vector3 _knock;
    // The keys that were down when a window or a talk stopped the player: they do nothing until they are pressed again.
    private readonly HashSet<string> _stale = new(StringComparer.Ordinal);
    private bool _isStickStale;
    internal static readonly string[] WalkKeys = [KeyMap.Forward, KeyMap.Back, KeyMap.Left, KeyMap.Right];

    internal PlayerState? State { get; set; }

    /// <summary>From the take-off of a jump until the feet are on a floor again.</summary>
    internal bool IsJumping { get; private set; }

    /// <summary>Hears the speed in metres per second of each landing.</summary>
    internal Action<float>? Landed { get; set; }

    internal static Transform3D FindStart(Node3D parent, IReadOnlyList<ScenePoint> points, Aabb bounds)
    {
        var space = parent.GetWorld3D().DirectSpaceState;
        foreach (ScenePoint point in points.Where(p => Priority(p) < int.MaxValue).OrderBy(Priority))
        {
            if (RoomGeometry.CameraTransform(point) is not { } marker) continue;
            // The rug can be slightly above the marker.
            if (Floor(marker.Origin + Vector3.Up * StepMeters, marker.Origin + Vector3.Down * HeightMeters) is { } floor)
            {
                GD.Print($"spawn_point={JsonSerializer.Serialize(point.Name)}");
                return new Transform3D(marker.Basis, floor);
            }
        }

        // Leave standing height below the top of an enclosed room to avoid landing on its roof.
        Vector3 center = bounds.GetCenter();
        float top = Math.Max(bounds.End.Y - HeightMeters, bounds.Position.Y + StepMeters);
        var bottom = new Vector3(center.X, bounds.Position.Y - StepMeters, center.Z);
        if (Floor(new Vector3(center.X, top, center.Z), bottom) is { } fallback)
        {
            GD.Print("spawn_point=bounds_center");
            return new Transform3D(Basis.Identity, fallback);
        }
        throw new UnsupportedFormatException("No walkable floor at a start point or the scene center.");

        static int Priority(ScenePoint point)
        {
            string name = point.Name;
            if (name.StartsWith("pt_birth_", StringComparison.OrdinalIgnoreCase)) return 0;
            if (name.Length == 8 && name.StartsWith("pt_door", StringComparison.OrdinalIgnoreCase) &&
                name[7] is >= '1' and <= '4') return name[7] - '0';
            return name.Equals("birth", StringComparison.OrdinalIgnoreCase) ? 5 : int.MaxValue;
        }

        Vector3? Floor(Vector3 from, Vector3 to)
        {
            using var ray = PhysicsRayQueryParameters3D.Create(from, to, RoomGeometry.SolidLayers);
            using var hit = space.IntersectRay(ray);
            return hit.Count != 0 && hit["normal"].AsVector3().Y >= 0.7f ? hit["position"].AsVector3() : null;
        }
    }

    internal static RoomPlayer Spawn(Node3D parent, IReadOnlyList<ScenePoint> points, Aabb bounds, Transform3D? teleport = null)
    {
        // Preserve the script's exact destination. Walking resolves contact with the rug on the next physics tick.
        Transform3D marker = teleport ?? FindStart(parent, points, bounds);
        Vector3 floor = marker.Origin;
        Vector3 angles = marker.Basis.GetEuler();
        var player = new RoomPlayer
        {
            CollisionLayer = 2,
            CollisionMask = RoomGeometry.SolidLayers | RoomGeometry.PlayerOnlyLayer,
            Position = floor,
            Rotation = Vector3.Up * angles.Y,
            // The rounded foot meets the edge of a 10 cm riser at about 50 degrees.
            FloorMaxAngle = Mathf.DegToRad(55),
            FloorSnapLength = StepMeters
        };
        var capsule = new CapsuleShape3D { Radius = RadiusMeters, Height = HeightMeters };
        player.AddChild(new CollisionShape3D { Shape = capsule, Position = Vector3.Up * (HeightMeters / 2) });
        player._camera.Position = Vector3.Up * EyeHeightMeters;
        player._camera.Rotation = Vector3.Right * angles.X;
        player.AddChild(player._camera);
        parent.AddChild(player);
        GD.Print($"spawn_floor_m={floor.Y} feet={floor} camera={player._camera.GlobalPosition} " +
            $"direction={-player._camera.GlobalBasis.Z}");
        if (teleport.HasValue)
        {
            GD.Print($"player_transform_m={player.GlobalTransform} eye_rotation_rad={player._camera.GlobalRotation}");
            if (player.GlobalPosition.DistanceTo(marker.Origin) > 0.001f ||
                !player._camera.GlobalBasis.Z.IsEqualApprox(marker.Basis.Z))
                throw new InvalidOperationException("Player pose differs from the teleport.");
        }
        return player;
    }

    /// <summary>How fast the player walks, in metres per second. Nothing while a window or a talk stops him, whatever the last step was.</summary>
    internal float Pace => CanProcess() ? new Vector2(Velocity.X, Velocity.Z).Length() : 0;

    internal void EnableControls()
    {
        Input.MouseMode = Input.MouseModeEnum.Captured;
        SetProcessUnhandledInput(true);
        SetProcess(true);
        SetPhysicsProcess(true);
    }

    public override void _Ready()
    {
        // Checks and screenshots must never depend on live input.
        SetProcessUnhandledInput(false);
        SetProcess(false);
        SetPhysicsProcess(false);
    }

    public override void _Notification(int what)
    {
        if (what != NotificationDisabled || !IsPhysicsProcessing()) return;
        _stale.UnionWith(WalkKeys.Where(KeyMap.IsHeld));
        _isStickStale = Gamepad.IsStickMoved;
        _useRequested = _jumpRequested = false;
    }

    /// <summary>Each frame, while the player is stopped too: a key let go counts again.</summary>
    internal void ForgetReleasedKeys()
    {
        if (_stale.Count > 0) _stale.RemoveWhere(action => !KeyMap.IsHeld(action));
        if (_isStickStale) _isStickStale = Gamepad.IsStickMoved;
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        switch (@event)
        {
            case var _ when Input.MouseMode == Input.MouseModeEnum.Captured && KeyMap.IsPressed(@event, KeyMap.Use):
                _useRequested = true;
                break;
            case var _ when Input.MouseMode == Input.MouseModeEnum.Captured && KeyMap.IsPressed(@event, KeyMap.Jump):
                _jumpRequested = true;
                break;
            // Nothing would take the mouse back at the end of a scene change.
            case InputEventKey { Keycode: Key.Escape, Pressed: true } when GetParent() is not RoomView { IsChangingScene: true }:
                Input.MouseMode = Input.MouseModeEnum.Visible;
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true }:
                Input.MouseMode = Input.MouseModeEnum.Captured;
                break;
            case InputEventMouseMotion motion when Input.MouseMode == Input.MouseModeEnum.Captured:
                SettingValues settings = GameSettings.Of(GetTree())?.Values ?? new SettingValues();
                float turn = RadiansPerPixel * settings.MouseSensitivity;
                Turn(motion.ScreenRelative.X * turn, motion.ScreenRelative.Y * (settings.InvertMouse ? -turn : turn));
                break;
        }
    }

    public override void _Process(double delta)
    {
        if (Input.MouseMode == Input.MouseModeEnum.Captured) Turn(Gamepad.Look.X * (float)delta, Gamepad.Look.Y * (float)delta);
    }

    /// <summary>The player's own view, current or not.</summary>
    internal Camera3D Eyes => _camera;

    /// <summary>Turns the view to the right and down, in radians.</summary>
    internal void Turn(float right, float down)
    {
        if (right != 0) RotateY(-right);
        if (down != 0) _camera.Rotation = Vector3.Right * Mathf.Clamp(_camera.Rotation.X - down, -1.55f, 1.55f);
    }

    public override void _PhysicsProcess(double delta)
    {
        if (_useRequested)
        {
            _useRequested = false;
            TryUseDoor();
        }
        bool jump = _jumpRequested;
        _jumpRequested = false;
        ForgetReleasedKeys();
        int Pressed(string action) => !_stale.Contains(action) && KeyMap.IsHeld(action) ? 1 : 0;
        var input = new Vector2(Pressed(KeyMap.Right) - Pressed(KeyMap.Left), Pressed(KeyMap.Back) - Pressed(KeyMap.Forward)) + (_isStickStale ? Vector2.Zero : Gamepad.Move);
        Walk(input, (float)delta, Input.IsPhysicalKeyPressed(Key.Shift) && KeyMap.IsFree(Key.Shift) || Gamepad.IsHeld(Gamepad.Run), KeyMap.IsHeld(KeyMap.Sneak), jump);
    }

    internal bool TryUseDoor() => AimedDoor() is { } door && door.Toggle(_camera.GlobalPosition);

    /// <summary>The door leaf the player can open from here, or null.</summary>
    internal RoomDoor? AimedDoor()
    {
        const float reachMeters = 1.8f;
        Vector3 eye = _camera.GlobalPosition;
        using var ray = PhysicsRayQueryParameters3D.Create(eye, eye - _camera.GlobalBasis.Z * reachMeters,
            RoomGeometry.SolidLayers);
        using var hit = GetWorld3D().DirectSpaceState.IntersectRay(ray);
        return hit.Count != 0 ? hit["collider"].AsGodotObject() as RoomDoor : null;
    }

    // Ours: how fast a push dies out.
    private const float KnockDecay = 12;

    /// <summary>Throws the player along the ground, as a blow does. The push fades in a third of a second.</summary>
    internal void Knock(Vector3 direction, float metersPerSecond) => _knock = direction.IsZeroApprox() ? Vector3.Zero : direction.Normalized() * metersPerSecond;

    internal void Walk(Vector2 input, float deltaSeconds, bool run = false, bool sneak = false, bool jump = false)
    {
        bool running = run && !sneak && input != Vector2.Zero;
        float speed = sneak ? WalkSpeed / 2 : running ? RunSpeed : WalkSpeed;
        Vector3 start = GlobalPosition;
        Vector3 direction = Basis * new Vector3(input.X, 0, input.Y).Normalized();
        Vector3 motion = direction;
        bool grounded = IsOnFloor();
        // Only from a floor, so never twice. The data gives no tiredness cost, and nothing against sneaking or being tired.
        bool takeOff = jump && grounded;
        if (takeOff) IsJumping = true;
        else if (grounded && motion != Vector3.Zero && TryStep(motion * speed * deltaSeconds))
            motion = Vector3.Zero;
        float verticalSpeed = takeOff ? JumpSpeed : grounded ? 0 : Velocity.Y;
        verticalSpeed -= 9.81f * deltaSeconds;
        Velocity = motion * speed + _knock + Vector3.Up * verticalSpeed;
        _knock = _knock.MoveToward(Vector3.Zero, KnockDecay * deltaSeconds);
        MoveAndSlide();
        if (!takeOff && IsOnFloor()) IsJumping = false;
        if (!grounded && IsOnFloor()) Landed?.Invoke(-verticalSpeed);
        if (grounded && !takeOff && !IsOnFloor())
        {
            float angle = FloorMaxAngle;
            // Only extend the snap for a missed floor. Keep ordinary sliding and wall contact unchanged.
            FloorMaxAngle = Mathf.Acos(MinEdgeNormalY);
            FloorSnapLength = MaxSnapMeters;
            ApplyFloorSnap();
            FloorSnapLength = StepMeters;
            FloorMaxAngle = angle;
        }
        if (running && (GlobalPosition - start).Dot(direction) > 0.0001f)
            State?.ApplyRunningCost(deltaSeconds);
    }

    private bool TryStep(Vector3 forward)
    {
        using var hit = new KinematicCollision3D();
        // Leave small lips (including the 28 mm rug) to ordinary floor sliding.
        if (!TestMove(GlobalTransform, forward, hit, SafeMargin) || hit.GetCollider() is RoomDoor) return false;
        float maxStep = hit.GetCollider() is Node body && body.GetParent().HasMeta(RoomGeometry.TrackMeta) ? MaxTrackStepMeters : MaxStepMeters;
        if (hit.GetPosition().Y - GlobalPosition.Y is < 0.03f || hit.GetPosition().Y - GlobalPosition.Y > maxStep) return false;

        // Check the face just below the contact. The sweep itself can report the bevel
        // of the capsule against a corner instead of the vertical triangle normal.
        Vector3 edge = hit.GetPosition() + Vector3.Down * 0.01f;
        Vector3 from = GlobalPosition with { Y = edge.Y };
        Vector3 beyond = edge + (edge - from).Normalized() * 0.02f;
        var space = GetWorld3D().DirectSpaceState;
        using var ray = PhysicsRayQueryParameters3D.Create(from, beyond, CollisionMask);
        using var face = space.IntersectRay(ray);
        // Any face steeper than a walkable floor is a riser: the porch outside Eva's house leans about 67 degrees (ENG-35b).
        if (face.Count == 0)
        {
            // A thin surface can have a leading edge without a vertical face (leaves over a curb).
            // Require a walkable top on the same body within 1 cm of the contact.
            ray.From = beyond + Vector3.Up * 0.02f;
            ray.To = beyond;
            using var top = space.IntersectRay(ray);
            if (top.Count == 0 || top["rid"].AsRid() != hit.GetColliderRid() ||
                top["normal"].AsVector3().Y < Mathf.Cos(FloorMaxAngle)) return false;
        }
        else if (Math.Abs(face["normal"].AsVector3().Y) > Mathf.Cos(FloorMaxAngle)) return false;

        Vector3 lift = Vector3.Up * (maxStep + SafeMargin);
        if (TestMove(GlobalTransform, lift, null, SafeMargin)) return false;
        Transform3D raised = GlobalTransform.Translated(lift);
        if (TestMove(raised, forward, null, SafeMargin)) return false;
        Transform3D ahead = raised.Translated(forward);
        if (!TestMove(ahead, -lift, hit, SafeMargin) || hit.GetNormal().Y < MinEdgeNormalY)
            return false;
        Vector3 landing = ahead.Origin + hit.GetTravel();
        float rise = landing.Y - GlobalPosition.Y;
        if (rise <= SafeMargin || rise > maxStep) return false;
        GlobalPosition = landing;
        return true;
    }
}
