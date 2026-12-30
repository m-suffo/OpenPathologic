using System.Buffers.Binary;
using System.Text;

namespace OpenPathologic.Formats.Scripts;

/// <summary>One optionally named slot in the leading table. Tag semantics are open.</summary>
public sealed record ScriptSlot(byte Tag, string? Name);

/// <summary>Identifier and number of five-byte argument descriptors in a direct call.</summary>
public sealed record ScriptImport(string Name, int ArgumentCount);

/// <summary>Candidate event entry. Addresses are instruction indices, not byte offsets.</summary>
public sealed record ScriptHandler(uint Id, uint EntryIndex, IReadOnlyList<byte> Tags);

/// <summary>Group of slots and candidate handlers.</summary>
public sealed record ScriptGroup(IReadOnlyList<byte> Tags, uint Value, IReadOnlyList<ScriptHandler> Handlers);

/// <summary>One framed instruction with raw operand bytes and resolved references where known.</summary>
public sealed record ScriptInstruction(int Offset, ushort Opcode, IReadOnlyList<byte> Operands,
    uint? TargetIndex, int? ImportIndex, string? MethodName, string? Literal);

/// <summary>Container and disassembly up to the first unknown opcode, if any.</summary>
public sealed record ScriptData(IReadOnlyList<ScriptSlot> Slots, int PoolLength, IReadOnlyList<ScriptImport> Imports,
    uint GroupIndex, uint EntryIndex, IReadOnlyList<ScriptGroup> Groups, IReadOnlyList<ScriptHandler> Handlers,
    int InstructionCount, IReadOnlyList<ScriptInstruction> Instructions, ushort? UnknownOpcode, int? UnknownOffset);

/// <summary>Reads the observed Classic HD BIN layout without interpreting script behavior.</summary>
public static class ScriptReader
{
    /// <summary>Maximum supported BIN size in bytes.</summary>
    public const int MaxSize = 1024 * 1024;
    private const int MaxEntries = 1024;
    private const int MaxArguments = 64;
    private const int MaxInstructions = 65536;
    private const int MaxTextLength = 512;
    private static readonly UnicodeEncoding StrictUnicode = new(false, false, true);

