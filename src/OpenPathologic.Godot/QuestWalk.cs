using Godot;
using OpenPathologic.Runtime;
using Position = System.Numerics.Vector3;

namespace OpenPathologic.Godot;

// The script owns the destination. Portal crossings are local to this projection and rebuilt on load.
internal sealed class QuestWalk
{
    /// <summary>The clip of someone who stands still.</summary>
    internal const string Rest = "idle";
    // Kept: Godot makes and later cleans a new name each time a text is given as one, here for every person and step.
    private static readonly StringName RestClip = Rest, RunLeft = "run_stepl", RunRight = "run_stepr", WalkLeft = "walk_stepl", WalkRight = "walk_stepr";
    private readonly float _walkSpeed;
    private readonly float _runSpeed;
    private readonly Node3D _model;
    private readonly AnimationPlayer? _animation;
    private readonly SceneNavigation? _navigation;
    private readonly QuestWorld _quests;
    private IReadOnlyList<Position> _path = [];
    private Vector3? _destination;
    private Vector3 _legStart;
    private int _crossing;
    private readonly bool _alwaysRuns;
    private bool _left;
    private float _watch;
    private int _stuck;
    private Vector3 _watchedAt;
    // The time not yet lived by someone nobody can see, and the steps it covers. Each begins at another step, so that they take turns.
    private const int UnseenSteps = 4;
    private float _owed;
    private int _skipped;

    internal QuestActor Actor { get; }

    /// <summary>Raised where the figure stands at each of its steps.</summary>
    internal event Action<Vector3>? Stepped;

    internal QuestWalk(QuestActor actor, Node3D model, QuestWorld quests, SceneNavigation? navigation)
    {
        Actor = actor;
        _navigation = navigation;
        _quests = quests;
        _skipped = actor.Handle % UnseenSteps;
        _alwaysRuns = actor.ScriptName == "quest_d1_01_morlok_run.bin";
        _model = model;
        _animation = CharacterAnimation.Player(model);
        _walkSpeed = StrideSpeed(_animation, false);
        _runSpeed = StrideSpeed(_animation, true);
        if (_animation != null) _animation.CallbackModeProcess = AnimationMixer.AnimationCallbackModeProcess.Manual;
    }

    // The fight routines of the outdoor scripts follow their path with the "run" clips.
    private bool Running => (_alwaysRuns || Actor.IsFleeing || Actor.IsFighting && !Actor.IsCitizen) && _animation?.HasAnimation(RunLeft) == true;

    internal static float StrideSpeed(AnimationPlayer? player, bool running)
    {
        string prefix = running ? "run_step" : "walk_step";
        if (player != null && player.HasAnimation(prefix + "l") && player.HasAnimation(prefix + "r"))
        {
            Animation left = player.GetAnimation(prefix + "l");
            Animation right = player.GetAnimation(prefix + "r");
            float meters = left.GetMeta(CharacterAnimation.ForwardMetersMeta, 0).AsSingle() +
                right.GetMeta(CharacterAnimation.ForwardMetersMeta, 0).AsSingle();
            float speed = meters / (float)(left.Length + right.Length);
            if (float.IsFinite(speed) && speed > 0) return speed;
        }
        return running ? 2.66f : 1.2f;
    }

