namespace OpenPathologic.Runtime;

/// <summary>What the day windows say (<c>ui_daychange.bin</c>, <c>ui_daychangereal.bin</c>): the town's losses and the title of the
/// day in the morning, and the narrator's verdict at midnight. Text ids of <c>ui.txt</c>.</summary>
public static class MorningReport
{
    private const int FirstLosses = 550;
    private const int LastDay = 12;

    // R200, R274, R353 and R427 of ui_daychange.bin: least and most (not reached) of each count, for days 2 to 12.
    private static readonly (int Least, int Most)[] Infected =
        [(20, 30), (30, 50), (40, 60), (100, 130), (150, 200), (170, 220), (200, 250), (330, 390), (330, 390), (330, 390), (330, 390)];
    private static readonly (int Least, int Most)[] Died =
        [(10, 20), (30, 40), (50, 60), (70, 90), (110, 170), (310, 360), (360, 430), (400, 490), (600, 690), (600, 690), (600, 690)];
    private static readonly (int Least, int Most)[] Missing =
        [(5, 10), (10, 15), (15, 35), (15, 35), (10, 30), (10, 30), (30, 60), (30, 60), (120, 140), (120, 140), (120, 140)];
    private static readonly (int Least, int Most)[] Sick =
        [(20, 30), (40, 60), (50, 70), (90, 110), (310, 360), (360, 460), (500, 590), (500, 590), (500, 590), (500, 590), (500, 590)];

    /// <summary>The text id of the losses window, or null on a day without one (the first).</summary>
    public static int? LossesText(int day) => day is >= 2 and <= LastDay ? FirstLosses + day - 2 : null;

    /// <summary>The text id of the protagonist's title of a day, or null after the last one.</summary>
    public static int? TitleText(int day, Protagonist hero) => day is >= 1 and <= LastDay ? hero.FirstTitle + day - 1 : null;

    /// <summary>The five numbers of the losses window: infected, dead, missing, dead in all, and ill now. The dead of the day go into
    /// the world variable <c>ps_dead_count</c> + day, as the script does, and the total adds up those variables.</summary>
    public static IReadOnlyList<int> Losses(int day, Random random, WorldStart world)
    {
        ArgumentNullException.ThrowIfNull(random);
        ArgumentNullException.ThrowIfNull(world);
        ArgumentOutOfRangeException.ThrowIfLessThan(day, 2);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(day, LastDay);
        int Draw((int Least, int Most)[] table) => random.Next(table[day - 2].Least, table[day - 2].Most);
        int infected = Draw(Infected);
        int died = Draw(Died);
        world.Call("SetVariable", [$"ps_dead_count{day}", died]);
        int missing = Draw(Missing);
        int total = 0;
        for (int each = 1; each <= day; each++)
            if (world.Variables.GetValueOrDefault($"ps_dead_count{each}") is int count) total += count;
        return [infected, died, missing, total, Draw(Sick)];
    }

    /// <summary>The narrator at midnight: the day that ended is one less than <c>c_iWM_RealDayChange</c>, and what he says depends on
    /// that day's main quest of the protagonist. Null when no day has ended.</summary>
    public static (int Text, string Voice, double Seconds)? Verdict(WorldStart world)
    {
        ArgumentNullException.ThrowIfNull(world);
        if (world.IsGameOver || world.Variables.GetValueOrDefault("c_iWM_RealDayChange") is not int next || next < 2) return null;
        return Equals(world.Variables.GetValueOrDefault($"{world.Hero.QuestLetter}{next - 1}q01"), 1000)
            ? (351, "volonteers_alive.ogg", 60)
            : (350, "volonteers_dead.ogg", 72);
    }
}
