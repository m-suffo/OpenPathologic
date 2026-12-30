using System.Buffers.Binary;
using System.Globalization;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Scripts;

namespace OpenPathologic.Cli;

internal static partial class ScriptTranspiler
{
    private sealed partial class RuntimeEmitter
    {
        // Day selection stays in the dispatcher. Each validated pair of calls binds its own
        // wrapper, opening, animation loop and answer handler, including the default branch.
        private sealed record DialogueBranch(int Group, int Wrapper, int OpenPc, int Opening, int Reply,
            int WrapperLast, int WaitBlock, int IdleStart, int ResultEnd, bool IsMeeting);

        private sealed record DialogueLayout(int Use, int Dispatcher, int AfterStopPc, int AfterStopEnd,
            DialogueBranch FirstDay);

        private DialogueLayout? _layout;
        private readonly Dictionary<int, DialogueBranch> _branches = [];
        private readonly Dictionary<int, int> _groupCalls = [];
        // Calls that enter a trade group, by the instruction of the call, and the routines that make them (ENG-71).
        private readonly Dictionary<int, (int Group, ScriptHandler Leave)> _trades = [];
        private readonly HashSet<int> _tradeRoutines = [];
        private int[]? _starts;
        private readonly Dictionary<int, HashSet<string>> _natives = [];
        private readonly Dictionary<int, int> _groupOf = [];

        private int DialogueGroup(int pc)
        {
            var code = script.Instructions;
            if (pc < 0 || pc + 2 >= code.Count || code[pc] is not { Opcode: 81, Operands.Count: 4 } ||
                code[pc + 1] is not { Opcode: 79, Operands.Count: 4, TargetIndex: uint target } || target >= code.Count ||
                code[pc + 2] is not { Opcode: 82, Operands.Count: 0 }) return -1;
            int group = BinaryPrimitives.ReadInt32LittleEndian([.. code[pc].Operands]);
            return group >= 0 && group < script.Groups.Count ? group : -1;
        }

        // The routine that holds the first meeting when the dispatcher calls one, and where the dispatcher goes on after it. -1: none.
        private int _meetingHelper = -1;
        private int _afterMeeting = -1;

        // The first meeting comes before the day tests: while its mark (an own slot of the script or a world variable) is unset, enter a
        // wrapper group and set the mark. The branch that skips it lands right after, so the day's conversation follows at once;
        // a landing that returns is a conversation of a later day that is had once.
        // Returns that landing, or -1. ENG-71.
        private int MeetingEnd(int pc)
        {
            var code = script.Instructions;
            if (DialogueGroup(pc) < 0 || pc < 3 || code[pc - 3] is not { Opcode: 15, TargetIndex: uint target } || target <= pc + 4 ||
                target >= code.Count || code[(int)target].Opcode == 80 && RoutineStart(pc) != _meetingHelper) return -1;
            var mark = Enumerable.Range(pc + 4, (int)target - pc - 4).Select(i => code[i]).ToArray();
            if (mark.Any(op => op.Opcode is 14 or 15 or 79 or 80 or 81)) return -1;
            return mark.Any(op => op.Opcode == 28 || op.ImportIndex is int import && script.Imports[import].Name == "SetVariable") ? (int)target : -1;
        }

