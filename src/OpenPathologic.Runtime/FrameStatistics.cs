namespace OpenPathologic.Runtime;

/// <summary>What a series of frame times says: a mean would hide the jerks. All of them are in milliseconds.</summary>
/// <param name="FrameCount">How many there were.</param>
/// <param name="Median">Half of them were shorter.</param>
/// <param name="Percentile99">The slowest hundredth begins here.</param>
/// <param name="Worst">The longest one.</param>
/// <param name="SlowCount">The frames longer than <see cref="SlowMilliseconds"/>.</param>
public sealed record FrameStatistics(int FrameCount, double Median, double Percentile99, double Worst, int SlowCount)
{
    /// <summary>A frame of 30 per second, with a little room for the clock.</summary>
    public const double SlowMilliseconds = 33.4;

    /// <summary>The statistics of some frames in any order; all zeros without frames.</summary>
    public static FrameStatistics Of(IEnumerable<double> milliseconds)
    {
        double[] sorted = [.. milliseconds.Order()];
        return sorted.Length == 0 ? new(0, 0, 0, 0, 0) : new(sorted.Length, At(sorted, 0.5), At(sorted, 0.99), sorted[^1], sorted.Count(each => each > SlowMilliseconds));
    }

    private static double At(double[] sorted, double part) => sorted[(int)((sorted.Length - 1) * part)];
}
