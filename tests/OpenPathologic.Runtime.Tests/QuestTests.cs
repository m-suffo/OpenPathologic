using System.Numerics;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Formats.Vfs;

namespace OpenPathologic.Runtime.Tests;

// ENG-33 D1-H1: the outdoor quest natives, with synthetic scripts written as C# delegates.
internal static class QuestTests
{
    private static readonly ScenePoint Fire = new("pt_fire", new Vector3(10, 2, 30), Vector3.UnitX);

    internal static void TownLightRecords()
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory();
        try
        {
            TranspilerTests.Archive(folder, "Scenes.vfs",
                ("town.osc", """<Scene><reference node="Scene" filename="base.osc"/></Scene>"""u8.ToArray()),
                ("base.osc", """
                    <Scene>
                        <reference node="Scene" filename="town.osc"/>
                        <Actor Name="a&b"/>
                        <Actor Name="single" Extras="light_fire_id.xml"/>
                        <Actor Name="group" Extras="light_fire.xml"/>
                        <Actor Name="single" Extras="light_fire.xml"/>
                        <Actor Name="missing" Extras="light_fire.xml"/>
                    </Scene>
                    """u8.ToArray()));
            byte[] extras = "<Extras><Script>light_fire.bin</Script></Extras>"u8.ToArray();
            TranspilerTests.Archive(folder, "Actors.vfs", ("light_fire.xml", extras), ("light_fire_id.xml", extras),
                ("single", Light(1)), ("group", Light(2)));
            using var scenes = VfsArchive.Open(Path.Combine(folder.FullName, "Scenes.vfs"));
            using var actors = VfsArchive.Open(Path.Combine(folder.FullName, "Actors.vfs"));
            var lights = SceneQuestActorReader.Read(scenes, actors, "town.osc", () => [], script => script == "light_fire.bin");
            Check(lights is [{ Name: "single", Extras: "light_fire_id.xml" }, { Name: "group" }]);
            Check(lights.All(light => light.Position == new Vector3(1, 2, 3)));
            Check(SceneQuestActorReader.Read(scenes, actors, "town.osc", () => [], _ => false).Count == 0);
        }
        finally { folder.Delete(recursive: true); }

        static byte[] Light(int type)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            writer.Write(type);
            writer.Write(0xffaa00);
            WriteSource(1);
            writer.Write(0);
            writer.Write(0);
            if (type == 2)
            {
                writer.Write(2);
                WriteSource(0);
                WriteSource(2);
            }
            return stream.ToArray();