        private DialogueBranch? ReadBranch(int pc, int end, bool isFirstDay)
        {
            var code = script.Instructions;
            int group = DialogueGroup(pc);
            if (group < 0 || pc < 2 || pc + 4 >= end || script.Groups[group] is not { Tags: [5], Handlers.Count: 0 } ||
                code[pc + 3].Opcode != 26) return null;
            // The original day-one layout also accepts a single discarded argument
            // with no result slot. Only the two-slot form can feed a comparison.
            int? delta = ScriptSemantics.Inspect(code[pc + 3]).Delta;
            bool single = isFirstDay && delta == -1 && code[pc + 4].Opcode == 80;
            if (!single && (code[pc - 2] is not { Opcode: 23, Operands: [2, 0, 0, 0, 2, 5] } ||
                code[pc - 1] is not { Opcode: 0, Operands: [>= 3 and <= 10, 0, 0, 0, 1, 0, 0, 0] })) return null;

            // Pop the actor only when the branch consumes the integer result. Its conditional
            // suffix runs after StopDialog and returns to Use, never into the next day test.
            int resultEnd = -1;
            if (!single && delta == -1)
            {
                if (pc + 10 >= end || code[pc + 4] is not { Opcode: 39, Operands: [2, 0, 0, 0, 1, 0, 0, 0, 2] } ||
                    code[pc + 5] is not { Opcode: 15, TargetIndex: uint done } || done >= end || code[(int)done].Opcode != 80) return null;
                // Gorbun tests the dialogue result, then the camera helper. A failed test returns before trade.
                bool trade = isFirstDay && done == pc + 24 && code[pc + 12] is { Opcode: 15, TargetIndex: uint enter } &&
                    enter == pc + 14 && code[pc + 13].Opcode == 80 && _trades.ContainsKey(pc + 17);
                if (!trade && (done != pc + 10 || Enumerable.Range(pc + 6, 4).Any(i => code[i].Opcode is 14 or 15 or 80))) return null;
                if (trade && Enumerable.Range(pc + 6, 18).Any(i => i != pc + 12 && i != pc + 13 && code[i].Opcode is 14 or 15 or 80)) return null;
                resultEnd = (int)done;
            }
            else if (!single && delta != -2) return null;
            else if (MeetingEnd(pc) is > 0 and var met) resultEnd = met - 1;
            else if (code[pc + 4].Opcode != 80)
            {
                // Anna also marks the first visit after her day-one dialogue.
                if (pc + 7 >= end || code[pc + 4].Opcode != 25 || code[pc + 5].Opcode != 1 ||
                    code[pc + 6].Opcode != 28 || code[pc + 7].Opcode != 80) return null;
                resultEnd = pc + 7;
            }

            int wrapper = (int)code[pc + 1].TargetIndex!.Value;
            int wrapperEnd = RoutineEnd(wrapper);
            int[] opens = [.. Enumerable.Range(wrapper, wrapperEnd - wrapper).Where(i => code[i].Opcode == 81)];
            if (opens is not [int openPc] || openPc + 4 >= wrapperEnd || DialogueGroup(openPc) != group + 1 ||
                script.Groups[group + 1] is not { Tags: [5, 5, 4, 1], Handlers: [{ Id: 11, Tags: [2, 2] } reply] } ||
                code[openPc + 3].Opcode != 26 || code[openPc + 4].MethodName != "IsDialogEnd" ||
                !single && (openPc < wrapper + 3 || code[openPc - 3] is not { Opcode: 23, Operands: [2, 0, 0, 0, 5, 5] } ||
                ScriptSemantics.Inspect(code[openPc + 3]).Delta != -2)) return null;
            int wrapperLast = Enumerable.Range(openPc + 4, wrapperEnd - openPc - 4).LastOrDefault(i => code[i].Opcode == 80, -1);
            if (wrapperLast < 0 || !single && (wrapperLast < openPc + 9 ||
                code[wrapperLast - 5].ImportIndex is not int stop || script.Imports[stop].Name != "StopDialog" ||
                code[wrapperLast - 3].MethodName != "GetReturnValue" ||
                code[wrapperLast - 1] is not { Opcode: 0, Operands: [2, 0, 0, 0, 10, 0, 0, 0] })) return null;
            int opening = (int)code[openPc + 1].TargetIndex!.Value;
            int openingEnd = RoutineEnd(opening);
            // The opening routine's first loop test jumps to the animation wait that handler 11 releases through slot 3.
            if (openingEnd - opening < 8 || code[opening + 4].Opcode != 18 || code[opening + 5] is not { Opcode: 15, TargetIndex: uint waitTarget } ||
                waitTarget <= opening + 5 || waitTarget + 4 >= openingEnd ||
                code[openingEnd - 1].Opcode != 80 ||
                // The wait block probes for lsh clips: allocate, call, pop, branch, then the lsh wait. The branch target is the
                // plain loop: play, wait, test slot 3, replay.
                code[(int)waitTarget].Opcode != 23 || code[(int)waitTarget + 1].Opcode != 79 || code[(int)waitTarget + 2].Opcode != 26 ||
                code[(int)waitTarget + 3] is not { Opcode: 15, TargetIndex: uint idleStart } || idleStart <= waitTarget + 3 || idleStart >= openingEnd ||
                code[(int)waitTarget + 4].ImportIndex is not int lshWait || script.Imports[lshWait].Name != "lshWaitForAnimEnd" ||
                !Enumerable.Range((int)idleStart, openingEnd - (int)idleStart).Any(i => IsWait(code[i])) ||
                !Enumerable.Range((int)idleStart, openingEnd - (int)idleStart).Any(i => code[i] is { Opcode: 21, Operands: [3, 0, 0, 0] }) ||
                !Enumerable.Range(opening, 8).Any(i => code[i] is { Opcode: 8, Operands: [3, 0, 0, 0, 0] }) ||
                !Enumerable.Range((int)reply.EntryIndex, RoutineEnd((int)reply.EntryIndex) - (int)reply.EntryIndex)
                    .Any(i => code[i] is { Opcode: 8, Operands: [3, 0, 0, 0, 1] }))
                return null;
            return new(group + 1, wrapper, openPc, opening, (int)reply.EntryIndex, wrapperLast, (int)waitTarget, (int)idleStart, resultEnd, MeetingEnd(pc) > 0);
        }

