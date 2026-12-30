namespace OpenPathologic.Runtime;

/// <summary>A seeded random source that remembers each draw, so a save can replay them and a loaded game continues the same
/// sequence. A draw is recorded as its exclusive bound, or zero for <see cref="NextDouble"/>. Not thread-safe.</summary>
internal sealed class RecordedRandom(int seed)
{
    private int _seed = seed;
    private readonly List<int> _draws = [];
    private Random _random = new(seed);

    /// <summary>The bound of every draw so far (zero for a real number).</summary>
    internal IReadOnlyList<int> Draws => _draws;

    internal int Next(int bound)
    {
        _draws.Add(bound);
        return _random.Next(bound);
    }

    internal double NextDouble()
    {
        _draws.Add(0);
        return _random.NextDouble();
    }

    /// <summary>Starts again from another seed, with no draw made.</summary>
    internal void Reseed(int other)
    {
        _seed = other;
        Replay([]);
    }

    /// <summary>Starts again from the seed and makes the saved draws, so the next one is the one the saved game would make.</summary>
    internal void Replay(IReadOnlyList<int> draws)
    {
        _random = new Random(_seed);
        _draws.Clear();
        foreach (int bound in draws)
        {
            if (bound == 0) _random.NextDouble();
            else _random.Next(bound);
            _draws.Add(bound);
        }
    }
}
