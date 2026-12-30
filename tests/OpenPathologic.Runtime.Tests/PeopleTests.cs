using OpenPathologic.Formats.Scripts;

namespace OpenPathologic.Runtime.Tests;

// ENG-43o: the people list over a synthetic script in the shape of ui_people_text.bin and synthetic world variables.
internal static class PeopleTests
{
    internal static void List()
    {
        PeopleTable table = PeopleTable.Read(Script(
            Step(6, Name(502860)), Step(26, Name(502880)), Step(2, Name(502856)), Step(18, Name(502870)), Step(15, Name(5)),
            Step(6, Portrait("ui/NPC_a.png")), Step(2, Portrait("ui/NPC_b.png")), Step(18, Portrait("ui/NPC_c.png"))));
        Check(table.Count == 4 && table.NameTextId(6) == 502860 && table.NameTextId(15) == null && table.NameTextId(99) == null);
        Check(table.Portrait(6) == "ui/NPC_a.png" && table.Portrait(26) == null);
        Check(PeopleTable.Read(Script()).Count == 0);

        // Dankovsky (branch 0, also the default) lists ids 6, 26, 2, 22, 15, 5, 16; flag 2 first, then 8; 22 has no name here.
        var variables = new Dictionary<string, object?>
        {
            ["branch"] = 0,
            ["vol_6"] = 2,
            ["vol_2"] = 2 | 4,
            ["vol_26"] = 8,
            ["vol_22"] = 2,
            ["vol_18"] = 2,
            ["vol_15"] = 1
        };
        PeoplePage page = PeopleList.Build(table, variables);
        Check(page.Volunteers is [{ Id: 6, IsDiseased: false, Portrait: "ui/NPC_a.png" }, { Id: 2, IsDiseased: true, NameTextId: 502856 }]);
        Check(page.Bound is [{ Id: 26, NameTextId: 502880, Portrait: null }]);
        Check(PeopleList.Build(table, new Dictionary<string, object?>()) is { Volunteers.Count: 0, Bound.Count: 0 } && PeopleList.Build(table, null) is { Volunteers.Count: 0, Bound.Count: 0 });

        // Burakh (branch 1) lists 18, 24, 20, 14, 10: the Dankovsky flags above do not show, and 18 does.
        variables["branch"] = 1;
        Check(PeopleList.Build(table, variables) is { Volunteers: [{ Id: 18 }], Bound.Count: 0 });
        Check(PeopleList.Branch(variables) == 1 && PeopleList.Branch(null) == 0 && PeopleList.Branch(new Dictionary<string, object?> { ["branch"] = "x" }) == 0);
    }

    private static ScriptInstruction[] Step(int id, ScriptInstruction value) =>
    [
        Instruction(18, [(byte)id, 0, 0, 0]), Instruction(39, [2, 0, 0, 0, 1, 0, 0, 0, 1]), Instruction(15, [1, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0]), value
    ];

    private static ScriptInstruction Name(int text) =>
        Instruction(2, [2, 0, 0, 0, (byte)text, (byte)(text >> 8), (byte)(text >> 16), (byte)(text >> 24)]);

    private static ScriptInstruction Portrait(string texture) => Instruction(4, [2, 0, 0, 0, 0, 0, 0, 0], texture);

    private static ScriptInstruction Instruction(ushort opcode, byte[] operands, string? literal = null) =>
        new(0, opcode, operands, null, null, null, literal);

    private static ScriptData Script(params ScriptInstruction[][] steps)
    {
        ScriptInstruction[] code = [.. steps.SelectMany(step => step)];
        return new ScriptData([], 0, [], 0, 0, [], [], code.Length, code, null, null);
    }

    private static void Check(bool condition, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(condition))] string? expression = null)
    {
        if (!condition) throw new InvalidOperationException("Check failed: " + expression);
    }
}
