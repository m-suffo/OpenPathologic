using System.Numerics;
using OpenPathologic.Formats.Scenes;

namespace OpenPathologic.Runtime.Tests;

internal static class DiaryTests
{
    internal static void Entries()
    {
        var (quests, speaker) = Setup();
        object?[] root = [null];
        speaker.Call("GetDiaryRoot", root);
        object?[] lookup = [-1, null];
        speaker.Method("Find", root[0], lookup);
        Check(Equals(root[0], lookup[1]) && root[0] != null);
        object?[] heading = [null, 11, 2, 100];
        speaker.Call("CreateDiaryEntry", heading);
        Check(quests.Diary.Entries.Count == 0);
        speaker.Method("AddChild", root[0], [heading[0]]);
        object?[] category = [null];
        speaker.Method("GetCategory", heading[0], category);
        speaker.Call("SetDiarySection", category);
        Check(quests.Diary.SelectedSection == 2);
        // A different room receives the same world, including an entry whose text is unknown.
        ObjectNatives other = ObjectTests.Room([], quests.World).Find("box")!;
        lookup = [11, null];
        other.Method("Find", root[0], lookup);
        Check(Equals(heading[0], lookup[1]));
        object?[] child = [null, 12, 2, 101];
        other.Call("CreateDiaryEntry", child);
        other.Method("AddChild", lookup[1], [child[0]]);
        Check(quests.Diary.UpdateCount == 2 && quests.Diary.Entries is
            [{ Id: 11, Text: "Заметка", ParentId: -1 }, { Id: 12, Text: null, ParentId: 11, QuestId: 11 }]);
        other.Method("Remove", lookup[1], []);
        lookup = [12, child[0]];
        speaker.Method("Find", root[0], lookup);
        Check(lookup[1] == null && quests.Diary.Entries.Count == 0);
    }

    internal static void Marks()
    {
        var (quests, speaker) = Setup();
        object?[] result = [null];
        speaker.Method("GetMap", WorldStart.OutdoorScene, result);
        speaker.Method("AddMark", result[0], ["a", "POINT", 1, 100, 6f]);
        speaker.Method("AddMark", result[0], ["b", "absent", 3, 101, 7f]);
        MapMarkLocation[] marks = [.. quests.LocateMarks()];
        Check(marks.Length == 2 && marks[0].Position == Vector3.One && marks[0].Text == "Заметка" &&
            marks[1].Position == null && marks[1].Text == null);
        object?[] found = [null, "a"];
        speaker.Method("FindMark", result[0], found);
        speaker.Method("Remove", found[0], []);
        Check(quests.LocateMarks().Single().Mark.Name == "b");
    }

    internal static void Messages()
    {
        var (quests, speaker) = Setup();
        quests.World.Inventory = new Inventory(ItemCatalog.Parse(InventoryTests.ItemsXml), PlayerState.FromExtras("<Extras/>"), []);
        var values = new WorldVector("Int");
        values.Add(34);
        values.Add(2);
        speaker.Call("SendWorldWndMessage", [3, values]);
        speaker.Call("SendWorldWndMessage", [4, values]);
        speaker.Call("SendWorldWndMessage", [7, values]);
        Check(quests.ItemMessages is [{ Name: "bread", Delta: 2 }, { Name: "bread", Delta: -2 }] &&
            quests.World.Inventory.Log.Count == 0);
        // ENG-43j: every message with values reaches the one log, whoever sent it; a stat, a reputation and a text notice too.
        var seen = new List<int>();
        quests.WindowMessages.Sent += message => seen.Add(message.Code);
        var stat = new WorldVector("Float");
        stat.Add(-0.24f);
        var text = new WorldVector("Int");
        text.Add(400);
        speaker.Call("SendWorldWndMessage", [WindowMessageCode.Hunger, stat]);
        speaker.Call("SendWorldWndMessage", [WindowMessageCode.Reputation, stat]);
        speaker.Call("SendWorldWndMessage", [WindowMessageCode.ShowText, text]);
        speaker.Call("SendWorldWndMessage", ["not a code", stat]);
        Check(seen.SequenceEqual([12, 16, 200]) && quests.WindowMessages.Messages.Count == 6 &&
            Math.Abs(quests.WindowMessages.Messages[3].Number!.Value + 0.24) < 1e-6 &&
            quests.WindowMessages.Messages[5].Number == 400 && quests.WindowMessages.Messages[2].Number == 34 &&
            quests.ItemMessages.Count == 2);
    }

    internal static void ValuelessMessages()
    {
        // ENG-43u: SendWorldWndMessage(code) on the world's host lands in the same log, with no values, after those with values.
        var (quests, speaker) = Setup();
        var seen = new List<int>();
        quests.WindowMessages.Sent += message => seen.Add(message.Code);
        var stat = new WorldVector("Float");
        stat.Add(0.05f);
        quests.Host.SendWorldWndMessage(WindowMessageCode.ReputationRaised);
        speaker.Call("SendWorldWndMessage", [WindowMessageCode.Reputation, stat]);
        quests.Host.SendWorldWndMessage(WindowMessageCode.DayChanged);
        Check(seen.SequenceEqual([8, 16, 101]) && quests.WindowMessages.Messages is
            [{ Values.Count: 0, Number: null }, { Values.Count: 1 }, { Code: WindowMessageCode.DayChanged, Values.Count: 0 }]);
        // A host with no world keeps only its trace.
        var lines = new List<string>();
        new ScriptHost(GameClock.NewGame(), lines.Add).SendWorldWndMessage(WindowMessageCode.WaterFilled);
        Check(lines is ["SendWorldWndMessage 5"] && quests.WindowMessages.Messages.Count == 3);
    }

    private static (QuestWorld, ObjectNatives) Setup()
    {
        var host = new ScriptHost(GameClock.NewGame(), _ => { }, new Dictionary<int, string> { [100] = "Заметка" });
        var world = new WorldStart(new WorldDefinition("w", new Dictionary<string, string>()), _ => [], host.Trace);
        world.Quests = new QuestWorld(world, host, new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>(),
            _ => null, () => [new ScenePoint("point", Vector3.One, Vector3.UnitZ)], host.Trace);
        return (world.Quests, ObjectTests.Room([], world).Find("box")!);
    }

    private static void Check(bool condition)
    {
        if (!condition) throw new InvalidOperationException("Journal assertion failed.");
    }
}
