using System.Diagnostics;
using System.Text;
using OpenPathologic.Formats.Scripts;
using static OpenPathologic.Formats.Tests.TestRunner;

namespace OpenPathologic.Formats.Tests;

internal static class ScriptTests
{
    public static void Run(TestRunner runner)
    {
        MainStringsTests.Run(runner);
        runner.Test("script: a scene tests the result of FindActor before sending Trigger", () =>
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            writer.Write(0L); // No globals or pool
            writer.Write(2);
            writer.Write("FindActor");
            writer.Write(2);
            writer.Write("Trigger");
            writer.Write(2);
            writer.Write(0L);
            writer.Write(1);
            writer.Write(0L);
            writer.Write(0L);
            writer.Write(7);
            Instruction(writer, 23, 3);
            writer.Write(new byte[] { 4, 4, 5 });
            CallActor(0, 3);
            Instruction(writer, 45, 1);
            writer.Write((byte)0);
            Instruction(writer, 15, 1);
            writer.Write(5);
            writer.Write(new byte[] { 0, 1, 0 });
            Instruction(writer, 80, 3);
            CallActor(1, 2);
            Instruction(writer, 80, 3);
            string source = GenerateRuntime(null, stream.ToArray());
            Check(source.Contains("v[2] = services.World?.FindSceneActor((string)v[0]!) ?? 0;", StringComparison.Ordinal));
            Check(source.Contains("v[3] = WorldStart.IsAbsent(v[2]);", StringComparison.Ordinal));
            Check(source.Contains("if (!Convert.ToBoolean(v[3], CultureInfo.InvariantCulture)) goto L5;", StringComparison.Ordinal));
            Check(source.Contains("services.World?.TriggerSceneActor((int)v[2]!, (string)v[1]!);", StringComparison.Ordinal));

            void CallActor(int index, int textSlot)
            {
                Instruction(writer, 83, index);
                writer.Write(1);
                writer.Write((byte)0);
                writer.Write(textSlot);
                writer.Write((byte)0);
            }
        });
        runner.Test("script: local read pushes one value for a truth test", () =>
        {
            var op = new ScriptInstruction(0, 16, [3, 0, 0, 0], null, null, null, null);
            Check(SceneOperation.Decode(op) is { Kind: SceneOperationKind.ReadLocal, First: 3 });
            Check(ScriptSemantics.Inspect(op).Delta == 1);
        });
        runner.Test("script: ENG-33b world start operand forms", () =>
        {
            static SceneOperation Decode(ushort opcode, params byte[] operands) =>
                SceneOperation.Decode(new ScriptInstruction(0, opcode, operands, null, null, null, null));
            static byte[] Pair(int first, int second, byte flag) =>
                [.. BitConverter.GetBytes(first), .. BitConverter.GetBytes(second), flag];
            static byte[] Triple(int first, int second, int third, byte flag) =>
                [.. BitConverter.GetBytes(first), .. BitConverter.GetBytes(second), .. BitConverter.GetBytes(third), flag];
            Check(Decode(25, 15, 0, 0, 0) is { Kind: SceneOperationKind.ReadGlobal, First: 15 });
            Check(Decode(28, 13, 0, 0, 0, 0) is { Kind: SceneOperationKind.StoreGlobal, First: 13 });
            Check(Decode(43, Pair(2, 1, 1)) is { Kind: SceneOperationKind.LessOrEqual, First: 2, Second: 1 });
            Check(Decode(44, Pair(4, 1, 1)).Kind == SceneOperationKind.GreaterOrEqual);
            Check(Decode(42, Pair(6, 1, 1)).Kind == SceneOperationKind.Greater);
            Check(Decode(40, Pair(6, 1, 1)).Kind == SceneOperationKind.NotEqual);
            Check(Decode(41, Pair(4, 7, 0)) is { Kind: SceneOperationKind.Less, First: 4, Second: 7 });
            Check(Decode(31, Pair(1, 7, 0)).Kind == SceneOperationKind.Concat);
            Check(Decode(33, Pair(1, 8, 1)) is { Kind: SceneOperationKind.Multiply, First: 1, Second: 8 });
            Check(Decode(36, Pair(2, 1, 1)).Kind == SceneOperationKind.BitAnd);
            Check(Decode(45, 2, 0, 0, 0, 0) is { Kind: SceneOperationKind.IsAbsent, First: 2 });
            Check(Decode(46, 2, 0, 0, 0, 0) is { Kind: SceneOperationKind.IsPresent, First: 2 });
            Check(Decode(50, Triple(2, 1, 2, 1)) is { Kind: SceneOperationKind.Subtract, Third: 2 });
            Check(Decode(51, Triple(1, 3, 2, 1)) is { Kind: SceneOperationKind.Product, First: 1, Second: 3, Third: 2 });
            Check(Decode(53, Triple(12, 1, 4, 1)) is { Kind: SceneOperationKind.Remainder, Third: 4 });
            Check(Decode(57, Triple(2, 1, 6, 2)) is { Kind: SceneOperationKind.StoreEqual, Third: 6 });
            Check(Decode(15, 1, 0, 0, 0, 9, 0, 0, 0, 1, 1, 0).Kind == SceneOperationKind.JumpIfTrue);
            Check(Decode(15, 1, 0, 0, 0, 9, 0, 0, 0, 0, 1, 0).Kind == SceneOperationKind.JumpIfFalse);
            Check(Decode(32, Pair(4, 1, 1)) is { Kind: SceneOperationKind.Difference, First: 4, Second: 1 });
            Check(Decode(37, Pair(3, 1, 1)).Kind == SceneOperationKind.BitOr);
            Check(Decode(48, 1, 0, 0, 0, 1) is { Kind: SceneOperationKind.Not, First: 1 });
            Check(Decode(52, Triple(2, 1, 5, 2)) is { Kind: SceneOperationKind.Divide, Third: 5 });
            Check(Decode(52, Triple(4, 1, 3, 1)).Kind == SceneOperationKind.Divide);
            Check(Decode(22, [.. BitConverter.GetBytes(-1f), .. BitConverter.GetBytes(2f), .. BitConverter.GetBytes(0.5f)])
                .Value is System.Numerics.Vector3 { X: -1, Y: 2, Z: 0.5f });
            // Higher flag bits and unproven opcodes stay unsupported.
            foreach ((ushort opcode, byte[] operands) in new (ushort, byte[])[]
                { (41, Pair(4, 7, 64)), (28, [1, 0, 0, 0, 1]), (52, Triple(2, 1, 2, 65)), (55, Triple(2, 1, 3, 2)),
                    (59, Triple(1, 4, 5, 64)), (59, Triple(1, 4, 5, 3)), (59, Pair(1, 4, 0)),
                    (61, Triple(2, 1, 4, 0)), (61, Triple(2, 1, 4, 65)), (61, Pair(2, 1, 1)),
                    (37, Pair(1, 1, 0)), (48, [2, 0, 0, 0, 1]), (22, [.. BitConverter.GetBytes(float.NaN), .. new byte[8]]) })
            {
                try
                {
                    Decode(opcode, operands);
                    Check(false);
                }
                catch (UnsupportedFormatException) { }
            }
        });
        runner.Test("script: dialogue local and group references", () =>
        {
            static SceneOperation Decode(ushort opcode, params byte[] operands) =>
                SceneOperation.Decode(new ScriptInstruction(0, opcode, operands, null, null, null, null));
            byte[] pair = [1, 0, 0, 0, 2, 0, 0, 0];
            Check(Decode(24, 5, 0, 0, 0, 0, 2, 0, 0, 0) is { Kind: SceneOperationKind.HorizontalComponent, First: 5, Second: 2 });
            Check(Decode(6, pair) is { Kind: SceneOperationKind.CopyGroup, First: 1, Second: 2 });
            Check(Decode(39, [.. pair, 64]) is { Kind: SceneOperationKind.EqualGroup, First: 1, Second: 2 });
            Check(Decode(3, [.. pair[..4], .. BitConverter.GetBytes(2f)]) is { Kind: SceneOperationKind.Assign, Value: 2f });
        });

