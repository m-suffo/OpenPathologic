using System.Xml;
using OpenPathologic.Formats.Vfs;

namespace OpenPathologic.Formats.Scenes;

/// <summary>Direct world script and indoor ISC paths keyed by their declared scene names.</summary>
public sealed record WorldDefinition(string Script, IReadOnlyDictionary<string, string> IndoorScenes);

/// <summary>Reads direct and shared indoor declarations from borrowed archives. Does not dispose them. Not thread-safe.</summary>
public static class WorldReader
{
    private const int MaxXmlSize = 1024 * 1024;
    private const int MaxTotalSize = 16 * 1024 * 1024;
    private const int MaxIndoorCount = 512;

    /// <summary>Resolves a direct Name or one inherited from an ISC wrapper. Includes one level of shared Scenes lists.</summary>
    public static WorldDefinition Read(VfsArchive worlds, VfsArchive scenes, string path)
    {
        ArgumentNullException.ThrowIfNull(worlds);
        ArgumentNullException.ThrowIfNull(scenes);
        int remaining = MaxTotalSize;
        VfsEntry world = worlds.GetEntry(path);
        XmlElement root = Load(worlds, world, "World");
        if (root.SelectNodes("Script")!.Cast<XmlElement>().ToArray() is not [var script])
            throw new MalformedDataException("Expected one world script.", world.Path, world.Offset);
        string key = SceneReader.Key(SceneReader.ReadText(script, world), world);
        if (!key.EndsWith(".bin", StringComparison.OrdinalIgnoreCase))
            throw new UnsupportedFormatException("Expected a BIN world script.", world.Path, world.Offset);

        var indoor = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int declarationCount = 0;
        var sharedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (XmlElement link in root.SelectNodes("Scenes/reference[@node='Scenes/']")!)
        {
            string pathKey = SceneReader.Key(link.GetAttribute("filename"), world);
            if (!pathKey.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                throw new UnsupportedFormatException("Expected a shared scene XML.", world.Path, world.Offset);
            VfsEntry shared = worlds.GetEntry(pathKey);
            XmlElement list = Load(worlds, shared, "Scenes");
            if (list["reference"] != null)
                throw new UnsupportedFormatException("Nested scene lists are unsupported.", shared.Path, shared.Offset);
            foreach (XmlElement element in list.SelectNodes("Indoor")!) AddIndoor(element, shared);
        }
        foreach (XmlElement element in root.SelectNodes("Scenes/Indoor")!) AddIndoor(element, world);
        return new WorldDefinition(key, indoor.AsReadOnly());

        void AddIndoor(XmlElement element, VfsEntry source)
        {
            if (++declarationCount > MaxIndoorCount)
                throw new UnsupportedFormatException("Too many indoor scenes.", source.Path, source.Offset);
            string file = IndoorKey(SceneReader.ReadText(element, source), source);
            // The shared list repeats two identical ISC paths. Distinct paths must still have unique names.
            if (source != world && !sharedFiles.Add(file)) return;
            VfsEntry entry = scenes.GetEntry(file);
            XmlElement scene = Load(scenes, entry, "Scene");
            if (scene["Name"] == null &&
                scene.SelectNodes("reference[@node='Scene']")!.Cast<XmlElement>().ToArray() is [var link])
            {
                entry = scenes.GetEntry(IndoorKey(link.GetAttribute("filename"), entry));
                scene = Load(scenes, entry, "Scene");
            }
            if (scene.SelectNodes("Name")!.Cast<XmlElement>().ToArray() is not [var name])
                throw new UnsupportedFormatException("Expected a unique indoor scene name.", entry.Path, entry.Offset);
            if (!indoor.TryAdd(SceneReader.ReadText(name, entry), file))
                throw new UnsupportedFormatException("Ambiguous indoor scene name.", entry.Path, entry.Offset);
        }

        XmlElement Load(VfsArchive archive, VfsEntry entry, string rootName)
        {
            if (entry.Size > MaxXmlSize || entry.Size > remaining)
                throw new UnsupportedFormatException("World XML exceeds the size limit.", entry.Path, entry.Offset);
            remaining -= (int)entry.Size;
            var bytes = new byte[entry.Size];
            archive.ReadPrefix(entry.Path, bytes);
            return SceneReader.ParseXml(bytes, entry, rootName);
        }
    }

    private static string IndoorKey(string value, VfsEntry entry)
    {
        string key = SceneReader.Key(value, entry);
        return key.EndsWith(".isc", StringComparison.OrdinalIgnoreCase) ? key
            : throw new UnsupportedFormatException("Expected an indoor ISC.", entry.Path, entry.Offset);
    }
}
