namespace OpenPathologic.Formats.Vfs;

/// <summary>Where a resolved resource comes from.</summary>
public enum ResourceSource
{
    /// <summary>The VFS archive.</summary>
    Archive,
    /// <summary>A loose file in the mounted directory.</summary>
    Loose
}

/// <summary>Result of resolving a logical path.</summary>
/// <param name="Path">Archive entry path, or loose path relative to the mount root with <c>/</c> separators.</param>
/// <param name="Size">Size in bytes of the selected source.</param>
/// <param name="Source">The source that was selected.</param>
/// <param name="HasBoth">True when the archive and the directory both contain the path.</param>
public sealed record ResourceMatch(string Path, long Size, ResourceSource Source, bool HasBoth);

/// <summary>
/// Read-only view of one resource group. The caller owns the archive, must keep it open
/// and disposes it; the mount never does. Use a stable local directory of regular files.
/// The caller trusts ancestors of the root and hard links within it. Rebuild the mount
/// after changing its files. Not thread-safe: <see cref="CopyTo"/> uses the archive's stream position.
/// </summary>
public sealed class ResourceMount
{
    private readonly VfsArchive _archive;
    private readonly ResourceSource _preferred;
    private readonly Dictionary<string, FileInfo> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _root;

    /// <summary>Indexes the loose files under <paramref name="directory"/>, skipping linked entries.</summary>
    /// <exception cref="MalformedDataException">Two loose files map to one logical path, or a name is unsafe.</exception>
    /// <exception cref="UnsupportedFormatException">The directory itself is a link.</exception>
    public ResourceMount(VfsArchive archive, string directory, ResourceSource preferred)
    {
        ArgumentNullException.ThrowIfNull(archive);
        ArgumentNullException.ThrowIfNull(directory);
        if (!Enum.IsDefined(preferred)) throw new ArgumentOutOfRangeException(nameof(preferred));
        _archive = archive;
        _preferred = preferred;
        _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        RejectLink(_root, resourcePath: null);
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = false
        };
        foreach (FileInfo file in new DirectoryInfo(_root).EnumerateFiles("*", options))
        {
            string relativePath = Path.GetRelativePath(_root, file.FullName);
            if (Path.DirectorySeparatorChar == '/' && relativePath.Contains('\\'))
                throw new MalformedDataException("Ambiguous backslash in loose filename.", relativePath);
            if (!VfsArchive.TryNormalizePath(relativePath, out string? key))
                throw new MalformedDataException("Unsafe or invalid loose filename.", relativePath);
            if (!_files.TryAdd(key, file))
                throw new MalformedDataException("Ambiguous loose path.", key);
        }
    }

    /// <summary>Chooses the archive entry or loose file for a logical path.</summary>
    /// <exception cref="ArgumentException">The path is null or unsafe.</exception>
    /// <exception cref="KeyNotFoundException">Neither source has the path.</exception>
    public ResourceMatch Resolve(string path)
    {
        string key = VfsArchive.NormalizeLookupPath(path);
        VfsEntry? entry = _archive.FindEntry(key);
        bool hasLoose = _files.TryGetValue(key, out FileInfo? file);
        if (entry != null && (!hasLoose || _preferred == ResourceSource.Archive))
            return new(entry.Path, entry.Size, ResourceSource.Archive, hasLoose);
        if (file == null) throw new KeyNotFoundException($"Resource not found: {PathologicDataException.EscapeControls(path)}.");
        return new(Path.GetRelativePath(_root, file.FullName).Replace('\\', '/'),
                   file.Length, ResourceSource.Loose, entry != null);
    }

    /// <summary>Copies one resource and leaves the destination open. Read failures propagate.</summary>
    /// <exception cref="UnsupportedFormatException">The loose file or a parent directory became a link.</exception>
    /// <exception cref="IOException">The loose file changed or disappeared after the mount was built.</exception>
    public ResourceMatch CopyTo(string path, Stream destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ResourceMatch match = Resolve(path);
        if (match.Source == ResourceSource.Archive)
            _archive.CopyEntryTo(match.Path, destination);
        else
        {
            // Only open paths captured during enumeration. Recheck for replaced links.
            FileInfo file = _files[match.Path];
            RejectLink(file.FullName, match.Path);
            for (DirectoryInfo? directory = file.Directory; directory != null; directory = directory.Parent)
            {
                RejectLink(directory.FullName, match.Path);
                if (directory.FullName == _root) break;
            }
            using FileStream input = file.OpenRead();
            if (input.Length != match.Size)
                throw new IOException("Loose file size changed. Rebuild the mount.");
            VfsArchive.CopyExactly(input, destination, match.Size);
            if (input.Length != match.Size)
                throw new IOException("Loose file size changed during copy. Rebuild the mount.");
        }
        return match;
    }

    private static void RejectLink(string path, string? resourcePath)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new UnsupportedFormatException("Links are unsupported in loose resources.", resourcePath);
    }
}