        runner.Test("script: ENG-33e room object operand forms", () =>
        {
            static SceneOperation Decode(ushort opcode, params byte[] operands) =>
                SceneOperation.Decode(new ScriptInstruction(0, opcode, operands, null, null, null, null));
            byte[] triple = [2, 0, 0, 0, 1, 0, 0, 0, 4, 0, 0, 0, 1];
            Check(Decode(58, triple) is { Kind: SceneOperationKind.StoreNotEqual, First: 2, Second: 1, Third: 4 });
            Check(Decode(66, 1, 0, 0, 0, 3, 0, 0, 0, 1) is { Kind: SceneOperationKind.StoreNot, First: 1, Second: 3 });
            Check(Decode(66, 2, 0, 0, 0, 2, 0, 0, 0, 0) is { Kind: SceneOperationKind.StoreNot, First: 2, Second: 2 });
            Check(Decode(87, 0, 0, 0, 0) is { Kind: SceneOperationKind.HandlerEvent, First: 0, Value: 87 });
            Check(Decode(86, 26, 0, 0, 0) is { Kind: SceneOperationKind.HandlerEvent, First: 26, Value: 86 });
            Check(Decode(88, 6, 0, 0, 0, 2, 0, 0, 0, 1, 0, 0, 0, 2) is { Kind: SceneOperationKind.HasMethod, First: 6, Second: 2, Third: 1 });
            // Group destinations (flag 128), flag 33 and the method probe 88 with flag 130 stay unsupported.
            foreach ((ushort opcode, byte[] operands) in new (ushort, byte[])[]
                { (66, [1, 0, 0, 0, 3, 0, 0, 0, 128]), (58, [.. triple[..12], 33]), (88, [2, 0, 0, 0, 2, 0, 0, 0, 1, 0, 0, 0, 130]) })
            {
                try
                {
                    Decode(opcode, operands);
                    Check(false);
                }
                catch (UnsupportedFormatException) { }
            }
        });
        runner.Test("script: literal call and loop through generated C#", () =>
        {
            byte[] bytes = Loop();
            ScriptData script = ScriptReader.Parse(bytes);
            Check(script is { InstructionCount: 5, UnknownOpcode: null, Imports: [{ Name: "Ping", ArgumentCount: 1 }] });
            Check(script.Instructions is [{ Opcode: 20, Literal: "a\"b" }, { ImportIndex: 0 },
            { Opcode: 26 }, { TargetIndex: 0 }, { Opcode: 80 }]);
            Check(ScriptFlow.Recover(script) is [
            { EventId: null, LoopStart: 0, Calls: [{ Name: "Ping", Text: "a\"b" }] }]);
            Check(Generate(bytes) == """
                internal static class GeneratedScript
                {
                    internal static System.Collections.Generic.IEnumerable<string> Run(IServices services)
                    {
                        while (true)
                        {
                            yield return services.Call_Ping("a\u0022b");
                        }
                    }
                }
                """.ReplaceLineEndings());
        });

