#if IMPORTED_SCENE
using Godot;
using OpenPathologic.Runtime;

namespace OpenPathologic.Godot;

// Player-only handlers for volumes without an imported use script.
internal sealed partial class PlayerTriggers : Node
{
    private readonly RoomView _view;
    private readonly RoomScriptServices _services;
    private readonly RoomScriptServices.Bindings _bindings;
    private readonly RoomPlayer _player;
    private readonly Dictionary<string, double> _inside = new(StringComparer.Ordinal);

    internal PlayerTriggers(RoomView view, RoomScriptServices services, RoomScriptServices.Bindings bindings, RoomPlayer player)
    {
        _view = view;
        _services = services;
        _bindings = bindings;
        _player = player;
    }

    internal IReadOnlyList<SceneTrigger> Triggers => _bindings.Triggers;

    public override void _ExitTree() => _inside.Clear();

    public override void _PhysicsProcess(double delta)
    {
        if (_view.PendingChange is { IsCompleted: false }) return;
        var feet = _player.GlobalPosition;
        var body = new System.Numerics.Vector3(feet.X * 100, (feet.Y + RoomTriggerAreas.BodyCentreMeters) * 100, -feet.Z * 100);
        foreach (SceneTrigger trigger in _bindings.Triggers)
        {
            SceneObject actor = trigger.Definition;
            if (!trigger.Area.Contains(body))
            {
                _inside.Remove(actor.Name);
                continue;
            }
            if (actor.Script == "trigger_idoor.bin")
            {
                // The change would give the mouse and the controls back under the window. The way out waits for it.
                if (_view.HasOpenWindow || _view.IsGameOver) continue;
                if (_inside.TryAdd(actor.Name, 0) && SceneTrigger.Exit(_bindings.Room, actor.Name) is { } placement)
                {
                    _services.EnterExit(placement);
                    return;
                }
                continue;
            }
            // Approximate Sleep with active physics time. Leaving the volume cancels the loop.
            double remaining = _inside.GetValueOrDefault(actor.Name) - delta;
            if (remaining <= 0)
            {
                _services.PlayLaughter(actor, Random.Shared.Next(2) == 0 ? "sound1" : "sound2");
                remaining = 15 + Random.Shared.Next(15);
            }
            _inside[actor.Name] = remaining;
        }
    }
}
#endif
