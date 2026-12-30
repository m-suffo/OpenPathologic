using System.Numerics;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Runtime;
using OpenPathologic.Runtime.Tests;

if (args is ["world-start" or "world-day1", var dataDirectory, ..])
{
    bool advance = args[0] == "world-day1";
    bool trace = args.Length > 2 && args[^1] == "--trace";
    int count = args.Length - (trace ? 1 : 0);
    if (count > 3) throw new ArgumentException("Expected a data directory, optional seed and optional --trace.");
    int seed = count == 3
        ? int.Parse(args[2], System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture) : 0;
    return WorldRun.Run(dataDirectory, seed, advance, trace || !advance);
}

if (args is ["weather-check"]) return WeatherTests.Imported();

if (args is ["guide-day1", var guideData]) return GuideDay1Run.Run(guideData);
if (args is ["eva-dialogue", var directory, ..])
    return DialogueRun.Run(directory, args[2..]);

if (args is ["npc-dialogue", var npcData, var npc, ..])
    return NpcRun.Dialogue(npcData, npc, args[3..]);

if (args is ["npc-text", var textData, ..])
    return NpcRun.Texts(textData, args[2..]);

if (args is ["day1-npcs", var npcsData])
    return NpcRun.Day1(npcsData);

if (args is ["scene-coverage", var sceneCoverageData])
    return SceneCoverageRun.Run(sceneCoverageData);

if (args is ["street-citizens", var streetData])
    return StreetRun.Run(streetData);

if (args is ["import-coverage", var coverageData])
    return ImportCoverageRun.Run(coverageData);

if (args is ["day1-quests", var day1QuestsData, ..])
{
    var replies = new List<string>();
    for (int i = 2; i + 1 < args.Length; i++)
        if (args[i] == "--replies") replies.Add(args[i + 1]);
    return QuestDay1Run.Run(day1QuestsData, replies);
}

if (args is ["b1-quests", var burahData, .. var burahOptions]) return BurahDay1Run.Run(burahData, burahOptions);

if (args is ["d1q01", var questData, ..])
{
    bool questTrace = args[^1] == "--trace";
    var sends = new List<string>();
    for (int i = 2; i + 1 < args.Length; i++)
        if (args[i] == "--send") sends.Add(args[i + 1]);
    return QuestRun.Run(questData, sends, questTrace);
}

if (args is ["town-extras", var extrasData, var extrasFilter])
    return TownActorsRun.Extras(extrasData, extrasFilter);

if (args is ["town-points", var pointsData, var pointsScene, var pointsFilter])
    return TownActorsRun.Points(pointsData, pointsScene, pointsFilter);

if (args is ["town-actors", var townData, ..])
    return TownActorsRun.Run(townData, args.Length == 3 ? args[2] : "city_danko.osc");

if (args is ["citizen-combat", var combatData])
    return CitizenCombatRun.Run(combatData);

if (args is ["inventory-audit", var inventoryData])
    return InventoryRun.Run(inventoryData);

if (args is ["room-objects", var objectData])
    return ObjectRun.Run(objectData);

int passed = 0;
int failed = 0;
Test("the statistics of the frames", MeasureTests.Frames);
Test("the test for other computers fits in its time", MeasureTests.Plan);
Test("the log of the test compares the presets and the settings", MeasureTests.Log);
Test("the log of the test says what the draw distances cost", MeasureTests.Distance);
Test("a load is not a hang, however long after a measure", MeasureTests.Hang);
Test("a part that broke goes on without repeating", MeasureTests.Restart);
Test("the log says where the seconds of the first way out went", MeasureTests.FirstStreet);
Test("the log of a test cut at the start", MeasureTests.EmptyLog);
Test("the log says which card was used and nobody's name", MeasureTests.Hardware);
Test("rain, thunder and dry recovery survive reload", WeatherTests.Rain);
Test("weather follows the saved clock through a transition", WeatherTests.Schedule);
Test("the sun crosses from east to west and is highest at midday", WeatherTests.Sun);
Test("frame time is independent of frame rate and debug advances", GameClockTests.FrameRates);
Test("running clock dispatches once across midnight", GameClockTests.Midnight);
Test("frame duration rejects invalid deltas and resets fractional ticks", GameClockTests.FrameInput);
Test("clock rolls over midnight", () =>
{
    var clock = new GameClock();
    clock.Set(3, new TimeOnly(23, 45));
    clock.Advance(TimeSpan.FromMinutes(30));
    Check(clock.Day == 4 && clock.TimeOfDay == new TimeOnly(0, 15));
    Throws<ArgumentOutOfRangeException>(() => clock.Set(0, default));
    Throws<ArgumentOutOfRangeException>(() => clock.Advance(TimeSpan.FromMinutes(-1)));
});