        // A routine that trades enters a group whose routine calls DoTrade and idles until the engine sends its handler 11.
        private void FindTrades()
        {
            var code = script.Instructions;
            for (int pc = 0; pc < code.Count - 2; pc++)
            {
                if (DialogueGroup(pc) is not (>= 0 and var group)) continue;
                int target = (int)code[pc + 1].TargetIndex!.Value;
                if (!Enumerable.Range(target, RoutineEnd(target) - target).Any(i =>
                    code[i].ImportIndex is int import && script.Imports[import].Name == "DoTrade")) continue;
                if (script.Groups[group].Handlers is not [{ Id: 11, Tags.Count: <= 1 } leave]) throw Unsupported();
                _trades.Add(pc + 1, (group, leave));
                _groupCalls.Add(pc + 1, group);
                _tradeRoutines.Add(RoutineStart(pc));
            }
        }

        internal string EmitDialogue(int number, string name)
        {
            var code = script.Instructions;
            UnsupportedFormatException Layout(string reason) => new($"Unsupported NPC dialogue layout: {reason}.");
            ScriptHandler use = script.Groups[(int)script.GroupIndex].Handlers.SingleOrDefault(h => h is { Id: 0, Tags: [5] }) ?? throw Layout("no use handler (id 0, [5])");
            // The day-one branch: a day test against 1, then enter the wrapper group, call, leave.
            var days = Enumerable.Range(0, Math.Max(0, code.Count - 2)).Where(pc => DialogueGroup(pc) >= 0 &&
                Enumerable.Range(Math.Max(0, pc - 8), Math.Min(8, pc)).Any(i =>
                code[i] is { Opcode: 2, Operands: [1, 0, 0, 0, 1, 0, 0, 0] })).ToArray();
            if (days.Length > 1) throw Layout("more than one day-one test");
            int dayPc = days.Length == 1 ? days[0] : DefaultDayBranch(use);
            int dispatcher = RoutineStart(dayPc);
            int useEnd = RoutineEnd((int)use.EntryIndex);
            int call = Enumerable.Range((int)use.EntryIndex, useEnd - (int)use.EntryIndex)
                .SingleOrDefault(pc => code[pc].Opcode == 79 && code[pc].TargetIndex == dispatcher, -1);
            if (call < 0 || code[useEnd - 1].Opcode != 80) throw Layout("use handler does not call the day dispatcher or does not end with a return");
            int endPc = RoutineEnd(dispatcher);
            int firstDay = Enumerable.Range(dispatcher, endPc - dispatcher - 1)
                .FirstOrDefault(pc => code[pc] is { Opcode: 2, Operands.Count: 8 } && code[pc + 1].Opcode == 79, -1);
            if (firstDay < 0) throw Layout("missing day test");
            FindTrades();
            // Spi4ka's first meeting is a routine of its own, called before the day tests (ENG-85).
            for (int pc = dispatcher; pc < firstDay; pc++)
            {
                if (code[pc] is not { Opcode: 79, TargetIndex: uint helper } || code[pc + 1].Opcode != 26) continue;
                int[] entered = [.. Enumerable.Range((int)helper, RoutineEnd((int)helper) - (int)helper).Where(i => DialogueGroup(i) >= 0)];
                if (entered is not [int meet]) continue;
                _meetingHelper = (int)helper;
                if (ReadBranch(meet, RoutineEnd(meet), false) is not { IsMeeting: true } first) throw Layout("the routine called before the day tests is not a first meeting");
                _afterMeeting = pc + 2;
                AddBranch(meet, first);
                break;
            }
            for (int pc = dispatcher; pc < endPc; pc++)
            {
                if (code[pc].Opcode != 81) continue;
                DialogueBranch? read = ReadBranch(pc, endPc, pc == dayPc);
                if (pc < firstDay && read is not { IsMeeting: true }) throw Layout("a dialogue that is not a first meeting is entered before the day tests");
                if (read is not { } branch) continue;
                AddBranch(pc, branch);
            }
            if (!_branches.TryGetValue(dayPc, out var initial)) throw Layout("unsupported day-one wrapper or animation wait");
            _layout = new DialogueLayout((int)use.EntryIndex, dispatcher, call + 2, useEnd - 1, initial);
            BindGroup(_layout.Use, (int)script.GroupIndex);
            var ranges = Reach(_layout.Use, entryArguments: 1);
            string entry = FormattableString.Invariant($"A{initial.IdleStart}()");
            // The lender fills his barter stock at entry, before setting the events for later days.
            if (name.Equals("NPC_Burah_Gorbun.bin", StringComparison.OrdinalIgnoreCase))
            {
                int pc = (int)script.EntryIndex;
                if (pc + 2 >= code.Count || code[pc] is not { Opcode: 23, Operands: [0, 0, 0, 0] } ||
                    code[pc + 1] is not { Opcode: 79, TargetIndex: uint stock } || code[pc + 2].Opcode != 26 ||
                    !Natives((int)stock).IsSupersetOf(["ClearSubContainer", "AddItem", "irand"]))
                    throw Layout("missing initial stock routine");
                BindGroup((int)stock, (int)script.GroupIndex);
                foreach (var range in Reach((int)stock)) ranges.TryAdd(range.Key, range.Value);
                entry = FormattableString.Invariant($"{{ services.InitializeStock({script.Slots.Count}, () => R{stock}([])); {entry}; }}");
            }
            string receive = BindReceive(script.Groups[(int)script.GroupIndex], ranges);
            MarkSharedHelpers();
            string groups = string.Join(", ", script.Groups.Select(group => FormattableString.Invariant($"new object?[{group.Tags.Count}]")));
            _source.AppendLine(CultureInfo.InvariantCulture, $$"""
                    private static ObjectScript CreateObject{{number}}(ScriptHost host, ObjectNatives services)
                    {
                        var groups = new object?[][] { {{groups}} };
                        var group = groups[{{initial.Group}}];
                        var useGroup = groups[{{script.GroupIndex}}];
                        return new ObjectScript(() => {{entry}}, Use: actor => R{{use.EntryIndex}}([actor]){{receive}});
                """);
            foreach ((int first, int end) in ranges.Values)
                Routine(first, end);
            foreach (var branch in _branches.Values.DistinctBy(b => b.Opening))
                if (ranges.ContainsKey(branch.Opening)) Animation(branch);
            if (_source.ToString().Contains("global[", StringComparison.Ordinal))
                _source.Insert(_source.ToString().LastIndexOf("        return new ObjectScript", StringComparison.Ordinal),
                    $"        var global = services.Globals({script.Slots.Count});\n");
            return _source.AppendLine("    }").ToString();
        }

