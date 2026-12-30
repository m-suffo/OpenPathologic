using System.Diagnostics;
using System.Numerics;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Scenes;

namespace OpenPathologic.Runtime.Tests;

internal static class QuestHandlerTests
{
    internal static void Vectors()
    {
        var origin = new Vector3(20, 5, -9);
        var target = new Vector3(23, 5, -5);
        Vector3 offset = QuestMath.Vector(QuestMath.Subtract(target, origin));
        Check(MathF.Sqrt(Vector3.Dot(offset, offset)) == 5);
        Vector3 unit = QuestMath.Vector(QuestMath.Divide(offset, 5f, null));
        Check(Equals(QuestMath.Add(origin, QuestMath.Multiply(unit, 5)), target));
        Check(Equals(QuestMath.Add("prefix", 2), "prefix2") && Equals(QuestMath.Divide(5, 2, 0), 2));
        try { QuestMath.Divide(offset, 0, null); }
        catch (UnsupportedFormatException) { return; }
        throw new InvalidOperationException("Zero-length normalization was accepted.");
    }

    internal static void Use()
    {
        var host = new ScriptHost(new GameClock(), _ => { }, new Dictionary<int, string> { [3] = "reply" });
        var world = new WorldStart(new WorldDefinition("test", new Dictionary<string, string>()), _ => [], host.Trace);
        int finished = 0;
        int resumed = 0;
        var scripts = new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>
        {
            ["test.bin"] = (_, n) => new QuestScript(() => n.Run(Idle(n)), Use: user => n.Run(Talk(n, user)),
                Dispatch: (group, id, args) =>
                {
                    if ((group, id, args) is not (-1, 22, [int, int, float, float])) return false;
                    n.Call("RemoveActor", [n.Actor.Handle]);
                    return true;
                })
        };
        var quests = new QuestWorld(world, host, scripts, _ => null, () => [], host.Trace);
        world.Quests = quests;
        for (int i = 0; i < 2; i++) world.Call("AddBlankActor", [null, "outdoor", "speaker", "test.bin"]);
        int first = quests.Actors[0].Handle;
        int second = quests.Actors[1].Handle;
        Check(quests.Use(second, 1) && !quests.Use(first, 1) && quests.Dialogue.IsOpen);
        quests.Advance(5);
        Check(finished == 0 && resumed == 0);
        quests.Dialogue.Choose(0);
        Check(finished == 0 && quests.Dialogue.IsOpen);
        quests.Dialogue.Choose(1);
        quests.Advance(0);
        Check(resumed == second);
        Check(finished == second && !quests.Dialogue.IsOpen && quests.Dialogue.HasEnded);
        Check(!quests.Dispatch(second, 0, 22, 1, 2, 3f, 4f) && !quests.Dispatch(second, -1, 22, 1));
        Check(quests.Dispatch(second, -1, 22, 1, 2, 3f, 4f));
        Check(!quests.Use(second, 1) && !quests.Dispatch(second, -1, 22, 1, 2, 3f, 4f));
        Check(quests.Get(first)?.CanUse == true);

        IEnumerable<QuestWait> Idle(QuestNatives n)
        {
            n.Animation.Requested = (_, _, _) => { };
            yield return n.AwaitAnimation();
            resumed = n.Actor.Handle;
        }

        IEnumerable<QuestWait> Talk(QuestNatives n, int user)
        {
            Check(user == 1);
            n.Call("StopAnimation", []);
            object?[] dialog = [null];
            n.Call("CreateDialog", dialog);
            n.Call("DoDialog", dialog);
            n.Method("AddReply", dialog[0], [3, 7, 10]);
            n.Method("AddReply", dialog[0], [3, -1, 11]);
            yield return n.AwaitDialogue((next, choice) => next == -1 && choice == 11);
            n.Call("StopDialog", dialog);
            finished = n.Actor.Handle;
        }
    }