            void WriteSource(float x)
            {
                writer.Write(x);
                writer.Write(2f);
                writer.Write(3f);
                writer.Write(1f);
                writer.Write(0.5f);
                writer.Write(1f);
            }
        }
    }

    internal static void AmbientFlicker()
    {
        var host = new ScriptHost(new GameClock(), _ => { });
        var services = new WorldStart(new WorldDefinition("w.bin", new Dictionary<string, string>()), _ => [], host.Trace);
        object? gameplayDraw = null;
        var factories = new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>
        {
            ["light_fire.bin"] = (_, n) => new QuestScript(() => n.Run(Flicker(n))),
            ["quest.bin"] = (_, n) => new QuestScript(() => gameplayDraw = Call(n, "rand", [null])[0])
        };
        var quests = new QuestWorld(services, host, factories, _ => null, () => [], host.Trace);
        services.Quests = quests;
        var lamp = new ScenePlacedActor("lamp", "light_fire.xml", "light_fire.bin", Fire.Position, Fire.Direction);
        Check(quests.AddSceneActors([lamp, lamp]) == 1);
        QuestActor actor = quests.Find("lamp")!;
        Vector3 initial = actor.LightScale;
        int requests = quests.Requests.Count;
        quests.Advance(0.01);
        Check(actor.LightScale == initial);
        quests.Advance(12000);
        Check(actor.LightScale != initial && actor.LightScale.X is >= 0.92f and <= 1f);
        Check(quests.Requests.Count == requests);
        quests.AddSceneActors([lamp with { Name = "test", Script = "quest.bin" }]);
        Check(Equals(gameplayDraw, (float)new Random(1).NextDouble()));

        static IEnumerable<QuestWait> Flicker(QuestNatives n)
        {
            while (true)
            {
                object? value = Call(n, "rand", null, 0.92f, 1f)[0];
                Call(n, "SetColor", new Vector3((float)value!));
                yield return n.Sleep(0.1f);
            }
        }
    }

    // A played game does not keep the requests, but its trace still gets them.
    internal static void UnkeptRequests()
    {
        var lines = new List<string>();
        var host = new ScriptHost(new GameClock(), lines.Add);
        var world = new WorldStart(new WorldDefinition("w.bin", new Dictionary<string, string>()), _ => [], host.Trace);
        QuestNatives? bound = null;
        var factories = new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>
        {
            ["a.bin"] = (_, n) => { bound = n; return new QuestScript(() => { }); }
        };
        var quests = new QuestWorld(world, host, factories, _ => null, () => [], host.Trace);
        world.Quests = quests;
        world.Call("AddBlankActor", [null, "outdoor", "actor", "a.bin"]);
        Call(bound!, "ResetAAS");
        Check(quests.Requests[^1] == "actor: ResetAAS");
        quests.KeepsRequests = false;
        (int kept, int traced) = (quests.Requests.Count, lines.Count);
        Call(bound!, "ResetAAS");
        Check(quests.Requests.Count == kept && lines.Count == traced + 1 && lines[^1] == "actor: ResetAAS");
        // The routine steps go on, and are not written.
        object?[] roll = [null, 5];
        bound!.Call("irand", roll);
        Check(roll[0] is int and >= 0 and < 5 && lines.Count == traced + 1);
    }

    internal static void WorldSound()
    {
        var lines = new List<string>();
        var host = new ScriptHost(new GameClock(), lines.Add);
        var world = new WorldStart(new WorldDefinition("w.bin", new Dictionary<string, string>()), _ => [], host.Trace);
        var factories = new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>
        {
            ["sender.bin"] = (_, n) => new QuestScript(() =>
            {
                Call(n, "TriggerWorld", "playsound", "test_chime");
                Throws<UnsupportedFormatException>(() => Call(n, "TriggerWorld", "test_chime", "playsound"));
                Throws<UnsupportedFormatException>(() => Call(n, "TriggerWorld", "playsound", 12));
            })
        };
        world.Quests = new QuestWorld(world, host, factories, _ => null, () => [], host.Trace);
        world.Call("AddBlankActor", [null, "outdoor", "sender", "sender.bin"]);
        Check(lines.Where(line => line.StartsWith("PlaySound ", StringComparison.Ordinal)).SequenceEqual(["PlaySound test_chime"]));
    }

    private static QuestNatives BindActor()
    {
        var host = new ScriptHost(new GameClock(), _ => { });
        var world = new WorldStart(new WorldDefinition("w.bin", new Dictionary<string, string>()), _ => [], host.Trace);
        QuestNatives? bound = null;
        var factories = new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>
        {
            ["test.bin"] = (_, n) => new QuestScript(() => bound = n)
        };
        world.Quests = new QuestWorld(world, host, factories, _ => null, () => [], host.Trace);
        world.Call("AddBlankActor", [null, "outdoor", "test", "test.bin"]);
        return bound ?? throw new InvalidOperationException("Missing test script.");
    }

    internal static void ObjectSets()
    {
        QuestNatives n = BindActor();
        object? first = Call(n, "CreateObjectSet", [null])[0];
        object? second = Call(n, "CreateObjectSet", [null])[0];
        object?[] query = [true, n.Actor.Handle];
        n.Method("in", first, query);
        Check(query is [false, _]);
        n.Method("add", first, [n.Actor.Handle]);
        n.Method("add", first, [n.Actor.Handle]);
        n.Method("in", first, query);
        Check(query is [true, _] && Equals(query[1], n.Actor.Handle));
        n.Method("in", second, query);
        Check(query is [false, _]);
    }

    internal static void InvalidObjectSets()
    {
        QuestNatives n = BindActor();
        object? first = Call(n, "CreateObjectSet", [null])[0];
        Throws<UnsupportedFormatException>(() => n.Method("add", first, [0]));
        Throws<UnsupportedFormatException>(() => n.Method("add", first, ["item"]));
        Throws<UnsupportedFormatException>(() => n.Method("in", first, [n.Actor.Handle]));
        Throws<UnsupportedFormatException>(() => n.Call("CreateObjectSet", []));
    }

    internal static void Natives()
    {
        var lines = new List<string>();
        var world = new WorldDefinition("w.bin", new Dictionary<string, string> { ["lab"] = "lab.isc" });
        var host = new ScriptHost(new GameClock(), lines.Add);
        var services = new WorldStart(world, scene => scene == "lab.isc" ? [new ScenePoint("pt_lab", Vector3.One, Vector3.UnitZ)] : [], host.Trace);
        var received = new List<string>();
        // The natives each script was given, to call them again as that script's handlers would.
        var bound = new Dictionary<string, QuestNatives>();
        var factories = new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>
        {
            ["quest.bin"] = (_, n) =>
            {
                bound["quest"] = n;
                return new QuestScript(() => Entry(n), text => received.Add(text));
            },
            ["child.bin"] = (_, n) =>
            {
                bound.TryAdd("child", n);
                return new QuestScript(() => Call(n, "SetVariable", "child_started", 1), text => Call(n, "SetVariable", "last_text", text));
            }
        };
        var quests = new QuestWorld(services, host, factories, extras => extras == "child.xml" ? "child.bin" : null, () => [Fire], host.Trace);
        services.Quests = quests;

        // The world adds the quest as a blank actor: its entry runs inside the call.
        object?[] blank = [null, "outdoor", "quest", "quest.bin"];
        services.Call("AddBlankActor", blank);
        int quest = (int)blank[0]!;
        Check(quests.Get(quest) is { Kind: QuestActorKind.Blank, IsScripted: true });

        QuestActor placed = quests.Find("child")!;
        Check(placed is { Kind: QuestActorKind.Placed, Extras: "child.xml", ScriptName: "child.bin", IsScripted: true });
        Check(placed.Position == Fire.Position && placed.Point == "pt_fire" && placed.Direction == Fire.Direction);
        Check(services.Variables["child_started"] is 1 && services.Variables["from_quest"] is 7);
        Check(quests.Find("cs_a") is { Kind: QuestActorKind.Scripted, ScriptName: "cs.bin", Position: null, IsScripted: false });
        Check(quests.Find("scripted") is { Kind: QuestActorKind.ByType, Extras: "fire.xml", Point: "pt_fire" });
        Check(quests.Find("stationary") is { Kind: QuestActorKind.Stationary, Extras: "child.xml", IsScripted: true });
        Check(quests.MissingScripts["cs.bin"] == 1 && !quests.MissingScripts.ContainsKey("child.bin"));
        Check(lines.Contains("quest: Trigger scene=lab.isc text=hello"));

        // Text goes to the handler of the actor behind the handle, and an unknown handle is recorded only.
        QuestNatives child = bound["child"];
        quests.Send("quest", "go");
        Check(received is ["go"]);
        Call(child, "Trigger", quest, "again");
        Check(received is ["go", "again"]);
        Call(child, "Trigger", 9999, "lost");
        Check(lines.Contains("Trigger actor=9999 text=lost") && received.Count == 2);
        Call(child, "Trigger", placed.Handle, "to_self");
        Check(services.Variables["last_text"] is "to_self");

        // FindActor prefers outdoor actors, then the world's player and symbolic doors.
        Check(Call(child, "FindActor", null, "child")[0] is int found && found == placed.Handle);
        Check(Call(child, "FindActor", null, "player")[0] is 1);
        Check(Call(child, "FindActor", null, "absent")[0] is 0);
        Check(Call(child, "FindActor", null, "x@door1")[0] is int door && door > 1);

        // Removal by native and by method; a null receiver is a recorded no-op.
        var removed = new List<string>();
        quests.ActorRemoved = actor => removed.Add(actor.Name);
        Call(child, "RemoveActor", quests.Find("stationary")!.Handle);
        object?[] none = [];
        child.Method("Remove", quests.Find("scripted")!.Handle, none);
        child.Method("Remove", null, none);
        Check(removed is ["stationary", "scripted"] && quests.Find("scripted") == null && lines.Contains("child: Remove receiver=none"));
        Check(quests.Actors.Count(actor => actor.IsRemoved) == 2);

        // Unknown natives and unproven forms fail by name and are counted.
        Check(Call(child, "IsLoaded", false)[0] is true);
        Throws<UnsupportedFormatException>(() => child.Method("CameraPlay", 5, [1]));
        Throws<UnsupportedFormatException>(() => child.Unproven(3, 99));
        Check(!quests.UnknownNatives.ContainsKey("IsLoaded/1") && quests.UnknownNatives["method CameraPlay/1"] == 1);
        child.Event(87, 26);
        Check(lines.Contains("child: Event87 handler=26"));
        Check(child.GetLocator(WorldStart.OutdoorScene, "pt_fire") == Fire && child.GetLocator(WorldStart.OutdoorScene, "no") == null);
        Check(child.GetLocator("lab.isc", "pt_lab") != null);
    }

    internal static void Camera()
    {
        foreach (string? key in new[] { null, "space" })
        {
            var host = new ScriptHost(new GameClock(), _ => { });
            var world = new WorldStart(new WorldDefinition("w", new Dictionary<string, string>()), _ => [], host.Trace);
            int completions = 0;
            object?[] model = [null, "figure", "cs_play_all_trigger.bin", "outdoor", Vector3.Zero];
            var scripts = new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>
            {
                ["area.bin"] = (_, n) => new QuestScript(() => n.Call("AddScriptedActor", model), Enter: actor =>
                {
                    if (Call(n, "IsPlayerActor", actor, false)[1] is not true) return;
                    Call(n, "Trigger", model[0], "play");
                    n.Method("SetProperty", actor, ["noaccess", 1]);
                    Call(n, "SetSepia", 0.4f, 0.7f);
                    Call(n, "RegisterKeyCallback", "space");
                    Call(n, "CameraPlay", "test.mot");
                    n.WaitForCamera(() =>
                    {
                        Call(n, "UnregisterKeyCallback", "space");
                        n.Method("RemoveProperty", actor, ["noaccess"]);
                        Call(n, "SetSepia", 0, 0);
                        Call(n, "CameraSwitchToNormal");
                        Call(n, "Trigger", Call(n, "FindActor", null, "quest")[0], "done");
                        Call(n, "Teleport", actor, "room.isc", Vector3.UnitX, Vector3.UnitZ);
                        Call(n, "sync");
                        Call(n, "RemoveActor", model[0]);
                    });
                }),
                ["quest.bin"] = (_, _) => new QuestScript(() => { }, text =>
                {
                    Check(text == "done");
                    completions++;
                })
            };
            var quests = new QuestWorld(world, host, scripts, _ => null, () => [], host.Trace);
            world.Quests = quests;
            world.Call("AddBlankActor", [null, "outdoor", "area", "area.bin"]);
            world.Call("AddBlankActor", [null, "outdoor", "quest", "quest.bin"]);
            int area = quests.Find("area")!.Handle;
            QuestActor figure = quests.Find("figure")!;
            quests.Enter(area, area);
            Check(!figure.IsAnimationRequested && !quests.IsWaitingForCamera && !quests.FinishCamera());
            quests.Enter(area, world.FindActor("player"));
            Check(figure.IsAnimationRequested && !figure.IsRemoved);
            Check(quests.CameraMotion == "test.mot" && quests.IsWaitingForCamera && quests.PlayerNoAccess == 1);
            Check(quests.Sepia == (0.4f, 0.7f) && !quests.FinishCamera("enter") && completions == 0);
            Check(quests.FinishCamera(key) && !quests.FinishCamera() && completions == 1);
            Check(quests.TakeTeleport() is { Scene: "room.isc" } to && to.Position == Vector3.UnitX && quests.TakeTeleport() == null);
            Check(quests.PlayerNoAccess == null && quests.CameraKey == null && quests.CameraMotion == null);
            Check(quests.Sepia == default && quests.Requests[^2] == "area: sync" && figure.IsRemoved);
        }
    }

    // ENG-64: the shape of the theatre's scene: the camera, the music and the video of one night, once.
    internal static void SceneVisit()
    {
        const string scene = "hall.isc";
        var host = new ScriptHost(new GameClock(), _ => { });
        var world = new WorldStart(new WorldDefinition("w", new Dictionary<string, string>()), _ => [], host.Trace);
        var seen = new List<string>();
        var scripts = new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>
        {
            ["hall.bin"] = (_, n) => new QuestScript(() => { }, Dispatch: (group, id, args) =>
            {
                Check(group == 0 && args.Length == 0);
                seen.Add(id == 5 ? "in" : "out");
                if (id == 5 && Equals(Call(n, "GetVariable", "shown", null)[1], 0)) n.Run(Show(n));
                return true;
            })
        };
        var quests = new QuestWorld(world, host, scripts, _ => null, () => [], host.Trace) { PlayMusic = file => seen.Add($"music {file}") };
        world.Quests = quests;
        quests.VisitScene("other.isc", "missing.bin", isEntering: true);
        Check(quests.Actors.Count == 0);

        quests.VisitScene(scene, "hall.bin", isEntering: true);
        Check(quests.Actors.Single() is { Kind: QuestActorKind.Scene, Scene: scene } && quests.IsWaitingForCamera);
        Check(seen is ["in", "music night.ogg"] && quests.CameraMotion == "night.mot" && quests.Movie == null);
        quests.Advance(5);
        Check(quests.Movie == null && quests.FinishCamera() && quests.CameraMotion == null && quests.Movie == "night.wmv");
        Check(quests.UnsafeToSave != null);
        quests.Advance(5);
        Check(seen is ["in", "music night.ogg", "music "]);
        quests.FinishMovie();
        quests.Advance(0.1);
        Check(seen[^1] == "end 5" && quests.UnsafeToSave == null);

        quests.VisitScene(scene, "hall.bin", isEntering: false);
        quests.VisitScene(scene, "hall.bin", isEntering: true);
        Check(seen.TakeLast(2).SequenceEqual(["out", "in"]) && quests.Actors.Count == 1 && !quests.IsWaitingForCamera && quests.Movie == null);

        IEnumerable<QuestWait> Show(QuestNatives n)
        {
            Check(Call(n, "self", [null])[0] is scene);
            Call(n, "SetVariable", "shown", 1);
            Call(n, "CameraPlay", "night.mot");
            Call(n, "PlayGlobalMusic", "night.ogg");
            yield return n.AwaitCamera();
            Call(n, "PlayGlobalMusic", "");
            Call(n, "CameraSwitchToNormal");
            Call(n, "PlayMovie", "night.wmv");
            while (n.IsPlayingMovie) yield return QuestNatives.Sync(out _);
            object?[] mask = [null, 1, 2];
            n.Call("shift", mask);
            seen.Add($"end {QuestMath.Or(1, mask[0])}");
        }
    }

    // ENG-33 D1-O: the shape of quest_d1_03's finish handler. A text sent by a dialogue makes the quest create diary entries
    // through the world, remove the actor it placed and then remove itself.
    internal static void Finish()
    {
        var lines = new List<string>();
        var host = new ScriptHost(new GameClock(), lines.Add);
        var world = new WorldStart(new WorldDefinition("w", new Dictionary<string, string>()), _ => [], host.Trace);
        var scripts = new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>
        {
            ["quest.bin"] = (_, n) => new QuestScript(
                () => Call(n, "AddActor", null, "butcher", "outdoor", Vector3.One, Vector3.UnitZ, "butcher.xml"),
                text =>
                {
                    if (text != "finish") return;
                    object?[] root = [null];
                    n.Call("GetDiaryRoot", root);
                    object?[] entry = [null, 7, 1, 503073];
                    n.Call("CreateDiaryEntry", entry);
                    n.Call("SetDiarySection", [null]);
                    Check(root[0] != null && entry[0] != null);
                    Call(n, "RemoveActor", Call(n, "FindActor", null, "butcher")[0]);
                    Call(n, "RemoveActor", n.Actor.Handle);
                })
        };
        var quests = new QuestWorld(world, host, scripts, _ => null, () => [], host.Trace);
        world.Quests = quests;
        world.Call("AddBlankActor", [null, "outdoor", "quest", "quest.bin"]);
        Check(quests.Find("butcher") is { Kind: QuestActorKind.Placed });
        quests.Send("quest", "other");
        Check(quests.Find("butcher") != null && !lines.Any(line => line.StartsWith("CreateDiaryEntry", StringComparison.Ordinal)));
        quests.Send("quest", "finish");
        Check(lines.Any(line => line.StartsWith("CreateDiaryEntry 7 1 503073", StringComparison.Ordinal)) && lines.Contains("SetDiarySection null"));
        Check(quests.Find("butcher") == null && quests.Find("quest") == null);
        Check(quests.Actors.Count(actor => actor.IsRemoved) == 2);
    }

    internal static void Area()
    {
        // Centre inside four side planes of a 20 x 10 box rotated by nothing, plus a floor and a ceiling.
        byte[] bytes = Area((100, 50, 7), 40, (1, 0, 0, -90), (-1, 0, 0, 110), (0, 0, 1, 0), (0, 0, -1, 14), (0, -1, 0, 60), (0, 1, 0, -40));
        TriggerArea area = TriggerArea.Parse(bytes);
        Check(area.Center == new Vector3(100, 50, 7) && area.Radius == 40 && area.Planes.Count == 6);
        Check(area.Contains(new Vector3(100, 50, 7)) && area.Contains(new Vector3(91, 41, 1)));
        Check(!area.Contains(new Vector3(89, 50, 7)) && !area.Contains(new Vector3(100, 65, 7)) && !area.Contains(new Vector3(100, 50, 15)));
        byte[] other = Area((0, 0, 0), 1, (0, 1, 0, 0));
        other[0] = 4;
        Throws<UnsupportedFormatException>(() => TriggerArea.Parse(other));
        Throws<MalformedDataException>(() => TriggerArea.Parse(bytes.AsSpan(0, bytes.Length - 1)));
        Throws<MalformedDataException>(() => TriggerArea.Parse(Area((0, 0, 0), 1, (0, 2, 0, 0))));
        Throws<MalformedDataException>(() => TriggerArea.Parse(Area((0, 0, 0), 0, (0, 1, 0, 0))));
    }

    private static byte[] Area((float X, float Y, float Z) center, float radius, params (float X, float Y, float Z, float D)[] planes)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(11u);
        foreach (float value in new[] { center.X, center.Y, center.Z, radius }) writer.Write(value);
        writer.Write((uint)planes.Length);
        foreach (var plane in planes)
            foreach (float value in new[] { plane.X, plane.Y, plane.Z, plane.D }) writer.Write(value);
        return stream.ToArray();
    }

    // The entry of quest.bin as C# calls, the way the generated code makes them.
    private static void Entry(QuestNatives n)
    {
        object?[] scene = [null];
        n.Call("GetMainOutdoorScene", scene);
        string outdoor = (string)scene[0]!;
        // AddActor by name at a locator found in the outdoor scene.
        ScenePoint point = n.GetLocator(outdoor, "pt_fire")!;
        object?[] actor = [null, "child", outdoor, point.Position, point.Direction, "child.xml"];
        n.Call("AddActor", actor);
        n.Call("AddScriptedActor", [null, "cs_a", "cs.bin", outdoor, Vector3.Zero]);
        n.Call("AddActorByType", [null, "scripted", outdoor, point.Position, point.Direction, "fire.xml"]);
        n.Method("AddStationaryActor", outdoor, [null, point.Position, point.Direction, "stationary", "child.xml"]);
        object?[] lab = [null, "lab"];
        n.Call("GetSceneByName", lab);
        Check(lab[0] is "lab.isc");
        n.Call("Trigger", [lab[0], "hello"]);
        object?[] self = [null];
        n.Call("self", self);
        Check(self[0] is int);
        n.Call("SetVariable", ["from_quest", 7]);
        object?[] read = ["from_quest", null];
        n.Call("GetVariable", read);
        Check(read[1] is 7);
    }

    private static object?[] Call(QuestNatives n, string name, params object?[] arguments)
    {
        n.Call(name, arguments);
        return arguments;
    }

    private static void Check(bool condition)
    {
        if (!condition) throw new InvalidOperationException("Failed assertion.");
    }

    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }
}
