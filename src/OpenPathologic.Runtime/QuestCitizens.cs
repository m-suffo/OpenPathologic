using System.Numerics;

namespace OpenPathologic.Runtime;

public sealed partial class QuestWorld
{
    private ILookup<string, HouseCitizen>? _houses;

    /// <summary>Visibility from an indoor resident to the player, provided by the active room.</summary>
    public Func<QuestActor, bool>? CanSeePlayer { get; set; }

    /// <summary>Prepares the day-one population. Indoor actors are instantiated with their room's furniture.</summary>
    public void BindCitizens(IEnumerable<HouseCitizen> citizens)
    {
        ArgumentNullException.ThrowIfNull(citizens);
        _houses = citizens.ToLookup(c => c.Scene, StringComparer.OrdinalIgnoreCase);
        if (World.Inventory is { } inventory) inventory.Citizens = this;
    }

    /// <summary>Places a house's residents once. A model name may occur several times in the same house.</summary>
    public void PlaceCitizens(string scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        if (_houses == null || Host.Clock.Day != 1) return;
        if (World.Inventory is { } inventory) inventory.Citizens = this;
        foreach (HouseCitizen citizen in _houses[scene])
        {
            ScenePlacedActor item = citizen.Actor;
            if (!_scripts.ContainsKey(item.Script) || _actors.Any(a => a.Scene == citizen.Scene && a.Point == citizen.Point && a.IsCitizen))
                continue;
            Add(new QuestActor(World.NewHandle(), item.Name, QuestActorKind.Placed, citizen.Scene)
            {
                Point = citizen.Point,
                Position = item.Position,
                Direction = item.Direction,
                Extras = item.Extras,
                ScriptName = item.Script
            });
        }
    }

    /// <summary>Ends the room's pursuit and animation waits when its models leave the active scene.</summary>
    public void LeaveHouse(string scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        foreach (QuestActor actor in _actors)
        {
            if (!actor.Scene.Equals(scene, StringComparison.OrdinalIgnoreCase)) continue;
            // Their scripts stand still until the next visit, and the clip they were waiting for goes with the model.
            if (actor.IsHouseholder) InterruptAnimation(actor);
            if (!actor.IsCitizen) continue;
            actor.IsAlarmed = false;
            actor.IsFightingPlayer = false;
            actor.MovementTarget = null;
            _coroutines.RemoveAll(c => c.Natives.Actor == actor);
        }
    }

    internal IReadOnlyList<string> BroadcastSteal(string scene)
    {
        if (CanSeePlayer == null || !scene.Equals(World.PlayerScene, StringComparison.OrdinalIgnoreCase)) return [];
        var witnesses = new List<string>();
        foreach (QuestActor actor in _actors.ToArray())
        {
            if (!actor.IsCitizen || actor.IsDead || actor.IsRemoved || !actor.Scene.Equals(scene, StringComparison.OrdinalIgnoreCase)
                || !CanSeePlayer(actor)) continue;
            witnesses.Add(actor.Name);
            if (actor.IsFightingPlayer || actor.IsAlarmed || PlayerNoAccess is > 0 || Combat.IsPlayerDead) continue;
            Dispatch(actor.Handle, actor.Script!.EntryGroup, 40, ObjectRoom.PlayerHandle);
        }
        return witnesses;
    }

    private void FollowPlayer()
    {
        foreach (QuestActor actor in _actors)
        {
            if (!actor.IsCitizen || !actor.IsFightingPlayer || actor.IsRemoved || actor.IsDead) continue;
            actor.MovementTarget = null;
            if (PlayerPosition is not { } feet || actor.Position is not { } position ||
                !actor.Scene.Equals(World.PlayerScene, StringComparison.OrdinalIgnoreCase)) continue;
            Vector3 offset = (feet - position) with { Y = 0 };
            if (offset.Length() > 150) actor.MovementTarget = feet - Vector3.Normalize(offset) * 150;
        }
    }
}
