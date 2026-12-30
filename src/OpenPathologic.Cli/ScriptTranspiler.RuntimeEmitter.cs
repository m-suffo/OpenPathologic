using System.Globalization;
using System.Text;
using System.Text.Json;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Scripts;

namespace OpenPathologic.Cli;

internal static partial class ScriptTranspiler
{
    // ENG-30: fixed local indices and direct C# calls. No runtime instruction stream.
    private sealed partial class RuntimeEmitter(ScriptData script, bool isWorld = false, bool isObject = false, bool isDialogue = false,
        bool isQuest = false, bool isActor = false, int? timerHold = null, bool isItem = false)
    {
        private const int MaxSceneInstructions = 4096;
        private const int MaxWorldInstructions = 65536;
        private const int MaxLocalSlots = 1024;
        private readonly ScriptGraph _graph = ScriptGraph.Build(script);
        private readonly StringBuilder _source = new();
        private readonly Dictionary<int, int> _argumentCounts = new();
        private int _depth;
        private int _arguments;
        private int _offset;
        private int _routine;

        private UnsupportedFormatException Unsupported() =>
            new("Unsupported runtime scene pattern.", offset: _offset);

        // Only a local leaf with no caller-slot reads. Never emit the entry, handlers or other roots.
        internal string EmitStart(string world, string path, int start)
        {
            int[] roots = [.. _graph.Roots, _graph.Blocks.Count];
            int index = Array.FindIndex(roots, 0, roots.Length - 1, block => _graph.Blocks[block].Start == start);
            if (index < 0 || start == script.EntryIndex ||
                script.Groups.SelectMany(group => group.Handlers).Concat(script.Handlers).Any(h => h.EntryIndex == start) ||
                !script.Instructions.Any(op => op.Opcode == 79 && op.TargetIndex == start))
                throw new UnsupportedFormatException("Expected a local world routine outside the entry and handlers.");
            int end = roots[index + 1];
            if (_graph.Blocks[end - 1].End - start > MaxSceneInstructions) throw Unsupported();
            _source.AppendLine(CultureInfo.InvariantCulture, $$"""
                    internal static WorldScript? World => new({{JsonSerializer.Serialize(world)}}, {{JsonSerializer.Serialize(path)}}, CreateWorld);
                    private static SceneScript CreateWorld(ScriptHost host, WorldStart services)
                    {
                        return new SceneScript(() => R{{start}}([]));
                """);
            _argumentCounts.Add(start, 0);
            Routine(roots[index], end);
            return _source.AppendLine("    }").ToString();
        }

        // ENG-33 D1-B: the entry, the time handler it arms and every local routine they reach.
        // Forms without evidence compile to a named runtime failure, so only executed forms need proof.
        internal string EmitWorld(string world, string path, bool hasQuests)
        {
            if (script.Groups is not [{ Tags.Count: 0 } group] ||
                group.Handlers.SingleOrDefault(h => h.Id == 9) is not { Tags: [2, 3] } time)
                throw new UnsupportedFormatException("Expected one world group with a time handler.");
            var ranges = Reach((int)script.EntryIndex, ((int)time.EntryIndex, time.Tags.Count));
            string handler = FormattableString.Invariant($"R{time.EntryIndex}([id, hours])");
            if (hasQuests) handler = $"{{ if (services.Quests?.DispatchTimeEvent(id, hours) != true) {handler}; }}";
            _source.AppendLine(CultureInfo.InvariantCulture, $$"""
                    internal static WorldScript? World => new({{JsonSerializer.Serialize(world)}}, {{JsonSerializer.Serialize(path)}}, CreateWorld);
                    private static SceneScript CreateWorld(ScriptHost host, WorldStart services)
                    {
                        var global = new object?[{{script.Slots.Count}}];
                        return new SceneScript(() => R{{script.EntryIndex}}([]), OnGameTime: (id, hours) => {{handler}});
                """);
            foreach ((int first, int end) in ranges.Values)
                Routine(first, end);
            return _source.AppendLine("    }").ToString();
        }

        // Handler 26 runs in the use group. Its helpers share the use gate.
        private string BindReceive(ScriptGroup group, SortedDictionary<int, (int First, int End)> ranges)
        {
            ScriptHandler[] handlers = [.. group.Handlers.Where(h => h.Id == 26)];
            if (handlers.Length == 0) return "";
            if (handlers is not [{ Tags: [4] } text])
                throw new UnsupportedFormatException("Expected one object text handler with a single string argument.");
            int start = (int)text.EntryIndex;
            if (isDialogue) BindGroup(start, (int)script.GroupIndex);
            foreach (var range in Reach(start, entryArguments: 1))
                ranges.TryAdd(range.Key, range.Value);
            return FormattableString.Invariant($", Receive: text => R{start}([text])");
        }

        // ENG-33 D1-D: the entry, use and optional text handler of a room object.
        internal string EmitObject(int number)
        {
            if (script.Groups is not [{ } group] || script.Handlers.Count != 0 ||
                group.Handlers.SingleOrDefault(h => h.Id == 0) is not { Tags: [5] } use)
                throw new UnsupportedFormatException("Expected one object group with a use handler.");
            var ranges = Reach((int)script.EntryIndex, ((int)use.EntryIndex, 1));
            string receive = BindReceive(group, ranges);
            _source.AppendLine(CultureInfo.InvariantCulture, $$"""
                    private static ObjectScript CreateObject{{number}}(ScriptHost host, ObjectNatives services)
                    {
                        var global = new object?[{{script.Slots.Count}}];
                """);
            if (group.Tags.Count > 0)
                _source.AppendLine(CultureInfo.InvariantCulture, $"        var group = new object?[{group.Tags.Count}];");
            _source.AppendLine(CultureInfo.InvariantCulture,
                $"        return new ObjectScript(() => R{script.EntryIndex}([]), Use: actor => R{use.EntryIndex}([actor]){receive});");
            foreach ((int first, int end) in ranges.Values)
                Routine(first, end);
            return _source.AppendLine("    }").ToString();
        }

        // ENG-43a: an item's OnUse script is one flat routine with no handlers or group slots. Its natives act on the player.
        internal string EmitItem(int number, bool timed = false)
        {
            if (script.Groups is not [{ Handlers.Count: 0 } group] || script.Handlers.Count != 0 || script.Slots.Count != 0 ||
                group.Tags.Count != 0 && !timed)
                throw new UnsupportedFormatException("Expected a flat item script.");
            var ranges = Reach((int)script.EntryIndex);
            _source.AppendLine(CultureInfo.InvariantCulture, $$"""
                    private static ObjectScript CreateItem{{number}}(ScriptHost host, ItemUse services)
                    {
                        var global = new object?[0];
                        var group = new object?[{{group.Tags.Count}}];
                        return new ObjectScript(() => { }, Use: _ => {{(timed ? $"services.Run(R{script.EntryIndex}(ArraySegment<object?>.Empty))" : $"R{script.EntryIndex}([])")}});
                """);
            foreach ((int first, int end) in ranges.Values)
                Routine(first, end);
            return _source.AppendLine("    }").ToString();
        }

        // Group slots are shared by entry, text and area entry. The host resolves the camera wait.
        internal string EmitQuest(int number)
        {
            if (script.Groups is not [{ } group] || script.Handlers.Count != 0 ||
                group.Handlers.DistinctBy(h => h.Id).Count() != group.Handlers.Count)
                throw new UnsupportedFormatException("Expected one quest group with distinct handlers.");
            ScriptHandler? text = group.Handlers.SingleOrDefault(h => h.Id == 26);
            if (text is { Tags: not [4] }) throw Unsupported();
            string receive = text == null ? "" : FormattableString.Invariant($", Receive: text => R{text.EntryIndex}([text])");
            var ranges = Reach((int)script.EntryIndex, text == null ? null : ((int)text.EntryIndex, 1));
            // The key only switches back to normal. FinishCamera already resumes the wait on the registered key.
            bool film = group.Handlers is [{ Id: 24, Tags: [2] }];
            if (film)
            {
                int key = (int)group.Handlers[0].EntryIndex;
                if (key + 3 >= script.InstructionCount || script.Instructions[key].Opcode != 23 ||
                    script.Instructions[key + 1].ImportIndex is not int native || script.Imports[native].Name != "CameraSwitchToNormal" ||
                    script.Imports[native].ArgumentCount != 0 || script.Instructions[key + 2].Opcode != 26 ||
                    script.Instructions[key + 3].Opcode != 80) throw Unsupported();
            }
            if (text == null && !film && group.Handlers.Any(handler => handler.Id is not (9 or 23)))
                throw new UnsupportedFormatException("Unsupported quest without a text handler.");
            string areaBinding = "";
            ScriptHandler? area = group.Handlers.SingleOrDefault(h => h.Id == 23);
            if (area != null)
            {
                if (area.Tags is not [5]) throw Unsupported();
                foreach (var range in Reach((int)script.EntryIndex, ((int)area.EntryIndex, 1)))
                    ranges.TryAdd(range.Key, range.Value);
                areaBinding = FormattableString.Invariant($", Enter: actor => R{area.EntryIndex}([actor])");
            }
            // ENG-82: the end of the quest's day. The event belongs to the quest, not to the world's script, whose ids are its own.
            string timeBinding = "";
            if (group.Handlers.SingleOrDefault(h => h.Id == 9) is { } time)
            {
                if (time.Tags is not [2, 3]) throw new UnsupportedFormatException("Expected a time handler with an integer and an hour.");
                foreach (var range in Reach((int)script.EntryIndex, ((int)time.EntryIndex, 2)))
                    ranges.TryAdd(range.Key, range.Value);
                timeBinding = FormattableString.Invariant(
                    $", Dispatch: (group, id, args) => {{ if ((group, id) is not ({script.GroupIndex}, 9)) return false; R{time.EntryIndex}(args); return true; }}, EntryGroup: {script.GroupIndex}");
                _ownsTimeEvents = true;
            }
            _source.AppendLine(CultureInfo.InvariantCulture, $$"""
                    private static QuestScript CreateQuest{{number}}(ScriptHost host, QuestNatives services)
                    {
                        var global = new object?[{{script.Slots.Count}}];
                        var group = new object?[{{group.Tags.Count}}];
                        return new QuestScript(() => R{{script.EntryIndex}}([]){{receive}}{{areaBinding}}{{timeBinding}}, Locals: () => [global, group]);
                """);
            foreach ((int first, int end) in ranges.Values)
                Routine(first, end, cameraWait: area?.EntryIndex == _graph.Blocks[first].Start || film && script.EntryIndex == _graph.Blocks[first].Start);
            return _source.AppendLine("    }").ToString();
        }

        // Actor calls can suspend. Keep the group of each handler, including nested behaviour groups and
        // the outer event table (-1). Only helpers independent of group slots can be shared across groups.
        internal string EmitActor(int number)
        {
            _groupTimers = script.Groups.SelectMany(g => g.Handlers).Concat(script.Handlers).Count(h => h.Id == 7) > 1;
            int entryGroup = (int)script.GroupIndex;
            if (entryGroup < 0 || entryGroup >= script.Groups.Count) throw Unsupported();
            _groupOf[(int)script.EntryIndex] = entryGroup;
            var ranges = Reach((int)script.EntryIndex);
            var bindings = new List<string>();
            var events = new List<string>();
            for (int group = -1; group < script.Groups.Count; group++)
            {
                var handlers = group < 0 ? script.Handlers : script.Groups[group].Handlers;
                if (handlers.DistinctBy(h => h.Id).Count() != handlers.Count) throw Unsupported();
                foreach (ScriptHandler handler in handlers)
                {
                    int start = (int)handler.EntryIndex;
                    BindGroup(start, group < 0 ? entryGroup : group);
                    foreach (var range in Reach(start, entryArguments: handler.Tags.Count))
                        ranges.TryAdd(range.Key, range.Value);
                    string Bind(string name, string arg) =>
                        $", {name}: {arg} => services.Run(R{start}(new ArraySegment<object?>(new object?[] {{ {arg} }})))";
                    switch (handler.Id, handler.Tags)
                    {
                        case (0, [5]) when group == entryGroup: bindings.Add(Bind("Use", "actor")); break;
                        case (26, [4]) when group == entryGroup: bindings.Add(Bind("Receive", "text")); break;
                        // Nested behaviour groups also receive single strings via the group dispatcher.
                        case (26, _) when handler.Tags is not ([4] or [4, 4]):
                            throw new UnsupportedFormatException("Expected one or two strings for an actor text handler.");
                        case (7, [2]) when !_groupTimers: bindings.Add(Bind("Timer", "id")); break;
                        case (11, [2, 2]) when group >= 0 && script.Groups[group].Tags is [5, 5, 4, 1]:
                            _replyOf.Add(group, start);
                            break;
                        default:
                            string tags = string.Join(", ", handler.Tags.Select(tag => tag switch
                            {
                                1 => "bool",
                                2 => "int",
                                3 => "float",
                                4 => "string",
                                5 => "int or null",
                                6 => "Vector3",
                                _ => throw Unsupported()
                            }));
                            events.Add($"case ({group}, {handler.Id}, [{tags}]): services.Run(R{start}(args)); return true;");
                            break;
                    }
                }
            }
            string groups = string.Join(", ", script.Groups.Select(group => FormattableString.Invariant($"new object?[{group.Tags.Count}]")));
            string parameters = string.Concat(bindings);
            if (events.Count > 0) parameters += ", Dispatch: Dispatch";
            // The slot arrays the handlers share, so a save can read and write them without reflection.
            parameters += FormattableString.Invariant($", Locals: () => [global, .. groups], EntryGroup: {entryGroup}");
            _source.AppendLine(CultureInfo.InvariantCulture, $$"""
                    private static QuestScript CreateQuest{{number}}(ScriptHost host, QuestNatives services)
                    {
                        var global = new object?[{{script.Slots.Count}}];
                        var groups = new object?[][] { {{groups}} };
                        return new QuestScript(() => services.Run(R{{script.EntryIndex}}(ArraySegment<object?>.Empty)){{parameters}});
                """);
            if (events.Count > 0)
            {
                Line("bool Dispatch(int group, int id, object?[] args)");
                Line("{");
                Line("    switch (group, id, args)");
                Line("    {");
                foreach (string item in events) Line("        " + item);
                Line("        default: return false;");
                Line("    }");
                Line("}");
            }
            MarkSharedHelpers();
            foreach ((int first, int end) in ranges.Values)
                Routine(first, end);
            return _source.AppendLine("    }").ToString();
        }

        private void MarkSharedHelpers()
        {
            // A helper with no direct group operands may still pass its group on to another helper.
            var pending = new Stack<int>(_shared);
            while (pending.TryPop(out int caller))
                if (_inheritedCalls.TryGetValue(caller, out var callees))
                    foreach (int callee in callees)
                        if (_shared.Add(callee)) pending.Push(callee);
        }

        private void BindGroup(int routine, int group)
        {
            if (group < 0 || group >= script.Groups.Count) throw Unsupported();
            if (!_groupOf.TryAdd(routine, group) && _groupOf[routine] != group) _shared.Add(routine);
        }

        private readonly Dictionary<int, HashSet<int>> _inheritedCalls = [];
        private readonly Dictionary<int, int> _replyOf = [];
        private readonly HashSet<int> _shared = [];
        private bool _usesGroup;
        private bool _groupTimers;
        private bool _ownsTimeEvents;
    }
}
