namespace OpenPathologic.Formats.Scripts;

/// <summary>A direct call with zero arguments or one literal. The byte retains its original representation.</summary>
public sealed record ScriptCall(string Name, string? Text, byte? Flag);

/// <summary>One entry's calls, optionally ending in a loop back to a call index.</summary>
public sealed record ScriptRoutine(uint? EventId, IReadOnlyList<ScriptCall> Calls, int? LoopStart);

/// <summary>Recognizes only the single-group literal-call patterns tested in ENG-27.</summary>
public static class ScriptFlow
{
    /// <summary>Partitions the main entry and handlers. Rejects any unrecognized instruction sequence.</summary>
    public static IReadOnlyList<ScriptRoutine> Recover(ScriptData script)
    {
        ArgumentNullException.ThrowIfNull(script);
        if (script.UnknownOpcode.HasValue || script.Slots.Count != 0 || script.EntryIndex != 0 ||
            script.Groups is not [{ Value: 0, Tags.Count: 0 } group] || script.Handlers.Count != 0 ||
            group.Handlers.DistinctBy(h => h.Id).Count() != group.Handlers.Count)
            throw Unsupported();

        var routines = new List<ScriptRoutine>();
        int start = 0;
        uint? eventId = null;
        foreach (ScriptHandler handler in group.Handlers.OrderBy(h => h.EntryIndex))
        {
            int end = (int)handler.EntryIndex;
            routines.Add(ReadRoutine(script, eventId, start, end));
            start = end;
            eventId = handler.Id;
        }
        routines.Add(ReadRoutine(script, eventId, start, script.Instructions.Count));
        return routines.AsReadOnly();
    }

    private static ScriptRoutine ReadRoutine(ScriptData script, uint? eventId, int start, int end)
    {
        IReadOnlyList<ScriptInstruction> code = script.Instructions;
        if (end <= start || !IsZero(code[end - 1], 80)) throw Unsupported();
        end--;
        if (start < end && IsZero(code[start], 23)) start++;

        uint? target = null;
        if (start < end && code[end - 1].Opcode == 14)
            target = code[--end].TargetIndex;

        int? loopStart = null;
        var calls = new List<ScriptCall>();
        while (start < end)
        {
            if (target == start) loopStart = calls.Count;
            string? text = null;
            byte? flag = null;
            if (code[start].Opcode == 20) text = code[start++].Literal;
            else if (code[start].Opcode == 17 && code[start].Operands[0] <= 1) flag = code[start++].Operands[0];

            if (end - start < 2 || code[start].ImportIndex is not int index) throw Unsupported();
            ScriptImport import = script.Imports[index];
            ScriptInstruction call = code[start++];
            ScriptInstruction cleanup = code[start++];
            if (text != null || flag.HasValue)
            {
                if (import.ArgumentCount != 1 || call.Operands is not [_, _, _, _, 1, 0, 0, 0, 0] ||
                    cleanup is not { Opcode: 26, Operands: [1, 0, 0, 0] })
                    throw Unsupported();
            }
            else if (import.ArgumentCount != 0 || !IsZero(cleanup, 26)) throw Unsupported();
            calls.Add(new ScriptCall(import.Name, text, flag));
        }
        if (target.HasValue && !loopStart.HasValue) throw Unsupported();
        return new ScriptRoutine(eventId, calls.AsReadOnly(), loopStart);
    }

    private static bool IsZero(ScriptInstruction instruction, ushort opcode) =>
        instruction.Opcode == opcode && instruction.Operands is [0, 0, 0, 0];

    private static UnsupportedFormatException Unsupported() =>
        new("Script falls outside the literal call and tail loop subset.");
}
