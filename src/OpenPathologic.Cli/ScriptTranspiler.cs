using System.Globalization;
using System.Text;
using System.Text.Json;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Formats.Scripts;
using OpenPathologic.Formats.Vfs;

namespace OpenPathologic.Cli;

// The ENG-27 trace prototypes and the narrower ENG-30 executable scene target.
internal static partial class ScriptTranspiler
{
    internal static string Generate(ScriptData script)
    {
        var source = new StringBuilder();
        source.AppendLine("internal static class GeneratedScript");
        source.AppendLine("{");
        foreach (ScriptRoutine routine in ScriptFlow.Recover(script))
        {
            string name = routine.EventId is uint id ? "Event_" + id.ToString(CultureInfo.InvariantCulture) : "Run";
            source.Append("    internal static System.Collections.Generic.IEnumerable<string> ")
                .Append(name).AppendLine("(IServices services)");
            source.AppendLine("    {");
            string indent = "        ";
            for (int i = 0; i < routine.Calls.Count; i++)
            {
                if (routine.LoopStart == i)
                {
                    source.AppendLine("        while (true)");
                    source.AppendLine("        {");
                    indent = "            ";
                }
                ScriptCall call = routine.Calls[i];
                // Identifiers have already passed the reader's ASCII allowlist.
                string? argument = call.Text != null ? JsonSerializer.Serialize(call.Text)
                    : call.Flag?.ToString(CultureInfo.InvariantCulture);
                source.Append(indent).Append("yield return services.Call_").Append(call.Name)
                    .Append('(').Append(argument).AppendLine(");");
            }
            if (routine.LoopStart.HasValue) source.AppendLine("        }");
            if (routine.Calls.Count == 0) source.AppendLine("        yield break;");
            source.AppendLine("    }");
        }
        source.AppendLine("}");
        return source.ToString();
    }

    internal static int WriteArchive(string dataDirectory, string outputDirectory, bool useCp1251)
    {
        using var archive = VfsArchive.Open(Path.Combine(dataDirectory, "Scripts.vfs"), useCp1251);
        string root = EmptyDirectory(outputDirectory);
        return WriteArchive(archive, root);
    }

