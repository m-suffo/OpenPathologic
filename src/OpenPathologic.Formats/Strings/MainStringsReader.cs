using System.Buffers.Binary;
using System.Text;
using OpenPathologic.Formats.Vfs;

namespace OpenPathologic.Formats.Strings;

/// <summary>Reads the Classic HD message table. A supplied archive is borrowed for the call only.</summary>
public static class MainStringsReader
{
    private const int MaxSize = 16 * 1024 * 1024;
    private const int MaxEntries = 100_000;
    private static readonly UnicodeEncoding StrictUnicode = new(false, false, true);

    /// <summary>Reads main.dat from an open Strings archive.</summary>
    public static IReadOnlyDictionary<int, string> Read(VfsArchive archive)
    {
        ArgumentNullException.ThrowIfNull(archive);
        VfsEntry entry = archive.GetEntry("main.dat");
        if (entry.Size > MaxSize)
            throw new UnsupportedFormatException("Message table exceeds the size limit.", entry.Path, entry.Offset);
        var bytes = new byte[entry.Size];
        archive.ReadPrefix(entry.Path, bytes);
        return Parse(bytes);
    }

    /// <summary>Decodes unique script IDs and strict UTF-16LE text, with lengths in code units.</summary>
    public static IReadOnlyDictionary<int, string> Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length > MaxSize) throw new UnsupportedFormatException("Message table exceeds the size limit.");
        if (!BinaryPrimitives.TryReadUInt32LittleEndian(data, out uint count) || count > (data.Length - 4) / 5)
            throw new MalformedDataException("Truncated message table.");
        if (count > MaxEntries) throw new UnsupportedFormatException("Too many messages.");
        var entries = new Dictionary<int, string>((int)count);
        data = data[4..];
        for (int i = 0; i < count; i++)
        {
            if (!BinaryPrimitives.TryReadInt32LittleEndian(data, out int id))
                throw new MalformedDataException("Truncated message ID.");
            data = data[4..];
            int length = ReadLength(ref data);
            if (length > data.Length / 2) throw new MalformedDataException("Truncated message text.");
            int size = length * 2;
            try
            {
                if (!entries.TryAdd(id, StrictUnicode.GetString(data[..size])))
                    throw new MalformedDataException("Duplicate message ID.");
            }
            catch (DecoderFallbackException ex)
            {
                throw new MalformedDataException("Invalid message text.", innerException: ex);
            }
            data = data[size..];
        }
        if (!data.IsEmpty) throw new MalformedDataException("Unexpected trailing message data.");
        return entries.AsReadOnly();
    }

    private static int ReadLength(ref ReadOnlySpan<byte> data)
    {
        int length = 0;
        for (int shift = 0; shift <= 28; shift += 7)
        {
            if (data.IsEmpty || (shift == 28 && data[0] > 7))
                throw new MalformedDataException("Invalid message length.");
            byte value = data[0];
            data = data[1..];
            length |= (value & 127) << shift;
            if (value < 128) return length;
        }
        throw new MalformedDataException("Invalid message length.");
    }
}
