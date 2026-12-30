namespace OpenPathologic.Formats.Scripts;

/// <summary>Structural roles only. Candidate families do not establish value semantics.</summary>
public enum ScriptRole
{
    /// <summary>Operation without a supported interpretation.</summary>
    Other,
    /// <summary>Unconditional transfer to the target index.</summary>
    Jump,
    /// <summary>Conditional transfer with unresolved predicate.</summary>
    Branch,
    /// <summary>Push a raw literal or a decoded pool string.</summary>
    Literal,
    /// <summary>Push a candidate slot reference or value.</summary>
    Slot,
    /// <summary>Reserve one temporary per tag.</summary>
    Allocate,
    /// <summary>Release temporaries, possibly with an unresolved write.</summary>
    Pop,
    /// <summary>Candidate arithmetic or value operation.</summary>
    Expression,
    /// <summary>Candidate producer of a branch predicate.</summary>
    Comparison,
    /// <summary>Local call with a separate frame-relative entry.</summary>
    Call,
    /// <summary>End of a routine with a frame depth operand.</summary>
    Return,
    /// <summary>Direct import with argument descriptors.</summary>
    Native,
    /// <summary>Receiver and name reference with unresolved dispatch.</summary>
    Method,
    /// <summary>Candidate group or event operation.</summary>
    Event,
}

/// <summary>Net temporary depth in the ENG-27b model. An open instruction requires a diagnostic stub.</summary>
public sealed record ScriptEffect(ScriptRole Role, int? Delta, bool IsOpen = true, bool ProducesTemporary = false);

/// <summary>Corpus-supported effects, independent of C# emission. See the ENG-27b evidence table.</summary>
public static class ScriptSemantics
{
    /// <summary>Classifies a framed instruction. Unknown widths must still stop the reader.</summary>
    public static ScriptEffect Inspect(ScriptInstruction instruction)
    {
        ArgumentNullException.ThrowIfNull(instruction);
        IReadOnlyList<byte> bytes = instruction.Operands;
        // The low two bits correlate with consumed temporaries. Upper bits vary independently.
        return instruction.Opcode switch
        {
            <= 13 or 29 or 30 => new(ScriptRole.Other, 0),
            14 => new(ScriptRole.Jump, 0, false),
            15 when bytes is [1, 0, 0, 0, _, _, _, _, 0 or 1, 1, 0] => new(ScriptRole.Branch, -1),
            15 => new(ScriptRole.Branch, null),
            16 or 21 or 24 or 25 => new(ScriptRole.Slot, 1),
            17 or 18 or 19 or 20 or 22 => new(ScriptRole.Literal, 1, false),
            23 => new(ScriptRole.Allocate, Count(bytes), false),
            26 => new(ScriptRole.Pop, -Count(bytes), false),
            27 or 28 => new(ScriptRole.Pop, -1),
            >= 31 and <= 37 or 47 or 67 or 69 or 71 => new(ScriptRole.Expression, 1 - (bytes[^1] & 3), ProducesTemporary: true),
            >= 39 and <= 46 or 48 or 88 => new(ScriptRole.Comparison, 1 - (bytes[^1] & 3), ProducesTemporary: true),
            >= 49 and <= 62 or 65 or 66 or 68 or 70 or 78 => new(ScriptRole.Expression, -(bytes[^1] & 3)),
            79 => new(ScriptRole.Call, 0, false),
            80 => new(ScriptRole.Return, -Count(bytes), false),
            81 or 82 or 86 or 87 => new(ScriptRole.Event, 0),
            83 => new(ScriptRole.Native, 0, false),
            84 or 85 => new(ScriptRole.Method, 0),
            _ => new(ScriptRole.Other, null)
        };
    }

    /// <summary>Returns a copy of the tags following the allocation count.</summary>
    public static byte[] AllocationTags(ScriptInstruction instruction)
    {
        ArgumentNullException.ThrowIfNull(instruction);
        if (instruction.Opcode != 23) throw new ArgumentException("Expected an allocation.", nameof(instruction));
        return [.. instruction.Operands.Skip(4)];
    }

    /// <summary>Raw argument references in declaration order. Storage and direction remain open.</summary>
    public static IEnumerable<(uint Index, byte Kind)> NativeArguments(ScriptInstruction instruction)
    {
        ArgumentNullException.ThrowIfNull(instruction);
        if (instruction.Opcode != 83) throw new ArgumentException("Expected a direct call.", nameof(instruction));
        IReadOnlyList<byte> bytes = instruction.Operands;
        for (int i = 4; i < bytes.Count; i += 5)
            yield return (bytes[i] | (uint)bytes[i + 1] << 8 | (uint)bytes[i + 2] << 16 | (uint)bytes[i + 3] << 24, bytes[i + 4]);
    }

    private static int Count(IReadOnlyList<byte> bytes)
    {
        uint value = bytes[0] | (uint)bytes[1] << 8 | (uint)bytes[2] << 16 | (uint)bytes[3] << 24;
        if (value > int.MaxValue)
            throw new MalformedDataException("Script stack count exceeds the supported range.");
        return (int)value;
    }
}