Test("new game starts at 06:00 and an hourly grid skips only earlier hours", () =>
{
    GameClock clock = GameClock.NewGame();
    Check(clock.Day == 1 && clock.TimeOfDay == new TimeOnly(6, 0) && clock.Elapsed == TimeSpan.FromHours(6));
    var host = new ScriptHost(clock, _ => { });
    var calls = new List<(int, float)>();
    // Same shape as R8954: skip hours strictly below GetGameTime, then arm the rest.
    host.Run(new SceneScript(() =>
    {
        for (int hour = 0; hour < 24; hour++)
            if (hour >= host.GetGameTime()) host.SetTimeEvent(32768 + hour, hour);
    }, (id, time) => calls.Add((id, time))));
    Check(calls is [(32774, 6)] && host.PendingEventCount == 17);
    host.Advance(TimeSpan.FromHours(4));
    Check(calls is [_, (32775, 7), (32776, 8), (32777, 9), (32778, 10)] && host.GetGameTime() == 10);
});

Test("time order, equal times and repeated IDs", () =>
{
    var host = new ScriptHost(new GameClock(), _ => { });
    var calls = new List<(int, float)>();
    host.Run(new SceneScript(() =>
    {
        host.SetTimeEvent(8, 4);
        host.SetTimeEvent(7, 2.5f);
        host.SetTimeEvent(2, 2.5f);
        host.SetTimeEvent(7, 0);
    }, (id, time) =>
    {
        Check(host.GetGameTime() == time);
        calls.Add((id, time));
    }));
    Check(calls is [(7, 0)]);
    host.Advance(TimeSpan.FromHours(2.5));
    Check(calls is [(7, 0), (7, 2.5f), (2, 2.5f)]);
    host.Advance(TimeSpan.FromHours(3));
    Check(calls is [_, _, _, (8, 4)] && host.GetGameTime() == 5.5f);
});

Test("re-arm during dispatch including a tie", () =>
{
    var host = new ScriptHost(new GameClock(), _ => { });
    var order = new List<int>();
    host.Run(new SceneScript(() =>
    {
        host.SetTimeEvent(1, 1);
        host.SetTimeEvent(2, 1);
    }, (id, time) =>
    {
        order.Add(id);
        if (id == 1) host.SetTimeEvent(3, time);
        if (id == 3 && time < 3) host.SetTimeEvent(3, time + 1);
    }));
    host.Advance(TimeSpan.FromHours(3));
    Check(order is [1, 2, 3, 3, 3]);
    host.SetTimeEvent(4, 1);
    host.Advance(TimeSpan.Zero);
    Check(order is [1, 2, 3, 3, 3, 4] && host.GetGameTime() == 3);
    Throws<MalformedDataException>(() => host.SetTimeEvent(1, float.NaN));
});

Test("late events keep clock time and select the callback timestamp independently", () =>
{
    ReadOnlySpan<bool> modes = [false, true];
    foreach (bool current in modes)
    {
        var clock = new GameClock();
        clock.Set(1, new TimeOnly(8, 0));
        var host = new ScriptHost(clock, _ => { }) { UseCurrentTimeForLateEvents = current };
        var calls = new List<(int, float, float)>();
        host.Run(new SceneScript(() =>
        {
            host.SetTimeEvent(1, 8);
            host.SetTimeEvent(2, 6);
        }, (id, time) => calls.Add((id, time, host.GetGameTime()))));
        Check(calls is [(2, var timestamp, 8), (1, 8, 8)] && timestamp == (current ? 8 : 6));
    }
});

Test("advancing over a scheduled message resolves both texts at delivery", () =>
{
    var strings = new Dictionary<int, string> { [11] = "subject", [12] = "body" };
    var host = new ScriptHost(new GameClock(), _ => { }, strings);
    host.Run(new SceneScript(() => host.SetTimeEvent(7, 10), (_, time) => host.AddMessage(11, 12, time)));
    host.Advance(TimeSpan.FromMinutes(599));
    Check(host.Messages.Count == 0);
    host.Advance(TimeSpan.FromHours(1));
    Check(host.Messages is [ScriptMessage(11, 12, 10, "subject", "body")]);
    Check(host.AddMessage(11, 13, 11) == 2 && host.Messages[1].SecondText == null);
});

Test("bounded zero-delay recurrence", () =>
{
    var host = new ScriptHost(new GameClock(), _ => { });
    Throws<UnsupportedFormatException>(() => host.Run(new SceneScript(
        () => host.SetTimeEvent(3, 0), host.SetTimeEvent)));
});

Test("callback failure propagates at its due time", () =>
{
    var host = new ScriptHost(new GameClock(), _ => { });
    host.Run(new SceneScript(() => host.SetTimeEvent(1, 2),
        (_, _) => throw new UnsupportedFormatException("Synthetic failure.")));
    Throws<UnsupportedFormatException>(() => host.Advance(TimeSpan.FromHours(5)));
    Check(host.GetGameTime() == 2);
});

Test("sink receives trace and messages", () =>
{
    var lines = new List<string>();
    var host = new ScriptHost(new GameClock(), lines.Add);
    host.Run(new SceneScript(() =>
    {
        host.Trace("hello");
        Check(host.AddMessage(3, 4, 5.5f) == 1);
        host.SendWorldWndMessage(2);
        host.Hold();
    }));
    Check(lines is ["hello", "AddMessage 3 4 5.5", "SendWorldWndMessage 2", "Hold"]);
});

