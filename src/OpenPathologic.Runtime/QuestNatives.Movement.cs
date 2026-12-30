using System.Globalization;
using System.Numerics;

namespace OpenPathologic.Runtime;

public sealed partial class QuestNatives
{
    // Where the actor goes: paths, speed and position.
    private bool TryMovementCall(string name, object?[] a)
    {
        switch (name, a.Length)
        {
            // No navigation graph or search radius yet. The script sleeps and retries on failure.
            case ("GetCameraFarDistance", 1) when Actor.IsDoberman:
                a[0] = 0f;
                break;
            case ("GetRandomPFPointInCircle", 4) when Actor.IsDoberman:
                a[3] = false;
                break;
            case ("GetCameraFarDistance", 1) when Actor.IsStroller:
                a[0] = _quests.WanderRadius;
                break;
            case ("GetRandomPFPointInCircle", 4) when Actor.IsStroller && a[1] is Vector3 centre && a[2] is float or int:
                Vector3? point = _quests.Navigation?.RandomPoint(centre, Convert.ToSingle(a[2], CultureInfo.InvariantCulture), _quests.StreetRandom,
                    // The three at the fire start on waste ground, with no pavement to keep to.
                    streetOnly: Actor.IsAmbient);
                a[0] = point;
                a[3] = point != null;
                break;
            case ("FindShiftedPathTo", 2) when Actor.IsStroller && a[1] is Vector3 goal && Actor.Position is { } here:
                a[0] = _quests.Navigation is { } navigation && (!Actor.IsAmbient || navigation.IsStreet(goal)) && navigation.FindPath(here, goal).Count > 0 ? new DirectPath(goal) : null;
                break;
            // The rats run about their cellar on its own graph (ENG-77). The radius is the street's hypothesis.
            case ("GetCameraFarDistance", 1) when Actor.IsHouseRat:
                a[0] = _quests.WanderRadius;
                break;
            case ("GetRandomPFPointInCircle", 4) when Actor.IsHouseRat && a[1] is Vector3 centre && a[2] is float or int:
                Vector3? spot = _quests.HouseNavigation?.RandomPoint(centre, Convert.ToSingle(a[2], CultureInfo.InvariantCulture), _flicker!);
                a[0] = spot;
                a[3] = spot != null;
                break;
            case ("FindShiftedPathTo", 2) when Actor.IsHouseRat && a[1] is Vector3 goal && Actor.Position is { } here:
                a[0] = _quests.HouseNavigation?.FindPath(here, goal).Count > 0 ? new DirectPath(goal) : null;
                break;
            // The street timer checks brightness only while walking. Without a light probe assume full light,
            // leaving the initial darkness flag unchanged (hypothesis, ENG-41j).
            case ("IsInWalkMode", 1) when Actor.IsAmbient && Actor.ScriptName == "grabitel.bin":
                a[0] = Actor.MovementTarget != null;
                break;
            // No directional clearance probe. The resident and the fugitive try both cones
            // before taking the script's blocked-retreat branch.
            case ("FindLongestDir", 6) when (Actor.IsCitizen || Actor.ScriptName == "quest_b1_03_doberman.bin") && a[2] is Vector3:
                a[0] = Vector3.Zero;
                a[1] = 0f;
                Record("FindLongestDir no route");
                break;
            case ("GetDirection", 1) when _actor.Direction is { } direction: a[0] = direction; break;
            // The butcher's chase uses the player's pathfinding position and a path handle.
            // Straight-line approximation: retain only the destination, with no obstacle search.
            case ("FindPathTo", 2) when a[1] is Vector3 target && float.IsFinite(target.LengthSquared()):
                a[0] = new DirectPath(target);
                break;
            case ("RotatePath", 2) when a[0] is DirectPath:
                a[1] = true; // The adapter turns toward the requested destination on its first step.
                break;
            case ("FollowPath", 3) when a[1] is bool && a[0] is DirectPath && _actor.Position != null:
            case ("FollowPath", 5) when a[0] is DirectPath && _actor.Position != null:
                Vector3 destination = ((DirectPath)a[0]!).Target;
                _actor.MovementTarget = destination;
                a[2] = true;
                Record($"FollowPath {Show(destination)}");
                break;
            case ("Stop" or "StopAsync", 0):
            case ("SetSpeed", 1) when a[0] is Vector3 speed && speed == Vector3.Zero:
                _actor.MovementTarget = null;
                Record(name);
                break;
            // Own position in scene units; the player's comes from the host (PlayerPosition).
            // GetPFPosition is read as the same point (the pathfinder's position; no separate navigation state yet).
            case ("GetPosition" or "GetPFPosition", 1):
                a[0] = _actor.Position ?? Vector3.Zero;
                if (RecordsSteps) Record($"{name} {Show(a[0])}");
                break;
            case ("ResetAAS", 0):
                Record(name);
                break;
            default:
                return false;
        }
        return true;
    }
}
