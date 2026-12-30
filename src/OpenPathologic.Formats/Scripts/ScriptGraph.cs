namespace OpenPathologic.Formats.Scripts;

/// <summary>Half-open instruction range. Successors are block indices, excluding call edges.</summary>
public sealed record ScriptBlock(int Start, int End, IReadOnlyList<int> Successors, int? EntryDepth);

/// <summary>Basic blocks with separate zero-relative roots for main, handlers and local calls.</summary>
public sealed record ScriptGraph(IReadOnlyList<ScriptBlock> Blocks, IReadOnlyList<int> Roots, int CheckedJoinCount)
{
    /// <summary>Builds a graph from a complete disassembly. Checks all incoming known depths, including back edges.</summary>
    public static ScriptGraph Build(ScriptData script)
    {
        ArgumentNullException.ThrowIfNull(script);
        IReadOnlyList<ScriptInstruction> code = script.Instructions;
        if (script.UnknownOpcode.HasValue || code.Count != script.InstructionCount)
            throw new UnsupportedFormatException("Cannot build a graph from a partial disassembly.");

        var entries = new SortedSet<int> { (int)script.EntryIndex };
        foreach (ScriptHandler handler in script.Groups.SelectMany(g => g.Handlers).Concat(script.Handlers))
            entries.Add((int)handler.EntryIndex);
        var leaders = new SortedSet<int> { 0 };
        for (int i = 0; i < code.Count; i++)
        {
            if (code[i].TargetIndex is uint target)
            {
                if (code[i].Opcode == 79) entries.Add((int)target);
                leaders.Add((int)target);
            }
            if (code[i].Opcode is 14 or 15 or 79 or 80 && i + 1 < code.Count)
                leaders.Add(i + 1);
        }
        leaders.UnionWith(entries);
        int[] starts = [.. leaders, code.Count];
        var indices = leaders.Select((start, index) => (start, index)).ToDictionary(x => x.start, x => x.index);
        int[] roots = [.. entries.Select(start => indices[start])];
        var blocks = new ScriptBlock[leaders.Count];
        for (int i = 0; i < blocks.Length; i++)
        {
            ScriptInstruction last = code[starts[i + 1] - 1];
            var edges = new List<int>(2);
            if (last.Opcode is 14 or 15) edges.Add(indices[(int)last.TargetIndex!.Value]);
            if (last.Opcode is not (14 or 80) && i + 1 < blocks.Length && !edges.Contains(i + 1))
                edges.Add(i + 1);
            blocks[i] = new ScriptBlock(starts[i], starts[i + 1], edges.AsReadOnly(), null);
        }

        var pending = new Queue<(int Index, int Depth)>();
        foreach (int root in roots) pending.Enqueue((root, 0));
        int joins = 0;
        while (pending.TryDequeue(out var incoming))
        {
            ScriptBlock block = blocks[incoming.Index];
            if (block.EntryDepth is int known)
            {
                if (known != incoming.Depth)
                    throw new MalformedDataException("Inconsistent script stack depths at join.", offset: code[block.Start].Offset);
                joins++;
                continue;
            }
            blocks[incoming.Index] = block with { EntryDepth = incoming.Depth };
            int? depth = incoming.Depth;
            for (int i = block.Start; i < block.End && depth.HasValue; i++)
            {
                ScriptEffect effect = ScriptSemantics.Inspect(code[i]);
                depth += effect.Delta;
                // A temporary-producing expression consumes inputs before pushing its result.
                if (depth == 0 && effect.ProducesTemporary)
                    throw new MalformedDataException("Script expression lacks stack operands.", offset: code[i].Offset);
                if (depth < 0 || code[i].Opcode == 80 && depth != 0)
                    throw new MalformedDataException("Script stack depth violates the frame model.", offset: code[i].Offset);
            }
            if (depth.HasValue)
                foreach (int successor in block.Successors) pending.Enqueue((successor, depth.Value));
        }
        return new ScriptGraph(Array.AsReadOnly(blocks), Array.AsReadOnly(roots), joins);
    }
}