Test("world XML selects the script and only the requested local routine", TranspilerTests.World);
Test("world services preserve both teleport vectors and the selected ISC", () =>
{
    var point = new ScenePoint("pad", new Vector3(13, 5, -7), Vector3.UnitX);
    var world = new WorldDefinition("start.bin", new Dictionary<string, string> { ["lab"] = "variant.isc" });
    var lines = new List<string>();
    var host = new ScriptHost(new GameClock(), lines.Add);
    var services = new WorldStart(world, path =>
    {
        Check(path == "variant.isc");
        return [point];
    }, host.Trace);
    host.Run(new SceneScript(() =>
    {
        int handle = services.FindActor("player");
        string scene = services.GetSceneByName("lab")!;
        ScenePoint found = services.GetLocator(scene, "PAD")!;
        services.Teleport(handle, scene, found.Position, found.Direction);
    }));
    Check(services.Placement == new PlayerPlacement("variant.isc", point.Position, point.Direction));
    Check(lines.Count == 4 && host.Clock.Day == 1 && host.GetGameTime() == 0);
    Throws<UnsupportedFormatException>(() => services.Teleport(1, "variant.isc", point.Position, point.Direction));
});

Test("missing actor, scene or locator cannot supply a placement", () =>
{
    var world = new WorldDefinition("a.bin", new Dictionary<string, string> { ["hall"] = "h.isc" });
    var services = new WorldStart(world, _ => [], _ => { });
    Check(services.GetSceneByName("absent") == null && services.GetLocator("h.isc", "absent") == null);
    int absent = services.FindActor("absent");
    Check(absent == 0);
    Throws<UnsupportedFormatException>(() => services.Teleport(absent, "h.isc", Vector3.Zero, Vector3.UnitZ));
    Throws<UnsupportedFormatException>(() => services.Teleport(services.FindActor("player"), "x.isc", Vector3.Zero, Vector3.UnitZ));
    var point = new ScenePoint("pad", Vector3.Zero, Vector3.UnitX);
    Throws<UnsupportedFormatException>(() => WorldStart.FindLocator([point, point], "pad"));
    Check(services.Placement == null);
});

Test("world entry, time handler and reached routines are emitted", TranspilerTests.WorldEntry);
Test("start leaves due events pending and lists them in order", () =>
{
    var host = new ScriptHost(new GameClock(), _ => { });
    var calls = new List<int>();
    host.Start(new SceneScript(() =>
    {
        host.SetTimeEvent(4, 2);
        host.SetTimeEvent(3, 0);
        host.SetTimeEvent(5, 2);
    }, (id, _) => calls.Add(id)));
    Check(calls.Count == 0 && host.PendingEventCount == 3);
    Check(host.PendingEvents is [(3, var zero), (4, _), (5, _)] && zero == TimeSpan.Zero);
    Throws<InvalidOperationException>(() => host.Run(new SceneScript(() => { })));
    host.Advance(TimeSpan.FromHours(2));
    Check(calls is [3, 4, 5] && host.PendingEventCount == 0);
});

Test("world natives record variables, vectors and markers", () =>
{
    var world = new WorldDefinition("w.bin", new Dictionary<string, string> { ["hall"] = "h.isc" });
    var lines = new List<string>();
    var services = new WorldStart(world, _ => throw new InvalidOperationException("No load expected."), lines.Add);
    object?[] Call(string name, params object?[] args)
    {
        services.Call(name, args);
        return args;
    }
    Call("SetVariable", "branch", 0);
    Check(Call("GetVariable", "branch", null)[1] is 0 && Call("GetVariable", "absent", 5)[1] is 0);
    Check(services.Variables.Count == 1);
    Call("SetSaveProperty", 0, 0);
    var vector = (WorldVector)Call("CreateStringVector", [null])[0]!;
    services.Method("add", vector, ["a"]);
    services.Method("add", vector, ["b"]);
    object?[] size = [null];
    services.Method("size", vector, size);
    object?[] item = [null, 1];
    services.Method("get", vector, item);
    services.Method("set", vector, [0, "c"]);
    object?[] first = [null, 0];
    services.Method("get", vector, first);
    Check(size[0] is 2 && item[0] is "b" && first[0] is "c" && vector.Kind == "String");
    var floats = (WorldVector)Call("CreateFloatVector", [null])[0]!;
    services.Method("resize", floats, [3]);
    Check(floats.Count == 3 && floats.Get(2) is 0f);
    services.Method("clear", floats, []);
    Check(floats.Count == 0 && ((WorldVector)Call("CreateObjectVector", [null])[0]!).Kind == "Object");
    Check(Call("GetMainOutdoorScene", [null])[0] is WorldStart.OutdoorScene);
    object?[] found = ["pt_x", null];
    services.Method("GetLocator", WorldStart.OutdoorScene, found);
    Check(found[1] is false);
    int first2 = (int)Call("AddBlankActor", null, "outdoor", "q", "q.bin")[0]!;
    int second = (int)Call("AddScriptedActor", null, "n", "s.bin", "outdoor", Vector3.Zero)[0]!;
    Check(first2 > 1 && second == first2 + 1 && Call("RemoveActor", second)[0] == null);
    Call("Trigger", 1, "go");
    Call("ReplaceScene", "h.isc", "s_h.isc");
    string? rung = null;
    services.SoundRequested = key => rung = key;
    Call("PlaySound", "kolokol");
    Check(rung == "kolokol");
    Call("UnlockAchievement", "A");
    int root = (int)Call("GetDiaryRoot", [null])[0]!;
    object?[] parent = [-1, null];
    services.Method("Find", root, parent);
    Check(parent[1] is int);
    Check(!services.IsGameOver);
    Call("GameOver", "fail.xml");
    Check(services.IsGameOver);
    Check(lines.Contains("SetVariable branch=0") && lines.Contains("Trigger actor=1 text=go") &&
        lines.Contains("ReplaceScene h.isc s_h.isc") && lines.Contains("PlaySound kolokol"));
    Throws<UnsupportedFormatException>(() => services.Call("Unknown", []));
    Throws<UnsupportedFormatException>(() => services.Call("SetVariable", ["only"]));
    Throws<UnsupportedFormatException>(() => services.Method("push", vector, [1]));
    Throws<UnsupportedFormatException>(() => services.Method("GetLocator", "unknown.isc", ["p", null]));
});

