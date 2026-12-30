using System.Globalization;
using System.Xml;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Formats.Vfs;

namespace OpenPathologic.Formats.Sounds;

/// <summary>The files of one category of music: the piece of the place, or null, and those for a fight.</summary>
public sealed record MusicTheme(string? Main, IReadOnlyList<string> Attacks);

/// <summary>Reads which music each place has: the <c>Music</c> node of a scene and the districts of <c>regions.xml</c>.</summary>
public static class MusicReader
{
    /// <summary>The districts' file in <c>Scenes.vfs</c>, named by <c>city.osc</c>.</summary>
    public const string DistrictsPath = "regions.xml";

    /// <summary>The category of a scene without districts.</summary>
    public const string General = "general";

    private const int MaxFileSize = 1 << 20, MaxSceneCount = 64;

    /// <summary>The general music of a scene, its own or that of the scenes it refers to, or null. The caller retains the archive.</summary>
    public static MusicTheme? ReadScene(VfsArchive scenes, string scenePath)
    {
        ArgumentNullException.ThrowIfNull(scenes);
        ArgumentException.ThrowIfNullOrEmpty(scenePath);
        var pending = new Queue<string>([scenePath]);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { scenePath };
        while (pending.TryDequeue(out string? path))
        {
            XmlElement scene = Read(scenes, path, "Scene");
            foreach (XmlElement element in scene.ChildNodes.OfType<XmlElement>())
            {
                string file = element.GetAttribute("filename").Trim(), node = element.GetAttribute("node");
                XmlElement? music = element.Name == "Music" ? element
                    : element.Name == "reference" && node == "Music" ? Read(scenes, file, "Music")["Music"] : null;
                if (music?[General] is { } general) return Theme(general);
                if (element.Name != "reference" || node != "Scene" || !file.EndsWith(".isc", StringComparison.OrdinalIgnoreCase) || !seen.Add(file)) continue;
                if (seen.Count > MaxSceneCount) throw new UnsupportedFormatException("Too many referenced scenes.", path);
                pending.Enqueue(file);
            }
        }
        return null;
    }

    /// <summary>The categories (<c>day</c>, <c>night</c>, <c>horror</c>) of each district, by its one-based number.</summary>
    public static IReadOnlyDictionary<int, IReadOnlyDictionary<string, MusicTheme>> ReadDistricts(VfsArchive scenes)
    {
        ArgumentNullException.ThrowIfNull(scenes);
        var districts = new Dictionary<int, IReadOnlyDictionary<string, MusicTheme>>();
        foreach (XmlElement region in Read(scenes, DistrictsPath, "Regions").ChildNodes.OfType<XmlElement>())
        {
            var themes = new Dictionary<string, MusicTheme>(StringComparer.Ordinal);
            foreach (XmlElement category in region.ChildNodes.OfType<XmlElement>())
                if (!themes.TryAdd(category.Name, Theme(category))) throw new MalformedDataException("Repeated category of music.", DistrictsPath);
            if (!int.TryParse(region.GetAttribute("id"), NumberStyles.None, CultureInfo.InvariantCulture, out int id) || !districts.TryAdd(id, themes))
                throw new MalformedDataException("Invalid or repeated district number.", DistrictsPath);
        }
        return districts;
    }

    // music.bin counts agressive1, agressive2 and so on until one is missing.
    private static MusicTheme Theme(XmlElement category)
    {
        var attacks = new List<string>();
        while (category[string.Create(CultureInfo.InvariantCulture, $"agressive{attacks.Count + 1}")] is { } attack) attacks.Add(attack.InnerText.Trim());
        return new MusicTheme(category["music"]?.InnerText.Trim(), attacks.AsReadOnly());
    }

    private static XmlElement Read(VfsArchive scenes, string path, string root)
    {
        VfsEntry entry = scenes.GetEntry(path);
        if (entry.Size > MaxFileSize) throw new UnsupportedFormatException("Music XML exceeds the size limit.", path);
        using var bytes = new MemoryStream();
        scenes.CopyEntryTo(path, bytes);
        return SceneReader.ParseXml(bytes.ToArray(), entry, root);
    }
}