        runner.Test("script: ENG-38e opcode 32 stack difference reaches runtime C# without a stub", () =>
        {
            string source = GenerateRuntime("--quests", Difference());
            Check(source.Contains("v[2] = WorldStart.Subtract(v[0], v[1]);", StringComparison.Ordinal));
            Check(source.Contains("v[3] = WorldStart.Subtract(v[3], v[2]);", StringComparison.Ordinal));
            Check(!source.Contains("Unproven(", StringComparison.Ordinal));
        });
        runner.Test("script: 49 adds locals in place without popping either slot", () =>
        {
            string source = GenerateRuntime("--objects", WaitingObject(localOperation: 49, destination: 1));
            Check(source.Contains("v[1] = WorldStart.Add(v[1], args[^2]);", StringComparison.Ordinal));
            Check(!source.Contains("Unproven(", StringComparison.Ordinal));
        });
        runner.Test("script: 49 stores the sum in a vector group slot and pops the position", () =>
        {
            static byte[] Retreat(byte tag) => Actor(5, tag, writer =>
            {
                for (int i = 0; i < 2; i++)
                {
                    writer.Write((ushort)22);
                    writer.Write(2f + i);
                    writer.Write(1f);
                    writer.Write(-3f);
                }
                Instruction(writer, 49, 1);
                writer.Write(2);
                writer.Write(0);
                writer.Write((byte)33);
                Instruction(writer, 80, 1);
            });
            string source = GenerateRuntime("--quests", Retreat(6));
            Check(source.Contains("groups[0][0] = QuestMath.Add(v[1], v[0]);", StringComparison.Ordinal));
            Check(!source.Contains("Unproven(", StringComparison.Ordinal));
            Check(GenerateRuntime("--quests", Retreat(2)).Contains("services.Unproven(2, 49);", StringComparison.Ordinal));
        });
        runner.Test("script: 60 and 62 store a comparison before popping zero, one or two slots", () =>
        {
            foreach ((byte opcode, string method) in new[] { ((byte)60, "Greater"), ((byte)62, "GreaterOrEqual") })
            {
                string source = GenerateRuntime("--objects", WaitingObject(comparison: opcode, localOperation: opcode));
                Check(source.Contains($"args[^3] = WorldStart.{method}(v[1], args[^2]);", StringComparison.Ordinal));
                Check(source.Contains($"v[0] = WorldStart.{method}(v[2], v[3]);", StringComparison.Ordinal));
                Check(source.Contains($"v[0] = WorldStart.{method}(v[3], v[4]);", StringComparison.Ordinal));
                Check(!source.Contains("Unproven(", StringComparison.Ordinal));
            }
        });
        runner.Test("script: local 59 stores a strict comparison in the caller without popping", () =>
        {
            byte[] bytes = WaitingObject();
            ScriptInstruction compare = ScriptReader.Parse(bytes).Instructions.Single(op => op.Opcode == 59 && op.Operands[^1] == 0);
            Check(ScriptSemantics.Inspect(compare).Delta == 0);
            Check(SceneOperation.Decode(compare) is { Kind: SceneOperationKind.StoreLess, First: 1, Second: 4, Third: 5 });
            string source = GenerateRuntime("--objects", bytes);
            Check(source.Contains("args[^3] = Convert.ToSingle(v[1], CultureInfo.InvariantCulture) < Convert.ToSingle(args[^2], CultureInfo.InvariantCulture);", StringComparison.Ordinal));
            Check(!source.Contains("Unproven(", StringComparison.Ordinal));
        });
        runner.Test("script: 12 sets a group vector without consuming a local and Y round-trips through the stack", () =>
        {
            static byte[] VectorActor(byte tag, float y) => Actor(5, tag, writer =>
            {
                Instruction(writer, 12, 0);
                writer.Write(-2.5f);
                writer.Write(y);
                writer.Write(7f);
                Instruction(writer, 24, 0);
                writer.Write((byte)1);
                writer.Write(1);
                Instruction(writer, 27, 0);
                writer.Write(1);
                writer.Write((byte)1);
                Instruction(writer, 80, 0);
            });
            byte[] bytes = VectorActor(6, 3f);
            var code = ScriptReader.Parse(bytes).Instructions;
            Check(SceneOperation.Decode(code[0]) is
            {
                Kind: SceneOperationKind.SetGroup, First: 0,
                Value: System.Numerics.Vector3 { X: -2.5f, Y: 3, Z: 7 }
            });
            Check(ScriptSemantics.Inspect(code[0]).Delta == 0 && ScriptSemantics.Inspect(code[1]).Delta == 1 &&
                ScriptSemantics.Inspect(code[2]).Delta == -1);
            string source = GenerateRuntime("--quests", bytes);
            Check(source.Contains("groups[0][0] = new Vector3(-2.5f, 3f, 7f);", StringComparison.Ordinal));
            Check(source.Contains("v[0] = QuestMath.Vector(groups[0][0]).Y;", StringComparison.Ordinal));
            Check(source.Contains("groups[0][0] = QuestMath.Vector(groups[0][0]) with { Y =", StringComparison.Ordinal));
            foreach (byte[] invalid in new[] { VectorActor(1, 3), VectorActor(6, float.PositiveInfinity) })
                Check(GenerateRuntime("--quests", invalid).Contains("services.Unproven(0, 12);", StringComparison.Ordinal));
        });
        runner.Test("script: 27 writes X and Z of a local vector that was only declared", () =>
        {
            static byte[] Turn(int component) => Actor(6, 6, writer =>
            {
                Instruction(writer, 23, 1);
                writer.Write((byte)6);
                Instruction(writer, 24, 1);
                writer.Write((byte)0);
                writer.Write(0);
                Instruction(writer, 2, 1);
                writer.Write(4);
                Instruction(writer, 27, 2);
                writer.Write(component);
                writer.Write((byte)0);
                Instruction(writer, 80, 1);
            });
            foreach ((int component, string name) in new[] { (0, "X"), (2, "Z") })
                Check(GenerateRuntime("--quests", Turn(component)).Contains($"?? Vector3.Zero) with {{ {name} = ", StringComparison.Ordinal));
            Check(GenerateRuntime("--quests", Turn(3)).Contains("services.Unproven(", StringComparison.Ordinal));
        });
        runner.Test("script: a rearmed hold needs the matching timer and an explicit group stop", () =>
        {
            string source = GenerateRuntime("--quests", TimerHold());
            Check(source.Contains("services.Hold(Resume()); yield break;", StringComparison.Ordinal));
            Check(source.Contains("Timer: id => services.Run(", StringComparison.Ordinal));
            Check(source.Contains("Receive: text => services.Run(", StringComparison.Ordinal));
            Check(source.Contains("yield return services.Sleep(", StringComparison.Ordinal));
            Check(!source.Contains("Unproven(", StringComparison.Ordinal));
            foreach (byte[] invalid in new[] { TimerHold(timer: 8), TimerHold(cancel: 8), TimerHold(rearm: 8),
                         TimerHold(signal: "ResetAAS"), TimerHold(inverted: true) })
                Check(GenerateRuntime("--quests", invalid).Contains("services.Unproven(5, 83);", StringComparison.Ordinal));
        });
        runner.Test("script: constant true hold loop is terminal but a false condition is not recognized", () =>
        {
            static byte[] Loop(byte condition) => Actor(7, 1, writer =>
            {
                writer.Write((ushort)17);
                writer.Write(condition);
                Instruction(writer, 15, 1);
                writer.Write(5);
                writer.Write(new byte[] { 0, 1, 0 });
                Instruction(writer, 83, 0);
                Instruction(writer, 26, 0);
                Instruction(writer, 14, 0);
                Instruction(writer, 80, 0);
            });
            Check(GenerateRuntime("--quests", Loop(1)).Contains("host.Hold(); yield break;", StringComparison.Ordinal));
            Check(GenerateRuntime("--quests", Loop(0)).Contains("services.Unproven(2, 83);", StringComparison.Ordinal));
        });
        runner.Test("script: hold after a load test requires the helper result and the unloaded branch", () =>
        {
            static byte[] Wait(byte polarity, string native, bool direction = false) => Actor(direction ? 16 : 15, 6, writer =>
            {
                Instruction(writer, 23, 1);
                writer.Write((byte)1);
                Instruction(writer, 79, direction ? 10 : 9);
                Instruction(writer, 26, 0);
                Instruction(writer, 48, 1);
                writer.Write((byte)1);
                Instruction(writer, 15, 1);
                writer.Write(direction ? 7 : 8);
                writer.Write(new byte[] { polarity, 1, 0 });
                Instruction(writer, 83, 0);
                Instruction(writer, 26, 0);
                if (direction)
                {
                    Instruction(writer, 83, 2);
                    writer.Write(0);
                    writer.Write((byte)1);
                    Instruction(writer, 26, 0);
                }
                else Instruction(writer, 14, 0);
                Instruction(writer, 80, 0);
                Instruction(writer, 23, 2);
                writer.Write(new byte[] { 1, 1 });
                Instruction(writer, 83, 1);
                writer.Write(1);
                writer.Write((byte)0);
                Instruction(writer, 26, 0);
                Instruction(writer, 0, 1);
                writer.Write(3);
                Instruction(writer, 80, 2);
            }, native);
            Check(GenerateRuntime("--quests", Wait(0, "IsLoaded")).Contains("host.Hold(); yield break;", StringComparison.Ordinal));
            string direction = GenerateRuntime("--quests", Wait(0, "IsLoaded", direction: true));
            Check(direction.Contains("host.Hold(); yield break;", StringComparison.Ordinal));
            Check(direction.Contains("goto L7;", StringComparison.Ordinal) && direction.Contains("services.Call(\"GetDirection\"", StringComparison.Ordinal));
            foreach (byte[] invalid in new[] { Wait(1, "IsLoaded"), Wait(0, "Other") })
                Check(GenerateRuntime("--quests", invalid).Contains("services.Unproven(5, 83);", StringComparison.Ordinal));
        });
        runner.Test("script: hold after removal ends the coroutine only for self", () =>
        {
            static byte[] Removal(string owner) => Actor(15, 5, writer =>
            {
                Instruction(writer, 23, 1);
                writer.Write((byte)5);
                Instruction(writer, 79, 9);
                Instruction(writer, 26, 0);
                Instruction(writer, 83, 2);
                writer.Write(1);
                writer.Write((byte)0);
                Instruction(writer, 26, 1);
                Instruction(writer, 83, 0);
                Instruction(writer, 26, 0);
                Instruction(writer, 23, 0);
                Instruction(writer, 80, 0);
                Instruction(writer, 23, 2);
                writer.Write(new byte[] { 5, 5 });
                Instruction(writer, 83, 1);
                writer.Write(1);
                writer.Write((byte)0);
                Instruction(writer, 26, 0);
                Instruction(writer, 0, 1);
                writer.Write(3);
                Instruction(writer, 80, 2);
            }, owner, "RemoveActor");
            Check(GenerateRuntime("--quests", Removal("self")).Contains("host.Hold(); yield break;", StringComparison.Ordinal));
            Check(GenerateRuntime("--quests", Removal("Other")).Contains("services.Unproven(5, 83);", StringComparison.Ordinal));
        });
        runner.Test("script: group wait suspends the entry and refuses an inverted back edge", () =>
        {
            string source = GenerateRuntime("--objects", WaitingObject());
            Check(source.Contains("host.Hold();", StringComparison.Ordinal));
            Check(source.Contains("if (WorldStart.Truth(v[0])) return;", StringComparison.Ordinal));
            Check(!source.Contains("goto L1;", StringComparison.Ordinal));
            Check(GenerateRuntime("--objects", WaitingObject(inverted: true)).Contains("services.Unproven(1, 83);", StringComparison.Ordinal));
        });
        runner.Test("script: stored less-than consumes one or two temporaries before returning", () =>
        {
            string source = GenerateRuntime("--objects", WaitingObject());
            Check(source.Contains("v[0] = Convert.ToSingle(v[2], CultureInfo.InvariantCulture) < Convert.ToSingle(v[3], CultureInfo.InvariantCulture);", StringComparison.Ordinal));
            Check(source.Contains("v[0] = Convert.ToSingle(v[3], CultureInfo.InvariantCulture) < Convert.ToSingle(v[4], CultureInfo.InvariantCulture);", StringComparison.Ordinal));
        });
        runner.Test("script: actor timer compares a local flag with a group flag without consuming either", () =>
        {
            var op = new ScriptInstruction(0, 40, [1, 0, 0, 0, 2, 0, 0, 0, 64], null, null, null, null);
            Check(SceneOperation.Decode(op) is { Kind: SceneOperationKind.NotEqualGroup, First: 1, Second: 2 });
            Check(ScriptSemantics.Inspect(op) is { Delta: 1, ProducesTemporary: true });
            Throws<UnsupportedFormatException>(() => SceneOperation.Decode(op with { Operands = [.. op.Operands.Take(8), 65] }));
        });
        runner.Test("script: 61 stores an inclusive comparison using slots before either pop", () =>
        {
            byte[] bytes = WaitingObject(comparison: 61);
            ScriptInstruction[] comparisons = [.. ScriptReader.Parse(bytes).Instructions.Where(op => op.Opcode == 61)];
            Check(comparisons.Length == 2);
            Check(SceneOperation.Decode(comparisons[0]) is { Kind: SceneOperationKind.StoreLessOrEqual, First: 2, Second: 1, Third: 4 });
            Check(ScriptSemantics.Inspect(comparisons[0]).Delta == -1 && ScriptSemantics.Inspect(comparisons[1]).Delta == -2);
            string source = GenerateRuntime("--objects", bytes);
            Check(source.Contains("v[0] = Convert.ToSingle(v[2], CultureInfo.InvariantCulture) <= Convert.ToSingle(v[3], CultureInfo.InvariantCulture);", StringComparison.Ordinal));
            Check(source.Contains("v[0] = Convert.ToSingle(v[3], CultureInfo.InvariantCulture) <= Convert.ToSingle(v[4], CultureInfo.InvariantCulture);", StringComparison.Ordinal));
        });
        runner.Test("script: playback holds handler 26 only for a matching pair of events", () =>
        {
            string source = GenerateRuntime("--quests", Playback(26));
            Check(source.Contains("if (services.Actor.IsAnimationRequested) return;", StringComparison.Ordinal));
            Check(source.Contains("services.Call(\"PlayAnimation\", a);", StringComparison.Ordinal));
            Check(source.Contains("host.Hold(); return;", StringComparison.Ordinal));
            Check(!source.Contains("Unproven(", StringComparison.Ordinal));
            Check(GenerateRuntime("--quests", Playback(9)).Contains("services.Unproven(4, 83);", StringComparison.Ordinal));
        });
        runner.Test("script: handler and empty allocation before a flag call", () =>
        {
            byte[] bytes = Build(6, writer =>
            {
                Instruction(writer, 80, 0);
                Instruction(writer, 23, 0);
                writer.Write((ushort)17);
                writer.Write((byte)1);
                Call(writer);
                Instruction(writer, 80, 0);
            }, handler: true);
            Check(ScriptFlow.Recover(ScriptReader.Parse(bytes)) is
                [{ Calls.Count: 0 }, { EventId: 12, LoopStart: null, Calls: [{ Flag: 1 }] }]);
        });

