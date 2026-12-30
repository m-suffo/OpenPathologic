using System.Buffers.Binary;

namespace OpenPathologic.Formats.Scripts;

/// <summary>Operand forms supported by the ENG-30 scene and ENG-33a start subsets, independent of code generation.</summary>
public enum SceneOperationKind
{
    /// <summary>Copy a value between stack slots.</summary>
    Copy,
    /// <summary>Assign a literal to a slot.</summary>
    Assign,
    /// <summary>Copy into a persistent group slot.</summary>
    StoreGroup,
    /// <summary>Assign a Boolean or vector literal to a group slot.</summary>
    SetGroup,
    /// <summary>Push a group value.</summary>
    ReadGroup,
    /// <summary>Clear an object slot.</summary>
    Clear,
    /// <summary>Push the sum of two references; concatenation when text is involved (ENG-33 D1-B).</summary>
    Concat,
    /// <summary>Test equality.</summary>
    Equal,
    /// <summary>Test strict ordering.</summary>
    Less,
    /// <summary>Test non-strict ordering, first not greater than second.</summary>
    LessOrEqual,
    /// <summary>Negate a local truth value.</summary>
    Not,
    /// <summary>Negate a group truth value.</summary>
    NotGroup,
    /// <summary>Add and store in the third slot.</summary>
    Add,
    /// <summary>Get a locator using a stack receiver and four stack references.</summary>
    Locator,
    /// <summary>Push a scalar, text or three-component vector literal.</summary>
    Push,
    /// <summary>Transfer when the top value is false.</summary>
    JumpIfFalse,
    /// <summary>Use the existing structural interpretation.</summary>
    Structural,
    /// <summary>Push a local value for a truth test.</summary>
    ReadLocal,
    /// <summary>Push a zero-based script-level slot from the header table.</summary>
    ReadGlobal,
    /// <summary>Store the top value in a zero-based script-level slot and pop it.</summary>
    StoreGlobal,
    /// <summary>Push the product of two references.</summary>
    Multiply,
    /// <summary>Store the remainder of the first reference by the second in the third.</summary>
    Remainder,
    /// <summary>Push whether a reference is absent (null or zero handle).</summary>
    IsAbsent,
    /// <summary>Push whether a reference is present: the negation of <see cref="IsAbsent"/> (ENG-41a).</summary>
    IsPresent,
    /// <summary>Push the bitwise AND of two integer references.</summary>
    BitAnd,
    /// <summary>Store whether the first two references are equal in the third.</summary>
    StoreEqual,
    /// <summary>Test strict ordering, first greater than second.</summary>
    Greater,
    /// <summary>Transfer when the top value is true.</summary>
    JumpIfTrue,
    /// <summary>Test inequality.</summary>
    NotEqual,
    /// <summary>Test non-strict ordering, first not less than second.</summary>
    GreaterOrEqual,
    /// <summary>Subtract the second reference from the first and store in the third.</summary>
    Subtract,
    /// <summary>Multiply two references and store in the third.</summary>
    Product,
    /// <summary>Push the difference of two references.</summary>
    Difference,
    /// <summary>Divide into a destination slot.</summary>
    Divide,
    /// <summary>Combine integer flags with a literal mask.</summary>
    BitOr,
    /// <summary>Store whether the first two references differ in the third (ENG-33 D1-D).</summary>
    StoreNotEqual,
    /// <summary>Store the negated truth of the first reference in the second (ENG-33 D1-D).</summary>
    StoreNot,
    /// <summary>Opcodes 86 and 87 with one word, usually a handler ID of the same file. Effect open (ENG-33 D1-D).</summary>
    HandlerEvent,
    /// <summary>Opcode 88: whether a receiver supports a method name taking a given argument count (ENG-33 D1-G).</summary>
    HasMethod,
    /// <summary>Copy a group slot into a local (inverse of StoreGroup).</summary>
    CopyGroup,
    /// <summary>Compare a local with a group slot.</summary>
    EqualGroup,
    /// <summary>Read a horizontal component of a local vector.</summary>
    HorizontalComponent,
    /// <summary>Store whether the first local is strictly less than the second.</summary>
    StoreLess,
    /// <summary>Push the vertical component of a group vector.</summary>
    ReadGroupY,
    /// <summary>Pop the new vertical component of a group vector.</summary>
    StoreGroupY,
    /// <summary>Store whether the first local is less than or equal to the second.</summary>
    StoreLessOrEqual,
    /// <summary>Compare a local with a group slot for inequality.</summary>
    NotEqualGroup
}

