using System.Buffers.Binary;

namespace OpenPathologic.Formats.Fonts;

/// <summary>One letter of a <see cref="BitmapFont"/>.</summary>
/// <param name="CodePoint">UTF-16 code unit.</param>
/// <param name="Width">Width of its picture in pixels. Zero for the space.</param>
/// <param name="Left">Pixels from the pen to the left edge of the picture.</param>
/// <param name="Bottom">Row of the lowest line of the picture, downwards from the baseline: -1 stands on it.</param>
/// <param name="Advance">Pixels the pen moves.</param>
/// <param name="Coverage">One byte per pixel, top row first, <see cref="BitmapFont.CellHeight"/> rows.</param>
public sealed record BitmapGlyph(char CodePoint, int Width, int Left, int Bottom, int Advance, ReadOnlyMemory<byte> Coverage);

/// <summary>A pair of letters that stand closer or further apart than their advances say.</summary>
public readonly record struct KerningPair(char First, char Second, int Offset);

/// <summary>A font file of <c>Fonts.vfs</c> (<c>.ft</c>): one size of one face, every letter as a grey picture.</summary>
/// <param name="LineHeight">Pixels from one line to the next.</param>
/// <param name="CellHeight">Rows of every picture.</param>
/// <param name="Glyphs">In stored order.</param>
/// <param name="Kerning">In stored order.</param>
public sealed record BitmapFont(int LineHeight, int CellHeight, IReadOnlyList<BitmapGlyph> Glyphs, IReadOnlyList<KerningPair> Kerning)
{
    /// <summary>Largest file accepted. The largest observed one is 307 KB.</summary>
    public const int MaxSize = 4 * 1024 * 1024;

    private const int HeaderSize = 12, GlyphSize = 18, PairSize = 8, MaxPixels = 512;

    /// <summary>Parses a whole file. Throws <see cref="MalformedDataException"/> for truncated or inconsistent data and
    /// <see cref="UnsupportedFormatException"/> for sizes far from the observed ones.</summary>
    public static BitmapFont Parse(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > MaxSize) throw new UnsupportedFormatException("Font is too large.");
        if (bytes.Length < HeaderSize) throw new MalformedDataException("Truncated font header.");
        int lineHeight = Pixels(bytes), cellHeight = Pixels(bytes[4..]);
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(bytes[8..]);
        if (count > (bytes.Length - HeaderSize) / GlyphSize) throw new MalformedDataException("Truncated font letters.");
        ReadOnlySpan<byte> table = bytes.Slice(HeaderSize, (int)count * GlyphSize), rest = bytes[(HeaderSize + table.Length)..];

        if (rest.Length < 4) throw new MalformedDataException("Truncated font pairs.");
        uint pairCount = BinaryPrimitives.ReadUInt32LittleEndian(rest);
        rest = rest[4..];
        if (pairCount > rest.Length / PairSize) throw new MalformedDataException("Truncated font pairs.");
        var pairs = new KerningPair[pairCount];
        for (int i = 0; i < pairs.Length; i++, rest = rest[PairSize..])
            pairs[i] = new KerningPair((char)BinaryPrimitives.ReadUInt16LittleEndian(rest), (char)BinaryPrimitives.ReadUInt16LittleEndian(rest[2..]),
                Offset(rest[4..]));

        var glyphs = new BitmapGlyph[count];
        var seen = new HashSet<char>();
        for (int i = 0; i < glyphs.Length; i++)
        {
            ReadOnlySpan<byte> entry = table.Slice(i * GlyphSize, GlyphSize);
            var code = (char)BinaryPrimitives.ReadUInt16LittleEndian(entry);
            if (!seen.Add(code)) throw new MalformedDataException("Repeated font letter.");
            int width = Pixels(entry[2..]), size = width * cellHeight;
            if (size > rest.Length) throw new MalformedDataException("Truncated font pictures.");
            // Stored from the bottom row up.
            var coverage = new byte[size];
            for (int row = 0; row < cellHeight; row++) rest.Slice(row * width, width).CopyTo(coverage.AsSpan((cellHeight - 1 - row) * width));
            rest = rest[size..];
            glyphs[i] = new BitmapGlyph(code, width, Offset(entry[6..]), Offset(entry[10..]), Pixels(entry[14..]), coverage);
        }
        if (!rest.IsEmpty) throw new MalformedDataException("Unexpected bytes after the font.");
        return new BitmapFont(lineHeight, cellHeight, Array.AsReadOnly(glyphs), Array.AsReadOnly(pairs));
    }

    private static int Pixels(ReadOnlySpan<byte> bytes)
    {
        uint value = BinaryPrimitives.ReadUInt32LittleEndian(bytes);
        return value <= MaxPixels ? (int)value : throw new UnsupportedFormatException("Font measure is too large.");
    }

    private static int Offset(ReadOnlySpan<byte> bytes)
    {
        int value = BinaryPrimitives.ReadInt32LittleEndian(bytes);
        return value is >= -MaxPixels and <= MaxPixels ? value : throw new UnsupportedFormatException("Font measure is too large.");
    }
}