        runner.Test("script: named slot, variable tags and method descriptors", () =>
        {
            byte[] bytes = Build(3, writer =>
            {
                Instruction(writer, 23, 2);
                writer.Write(new byte[] { 1, 3 });
                foreach (ushort opcode in new ushort[] { 84, 85 })
                {
                    Instruction(writer, opcode, 0);
                    writer.Write(0);
                    writer.Write(1);
                    writer.Write(new byte[5]);
                }
            }, namedSlot: true);
            ScriptData script = ScriptReader.Parse(bytes);
            Check(script.Slots is [{ Tag: 3, Name: "Q" }]);
            Check(script.Instructions is [{ Operands.Count: 6 }, { Opcode: 84, MethodName: "a" },
            { Opcode: 85, MethodName: "a" }]);
            Throws<UnsupportedFormatException>(() => ScriptFlow.Recover(script));
        });

        runner.Test("script: unknown opcode stops at its start", () =>
        {
            byte[] bytes = Build(3, writer =>
            {
                Instruction(writer, 80, 0);
                writer.Write((ushort)65535);
                Instruction(writer, 80, 0);
            });
            ScriptData script = ScriptReader.Parse(bytes);
            Check(script is { UnknownOpcode: 65535, Instructions.Count: 1 } && script.UnknownOffset == bytes.Length - 8);
            Throws<UnsupportedFormatException>(() => ScriptFlow.Recover(script));
        });