        // Some scripts have no explicit day-one test: their dispatcher tests the days that have their own dialogue and the
        // final, untested branch is the default dialogue, which is the one day one reaches. Accepted only when the use handler
        // calls exactly one routine that enters a wrapper group, every day test compares a day other than 1, nothing before the
        // day tests enters a dialogue wrapper other than the first meeting, and the last wrapper entry is the target of the last test's
        // false branch. When day one is tested and has no dialogue, only the first meeting is left (Notkin, ENG-71).
        private int DefaultDayBranch(ScriptHandler use)
        {
            var code = script.Instructions;
            UnsupportedFormatException Layout(string reason) => new($"Unsupported NPC dialogue layout: {reason}.");
            bool Wrapper(int pc) => DialogueGroup(pc) is >= 0 and var group && script.Groups[group].Tags is [5];
            int useStart = (int)use.EntryIndex;
            var candidates = Enumerable.Range(useStart, RoutineEnd(useStart) - useStart).Where(pc => code[pc].Opcode == 79)
                .Select(pc => (int)code[pc].TargetIndex!.Value).Distinct()
                .Where(target => Enumerable.Range(target, RoutineEnd(target) - target).Any(Wrapper)).ToArray();
            if (candidates is not [int dispatcher]) throw Layout("no single day dispatcher called from the use handler");
            int end = RoutineEnd(dispatcher);
            var tests = Enumerable.Range(dispatcher, end - dispatcher - 3).Where(pc =>
                code[pc] is { Opcode: 2, Operands: [1, 0, 0, 0, _, 0, 0, 0] } && code[pc + 1].Opcode == 79 &&
                code[pc + 2].Opcode == 26 && code[pc + 3].Opcode == 15).ToArray();
            if (tests.Length == 0) throw Layout("no day tests in the dispatcher");
            int meeting = Enumerable.Range(dispatcher, tests[0] - dispatcher).FirstOrDefault(pc => MeetingEnd(pc) > 0, -1);
            if (tests.Any(pc => code[pc].Operands[4] == 1)) return meeting >= 0 ? meeting : throw Layout("the day-one branch has no dialogue");
            if (Enumerable.Range(dispatcher, tests[0] - dispatcher).Any(pc => Wrapper(pc) && pc != meeting))
                throw Layout("a dialogue is entered before the day tests");
            int last = Enumerable.Range(dispatcher, end - dispatcher).Last(Wrapper);
            if (last < tests[^1] || last + 5 != end || code[last + 3].Opcode != 26 || code[last + 4].Opcode != 80 ||
                OtherDay(tests[^1]) != last - 2 || code[last - 2].Opcode != 23)
                throw Layout("the default dialogue is not the last branch of the dispatcher");
            return last;
        }