    private static string EmptyDirectory(string outputDirectory)
    {
        string root = Path.GetFullPath(outputDirectory);
        for (var parent = new DirectoryInfo(root); parent != null; parent = parent.Parent)
            if (parent.LinkTarget != null || parent.Exists && parent.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new ArgumentException("Script output cannot use linked directories.");
        Directory.CreateDirectory(root);
        if (Directory.EnumerateFileSystemEntries(root).Any())
            throw new ArgumentException("Script output directory must be empty.");
        return root;
    }

    private static int WriteArchive(VfsArchive archive, string root)
    {
        Directory.CreateDirectory(Path.Combine(root, "baseline"));
        Directory.CreateDirectory(Path.Combine(root, "structured"));

        var imports = new HashSet<ScriptImport>();
        var results = new List<object>();
        var failures = new List<ScriptAudit.Failure>();
        var smoke = new StringBuilder("var services = new TraceServices();\n");
        foreach (VfsEntry entry in archive.Entries)
        {
            if (!entry.Path.EndsWith(".bin", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                ScriptData script = ScriptAudit.Read(archive, entry);
                var graph = ScriptGraph.Build(script);
                imports.UnionWith(script.Imports);
                string name = "Script" + results.Count.ToString(CultureInfo.InvariantCulture);
                var baseline = new Emitter(script, graph, false);
                var structured = new Emitter(script, graph, true);
                Write(root, "baseline/" + name + ".cs", baseline.Emit(name));
                Write(root, "structured/" + name + ".cs", structured.Emit(name));
                int unproven = script.Instructions.Count(i => ScriptSemantics.Inspect(i).IsOpen);
                bool waits = script.Imports.Any(i => IsWaitCandidate(i.Name));
                if (unproven == 0 && !waits)
                {
                    smoke.AppendLine(CultureInfo.InvariantCulture, $"Console.WriteLine(\"{name}\");");
                    smoke.AppendLine(CultureInfo.InvariantCulture, $"foreach (string call in {name}.Run(services).Take(10001)) Console.WriteLine(call);");
                }
                results.Add(new
                {
                    entry.Path,
                    name,
                    script.InstructionCount,
                    blocks = graph.Blocks.Count,
                    roots = graph.Roots.Count,
                    graph.CheckedJoinCount,
                    uncheckedInstructions = graph.Blocks.Where(b => b.EntryDepth == null).Sum(b => b.End - b.Start),
                    unproven,
                    waits,
                    baselineJumps = baseline.Jumps,
                    structured.Jumps,
                    structured.Loops,
                    structured.Conditions,
                    level = structured.Jumps == 0 ? "fully" :
                        structured.Loops + structured.Conditions == 0 ? "goto-only" : "partly"
                });
            }
            catch (PathologicDataException error)
            {
                failures.Add(new ScriptAudit.Failure(entry.Path,
                    error is UnsupportedFormatException ? "unsupported" : "malformed", error.Message, error.Offset));
            }
        }
        Write(root, "Services.cs", Services(imports));
        Write(root, "Smoke.cs", smoke.ToString());
        Write(root, "report.json", JsonSerializer.Serialize(new
        {
            names = imports.DistinctBy(i => i.Name).Count(),
            signatures = imports.Count,
            results,
            failures
        }));
        return failures.Count == 0 && results.Count != 0 ? 0 : 1;
    }

    // All relative names are generated internally. Archive names only appear as JSON data.
    private static void Write(string root, string relative, string source)
    {
        using var stream = new FileStream(Path.Combine(root, relative), FileMode.CreateNew, FileAccess.Write);
        using var writer = new StreamWriter(stream);
        writer.Write(source);
    }

    private static bool IsWaitCandidate(string name) =>
        name.Contains("Wait", StringComparison.OrdinalIgnoreCase) ||
        name is "Hold" or "Sleep" or "GameSleep" or "sync" or "UISync" or "ProcessEvents";

    private static string Services(HashSet<ScriptImport> imports)
    {
        var declarations = new StringBuilder();
        var definitions = new StringBuilder();
        foreach (ScriptImport import in imports.OrderBy(i => i.Name, StringComparer.Ordinal).ThenBy(i => i.ArgumentCount))
        {
            string[] args = [.. Enumerable.Range(0, import.ArgumentCount).Select(i => $"a{i}")];
            string signature = $"string Call_{import.Name}({string.Join(", ", args.Select(a => "string " + a))})";
            declarations.AppendLine(CultureInfo.InvariantCulture, $"    {signature};");
            definitions.AppendLine(CultureInfo.InvariantCulture, $"    public {signature} => \"{import.Name}\" + System.Text.Json.JsonSerializer.Serialize(new string[] {{ {string.Join(", ", args)} }});");
        }
        return $$"""
            // <auto-generated/>
            using System;
            using System.Collections.Generic;

            internal interface IServices
            {
            {{declarations}}
            }
            internal sealed class TraceServices : IServices
            {
            {{definitions}}
            }
            internal static class Unproven
            {
                internal static bool Op(int opcode, string operands) =>
                    throw new NotSupportedException($"Unproven {opcode} {operands}");
            }
            internal sealed class Frame
            {
                private readonly List<string> values = new();
                internal void Push(string value) => values.Add(value);
                internal void Allocate(string tags)
                {
                    for (int i = 0; i < tags.Length; i += 2) values.Add("tag:" + tags.Substring(i, 2));
                }
                internal void Pop(int count) => values.RemoveRange(values.Count - count, count);
                internal string Arg(uint index, byte kind) =>
                    kind == 0 && index > 0 && index <= values.Count ? values[^(int)index] : $"ref:{kind}:{index}";
            }
            """;
    }
    // ENG-83: a second campaign goes to a class and a file of its own, which share the scripts of this one.
    internal const string MainClass = "ImportedScene";

    internal static int WriteRuntime(string dataDirectory, string outputDirectory, string selected, bool useCp1251,
        string? world = null, int routine = -1, IReadOnlyList<string>? objects = null, IReadOnlyList<string>? quests = null, IReadOnlyList<string>? items = null,
        string className = MainClass)
    {
        using var archive = VfsArchive.Open(Path.Combine(dataDirectory, "Scripts.vfs"), useCp1251);
        string root = EmptyDirectory(outputDirectory);
        VfsEntry entry = archive.GetEntry(selected);
        if (!entry.Path.EndsWith(".bin", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Select a BIN script.", nameof(selected));
        ScriptData script = ScriptAudit.Read(archive, entry);
        string? start = null;
        if (world != null)
        {
            using var worlds = VfsArchive.Open(Path.Combine(dataDirectory, "World.vfs"), useCp1251);
            using var scenes = VfsArchive.Open(Path.Combine(dataDirectory, "Scenes.vfs"), useCp1251);
            WorldDefinition definition = WorldReader.Read(worlds, scenes, world);
            ScriptData source = ScriptAudit.Read(archive, archive.GetEntry(definition.Script));
            var emitter = new RuntimeEmitter(source, isWorld: true);
            start = routine < 0 ? emitter.EmitWorld(world, definition.Script, quests is { Count: > 0 } || className != MainClass)
                : emitter.EmitStart(world, definition.Script, routine);
        }
        // ENG-33 D1-D: each room object script becomes one factory, keyed by its archive path.
        var factories = new StringBuilder();
        var keys = new List<string>();
        foreach (string name in objects ?? [])
        {
            VfsEntry objectEntry = archive.GetEntry(name);
            if (keys.Contains(objectEntry.Path, StringComparer.OrdinalIgnoreCase))
                throw new ArgumentException("Duplicate object script.", nameof(objects));
            ScriptData source = ScriptAudit.Read(archive, objectEntry);
            bool dialogue = objectEntry.Path.StartsWith("NPC_Danko_", StringComparison.OrdinalIgnoreCase) ||
                objectEntry.Path.StartsWith("NPC_Burah_", StringComparison.OrdinalIgnoreCase);
            var emitter = new RuntimeEmitter(source, isWorld: true, isObject: true, isDialogue: dialogue);
            factories.Append(dialogue ? emitter.EmitDialogue(keys.Count, objectEntry.Path) : emitter.EmitObject(keys.Count));
            keys.Add(objectEntry.Path);
        }
        // ENG-43a: item OnUse scripts, flat routines whose self is the player, keyed by archive path.
        var itemKeys = new List<string>();
        foreach (string name in items ?? [])
        {
            VfsEntry itemEntry = archive.GetEntry(name);
            if (itemKeys.Contains(itemEntry.Path, StringComparer.OrdinalIgnoreCase))
                throw new ArgumentException("Duplicate item script.", nameof(items));
            ScriptData itemScript = ScriptAudit.Read(archive, itemEntry);
            // ENG-43n: a script that waits on game time (sync) runs as a coroutine of ItemUse, resumed once per frame.
            bool timed = itemScript.Imports.Any(import => import.Name == "sync");
            var emitter = new RuntimeEmitter(itemScript, isWorld: true, isObject: true, isActor: timed, isItem: true);
            factories.Append(emitter.EmitItem(itemKeys.Count, timed));
            itemKeys.Add(itemEntry.Path);
        }
        string itemTable = string.Join(", ", itemKeys.Select((key, i) =>
            string.Create(CultureInfo.InvariantCulture, $"[{JsonSerializer.Serialize(key)}] = CreateItem{i}")));
        string table = string.Join(", ", keys.Select((key, i) =>
            string.Create(CultureInfo.InvariantCulture, $"[{JsonSerializer.Serialize(key)}] = CreateObject{i}")));
        // ENG-33 D1-H1: outdoor quest actor scripts (entry and the text handler), keyed like the objects.
        var questKeys = new List<string>();
        foreach (string name in quests ?? [])
        {
            VfsEntry questEntry = archive.GetEntry(name);
            if (questKeys.Contains(questEntry.Path, StringComparer.OrdinalIgnoreCase))
                throw new ArgumentException("Duplicate quest script.", nameof(quests));
            ScriptData questScript = ScriptAudit.Read(archive, questEntry);
            // Keep area entry on its camera continuation. Single-group actors can also have unload,
            // use or a two-string text handler (corpse, container and volunteer dispatcher).
            int? timerHold = FindTimerHold(questScript);
            bool isActor = timerHold != null || questScript.Groups.Count > 1 || questScript.Groups.Any(g =>
                g.Handlers.Count == 0 && questScript.Handlers.Count == 0 ||
                !g.Handlers.Any(h => h.Id == 23) && g.Handlers.Any(h => h.Id is 0 or 6 || h is { Id: 26, Tags: [4, 4] }));
            var emitter = new RuntimeEmitter(questScript, isWorld: true, isQuest: true, isActor: isActor, timerHold: timerHold);
            factories.Append(isActor ? emitter.EmitActor(questKeys.Count) : emitter.EmitQuest(questKeys.Count));
            questKeys.Add(questEntry.Path);
        }
        string questTable = string.Join(", ", questKeys.Select((key, i) =>
            string.Create(CultureInfo.InvariantCulture, $"[{JsonSerializer.Serialize(key)}] = CreateQuest{i}")));
        factories.Insert(0, "    internal static IReadOnlyDictionary<string, Func<ScriptHost, QuestNatives, QuestScript>> Quests { get; } =\n" +
            $"        new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>(StringComparer.OrdinalIgnoreCase) {{ {questTable} }};\n");
        factories.Insert(0, "    internal static IReadOnlyDictionary<string, Func<ScriptHost, ItemUse, ObjectScript>> Items { get; } =\n" +
            $"        new Dictionary<string, Func<ScriptHost, ItemUse, ObjectScript>>(StringComparer.OrdinalIgnoreCase) {{ {itemTable} }};\n");
        factories.Insert(0, "    internal static IReadOnlyDictionary<string, Func<ScriptHost, ObjectNatives, ObjectScript>> Objects { get; } =\n" +
            $"        new Dictionary<string, Func<ScriptHost, ObjectNatives, ObjectScript>>(StringComparer.OrdinalIgnoreCase) {{ {table} }};\n");
        Write(root, className + ".g.cs", new RuntimeEmitter(script).Emit(entry.Path, start, factories.ToString(), className));
        return 0;
    }

    // A heartbeat rearms the same timer. Only the matching timer branch ends the wait, with
    // StopGroup0 as its last action. Do not infer a wake-up from event delivery alone.
    private static int? FindTimerHold(ScriptData script)
    {
        if (script.EntryIndex != 0 || script.Handlers.Count != 0 ||
            script.Groups is not [{ Handlers: [{ Id: 7, Tags: [2], EntryIndex: var timer }, { Id: 26, Tags: [4], EntryIndex: var text }] }])
            return null;
        var code = script.Instructions;
        int start = (int)timer;
        if (start < 10 || text != start + 7 || text + 8 >= code.Count) return null;
        bool Calls(int pc, string name) => code[pc].ImportIndex is int index && script.Imports[index].Name == name;
        bool TimerId(int pc) => code[pc].Opcode == 18 && code[pc].Operands.SequenceEqual(code[1].Operands);
        bool Arms(int pc) => TimerId(pc) && code[pc + 1].Opcode == 19 && code[pc + 1].Operands.SequenceEqual(code[2].Operands) &&
            Calls(pc + 2, "SetTimer") && code[pc + 2].Operands is [_, _, _, _, 2, 0, 0, 0, 0, 1, 0, 0, 0, 0] &&
            code[pc + 3] is { Opcode: 26, Operands: [2, 0, 0, 0] };
        bool Guard(int pc, int end) =>
            code[pc] is { Opcode: 23, Operands: [0, 0, 0, 0] } &&
            code[pc + 2] is { Opcode: 39, Operands: [2, 0, 0, 0, 1, 0, 0, 0, 1] } &&
            code[pc + 3] is { Opcode: 15, TargetIndex: var exit, Operands: [1, 0, 0, 0, _, _, _, _, 0, 1, 0] } &&
            exit == end && code[end] is { Opcode: 80, Operands: [0, 0, 0, 0] };
        if (!Arms(1) || !Guard(start, start + 6) || !TimerId(start + 1) ||
            !Calls(start + 4, "StopGroup0") || code[start + 4].Operands.Count != 4 ||
            code[start + 5] is not { Opcode: 26, Operands: [0, 0, 0, 0] } ||
            !Guard((int)text, (int)text + 8) || code[(int)text + 1] is not { Opcode: 20, Literal: "continue" } ||
            !Arms((int)text + 4)) return null;

        int hold = -1;
        for (int pc = 0; pc < code.Count; pc++)
        {
            if (Calls(pc, "StopGroup0") && pc != start + 4) return null;
            if (!Calls(pc, "Hold")) continue;
            if (hold >= 0 || pc < 5 || pc + 4 >= start || code[pc].Operands.Count != 4 ||
                code[pc + 1] is not { Opcode: 26, Operands: [0, 0, 0, 0] } || !TimerId(pc + 2) ||
                !Calls(pc + 3, "KillTimer") || code[pc + 3].Operands is not [_, _, _, _, 1, 0, 0, 0, 0] ||
                code[pc + 4] is not { Opcode: 26, Operands: [1, 0, 0, 0] }) return null;
            hold = pc;
        }
        // The continuation captures the entry's locals. No jump may cross the split in either direction.
        for (int pc = 0; pc < start; pc++)
            if (code[pc] is { Opcode: 14 or 15, TargetIndex: uint target } && (pc <= hold) != (target <= hold))
                return null;
        return hold < 0 ? null : hold;
    }
}
