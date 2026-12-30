using System.Diagnostics;
using System.Numerics;
using System.Text;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Scenes;

namespace OpenPathologic.Runtime.Tests;

// ENG-33 D1-R: actor scripts that wait. The scheduler and natives are exercised with C# iterators standing in for the compiled
// routines; the emitter with a synthetic two-group script.
internal static class ActorScriptTests
{
    private static (QuestWorld Quests, WorldStart World, List<string> Lines, Dictionary<string, QuestNatives> Bound) Build(
        Func<QuestNatives, QuestScript> create)
    {
        var lines = new List<string>();
        var host = new ScriptHost(new GameClock(), lines.Add);
        var world = new WorldStart(new WorldDefinition("w.bin", new Dictionary<string, string>()), _ => [], host.Trace);
        var bound = new Dictionary<string, QuestNatives>();
        var factories = new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>
        {
            ["a.bin"] = (_, n) =>
            {
                bound["a"] = n;
                return create(n);
            }
        };
        var quests = new QuestWorld(world, host, factories, _ => null, () => [], host.Trace);
        world.Quests = quests;
        object?[] blank = [null, "outdoor", "actor", "a.bin"];
        world.Call("AddBlankActor", blank);
        return (quests, world, lines, bound);
    }

    internal static void Scheduler()
    {
        var (quests, _, lines, _) = Build(n => new QuestScript(() => n.Run(Idle(n))));
        Check(lines.Contains("actor: sync") && lines.Contains("actor: Sleep 2") && !lines.Contains("actor: ResetAAS"));
        quests.Advance(1.9);
        Check(!lines.Contains("actor: ResetAAS") && quests.Now == 1.9);
        quests.Advance(0.2);
        Check(lines.Contains("actor: ResetAAS") && lines.Contains("actor: Sleep 3"));
        int before = lines.Count;
        quests.Advance(2.8);
        Check(lines.Count == before);
        // The animation wait, with no adapter, lasts the default two seconds; the routine then ends.
        quests.Advance(0.3);
        Check(lines[^1] == "actor: WaitForAnimEnd" && lines.Count(l => l == "actor: sync") == 1);
        quests.Advance(QuestWorld.DefaultAnimationSeconds);
        Check(lines.Count(l => l == "actor: sync") == 2);
        Throws<ArgumentOutOfRangeException>(() => quests.Advance(-1));

        static IEnumerable<QuestWait> Idle(QuestNatives n)
        {
            n.Call("sync", []);
            yield return n.Sleep(2f);
            n.Call("ResetAAS", []);
            yield return n.Sleep(3);
            yield return n.AwaitAnimation();
            n.Call("sync", []);
        }
    }

    internal static void Timers()
    {
        var calls = new List<int>();
        var (quests, _, lines, bound) = Build(n => new QuestScript(
            () => n.Call("SetTimer", [10, 1f]),
            text => n.Run(Stop(n, text)),
            Timer: id =>
            {
                calls.Add(id);
                n.Run(Fire(n));
            }));
        quests.Advance(3.5);
        Check(calls is [10, 10, 10]);
        // A native without a model stops that run once, however often the timer repeats it, and the timer goes on.
        Check(lines.Count(l => l == "actor: script stopped: Unsupported quest native Nope/0.") == 1);
        Check(lines.Count(l => l == "actor: Timer 10") == 3);
        quests.Send("actor", "stop");
        quests.Advance(5);
        Check(calls.Count == 3 && lines.Contains("actor: KillTimer 10"));
        // A removed actor loses its timers.
        var (second, _, _, secondBound) = Build(n => new QuestScript(() => n.Call("SetTimer", [1, 2f]), Timer: calls.Add));
        secondBound["a"].Call("RemoveActor", [second.Actors[0].Handle]);
        second.Advance(10);
        Check(calls.Count == 3);
        Throws<UnsupportedFormatException>(() => bound["a"].Call("SetTimer", [1, 0f]));

        static IEnumerable<QuestWait> Fire(QuestNatives n)
        {
            n.Call("Nope", []);
            yield break;
        }

        static IEnumerable<QuestWait> Stop(QuestNatives n, string text)
        {
            if (text == "stop") n.Call("KillTimer", [10]);
            yield break;
        }
    }

