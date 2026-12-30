using System.Buffers.Binary;
using System.Numerics;

namespace OpenPathologic.Formats.Textures;

/// <summary>The compressed layouts of the textures of the game.</summary>
public enum BlockFormat
{
    /// <summary>8 bytes per block, opaque: transparent texels are not written.</summary>
    Dxt1,
    /// <summary>16 bytes per block, 16 steps of alpha.</summary>
    Dxt3,
    /// <summary>16 bytes per block, 8 alphas between two of the block.</summary>
    Dxt5
}

/// <summary>Compresses RGBA pixels into DXT blocks: for the smaller levels most textures of the game lack. Pure: no I/O, no state.</summary>
public static class BlockCompressor
{
    private const int BlockTexels = 16;
    // Sum of the squared differences of a block that is good enough: about two steps per texel.
    private const float SmallError = 16 * 4;

    /// <summary>Bytes of a level, whose blocks cover four pixels a side even when it is smaller.</summary>
    public static int SizeOf(int width, int height, BlockFormat format) => (width + 3) / 4 * ((height + 3) / 4) * BlockSize(format);

    /// <summary>Compresses one level of 8-bit RGBA into <paramref name="output"/>, which has exactly <see cref="SizeOf"/> bytes.</summary>
    public static void Compress(ReadOnlySpan<byte> rgba, int width, int height, BlockFormat format, Span<byte> output)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        ArgumentOutOfRangeException.ThrowIfNotEqual(rgba.Length, width * height * 4);
        ArgumentOutOfRangeException.ThrowIfNotEqual(output.Length, SizeOf(width, height, format));
        Span<Vector3> colors = stackalloc Vector3[BlockTexels];
        Span<byte> alphas = stackalloc byte[BlockTexels];
        for (int top = 0; top < height; top += 4)
        {
            for (int left = 0; left < width; left += 4)
            {
                for (int i = 0; i < BlockTexels; i++)
                {
                    // Past the edge the last pixel repeats.
                    int at = (Math.Min(top + i / 4, height - 1) * width + Math.Min(left + i % 4, width - 1)) * 4;
                    colors[i] = new Vector3(rgba[at], rgba[at + 1], rgba[at + 2]);
                    alphas[i] = rgba[at + 3];
                }
                if (format == BlockFormat.Dxt3) WriteSteps(alphas, output);
                else if (format == BlockFormat.Dxt5) WriteRange(alphas, output);
                if (format != BlockFormat.Dxt1) output = output[8..];
                WriteColors(colors, output);
                output = output[8..];
            }
        }
    }

    private static int BlockSize(BlockFormat format) => format switch
    {
        BlockFormat.Dxt1 => 8,
        BlockFormat.Dxt3 or BlockFormat.Dxt5 => 16,
        _ => throw new ArgumentOutOfRangeException(nameof(format))
    };

    private static void WriteSteps(ReadOnlySpan<byte> alphas, Span<byte> output)
    {
        ulong bits = 0;
        for (int i = 0; i < BlockTexels; i++) bits |= (ulong)((alphas[i] * 15 + 127) / 255) << (4 * i);
        BinaryPrimitives.WriteUInt64LittleEndian(output, bits);
    }

    private static void WriteRange(ReadOnlySpan<byte> alphas, Span<byte> output)
    {
        byte low = byte.MaxValue, high = 0;
        foreach (byte alpha in alphas) (low, high) = (Math.Min(low, alpha), Math.Max(high, alpha));
        ulong bits = high | (ulong)low << 8;
        if (high > low)
        {
            for (int i = 0; i < BlockTexels; i++)
            {
                // Sevenths down from the highest. Code 0 is the highest, 1 the lowest and 2 to 7 the steps between.
                int step = ((high - alphas[i]) * 14 + (high - low)) / (2 * (high - low));
                bits |= (step == 0 ? 0UL : step == 7 ? 1UL : (ulong)step + 1) << (16 + 3 * i);
            }
        }
        BinaryPrimitives.WriteUInt64LittleEndian(output, bits);
    }

    private static void WriteColors(ReadOnlySpan<Vector3> colors, Span<byte> output)
    {
        if (colors.IndexOfAnyExcept(colors[0]) < 0)
        {
            // One color: both ends are it, and every texel takes the first.
            uint both = Pack(colors[0]);
            BinaryPrimitives.WriteUInt64LittleEndian(output, both << 16 | both);
            return;
        }
        (Vector3 from, Vector3 to) = Ends(colors);
        (ushort high, ushort low, uint codes, float error) = Fit(colors, from, to);
        if (error > SmallError && Solve(colors, codes) is { } ends)
        {
            var next = Fit(colors, ends.From, ends.To);
            if (next.Error < error) (high, low, codes, _) = next;
        }
        BinaryPrimitives.WriteUInt16LittleEndian(output, high);
        BinaryPrimitives.WriteUInt16LittleEndian(output[2..], low);
        BinaryPrimitives.WriteUInt32LittleEndian(output[4..], codes);
    }

    // The two ends of the colors along the line they spread the most.
    private static (Vector3 From, Vector3 To) Ends(ReadOnlySpan<Vector3> colors)
    {
        Vector3 mean = Vector3.Zero;
        foreach (Vector3 color in colors) mean += color;
        mean /= BlockTexels;
        Vector3 red = Vector3.Zero, green = Vector3.Zero, blue = Vector3.Zero;
        foreach (Vector3 color in colors)
        {
            Vector3 away = color - mean;
            red += away * away.X;
            green += away * away.Y;
            blue += away * away.Z;
        }
        // From the longest row, never at a right angle to the answer.
        Vector3 axis = red.LengthSquared() > green.LengthSquared() ? red : green;
        if (blue.LengthSquared() > axis.LengthSquared()) axis = blue;
        for (int i = 0; i < 4 && axis != Vector3.Zero; i++)
            axis = Vector3.Normalize(new Vector3(Vector3.Dot(red, axis), Vector3.Dot(green, axis), Vector3.Dot(blue, axis)));
        if (!float.IsFinite(axis.LengthSquared())) axis = Vector3.Zero;
        float least = 0, most = 0;
        foreach (Vector3 color in colors)
        {
            float along = Vector3.Dot(color - mean, axis);
            (least, most) = (Math.Min(least, along), Math.Max(most, along));
        }
        return (mean + axis * most, mean + axis * least);
    }

    // The nearest of the four colors for each texel. The larger end goes first: the other order means three colors and black in DXT1.
    private static (ushort High, ushort Low, uint Codes, float Error) Fit(ReadOnlySpan<Vector3> colors, Vector3 from, Vector3 to)
    {
        ushort high = Pack(from), low = Pack(to);
        if (high < low) (high, low) = (low, high);
        Vector3 first = Unpack(high), along = Unpack(low) - first;
        // The four colors are thirds of a line: the nearest is where the texel falls on it.
        Vector3 thirds = high == low ? Vector3.Zero : along * (3 / along.LengthSquared());
        uint codes = 0;
        float error = 0;
        for (int i = 0; i < colors.Length; i++)
        {
            Vector3 away = colors[i] - first;
            int third = (int)(Math.Clamp(Vector3.Dot(away, thirds), 0, 3) + 0.5f);
            // Codes in the order of the line: 0, 2, 3, 1.
            codes |= (0b01_11_10_00u >> (2 * third) & 3) << (2 * i);
            error += (away - along * (third / 3f)).LengthSquared();
        }
        return (high, low, codes, error);
    }

    // The ends that suit these codes best, by least squares. Null when every texel has the same code.
    private static (Vector3 From, Vector3 To)? Solve(ReadOnlySpan<Vector3> colors, uint codes)
    {
        ReadOnlySpan<float> shares = [1, 0, 2 / 3f, 1 / 3f];
        float aa = 0, ab = 0, bb = 0;
        Vector3 ax = Vector3.Zero, bx = Vector3.Zero;
        for (int i = 0; i < BlockTexels; i++)
        {
            float a = shares[(int)(codes >> (2 * i) & 3)], b = 1 - a;
            aa += a * a;
            ab += a * b;
            bb += b * b;
            ax += colors[i] * a;
            bx += colors[i] * b;
        }
        float determinant = aa * bb - ab * ab;
        if (determinant < 0.01f) return null;
        return ((ax * bb - bx * ab) / determinant, (bx * aa - ax * ab) / determinant);
    }

    private static ushort Pack(Vector3 color)
    {
        Vector3 parts = Vector3.Clamp(color, Vector3.Zero, new Vector3(255)) * new Vector3(31, 63, 31) / 255 + new Vector3(0.5f);
        return (ushort)((int)parts.X << 11 | (int)parts.Y << 5 | (int)parts.Z);
    }

    private static Vector3 Unpack(ushort color)
    {
        int red = color >> 11, green = color >> 5 & 63, blue = color & 31;
        return new Vector3(red << 3 | red >> 2, green << 2 | green >> 4, blue << 3 | blue >> 2);
    }
}