    /// <summary>Lives <paramref name="seconds"/> more. Somebody <paramref name="isUnseen"/> does it every few steps, for all of them at once.</summary>
    internal void Advance(float seconds, bool talking, bool isUnseen = false)
    {
        _owed += seconds;
        // While somebody talks nobody walks: that time must not be walked later.
        if (isUnseen && !talking && ++_skipped < UnseenSteps) return;
        (seconds, _owed, _skipped) = (_owed, 0, 0);
        _animation?.Advance(seconds);
        if (talking || Actor.IsDead) return;
        if ((Actor.IsStroller || Actor.IsHouseRat) && GaveUp(seconds)) return;
        if (Actor.IsAlarmed && Actor.Direction is { } warningDirection)
            _model.Basis = Basis.LookingAt(RoomGeometry.ConvertVector(warningDirection), Vector3.Up);
        // Never replace a script clip that owns a WaitForAnimEnd continuation.
        if (_animation is { } player && !Actor.IsFleeing && player.IsPlaying() && IsScriptClip(player)) return;
        Vector3 target;
        // The citizen's standoff point can lie inside a wall. Route to the player and
        // let FollowPlayer cancel pursuit as soon as the citizen is within reach.
        bool pursuing = Actor.IsCitizen && Actor.IsFightingPlayer;
        if (Actor.MovementTarget is { } requested)
            target = RoomGeometry.PositionMeters(pursuing ? _quests.PlayerPosition ?? requested : requested);
        else
        {
            _destination = null;
            Stand();
            return;
        }
        if (_destination != target)
        {
            _destination = target;
            _path = _navigation?.FindPath(Actor.Position!.Value, pursuing ? ScenePosition(target) : requested, direct: Actor.ScriptName == Combat.RunnerScript) ?? [];
            _crossing = 0;
            _legStart = _model.Position;
        }
        bool running = Running;
        float remaining = (running ? _runSpeed : _walkSpeed) * seconds;
        while (remaining > 0 && _crossing < _path.Count)
        {
            Vector3 portal = RoomGeometry.PositionMeters(_path[_crossing]);
            Vector3 from = _model.Position;
            Vector3 waypoint = portal with { Y = from.Y };
            // Even on large simulation ticks check the full leg, including short stairs and fences.
            float step = Math.Min(remaining, 0.18f);
            Vector3 next = from.MoveToward(waypoint, step);
            bool arrived = next == waypoint;
            Vector3 direction = from.DirectionTo(waypoint);
            float length = (portal - _legStart).Slide(Vector3.Up).Length();
            float fraction = arrived || length == 0 ? 1 : 1 - next.DistanceTo(waypoint) / length;
            float meshHeight = Mathf.Lerp(_legStart.Y, portal.Y, fraction);
            if (!TryGround(from, ref next, meshHeight))
            {
                Stand();
                return;
            }
            if (!direction.IsZeroApprox()) _model.Basis = Basis.LookingAt(direction, Vector3.Up);
            _model.Position = next;
            remaining -= arrived ? from.DistanceTo(waypoint) : step;
            if (arrived)
            {
                _crossing++;
                _legStart = portal;
            }
            Position feet = ScenePosition(next);
            if (!pursuing && _crossing == _path.Count && Actor.MovementTarget is { } goal) feet = goal with { Y = feet.Y };
            Vector3 facing = -_model.Basis.Z;
            Actor.UpdatePose(feet, new Position(facing.X, facing.Y, -facing.Z));
            if (pursuing && (target - next).Slide(Vector3.Up).Length() <= 1.5f) break;
        }
        if (_crossing == _path.Count)
        {
            if (_path.Count != 0) _destination = null;
            Stand();
            return;
        }
        if (_animation != null && (!_animation.IsPlaying() || !IsStep(_animation)))
        {
            StringName step = running ? (_left ? RunLeft : RunRight) : (_left ? WalkLeft : WalkRight);
            // Stop() would reset the skeleton to its rest pose until the next manual Advance, flashing
            // it every step. Replace the finished clip in place and apply its first frame at once.
            if (_animation.HasAnimation(step))
            {
                CharacterAnimation.SetLoop(_animation.GetAnimation(step), Animation.LoopModeEnum.None);
                _animation.Play(step);
                _animation.Advance(0);
                _left = !_left;
                Stepped?.Invoke(_model.GlobalPosition);
            }
        }
    }

