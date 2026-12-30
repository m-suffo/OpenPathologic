namespace OpenPathologic.Demo.Measuring;

/// <summary>One start of the game in the test.</summary>
/// <param name="Part">What the game measures: a preset, or the settings one by one.</param>
/// <param name="Seconds">How long it may measure in the streets, without the loading.</param>
/// <param name="IsOptional">Whether a slow computer goes without it.</param>
internal sealed record MeasureRun(string Title, string Part, double Seconds, bool IsOptional = false)
{
    internal const string Settings = "settings";
}

/// <summary>What the test runs and how much of it fits in the time there is.</summary>
internal static class MeasurePlan
{
    // Without a new line for this long the game is hung. A measure takes seconds; loading says nothing until it ends.
    private const double SilentSeconds = 60, SilentLoadingSeconds = 300;
    // Less than this measures one place by day and one by night, badly.
    private const double FewestSeconds = 25;

    /// <summary>All of it, in order. The repetitions of High, which say whether the computer gets slower as it gets hot, come last: a slow
    /// computer goes without them.</summary>
    internal static IReadOnlyList<MeasureRun> Whole { get; } =
    [
        new("calidad Alta", "High", 110),
        new("calidad Media", "Medium", 110),
        new("calidad Baja", "Low", 110),
        new("cada opción de video por separado", MeasureRun.Settings, 310),
        new("calidad Alta otra vez", "High", 60, IsOptional: true),
        new("calidad Alta por última vez", "High", 60, IsOptional: true)
    ];

    /// <summary>Whether a game that has written nothing for this long, after a line of this kind, is hung.</summary>
    internal static bool IsHung(string lastKind, double silentSeconds) => silentSeconds >= SilenceLimit(lastKind);

    /// <summary>How long the game may say nothing after a line of this kind.</summary>
    internal static double SilenceLimit(string lastKind) => lastKind is "measure" or "begin" ? SilentSeconds : SilentLoadingSeconds;

    /// <summary>What still fits of <paramref name="pending"/>, with its seconds shortened by the same share. Each start also spends
    /// <paramref name="loadSeconds"/>. Without room, the optional ones go first and then the last ones.</summary>
    internal static IReadOnlyList<MeasureRun> Fit(IReadOnlyList<MeasureRun> pending, double secondsLeft, double loadSeconds)
    {
        List<MeasureRun> runs = [.. pending];
        while (runs.Count > 0)
        {
            double share = Math.Min(1, (secondsLeft - loadSeconds * runs.Count) / runs.Sum(run => run.Seconds));
            bool isTight = share < 0.6 && runs.Any(run => run.IsOptional);
            if (!isTight && runs.All(run => run.Seconds * share >= FewestSeconds)) return [.. runs.Select(run => run with { Seconds = run.Seconds * share })];
            int optional = runs.FindIndex(run => run.IsOptional);
            runs.RemoveAt(optional >= 0 ? optional : runs.Count - 1);
        }
        return runs;
    }
}
