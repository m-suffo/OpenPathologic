using System.Buffers.Binary;
using OpenPathologic.Formats.Textures;
using static OpenPathologic.Formats.Tests.TestRunner;

namespace OpenPathologic.Formats.Tests;

/// <summary>Tests for Formats/Textures: DdsHeader, using synthetic headers, and BlockCompressor, using synthetic pixels.</summary>
internal static class TextureTests
{
    public static void Run(TestRunner runner)
    {
        // Synthetic DDS headers: no original texture bytes.
        byte[] Dds(uint width, uint height, uint mipLevelCount, string fourCC, uint caps2 = 0)
        {
            byte[] bytes = new byte[128];
            void Put(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset, 4), value);
            "DDS "u8.CopyTo(bytes); Put(4, 124); Put(8, mipLevelCount > 1 ? 0xa1007u : 0x81007u);
            Put(12, height); Put(16, width); Put(28, mipLevelCount); Put(76, 32); Put(80, 4);
            System.Text.Encoding.ASCII.GetBytes(fourCC).CopyTo(bytes, 84); Put(112, caps2);
            return bytes;
        }
        T RejectDds<T>(byte[] header, long length) where T : PathologicDataException =>
            Throws<T>(() => DdsHeader.Inspect(header, length));
        runner.Test("DDS DXT1 single block", () => Check(DdsHeader.Inspect(Dds(4, 4, 1, "DXT1"), 136).RequiredSize == 136));
        runner.Test("DDS DXT5 odd dimensions and mipmaps", () => Check(DdsHeader.Inspect(Dds(7, 5, 3, "DXT5"), 224).RequiredSize == 224));
        runner.Test("DDS DXT3 trailing bytes", () => Check(DdsHeader.Inspect(Dds(4, 4, 0, "DXT3"), 145).TrailingSize == 1));
        runner.Test("DDS truncated payload", () => RejectDds<MalformedDataException>(Dds(4, 4, 1, "DXT5"), 143));
        runner.Test("DDS invalid dimensions", () => RejectDds<MalformedDataException>(Dds(0, 4, 1, "DXT1"), 136));
        runner.Test("DDS ignores an unflagged mip count", () =>
        {
            byte[] header = Dds(4, 4, 3, "DXT1");
            header[10] &= 0xfd;
            DdsInfo info = DdsHeader.Inspect(header, 144);
            Check(info.MipLevelCount == 1 && info.RequiredSize == 136 && info.TrailingSize == 8);
        });
        runner.Test("DDS invalid mip count", () => RejectDds<MalformedDataException>(Dds(4, 4, 4, "DXT1"), 160));
        runner.Test("DDS unsupported DX10", () => RejectDds<UnsupportedFormatException>(Dds(4, 4, 1, "DX10"), 160));
        runner.Test("DDS incomplete cubemap", () => RejectDds<UnsupportedFormatException>(Dds(4, 4, 1, "DXT1", 0x200), 200));
        runner.Test("DDS bad magic", () => RejectDds<MalformedDataException>(new byte[128], 128));
        runner.Test("DDS unsupported FourCC is not echoed with control characters", () =>
            Check(RejectDds<UnsupportedFormatException>(Dds(4, 4, 1, "\u001b[2J"), 136).Message ==
                "Unsupported DDS FourCC: 0x4A325B1B."));
        runner.Test("DDS dimensions above the cap are unsupported", () =>
            RejectDds<UnsupportedFormatException>(Dds(16385, 4, 1, "DXT1"), 1 << 20));
        runner.Test("DDS volume is unsupported", () =>
        {
            byte[] header = Dds(4, 4, 1, "DXT1");
            header[10] |= 0x80;
            RejectDds<UnsupportedFormatException>(header, 136);
        });
        runner.Test("DDS errors leave context to the caller", () =>
        {
            MalformedDataException exception = RejectDds<MalformedDataException>(Dds(4, 4, 1, "DXT5"), 143);
            Check(exception.Offset == null && exception.ResourcePath == null);
        });
        byte[] RawDds(bool hasAlpha)
        {
            byte[] bytes = Dds(4, 2, 3, "DXT1");
            void Put(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset), value);
            Put(80, hasAlpha ? 0x41u : 0x40u);
            Put(84, 0); Put(88, hasAlpha ? 32u : 24u);
            Put(92, 0xff0000); Put(96, 0xff00); Put(100, 0xff); Put(104, hasAlpha ? 0xff000000 : 0);
            return bytes;
        }
        runner.Test("DDS BGRA8 mips", () =>
        {
            DdsInfo info = DdsHeader.Inspect(RawDds(true), 172);
            Check(info.FourCC == null && info.PixelFormat == "BGRA8" && info.TrailingSize == 0);
        });
        runner.Test("DDS BGR8 mips", () =>
        {
            DdsInfo info = DdsHeader.Inspect(RawDds(false), 161);
            Check(info.PixelFormat == "BGR8" && info.RequiredSize == 161);
        });
        runner.Test("DDS truncated BGRA8", () => RejectDds<MalformedDataException>(RawDds(true), 171));
        runner.Test("DDS wrong RGB masks", () =>
        {
            var header = RawDds(false);
            header[92] = 1;
            RejectDds<UnsupportedFormatException>(header, 161);
        });
        runner.Test("DDS conflicting alpha flag", () =>
        {
            var header = RawDds(true);
            header[80] = 0x40;
            RejectDds<UnsupportedFormatException>(header, 172);
        });
        runner.Test("DDS unsupported padded pitch", () =>
        {
            var header = RawDds(false);
            header[8] |= 8;
            header[20] = 16;
            RejectDds<UnsupportedFormatException>(header, 192);
        });
        runner.Test("DDS complete BGRX8 cube", () =>
        {
            var header = RawDds(false);
            header[12] = 4;
            header[88] = 32;
            header[113] = 0xfe;
            DdsInfo info = DdsHeader.Inspect(header, 632);
            Check(info.PixelFormat == "BGRX8" && info.FaceCount == 6 && info.RequiredSize == 632);
        });
        runner.Test("DDS missing last cube mip", () => RejectDds<MalformedDataException>(Dds(4, 4, 2, "DXT1", 0xfe00), 223));
        runner.Test("DDS nonsquare cube", () => RejectDds<MalformedDataException>(Dds(4, 8, 1, "DXT1", 0xfe00), 224));
        runner.Test("DDS shortened mip chain retains the exact first level size", () =>
        {
            DdsInfo info = DdsHeader.Inspect(Dds(32, 32, 5, "DXT1"), 816);
            Check(info.HasPartialMipChain && info.TopLevelSize == 512 && info.RequiredSize == 816);
        });
        runner.Test("DDS full or single mip is not partial", () =>
        {
            Check(!DdsHeader.Inspect(Dds(32, 32, 6, "DXT1"), 824).HasPartialMipChain);
            Check(!DdsHeader.Inspect(Dds(32, 32, 1, "DXT1"), 640).HasPartialMipChain);
        });
        runner.Test("Blocks of one color keep it", () =>
        {
            foreach (BlockFormat format in Enum.GetValues<BlockFormat>())
                Check(LargestDifference(8, 4, format, (_, _) => [255, 0, 132, 255]) == 0);
        });
        runner.Test("Blocks of two colors keep both, whatever their order", () =>
        {
            Check(LargestDifference(4, 4, BlockFormat.Dxt1, (x, _) => x < 1 ? [0, 0, 0, 255] : [255, 255, 255, 255]) == 0);
            Check(LargestDifference(4, 4, BlockFormat.Dxt1, (x, _) => x < 1 ? [255, 255, 255, 255] : [0, 0, 0, 255]) == 0);
        });
        runner.Test("Blocks of a gradient stay near it", () =>
        {
            Check(LargestDifference(16, 16, BlockFormat.Dxt1, (x, y) => [(byte)(x * 8), (byte)(x * 8 + 40), (byte)(x * 4 + 20), 255]) <= 8);
        });
        runner.Test("Blocks keep the alpha", () =>
        {
            Check(LargestDifference(4, 4, BlockFormat.Dxt5, (x, y) => [0, 0, 0, (byte)(10 + (x + 4 * y) % 8 * 35)]) == 0);
            Check(LargestDifference(4, 4, BlockFormat.Dxt5, (x, _) => [0, 0, 0, (byte)(x * 85)]) <= 18);
            Check(LargestDifference(4, 4, BlockFormat.Dxt3, (x, y) => [0, 0, 0, (byte)((x + 4 * y) * 17)]) == 0);
        });
        runner.Test("Blocks smaller than four pixels", () =>
        {
            Check(BlockCompressor.SizeOf(1, 1, BlockFormat.Dxt1) == 8 && BlockCompressor.SizeOf(5, 2, BlockFormat.Dxt5) == 32);
            Check(LargestDifference(2, 1, BlockFormat.Dxt5, (x, _) => x == 0 ? [255, 255, 255, 255] : [0, 0, 0, 0]) == 0);
            Check(LargestDifference(5, 2, BlockFormat.Dxt1, (x, _) => x == 4 ? [255, 0, 0, 255] : [0, 0, 255, 255]) == 0);
        });
        runner.Test("Blocks reject a wrong size", () =>
        {
            Throws<ArgumentOutOfRangeException>(() => BlockCompressor.Compress(new byte[63], 4, 4, BlockFormat.Dxt1, new byte[8]));
            Throws<ArgumentOutOfRangeException>(() => BlockCompressor.Compress(new byte[64], 4, 4, BlockFormat.Dxt1, new byte[16]));
            Throws<ArgumentOutOfRangeException>(() => BlockCompressor.SizeOf(4, 4, (BlockFormat)99));
        });
    }

    // Compresses a picture, reads the blocks back as the graphics card does and compares.
    private static int LargestDifference(int width, int height, BlockFormat format, Func<int, int, byte[]> pixel)
    {
        var pixels = new byte[width * height * 4];
        for (int i = 0; i < width * height; i++) pixel(i % width, i / width).CopyTo(pixels, i * 4);
        var blocks = new byte[BlockCompressor.SizeOf(width, height, format)];
        BlockCompressor.Compress(pixels, width, height, format, blocks);
        int blockSize = format == BlockFormat.Dxt1 ? 8 : 16, largest = 0;
        for (int i = 0; i < width * height; i++)
        {
            (int x, int y) = (i % width, i / width);
            ReadOnlySpan<byte> block = blocks.AsSpan((y / 4 * ((width + 3) / 4) + x / 4) * blockSize, blockSize);
            int texel = y % 4 * 4 + x % 4, alpha = 255;
            if (format != BlockFormat.Dxt1)
            {
                ulong bits = BinaryPrimitives.ReadUInt64LittleEndian(block);
                (int first, int last, int code) = (block[0], block[1], (int)(bits >> (16 + 3 * texel) & 7));
                alpha = format == BlockFormat.Dxt3 ? (int)(bits >> (4 * texel) & 15) * 17
                    : code == 0 ? first : code == 1 ? last
                    : first > last ? ((8 - code) * first + (code - 1) * last) / 7
                    : code == 6 ? 0 : code == 7 ? 255 : ((6 - code) * first + (code - 1) * last) / 5;
                block = block[8..];
            }
            int high = BinaryPrimitives.ReadUInt16LittleEndian(block), low = BinaryPrimitives.ReadUInt16LittleEndian(block[2..]);
            int chosen = (int)(BinaryPrimitives.ReadUInt32LittleEndian(block[4..]) >> (2 * texel) & 3);
            bool hasFourColors = high > low || format != BlockFormat.Dxt1;
            // The card shows nothing there.
            if (!hasFourColors && chosen == 3) alpha = 0;
            for (int channel = 0; channel < 3; channel++)
            {
                (int a, int b) = (Part(high, channel), Part(low, channel));
                int value = chosen switch
                {
                    0 => a,
                    1 => b,
                    2 => hasFourColors ? (2 * a + b) / 3 : (a + b) / 2,
                    _ => hasFourColors ? (a + 2 * b) / 3 : 0
                };
                largest = Math.Max(largest, Math.Abs(value - pixels[i * 4 + channel]));
            }
            largest = Math.Max(largest, Math.Abs(alpha - pixels[i * 4 + 3]));
        }
        return largest;

        static int Part(int color, int channel) => channel switch
        {
            0 => (color >> 11) << 3 | color >> 13,
            1 => (color >> 5 & 63) << 2 | (color >> 9 & 3),
            _ => (color & 31) << 3 | (color >> 2 & 7)
        };
    }
}
