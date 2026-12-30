using System.Numerics;

namespace OpenPathologic.Runtime;

public sealed partial class QuestWorld
{
    /// <summary>Scene units within which a street citizen that asked to sense the player (SensePlayerOnly) is told it is near.
    /// Hypothesis (ENG-41s): the engine's sense radius is not read from the scripts; the value only has to be near enough to
    /// look natural and is to be tuned against Classic HD.</summary>
    public const float SenseRadius = 800;

    private const float SenseLeaveFactor = 1.25f;
    private double _nextSense;

    // Handler 1 of the entry group receives the player once when it comes near, and again only after it has gone beyond 1.25
    // times the radius (ENG-41s). The street scripts answer by turning the head toward the player (LookAsync "head" ...
    // UnlookAsync "head") and stopping the walk (StopAsync) for about 1.5 s.
    // Confirmed: the handler exists in every citizen_* script and its routine calls LookAsync. Hypothesis: when and how often the
    // engine fires it (the scripts' own 10 s cooldown flag hints at repeats; none is sent, to keep the citizens walking).
    private void UpdateSense()
    {
        if (Now < _nextSense || PlayerPosition is not { } player || Combat.IsPlayerDead) return;
        _nextSense = Now + 0.25;
        int playerHandle = ObjectRoom.PlayerHandle;
        foreach (QuestActor actor in _actors.ToArray())
        {
            if (!actor.IsStroller || !actor.SensesPlayer || actor.IsRemoved || actor.IsDead || actor.Script == null ||
                actor.Position is not { } at || actor.IsFighting || actor.IsFleeing || ReferenceEquals(actor, _speaker)) continue;
            float distance = Flat(at - player);
            if (distance > SenseRadius * SenseLeaveFactor) actor.IsPlayerNear = false;
            if (distance > SenseRadius || Dialogue.IsOpen || Trade.IsOpen) continue;
            if (actor.IsPlayerNear) continue;
            actor.IsPlayerNear = true;
            // Handler 1 of the women and children, R5480: they run from one who comes near with a weapon out.
            if (actor.IsAmbient && IsWeaponOut?.Invoke() == true && RunsAway(actor.ScriptName, WeaponDrawn) && CanSeePlayer?.Invoke(actor) == true)
            {
                Flee(actor, player, WeaponDrawn);
                continue;
            }
            Dispatch(actor.Handle, actor.Script.EntryGroup, 1, playerHandle);
        }
    }
}