Test("map cleanup skips missing marks and removes all present names", () =>
{
    var services = new WorldStart(new WorldDefinition("w.bin", new Dictionary<string, string>()), _ => [], _ => { });
    object?[] map = [null];
    services.Method("GetMap", WorldStart.OutdoorScene, map);
    for (int i = 0; i < 19; i++)
        services.Method("AddMark", map[0], [$"m{i}", "point", 3, 42, 16f]);
    Check(services.Marks.Count == 19 && services.Marks["m0"] == new MapMark("m0", "point", 3, 42, 16));
    object?[] find = [null, null];
    for (int i = 0; i <= 19; i++)
    {
        find[1] = $"m{i}";
        services.Method("FindMark", map[0], find);
        if (i < 19) services.Method("Remove", find[0], []);
    }
    Check(find[0] == null && services.Marks.Count == 0);
    Throws<UnsupportedFormatException>(() => services.Method("Remove", null, []));
});

Test("door state requests and diary removal are recorded", () =>
{
    var lines = new List<string>();
    var services = new WorldStart(new WorldDefinition("w.bin", new Dictionary<string, string>()), _ => [], lines.Add);
    int door = services.FindActor("hall@door1");
    Check(door > 1 && services.FindActor("hall@door1") == door);
    services.Method("SetProperty", door, ["locked", false]);
    Check(lines.Contains("Door hall@door1 locked=False"));
    object?[] node = [2, null];
    services.Method("Find", 1, node);
    services.Method("Remove", node[1], []);
    Check(lines.Contains($"DiaryRemove node={node[1]}"));
    Throws<UnsupportedFormatException>(() => services.Method("Remove", door, []));
});

Test("integer time split and flag setting reject unrelated operand types", () =>
{
    Check(Equals(WorldStart.Divide(23.99f, 24, 0), 0) && Equals(WorldStart.Divide(25, 24, 0), 1));
    Check(Equals(WorldStart.Divide(3f, 2, 0f), 1.5f) && Equals(WorldStart.Divide(1, 0, 0f), 0f));
    Check(WorldStart.CombineFlags(9, 8) == 9 && WorldStart.CombineFlags(2, 8) == 10);
    Throws<UnsupportedFormatException>(() => WorldStart.Divide(10, 0, 0));
    Throws<UnsupportedFormatException>(() => WorldStart.Divide("text", 2, 0f));
    Throws<UnsupportedFormatException>(() => WorldStart.CombineFlags(Vector3.UnitX, Vector3.UnitY));
});

Test("seeded random source is reproducible and bounded", () =>
{
    var world = new WorldDefinition("w.bin", new Dictionary<string, string>());
    int[] Draw(int seed)
    {
        var services = new WorldStart(world, _ => [], _ => { }, seed);
        var values = new List<int>();
        for (int i = 0; i < 20; i++)
        {
            object?[] r = [null, 16];
            services.Call("irand", r);
            object?[] pick = [null, 1, 0, 2, 10, 20, 30];
            services.Call("RandOneOf", pick);
            values.Add((int)r[0]!);
            values.Add((int)pick[0]!);
        }
        return [.. values];
    }
    int[] a = Draw(7), b = Draw(7);
    Check(a.SequenceEqual(b) && a.Where((_, i) => i % 2 == 0).All(v => v is >= 0 and < 16) &&
        a.Where((_, i) => i % 2 == 1).All(v => v is 10 or 30));
    Check(new WorldStart(world, _ => [], _ => { }, 7).Seed == 7);
});

Test("opcode 60 leaves the threshold out, 62 includes it, and both reject non-numeric operands", () =>
{
    Check(!WorldStart.Greater(0f, 0) && WorldStart.Greater(0.01f, 0));
    Throws<UnsupportedFormatException>(() => WorldStart.Greater(null, 0));
    Check(WorldStart.GreaterOrEqual(0.7f, 0.7f) && !WorldStart.GreaterOrEqual(0.69f, 0.7f));
    Check(WorldStart.GreaterOrEqual(0.1f, 0) && WorldStart.GreaterOrEqual(1, 0.5f));
    Throws<UnsupportedFormatException>(() => WorldStart.GreaterOrEqual(null, 0));
    Throws<UnsupportedFormatException>(() => WorldStart.GreaterOrEqual(1f, "1"));
});

