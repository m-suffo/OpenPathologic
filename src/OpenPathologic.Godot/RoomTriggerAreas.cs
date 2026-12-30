#if IMPORTED_SCENE
using Godot;
using OpenPathologic.Runtime;
using Position = System.Numerics.Vector3;

namespace OpenPathologic.Godot;

// ENG-33 D1-N: the actor trigger areas (mtrigger_actor.bin) of an interior. The scene data holds the volume; entering it
// sends the area's name to the actor it names (ObjectRoom.EnterActorTrigger, handler 23). Entering again after leaving sends again.
internal sealed partial class RoomTriggerAreas : Node3D
{
    private readonly ObjectRoom _room;
    private readonly RoomPlayer _player;
    private readonly IReadOnlyList<(string Name, string Target, TriggerArea Area)> _areas;
    private readonly HashSet<string> _inside = new(StringComparer.Ordinal);

    // The point tested is the middle of the player's 1.8 m body, not the feet. Viktor's area starts 4 cm above his floor
    // (35.2 against 31 scene units), so feet never entered it. Hypothesis: the original tests the actor's centre.
    internal const float BodyCentreMeters = 0.9f;

    internal RoomTriggerAreas(ObjectRoom room, RoomPlayer player, IReadOnlyList<(string Name, string Target, TriggerArea Area)> areas)
    {
        _room = room;
        _player = player;
        _areas = areas;
        Name = nameof(RoomTriggerAreas);
    }

    /// <summary>Areas the player is inside now.</summary>
    internal IReadOnlySet<string> Inside => _inside;

    internal IReadOnlyList<(string Name, string Target, TriggerArea Area)> Areas => _areas;

    public override void _PhysicsProcess(double delta) => Update();

    internal void Update()
    {
        if (!IsInstanceValid(_player)) return;
        // Scene units: Godot metres times 100, with Z reflected.
        var body = new Position(_player.GlobalPosition.X * 100, (_player.GlobalPosition.Y + BodyCentreMeters) * 100,
            -_player.GlobalPosition.Z * 100);
        foreach ((string name, string target, TriggerArea area) in _areas)
        {
            if (!area.Contains(body)) _inside.Remove(name);
            else if (_inside.Add(name))
            {
                GD.Print($"room_area_entered area={name} target={target}");
                _room.EnterActorTrigger(name, target, ObjectRoom.PlayerHandle);
            }
        }
    }
}
#endif
