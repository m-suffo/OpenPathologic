using OpenPathologic.Formats;

namespace OpenPathologic.Runtime;

/// <summary>Reads and writes the slot arrays that a compiled quest script keeps between its handlers (the global slots and each
/// group's slots: mostly actor handles and flags). The importer emits them through <see cref="QuestScript.Locals"/>. Vectors are
/// saved with their elements; other values that are not plain script values are saved as null. Local variables of a routine that is suspended are not reachable and are not saved.</summary>
internal static class ScriptLocals
{
    internal static IReadOnlyList<SaveLocal> Capture(QuestScript script) =>
        script.Locals is null ? [] : [.. script.Locals().Select((slots, index) =>
            new SaveLocal(index.ToString(System.Globalization.CultureInfo.InvariantCulture), [.. slots.Select(value => SaveValue.TryEncode(value) ?? SaveValue.Null)]))];

    internal static void Restore(QuestScript script, IReadOnlyList<SaveLocal> saved)
    {
        IReadOnlyList<object?[]> arrays = script.Locals?.Invoke() ?? [];
        if (arrays.Count != saved.Count) throw new MalformedDataException("The save was made with another import of the quest scripts.");
        for (int i = 0; i < arrays.Count; i++)
        {
            if (arrays[i].Length != saved[i].Values.Count) throw new MalformedDataException("The save was made with another import of the quest scripts.");
            for (int slot = 0; slot < arrays[i].Length; slot++) arrays[i][slot] = saved[i].Values[slot].Decode();
        }
    }
}
