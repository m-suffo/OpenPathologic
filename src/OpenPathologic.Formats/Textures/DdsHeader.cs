using System.Buffers.Binary;
using System.Text;

namespace OpenPathologic.Formats.Textures;

/// <summary>Validated metadata for a legacy 2D DDS or complete cubemap.
/// Preserves the original bytes without decoding pixels.</summary>
/// <param name="Width">Top-level width in pixels.</param>
/// <param name="Height">Top-level height in pixels.</param>
/// <param name="MipLevelCount">Stored mip levels per face, at least 1.</param>
/// <param name="FourCC">Compressed format code, or null for the raw RGB layouts.</param>
/// <param name="RequiredSize">Header plus every stored level of every face, in bytes.</param>
/// <param name="TrailingSize">Size in bytes of the data after <paramref name="RequiredSize"/>.</param>
public sealed record DdsInfo(uint Width, uint Height, uint MipLevelCount, string? FourCC,
    long RequiredSize, long TrailingSize)
{
    /// <summary>DXT1, DXT3, DXT5, BGRX8, BGR8 or BGRA8.</summary>
    public required string PixelFormat { get; init; }

    /// <summary>1 for a 2D texture, 6 for a cubemap.</summary>
    public int FaceCount { get; init; } = 1;

    /// <summary>Size in bytes of the first level of one face.</summary>
    public required long TopLevelSize { get; init; }

    /// <summary>True when more than one level is stored but the chain stops before 1x1.</summary>
    public bool HasPartialMipChain => MipLevelCount > 1 &&
        MipLevelCount < System.Numerics.BitOperations.Log2(Math.Max(Width, Height)) + 1;
}

/// <summary>Validates the 128-byte legacy DDS header. Pure: no I/O, no state.</summary>
public static class DdsHeader
{
    /// <summary>Magic plus DDS_HEADER, in bytes.</summary>
    public const int HeaderSize = 128;
    private const uint MipMapCountFlag = 0x20000;
    private const uint MaxDimension = 16384;
    // DDSCAPS2_CUBEMAP and all six face bits.
    private const uint CompleteCubemap = 0xfe00;

    private static uint U32(ReadOnlySpan<byte> bytes, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(offset, 4));

    /// <summary>Validates a DDS header and the payload size it implies.</summary>
    /// <param name="bytes">At least the first <see cref="HeaderSize"/> bytes of the DDS data.</param>
    /// <param name="fileLength">Total length of the DDS data in bytes.</param>
    /// <remarks>Exceptions leave <see cref="PathologicDataException.Offset"/> and
    /// <see cref="PathologicDataException.ResourcePath"/> unset: only the caller knows where the
    /// DDS data starts inside its file.</remarks>
    /// <exception cref="MalformedDataException">The header or payload is truncated or inconsistent.</exception>
    /// <exception cref="UnsupportedFormatException">A valid DDS variant that is not handled yet.</exception>
    public static DdsInfo Inspect(ReadOnlySpan<byte> bytes, long fileLength)
    {
        if (bytes.Length < HeaderSize || fileLength < HeaderSize || !bytes[..4].SequenceEqual("DDS "u8))
            throw new MalformedDataException("Missing or truncated DDS header.");
        if (U32(bytes, 4) != 124 || U32(bytes, 76) != 32)
            throw new MalformedDataException("Invalid DDS structure sizes.");
        uint flags = U32(bytes, 8), height = U32(bytes, 12), width = U32(bytes, 16);
        if (width == 0 || height == 0)
            throw new MalformedDataException("Invalid DDS dimensions.");
        if (width > MaxDimension || height > MaxDimension)
            throw new UnsupportedFormatException("DDS dimensions above 16384 are unsupported.");
        if ((flags & 0x800000) != 0 || U32(bytes, 24) > 1)
            throw new UnsupportedFormatException("Volume DDS is unsupported.");
        int faceCount = U32(bytes, 112) switch
        {
            0 => 1,
            CompleteCubemap when width == height => 6,
            CompleteCubemap => throw new MalformedDataException("Cubemap faces are not square."),
            _ => throw new UnsupportedFormatException("Expected a 2D texture or complete cubemap.")
        };
        uint pixelFlags = U32(bytes, 80);
        string? fourCC = null;
        string pixelFormat;
        int blockSize = 0, pixelSize = 0;
        if ((pixelFlags & 4) != 0)
        {
            fourCC = Encoding.ASCII.GetString(bytes.Slice(84, 4));
            blockSize = fourCC switch
            {
                "DXT1" => 8,
                "DXT3" or "DXT5" => 16,
                // Untrusted bytes reach console diagnostics; show nonprintable codes as hex.
                _ => throw new UnsupportedFormatException("Unsupported DDS FourCC: " +
                    (bytes.Slice(84, 4).ContainsAnyExceptInRange((byte)0x20, (byte)0x7e) ? $"0x{U32(bytes, 84):X8}" : fourCC) + ".")
            };
            pixelFormat = fourCC;
        }
        else
        {
            if (U32(bytes, 84) != 0 || U32(bytes, 92) != 0xff0000 ||
                U32(bytes, 96) != 0xff00 || U32(bytes, 100) != 0xff)
                throw new UnsupportedFormatException("Unsupported DDS RGB masks.");
            (pixelFormat, pixelSize) = (pixelFlags, U32(bytes, 88), U32(bytes, 104)) switch
            {
                (0x40, 32, 0) => ("BGRX8", 4),
                (0x40, 24, 0) => ("BGR8", 3),
                (0x41, 32, 0xff000000) => ("BGRA8", 4),
                _ => throw new UnsupportedFormatException("Unsupported DDS RGB layout.")
            };
            if ((flags & 8) != 0 && U32(bytes, 20) != width * pixelSize)
                throw new UnsupportedFormatException("Only tightly packed DDS rows are supported.");
        }
        uint mipLevelCount = (flags & MipMapCountFlag) != 0 ? Math.Max(1u, U32(bytes, 28)) : 1;
        uint maxMipLevelCount = 1, dimension = Math.Max(width, height);
        while (dimension > 1) { dimension /= 2; maxMipLevelCount++; }
        if (mipLevelCount > maxMipLevelCount) throw new MalformedDataException("Invalid DDS mip count.");
        long faceSize = 0, topLevelSize = 0;
        uint levelWidth = width, levelHeight = height;
        for (uint level = 0; level < mipLevelCount; level++)
        {
            faceSize += pixelSize == 0
                ? (long)((levelWidth + 3) / 4) * ((levelHeight + 3) / 4) * blockSize
                : (long)levelWidth * levelHeight * pixelSize;
            if (level == 0) topLevelSize = faceSize;
            levelWidth = Math.Max(1u, levelWidth / 2); levelHeight = Math.Max(1u, levelHeight / 2);
        }
        long requiredSize = HeaderSize + faceCount * faceSize;
        if (fileLength < requiredSize) throw new MalformedDataException("Truncated DDS payload.");
        return new DdsInfo(width, height, mipLevelCount, fourCC, requiredSize, fileLength - requiredSize)
        {
            PixelFormat = pixelFormat,
            FaceCount = faceCount,
            TopLevelSize = topLevelSize
        };
    }
}
