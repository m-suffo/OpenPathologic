using System.Numerics;
using OpenPathologic.Formats.Scenes;

namespace OpenPathologic.Runtime.Tests;

internal static class QuestMovementTests
{
    internal static void Follow()
    {
        var host = new ScriptHost(new GameClock(), _ => { });
        var world = new WorldStart(new WorldDefinition("test", new Dictionary<string, string>()), _ => [], host.Trace);
        QuestNatives? walker = null;
        var scripts = new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>
        {
            ["place"] = (_, n) => new QuestScript(() => n.Call("AddActor",
                [null, "walker", "outdoor", Vector3.Zero, Vector3.UnitX, "actor.xml"])),
            ["walk"] = (_, n) => new QuestScript(() => walker = n)
        };
        var quests = new QuestWorld(world, host, scripts, _ => "walk", () => [], host.Trace);
        world.Quests = quests;
        world.Call("AddBlankActor", [null, "outdoor", "quest", "place"]);
        QuestNatives actor = walker!;
        var target = new Vector3(100, 3, 50);
        quests.PlayerPosition = target;
        object?[] position = [null];
        actor.Method("GetPFPosition", world.FindActor("player"), position);
        object?[] path = [null, position[0]];
        actor.Call("FindPathTo", path);
        object?[] follow = [path[0], false, false, "walk", "run"];
        actor.Call("FollowPath", follow);
        Check(follow[2] is true && actor.Actor.MovementTarget == target);

        var midway = new Vector3(50, 1, 25);
        actor.Actor.UpdatePose(midway, new Vector3(2, 0, 0));
        actor.Call("GetPosition", position);
        Check(Equals(position[0], midway) && actor.Actor.MovementTarget == target);
        actor.Call("GetDirection", position);
        Check(Equals(position[0], Vector3.UnitX));
        actor.Actor.UpdatePose(target with { Y = 2 }, Vector3.UnitX);
        Check(actor.Actor.MovementTarget == null);
        actor.Call("FollowPath", follow);
        actor.Call("Stop", []);
        Check(actor.Actor.MovementTarget == null);

        actor.Call("RemoveActor", [actor.Actor.Handle]);
        try { actor.Actor.UpdatePose(Vector3.Zero, Vector3.UnitX); }
        catch (InvalidOperationException) { return; }
        throw new InvalidOperationException("Removed actor moved.");
    }

    private static void Check(bool condition)
    {
        if (!condition) throw new InvalidOperationException("Unexpected quest movement state.");
    }
}
