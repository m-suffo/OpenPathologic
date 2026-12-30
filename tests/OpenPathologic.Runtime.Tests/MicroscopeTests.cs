namespace OpenPathologic.Runtime.Tests;

// ENG-43q: the samples of the microscope window over synthetic items in the shape of items.xml.
internal static class MicroscopeTests
{
    private const string ItemsXml = """
        <!-- synthetic -->
        <Items>
          <Item ID="2000" Name="Money" MaxStackSize="1000000"><Properties><Category type="int">0</Category></Properties></Item>
          <Item ID="1" Name="bread" MaxStackSize="10"><Properties><Category type="int">3</Category></Properties></Item>
          <Item ID="2" Name="blood" MaxStackSize="10">
            <Sprite>ui\ui_blood.png</Sprite>
            <Properties><Category type="int">4</Category><Microscope>1</Microscope></Properties>
          </Item>
          <Item ID="3" Name="odd_sample" MaxStackSize="1"><Properties><Microscope>9</Microscope></Properties></Item>
          <Item ID="4" Name="simon_sample" MaxStackSize="1"><Properties><Microscope>6</Microscope></Properties></Item>
          <Item ID="5" Name="empty_sample" MaxStackSize="1"><Properties><Microscope>0</Microscope></Properties></Item>
        </Items>
        """;

    internal static void Samples()
    {
        var catalog = ItemCatalog.Parse(ItemsXml);
        Check(catalog.Find("blood")?.Microscope == 1 && catalog.Find("bread")?.Microscope == null && catalog.Find("simon_sample")?.Microscope == 6);
        Check(Microscope.VideoName(0) == "ui_no_blood.wmv" && Microscope.VideoName(6) == "ui_simon_blood.wmv" &&
            Microscope.VideoName(7) == null && Microscope.VideoName(-1) == null);

        var inventory = new Inventory(catalog, PlayerState.FromExtras("<Extras/>"), []);
        Check(Microscope.Samples(inventory).Count == 0);
        inventory.Add("bread", 2);
        inventory.Add("blood", 3);
        inventory.Add("odd_sample", 1);
        inventory.Add("simon_sample", 1);
        inventory.Add("empty_sample", 1);
        IReadOnlyList<MicroscopeSample> samples = Microscope.Samples(inventory);
        Check(samples.Select(s => s.Item).SequenceEqual(["blood", "odd_sample", "simon_sample", "empty_sample"]));
        Check(samples[0] is { Number: 1, Count: 3, Sprite: "ui/ui_blood.png", Video: "ui_blood.wmv" });
        Check(samples[1] is { Number: 9, Video: null } && samples[2].Video == "ui_simon_blood.wmv" && samples[3].Video == "ui_no_blood.wmv");

        // A sample used up leaves the list.
        inventory.Remove("simon_sample", 1);
        Check(Microscope.Samples(inventory).Count == 3);

        // Looking sets microscope_<item> to 1 and gives the video; a number outside the table sets it too and plays nothing.
        var variables = new Dictionary<string, object?>();
        Check(Microscope.Look(samples[0], (name, value) => variables[name] = value) == "ui_blood.wmv" && variables["microscope_blood"] is 1);
        Check(Microscope.Look(samples[1], (name, value) => variables[name] = value) == null && variables["microscope_odd_sample"] is 1);
        Check(Microscope.VariableName("d6q01_lara_blood") == "microscope_d6q01_lara_blood");
    }

    private static void Check(bool condition, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(condition))] string? expression = null)
    {
        if (!condition) throw new InvalidOperationException($"Failed assertion: {expression}");
    }
}