    // ENG-33 D1-U. Combat is a recorded request: the actor waits for the host's outcome, then the death handler runs.
    internal static void Combat()
    {
        var host = new ScriptHost(new GameClock(), _ => { }, new Dictionary<int, string>());
        var world = new WorldStart(new WorldDefinition("test", new Dictionary<string, string>()), _ => [], host.Trace);
        int killer = 0;
        int after = 0;
        QuestNatives? natives = null;
        var scripts = new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>
        {
            ["foe.bin"] = (_, n) => new QuestScript(() => n.Run(Fight(natives = n)), Use: _ => { },
                Dispatch: (group, id, args) =>
                {
                    if ((group, id, args) is not (-1, 41, [int who])) return false;
                    killer = who;
                    n.Call("SetDeathState", []);
                    return true;
                })
        };
        var quests = new QuestWorld(world, host, scripts, _ => null, () => [], host.Trace);
        world.Quests = quests;
        world.Call("AddBlankActor", [null, "outdoor", "foe", "foe.bin"]);
        int foe = quests.Actors[0].Handle;
        Check(quests.Get(foe)!.IsFightingPlayer && !quests.Use(foe, 1) && !quests.ResolvePlayerVictory(foe + 1));
        quests.Advance(5);
        Check(after == 0 && quests.Get(foe)!.IsFightingPlayer);
        Check(quests.ResolvePlayerVictory(foe));
        Check(killer == world.FindActor("player") && quests.Get(foe)!.IsDead && !quests.Get(foe)!.IsFightingPlayer);
        Check(!quests.ResolvePlayerVictory(foe) && !quests.Get(foe)!.CanUse);
        // Removing the same handle twice is not an error.
        object?[] none = [];
        natives!.Method("Remove", foe, none);
        natives!.Method("Remove", foe, none);

        IEnumerable<QuestWait> Fight(QuestNatives n)
        {
            yield return n.RequestCombat(world.FindActor("player"), n.Actor.Handle);
            after = 1;
        }
    }

    internal static void Emission()
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory();
        try
        {
            TranspilerTests.Archive(folder, "Scripts.vfs", ("scene.bin", Script(false)), ("speaker.bin", Script(true)));
            string cli = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../..", "src",
                "OpenPathologic.Cli", "bin", "Debug", "net10.0", "OpenPathologic.Cli.dll"));
            string output = Path.Combine(folder.FullName, "out");
            using Process process = Process.Start(new ProcessStartInfo("dotnet",
                [cli, "script-transpile", folder.FullName, output, "--script", "scene.bin", "--target", "runtime", "--quests", "speaker.bin"])
            { RedirectStandardError = true }) ?? throw new InvalidOperationException("Could not start CLI.");
            string error = process.StandardError.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode != 0) throw new InvalidOperationException(error);
            string source = File.ReadAllText(Path.Combine(output, "ImportedScene.g.cs"));
            foreach (string token in new[] { "Use: actor => services.Run(R1(", "case (-1, 22, [int or null, int, float, float])",
                "case (0, 26, [string, string])", "QuestMath.Subtract(", "QuestMath.Or(", "MathF.Sqrt(" })
                if (!source.Contains(token, StringComparison.Ordinal)) throw new InvalidOperationException("Missing " + token);
            Check(!source.Contains("Unproven", StringComparison.Ordinal));
        }
        finally { folder.Delete(recursive: true); }
    }

    private static byte[] Script(bool actor)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(0L); // Empty globals and string pool
        writer.Write(0); // Imports
        writer.Write(0L); // Group and entry
        writer.Write(1);
        writer.Write(0L); // No tags, group value zero
        if (actor)
        {
            writer.Write(2);
            Handler(0, 1, 5);
            Handler(26, 8, 4, 4);
            writer.Write(1);
            Handler(22, 9, 5, 2, 3, 3);
        }
        else writer.Write(0L);
        writer.Write(actor ? 10 : 1);
        Op(80, 0);
        if (actor)
        {
            Op(23, 1);
            writer.Write((byte)3);
            Op(22, 0, 0, 0);
            Op(22, 0, 0, 0);
            Op(50, 2, 1, 1);
            writer.Write((byte)0);
            Op(55, 1, 1, 3);
            writer.Write((byte)0);
            Op(68, 3, 3);
            writer.Write((byte)1);
            Op(80, 2);
            Op(80, 0);
            Op(80, 0);
        }
        return stream.ToArray();

        void Handler(int id, int entry, params byte[] tags)
        {
            writer.Write(id);
            writer.Write(entry);
            writer.Write(tags.Length);
            writer.Write(tags);
        }

        void Op(ushort opcode, params int[] operands)
        {
            writer.Write(opcode);
            foreach (int word in operands) writer.Write(word);
        }
    }

    private static void Check(bool condition)
    {
        if (!condition) throw new InvalidOperationException("Failed assertion.");
    }
}