    // A street citizen whose way is blocked (a wall the graph does not know, a step too high) stands still with its script
    // waiting for the arrival. After three seconds without progress it gives up the walk, as if it had arrived.
    private bool GaveUp(float seconds)
    {
        if (Actor.MovementTarget == null)
        {
            _watch = 0;
            return false;
        }
        _watch += seconds;
        if (_watch < 1) return false;
        _watch = 0;
        _stuck = _model.Position.DistanceTo(_watchedAt) < 0.3f ? _stuck + 1 : 0;
        _watchedAt = _model.Position;
        if (_stuck < 3) return false;
        _stuck = 0;
        _destination = null;
        Actor.CancelMovement();
        Stand();
        return true;
    }

    private static bool IsStep(AnimationPlayer player)
    {
        using StringName clip = player.CurrentAnimation;
        return IsStep(clip);
    }

    private static bool IsStep(StringName clip) => clip == WalkLeft || clip == WalkRight || clip == RunLeft || clip == RunRight;

    // Neither a step nor a clip that repeats.
    private static bool IsScriptClip(AnimationPlayer player)
    {
        using StringName clip = player.CurrentAnimation;
        return !IsStep(clip) && player.GetAnimation(clip).LoopMode == Animation.LoopModeEnum.None;
    }

    private static Position ScenePosition(Vector3 value) =>
        new Position(value.X, value.Y, -value.Z) * RoomGeometry.UnitsPerMeter;

    private bool TryGround(Vector3 from, ref Vector3 next, float meshHeight)
    {
        PhysicsDirectSpaceState3D space = _model.GetWorld3D().DirectSpaceState;
        // TownCollisions streams stair ramps and platforms near the player. Beyond
        // its guaranteed radius the permanent terrain can be a storey below the walk polygon.
        bool distant = Actor.Scene == WorldStart.OutdoorScene && _quests.PlayerPosition is { } player &&
            RoomGeometry.PositionMeters(player).DistanceSquaredTo(next) > 12 * 12;
        Vector3 anchor = distant ? next with { Y = meshHeight } : next;
        // A PFD slope can run 0.75 m above the stair ramp. Keep a continuous
        // floor in reach without extending the search to a lower storey.
        const float riserMeters = 0.278f;
        float bottom = anchor.Y - 0.65f;
        float top = anchor.Y + 0.35f;
        if (distant)
        {
            // Keep one step in reach on either side of the previous support when the PFD drifts away.
            top = Math.Max(top, Math.Min(anchor.Y + 1f, from.Y + riserMeters));
            bottom = Math.Min(bottom, Math.Max(anchor.Y - 1f, from.Y - riserMeters));
        }
        using var ray = PhysicsRayQueryParameters3D.Create(anchor with { Y = top }, anchor with { Y = bottom },
            RoomGeometry.LevelLayer | RoomGeometry.ObjectLayer);
        using var hit = space.IntersectRay(ray);
        if (hit.Count == 0 && !distant) return false;
        // A ray may land on a short, steep curb between two walkable surfaces.
        // Bound these steps by the same riser height used for the player.
        next.Y = hit.Count == 0 ? meshHeight : hit["position"].AsVector3().Y;
        if (hit.Count != 0 && Math.Abs(next.Y - from.Y) > riserMeters && hit["normal"].AsVector3().Y < 0.57f) return false;
        ray.CollisionMask = RoomGeometry.SolidLayers;
        for (float height = 0.45f; height < 1.7f; height += 0.55f)
        {
            ray.From = from + Vector3.Up * height;
            ray.To = next + Vector3.Up * height;
            using var obstacle = space.IntersectRay(ray);
            if (obstacle.Count != 0) return false;
        }
        return true;
    }

    // Stands and rests until the next leg.
    private void Stand()
    {
        if (_animation == null) return;
        using StringName clip = _animation.CurrentAnimation;
        if (clip == RestClip || !_animation.HasAnimation(RestClip)) return;
        CharacterAnimation.SetLoop(_animation.GetAnimation(RestClip), Animation.LoopModeEnum.Linear);
        _animation.Play(RestClip);
    }
}