        runner.Test("script: every truncated prefix and trailing data", () =>
        {
            byte[] bytes = Loop();
            for (int i = 0; i < bytes.Length; i++)
                Throws<MalformedDataException>(() => ScriptReader.Parse(bytes.AsSpan(0, i)));
            Throws<MalformedDataException>(() => ScriptReader.Parse([.. bytes, 0]));
        });

        runner.Test("script: invalid pool, import and jump references", () =>
        {
            foreach (ushort opcode in new ushort[] { 20, 83, 14, 79 })
                Throws<MalformedDataException>(() => ScriptReader.Parse(Build(1, w => Instruction(w, opcode, -1))));
            Throws<MalformedDataException>(() => ScriptReader.Parse(Build(1, w => Instruction(w, 20, 7))));
            Throws<UnsupportedFormatException>(() => ScriptFlow.Recover(ScriptReader.Parse(Loop(1))));
        });

        runner.Test("script graph: straight line, local call and cleanup", () =>
        {
            byte[] bytes = Build(7, w =>
            {
                Instruction(w, 20, 0);
                Call(w);
                Instruction(w, 79, 5);
                Instruction(w, 80, 0);
                Instruction(w, 23, 0);
                Instruction(w, 80, 0);
            });
            ScriptGraph graph = ScriptGraph.Build(ScriptReader.Parse(bytes));
            Check(graph.Roots is [0, 2] && graph.Blocks is
                [{ Successors: [1] }, { Successors: [] }, { EntryDepth: 0 }]);
            var result = GenerateArchive(bytes);
            Check(result.Structured.Contains("s.Call_Ping(f.Arg(1, 0))", StringComparison.Ordinal));
            Check(!result.Structured.Contains("Unproven", StringComparison.Ordinal));
        });