/// <summary>Decoded scene operands. Local references are one-based, group slots zero-based.
/// See ENG-30 and ENG-33a for evidence and the limits of this interpretation.</summary>
public sealed record SceneOperation(SceneOperationKind Kind, int First = 0, int Second = 0,
    int Third = 0, int Fourth = 0, int Fifth = 0, object? Value = null)
{
    /// <summary>Decodes only evidenced forms, leaving the full archive probe's open-site accounting intact.</summary>
    public static SceneOperation Decode(ScriptInstruction instruction)
    {
        ArgumentNullException.ThrowIfNull(instruction);
        byte[] bytes = instruction.Operands.ToArray();
        int Word(int offset) => BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset));
        float Single(int offset) => BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(offset));
        int flag = bytes.Length == 0 ? 0 : bytes[^1];
        return instruction.Opcode switch
        {
            0 => new(SceneOperationKind.Copy, Word(0), Word(4)),
            1 when flag <= 1 => new(SceneOperationKind.Assign, Word(0), Value: flag == 1),
            2 => new(SceneOperationKind.Assign, Word(0), Value: Word(4)),
            3 when bytes.Length == 8 && float.IsFinite(Single(4)) => new(SceneOperationKind.Assign, Word(0), Value: Single(4)),
            4 => new(SceneOperationKind.Assign, Word(0), Value: instruction.Literal),
            6 when bytes.Length == 8 => new(SceneOperationKind.CopyGroup, Word(0), Word(4)),
            7 => new(SceneOperationKind.StoreGroup, Word(0), Word(4)),
            8 when flag <= 1 => new(SceneOperationKind.SetGroup, Word(0), Value: flag == 1),
            // Like 5 (local) and 22 (push), with a zero-based group destination.
            12 when bytes.Length == 16 && Word(0) >= 0 && float.IsFinite(Single(4)) &&
                float.IsFinite(Single(8)) && float.IsFinite(Single(12)) =>
                new(SceneOperationKind.SetGroup, Word(0), Value: new System.Numerics.Vector3(Single(4), Single(8), Single(12))),
            15 when bytes is [1, 0, 0, 0, _, _, _, _, 0, 1, 0] => new(SceneOperationKind.JumpIfFalse),
            15 when bytes is [1, 0, 0, 0, _, _, _, _, 1, 1, 0] => new(SceneOperationKind.JumpIfTrue),
            16 => new(SceneOperationKind.ReadLocal, Word(0)),
            17 when flag <= 1 => new(SceneOperationKind.Push, Value: flag == 1),
            18 => new(SceneOperationKind.Push, Value: Word(0)),
            19 when float.IsFinite(BitConverter.Int32BitsToSingle(Word(0))) =>
                new(SceneOperationKind.Push, Value: BitConverter.Int32BitsToSingle(Word(0))),
            20 => new(SceneOperationKind.Push, Value: instruction.Literal),
            21 => new(SceneOperationKind.ReadGroup, Word(0)),
            22 when bytes.Length == 12 && float.IsFinite(Single(0)) && float.IsFinite(Single(4)) && float.IsFinite(Single(8)) =>
                new(SceneOperationKind.Push, Value: new System.Numerics.Vector3(Single(0), Single(4), Single(8))),
            24 when bytes is [_, _, _, _, 0, 0 or 2, 0, 0, 0] => new(SceneOperationKind.HorizontalComponent, Word(0), Word(5)),
            24 when bytes is [_, _, _, _, 1, 1, 0, 0, 0] => new(SceneOperationKind.ReadGroupY, Word(0)),
            25 => new(SceneOperationKind.ReadGlobal, Word(0)),
            27 when bytes is [_, _, _, _, 1, 0, 0, 0, 1] => new(SceneOperationKind.StoreGroupY, Word(0)),
            28 when flag == 0 => new(SceneOperationKind.StoreGlobal, Word(0)),
            29 => new(SceneOperationKind.Clear, Word(0)),
            // The low two flag bits only select how many temporaries are consumed.
            31 when flag <= 2 => new(SceneOperationKind.Concat, Word(0), Word(4)),
            32 when flag == 1 => new(SceneOperationKind.Difference, Word(0), Word(4)),
            33 when flag <= 2 => new(SceneOperationKind.Multiply, Word(0), Word(4)),
            36 when flag <= 2 => new(SceneOperationKind.BitAnd, Word(0), Word(4)),
            37 when flag == 1 && Word(4) == 1 => new(SceneOperationKind.BitOr, Word(0), Word(4)),
            39 when bytes.Length == 9 && flag == 64 => new(SceneOperationKind.EqualGroup, Word(0), Word(4)),
            39 when flag <= 2 => new(SceneOperationKind.Equal, Word(0), Word(4)),
            40 when bytes.Length == 9 && flag == 64 => new(SceneOperationKind.NotEqualGroup, Word(0), Word(4)),
            40 when flag <= 2 => new(SceneOperationKind.NotEqual, Word(0), Word(4)),
            41 when flag <= 2 => new(SceneOperationKind.Less, Word(0), Word(4)),
            42 when flag <= 2 => new(SceneOperationKind.Greater, Word(0), Word(4)),
            43 when flag <= 2 => new(SceneOperationKind.LessOrEqual, Word(0), Word(4)),
            44 when flag <= 2 => new(SceneOperationKind.GreaterOrEqual, Word(0), Word(4)),
            45 when flag <= 1 => new(SceneOperationKind.IsAbsent, Word(0)),
            46 when bytes.Length == 5 && flag <= 1 => new(SceneOperationKind.IsPresent, Word(0)),
            48 when flag == 0 || (flag == 1 && Word(0) == 1) => new(SceneOperationKind.Not, Word(0)),
            48 when flag == 128 => new(SceneOperationKind.NotGroup, Word(0)),
            49 when flag is 1 or 2 => new(SceneOperationKind.Add, Word(0), Word(4), Word(8)),
            50 when flag is 1 or 2 => new(SceneOperationKind.Subtract, Word(0), Word(4), Word(8)),
            51 when flag is 1 or 2 => new(SceneOperationKind.Product, Word(0), Word(4), Word(8)),
            52 when flag is 1 or 2 => new(SceneOperationKind.Divide, Word(0), Word(4), Word(8)),
            53 when flag is 1 or 2 => new(SceneOperationKind.Remainder, Word(0), Word(4), Word(8)),
            57 when flag is 1 or 2 => new(SceneOperationKind.StoreEqual, Word(0), Word(4), Word(8)),
            58 when flag is 1 or 2 => new(SceneOperationKind.StoreNotEqual, Word(0), Word(4), Word(8)),
            59 when bytes.Length == 13 && flag <= 2 => new(SceneOperationKind.StoreLess, Word(0), Word(4), Word(8)),
            61 when bytes.Length == 13 && flag is 1 or 2 => new(SceneOperationKind.StoreLessOrEqual, Word(0), Word(4), Word(8)),
            66 when flag <= 2 => new(SceneOperationKind.StoreNot, Word(0), Word(4)),
            86 or 87 when bytes.Length == 4 => new(SceneOperationKind.HandlerEvent, Word(0), Value: (int)instruction.Opcode),
            // Flag 2 consumes the literal name and the count; flag 130 (a different form, 82 sites) stays unsupported.
            88 when bytes.Length == 13 && flag == 2 => new(SceneOperationKind.HasMethod, Word(0), Word(4), Word(8)),
            84 when instruction.MethodName == "GetLocator" && Word(8) == 4 &&
                bytes[16] == 0 && bytes[21] == 0 && bytes[26] == 0 && bytes[31] == 0 =>
                new(SceneOperationKind.Locator, Word(0), Word(12), Word(17), Word(22), Word(27)),
            14 or 23 or 26 or 79 or 80 or 83 => new(SceneOperationKind.Structural),
            _ => throw new UnsupportedFormatException("Unsupported scene operation.", offset: instruction.Offset)
        };
    }
}
