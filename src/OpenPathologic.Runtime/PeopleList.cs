using OpenPathologic.Formats.Scripts;

namespace OpenPathologic.Runtime;

/// <summary>One person of the people window: the volunteer id, the <c>main.dat</c> message of the name, the portrait texture
/// (<c>ui/NPC_*.png</c>, null when the table has none) and whether the infection mark (bit 4) is set.</summary>
public sealed record PersonEntry(int Id, int NameTextId, string? Portrait, bool IsDiseased);

/// <summary>What the people window shows: the volunteers of the day, then the Bound.</summary>
public sealed record PeoplePage(IReadOnlyList<PersonEntry> Volunteers, IReadOnlyList<PersonEntry> Bound);

/// <summary>The id tables of <c>ui_people_text.bin</c>: volunteer id to the message of the person's name and to the portrait
/// texture. They are two chains of "push id, compare, branch, assign" with the value as a constant, read here from the
/// disassembly of the original script (ENG-43o); nothing is copied into the repository. Immutable. Not thread-safe to build.</summary>
public sealed class PeopleTable
{
    private const int MinNameTextId = 1000;
    private readonly Dictionary<int, int> _names = [];
    private readonly Dictionary<int, string> _portraits = [];

    private PeopleTable()
    {
    }

    /// <summary>Number of ids that have a name.</summary>
    public int Count => _names.Count;

    /// <summary>Reads the tables from a parsed <c>ui_people_text.bin</c>. A chain step is the four instructions push id (18),
    /// compare (39), branch (15) and either a 4-byte assignment (2, the name message) or a string literal (4, the portrait).
    /// A script without such steps gives an empty table.</summary>
    public static PeopleTable Read(ScriptData script)
    {
        ArgumentNullException.ThrowIfNull(script);
        var table = new PeopleTable();
        IReadOnlyList<ScriptInstruction> code = script.Instructions;
        for (int i = 0; i + 3 < code.Count; i++)
        {
            if (code[i].Opcode != 18 || code[i + 1].Opcode != 39 || code[i + 2].Opcode != 15) continue;
            int id = Number(code[i].Operands, 0);
            ScriptInstruction value = code[i + 3];
            if (value.Opcode == 2 && value.Operands is [2, 0, 0, 0, ..] && value.Operands.Count == 8 &&
                Number(value.Operands, 4) is >= MinNameTextId and var text)
                table._names.TryAdd(id, text);
            else if (value.Opcode == 4 && value.Literal is { Length: > 0 } portrait)
                table._portraits.TryAdd(id, portrait);
        }
        return table;
    }

    /// <summary>Message id of the name of this volunteer, or null when the table has none.</summary>
    public int? NameTextId(int id) => _names.TryGetValue(id, out int text) ? text : null;

    /// <summary>Portrait texture name of this volunteer, or null.</summary>
    public string? Portrait(int id) => _portraits.GetValueOrDefault(id);

    private static int Number(IReadOnlyList<byte> bytes, int start) =>
        bytes.Count >= start + 4 ? bytes[start] | bytes[start + 1] << 8 | bytes[start + 2] << 16 | bytes[start + 3] << 24 : -1;
}

/// <summary>Which people the people window lists, from the world variables the original <c>ui_people_text.bin</c> reads: the
/// player character in <c>branch</c> and one flag word <c>vol_&lt;id&gt;</c> per volunteer. Bit 2 is set for the volunteers
/// of the day (<c>volonteers_danko.bin</c> counts them), bit 4 marks the infected (<c>R799</c> there) and bit 8 is set by the
/// world's rescue-list routine when <c>resque_list</c> turns on (ENG-43o). Static: no state.</summary>
public static class PeopleList
{
    /// <summary>Flag of a volunteer who is available today (the first group of the window).</summary>
    public const int TodayFlag = 2;
    /// <summary>Flag of an infected volunteer: the window draws the bird mask over the portrait.</summary>
    public const int DiseasedFlag = 4;
    /// <summary>Flag of the rescue list (the second group of the window).</summary>
    public const int RescueFlag = 8;
    /// <summary><c>ui.txt</c> message above everybody.</summary>
    public const int HeadingTextId = 200;
    /// <summary><c>ui.txt</c> message under the volunteers.</summary>
    public const int VolunteersTextId = 201;

    // The id lists of the three branch builders of ui_people_text.bin, with the arguments the window passes (branch value,
    // nothing else): Dankovsky (0) takes the full list, Burakh (1) only the last of his optional ids, Clara (2) none of hers.
    private static readonly int[] DankovskyIds = [6, 26, 2, 22, 15, 5, 16];
    private static readonly int[] BurakhIds = [18, 24, 20, 14, 10];
    private static readonly int[] ClaraIds = [7, 23, 21, 9, 3, 1, 11, 13];

    /// <summary>The player character: the <c>branch</c> variable, 0 (Dankovsky) when unset or not a number.</summary>
    public static int Branch(IReadOnlyDictionary<string, object?>? variables) => Flags(variables, "branch");

    /// <summary>Builds the two groups of the window. <paramref name="variables"/> is the world's variable store; a person without a
    /// name in the table is skipped.</summary>
    public static PeoplePage Build(PeopleTable table, IReadOnlyDictionary<string, object?>? variables)
    {
        ArgumentNullException.ThrowIfNull(table);
        int[] ids = Branch(variables) switch { 1 => BurakhIds, 2 => ClaraIds, _ => DankovskyIds };
        return new PeoplePage(With(TodayFlag), With(RescueFlag));

        IReadOnlyList<PersonEntry> With(int flag) =>
        [
            .. from id in ids
               let word = Flags(variables, "vol_" + id)
               where (word & flag) != 0 && table.NameTextId(id) != null
               select new PersonEntry(id, table.NameTextId(id)!.Value, table.Portrait(id), (word & DiseasedFlag) != 0)
        ];
    }

    private static int Flags(IReadOnlyDictionary<string, object?>? variables, string name) =>
        variables != null && variables.TryGetValue(name, out object? value) && value switch
        {
            int number => (int?)number,
            float number => (int)number,
            double number => (int)number,
            bool flag => flag ? 1 : 0,
            _ => null
        } is { } result ? result : 0;
}
