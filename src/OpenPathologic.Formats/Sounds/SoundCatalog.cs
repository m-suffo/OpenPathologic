using OpenPathologic.Formats.Vfs;

namespace OpenPathologic.Formats.Sounds;

/// <summary>Collects the sound tables stored in the game archives.</summary>
public static class SoundCatalog
{
    /// <summary>Name of the world table inside World.vfs.</summary>
    public const string WorldTablePath = "sounds.xml";

    /// <summary>
    /// Reads the world table (if present) first, then every actor Extras file that has a <c>Sounds</c> block.
    /// Archive XML files with another root are skipped. The caller keeps ownership of both archives.
    /// </summary>
    public static IReadOnlyList<SoundTable> LoadTables(VfsArchive world, VfsArchive actors)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(actors);
        var tables = new List<SoundTable>();
        if (world.Contains(WorldTablePath))
            tables.Add(SoundTableReader.Parse(WorldTablePath, Read(world, WorldTablePath)));
        foreach (VfsEntry entry in actors.Entries)
        {
            if (!entry.Path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) || entry.Size > 1 << 20) continue;
            byte[] bytes = Read(actors, entry.Path);
            if (!System.Text.Encoding.ASCII.GetString(bytes).Contains("<Sounds", StringComparison.Ordinal)) continue;
            try
            {
                SoundTable table = SoundTableReader.Parse(entry.Path, bytes);
                if (table.Entries.Count > 0) tables.Add(table);
            }
            catch (UnsupportedFormatException)
            {
                // Another XML kind that merely mentions "<Sounds": not a sound table.
            }
        }
        return tables;
    }

    private static byte[] Read(VfsArchive archive, string path)
    {
        using var buffer = new MemoryStream();
        archive.CopyEntryTo(path, buffer);
        return buffer.ToArray();
    }
}
