namespace OpenPathologic.Runtime;

/// <summary>Time to spend preparing the town during an indoor frame.</summary>
public static class TownPreparationBudget
{
    /// <summary>The town preparation budget at 50 frames per second and above.</summary>
    public const double MinimumMilliseconds = 2;

    /// <summary>Two milliseconds up to a frame of 20, and three tenths of what a slower one takes beyond that, up to 12. Frames that slow wait
    /// for the graphics card: the processor has time to spare, and without it most of the town is left for the loading picture.</summary>
    public static double Milliseconds(double frameSeconds) =>
        double.IsFinite(frameSeconds)
            ? Math.Clamp(MinimumMilliseconds + (frameSeconds * 1000 - 20) * 0.3, MinimumMilliseconds, 12)
            : MinimumMilliseconds;
}