    internal static void TimerHold()
    {
        var (quests, _, lines, bound) = Build(n => new QuestScript(
            () =>
            {
                n.Call("SetTimer", [3, 4f]);
                n.Hold(Finish(n));
            },
            text =>
            {
                if (text == "continue") n.Call("SetTimer", [3, 4f]);
            },
            Timer: id =>
            {
                if (id == 3) n.Call("StopGroup0", []);
            }));
        QuestNatives actor = bound["a"];
        Throws<UnsupportedFormatException>(() => actor.Hold(Finish(actor)));
        actor.Call("SetTimer", [4, 2f]);
        quests.Advance(3);
        quests.Send("actor", "continue");
        quests.Advance(3);
        Check(lines.Count(line => line == "actor: Timer 4") == 3 && !lines.Contains("actor: Sleep 1"));
        quests.Advance(1);
        Check(lines.Contains("actor: KillTimer 3") && lines.Contains("actor: Sleep 1") && !actor.Actor.IsRemoved);
        actor.Call("StopGroup0", []);
        quests.Advance(1);
        Check(actor.Actor.IsRemoved && lines.Count(line => line == "actor: Sleep 1") == 1);

        static IEnumerable<QuestWait> Finish(QuestNatives n)
        {
            n.Call("KillTimer", [3]);
            yield return n.Sleep(1);
            n.Call("RemoveActor", [n.Actor.Handle]);
        }
    }

    internal static void Natives()
    {
        var (quests, world, lines, bound) = Build(n => new QuestScript(() => { }));
        QuestNatives n = bound["a"];

        QuestWait frame = QuestNatives.Sync(out object? elapsed);
        Check(elapsed is float seconds && seconds > 0 && frame.Seconds == seconds);
        object?[] particles = ["mist", null];
        n.Call("FindParticleSystem", particles);
        n.Method("Fade", particles[1], [true]);
        Check(lines.Contains("actor: Fade mist True"));
        Throws<UnsupportedFormatException>(() => n.Method("Fade", particles[1], [1]));

        // powder: the name comes first and the geometry is the result; Enable is recorded on it.
        object?[] geometry = ["object", null];
        n.Call("FindGeometry", geometry);
        n.Method("Enable", geometry[1], [true]);
        Check(lines.Contains("actor: FindGeometry object") && lines.Contains("actor: Enable object True"));

        // Random values stay in range and are repeatable for a fixed world.
        for (int i = 0; i < 40; i++)
        {
            object?[] whole = [null, 3];
            n.Call("irand", whole);
            Check(whole[0] is int and >= 0 and < 3);
            object?[] real = [null, 4f];
            n.Call("rand", real);
            Check(real[0] is float and >= 0 and < 4);
            object?[] between = [null, 2f, 3f];
            n.Call("rand", between);
            Check(between[0] is float and >= 2 and < 3);
        }

        // Own position, a placed actor's and the player's.
        object?[] added = [null, "child", "outdoor", new Vector3(1, 2, 3), Vector3.UnitX, "x.xml"];
        n.Call("AddActor", added);
        object?[] own = [null];
        n.Call("GetPosition", own);
        Check(own[0] is Vector3 zero && zero == Vector3.Zero);
        object?[] other = [null];
        n.Method("GetPosition", added[0], other);
        Check(other[0] is Vector3 placed && placed == new Vector3(1, 2, 3));
        quests.PlayerPosition = new Vector3(5, 0, 6);
        object?[] player = [null];
        n.Method("GetPosition", world.FindActor("player"), player);
        Check(player[0] is Vector3 feet && feet == new Vector3(5, 0, 6));

        // HasAnimation answers from the model's clips for the "all" group only, and false without them.
        object?[] clip = [null, "all", "idle1"];
        n.Call("HasAnimation", clip);
        Check(clip[0] is false);
        quests.ClipsOf = _ => ["idle", "idle1"];
        n.Call("HasAnimation", clip);
        Check(clip[0] is true);
        object?[] missing = [null, "all", "idle2"];
        n.Call("HasAnimation", missing);
        object?[] group = [null, "head", "idle"];
        n.Call("HasAnimation", group);
        Check(missing[0] is false && group[0] is false);
    }