Test("world operator helpers follow the D1-B evidence", () =>
{
    Check(WorldStart.Add(16384, 3) is 16387 && WorldStart.Add("pt_bull", 17) is "pt_bull17" &&
        WorldStart.Add("", "a.isc") is "a.isc" && WorldStart.Add(1, 0.5f) is 1.5f);
    Check(WorldStart.Multiply(24, 11) is 264 && WorldStart.Multiply(1f, 3) is 3f);
    Check(WorldStart.Subtract(16390, 16384) is 6 && WorldStart.Remainder(30, 24) is 6 && WorldStart.Remainder(0f, 24) is 0f);
    Check(WorldStart.Same(1, 1f) && !WorldStart.Same("a", "A") && WorldStart.Same(null, null));
    Check(!WorldStart.Truth(null) && !WorldStart.Truth(0) && WorldStart.Truth(2) && WorldStart.Truth(new WorldVector("Int")));
    Check(WorldStart.IsAbsent(null) && WorldStart.IsAbsent(0) && !WorldStart.IsAbsent(1) && !WorldStart.IsAbsent("outdoor"));
    Throws<DivideByZeroException>(() => WorldStart.Remainder(1, 0));
});

Test("unproven forms and runaway loops fail by name", () =>
{
    var lines = new List<string>();
    var services = new WorldStart(new WorldDefinition("w.bin", new Dictionary<string, string>()), _ => [], lines.Add);
    try
    {
        services.Unproven(12, 62);
        Check(false);
    }
    catch (UnsupportedFormatException error)
    {
        Check(error.Message.Contains("62", StringComparison.Ordinal) && error.Message.Contains("12", StringComparison.Ordinal));
    }
    Check(lines is [var line] && line.Contains("Unproven", StringComparison.Ordinal));
    Throws<UnsupportedFormatException>(() =>
    {
        while (true) services.Loop();
    });
});

