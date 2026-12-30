using System.Globalization;
using System.Numerics;
using OpenPathologic.Formats;

namespace OpenPathologic.Runtime;

public sealed partial class QuestNatives
{
    // Conversations and cutscenes: the dialogue, the camera and where the actor looks.
    private bool TryTalkCall(string name, object?[] a)
    {
        switch (name, a.Length)
        {
            case ("CreateDialog", 1):
                _quests.Dialogue.Create();
                a[0] = _quests.Dialogue;
                break;
            case ("DoDialog", 1) when ReferenceEquals(a[0], _quests.Dialogue):
                _quests.OpenDialogue(_actor);
                Record(name);
                break;
            case ("StopDialog", 1) when ReferenceEquals(a[0], _quests.Dialogue):
                _quests.CloseDialogue();
                Record(name);
                break;
            case ("IsOverrideActive", 1):
                a[0] = false;
                break;
            // The head follows a target until released (ENG-41s). The offset is the target's eye height, so the aim is its eyes.
            case ("LookAsync", 3) when a[0] is int target && a[1] is "head" && a[2] is Vector3 offset:
                Actor.Look = new ActorLook(target, offset);
                Record($"LookAsync {string.Join(' ', a.Select(Show))}");
                break;
            case ("UnlookAsync", 1) when a[0] is "head":
                Actor.Look = null;
                Record($"UnlookAsync {Show(a[0])}");
                break;
            // Presentation only. Preserve the camera targets for comparison without starting the area cutscene.
            case ("StopWorld" or "ResumeWorld" or "CameraWaitForPlayFinish", 0):
            case ("CameraSwitchToNormal" or "LookAsyncCamera" or "UnlookAsync", 1):
            case ("Rotate" or "RotateAsync", 2):
            case ("CameraTransit" or "LookAsync", 3):
                if (name == "CameraTransit" && a is [Vector3 viewPlace, Vector3 viewLook, _]) _quests.TalkView = (viewPlace, viewLook);
                Record(a.Length == 0 ? name : $"{name} {string.Join(' ', a.Select(Show))}");
                break;
            case ("Rotate", 3) when a is [float, float, _]:
                a[2] = true;
                Record($"Rotate {Show(a[0])} {Show(a[1])}");
                break;
            // Standing eye heights in scene units from actor_heights.xml (the Extras of each model reference its node) for the current dialogue actors.
            case ("GetEyesHeight", 1):
                a[0] = _actor.Name switch
                {
                    "NPC_Spi4ka" => 144f, // NPC_Spi4ka.xml
                    "pers_patrool" => 180f,
                    "pers_birdmask" => 186f,
                    "pers_whitemask" => 172f,
                    "pers_butcher" => 193f,
                    "NPC_Rubin" => 195f, // NPC_Rubin.xml
                    "pers_morlok" => 140f, // actor_heights.xml Heights/Morlok, Worker, Gorbun and Salesman (ENG-33 D1-AC)
                    "pers_worker" => 158f,
                    "pers_gorbun" => 145f,
                    "pers_salesman" => 155f,
                    "pers_doberman" => 139f,
                    // The street citizens' models (ENG-41g): the same table, key = the model name without "pers_".
                    "pers_alkash" => 162f,
                    "pers_boy" => 129f,
                    "pers_dog" => 50f,
                    "pers_dohodyaga" => 162f,
                    "pers_girl" => 141f,
                    "pers_grabitel" => 180f,
                    "pers_littleboy" => 110f,
                    "pers_littlegirl" => 101f,
                    "pers_nudegirl" => 155f,
                    "pers_unosha" => 164f,
                    "pers_wasted_girl" => 156f,
                    "pers_wasted_male" => 169f,
                    "pers_woman" => 160f,
                    _ => throw new UnsupportedFormatException("Unknown actor eye height.")
                };
                break;
            case ("PlayMovie", 1) when _quests.Movie == null:
                _quests.Movie = Text(a[0]);
                Record($"PlayMovie {_quests.Movie}");
                break;
            // Voices move no lips here: the loop of a cutscene figure only waits.
            case ("lshPlayAnimation", 0): break;
            case ("CameraPlay", 1) when _quests.CameraMotion == null:
                _quests.CameraMotion = Text(a[0]);
                Record($"CameraPlay {_quests.CameraMotion}");
                break;
            case ("RegisterKeyCallback", 1) when _quests.CameraKey == null:
                _quests.CameraKey = Text(a[0]);
                Record($"RegisterKeyCallback {_quests.CameraKey}");
                break;
            case ("UnregisterKeyCallback", 1) when Text(a[0]) == _quests.CameraKey:
                _quests.CameraKey = null;
                Record($"UnregisterKeyCallback {a[0]}");
                break;
            // The end of cs_b1q01 leaves the player inside Notkin's warehouse (quest_b1_01_trigger 162 to 168).
            case ("Teleport", 4) when Equals(a[0], ObjectRoom.PlayerHandle) && a[1] is string arrival && a[2] is Vector3 landing && a[3] is Vector3 facing:
                _quests.RequestTeleport(new PlayerPlacement(arrival, landing, facing));
                Record($"Teleport {arrival} {Show(landing)}");
                break;
            case ("SetSepia", 2):
                _quests.Sepia = (Convert.ToSingle(a[0], CultureInfo.InvariantCulture), Convert.ToSingle(a[1], CultureInfo.InvariantCulture));
                Record(FormattableString.Invariant($"SetSepia {a[0]} {a[1]}"));
                break;
            case ("CameraSwitchToNormal", 0):
                _quests.CameraMotion = null;
                Record(name);
                break;
            default:
                return false;
        }
        return true;
    }
}