        runner.Test("script graph: diamond becomes if and else, retains unknown predicate", () =>
        {
            byte[] bytes = Build(6, w =>
            {
                Branch(w, 4);
                Instruction(w, 26, 0);
                Instruction(w, 14, 5);
                Instruction(w, 23, 0);
                Instruction(w, 80, 0);
            });
            ScriptGraph graph = ScriptGraph.Build(ScriptReader.Parse(bytes));
            Check(graph.CheckedJoinCount == 1 && graph.Blocks[3].EntryDepth == 0);
            var result = GenerateArchive(bytes);
            Check(result.Baseline.Contains("goto L2", StringComparison.Ordinal));
            Check(result.Structured.Contains("if (!Unproven.Op(15,", StringComparison.Ordinal));
            Check(result.Structured.Contains("else", StringComparison.Ordinal));
            Check(!result.Structured.Contains("goto", StringComparison.Ordinal));
        });

        runner.Test("script graph: natural loop and back edge balance", () =>
        {
            var result = GenerateArchive(Loop());
            Check(result.Baseline.Contains("goto L0", StringComparison.Ordinal));
            Check(result.Structured.Contains("while (true)", StringComparison.Ordinal));
            Throws<MalformedDataException>(() => ScriptGraph.Build(ScriptReader.Parse(Loop(1))));
        });

        runner.Test("script graph: loop exit and expression consuming two temporaries", () =>
        {
            byte[] bytes = Build(6, w =>
            {
                Instruction(w, 18, 10);
                Instruction(w, 18, 20);
                Instruction(w, 39, 2);
                w.Write(1);
                w.Write((byte)2);
                Instruction(w, 15, 1);
                w.Write(5);
                w.Write(new byte[] { 0, 1, 0 });
                Instruction(w, 14, 0);
                Instruction(w, 80, 0);
            });
            var result = GenerateArchive(bytes);
            Check(result.Structured.Contains(") break;", StringComparison.Ordinal));
            Check(!result.Structured.Contains("goto", StringComparison.Ordinal));
        });

        runner.Test("script graph: two entries to a cycle keep explicit jumps", () =>
        {
            byte[] bytes = Build(4, w =>
            {
                Branch(w, 3);
                Instruction(w, 14, 3);
                Instruction(w, 14, 2);
            });
            var result = GenerateArchive(bytes);
            Check(result.Structured == result.Baseline && result.Structured.Contains("goto", StringComparison.Ordinal));
        });

        runner.Test("script graph: unknown semantics retain raw operands, unknown width fails closed", () =>
        {
            byte[] bytes = Build(2, w =>
            {
                Instruction(w, 30, 42);
                Instruction(w, 80, 0);
            });
            var result = GenerateArchive(bytes);
            Check(result.Structured.Contains("Unproven.Op(30, \"2A000000\")", StringComparison.Ordinal));
            Throws<UnsupportedFormatException>(() => ScriptGraph.Build(ScriptReader.Parse(
                Build(1, w => w.Write(ushort.MaxValue)))));
        });

        runner.Test("script graph: expression inputs must exist before pushing the result", () =>
        {
            byte[] bytes = Build(3, w =>
            {
                Instruction(w, 18, 1);
                Instruction(w, 31, 2);
                w.Write(1);
                w.Write((byte)2);
                Instruction(w, 80, 0);
            });
            Throws<MalformedDataException>(() => ScriptGraph.Build(ScriptReader.Parse(bytes)));
        });

        runner.Test("script graph: bad stack counts, unequal arms and nonzero return", () =>
        {
            foreach (int count in new[] { 1, -1 })
                Throws<MalformedDataException>(() => ScriptGraph.Build(ScriptReader.Parse(
                    Build(1, w => Instruction(w, 26, count)))));
            Throws<MalformedDataException>(() => ScriptGraph.Build(ScriptReader.Parse(Build(4, w =>
            {
                Branch(w, 3);
                Instruction(w, 20, 0);
                Instruction(w, 80, 0);
            }))));
            Throws<MalformedDataException>(() => ScriptGraph.Build(ScriptReader.Parse(Build(2, w =>
            {
                Instruction(w, 20, 0);
                Instruction(w, 80, 0);
            }))));
        });

