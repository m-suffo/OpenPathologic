using System.Numerics;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Runtime;

// ENG-83: what depends on whose campaign it is.
internal static class ProtagonistTests
{
    internal static void Names()
    {
        Check(Protagonist.OfBranch(1) == Protagonist.Haruspex && Protagonist.OfBranch(0) == Protagonist.Bachelor &&
            Protagonist.OfBranch(null) == Protagonist.Bachelor && Protagonist.OfBranch(2) == Protagonist.Klara &&
            Protagonist.OfBranch(3) == Protagonist.Bachelor);
        Check(MorningReport.TitleText(1, Protagonist.Bachelor) == 312 && MorningReport.TitleText(1, Protagonist.Haruspex) == 300);
        WorldStart world = World(Protagonist.Haruspex);
        world.Call("SetVariable", ["c_iWM_RealDayChange", 2]);
        world.Call("SetVariable", ["d1q01", 1000]);
        Check(MorningReport.Verdict(world) is { Text: 350 });
        world.Call("SetVariable", ["b1q01", 1000]);
        Check(MorningReport.Verdict(world) is { Text: 351 });
        foreach ((Protagonist hero, int mission) in new[] { (Protagonist.Bachelor, 30), (Protagonist.Haruspex, 562), (Protagonist.Klara, 567) })
        {
            var host = new ScriptHost(GameClock.NewGame(), _ => { });
            WorldStart own = World(hero);
            own.Quests = new QuestWorld(own, host, new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>(), _ => null, () => [], _ => { });
            own.Quests.Diary.IncludeMission();
            Check(own.Quests.Diary.Entries is [{ } entry] && entry.Id == mission);
        }
    }

    internal static void SceneNotices()
    {
        WorldStart world = World(Protagonist.Klara);
        Check(WorldStart.IsAbsent(world.FindSceneActor("second")));
        var notices = new List<string>();
        world.Quests = new QuestWorld(world, new ScriptHost(GameClock.NewGame(), _ => { }), new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>
        {
            ["listener.bin"] = (_, _) => new QuestScript(() => { }, notices.Add)
        }, _ => null, () => [], _ => { });
        object?[] actor = [null, "outdoor", "second", "listener.bin"];
        world.Call("AddBlankActor", actor);
        int missing = world.FindSceneActor("first");
        Check(WorldStart.IsAbsent(missing));
        world.TriggerSceneActor(missing, "ignored");
        Check(notices.Count == 0);
        int handle = world.FindSceneActor("second");
        Check(!WorldStart.IsAbsent(handle) && Equals(handle, actor[0]));
        world.TriggerSceneActor(handle, "loaded");
        Check(notices is ["loaded"]);
    }

    internal static void StreetStart()
    {
        WorldStart world = World(Protagonist.Haruspex);
        world.Call("Teleport", [1, WorldStart.OutdoorScene, Vector3.One, Vector3.UnitZ]);
        world.Call("AdvanceGameTime", [0.5f]);
        Check(world.Placement is { Scene: WorldStart.OutdoorScene } placement && placement.Position == Vector3.One && world.StartDelay == TimeSpan.FromMinutes(30));
        foreach (float hours in new[] { -1f, 24f, float.NaN })
            try
            {
                world.Call("AdvanceGameTime", [hours]);
                throw new InvalidOperationException("A bad time was accepted.");
            }
            catch (UnsupportedFormatException) { }
    }

    internal static void RoomTrader()
    {
        // ENG-85: his tavern's script counts the goods of a man whose talk runs in the room. Other actors still refuse.
        WorldStart world = World(Protagonist.Haruspex);
        QuestNatives? inn = null;
        world.Quests = new QuestWorld(world, new ScriptHost(GameClock.NewGame(), _ => { }), new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>
        {
            ["inn.bin"] = (_, n) => new QuestScript(() => inn = n)
        }, _ => null, () => [], _ => { })
        {
            IsRoomScript = script => script == "talker.bin"
        };
        world.Call("AddBlankActor", [null, "outdoor", "inn", "inn.bin"]);
        object?[] talker = [null, "outdoor", "talker", "talker.bin"], other = [null, "outdoor", "other", "other.bin"];
        world.Call("AddBlankActor", talker);
        world.Call("AddBlankActor", other);
        object?[] count = [null, 0];
        inn!.Method("GetItemCount", talker[0], count);
        Check(count[0] is 0);
        try
        {
            inn.Method("GetItemCount", other[0], count);
        }
        catch (UnsupportedFormatException) { return; }
        Check(false);
    }

    private static WorldStart World(Protagonist hero) =>
        new(new WorldDefinition("w.bin", new Dictionary<string, string>()), _ => [], _ => { }) { Hero = hero };

    private static void Check(bool condition)
    {
        if (!condition) throw new InvalidOperationException("Protagonist assertion failed.");
    }
}
