using System.Numerics;

namespace OpenPathologic.Runtime;

public sealed partial class Combat
{
    /// <summary>Script of the thieves, who walk the town at night from the second day on.</summary>
    public const string ThiefScript = "grabitel.bin";

    // Hypotheses, in scene units: how far a street fighter follows, how far a cry for help is heard, and how near a thief notices
    // a passer-by. The scripts leave the first to the path search and the other two to the engine.
    private const float PursuitRadius = 4000;
    private const float HearingRadius = 2500;
    private const float ThiefReach = 600;
    private const float RetargetDistance = 60;

    // grabitel.bin R2819 reads the player's reputation and compares it with 0.33. Hypothesis for the direction of the
    // comparison: thieves leave alone a player as notorious as they are.
    private const double ThiefReputation = 0.33;

    /// <summary>The cry <c>killme</c> of a street woman the player came near (citizen_woman_victim R2685): the grown men who hear
    /// it take her for the monster and attack her (R5433 of citizen_worker answers the cry with its attack).</summary>
    internal void HearCry(QuestActor victim)
    {
        if (victim.Position is not { } at || victim.IsDead || victim.Fighter == null) return;
        foreach (QuestActor actor in _quests.Actors)
        {
            if (actor == victim || actor.IsFighting || actor.IsDead || actor.IsRemoved || actor.Fighter is not { Damage: > 0 } ||
                !AnswersCry(actor.ScriptName) || actor.Position is not { } from || Vector3.Distance(from, at) > HearingRadius ||
                !actor.Scene.Equals(victim.Scene, StringComparison.OrdinalIgnoreCase)) continue;
            StartBrawl(actor, victim);
        }
    }

    private static bool AnswersCry(string? script) => script is "citizen_unosha.bin" or "citizen_worker.bin" or "citizen_alkash.bin" or
        "citizen_wasted_male.bin" or "citizen_unosha_attacker.bin" or "citizen_worker_attacker.bin";

    internal void StartBrawl(QuestActor actor, QuestActor victim)
    {
        actor.Opponent = victim.Handle;
        actor.Fighter!.Rest();
        _quests.Record($"{actor.Name}: attacks {victim.Name} handle={victim.Handle}");
        if (actor.Position is { } place) _quests.Frighten(QuestWorld.Battle, place, byPlayer: false);
        if (!victim.IsFighting && victim.Fighter != null)
        {
            victim.Opponent = actor.Handle;
            victim.Fighter.Rest();
            victim.MovementTarget = null;
        }
    }

    // The player first (his handler 17), then the nearest grown citizen; R2483 lists the classes a thief robs.
    private void LookForVictim(QuestActor actor, Fighter fighter, float distance)
    {
        if (_quests.Now < fighter.NextLook) return;
        fighter.NextLook = _quests.Now + 0.5;
        if (!actor.IsObstructed && distance <= SightRadius && _quests.PlayerNoAccess is not > 0 &&
            _quests.World.Inventory!.State.Reputation >= ThiefReputation)
        {
            _quests.Record($"{actor.Name}: sees player distance={distance:0}");
            Provoke(actor, ObjectRoom.PlayerHandle);
            return;
        }
        QuestActor? victim = null;
        float nearest = ThiefReach;
        foreach (QuestActor other in _quests.Actors)
        {
            if (!other.IsAmbient || other.IsDead || other.IsRemoved || other.Fighter == null || other.Position is not { } at ||
                other.ScriptName is ThiefScript or "citizen_dog.bin" or "patrol_wanderer.bin" or "patrol_stationary.bin" or "guard.bin") continue;
            float away = Vector3.Distance(at, actor.Position!.Value);
            if (away >= nearest) continue;
            nearest = away;
            victim = other;
        }
        if (victim != null) StartBrawl(actor, victim);
    }

    // Grif names two parties but their scripts only specify the response to an attack.
    // Hypothesis: when the ambush comes into range they engage their nearest living rival.
    private void LookForRival(QuestActor actor, Vector3 feet)
    {
        QuestActor? closest = null;
        float nearest = PursuitRadius;
        foreach (QuestActor other in _quests.Actors)
        {
            if (!other.IsGrifFighter || other.ScriptName == actor.ScriptName || other.Fighter == null ||
                other.IsDead || other.IsRemoved || other.Position is not { } at || other.Scene != actor.Scene) continue;
            float distance = Vector3.Distance(feet, at);
            if (distance >= nearest) continue;
            nearest = distance;
            closest = other;
        }
        if (closest != null) StartBrawl(actor, closest);
    }

    // One step of a fight between two actors, away from the player.
    private void Brawl(QuestActor actor, Fighter fighter)
    {
        if (_quests.Get(actor.Opponent!.Value) is not { IsDead: false, Position: { } at, Fighter: { } defence } opponent ||
            actor.Position is not { } feet || Vector3.Distance(feet, at) is var distance && distance > PursuitRadius)
        {
            StopFighting(actor);
            return;
        }
        if (fighter.Damage == 0)
        {
            // She recovers when whoever threatened her has turned to somebody else.
            if (opponent.Opponent != actor.Handle) StopFighting(actor);
            else Cower(actor, fighter, distance);
            return;
        }
        if (distance > fighter.Reach + ReachSlack)
        {
            Chase(actor, at);
            fighter.Rest();
            return;
        }
        actor.MovementTarget = null;
        fighter.Due ??= _quests.Now;
        if (fighter.Due > _quests.Now || !Strike(actor, fighter)) return;
        float damage = fighter.Damage * (1 - defence.Armor / 100);
        opponent.Health = Math.Max(0, opponent.Health!.Value - damage);
        _quests.Record(FormattableString.Invariant($"{actor.Name}: ReportHit {opponent.Name} damage={damage:0.####} health={opponent.Health:0.####}"));
        Vector3 toward = at - feet;
        ReportHit(opponent, actor.Handle, 0, damage, fighter.Damage, toward == Vector3.Zero ? Vector3.UnitX : Vector3.Normalize(toward));
        if (opponent is { IsDead: false, IsFighting: false }) opponent.Opponent = actor.Handle;
    }

    // The walker plans a new path for every new goal, so a goal moves only when the prey has.
    private static void Chase(QuestActor actor, Vector3 prey)
    {
        if (actor.MovementTarget is not { } goal || Vector3.Distance(goal, prey) > RetargetDistance) actor.MovementTarget = prey;
    }

    private void Cower(QuestActor actor, Fighter fighter, float distance)
    {
        actor.MovementTarget = null;
        if (fighter.Due > _quests.Now) return;
        fighter.Due = _quests.Now + Play(actor, fighter.IsWindingUp ? "attack_stay" : "attack_on", 1);
        fighter.IsWindingUp = true;
        if (actor.IsFightingPlayer && distance > SightRadius) StopFighting(actor);
    }

    // Back to the actor's own routine, which waited meanwhile.
    private void StopFighting(QuestActor actor)
    {
        bool brawled = actor.IsBrawling;
        actor.IsFightingPlayer = false;
        actor.Opponent = null;
        actor.MovementTarget = null;
        actor.Fighter?.Rest();
        if (brawled) _quests.ResumeRoutines(actor, Play(actor, "attack_off", 0.5));
    }
}
