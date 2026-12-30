using System.Diagnostics.CodeAnalysis;
using OpenPathologic.Formats.Vfs;

namespace OpenPathologic.Formats.Sounds;

/// <summary>A sound key resolved to an entry of the sound archive.</summary>
/// <param name="Key">The requested key.</param>
/// <param name="Path">Archive entry path of the Ogg file.</param>
/// <param name="Size">Entry size in bytes.</param>
/// <param name="Table">Name of the table that mapped the key, or <see cref="SoundResolver.DirectTableName"/>.</param>
public sealed record SoundMatch(string Key, string Path, long Size, string Table);

/// <summary>
/// Maps sound keys to entries of a sound archive. Tables are tried in the given order; a key found in none
/// falls back to the archive entry <c>key.ogg</c>. The caller owns and disposes the archive; the resolver does not.
/// Not thread-safe because it shares the archive.
/// </summary>
public sealed class SoundResolver
{
    /// <summary>Table name reported when a key matched an archive entry by its own name.</summary>
    public const string DirectTableName = "(file name)";

    private readonly VfsArchive _archive;
    private readonly IReadOnlyList<SoundTable> _tables;

    /// <summary>Creates a resolver over <paramref name="archive"/> (Sounds.vfs) and the ordered <paramref name="tables"/>.</summary>
    public SoundResolver(VfsArchive archive, IReadOnlyList<SoundTable> tables)
    {
        ArgumentNullException.ThrowIfNull(archive);
        ArgumentNullException.ThrowIfNull(tables);
        _archive = archive;
        _tables = tables;
    }

    /// <summary>
    /// Resolves a key, or returns null when nothing matches. With <paramref name="tableName"/> only that table
    /// is used and there is no file-name fallback: the same key maps to different files in different actor tables.
    /// </summary>
    /// <exception cref="ArgumentException">The key is null or empty.</exception>
    public SoundMatch? Resolve(string key, string? tableName = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        foreach (SoundTable table in _tables)
        {
            if (tableName != null && !string.Equals(table.Name, tableName, StringComparison.OrdinalIgnoreCase)) continue;
            if (!table.Entries.TryGetValue(key, out string? file)) continue;
            if (TryFind(file, out VfsEntry? entry)) return new(key, entry.Path, entry.Size, table.Name);
        }
        if (tableName != null) return null;
        return TryFind(key + ".ogg", out VfsEntry? direct) ? new(key, direct.Path, direct.Size, DirectTableName) : null;
    }

    /// <summary>Counts the distinct archive files that tables map <paramref name="key"/> to.</summary>
    public int CountTargets(string key)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        return _tables.Select(table => table.Entries.GetValueOrDefault(key)).OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase).Count();
    }

    private bool TryFind(string path, [NotNullWhen(true)] out VfsEntry? entry)
    {
        try
        {
            entry = _archive.GetEntry(path);
            return true;
        }
        catch (Exception exception) when (exception is KeyNotFoundException or ArgumentException)
        {
            entry = null;
            return false;
        }
    }
}
