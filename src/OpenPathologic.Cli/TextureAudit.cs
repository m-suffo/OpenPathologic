using OpenPathologic.Formats;
using OpenPathologic.Formats.Textures;
using OpenPathologic.Formats.Vfs;

namespace OpenPathologic.Cli;

internal sealed class TextureAudit
{
    public int TextureCount { get; private set; }
    public int RejectedCount { get; private set; }
    public int PartialMipChainCount { get; private set; }
    public int CubemapCount { get; private set; }
    public int WithTrailingBytesCount { get; private set; }
    public SortedDictionary<string, int> FormatCounts { get; } = new(StringComparer.Ordinal);
    public SortedDictionary<string, int> ErrorCounts { get; } = new(StringComparer.Ordinal);

    internal static TextureAudit Scan(string path, bool useCp1251)
    {
        var result = new TextureAudit();
        byte[] header = new byte[DdsHeader.HeaderSize];
        if (Directory.Exists(path))
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new UnsupportedFormatException("Linked texture directories are unsupported.");
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
                IgnoreInaccessible = false,
                MatchCasing = MatchCasing.CaseInsensitive
            };
            foreach (string filePath in Directory.EnumerateFiles(path, "*.tex", options))
            {
                using FileStream file = File.OpenRead(filePath);
                int length = (int)Math.Min(file.Length, header.Length);
                file.ReadExactly(header.AsSpan(0, length));
                result.Check(header.AsSpan(0, length), file.Length);
            }
        }
        else
        {
            using var archive = VfsArchive.Open(path, useCp1251);
            foreach (VfsEntry entry in archive.Entries)
            {
                if (!entry.Path.EndsWith(".tex", StringComparison.OrdinalIgnoreCase)) continue;
                int length = archive.ReadPrefix(entry.Path, header);
                result.Check(header.AsSpan(0, length), entry.Size);
            }
        }
        return result;
    }

    private void Check(ReadOnlySpan<byte> header, long size)
    {
        TextureCount++;
        try
        {
            DdsInfo info = DdsHeader.Inspect(header, size);
            FormatCounts[info.PixelFormat] = FormatCounts.GetValueOrDefault(info.PixelFormat) + 1;
            if (info.HasPartialMipChain) PartialMipChainCount++;
            if (info.FaceCount == 6) CubemapCount++;
            if (info.TrailingSize != 0) WithTrailingBytesCount++;
        }
        catch (PathologicDataException exception)
        {
            RejectedCount++;
            string reason = exception.Message.StartsWith("Unsupported DDS FourCC", StringComparison.Ordinal)
                ? "Unsupported DDS FourCC" : exception.Message;
            ErrorCounts[reason] = ErrorCounts.GetValueOrDefault(reason) + 1;
        }
    }
}
