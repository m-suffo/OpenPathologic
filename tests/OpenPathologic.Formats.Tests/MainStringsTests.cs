using System.Text;
using OpenPathologic.Formats.Strings;
using static OpenPathologic.Formats.Tests.TestRunner;

namespace OpenPathologic.Formats.Tests;

internal static class MainStringsTests
{
    internal static void Run(TestRunner runner)
    {
        runner.Test("main.dat lengths count UTF-16 units including surrogate pairs", () =>
        {
            string text = new string('x', 126) + "\U0001F600";
            var entries = MainStringsReader.Parse([2, 0, 0, 0, 1, 0, 0, 0, 0, 2, 0, 0, 0, 128, 1, .. Encoding.Unicode.GetBytes(text)]);
            Check(entries.Count == 2 && entries[1] == "" && entries[2] == text);
        });
        runner.Test("main.dat rejects malformed lengths, invalid text, duplicates and trailing data", () =>
        {
            byte[] header = [1, 0, 0, 0, 5, 0, 0, 0];
            foreach (byte[] tail in new byte[][] { [], [128], [255, 255, 255, 255, 8], [255, 255, 255, 255, 7], [1, 0], [1, 0, 216], [0, 1] })
                Throws<MalformedDataException>(() => MainStringsReader.Parse([.. header, .. tail]));
            Throws<MalformedDataException>(() => MainStringsReader.Parse([2, 0, 0, 0, .. new byte[10]]));
            Throws<MalformedDataException>(() => MainStringsReader.Parse([255, 255, 255, 255]));
            Throws<UnsupportedFormatException>(() => MainStringsReader.Parse([161, 134, 1, 0, .. new byte[500005]]));
        });
    }
}
