using Godot;
using System.Buffers.Binary;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Textures;
using OpenPathologic.Formats.Vfs;
using System.IO;

namespace GodotTextureCheck;

public partial class Check : Node
{
    private const int MaxSampleSize = 64 * 1024 * 1024;
    private int _loadedCount, _partialCount, _cubeCount;

    public override void _Ready()
    {
        try
        {
            switch (OS.GetCmdlineUserArgs())
            {
                case []:
                case ["self-check"]:
                    SelfCheck();
                    GD.Print("Synthetic DDS check passed.");
                    break;
                case ["sample", var input, var output]:
                    using (Image image = DdsImage.Load(ReadFile(input), out _))
                    {
                        if (image.IsCompressed() && image.Decompress() != Error.Ok)
                            throw new InvalidOperationException("Cannot decompress image.");
                        image.ClearMipmaps();
                        image.Convert(Image.Format.Rgba8);
                        using var destination = new FileStream(output, FileMode.CreateNew, System.IO.FileAccess.Write);
                        destination.Write(image.GetData());
                    }
                    break;
                case ["audit", var path]:
                    Scan(path);
                    GD.Print($"DDS 2d={_loadedCount} base_only={_partialCount} cubes={_cubeCount}");
                    if (_loadedCount + _cubeCount == 0) throw new InvalidOperationException("No DDS samples.");
                    break;
                default:
                    throw new ArgumentException("Use audit <archive|directory> or sample <file> <new-output>.");
            }
            GetTree().Quit();
        }
        catch (Exception exception)
        {
            GD.PushError(exception.Message);
            GetTree().Quit(1);
        }
    }

    private static void SelfCheck()
    {
        // 8x8 DXT1, two supplied levels out of four. Top row red, bottom blue.
        byte[] bytes = new byte[128 + 32 + 8];
        void Put(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset), value);
        "DDS "u8.CopyTo(bytes);
        Put(4, 124); Put(8, 0xa1007); Put(12, 8); Put(16, 8); Put(20, 32); Put(28, 2);
        Put(76, 32); Put(80, 4); "DXT1"u8.CopyTo(bytes.AsSpan(84)); Put(108, 0x401008);
        Put(128, 0xf800); Put(136, 0xf800); Put(144, 0x001f); Put(152, 0x001f); Put(160, 0x07e0);
        using Image image = DdsImage.Load(bytes, out DdsInfo info);
        if (!info.HasPartialMipChain || image.HasMipmaps() || image.Decompress() != Error.Ok ||
            image.GetPixel(0, 0) != Colors.Red || image.GetPixel(7, 7) != Colors.Blue)
            throw new InvalidOperationException("Synthetic mip or color mismatch.");
    }

    private static byte[] ReadFile(string path)
    {
        using FileStream stream = File.OpenRead(path);
        if (stream.Length > MaxSampleSize) throw new UnsupportedFormatException("Sample exceeds size limit.");
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    private void Scan(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new UnsupportedFormatException("Links are unsupported.");
        if (Directory.Exists(path))
        {
            var options = new EnumerationOptions
            {
                AttributesToSkip = FileAttributes.ReparsePoint,
                IgnoreInaccessible = false,
                MatchCasing = MatchCasing.CaseInsensitive,
                RecurseSubdirectories = true
            };
            foreach (var file in Directory.EnumerateFiles(path, "*.tex", options))
                Inspect(ReadFile(file));
            return;
        }
        using var archive = VfsArchive.Open(path);
        foreach (VfsEntry entry in archive.Entries)
        {
            if (!entry.Path.EndsWith(".tex", StringComparison.OrdinalIgnoreCase)) continue;
            if (entry.Size > MaxSampleSize) throw new UnsupportedFormatException("Sample exceeds size limit.");
            var bytes = new byte[entry.Size];
            archive.ReadPrefix(entry.Path, bytes);
            Inspect(bytes);
        }
    }

    private void Inspect(byte[] bytes)
    {
        DdsInfo metadata = DdsHeader.Inspect(bytes, bytes.Length);
        if (metadata.FaceCount == 6)
        {
            using Cubemap cube = DdsImage.LoadCube(bytes, metadata);
            _cubeCount++;
            return;
        }
        using Image image = DdsImage.Load(bytes, out DdsInfo info);
        if ((long)info.Width * info.Height > MaxSampleSize / 4)
            throw new UnsupportedFormatException("Decoded image exceeds diagnostic limit.");
        if (image.IsCompressed() && image.Decompress() != Error.Ok)
            throw new InvalidOperationException("Godot decompression failed.");
        if (image.IsEmpty() || image.IsCompressed() ||
            image.GetWidth() != info.Width || image.GetHeight() != info.Height)
            throw new InvalidOperationException("Unexpected decoded image.");
        if (info.HasPartialMipChain) _partialCount++;
        _loadedCount++;
    }
}