Test("a conversation that opens as another closes keeps the order of what waits", ObjectTests.DialogueChain);
Test("a talk that replaces the script's lines ends with any reply and is said once", ObjectTests.DialogueInstead);
Test("dialogue resolves metadata and dispatches choices before returning", ObjectTests.DialogueNatives);
Test("dialogue shares world variables, map and door handles", ObjectTests.DialogueEffects);
Test("object animation descriptors, query and continuation", AnimationTests.Room);
Test("quest animation record and named playback", AnimationTests.Quest);
Test("dialogue presentation stubs log calls", ObjectTests.DialogueStubs);
Test("NPC dialogue requests reach the world and outdoor quest actors", NpcTests.WorldNatives);
Test("only player entry sends the area name to the named object", NpcTests.ActorTrigger);
Test("object messages limit recursion and preserve quest delivery", NpcTests.ObjectMessages);
Test("dialogue return value is set and read", NpcTests.ReturnValue);
Test("quest actor and room object handles may not collide", NpcTests.QuestHandleCollision);
Test("NPC world requests need a world", NpcTests.NoWorld);
Test("scene reader finds characters and trigger areas", NpcInteriorTests.Reader);
Test("a room takes a late object and its text table", NpcInteriorTests.LateObject);
Test("room object Extras are read through the scene chain", ObjectTests.Reader);
Test("interior links, voice references and beds use separate bindings", ObjectTests.InteriorLinks);
Test("room object natives record requests and keep door and property state", ObjectTests.Natives);
Test("outdoor door inheritance and missing targets", ObjectTests.Entrances);
Test("the town read keeps street bins besides entrances", ObjectTests.TownBins);
Test("shared door locks, scene lookup and NPC lock messages", ObjectTests.DoorNatives);
Test("exit door: outdoor locator, opcode 88 probe and the player teleport request", ObjectTests.ExitNatives);
Test("room object factories bind the entry and the use handler", TranspilerTests.Objects);
Test("object text handlers share group slots and require one string", TranspilerTests.ObjectReceive);
Test("a first meeting runs before the day's conversation and sets its mark", TranspilerTests.FirstMeeting);
Test("a first meeting in a routine of its own runs before the day tests", TranspilerTests.CalledFirstMeeting);
Test("NPC dialogue groups bind separate waits and compare the resumed result", TranspilerTests.DialogueTriplets);
Test("NPC dialogue rejects a group index with a matching low byte", TranspilerTests.InvalidDialogueTriplet);
Test("NPC receive helpers share the use gate independently of replies", TranspilerTests.NpcReceive);
Test("runtime target and nonempty refusal", TranspilerTests.Generate);
Test("unsupported native fails by name", TranspilerTests.Unknown);
Test("NPC dialogue layout is derived from the script and refused when absent", TranspilerTests.NpcLayout);
Test("a looped figure without handlers and a group value handed to a method are emitted", TranspilerTests.FigureForms);
Test("a shopkeeper's comparisons with its group are emitted", TranspilerTests.ShopForms);
Test("quest factory binds the entry, the text handler and group slots", TranspilerTests.Quests);
Test("quest natives add, find, trigger and remove outdoor actors", QuestTests.Natives);
Test("quest world sound message forwards its second string", QuestTests.WorldSound);
Test("a played game traces its requests without keeping them", QuestTests.UnkeptRequests);
Test("area camera wait resumes once on completion or registered skip", QuestTests.Camera);
Test("a scene script plays its camera, music and video once", QuestTests.SceneVisit);
Test("quest finish text writes the diary and removes its actors", QuestTests.Finish);
Test("diary attachment, section, shared lookup and subtree removal", DiaryTests.Entries);
Test("map locations, missing references and removal", DiaryTests.Marks);
Test("item messages preserve direction without changing inventory", DiaryTests.Messages);
Test("window messages without values reach the world's log", DiaryTests.ValuelessMessages);
Test("item use sends its window message to the shared log", ItemUseTests.WindowLog);
Test("a timed item script runs on with the game clock and counts sleeping hours", ItemUseTests.Timed);
Test("a timed item script may wait past the loop budget of one frame", ItemUseTests.TimedLoopBudget);
Test("trigger area reads a type 11 volume and tests points", QuestTests.Area);
Test("quest vector operations preserve scalar forms and reject zero lengths", QuestHandlerTests.Vectors);
Test("quest actor use waits for replies and dispatch targets a live handle", QuestHandlerTests.Use);
Test("melee range, miss, cooldown and starting scalpel", CombatTests.Reach);
Test("worn clothes add their fixed physical armour to the damage the player takes (provisional)", CombatTests.WornArmor);
Test("melee follows the equipped weapon and falls back to the punch", CombatTests.Equipment);
Test("blows from behind, the block and the knife", CombatTests.Weapons);
Test("the revolver's drum, reload and shot", CombatTests.Revolver);
Test("the bullet of the rifle, the pellets of the shotgun and their rounds", CombatTests.Guns);
Test("the head, a bullet that goes on and the wear of the weapons", CombatTests.Wear);
Test("melee fists, single death event and cancellation", CombatTests.Victory);
Test("melee obstruction, player death and script continuation", CombatTests.Defeat);
Test("player death from the stats, the killer's blow and god_mode", CombatTests.StatsDeath);
Test("melee rejects invalid Extras", CombatTests.InvalidExtras);
Test("a citizen fights back, dies by the player's fists and leaves a corpse that trades its stock", FighterTests.CitizenBrawl);
Test("no save while somebody falls dead", FighterTests.NoSaveWhileFalling);
Test("a hard landing hurts, a victim costs reputation once", FighterTests.FallAndReputation);
Test("a citizen fighter kills the player after ten blows", FighterTests.CitizenKillsPlayer);
Test("dobermans leave alone who does not strike them, then run at the player, bite, stop behind walls and die", FighterTests.Dobermans);
Test("men who hear a woman cry out kill her and then go back to their business", FighterTests.MenAttackTheWoman);
Test("a removed figure stays until the player cannot see it", QuestTownActorTests.RemovalWaitsForUnload);
Test("fighter registration validates Extras and keeps a held health", FighterTests.RegisterRules);
Test("quest combat waits for the host outcome and the death handler follows", QuestHandlerTests.Combat);
Test("quest movement reports grounded poses, arrival and cancellation", QuestMovementTests.Follow);
Test("a shot sends the women running and makes the men look", NavigationTests.Fright);
Test("navigation takes the linked route around a corner", NavigationTests.Corner);
Test("navigation follows only scene references and rejects unsafe data paths", NavigationTests.References);
Test("navigation rejects disconnected targets and chooses the matching floor", NavigationTests.Floors);
Test("quest actor emission binds use and typed events and computes distance", QuestHandlerTests.Emission);
Test("actor scripts wait on a scheduler and stop alone on an unmodelled native", ActorScriptTests.Scheduler);
Test("actor timers repeat until killed and end with the actor", ActorScriptTests.Timers);
Test("a rearmed actor resumes once on the explicit timer signal", ActorScriptTests.TimerHold);
Test("actor natives: geometry, random, positions and model clips", ActorScriptTests.Natives);
Test("actor scripts of several groups compile to routines that wait", ActorScriptTests.Emission);
Test("fire and guardhouse actors answer the eye height their dialogue scripts query", QuestTownActorTests.EyeHeights);
Test("street citizen models answer the eye height their use handler queries", QuestTownActorTests.StreetEyeHeights);
Test("an actor told to clean up is not loaded while the player is in another scene", QuestTownActorTests.IsLoadedAfterCleanup);
Test("tutorial masks get the unload handler once per absence of the player", QuestTownActorTests.TutorialMasksUnload);
Test("the running Morlok is gone once the player has entered another house", QuestTownActorTests.RunnerUnloads);
Test("the gate pair and the figures at the fire leave out of sight", QuestTownActorTests.LeftoversLeaveUnseen);
Test("a name shared by two actors finds the newer one", QuestTownActorTests.FindPrefersTheNewest);
Test("scene-declared actors are placed once and keep their time events to themselves", QuestTownActorTests.SceneDeclaredActors);
Test("the world start places the Termite Mound guards from the town points", QuestTownActorTests.WorldStartGuards);
Test("the food on the graves is taken once, saved and put back only where it is missing", QuestTownActorTests.GraveFood);
Test("actor events share the world clock and preserve ties across sleep", QuestCitizenTests.TimeEvents);
Test("only visible residents of the same house receive stocked furniture thefts", QuestCitizenTests.Witnesses);
Test("citizen voice and death sounds use actor keys and scene offsets", QuestCitizenTests.Sounds);
Test("the bonfire asks for a sound that repeats", QuestCitizenTests.BonfireLoop);
Test("object sets remember actor handles independently", QuestTests.ObjectSets);
Test("object sets reject invalid handles and arities", QuestTests.InvalidObjectSets);
Test("the world's region requests are kept as a table", QuestStreetTests.RegionTable);
Test("a wide grassy yard is excluded and routes prefer pavement", NavigationTests.Pavement);
Test("a yard behind a narrow gap is not street and routes avoid it", NavigationTests.Streets);
Test("street citizens follow the region table around the player", QuestStreetTests.Population);
Test("a street citizen that senses the player looks at him and lets go", QuestStreetTests.Sense);
Test("street citizens never exceed the cap", QuestStreetTests.Cap);
Test("a street citizen is used through its script, until it leaves the street", QuestStreetTests.Use);
Test("who talks to the player stays in the street, and bodies of the same model keep their things apart", QuestStreetTests.TalkAndBodies);
Test("an indoor character keeps its marks and goods between visits and in the save, and trades for money", QuestTradeTests.Indoors);
Test("shopkeepers keep goods of their own by the day, wait while the player is away and come back from a save", QuestTradeTests.Shops);
Test("the idle people of a house are told apart by their points", QuestTradeTests.Householders);
Test("a bull of the town does not idle while the player is indoors", QuestTradeTests.Bulls);
Test("walking the town finds coins and trinkets by the district", WorldItemTests.Finds);
Test("item prices read the base price of each item", QuestTradeTests.Prices);
Test("a repair offers the worn things, holds the choice within the money and makes the chosen ones new", QuestTradeTests.Repair);
Test("a trader sets its prices by the day, the wear and its percentages, or swaps by its profile", QuestTradeTests.Terms);
Test("a street citizen trades its own goods for money or for goods through DoTrade and StopTrade", QuestTradeTests.Barter);
Test("player Extras give stats, money, eye height and kerosene", PlayerTests.ReadExtras);
Test("running adds one awake rate without advancing other stats", () =>
{
    var state = new PlayerState();
    state.ApplyRunningCost(300);
    Check(state.Tiredness == 1.0 / 16 && state.Health == 1 && state.Hunger == 0);
    state.Advance(TimeSpan.FromHours(1));
    Check(Math.Abs(state.Tiredness - 0.125) < 1e-10);
});
Test("running respects sleep and the exhaustion cap", () =>
{
    var state = new PlayerState { IsSleeping = true, Tiredness = 0.99 };
    state.ApplyRunningCost(300);
    Check(state.Tiredness == 0.99);
    state.IsSleeping = false;
    state.ApplyRunningCost(300);
    Check(state.Tiredness == 1);
    state.Advance(TimeSpan.FromMinutes(1));
    Check(state.Health < 1);
});
Test("stats change per game hour as player_stat.bin does", PlayerTests.Rates);
Test("immunity drifts toward one half and infection follows its two rates", PlayerTests.Immunity);
Test("infection resets below 0.001 and speeds up from one third", PlayerTests.Disease);
Test("sleep window selects 1 to 6 hours and runs 200 times faster", PlayerTests.Sleeping);
Test("lantern needs and burns kerosene; crouch moves the eyes at 1.2 per second", PlayerTests.Gear);
Test("the plague detector spends its charge on and recovers it off", PlayerTests.Finder);
Test("container stock survives reopening and keeps rejected stacks", WorldItemTests.Containers);
Test("container stacks move one at a time in both directions", WorldItemTests.MoveStacks);
Test("a stash holds data items once and is shared with containers", WorldItemTests.Stash);
Test("a script's Barter stocks a container, requests the window once and keeps what is left", WorldItemTests.BarterLoot);
Test("using a stocked container logs a theft with its witnesses", WorldItemTests.Thefts);
Test("direct AddItem retains properties on the caller alone", WorldItemTests.Stock);
Test("object geometry follows its actor through disable and removal", WorldItemTests.Geometry);
Test("item types and Extras item lists are read and validated", InventoryTests.Catalogue);
Test("worn clothes lose condition with the hours and the blows, and a repair makes them new", EquipmentTests.ClothesWear);
Test("clothes armour constants are read from OnSelect script literals and summed per type by the gear (provisional)", EquipmentTests.Armor);
Test("the lockpick is spent one for each lock", EquipmentTests.Lockpick);
Test("the lockpick opens only locks with lp", EquipmentTests.PickLock);
Test("weapons and clothes equip, replace by group, toggle off and drop out with the inventory", EquipmentTests.Equip);
Test("the people list reads the id tables and shows the flagged volunteers of the branch", PeopleTests.List);
Test("the microscope lists the carried samples, picks their video and sets the looked-at variable", MicroscopeTests.Samples);
Test("inventory stacks respect the largest size and money is the player's money", InventoryTests.Stacks);
Test("dragging a stack reorders its tab", InventoryTests.Reorder);
Test("a dropped stack lies in its scene and is taken back whole, or stays when it does not fit", InventoryTests.GroundDrop);
Test("urn catches up and replaces old stock", InventoryTests.UrnSleep);
Test("water script calls walk item stacks, fill bottles and drop what does not fit", InventoryTests.WaterSources);
Test("fountain script calls read and write the fractional hunger and tiredness", InventoryTests.FountainSources);
Test("room object item natives give, test, take and move money", InventoryTests.ObjectItems);
Test("item natives and containers stay unsupported without an inventory", InventoryTests.WithoutInventory);
Test("quest actor item natives read the Extras items and give them to the player", InventoryTests.QuestItems);
Test("item catalog reads the use script of an item", ItemUseTests.Catalogue);
Test("using an item applies its script's effect, plays its sound and takes one unit", ItemUseTests.Effects);
Test("item scripts read and write health, immunity, infection and the other player stats", ItemUseTests.Stats);
Test("a failing item script leaves the stack untouched", ItemUseTests.Failure);
Test("buying and selling kerosene updates the lantern", QuestTradeTests.BuyingAndSellingKeroseneUpdatesLantern);
Test("invalid lantern, detector and population data are rejected", SaveTests.InvalidLanternDetectorOrRegionDataIsRejected);
Test("each new game has its own seed, kept in the save", SaveTests.SeedAfterLoad);
Test(nameof(SaveTests.LanternBurnAfterLoad), SaveTests.LanternBurnAfterLoad);
Test(nameof(SaveTests.DetectorRechargeAfterLoad), SaveTests.DetectorRechargeAfterLoad);
Test(nameof(SaveTests.StreetPopulationAfterLoad), SaveTests.StreetPopulationAfterLoad);
Test(nameof(InventoryTests.FurnitureAndLanternShareKerosene), InventoryTests.FurnitureAndLanternShareKerosene);
Test(nameof(SaveTests.MissingIntervalsAndRegionsLoadAsVersionOne), SaveTests.MissingIntervalsAndRegionsLoadAsVersionOne);
Test("a save read into a new game gives the same data and the same continuation", SaveTests.RoundTrip);
Test("outdoor subsets follow districts and individual houses across a save", SaveTests.Subsets);
Test("script locals are outside the save and world variables are inside", SaveTests.ScriptLocals);
Test("an interior's script places its people at each visit, keeps their goods and gets texts and saves", SaveTests.Interiors);
Test("a house furnishes its tables once, and what was taken stays taken across visits and saves", SaveTests.Houses);
Test("script slot arrays exposed by the importer are saved and restored", SaveTests.ScriptSlots);
Test("saves are refused away from a safe point or with unsupported values", SaveTests.SafePoints);
Test("stacks left on the ground are saved, old saves load with none, bad ones are refused", SaveTests.GroundItems);
Test("equipment and container contents are saved and old saves load with the scalpel", SaveTests.Equipment);
Test("a running tincture is saved as item and start time and goes on to the same end after a load", SaveTests.ItemEffects);
Test("damaged, foreign and mismatched saves are refused", SaveTests.BadFiles);
Test("the protagonist follows branch, and decides the titles, the verdict and the first mission", ProtagonistTests.Names);
Test("a scene skips an absent actor and sends a notice to a live quest", ProtagonistTests.SceneNotices);
Test("a world may start in the street and let time pass", ProtagonistTests.StreetStart);
Test("a scene script counts no goods for somebody whose talk runs in the room", ProtagonistTests.RoomTrader);
Test("a game loaded in a house keeps its witness and the body of Morlok opens", SaveTests.HouseAfterLoad);
Test("a save tells whose game it is, and one without branch is the Bachelor's", SaveTests.Heroes);
Test("a second campaign is written to a class of its own", TranspilerTests.SecondClass);
Test("import coverage classifies imported, refused, ignored and unexplained scripts", ImportCoverageRun.ClassifyTest);
Test("indoor trigger requires an unlocked door and a matching outdoor point", SceneCoverageRun.IndoorExitTest);
Test("scene coverage classifies doors, containers, NPCs, quest actors, objects, static and dropped", SceneCoverageRun.ClassifyTest);
Test("town lights resolve once across OSC references and keep the group centre", QuestTests.TownLightRecords);
Test("ambient flicker survives a time skip without consuming gameplay random draws", QuestTests.AmbientFlicker);
Console.WriteLine($"{passed}/{passed + failed} passed.");
return failed == 0 ? 0 : 1;

void Test(string name, Action test)
{
    try
    {
        test();
        passed++;
        Console.WriteLine($"PASS {name}");
    }
    catch (Exception error)
    {
        failed++;
        Console.Error.WriteLine($"FAIL {name} {error}");
    }
}

static void Check(bool condition)
{
    if (!condition) throw new InvalidOperationException("Failed assertion.");
}

static void Throws<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T) { return; }
    throw new InvalidOperationException($"Expected {typeof(T).Name}.");
}
