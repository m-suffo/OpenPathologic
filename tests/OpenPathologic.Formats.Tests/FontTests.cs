using OpenPathologic.Formats.Fonts;
using static OpenPathologic.Formats.Tests.TestRunner;

namespace OpenPathologic.Formats.Tests;

internal static class FontTests
{
    internal static void Run(TestRunner runner)
    {
        runner.Test("font: measures, pairs and pictures stored from the bottom up", () =>
        {
            BitmapFont font = BitmapFont.Parse(Font());
            Check(font is { LineHeight: 5, CellHeight: 2, Glyphs.Count: 2 });
            Check(font.Glyphs[0] is { CodePoint: 'A', Width: 2, Left: -1, Bottom: 3, Advance: 4 });
            Check(font.Glyphs[0].Coverage.Span.SequenceEqual(new byte[] { 3, 4, 1, 2 }));
            Check(font.Glyphs[1] is { CodePoint: ' ', Width: 0, Advance: 6, Coverage.Length: 0 });
            Check(font.Kerning.Single() == new KerningPair('A', ' ', -2));
        });
        runner.Test("font: truncation, trailing bytes, repeated letters and measures out of range", () =>
        {
            byte[] data = Font();
            for (int length = 0; length < data.Length; length++)
            {
                byte[] cut = data[..length];
                Throws<MalformedDataException>(() => BitmapFont.Parse(cut));
            }
            Throws<MalformedDataException>(() => BitmapFont.Parse([.. data, 0]));
            Throws<MalformedDataException>(() => BitmapFont.Parse(Font(second: 'A')));
            Throws<UnsupportedFormatException>(() => BitmapFont.Parse(Font(advance: 100000)));
        });
    }

    private static byte[] Font(char second = ' ', int advance = 4)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(5); writer.Write(2); writer.Write(2);
        writer.Write((ushort)'A'); writer.Write(2); writer.Write(-1); writer.Write(3); writer.Write(advance);
        writer.Write((ushort)second); writer.Write(0); writer.Write(0); writer.Write(-1); writer.Write(6);
        writer.Write(1); writer.Write((ushort)'A'); writer.Write((ushort)' '); writer.Write(-2);
        writer.Write(new byte[] { 1, 2, 3, 4 });
        return stream.ToArray();
    }
}
