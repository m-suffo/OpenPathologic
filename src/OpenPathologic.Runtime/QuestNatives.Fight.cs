using System.Numerics;

namespace OpenPathologic.Runtime;

public sealed partial class QuestNatives
{
    // Fights, deaths and what the witnesses do.
    private bool TryFightCall(string name, object?[] a)
    {
        switch (name, a.Length)
        {
            case ("CanSee", 2) when Equals(a[1], ObjectRoom.PlayerHandle):
                a[0] = (Actor.IsCitizen || Actor.IsStroller) && _quests.CanSeePlayer?.Invoke(Actor) == true;
                Record($"CanSee player result={a[0]}");
                break;
            case ("Face", 1) when Actor.IsCitizen && Equals(a[0], ObjectRoom.PlayerHandle):
                Actor.IsAlarmed = true;
                if (Actor.Position is { } at && _quests.PlayerPosition is { } feet)
                {
                    Vector3 facing = (feet - at) with { Y = 0 };
                    if (facing != Vector3.Zero) Actor.Direction = Vector3.Normalize(facing);
                }
                Record("Face player");
                break;
            case ("IsDead", 1): a[0] = Actor.IsDead; break;
            case ("SignalDeath", 1) when Actor is { Health: 0, IsFightingPlayer: true, IsFighter: false } && Equals(a[0], ObjectRoom.PlayerHandle):
                Record("SignalDeath player");
                _quests.FinishCombat(Actor, playerWon: true);
                break;
            // A fighter the player brought to zero: the scripts of citizens and dobermans share the butcher's R1987 test.
            case ("SignalDeath", 1) when Actor is { Health: 0, IsFighter: true, IsDead: false } && a[0] is int killer:
                Record(killer == ObjectRoom.PlayerHandle ? "SignalDeath player" : $"SignalDeath {killer}");
                _quests.Combat.FinishFighter(Actor, killer);
                break;
            // Hypothesis: the killer's reputation falls by the amount (a death reports -0.1, a challenge -0.05). The victim and
            // the witness are the first two arguments; only the player's own reputation exists. player_danko.bin (handler 31) counts each
            // victim once, unless the fourth argument is true, as a death's is. Ours: a loaded game starts that list again.
            case ("ReportReputationChange", 3 or 4) when Equals(a[0], ObjectRoom.PlayerHandle) && a[2] is float delta &&
                _quests.World.Inventory is { } reputation:
                bool isNew = a[1] is not int victim || _quests.Wronged.Add(victim);
                if (!isNew && !(a.Length == 4 && a[3] is true)) break;
                reputation.State.Reputation = Math.Clamp(reputation.State.Reputation + delta, 0, 1);
                // Not through Record, which leaves the people of the street out.
                _quests.Record(FormattableString.Invariant($"{Actor.Name}: ReportReputationChange {delta:0.###} reputation={reputation.State.Reputation:0.###}"));
                // R3090 of player_danko.bin: the sound of the sign (nothing for zero), then the bar.
                if (delta == 0) break;
                _quests.WindowMessages.Send(delta > 0 ? WindowMessageCode.ReputationRaised : WindowMessageCode.ReputationLowered);
                var change = new WorldVector("Float");
                change.Add(delta);
                _quests.WindowMessages.Send(WindowMessageCode.Reputation, change);
                break;
            // Only the player has a reputation: between two others there is nothing to report.
            case ("ReportReputationChange", 3 or 4) when Actor.IsFighter:
                break;
            // Text, sender and scene. The cry of a street woman is answered (ENG-47a); "battle" and the like only leave a record.
            case ("BroadcastMessage", 3):
                Record($"BroadcastMessage {Show(a[0])}");
                if (a[0] is "killme" && a[1] is int sender && _quests.Get(sender) is { } crying) _quests.Combat.HearCry(crying);
                break;
            case ("SetDeathState", 0):
                Actor.IsDead = true;
                Actor.DiedAt = _quests.Now;
                Record(name);
                break;
            case ("RemoveRTEnvelope" or "RemoveEnvelope", 0):
                Record(name);
                break;
            // A thing on a table was taken: the residents who see the player answer as they do for a container (ENG-79).
            case ("BroadcastSteal", 2) when Equals(a[0], ObjectRoom.PlayerHandle) && a[1] is string robbed:
                Record($"BroadcastSteal scene={robbed} witnesses={string.Join(',', _quests.BroadcastSteal(robbed))}");
                break;
            // The butcher's entry; the only argument is a flag. Nothing is sensed here.
            case ("SensePlayerOnly", 1):
                Actor.SensesPlayer = WorldStart.Truth(a[0]);
                Record($"SensePlayerOnly {Show(a[0])}");
                break;
            // Two numbers (50, 40 in the citizen and doberman death handlers, between events 87 and 86).
            // Hypothesis: the size of the dead body's collision envelope. Nothing applies it yet; the call is recorded.
            case ("SetRTEnvelope", 2):
                Record($"SetRTEnvelope {Show(a[0])} {Show(a[1])}");
                break;
            default:
                return false;
        }
        return true;
    }
}
