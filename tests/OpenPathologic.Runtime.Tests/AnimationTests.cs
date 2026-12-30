using OpenPathologic.Formats.Scenes;

namespace OpenPathologic.Runtime.Tests;

internal static class AnimationTests
{
    internal static void Room()
    {
        var item = new SceneObject("actor", "a.xml", "a.bin", new Dictionary<string, int>(), new Dictionary<string, string>(), null, true);
        var records = new List<string>();
        var room = new ObjectRoom("room", new SceneObjects("room", [item]), [], records.Add);
        ObjectNatives actor = room.Find("actor")!;
        // Without an adapter nothing plays or ends: the wait is recorded and its continuation is dropped.
        bool early = false;
        actor.WaitForAnimEnd(() => early = true);
        if (early || !records.Any(r => r.EndsWith("Stub WaitForAnimEnd", StringComparison.Ordinal))) throw new InvalidOperationException();
        Check(actor.Animation, actor.Call, actor.WaitForAnimEnd);
        // The generated dialogue loop re-arms the wait from its own continuation: play, wait, replay until the flag is set.
        Action? end = null;
        int plays = 0;
        bool stop = false;
        actor.Animation.Requested = (name, _, resume) =>
        {
            if (name == "PlayAnimation") plays++;
            if (name == "WaitForAnimEnd") end = resume;
        };
        void Wait() => actor.WaitForAnimEnd(() =>
        {
            if (stop) return;
            actor.Call("PlayAnimation", ["all", "idle"]);
            Wait();
        });
        actor.Call("PlayAnimation", ["all", "idle"]);
        Wait();
        for (int i = 0; i < 3; i++) end!();
        stop = true;
        end!();
        if (plays != 4) throw new InvalidOperationException();
    }

    internal static void Quest()
    {
        var world = new WorldStart(new WorldDefinition("w.bin", new Dictionary<string, string>()), _ => [], _ => { });
        QuestNatives? script = null;
        world.Quests = new QuestWorld(world, new ScriptHost(new GameClock(), _ => { }),
            new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>
            {
                ["a.bin"] = (_, actor) => { script = actor; return new QuestScript(() => { }); }
            }, _ => null, () => [], _ => { });
        world.Call("AddBlankActor", [null, WorldStart.OutdoorScene, "actor", "a.bin"]);
        QuestNatives actor = script ?? throw new InvalidOperationException();
        bool record = false;
        actor.Animation.Requested = (name, args, _) => record = name == "PlayAnimation" && args.Length == 0;
        actor.Call("PlayAnimation", []);
        if (!record || !actor.Actor.IsAnimationRequested) throw new InvalidOperationException();
        Check(actor.Animation, actor.Call, actor.WaitForAnimEnd);
    }

    private static void Check(ScriptAnimation animation, Action<string, object?[]> call, Action<Action, object?[]> wait)
    {
        Action? finish = null;
        bool played = false;
        bool resumed = false;
        animation.Requested = (name, args, resume) =>
        {
            if (name == "PlayAnimation") played = args is ["all", "jump", 1];
            if (name == "HasAnimation") args[0] = args is [_, "all", "jump"];
            if (name == "WaitForAnimEnd" && args is [7]) finish = resume;
        };
        object?[] query = [null, "all", "jump"];
        call("HasAnimation", query);
        call("PlayAnimation", ["all", "jump", 1]);
        wait(() => resumed = true, [7]);
        if (!played || query[0] is not true || resumed || finish == null) throw new InvalidOperationException();
        finish();
        if (!resumed) throw new InvalidOperationException();
        finish = null;
        resumed = false;
        animation.Requested = (name, args, resume) =>
        {
            if (name == "WaitForAnimEnd" && args.Length == 0) finish = resume;
        };
        wait(() => resumed = true, []);
        if (resumed || finish == null) throw new InvalidOperationException();
        finish();
        if (!resumed) throw new InvalidOperationException();
    }
}