        // Where a day test leads on any other day. "Day twelve and not yet told" keeps its result in a flag that starts false, so the
        // test's false branch lands on the test of that flag, which then fails too (ENG-85).
        private int OtherDay(int test)
        {
            var code = script.Instructions;
            int target = (int)code[test + 3].TargetIndex!.Value;
            return code[target] is { Opcode: 15, TargetIndex: uint next } && code[target - 1] is { Opcode: 1, Operands: [1, 0, 0, 0, 1] } &&
                code[test - 2] is { Opcode: 1, Operands: [1, 0, 0, 0, 0] } ? (int)next : target;
        }

        private int[] Starts => _starts ??= [.. _graph.Roots.Select(root => _graph.Blocks[root].Start).Distinct().Order()];

        private int RoutineStart(int pc) => Starts.Last(start => start <= pc);

        private int RoutineEnd(int start) => Starts.FirstOrDefault(next => next > start, script.InstructionCount);

        // Every import name the routine and its callees mention.
        private HashSet<string> Natives(int start)
        {
            if (_natives.TryGetValue(start, out HashSet<string>? known)) return known;
            var names = new HashSet<string>();
            _natives[start] = names;
            var pending = new Stack<int>([start]);
            var seen = new HashSet<int>();
            while (pending.TryPop(out int routine))
            {
                if (!seen.Add(routine)) continue;
                for (int pc = routine; pc < RoutineEnd(routine); pc++)
                {
                    ScriptInstruction op = script.Instructions[pc];
                    if (op.ImportIndex is int import) names.Add(script.Imports[import].Name);
                    if (op.Opcode == 79 && op.TargetIndex is uint target) pending.Push((int)target);
                }
            }
            return names;
        }

        private enum Presentation { None, Rotate, Camera, Timer }

        // The presentation routines Eva's import stubs, recognised by what they call: turning toward the user, the camera
        // move and the idle timers. The wrapper, opening and reply routines are never presentation.
        private Presentation Classify(int target)
        {
            if (_layout is not { } layout || target == layout.Dispatcher || target == layout.Use ||
                _branches.Values.Any(b => target == b.Wrapper || target == b.Opening || target == b.Reply)) return Presentation.None;
            HashSet<string> names = Natives(target);
            // Anything the player keeps or answers is never presentation: it is translated or refused.
            if (names.Overlaps(["CreateDialog", "DoDialog", "DoTrade", "Barter", "SetVariable", "Trigger", "TriggerWorld", "AddItem", "RemoveItem",
                "SetProperty", "CreateDiaryEntry", "ShowWindow"])) return Presentation.None;
            if (names.Contains("CameraTransit")) return Presentation.Camera;
            if (names.Contains("Rotate") && !names.Contains("GetVariable")) return Presentation.Rotate;
            if (names.Overlaps(["SetTimer", "KillTimer"]) && names.IsSubsetOf(["SetTimer", "KillTimer", "rand"])) return Presentation.Timer;
            return Presentation.None;
        }