    /// <summary>Parses one script. An unknown opcode ends disassembly without guessing a length.</summary>
    public static ScriptData Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length > MaxSize)
            throw new UnsupportedFormatException("Script exceeds the size limit.");
        var reader = new Cursor(data);
        var slots = new ScriptSlot[reader.Count(MaxEntries, 2)];
        for (int i = 0; i < slots.Length; i++)
        {
            byte tag = reader.Byte();
            string? name = reader.Byte() switch
            {
                0 => null,
                1 => reader.Name(),
                _ => throw new UnsupportedFormatException("Unsupported script slot flag.")
            };
            slots[i] = new ScriptSlot(tag, name);
        }
        ReadOnlySpan<byte> pool = reader.Take(reader.Count(MaxSize, 1));
        var imports = new ScriptImport[reader.Count(MaxEntries, 5)];
        for (int i = 0; i < imports.Length; i++)
            imports[i] = new ScriptImport(reader.Name(), reader.Count(MaxArguments, 0));

        uint groupIndex = reader.Number();
        uint entryIndex = reader.Number();
        var groups = new ScriptGroup[reader.Count(MaxEntries, 12)];
        for (int i = 0; i < groups.Length; i++)
            groups[i] = new ScriptGroup(reader.Tags(), reader.Number(), reader.Handlers());
        ScriptHandler[] handlers = reader.Handlers();
        int count = reader.Count(MaxInstructions, 2);
        if (groupIndex >= groups.Length || entryIndex >= count ||
            handlers.Any(h => h.EntryIndex >= count) || groups.Any(g => g.Handlers.Any(h => h.EntryIndex >= count)))
            throw new MalformedDataException("Script entry index is out of range.");

        var instructions = new List<ScriptInstruction>(count);
        for (int i = 0; i < count; i++)
        {
            int offset = reader.Offset;
            ushort opcode = BinaryPrimitives.ReadUInt16LittleEndian(reader.Take(2));
            int start = reader.Offset;
            int? importIndex = null;
            string? method = null;
            string? literal = null;
            uint? target = null;
            switch (opcode)
            {
                case 4:
                    reader.Number();
                    literal = ReadLiteral(pool, reader.Number());
                    break;
                case 23:
                    reader.Take(reader.Count(MaxEntries, 1));
                    break;
                case 83:
                    uint index = reader.Number();
                    if (index >= imports.Length)
                        throw new MalformedDataException("Script import index is out of range.", offset: offset);
                    importIndex = (int)index;
                    reader.Take(5 * imports[index].ArgumentCount);
                    break;
                case 84 or 85:
                    reader.Number();
                    method = ReadMethod(pool, reader.Number());
                    reader.Take(5 * reader.Count(MaxArguments, 5));
                    break;
                case 14 or 15 or 79:
                    if (opcode == 15) reader.Number();
                    target = reader.Number();
                    if (target >= count)
                        throw new MalformedDataException("Script target is out of range.", offset: offset);
                    if (opcode == 15) reader.Take(3);
                    break;
                case 20:
                    literal = ReadLiteral(pool, reader.Number());
                    break;
                default:
                    int length = OperandLength(opcode);
                    if (length < 0)
                        return new ScriptData(slots, pool.Length, imports, groupIndex, entryIndex, groups, handlers,
                            count, instructions.AsReadOnly(), opcode, offset);
                    reader.Take(length);
                    break;
            }
            instructions.Add(new ScriptInstruction(offset, opcode, data[start..reader.Offset].ToArray(),
                target, importIndex, method, literal));
        }
        if (reader.Offset != data.Length)
            throw new MalformedDataException("Trailing bytes after script instructions.", offset: reader.Offset);
        return new ScriptData(slots, pool.Length, imports, groupIndex, entryIndex, groups, handlers,
            count, instructions.AsReadOnly(), null, null);
    }

    // Only observed widths. See ENG-27 for count, EOF and reference checks.
    private static int OperandLength(ushort opcode) => opcode switch
    {
        82 => 0,
        17 => 1,
        16 or 18 or 19 or 21 or 25 or 26 or 29 or 30 or 80 or 81 or 86 or 87 => 4,
        1 or 8 or 28 or (>= 45 and <= 48) or 67 or 69 or 71 => 5,
        0 or 2 or 3 or 4 or 6 or 7 or 9 or 10 or 11 or 13 => 8,
        24 or 27 or (>= 31 and <= 37) or (>= 39 and <= 44) or 65 or 66 or 68 or 70 or 78 => 9,
        22 => 12,
        (>= 49 and <= 62) or 88 => 13,
        5 or 12 => 16,
        _ => -1
    };

    private static ReadOnlySpan<byte> At(ReadOnlySpan<byte> pool, uint offset)
    {
        if (offset >= pool.Length)
            throw new MalformedDataException("Script string offset is out of range.");
        return pool[(int)offset..];
    }

    private static string ReadMethod(ReadOnlySpan<byte> pool, uint offset)
    {
        ReadOnlySpan<byte> text = At(pool, offset);
        int length = text[..Math.Min(text.Length, MaxTextLength + 1)].IndexOf((byte)0);
        if (length < 0 && text.Length > MaxTextLength)
            throw new UnsupportedFormatException("Script method exceeds the length limit.");
        if (length < 0) throw new MalformedDataException("Unterminated script method.");
        return Identifier(text[..length]);
    }

    private static string Identifier(ReadOnlySpan<byte> text)
    {
        if (text.IsEmpty) throw new MalformedDataException("Empty script identifier.");
        foreach (byte value in text)
            if (!char.IsAsciiLetterOrDigit((char)value) && value != '_')
                throw new UnsupportedFormatException("Unsupported script identifier character.");
        return Encoding.ASCII.GetString(text);
    }

    private static string ReadLiteral(ReadOnlySpan<byte> pool, uint offset)
    {
        ReadOnlySpan<byte> text = At(pool, offset);
        for (int i = 0; i + 1 < text.Length; i += 2)
        {
            if (i > MaxTextLength) throw new UnsupportedFormatException("Script literal exceeds the length limit.");
            if (text[i] != 0 || text[i + 1] != 0) continue;
            try { return StrictUnicode.GetString(text[..i]); }
            catch (DecoderFallbackException error)
            {
                throw new MalformedDataException("Invalid UTF-16 script literal.", innerException: error);
            }
        }
        throw new MalformedDataException("Unterminated script literal.");
    }

    private ref struct Cursor(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        public int Offset { get; private set; }

        public ReadOnlySpan<byte> Take(int length)
        {
            if (length > _data.Length - Offset)
                throw new MalformedDataException("Truncated script field.", offset: Offset);
            Offset += length;
            return _data.Slice(Offset - length, length);
        }

        public byte Byte() => Take(1)[0];
        public uint Number() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
        public string Name() => Identifier(Take(Byte()));
        public byte[] Tags() => Take(Count(MaxEntries, 1)).ToArray();

        public int Count(int limit, int minimumSize)
        {
            uint value = Number();
            if (value > limit) throw new UnsupportedFormatException("Script count exceeds the limit.", offset: Offset - 4);
            if ((long)value * minimumSize > _data.Length - Offset)
                throw new MalformedDataException("Truncated script table.", offset: Offset);
            return (int)value;
        }

        public ScriptHandler[] Handlers()
        {
            var handlers = new ScriptHandler[Count(MaxEntries, 12)];
            for (int i = 0; i < handlers.Length; i++)
                handlers[i] = new ScriptHandler(Number(), Number(), Tags());
            return handlers;
        }
    }
}
