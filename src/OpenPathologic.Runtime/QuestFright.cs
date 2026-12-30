using System.Numerics;

namespace OpenPathologic.Runtime;

public sealed partial class QuestWorld
{
    /// <summary>What the player and those who fight tell the street, as <c>BroadcastMessage</c> names it: a weapon drawn, a shot, a
    /// fight. A blow of the player reaches the scripts as another event with the same answer.</summary>
    public const string WeaponDrawn = "unholster", PlayerShot = "player_shot", Battle = "battle";

    /// <summary>Set by the host: whether the player has a weapon or the fists out.</summary>
    public Func<bool>? IsWeaponOut { get; set; }

    // R4685 of the scripts: a shot or a fight within 15 m needs no eyes. Hypothesis: nobody sees one beyond 25 m.
    private const float AlarmRadius = 1500, WitnessRadius = 2500;

    // The scripts run up to 70 m, again and again while the threat exists. Ours: legs of 40 m at most, each one well away from it,
    // until 60 m or a dead end.
    private const float SafeDistance = 6000;
    private const int MaxLegs = 6;
    private static readonly float[] Legs = [4000, 2500, 1200];

    /// <summary>Tells the people of the street something frightening (ENG-106). Women and children run from it; from a shot also the
    /// beggars and the dogs, and the men turn to look (handler 42 of the <c>citizen_*</c> scripts).</summary>
    public void Frighten(string message, Vector3 at, bool byPlayer = true)
    {
        ArgumentNullException.ThrowIfNull(message);
        foreach (QuestActor actor in StreetActors.ToArray())
        {
            if (actor.IsDead || actor.IsFighting || actor.Script == null || actor.Position is not { } feet || ReferenceEquals(actor, _speaker)) continue;
            float distance = Flat(feet - at);
            bool isNear = distance <= AlarmRadius && message != WeaponDrawn;
            if (!isNear && !(byPlayer && distance <= WitnessRadius && CanSeePlayer?.Invoke(actor) == true)) continue;
            if (RunsAway(actor.ScriptName, message)) Flee(actor, at, message);
            else if (message == PlayerShot) Dispatch(actor.Handle, actor.Script.EntryGroup, 42, ObjectRoom.PlayerHandle, message);
        }
    }

    private void Flee(QuestActor actor, Vector3 from, string message)
    {
        bool isNew = !actor.IsFleeing;
        actor.Threat = from;
        if (!isNew) return;
        actor.FleeLegs = 0;
        actor.MovementTarget = null;
        InterruptAnimation(actor);
        Record($"{actor.Name}: runs from {message}");
    }

    private static bool RunsAway(string? script, string message) => script switch
    {
        "citizen_woman.bin" or "citizen_girl.bin" or "citizen_littlegirl.bin" or "citizen_littleboy.bin" or "citizen_wasted_girl.bin" => true,
        "citizen_dohodyaga.bin" or "citizen_dog.bin" => message == PlayerShot,
        _ => false
    };

    private void UpdateFright()
    {
        // Each way costs some 3 ms in the town: a shot among a crowd would stop the picture.
        int ways = 2;
        foreach (QuestActor actor in _actors)
        {
            if (actor.Threat is not { } threat || actor.MovementTarget != null) continue;
            if (ways-- == 0) return;
            if (!actor.IsRemoved && !actor.IsDead && !actor.IsFighting)
            {
                if (actor.FleeLegs++ < MaxLegs && Flat(actor.Position!.Value - threat) < SafeDistance && WayOut(actor, threat) is { } way)
                {
                    actor.MovementTarget = way;
                    continue;
                }
                ResumeRoutines(actor, 0);
            }
            actor.Threat = null;
        }
    }

    // R3317: away from the threat, leaning to where the actor already looks, or the longest free way within 100 degrees of that.
    private Vector3? WayOut(QuestActor actor, Vector3 threat)
    {
        Vector3 at = actor.Position!.Value;
        Vector3 away = Unit(Unit(at - threat) + 0.75f * (actor.Direction ?? Vector3.Zero));
        if (Navigation is not { } navigation || away == Vector3.Zero) return null;
        foreach (float length in Legs)
            for (int step = 0; step < 9; step++)
            {
                float turn = (step + 1) / 2 * (step % 2 == 0 ? -1 : 1) * MathF.PI * 100 / 180 / 4;
                Vector3 goal = at + Vector3.Transform(away, Quaternion.CreateFromAxisAngle(Vector3.UnitY, turn)) * length;
                if (Flat(goal - threat) < Flat(at - threat) + length / 2 || !navigation.CanWander(goal)) continue;
                IReadOnlyList<Vector3> path = navigation.FindPath(at, goal);
                float walked = 0;
                for (int i = 0; i < path.Count; i++) walked += Vector3.Distance(i == 0 ? at : path[i - 1], path[i]);
                if (path.Count != 0 && walked < 1.5f * length) return goal;
            }
        return null;

        static Vector3 Unit(Vector3 vector)
        {
            vector.Y = 0;
            return vector.LengthSquared() < 1e-6f ? Vector3.Zero : Vector3.Normalize(vector);
        }
    }
}
