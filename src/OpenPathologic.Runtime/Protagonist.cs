namespace OpenPathologic.Runtime;

/// <summary>Whose campaign a game is, and the names the data gives to what depends on it (ENG-83, ENG-118).</summary>
/// <param name="Branch">Value of the world variable <c>branch</c>, which every save already has.</param>
/// <param name="Key">The word the files of the campaign carry.</param>
/// <param name="TalkPrefix">Start of the Extras and the scripts of its indoor characters.</param>
/// <param name="QuestLetter">First letter of its quest variables: <c>d1q01</c>, <c>b1q01</c>, <c>k1q01</c>.</param>
/// <param name="Figure">Actor drawn in the inventory.</param>
/// <param name="FigureExtras">Extras that name the head of <paramref name="Figure"/>.</param>
/// <param name="FirstTitle"><c>ui.txt</c> title of its first day; the other eleven follow.</param>
/// <param name="MissionId">Diary entry the world script writes as the game starts.</param>
/// <param name="MissionText">Text of that entry in <c>main.dat</c>.</param>
public sealed record Protagonist(int Branch, string Key, string TalkPrefix, char QuestLetter, string Figure, string FigureExtras,
    int FirstTitle, int MissionId, int MissionText)
{
    /// <summary>Daniil Dankovsky.</summary>
    public static Protagonist Bachelor { get; } = new(0, "danko", "NPC_Danko_", 'd', "NPC_Bakalavr", "NPC_Danko.xml", 312, 30, 504079);

    /// <summary>Artemy Burakh.</summary>
    public static Protagonist Haruspex { get; } = new(1, "burah", "NPC_Burah_", 'b', "NPC_Burah", "NPC_Burah.xml", 300, 562, 530576);

    /// <summary>The Changeling.</summary>
    public static Protagonist Klara { get; } = new(2, "klara", "NPC_Klara_", 'k', "NPC_Klara", "NPC_Klara.xml", 324, 567, 530581);

    /// <summary>Campaigns in branch order. Playability depends on the local imports.</summary>
    public static IReadOnlyList<Protagonist> All { get; } = [Bachelor, Haruspex, Klara];

    /// <summary>The world file handed to <c>NewGame</c>.</summary>
    public string World => $"world_{Key}.xml";

    /// <summary>The player's Extras handed to <c>NewGame</c>.</summary>
    public string Player => $"player_{Key}.xml";

    /// <summary>The town's scene.</summary>
    public string Town => $"city_{Key}.osc";

    /// <summary>Eva's house, whose scene script the import runs. The Bachelor starts there; for the others it only hosts the scripts.</summary>
    public string HomeScene => $"cot_eva_{Key}.isc";

    /// <summary>What the campaign adds to the name of an interior.</summary>
    public string SceneSuffix => "_" + Key;

    /// <summary>Script of the player's death.</summary>
    public string DeathScript => $"play_death_{Key}.bin";

    /// <summary>The protagonist of a <c>branch</c> value; the Bachelor when it is missing or unknown.</summary>
    public static Protagonist OfBranch(object? branch) => All.FirstOrDefault(hero => Equals(hero.Branch, branch)) ?? Bachelor;
}
