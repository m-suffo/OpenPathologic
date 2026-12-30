using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Scripts;

namespace OpenPathologic.Cli;

internal static partial class ScriptTranspiler
{
    private sealed partial class RuntimeEmitter
    {
        private void Instruction(int pc)
        {
            ScriptInstruction op = script.Instructions[pc];
            _offset = op.Offset;
            int delta = ScriptSemantics.Inspect(op).Delta ?? throw Unsupported();
            string? line;
            if (!isWorld) line = Translate(op, pc, delta);
            else
            {
                try
                {
                    line = Translate(op, pc, delta);
                }
                catch (UnsupportedFormatException)
                {
                    // Keep every transfer visible to the compiler so labels stay referenced.
                    line = op.Opcode == 15 && op.TargetIndex is uint target
                        ? $"if (services.Unproven({pc}, 15)) goto L{target};"
                        : $"services.Unproven({pc}, {op.Opcode});";
                }
            }
            if (line != null) Line(line);
            _depth += delta;
        }

        // Already framed by Formats. Limit these additional forms to the observed actor operands.
        private string? ActorOperation(ScriptInstruction op, int delta)
        {
            if (op.Opcode is not (5 or 9 or 24 or 27 or 31 or 33 or 34 or 35 or 37 or 40 or 41 or 42 or 45 or 49 or 50 or 51 or 52 or 55 or 56 or 58 or 59 or 65 or 67 or 68))
                return null;
            byte[] bytes = [.. op.Operands];
            int Word(int offset) => BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset));
            string Local(int offset) => Slot(Word(offset));
            string Top() => $"v[{_depth + delta - 1}]";
            string Vector(int offset) => $"QuestMath.Vector({Local(offset)})";
            // In the patrol timer, 0x40 selects group slot 1 (margin) and 0 (radius).
            // The camera uses both the stack and destination forms of dot and square root.
            return (op.Opcode, bytes.Length, bytes[^1]) switch
            {
                (5, 16, 0) when Word(4) == 0 && Word(8) == 0 && Word(12) == 0 => $"{Local(0)} = Vector3.Zero;",
                (9, 8, _) => $"{Group(Word(0))} = {Word(4)};",
                (24, 9, 0) when bytes[4] == 0 && Word(5) == 1 => $"{Top()} = {Vector(0)}.Y;",
                (24, 9, 0) when bytes[4] == 1 && Word(5) is 0 or 2 =>
                    $"{Top()} = QuestMath.Vector({Group(Word(0))}).{(Word(5) == 0 ? "X" : "Z")};",
                (27, 9, 0) when Word(4) == 1 => $"{Local(0)} = {Vector(0)} with {{ Y = {Number(Slot(1))} }};",
                // ENG-79: the random turn of a plate, written into a vector the script has only declared.
                (27, 9, 0) when Word(4) is 0 or 2 =>
                    $"{Local(0)} = ((Vector3?){Local(0)} ?? Vector3.Zero) with {{ {(Word(4) == 0 ? "X" : "Z")} = {Number(Slot(1))} }};",
                // Flag 1 also raises the food 5 units over its plate (ENG-79).
                (31, 9, 1 or 2) => $"{Top()} = QuestMath.Add({Local(0)}, {Local(4)});",
                // attack_begin + (counter + 1), then increment the same group counter.
                (31, 9, 129) => $"{Top()} = QuestMath.Add({Group(Word(0))}, {Local(4)});",
                (33, 9, 0 or 1 or 2) => $"{Top()} = QuestMath.Multiply({Local(0)}, {Local(4)});",
                // ENG-52, the cost of a repair: a new float slot takes the quotient of two floats.
                (34, 9, 2) => $"{Top()} = QuestMath.Divide({Local(0)}, {Local(4)}, 0f);",
                (35, 9, 2) => $"{Top()} = WorldStart.Remainder({Local(0)}, {Local(4)});",
                (37, 9, 0) => $"{Top()} = Vector3.Dot({Vector(0)}, {Vector(4)});",
                // ENG-74, the shops: the day of the goods against today, and the reputation a seller asks for against the player's.
                (40, 9, 129) => $"{Top()} = !WorldStart.Same({Group(Word(0))}, {Local(4)});",
                (41, 9, 64) when !isActor => $"{Top()} = {Number(Local(0))} < {Number(Group(Word(4)))};",
                (41, 9, 129) => $"{Top()} = {Number(Group(Word(0)))} < {Number(Local(4))};",
                (42, 9, 129) => $"{Top()} = {Number(Group(Word(0)))} > {Number(Local(4))};",
                (45, 5, 128) => $"{Top()} = WorldStart.IsAbsent({Group(Word(0))});",
                (49, 13, 0 or 2) => $"{Local(8)} = QuestMath.Add({Local(0)}, {Local(4)});",
                // Retreat stores GetPosition() + displacement in the group vector passed to MovePoint.
                (49, 13, 33) => $"{GroupVector(Word(8))} = QuestMath.Add({Local(0)}, {Local(4)});",
                (49, 13, 161) => $"{Group(Word(8))} = QuestMath.Add({Group(Word(0))}, {Local(4)});",
                (50, 13, 0 or 2) => $"{Local(8)} = QuestMath.Subtract({Local(0)}, {Local(4)});",
                (50, 13, 64) => $"{Local(8)} = WorldStart.Subtract({Local(0)}, {Group(Word(4))});",
                // Retreat returns direction times clear distance in the caller's vector slot.
                (51, 13, 0) => $"{Local(8)} = QuestMath.Multiply({Local(0)}, {Local(4)});",
                (52, 13, 0 or 1) => $"{Local(8)} = QuestMath.Divide({Local(0)}, {Local(4)}, {Local(8)});",
                (55, 13, 0) => $"{Local(8)} = QuestMath.Or({Local(0)}, {Local(4)});",
                (56, 13, 1) => $"{Local(8)} = Vector3.Cross({Vector(0)}, {Vector(4)});",
                // ENG-74: the kinds of goods of a shop, integers of its Extras, kept as flags of the group.
                (58, 13, 33) => $"{Group(Word(8))} = !WorldStart.Same({Local(0)}, {Local(4)});",
                (59, 13, 64) => $"{Local(8)} = {Number(Local(0))} < {Number(Group(Word(4)))};",
                (65, 9, 0) => $"{Local(4)} = -{Vector(0)};",
                (65, 9, 65) => $"{Group(Word(4))} = -{Number(Local(0))};",
                (67, 5, 0 or 1) => $"{Top()} = MathF.Sqrt({Number(Local(0))});",
                (68, 9, 1) => $"{Local(4)} = MathF.Sqrt({Number(Local(0))});",
                _ => null
            };
        }

        private string? Translate(ScriptInstruction op, int pc, int delta)
        {
            if (isDialogue)
            {
                if (op.Opcode == 85) return Method(op);
                if (_trades.TryGetValue(pc, out var trade))
                    return $"services.Trade(() => {{ R{trade.Leave.EntryIndex}({(trade.Leave.Tags.Count == 0 ? "[]" : "[ObjectRoom.PlayerHandle]")});";
                if (op.Opcode is 81 or 82)
                {
                    if (!_groupCalls.ContainsKey(op.Opcode == 81 ? pc + 1 : pc - 1)) throw Unsupported();
                    return null;
                }
                if (op.Opcode == 79 && op.TargetIndex is uint target)
                {
                    if (pc > 0 && script.Instructions[pc - 1].Opcode == 81 && !_groupCalls.ContainsKey(pc)) throw Unsupported();
                    if (target == _layout!.Dispatcher || _tradeRoutines.Contains((int)target) || _branches.ContainsKey(pc - 1))
                        return $"R{target}(new ArraySegment<object?>(v, 0, {_depth}));";
                    int slot = ResultSlot(pc);
                    string Result(bool value) => slot > 0 ? $" {Slot(slot)} = {(value ? "true" : "false")};" : "";
                    switch (Classify((int)target))
                    {
                        case Presentation.Rotate: return $"services.Stub(\"Rotate\");{Result(true)}";
                        case Presentation.Camera: return $"services.Stub(\"CameraTransit / CameraWaitForPlayFinish\");{Result(true)}";
                        case Presentation.Timer: return "services.Stub(\"idle timer\");";
                    }
                }
            }
            if (isWorld && op.Opcode == 84 && (op.MethodName != "GetLocator" || op.Operands.Count != 32)) return Method(op);
            if (isQuest && op.Opcode == 85) return Method(op);
            // The enter and leave around a call only select the callee's group, fixed while reaching (EmitActor).
            if (isActor && op.Opcode is 81 or 82) return null;
            // The single-group quest also keeps a counter (initial value, loop bound and decrement).
            bool counter = isQuest && op is { Opcode: 9, Operands.Count: 8 } or
            { Opcode: 41, Operands: [.., 64] } or { Opcode: 49, Operands: [.., 161] };
            if ((isActor || counter) && ActorOperation(op, delta) is { } operation) return operation;
            // Like 31, 42 and 44 with a third slot for the result. Resolve all slots before popping (ENG-41v).
            if (isWorld && op.Operands.Count == 13 && (op.Opcode, op.Operands[^1]) is (49, 0) or (60 or 62, <= 2))
            {
                byte[] bytes = [.. op.Operands];
                string Local(int offset) => Slot(BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset)));
                string method = op.Opcode switch { 49 => "Add", 60 => "Greater", _ => "GreaterOrEqual" };
                return $"{Local(8)} = WorldStart.{method}({Local(0)}, {Local(4)});";
            }
            // Opcode 32 is the stack form of difference: flag 0 pushes, flags 1 and 2 reuse the consumed temporaries.
            // Formats decodes only flag 1, so the local forms are framed here (ENG-38e; GenerateMoney is irand(max - min) + min).
            if (op.Opcode == 32 && op.Operands is [var f0, var f1, var f2, var f3, var s0, var s1, var s2, var s3, <= 2])
                return $"v[{_depth + delta - 1}] = WorldStart.Subtract({Slot(BitConverter.ToInt32([f0, f1, f2, f3]))}, {Slot(BitConverter.ToInt32([s0, s1, s2, s3]))});";
            // Opcode 65 copies a float with its sign changed: the water of an exhausted player takes what is over from his health.
            if (isWorld && op.Opcode == 65 && op.Operands is [var m0, var m1, var m2, var m3, var n0, var n1, var n2, var n3, 0])
                return $"{Slot(BitConverter.ToInt32([n0, n1, n2, n3]))} = WorldStart.Subtract(0f, {Slot(BitConverter.ToInt32([m0, m1, m2, m3]))});";
            // Opcode 35 has the same form: the voice routine keeps (voice_common + 1) % 3.
            if (isDialogue && op.Opcode == 35 && op.Operands is [var g0, var g1, var g2, var g3, var t0, var t1, var t2, var t3, 2])
                return $"v[{_depth + delta - 1}] = WorldStart.Remainder({Slot(BitConverter.ToInt32([g0, g1, g2, g3]))}, {Slot(BitConverter.ToInt32([t0, t1, t2, t3]))});";
            // Opcode 30 empties the slot of an actor: scripts run it right after removing that actor, or instead of placing him (ENG-85).
            // The actor scripts of the town have it in nine more places, which still stop: nobody has looked at what follows there.
            if (isQuest && !isActor && op is { Opcode: 30, Operands.Count: 4 })
                return $"{Group(BitConverter.ToInt32([.. op.Operands]))} = null;";
            SceneOperation value = SceneOperation.Decode(op);
            int a = value.First, b = value.Second;
            string push = $"v[{_depth + delta - 1}]";
            string Literal() => value.Value switch
            {
                float f => f.ToString("R", CultureInfo.InvariantCulture) + "f",
                System.Numerics.Vector3 v => FormattableString.Invariant($"new Vector3({v.X:R}f, {v.Y:R}f, {v.Z:R}f)"),
                _ => JsonSerializer.Serialize(value.Value)
            };
            string? line = value.Kind switch
            {
                // A missing outdoor locator leaves both map coordinates unknown.
                SceneOperationKind.HorizontalComponent when isDialogue || isActor =>
                    $"{push} = ((Vector3?){Slot(a)})?.{(b == 0 ? "X" : "Z")};",
                SceneOperationKind.CopyGroup when isDialogue || isActor || isQuest => $"{Slot(b)} = {Group(a)};",
                SceneOperationKind.EqualGroup when isDialogue || isActor => $"{push} = WorldStart.Same({Slot(a)}, {Group(b)});",
                SceneOperationKind.NotEqualGroup when isActor => $"{push} = !WorldStart.Same({Slot(a)}, {Group(b)});",
                SceneOperationKind.Copy => $"{Slot(b)} = {Slot(a)};",
                SceneOperationKind.Assign => $"{Slot(a)} = {Literal()};",
                SceneOperationKind.StoreGroup => $"{Group(b)} = {Slot(a)};",
                SceneOperationKind.SetGroup when value.Value is System.Numerics.Vector3 => $"{GroupVector(a)} = {Literal()};",
                SceneOperationKind.SetGroup => $"{Group(a)} = {Literal()};",
                SceneOperationKind.ReadGroupY => $"{push} = QuestMath.Vector({GroupVector(a)}).Y;",
                SceneOperationKind.StoreGroupY =>
                    $"{GroupVector(a)} = QuestMath.Vector({GroupVector(a)}) with {{ Y = {Number(Slot(1))} }};",
                SceneOperationKind.ReadLocal when isWorld => $"{push} = {Slot(a)};",
                SceneOperationKind.ReadGlobal when isWorld && a >= 0 && a < script.Slots.Count => $"{push} = global[{a}];",
                SceneOperationKind.StoreGlobal when isWorld && a >= 0 && a < script.Slots.Count => $"global[{a}] = {Slot(1)};",
                SceneOperationKind.ReadGroup => $"{push} = {Group(a)};",
                SceneOperationKind.Clear => $"{Slot(a)} = null;",
                SceneOperationKind.Push => $"{push} = {Literal()};",
                SceneOperationKind.Concat when isWorld => $"{push} = WorldStart.Add({Slot(a)}, {Slot(b)});",
                SceneOperationKind.IsAbsent => $"{push} = WorldStart.IsAbsent({Slot(a)});",
                SceneOperationKind.IsPresent => $"{push} = !WorldStart.IsAbsent({Slot(a)});",
                SceneOperationKind.BitOr when isWorld => $"{push} = WorldStart.CombineFlags({Slot(a)}, {Slot(b)});",
                SceneOperationKind.BitAnd => $"{push} = {Integer(Slot(a))} & {Integer(Slot(b))};",
                SceneOperationKind.StoreEqual when isWorld => $"{Slot(value.Third)} = WorldStart.Same({Slot(a)}, {Slot(b)});",
                SceneOperationKind.StoreNotEqual when isWorld => $"{Slot(value.Third)} = !WorldStart.Same({Slot(a)}, {Slot(b)});",
                // The stock helper returns irand(denominator) < numerator in a caller slot.
                SceneOperationKind.StoreLess when isWorld => $"{Slot(value.Third)} = {Number(Slot(a))} < {Number(Slot(b))};",
                SceneOperationKind.StoreLessOrEqual when isWorld => $"{Slot(value.Third)} = {Number(Slot(a))} <= {Number(Slot(b))};",
                SceneOperationKind.StoreNot when isWorld => $"{Slot(b)} = !WorldStart.Truth({Slot(a)});",
                SceneOperationKind.HasMethod when isObject || isActor =>
                    $"{push} = services.HasMethod({Slot(a)}, (string){Slot(b)}!, {Integer(Slot(value.Third))});",
                SceneOperationKind.HandlerEvent when op.Opcode == 87 && IsPlaybackWait(pc + 3) =>
                    "if (services.Actor.IsAnimationRequested) return; services.Event(87, 26);",
                SceneOperationKind.HandlerEvent when isObject || isQuest => $"services.Event({value.Value}, {a});",
                SceneOperationKind.Greater => $"{push} = {Number(Slot(a))} > {Number(Slot(b))};",
                SceneOperationKind.JumpIfTrue when op.TargetIndex > pc => $"if ({Truth(Slot(1))}) goto L{op.TargetIndex};",
                SceneOperationKind.JumpIfTrue when IsObjectWait(pc - 3) => $"if ({Truth(Slot(1))}) return;",
                SceneOperationKind.JumpIfTrue when isWorld => $"if ({Truth(Slot(1))}) {{ services.Loop(); goto L{op.TargetIndex}; }}",
                SceneOperationKind.NotEqual when isWorld => $"{push} = !WorldStart.Same({Slot(a)}, {Slot(b)});",
                SceneOperationKind.NotEqual => $"{push} = !Equals({Slot(a)}, {Slot(b)});",
                SceneOperationKind.GreaterOrEqual => $"{push} = {Number(Slot(a))} >= {Number(Slot(b))};",
                SceneOperationKind.Difference when isWorld => $"{push} = WorldStart.Subtract({Slot(a)}, {Slot(b)});",
                SceneOperationKind.Divide when isWorld => $"{Slot(value.Third)} = WorldStart.Divide({Slot(a)}, {Slot(b)}, {Slot(value.Third)});",
                SceneOperationKind.Subtract => $"{Slot(value.Third)} = WorldStart.Subtract({Slot(a)}, {Slot(b)});",
                SceneOperationKind.Product => $"{Slot(value.Third)} = WorldStart.Multiply({Slot(a)}, {Slot(b)});",
                SceneOperationKind.Multiply => $"{push} = WorldStart.Multiply({Slot(a)}, {Slot(b)});",
                SceneOperationKind.Remainder => $"{Slot(value.Third)} = WorldStart.Remainder({Slot(a)}, {Slot(b)});",
                SceneOperationKind.Concat => $"{push} = string.Concat(Convert.ToString({Slot(a)}, CultureInfo.InvariantCulture), Convert.ToString({Slot(b)}, CultureInfo.InvariantCulture));",
                SceneOperationKind.Equal when isWorld => $"{push} = WorldStart.Same({Slot(a)}, {Slot(b)});",
                SceneOperationKind.Equal => $"{push} = Equals({Slot(a)}, {Slot(b)});",
                SceneOperationKind.Less => $"{push} = {Number(Slot(a))} < {Number(Slot(b))};",
                SceneOperationKind.LessOrEqual => $"{push} = {Number(Slot(a))} <= {Number(Slot(b))};",
                // A null ISC key represents a missing scene.
                SceneOperationKind.Not when isWorld && TestsResult(pc, a, "GetSceneByName") => $"{push} = {Slot(a)} is null;",
                SceneOperationKind.Not => $"{push} = !{Truth(Slot(a))};",
                SceneOperationKind.NotGroup => $"{push} = !{Truth(Group(a))};",
                SceneOperationKind.Add when isWorld => $"{Slot(value.Third)} = WorldStart.Add({Slot(a)}, {Slot(b)});",
                SceneOperationKind.Add => $"{Slot(value.Third)} = {Number(Slot(a))} + {Number(Slot(b))};",
                SceneOperationKind.JumpIfFalse when op.TargetIndex > pc =>
                    $"if (!{Truth(Slot(1))}) goto L{op.TargetIndex};",
                SceneOperationKind.JumpIfFalse when isWorld =>
                    $"if (!{Truth(Slot(1))}) {{ services.Loop(); goto L{op.TargetIndex}; }}",
                SceneOperationKind.Locator =>
                    $"var point{pc} = services.GetLocator((string){Slot(a)}!, (string){Slot(b)}!);\n" +
                    $"            {Slot(value.Third)} = point{pc} != null;\n" +
                    $"            {Slot(value.Fourth)} = point{pc}?.Position;\n" +
                    $"            {Slot(value.Fifth)} = point{pc}?.Direction;",
                SceneOperationKind.Structural => Structural(op, pc, delta),
                _ => throw Unsupported()
            };
            return line;
        }

        private string? Structural(ScriptInstruction op, int pc, int delta)
        {
            switch (op.Opcode)
            {
                case 14 when op.TargetIndex > pc:
                    return $"goto L{op.TargetIndex};";
                case 14 when IsHoldLoop(pc):
                case 80:
                    return isActor ? "yield break;" : "return;";
                case 14 when isWorld:
                    return $"services.Loop(); goto L{op.TargetIndex};";
                case 79 when isActor:
                    return $"foreach (QuestWait wait in R{op.TargetIndex}(new ArraySegment<object?>(v, 0, {_depth}))) yield return wait;";
                case 79 when isWorld:
                    return $"R{op.TargetIndex}(v.AsSpan(0, {_depth}));";
                // World slots start at their tag's default: R311 concatenates an unassigned text prefix.
                case 23 when isWorld && delta > 0 && ScriptSemantics.AllocationTags(op).Length == delta:
                    return string.Join(" ", ScriptSemantics.AllocationTags(op).Select((tag, i) => tag switch
                    {
                        1 => $"v[{_depth + i}] = false;",
                        2 => $"v[{_depth + i}] = 0;",
                        3 => $"v[{_depth + i}] = 0f;",
                        4 => $"v[{_depth + i}] = \"\";",
                        _ => $"v[{_depth + i}] = null;"
                    }));
                case 23:
                    return $"Array.Clear(v, {_depth}, {delta});";
                case 26:
                    return null;
                case 79 when !isWorld && op.TargetIndex > pc:
                    int target = (int)op.TargetIndex.Value;
                    // Forward-only calls. Use the minimum available caller depth for validation.
                    _argumentCounts[target] = Math.Min(_argumentCounts.GetValueOrDefault(target, _depth), _depth);
                    return $"R{target}(v.AsSpan(0, {_depth}));";
                case 83:
                    return Native(op, pc);
                default:
                    throw Unsupported();
            }
        }

        // Runtime contracts own argument direction: every descriptor is passed in and written back.
        private static string Generic(string call, string[] args)
        {
            var text = new StringBuilder("{ var a = new object?[] { ").Append(string.Join(", ", args)).Append(" }; ")
                .Append(call);
            for (int i = 0; i < args.Length; i++)
                text.Append(CultureInfo.InvariantCulture, $" {args[i]} = a[{i}];");
            return text.Append(" }").ToString();
        }

        // Receiver, name offset, count, then count five-byte descriptors, as framed by the reader.
        private string Method(ScriptInstruction op)
        {
            byte[] bytes = [.. op.Operands];
            int count = BitConverter.ToInt32(bytes, 8);
            if (op.MethodName == null || count < 0 || bytes.Length != 12 + 5 * count) throw Unsupported();
            string[] args = new string[count];
            // AddSource takes two group vectors and a stack scalar in the directed particle effect.
            bool groupSource = op.Opcode == 84 && op.MethodName == "AddSource" && count == 3 &&
                bytes[16] == 1 && bytes[21] == 1 && bytes[26] == 0;
            for (int i = 0; i < count; i++)
            {
                int argument = BitConverter.ToInt32(bytes, 12 + 5 * i);
                args[i] = bytes[16 + 5 * i] == 0 ? Slot(argument) : groupSource ? GroupVector(argument) :
                    isActor && op.Opcode == 84 && bytes[16 + 5 * i] == 1 ? Group(argument) : throw Unsupported();
            }
            int index = BitConverter.ToInt32(bytes, 0);
            string receiver = op.Opcode == 85 ? Group(index) : Slot(index);
            // SetMessage has one explicit argument. R769 stores the current emotion in group slot 2.
            if (op.Opcode == 85 && op.MethodName == "SetMessage" && count == 1)
                args = [Group(2), .. args];
            return Generic($"services.Method({JsonSerializer.Serialize(op.MethodName)}, {receiver}, a);", args);
        }

        private string Native(ScriptInstruction op, int pc)
        {
            string name = script.Imports[op.ImportIndex!.Value].Name;
            string[] args = [.. ScriptSemantics.NativeArguments(op).Select(arg => arg.Kind switch
            {
                0 when arg.Index <= int.MaxValue => Slot((int)arg.Index),
                1 when arg.Index <= int.MaxValue => Group((int)arg.Index),
                _ => throw Unsupported()
            })];
            if (isActor && name == "Hold" && args.Length == 0 && IsActorSuspension(pc))
                return "host.Hold(); yield break;";
            // The fire scripts wait until loaded (Hold, pop, bool result, IsLoaded helper, not, back edge).
            // All live actors are resident here, so the first check can run immediately.
            if (isActor && name == "Hold" && args.Length == 0 && pc + 6 < script.InstructionCount &&
                script.Instructions[pc + 1].Opcode == 26 && script.Instructions[pc + 2] is { Opcode: 23, Operands: [1, 0, 0, 0, 1] } &&
                script.Instructions[pc + 3] is { Opcode: 79, TargetIndex: uint check } && Natives((int)check).SetEquals(["IsLoaded"]) &&
                script.Instructions[pc + 4].Opcode == 26 && script.Instructions[pc + 5].Opcode == 48 &&
                script.Instructions[pc + 6] is { Opcode: 15, TargetIndex: var back } && back == pc)
                return "host.Hold();";
            if (isActor && name == "sync" && args.Length == 1 && op.Operands[^1] == 0)
                return $"yield return QuestNatives.Sync(out {args[0]});";
            // ENG-43n: an item script polls the game clock, one frame per sync (no argument, no result).
            if (isItem && name == "sync" && args.Length == 0)
                return "yield return ItemUse.Sync;";
            if (isActor && name == "Sleep" && args.Length is 1 or 2)
                return $"yield return services.Sleep({args[0]});";
            if (_groupTimers && name == "SetTimer" && args.Length == 2)
            {
                _usesGroup = true;
                return $"services.SetGroupTimer({_groupOf[_routine]}, {Integer(args[0])}, {Number(args[1])});";
            }
            if (isActor && name == "SendPlayerEnemy" && args.Length == 2)
                return $"yield return services.RequestCombat({args[0]}, {args[1]});";
            // ENG-52: the choice of items to repair fills its second argument when the player closes the window.
            if (isActor && name == "ChooseItem" && args.Length == 4)
                return Generic("services.Call(\"ChooseItem\", a);", args) + " while (services.IsChoosing) yield return QuestNatives.Sync(out _);";
            if (isActor && name == "FollowPath" && args.Length == 3)
                return Generic("services.Call(\"FollowPath\", a);", args) + " yield return new QuestWait(0, UntilArrival: true);";
            // The runner starts with Hold before looking up its first outdoor path. Actors are resident on add.
            if (isActor && name == "Hold" && args.Length == 0 && pc == script.EntryIndex + 1 &&
                pc + 2 < script.InstructionCount && script.Instructions[pc + 1].Opcode == 26 &&
                script.Instructions[pc + 2].ImportIndex is int next && script.Imports[next].Name == "GetMainOutdoorScene")
                return "host.Hold();";
            // Dialogue handler 11 sets slot 3 on the last reply. Resume the waiting loop immediately then.
            if (isActor && name is "WaitForAnimEnd" or "lshWaitForAnimEnd" && args.Length == 0 &&
                _replyOf.TryGetValue(_groupOf[_routine], out int reply))
                return $"yield return services.AwaitDialogue((next, choice) => {{ services.Reply(R{reply}(new object?[] {{ next, choice }})); return WorldStart.Truth({Group(3)}); }});";
            // ENG-64: the camera, the video and the talking head of the theatre's scene. No lips move here, so the head waits as the body.
            if (isActor && name == "CameraWaitForPlayFinish" && args.Length == 0)
                return "yield return services.AwaitCamera();";
            if (isActor && name == "PlayMovie" && args.Length == 1)
                return Generic("services.Call(\"PlayMovie\", a);", args) + " while (services.IsPlayingMovie) yield return QuestNatives.Sync(out _);";
            if (isActor && name == "lshWaitForAnimEnd" && args.Length == 0)
                return "yield return services.AwaitAnimation();";
            if (isActor && name == "WaitForAnimEnd" && args.Length is 0 or 1)
                return $"yield return services.AwaitAnimation({string.Join(", ", args)});";
            if (isObject && name == "Trigger" && args.Length == 2)
                return $"services.Trigger({args[0]}, {args[1]});";
            if (isWorld && name is not ("SetTimeEvent" or "Hold" or "Trace" or "GetGameTime" or "AddMessage") &&
                !(name == "SendWorldWndMessage" && args.Length == 1))
                return Generic($"services.Call({JsonSerializer.Serialize(name)}, a);", args);
            return (name, args) switch
            {
                // An actor's event belongs to the actor (handler 9 of the corpses). The host queue is the world script's: ids
                // are shared there, so an actor must not register in it (ENG-33 D1-AD).
                ("SetTimeEvent", [var id, var time]) when isActor || _ownsTimeEvents => $"services.SetTimeEvent({Integer(id)}, {Number(time)});",
                ("SetTimeEvent", [var id, var time]) => $"host.SetTimeEvent({Integer(id)}, {Number(time)});",
                ("Hold", []) when IsPlaybackWait(pc) => "host.Hold(); return;",
                ("Hold", []) when IsObjectWait(pc) => "host.Hold();",
                ("Hold", []) when pc + 2 < script.InstructionCount &&
                    script.Instructions[pc + 2] is { Opcode: 14, TargetIndex: var target } && target == pc =>
                    "host.Hold();",
                // Quest init routines end with SetTimeEvent, Hold, return (quest_d1_02..04): nothing runs after the hold.
                ("Hold", []) when isQuest && pc + 2 < script.InstructionCount &&
                    script.Instructions[pc + 1].Opcode == 26 && script.Instructions[pc + 2].Opcode == 80 =>
                    "host.Hold();",
                ("Trace", [var text]) => $"host.Trace((string){text}!);",
                ("GetGameTime", [var result]) => $"{result} = host.GetGameTime();",
                ("FindActor", [var result, var actor]) when !isWorld =>
                    $"{result} = services.World?.FindSceneActor((string){actor}!) ?? 0;",
                ("Trigger", [var actor, var text]) when !isWorld =>
                    $"services.World?.TriggerSceneActor((int){actor}!, (string){text}!);",
                ("self", [var result]) => $"{result} = services.Self;",
                ("GetMainOutdoorScene", [var result]) => $"{result} = services.GetMainOutdoorScene();",
                ("RemoveActor", [var actor]) => $"services.RemoveActor((int){actor}!); {actor} = null;",
                ("AddActor", [var result, var actor, var scene, var position, var direction, var extras]) =>
                    $"{result} = services.AddActor((string){actor}!, (string){scene}!, (Vector3){position}!, (Vector3){direction}!, (string){extras}!);",
                ("AddBlankActor", [var result, var scene, var actor, var scriptName]) =>
                    $"{result} = services.AddBlankActor((string){scene}!, (string){actor}!, (string){scriptName}!);",
                ("AddMessage", [var first, var second, var hours, var result]) =>
                    $"{result} = host.AddMessage((int){first}!, (int){second}!, {Number(hours)});",
                ("SendWorldWndMessage", [var code]) => $"host.SendWorldWndMessage((int){code}!);",
                _ => throw new UnsupportedFormatException($"Unsupported scene native {name}.", offset: op.Offset)
            };
        }
    }
}
