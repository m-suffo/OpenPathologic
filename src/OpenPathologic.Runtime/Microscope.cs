namespace OpenPathologic.Runtime;

/// <summary>One sample the microscope can show: an item the player carries whose definition has a <c>Microscope</c> property.
/// <see cref="Video"/> is the file the sample number picks, or null for a number outside the table.</summary>
public sealed record MicroscopeSample(string Item, int Number, int Count, string? Sprite, string? Video);

/// <summary>The logic of the microscope window (ENG-43q): <c>microscope.bin</c> asks for <c>ShowWindow "microscope.xml"</c>; the
/// window script <c>ui_microscope.bin</c> lists the player's items that have the <c>Microscope</c> item property, and picking
/// one sends its value to <c>ui_microscope_video.bin</c> (which plays the video of that number) and sets the world variable
/// <c>microscope_&lt;item&gt;</c> to 1 (read by the d3q01 and d6q01 quest scripts). The video names are the seven strings of the
/// video script's chain 0 to 6, read from its disassembly; the number outside the table traces "WRONG BLOOD NUMBER" and plays
/// nothing. Not thread-safe.</summary>
public static class Microscope
{
    /// <summary>The window name <c>ShowWindow</c> passes.</summary>
    public const string WindowName = "microscope.xml";

    /// <summary>The video of sample number 0 (no sample), shown until one is picked (hypothesis: the window starts empty).</summary>
    public const string EmptyVideo = "ui_no_blood.wmv";

    private static readonly string[] Videos =
    [
        EmptyVideo, "ui_blood.wmv", "ui_diseased_blood.wmv", "ui_diseased_alive_blood.wmv", "ui_bull_blood.wmv", "ui_avroks_blood.wmv",
        "ui_simon_blood.wmv"
    ];

    /// <summary>The video of a sample number, or null outside 0 to 6.</summary>
    public static string? VideoName(int number) => number >= 0 && number < Videos.Length ? Videos[number] : null;

    /// <summary>The world variable a picked sample sets.</summary>
    public static string VariableName(string item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return "microscope_" + item;
    }

    /// <summary>The samples the player carries, in inventory order.</summary>
    public static IReadOnlyList<MicroscopeSample> Samples(Inventory inventory)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        var samples = new List<MicroscopeSample>();
        foreach (ItemAmount stack in inventory.Stacks)
            if (inventory.Catalog.Find(stack.Name) is { Microscope: { } number } definition && stack.Count > 0)
                samples.Add(new MicroscopeSample(definition.Name, number, stack.Count, definition.Sprite, VideoName(number)));
        return samples.AsReadOnly();
    }

    /// <summary>Looks at a sample: sets <c>microscope_&lt;item&gt;</c> to 1 through <paramref name="setVariable"/> and returns the
    /// video to play (null for a number outside the table).</summary>
    public static string? Look(MicroscopeSample sample, Action<string, object?> setVariable)
    {
        ArgumentNullException.ThrowIfNull(sample);
        ArgumentNullException.ThrowIfNull(setVariable);
        setVariable(VariableName(sample.Item), 1);
        return sample.Video;
    }
}
