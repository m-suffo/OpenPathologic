using System.Buffers.Binary;
using System.IO.Compression;

namespace OpenPathologic.Formats.Meshes;

public static partial class StaticMeshParser
{
    /// <summary>Most bytes of inflated data accepted per compressed byte. The observed maximum
    /// is about 25.6.</summary>
    public const int MaxCompressionRatio = 64;

    private const int StreamOffset = 4;
    // Two header bytes, an empty final deflate block and the Adler-32 checksum.
    private const int MinStreamSize = 8;
    private const int AdlerModulus = 65521;

    // RFC 1950 header: deflate with a 32 KiB window, a valid check value and no preset
    // dictionary.
    private static bool IsZlibHeader(ReadOnlySpan<byte> bytes) =>
        bytes.Length >= StreamOffset + 2 && bytes[StreamOffset] == 0x78 &&
        (bytes[StreamOffset + 1] & 0x20) == 0 && ((0x78 << 8) | bytes[StreamOffset + 1]) % 31 == 0;

    private static string UnrecognizedFamilyMessage(in Reader reader) => reader.IsInflated
        ? "Unrecognized compressed mesh family."
        : "Unrecognized nonzero-leading-word mesh family.";

    // The stream length at +0 is followed by the zlib stream. Its content is parsed once,
    // as an ordinary mesh; nested compression is not evidenced.
    private static StaticMesh ReadCompressed(ReadOnlySpan<byte> bytes, Reader reader, uint streamSize)
    {
        byte[] inflated = InflateStream(bytes, reader, streamSize);
        StaticMesh mesh = ParseData(inflated, reader.ForInflated(inflated, StreamOffset));
        CheckStreamEnd(bytes.Length, reader, streamSize);
        return mesh;
    }

    private static byte[] InflateStream(ReadOnlySpan<byte> bytes, Reader reader, uint streamSize)
    {
        if (reader.IsInflated)
            throw reader.Unsupported("Nested compressed meshes are not supported.", 0);
        if (streamSize < MinStreamSize || streamSize > (uint)(bytes.Length - StreamOffset))
            throw reader.Malformed("Compressed stream length is inconsistent with the mesh size.", 0);
        return Inflate(bytes[StreamOffset..(StreamOffset + (int)streamSize)], reader);
    }

    // Checked only after the content parses, so an unrecognized payload stays unsupported.
    private static void CheckStreamEnd(int meshSize, Reader reader, uint streamSize)
    {
        int streamEnd = StreamOffset + (int)streamSize;
        if (streamEnd != meshSize)
            throw reader.Malformed("Unexpected bytes follow the compressed stream.", streamEnd);
    }

    private static byte[] Inflate(ReadOnlySpan<byte> stream, Reader reader)
    {
        long outputLimit = Math.Min(MaxSize, (long)stream.Length * MaxCompressionRatio);
        using var input = new MemoryStream(stream.ToArray(), writable: false);
        using var zlib = new ZLibStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        byte[] buffer = new byte[81920];
        try
        {
            int readSize;
            while ((readSize = zlib.Read(buffer)) > 0)
            {
                if (output.Length + readSize > outputLimit)
                    throw reader.Unsupported("Compressed mesh inflates beyond the size or ratio limit.", StreamOffset);
                output.Write(buffer, 0, readSize);
            }
        }
        catch (InvalidDataException)
        {
            throw reader.Malformed("Compressed mesh stream is corrupt.", StreamOffset);
        }
        byte[] inflated = output.ToArray();
        // ZLibStream ignores input after the end of the deflate data and returns a short result
        // for truncated input, so the checksum must be the stream's last four bytes.
        int checksumOffset = stream.Length - 4;
        if (BinaryPrimitives.ReadUInt32BigEndian(stream[checksumOffset..]) != Adler32(inflated))
            throw reader.Malformed("Compressed mesh stream does not end at its stored length.",
                StreamOffset + checksumOffset);
        return inflated;
    }

    // RFC 1950 section 8.2. Both sums stay below the modulus, so nothing overflows.
    private static uint Adler32(ReadOnlySpan<byte> data)
    {
        uint low = 1, high = 0;
        foreach (byte value in data)
        {
            low = (low + value) % AdlerModulus;
            high = (high + low) % AdlerModulus;
        }
        return (high << 16) | low;
    }
}
