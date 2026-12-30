namespace OpenPathologic.Formats.Scripts;

/// <summary>Contiguous region in block indices. For a loop, Split is the end. For an if it starts the else arm.</summary>
public sealed record ScriptRegion(int Start, int Split, int End, bool IsLoop);

/// <summary>Recognizes single-entry loops and diamonds. Other edges retain their explicit targets.</summary>
public static class ScriptRegions
{
    /// <summary>Finds candidate regions. A nested region must also fit inside its enclosing arm.</summary>
    public static IReadOnlyList<ScriptRegion> Find(ScriptGraph graph, ScriptData script)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(script);
        IReadOnlyList<ScriptBlock> blocks = graph.Blocks;
        int count = blocks.Count;
        // Virtual entry and exit make all routines one graph for each traversal.
        List<int>[] next = Enumerable.Range(0, count + 2).Select(_ => new List<int>()).ToArray();
        List<int>[] previous = Enumerable.Range(0, count + 2).Select(_ => new List<int>()).ToArray();
        next[count].AddRange(graph.Roots);
        for (int i = 0; i < count; i++)
        {
            next[i].AddRange(blocks[i].Successors);
            if (next[i].Count == 0) next[i].Add(count + 1);
        }
        for (int i = 0; i <= count; i++)
            foreach (int target in next[i]) previous[target].Add(i);

        int[] dominators = ImmediateDominators(next, previous, count);
        int[] postDominators = ImmediateDominators(previous, next, count + 1);
        var regions = new List<ScriptRegion>();
        for (int i = 0; i < count; i++)
        {
            if (dominators[i] < 0) continue;
            ushort opcode = script.Instructions[blocks[i].End - 1].Opcode;
            int target = next[i][0];
            if (opcode == 14 && target <= i && Dominates(target, i) && SingleEntry(target, i + 1, target))
                regions.Add(new ScriptRegion(target, i + 1, i + 1, true));

            if (opcode != 15 || target <= i + 1 || postDominators[i] < target || postDominators[i] >= count)
                continue;
            int end = postDominators[i];
            if (end > target && (script.Instructions[blocks[target - 1].End - 1].Opcode != 14 ||
                next[target - 1][0] != end)) continue;
            if (SingleEntry(i + 1, target, i) && SingleEntry(target, end, i))
                regions.Add(new ScriptRegion(i, target, end, false));
        }
        return regions.AsReadOnly();

        bool Dominates(int header, int node)
        {
            while (node >= 0 && node != header && node != count) node = dominators[node];
            return node == header;
        }

        // Include even unreachable incoming jumps. C# cannot jump into a nested scope.
        bool SingleEntry(int start, int end, int header)
        {
            for (int i = start; i < end; i++)
            {
                if (i == header) continue;
                foreach (int from in previous[i])
                    if ((from < start || from >= end) && !(i == start && from == header)) return false;
            }
            return true;
        }
    }

    // Intersect predecessor chains in reverse postorder. Avoid recursion on untrusted graphs.
    private static int[] ImmediateDominators(List<int>[] next, List<int>[] previous, int root)
    {
        var order = new List<int>();
        var seen = new bool[next.Length];
        var stack = new Stack<(int Node, bool Leaving)>();
        stack.Push((root, false));
        while (stack.TryPop(out var visit))
        {
            if (visit.Leaving) order.Add(visit.Node);
            else if (!seen[visit.Node])
            {
                seen[visit.Node] = true;
                stack.Push((visit.Node, true));
                foreach (int child in next[visit.Node]) stack.Push((child, false));
            }
        }
        order.Reverse();
        int[] rank = new int[next.Length];
        for (int i = 0; i < order.Count; i++) rank[order[i]] = i;
        int[] parent = Enumerable.Repeat(-1, next.Length).ToArray();
        parent[root] = root;
        bool changed;
        do
        {
            changed = false;
            foreach (int node in order)
            {
                if (node == root) continue;
                int common = -1;
                foreach (int predecessor in previous[node])
                {
                    if (parent[predecessor] < 0) continue;
                    if (common < 0) common = predecessor;
                    int other = predecessor;
                    while (common != other)
                    {
                        if (rank[common] > rank[other]) common = parent[common];
                        else other = parent[other];
                    }
                }
                if (parent[node] == common) continue;
                parent[node] = common;
                changed = true;
            }
        } while (changed);
        return parent;
    }
}