        private bool SkipDialogueCall(int pc, int target) =>
            pc > 0 && script.Instructions[pc - 1].Opcode == 81 ? !_groupCalls.ContainsKey(pc) : Classify(target) != Presentation.None;

        // The result slot a stubbed call fills: the first slot of the frame the call site allocated, when it is a Boolean.
        private int ResultSlot(int pc)
        {
            for (int i = pc - 1; i >= Math.Max(0, pc - 8); i--)
                if (script.Instructions[i].Opcode == 23)
                    return script.Instructions[i].Operands is [var count, 0, 0, 0, 1, ..] ? count : -1;
            return -1;
        }

        // The entry, an optional handler and every local routine either reaches through opcode 79.
        private SortedDictionary<int, (int First, int End)> Reach(int entry, (int Start, int ArgumentCount)? handler = null, int entryArguments = 0)
        {
            int[] roots = [.. _graph.Roots, _graph.Blocks.Count];
            var ranges = new SortedDictionary<int, (int First, int End)>();
            var pending = new Stack<int>();
            if (handler is { } other)
            {
                pending.Push(other.Start);
                _argumentCounts[other.Start] = other.ArgumentCount;
            }
            pending.Push(entry);
            _argumentCounts[entry] = entryArguments;
            int total = 0;
            while (pending.TryPop(out int start))
            {
                if (ranges.ContainsKey(start)) continue;
                int index = Array.FindIndex(roots, 0, roots.Length - 1, block => _graph.Blocks[block].Start == start);
                if (index < 0) throw Unsupported();
                ranges.Add(start, (roots[index], roots[index + 1]));
                total += _graph.Blocks[roots[index + 1] - 1].End - start;
                if (total > MaxWorldInstructions) throw Unsupported();
                var opening = isDialogue ? _branches.Values.FirstOrDefault(b => b.Opening == start) : null;
                if (opening != null)
                {
                    pending.Push(opening.Reply);
                    _argumentCounts[opening.Reply] = 2;
                }
                var entered = new Stack<int>();
                for (int i = roots[index]; i < roots[index + 1]; i++)
                {
                    ScriptBlock block = _graph.Blocks[i];
                    if (block.EntryDepth is not int depth) continue;
                    // The lsh probe and its wait are not emitted (see Animation); the plain loop is reached from IdleStart.
                    if (opening != null && block.Start >= opening.WaitBlock && block.Start < opening.IdleStart) continue;
                    for (int pc = block.Start; pc < block.End; pc++)
                    {
                        ScriptInstruction op = script.Instructions[pc];
                        if (isActor && op.Opcode == 81) entered.Push(BinaryPrimitives.ReadInt32LittleEndian([.. op.Operands]));
                        if (isActor && op.Opcode == 82 && entered.Count > 0) entered.Pop();
                        if (_trades.TryGetValue(pc, out var trade))
                        {
                            // The trade routine itself is services.Trade; only the handler that leaves it is code.
                            BindGroup((int)trade.Leave.EntryIndex, trade.Group);
                            _argumentCounts[(int)trade.Leave.EntryIndex] = trade.Leave.Tags.Count;
                            pending.Push((int)trade.Leave.EntryIndex);
                        }
                        else if (op.Opcode == 79 && op.TargetIndex is uint target && (!isDialogue || !SkipDialogueCall(pc, (int)target)))
                        {
                            if (isDialogue && _groupCalls.TryGetValue(pc, out int group)) BindGroup((int)target, group);
                            else if (isActor && entered.Count > 0) BindGroup((int)target, entered.Peek());
                            else if (isActor && !isItem || isDialogue)
                            {
                                if (!_inheritedCalls.TryGetValue(start, out var calls)) _inheritedCalls[start] = calls = [];
                                calls.Add((int)target);
                                BindGroup((int)target, _groupOf[start]);
                            }
                            // A callee may read at most the shallowest caller frame.
                            _argumentCounts[(int)target] = Math.Min(_argumentCounts.GetValueOrDefault((int)target, depth), depth);
                            pending.Push((int)target);
                        }
                        depth += ScriptSemantics.Inspect(op).Delta ?? throw Unsupported();
                    }
                }
            }
            return ranges;
        }
    }
}
