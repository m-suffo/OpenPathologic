namespace OpenPathologic.Godot;

/// <summary>Whose voice sounds when in <c>intro.ogg</c>, and the lips each of the three moves meanwhile. All of it is ours: the clips of
/// this scene only turn the heads. The lips are a stretch of a line the same character says in the game, so they do not match the words.</summary>
internal static class IntroTalk
{
    // Hypothesis: seconds measured on the sound, each phrase given to the voice closest to the recorded lines of the three.
    // Nobody has checked them by ear.
    private static readonly Voice Bachelor = new("mono_danko22.mms", 2.9, 5.9,
    [
        (1.3, 3.9), (4.2, 6), (39.7, 41.2), (42.1, 43.1), (44.1, 46.7), (47.2, 47.8), (48, 49), (49.6, 50.7), (70.6, 72.3), (72.7, 73.8),
        (74.7, 76.4), (76.6, 77.6), (79.6, 80.5), (80.8, 88), (120.7, 121.6), (122, 124.2), (124.8, 125.8), (143.3, 144.5), (145.2, 146),
        (146.6, 148.1), (148.8, 150.7), (175.1, 175.7), (176.2, 177.3), (177.7, 179.4), (179.9, 181)
    ]);

    private static readonly Voice Haruspex = new("mono_burah8.mms", 0.1, 2.7,
    [
        (18.3, 18.9), (19.6, 21.8), (22.6, 24.5), (25.2, 28.6), (78.2, 79.4), (88.1, 97.4), (97.8, 100.5), (100.9, 102.4), (102.8, 103.7),
        (126.3, 130.9), (151.2, 152.3), (153.7, 154.7), (155.6, 157.7), (158.6, 160.2), (160.7, 163.4), (182.5, 183.5), (183.7, 185.2)
    ]);

    private static readonly Voice Klara = new("mono_klara20.mms", 2.1, 6.4,
    [
        (6, 7), (7.3, 8.2), (8.7, 16.5), (16.7, 18.1), (28.7, 31), (31.4, 33), (33.9, 36.4), (36.9, 39.5), (51.2, 53.1), (54, 56.4),
        (56.7, 60.4), (61.2, 66.1), (66.7, 68.9), (69.2, 70.2), (103.8, 108.6), (109.3, 111.7), (112.3, 113.7), (114.2, 117.2),
        (117.7, 118.6), (131, 133.8), (134.6, 137.1), (137.5, 138.7), (139, 140.1), (140.9, 142.9), (164, 166.4), (167.4, 168.7),
        (168.9, 172.8), (173.5, 174.7), (181.2, 182.5)
    ]);

    /// <summary>The three, in the order in which the hall holds them.</summary>
    internal static IReadOnlyList<Voice> Voices { get; } = [Bachelor, Haruspex, Klara];

    /// <summary>The line whose lips a character borrows, the part of it without silences, and when the character speaks, in seconds.</summary>
    internal sealed record Voice(string Line, double Begin, double End, IReadOnlyList<(double Start, double End)> Phrases)
    {
        /// <summary>The second of the line to show at a time of the talk, and how long ago the phrase began or how soon it ends, whichever
        /// is less. Null while the character is silent.</summary>
        internal (double Seconds, double Edge)? At(double seconds)
        {
            foreach ((double start, double end) in Phrases)
                if (seconds >= start && seconds < end)
                    return (Begin + seconds % (End - Begin), Math.Min(seconds - start, end - seconds));
            return null;
        }
    }
}
