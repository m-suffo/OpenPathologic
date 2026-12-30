using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace OpenPathologic.Formats.Vfs;

/// <summary>One index record of a VFS archive.</summary>
/// <param name="Path">Normalized logical path, with <c>/</c> separators.</param>
/// <param name="Size">Payload size in bytes.</param>
/// <param name="Offset">Payload offset in bytes from the start of the archive file.</param>
/// <param name="Metadata1">First unidentified u32 field of the record, kept as read.</param>
/// <param name="Metadata2">Second unidentified u32 field of the record, kept as read.</param>
public sealed record VfsEntry(string Path, long Size, long Offset, uint Metadata1, uint Metadata2);

/// <summary>
/// Read-only reader for the observed flat and single-child LP1C layouts. Owns its file
/// stream and closes it on <see cref="Dispose"/>. Not thread-safe: reads share one stream position.
/// </summary>
public sealed class VfsArchive : IDisposable
{
    private const uint MaxEntries = 1_000_000;
    // Smallest record: one length byte, a one-byte name and four u32 fields.
    private const int MinEntryRecordSize = 18;
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);
    // The game opens the same archives for every person and every house, and each index has thousands of names: reading them again was
    // a fifth of the stutters in the town (ENG-93). Kept for the whole run, and read again if the file changes.
    private static readonly ConcurrentDictionary<(string Path, bool UseCp1251), ParsedIndex> ParsedIndexes = new();
    private sealed record ParsedIndex(long Length, DateTime WrittenAt, List<VfsEntry> Entries, Dictionary<string, VfsEntry> ByPath);
    private readonly FileStream _stream;
    private readonly Dictionary<string, VfsEntry> _index;

    /// <summary>Entries in index order.</summary>
    public IReadOnlyList<VfsEntry> Entries { get; }

    /// <summary>The file this archive was opened from (lets a reader find the sibling archives of the same data directory).</summary>
    public string FilePath => _stream.Name;

    private VfsArchive(FileStream stream, List<VfsEntry> entries, Dictionary<string, VfsEntry> index)
    {
        _stream = stream;
        _index = index;
        Entries = new ReadOnlyCollection<VfsEntry>(entries);
    }

    /// <summary>Opens an archive and validates its whole index.</summary>
    /// <param name="filePath">Archive file on disk.</param>
    /// <param name="useCp1251">Decode names as Windows-1251 instead of strict UTF-8.</param>
    /// <exception cref="MalformedDataException">The index is truncated, inconsistent or has invalid names.</exception>
    /// <exception cref="UnsupportedFormatException">LP2C, several root directories, deeper trees or too many entries.</exception>
    public static VfsArchive Open(string filePath, bool useCp1251 = false)
    {
        var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            (string, bool) key = (stream.Name, useCp1251);
            DateTime writtenAt = File.GetLastWriteTimeUtc(stream.SafeFileHandle);
            if (ParsedIndexes.TryGetValue(key, out ParsedIndex? known) && known.Length == stream.Length && known.WrittenAt == writtenAt)
                return new VfsArchive(stream, known.Entries, known.ByPath);
            Encoding encoding = useCp1251
                ? CodePagesEncodingProvider.Instance.GetEncoding(1251, EncoderFallback.ExceptionFallback,
                    DecoderFallback.ExceptionFallback)
                    ?? throw new PlatformNotSupportedException("Windows-1251 encoding is unavailable.")
                : StrictUtf8;
            using var reader = new BinaryReader(stream, encoding, leaveOpen: true);
            byte[] signature = reader.ReadBytes(4);
            if (signature.Length != 4) throw new MalformedDataException("Truncated VFS signature.", offset: 0);
            if (signature.AsSpan().SequenceEqual("LP2C"u8))
                throw new UnsupportedFormatException("LP2C archives are unsupported.", offset: 0);
            if (!signature.AsSpan().SequenceEqual("LP1C"u8))
                throw new MalformedDataException("Invalid VFS signature; expected LP1C.", offset: 0);
            uint childCount = ReadUInt32();
            if (childCount > 1)
                throw new UnsupportedFormatException("Multiple root directories are unsupported.", offset: 4);

            var entries = new List<VfsEntry>();
            var index = new Dictionary<string, VfsEntry>(StringComparer.OrdinalIgnoreCase);
            ReadFiles("");
            if (childCount == 1)
            {
                long directoryOffset = stream.Position;
                string directory = ReadName();
                if (directory.Contains('/') || index.ContainsKey(directory))
                    throw new MalformedDataException("Invalid child directory.", directory, directoryOffset);
                long nestedCountOffset = stream.Position;
                if (ReadUInt32() != 0)
                    throw new UnsupportedFormatException("Deeper directories are unsupported.", directory,
                        nestedCountOffset);
                ReadFiles(directory + "/");
            }

            // Every fixed-size read checks the remaining length: truncation is malformed data.
            uint ReadUInt32()
            {
                if (stream.Length - stream.Position < sizeof(uint))
                    throw new MalformedDataException("Truncated VFS index.", offset: stream.Position);
                return reader.ReadUInt32();
            }

            string ReadName()
            {
                long nameOffset = stream.Position;
                if (nameOffset >= stream.Length)
                    throw new MalformedDataException("Truncated VFS index.", offset: nameOffset);
                int length = reader.ReadByte();
                if (length == 0) throw new MalformedDataException("Empty resource name.", offset: nameOffset);
                byte[] bytes = reader.ReadBytes(length);
                if (bytes.Length != length)
                    throw new MalformedDataException("Truncated resource name.", offset: nameOffset);
                string name;
                try { name = encoding.GetString(bytes); }
                catch (DecoderFallbackException exception)
                {
                    throw new MalformedDataException($"Invalid {encoding.WebName} resource name.",
                        offset: nameOffset, innerException: exception);
                }
                return TryNormalizePath(name, out string? normalized) ? normalized
                    : throw new MalformedDataException("Unsafe or invalid resource path.", name, nameOffset);
            }

            void ReadFiles(string prefix)
            {
                long countOffset = stream.Position;
                uint entryCount = ReadUInt32();
                if (entryCount > (stream.Length - stream.Position) / MinEntryRecordSize)
                    throw new MalformedDataException("Entry count exceeds the archive size.", offset: countOffset);
                if (entryCount > MaxEntries - entries.Count)
                    throw new UnsupportedFormatException("Entry count exceeds the supported maximum.",
                        offset: countOffset);
                for (uint i = 0; i < entryCount; i++)
                {
                    long recordOffset = stream.Position;
                    string path = prefix + ReadName();
                    long size = ReadUInt32();
                    long offset = ReadUInt32();
                    var entry = new VfsEntry(path, size, offset, ReadUInt32(), ReadUInt32());
                    if (offset > stream.Length || size > stream.Length - offset)
                        throw new MalformedDataException("Payload outside archive.", path, recordOffset);
                    if (!index.TryAdd(path, entry))
                        throw new MalformedDataException("Duplicate resource path.", path, recordOffset);
                    entries.Add(entry);
                }
            }

            long indexEnd = stream.Position;
            var paths = index.GetAlternateLookup<ReadOnlySpan<char>>();
            foreach (VfsEntry entry in entries)
            {
                // Check after indexing so a file cannot double as a directory in either record order.
                for (int slash = entry.Path.IndexOf('/'); slash >= 0; slash = entry.Path.IndexOf('/', slash + 1))
                    if (paths.ContainsKey(entry.Path.AsSpan(0, slash)))
                        throw new MalformedDataException("Resource path descends through a file.", entry.Path);
                if (entry.Size > 0 && entry.Offset < indexEnd)
                    throw new MalformedDataException("Payload overlaps index.", entry.Path, entry.Offset);
            }
            ParsedIndexes[key] = new ParsedIndex(stream.Length, writtenAt, entries, index);
            return new VfsArchive(stream, entries, index);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    internal VfsEntry? FindEntry(string normalizedPath) => _index.GetValueOrDefault(normalizedPath);

    /// <summary>Finds an entry by logical path, ignoring case and accepting <c>\</c> separators.</summary>
    /// <exception cref="ArgumentException">The path is null, empty, rooted or traverses directories.</exception>
    /// <exception cref="KeyNotFoundException">No entry has this path.</exception>
    public VfsEntry GetEntry(string path) => Contains(path) ? FindEntry(NormalizeLookupPath(path))!
        : throw new KeyNotFoundException($"Resource not found: {PathologicDataException.EscapeControls(path)}.");

    /// <summary>Whether <see cref="GetEntry"/> finds this path.</summary>
    /// <exception cref="ArgumentException">The path is null, empty, rooted or traverses directories.</exception>
    public bool Contains(string path)
    {
        VfsEntry? entry = FindEntry(NormalizeLookupPath(path));
        ResourceLog.Tell(FilePath, entry?.Path ?? path, entry != null);
        return entry != null;
    }

    /// <summary>Read up to destination.Length bytes without crossing an entry boundary.</summary>
    public int ReadPrefix(string path, Span<byte> destination)
    {
        VfsEntry entry = GetEntry(path);
        int length = (int)Math.Min(entry.Size, destination.Length);
        _stream.Position = entry.Offset;
        _stream.ReadExactly(destination[..length]);
        return length;
    }

    /// <summary>Copy only the selected payload, without loading the whole archive or taking ownership of destination.</summary>
    /// <exception cref="IOException">The archive file shrank after it was opened.</exception>
    public void CopyEntryTo(string path, Stream destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        VfsEntry entry = GetEntry(path);
        _stream.Position = entry.Offset;
        CopyExactly(_stream, destination, entry.Size);
    }

    internal static void CopyExactly(FileStream input, Stream destination, long remaining)
    {
        byte[] buffer = new byte[65536];
        while (remaining > 0)
        {
            int read = input.Read(buffer, 0, (int)Math.Min(remaining, buffer.Length));
            if (read == 0) throw new IOException("Resource file shrank during copy.");
            destination.Write(buffer, 0, read);
            remaining -= read;
        }
    }

    /// <summary>Normalizes a caller-supplied lookup path.</summary>
    /// <exception cref="ArgumentException">The path is null or unsafe.</exception>
    internal static string NormalizeLookupPath(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return TryNormalizePath(path, out string? normalized) ? normalized
            : throw new ArgumentException(
                $"Unsafe or invalid resource path: {PathologicDataException.EscapeControls(path)}", nameof(path));
    }

    /// <summary>Normalizes separators and rejects unsafe Windows components on every host.</summary>
    internal static bool TryNormalizePath(string path, [NotNullWhen(true)] out string? normalized)
    {
        string candidate = path.Replace('\\', '/');
        bool isSafe = !candidate.Any(c => char.IsControl(c) || "<>:\"|?*".Contains(c)) &&
            candidate.Split('/').All(IsSafeComponent);
        normalized = isSafe ? candidate : null;
        return isSafe;
    }

    private static bool IsSafeComponent(string part)
    {
        if (part.Length == 0 || part[^1] is '.' or ' ') return false;
        // Device names remain reserved with extensions and spaces before the first dot.
        int dot = part.IndexOf('.');
        ReadOnlySpan<char> stem = dot < 0 ? part : part.AsSpan(0, dot).TrimEnd(' ');
        const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
        return !stem.Equals("CON", comparison) && !stem.Equals("PRN", comparison) &&
            !stem.Equals("AUX", comparison) && !stem.Equals("NUL", comparison) &&
            !stem.Equals("CONIN$", comparison) && !stem.Equals("CONOUT$", comparison) &&
            !(stem.Length == 4 && "123456789\u00b9\u00b2\u00b3".Contains(stem[3]) &&
                (stem.StartsWith("COM", comparison) || stem.StartsWith("LPT", comparison)));
    }

    /// <summary>Closes the archive file.</summary>
    public void Dispose() => _stream.Dispose();
}