        runner.Test("script: bounded fields and size", () =>
        {
            Throws<UnsupportedFormatException>(() => ScriptReader.Parse(new byte[ScriptReader.MaxSize + 1]));
            Throws<UnsupportedFormatException>(() => ScriptReader.Parse([255, 255, 255, 255]));
            Throws<UnsupportedFormatException>(() => ScriptReader.Parse(Build(1, w => Instruction(w, 23, -1))));
            Throws<UnsupportedFormatException>(() => ScriptReader.Parse(Build(1, w =>
            {
                Instruction(w, 84, 0);
                w.Write(0);
                w.Write(-1);
            })));
        });
    }

    private static byte[] Loop(int target = 0) => Build(5, writer =>
    {
        Instruction(writer, 20, 0);
        Call(writer);
        Instruction(writer, 14, target);
        Instruction(writer, 80, 0);
    });

    private static void Call(BinaryWriter writer)
    {
        Instruction(writer, 83, 0);
        writer.Write(1);
        writer.Write((byte)0);
        Instruction(writer, 26, 1);
    }

    private static void Instruction(BinaryWriter writer, ushort opcode, int operand)
    {
        writer.Write(opcode);
        writer.Write(operand);
    }

    private static byte[] Build(int count, Action<BinaryWriter> code, bool handler = false,
        bool namedSlot = false)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(namedSlot ? 1 : 0);
        if (namedSlot) writer.Write(new byte[] { 3, 1, 1, (byte)'Q' });
        byte[] pool = Encoding.Unicode.GetBytes("a\"b\0");
        writer.Write(pool.Length);
        writer.Write(pool);
        writer.Write(1);
        writer.Write("Ping");
        writer.Write(1);
        writer.Write(0); // Initial group and entry
        writer.Write(0);
        writer.Write(1); // One group
        writer.Write(0);
        writer.Write(0);
        writer.Write(handler ? 1 : 0);
        if (handler)
        {
            writer.Write(12);
            writer.Write(1);
            writer.Write(0);
        }
        writer.Write(0); // No outer handlers
        writer.Write(count);
        code(writer);
        return stream.ToArray();
    }

    private static void Branch(BinaryWriter writer, int target)
    {
        writer.Write((ushort)17);
        writer.Write((byte)1);
        Instruction(writer, 15, 1);
        writer.Write(target);
        writer.Write(new byte[] { 0, 1, 0 });
    }

    private static (string Baseline, string Structured) GenerateArchive(byte[] bytes)
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory();
        try
        {
            WriteArchive(Path.Combine(folder.FullName, "Scripts.vfs"), bytes);
            string output = Path.Combine(folder.FullName, "result");
            RunCli(folder.FullName, output, 0);
            string Read(string level) => File.ReadAllText(Path.Combine(output, level, "Script0.cs"));
            string baseline = Read("baseline");
            RunCli(folder.FullName, output, 2);
            Check(Read("baseline") == baseline);
            return (baseline, Read("structured"));
        }
        finally { folder.Delete(recursive: true); }
    }

    private static void WriteArchive(string path, byte[] bytes)
    {
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write("LP1C"u8);
        writer.Write(0);
        writer.Write(1);
        writer.Write("x.bin");
        writer.Write(bytes.Length);
        writer.Write(34);
        writer.Write(0L);
        writer.Write(bytes);
    }

    private static void WriteScripts(string path, params (string Name, byte[] Data)[] entries)
    {
        using var archive = new BinaryWriter(File.Create(path));
        archive.Write("LP1C"u8);
        archive.Write(0);
        archive.Write(entries.Length);
        int offset = 12 + entries.Sum(entry => 17 + entry.Name.Length);
        foreach ((string name, byte[] data) in entries)
        {
            archive.Write(name);
            archive.Write(data.Length);
            archive.Write(offset);
            archive.Write(0L);
            offset += data.Length;
        }
        foreach (var entry in entries) archive.Write(entry.Data);
    }

    private static string GenerateRuntime(string? option, byte[] script)
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory();
        try
        {
            WriteScripts(Path.Combine(folder.FullName, "Scripts.vfs"), ("x.bin", Scene()), ("test.bin", script));
            string output = Path.Combine(folder.FullName, "out");
            string cli = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../..", "src", "OpenPathologic.Cli",
                "bin", "Debug", "net10.0", "OpenPathologic.Cli.dll"));
            string scene = option == null ? "test.bin" : "x.bin";
            string[] extras = option == null ? [] : [option, "test.bin"];
            using Process process = Process.Start(new ProcessStartInfo("dotnet",
                [cli, "script-transpile", folder.FullName, output, "--script", scene, "--target", "runtime", .. extras])
            { RedirectStandardError = true }) ?? throw new TestFailureException("Could not start the CLI.");
            string error = process.StandardError.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode != 0) throw new TestFailureException(error);
            return File.ReadAllText(Path.Combine(output, "ImportedScene.g.cs"));
        }
        finally { folder.Delete(recursive: true); }
    }

    // One group slot and a separate, empty unload handler.
    private static byte[] Actor(int count, byte tag, Action<BinaryWriter> code, string native = "IsLoaded", string action = "GetDirection")
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(0L);
        writer.Write(3);
        writer.Write("Hold");
        writer.Write(0);
        writer.Write(native);
        writer.Write(1);
        writer.Write(action);
        writer.Write(1);
        writer.Write(0L);
        writer.Write(1);
        writer.Write(1);
        writer.Write(tag);
        writer.Write(0);
        writer.Write(1);
        writer.Write(6);
        writer.Write(count - 1);
        writer.Write(0L);
        writer.Write(count);
        code(writer);
        Instruction(writer, 80, 0);
        return stream.ToArray();
    }

    private static byte[] WaitingObject(bool inverted = false, ushort comparison = 59, ushort localOperation = 59, int destination = 5)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(0L); // No slots or pool
        writer.Write(1);
        writer.Write("Hold");
        writer.Write(0);
        writer.Write(0L); // Group and entry
        writer.Write(1);
        writer.Write(1);
        writer.Write((byte)1);
        writer.Write(0);
        writer.Write(1);
        writer.Write(0); // Use handler
        writer.Write(6);
        writer.Write(1);
        writer.Write((byte)5);
        writer.Write(0);
        writer.Write(18);
        Instruction(writer, 8, 0);
        writer.Write((byte)0);
        Instruction(writer, 83, 0);
        Instruction(writer, 26, 0);
        Instruction(writer, 48, 0);
        writer.Write((byte)128);
        Instruction(writer, 15, 1);
        writer.Write(1);
        writer.Write(new byte[] { inverted ? (byte)0 : (byte)1, 1, 0 });
        Instruction(writer, 80, 0);
        Instruction(writer, 23, 3);
        writer.Write(new byte[] { 1, 2, 2 });
        Instruction(writer, 18, 7);
        Instruction(writer, comparison, 2);
        writer.Write(1);
        writer.Write(4);
        writer.Write((byte)1);
        Instruction(writer, 18, 3);
        Instruction(writer, 18, 4);
        Instruction(writer, comparison, 2);
        writer.Write(1);
        writer.Write(5);
        writer.Write((byte)2);
        Instruction(writer, 79, 15);
        Instruction(writer, 26, 3);
        Instruction(writer, 80, 0);
        Instruction(writer, 23, 2);
        writer.Write(new byte[] { 2, 2 });
        Instruction(writer, localOperation, 1);
        writer.Write(4);
        writer.Write(destination);
        writer.Write((byte)0);
        Instruction(writer, 80, 2);
        return stream.ToArray();
    }

    private static byte[] TimerHold(int timer = 3, int cancel = 3, int rearm = 3, string signal = "StopGroup0", bool inverted = false)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(0);
        byte[] pool = Encoding.Unicode.GetBytes("continue\0");
        writer.Write(pool.Length);
        writer.Write(pool);
        int[] counts = [2, 0, 1, 1, 0];
        string[] names = ["SetTimer", "Hold", "KillTimer", "Sleep", signal];
        writer.Write(names.Length);
        for (int i = 0; i < names.Length; i++)
        {
            writer.Write(names[i]);
            writer.Write(counts[i]);
        }
        writer.Write(0L);
        writer.Write(1);
        writer.Write(0L);
        writer.Write(2);
        Handler(7, 14, 2);
        Handler(26, 21, 4);
        writer.Write(0);
        writer.Write(30);
        Instruction(writer, 23, 0);
        Arm(3);
        Native(1);
        Instruction(writer, 18, cancel);
        Native(2);
        Instruction(writer, 18, 1);
        Native(3);
        Instruction(writer, 80, 0);
        Guard(18, timer, 20, inverted);
        Native(4);
        Instruction(writer, 80, 0);
        Guard(20, 0, 29, false);
        Arm(rearm);
        Instruction(writer, 80, 0);
        return stream.ToArray();

        void Handler(int id, int pc, byte tag)
        {
            writer.Write(id);
            writer.Write(pc);
            writer.Write(1);
            writer.Write(tag);
        }

        void Native(int index)
        {
            Instruction(writer, 83, index);
            for (int slot = counts[index]; slot > 0; slot--)
            {
                writer.Write(slot);
                writer.Write((byte)0);
            }
            Instruction(writer, 26, counts[index]);
        }

        void Arm(int id)
        {
            Instruction(writer, 18, id);
            Instruction(writer, 19, BitConverter.SingleToInt32Bits(4f));
            Native(0);
        }

        void Guard(ushort opcode, int literal, int exit, bool reverse)
        {
            Instruction(writer, 23, 0);
            Instruction(writer, opcode, literal);
            Instruction(writer, 39, 2);
            writer.Write(1);
            writer.Write((byte)1);
            Instruction(writer, 15, 1);
            writer.Write(exit);
            writer.Write(new byte[] { reverse ? (byte)1 : (byte)0, 1, 0 });
        }
    }

    private static byte[] Playback(int closingHandler)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(0L);
        writer.Write(2);
        writer.Write("Hold");
        writer.Write(0);
        writer.Write("PlayAnimation");
        writer.Write(0);
        writer.Write(0L);
        writer.Write(1);
        writer.Write(0L);
        writer.Write(1);
        writer.Write(26); // One text handler at instruction 1
        writer.Write(1);
        writer.Write(1);
        writer.Write((byte)4);
        writer.Write(0);
        writer.Write(8);
        Instruction(writer, 80, 0);
        Instruction(writer, 87, 26);
        Instruction(writer, 83, 1);
        Instruction(writer, 26, 0);
        Instruction(writer, 83, 0);
        Instruction(writer, 26, 0);
        Instruction(writer, 86, closingHandler);
        Instruction(writer, 80, 0);
        return stream.ToArray();
    }

    // A scene whose only instruction returns.
    private static byte[] Scene()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(0L);
        writer.Write(0);
        writer.Write(0L);
        writer.Write(1);
        writer.Write(0L);
        writer.Write(0L);
        writer.Write(1);
        writer.Write((ushort)80);
        writer.Write(0);
        return stream.ToArray();
    }

    // An actor with the entry handler and an empty text handler. The entry holds two locals (5, 3); 32 with flag 0 pushes
    // slot 2 minus slot 1; then push 7 and 32 with flag 1 reuses that temporary.
    private static byte[] Difference()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(0L);
        writer.Write(0);
        writer.Write(0L);
        writer.Write(1);
        writer.Write(0L);
        writer.Write(2);
        Handler(0, 1, 5);
        Handler(26, 9, 4, 4);
        writer.Write(0);
        writer.Write(10);
        Op(80, 0);
        Op(23, 2);
        writer.Write(new byte[] { 1, 1 });
        Op(2, 1, 5);
        Op(2, 2, 3);
        Op(32, 2, 1);
        writer.Write((byte)0);
        Op(18, 7);
        Op(32, 1, 2);
        writer.Write((byte)1);
        Op(26, 2);
        Op(80, 2);
        Op(80, 0);
        return stream.ToArray();

        void Handler(int id, int entry, params byte[] tags)
        {
            writer.Write(id);
            writer.Write(entry);
            writer.Write(tags.Length);
            writer.Write(tags);
        }

        void Op(ushort opcode, params int[] words)
        {
            writer.Write(opcode);
            foreach (int word in words) writer.Write(word);
        }
    }

    private static string Generate(byte[] bytes)
    {
        string path = Path.GetTempFileName();
        try
        {
            WriteArchive(path, bytes);
            return RunCli(path, "x.bin", 0);
        }
        finally { File.Delete(path); }
    }

    // The test project references Formats only. Exercise the CLI built before this suite.
    private static string RunCli(string input, string output, int expectedExit)
    {
        string cli = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../..", "src", "OpenPathologic.Cli",
            "bin", "Debug", "net10.0", "OpenPathologic.Cli.dll"));
        using Process process = Process.Start(new ProcessStartInfo("dotnet", [cli, "script-transpile", input, output])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true
        }) ?? throw new TestFailureException("Could not start the CLI.");
        string source = process.StandardOutput.ReadToEnd();
        string error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != expectedExit) throw new TestFailureException(error);
        return source.TrimEnd();
    }
}