    // The CLI compiles a two-group actor script: the helper runs in the group its caller entered, waits through yield, and a
    // routine reached from two groups is refused.
    internal static void Emission()
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory();
        try
        {
            TranspilerTests.Archive(folder, "Scripts.vfs", ("x.bin", Scene()), ("actor.bin", Actor(conflict: false)), ("both.bin", Actor(conflict: true)));
            Run(folder, 0, "actor.bin");
            string source = File.ReadAllText(Path.Combine(folder.FullName, "out", "ImportedScene.g.cs"));
            foreach (string token in new[] { "[\"actor.bin\"] = CreateQuest0", "var groups = new object?[][] { new object?[1], new object?[1] };",
                "IEnumerable<QuestWait> R0(ArraySegment<object?> args)", "IEnumerable<QuestWait> R6(ArraySegment<object?> args)",
                "foreach (QuestWait wait in R6(new ArraySegment<object?>(v, 0, 0))) yield return wait;", "groups[0][0] = v[0];",
                "yield return services.Sleep(v[1]);", "services.Run(R0(ArraySegment<object?>.Empty))",
                "v[1] = QuestMath.Divide(v[1], v[2], 0f);",
                "services.Call(\"ChooseItem\", a);", "while (services.IsChoosing) yield return QuestNatives.Sync(out _);",
                "Receive: text => services.Run(R24(new ArraySegment<object?>(new object?[] { text })))", "yield break;" })
                if (!source.Contains(token, StringComparison.Ordinal))
                    throw new InvalidOperationException("Missing generated actor operation: " + token);
            Directory.Delete(Path.Combine(folder.FullName, "out"), recursive: true);
            if (!Run(folder, 4, "both.bin").Contains("two groups", StringComparison.Ordinal))
                throw new InvalidOperationException("Missing two-group diagnostic.");
        }
        finally { folder.Delete(recursive: true); }
    }

    private static byte[] Scene()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(0);
        writer.Write(0);
        writer.Write(0);
        writer.Write(0L); // Initial group and entry
        writer.Write(1);
        writer.Write(0); // Group tags
        writer.Write(0); // Group value
        writer.Write(0L); // Group and outer handler counts
        writer.Write(1);
        writer.Write((ushort)80);
        writer.Write(0);
        return stream.ToArray();
    }

    // Group 1 (tags [1]) holds the entry and a text handler; group 0 (tags [5]) is entered around the helper call.
    private static byte[] Actor(bool conflict)
    {
        int helper = conflict ? 9 : 6;
        int text = helper + 18;
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(0);
        byte[] pool = Encoding.Unicode.GetBytes("a\0b\0");
        writer.Write(pool.Length);
        writer.Write(pool);
        writer.Write(2);
        writer.Write("Sleep");
        writer.Write(1);
        writer.Write("ChooseItem");
        writer.Write(4);
        writer.Write(1); // Entry group
        writer.Write(0); // Entry instruction
        writer.Write(2);
        writer.Write(1);
        writer.Write((byte)5);
        writer.Write(0);
        writer.Write(0);
        writer.Write(1);
        writer.Write((byte)1);
        writer.Write(0);
        writer.Write(1);
        writer.Write(26);
        writer.Write(text);
        writer.Write(1);
        writer.Write((byte)4);
        writer.Write(0);
        writer.Write(text + 1);
        Op(23, 0); // 0 entry
        Op(81, 0);
        Op(79, helper);
        Op(82);
        if (conflict)
        {
            Op(81, 1);
            Op(79, helper);
            Op(82);
        }
        Op(26, 0);
        Op(80, 0);
        Op(20, 0); // helper: store "a" in group slot 0, sleep one second, store "b"
        Op(7, 1, 0);
        Op(18, 1);
        Op(83, 0);
        writer.Write(1);
        writer.Write((byte)0);
        Op(26, 1);
        Op(19, BitConverter.SingleToInt32Bits(150)); // the condition over 100, then a choice of items
        Op(19, BitConverter.SingleToInt32Bits(100));
        Op(34, 2, 1);
        writer.Write((byte)2);
        Op(26, 1);
        for (int argument = 0; argument < 4; argument++) Op(18, argument);
        Op(83, 1);
        for (int argument = 4; argument > 0; argument--)
        {
            writer.Write(argument);
            writer.Write((byte)0);
        }
        Op(26, 4);
        Op(20, 4);
        Op(7, 1, 0);
        Op(80, 2);
        Op(80, 0); // text handler
        return stream.ToArray();

        void Op(ushort opcode, params int[] words)
        {
            writer.Write(opcode);
            foreach (int word in words) writer.Write(word);
        }
    }

    private static string Run(DirectoryInfo folder, int expected, string quest)
    {
        string cli = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../..", "src",
            "OpenPathologic.Cli", "bin", "Debug", "net10.0", "OpenPathologic.Cli.dll"));
        using Process process = Process.Start(new ProcessStartInfo("dotnet",
            [cli, "script-transpile", folder.FullName, Path.Combine(folder.FullName, "out"),
                "--script", "x.bin", "--target", "runtime", "--quests", quest])
        { RedirectStandardError = true })
            ?? throw new InvalidOperationException("Could not start CLI.");
        string error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != expected) throw new InvalidOperationException(error);
        return error;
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
