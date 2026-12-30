using System.Numerics;
using OpenPathologic.Formats.Scenes;

namespace OpenPathologic.Runtime;

public sealed partial class QuestNatives
{
    // Finding, adding, telling and removing actors, and their scenes.
    private bool TryActorsCall(string name, object?[] a)
    {
        switch (name, a.Length)
        {
            case ("GetScene", 1): a[0] = _actor.Scene; break;
            case ("GetActiveScene", 1):
                a[0] = _actor.Scene;
                break;
            // The single argument is the result slot. Every script asks it as `IsLoaded()` after flagging a cleanup: when the
            // answer is false the actor removes itself now, otherwise the removal waits for the actor to unload (handler 6, see
            // QuestWorld.Unload). A live actor is loaded, except one that was told "cleanup" while the player is far away or in
            // another scene (ENG-33 D1-AD): the town is not resident while the player is indoors.
            // Answering by scene for every actor was refused: the init loops of d1q01_light then spin forever.
            case ("IsLoaded", 1):
                a[0] = !_actor.IsRemoved && !(_actor.IsCleanupRequested && _quests.IsUnloaded(_actor));
                if (RecordsSteps) Record($"IsLoaded result={a[0]}");
                break;
            // Whether the object is drawn. Recorded only: the corpses are static scene geometry the adapter cannot hide.
            case ("SetVisibility", 1):
                Record($"SetVisibility {WorldStart.Truth(a[0])}");
                break;
            case ("AddBlankActor", 4):
                _quests.World.Call(name, a);
                break;
            case ("GetMainOutdoorScene", 1): a[0] = WorldStart.OutdoorScene; break;
            case ("self", 1): a[0] = _actor.Kind == QuestActorKind.Scene ? _actor.Scene : _actor.Handle; break;
            // Name, result, position and optionally direction, in the interior whose script asks (ENG-77).
            case ("GetLocator", 3 or 4) when Actor.Kind == QuestActorKind.Scene:
                ScenePoint? place = GetLocator(Actor.Scene, Text(a[0]));
                a[1] = place != null;
                a[2] = place?.Position;
                if (a.Length == 4) a[3] = place?.Direction;
                break;
            case ("GetSceneByName", 2): a[0] = _quests.World.GetSceneByName(Text(a[1])); break;
            // Player and symbolic doors belong to the world; an outdoor actor wins when it has the name.
            case ("FindActor", 2):
                a[0] = _quests.Find(Text(a[1]))?.Handle ?? _quests.World.FindActor(Text(a[1]));
                break;
            // The target is an actor's handle or a scene key, whose script gets the text when it is imported (ENG-77).
            case ("Trigger", 2) when a[0] is int handle: _quests.Send(handle, Text(a[1])); break;
            case ("Trigger", 2) when a[0] is string scene:
                Record($"Trigger scene={scene} text={Text(a[1])}");
                _quests.SendScene(scene, Text(a[1]));
                break;
            case ("RemoveActor", 1):
                if (a[0] is int removed && Actor.Kind == QuestActorKind.Scene) _quests.Forget(removed);
                else if (a[0] is int other) _quests.Remove(other);
                a[0] = null;
                break;
            // Result, name, scene, position, direction, Extras (R283 and R291 of quest_d1_01).
            case ("AddActor", 6):
                a[0] = AddPlaced(QuestActorKind.Placed, Text(a[1]), Text(a[2]), (Vector3)a[3]!, (Vector3)a[4]!, Text(a[5]), null);
                break;
            // Result, type, scene, position, direction, Extras. R220 of quest_d1_01_trigger passes "scripted" and "fire.xml".
            case ("AddActorByType", 6):
                a[0] = AddPlaced(QuestActorKind.ByType, Text(a[1]), Text(a[2]), (Vector3)a[3]!, (Vector3)a[4]!, Text(a[5]), null);
                break;
            // Result, name, script, scene, position. The argument is not placed here: the script's animation moves the actor.
            case ("AddScriptedActor", 5):
            case ("AddScriptedActor", 6) when a[4] is Vector3 position && position == Vector3.Zero &&
                a[5] is Vector3 direction && direction == Vector3.UnitZ:
                a[0] = _quests.Add(new QuestActor(_quests.World.NewHandle(), Text(a[1]), QuestActorKind.Scripted, Text(a[3]))
                {
                    ScriptName = Text(a[2])
                });
                break;
            default:
                return false;
        }
        return true;
    }
}
