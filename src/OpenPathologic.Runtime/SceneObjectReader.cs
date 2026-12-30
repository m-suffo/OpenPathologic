using System.Globalization;
using System.Xml;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Vfs;

namespace OpenPathologic.Runtime;

/// <summary>One named actor with an Extras file, as declared by a scene chain. Properties are the integer
/// <c>Properties</c> children, sounds map a script key to a file name.</summary>
public sealed record SceneObject(string Name, string Extras, string? Script, IReadOnlyDictionary<string, int> Properties,
    IReadOnlyDictionary<string, string> Sounds, int? ContainerCapacity, bool IsUsable)
{
    /// <summary>Extras declaring the sounds, possibly inherited by an outdoor door.</summary>
    public string SoundTable { get; init; } = Extras;

    /// <summary>The spoken lines of a character: property name (c1, d1m2) to the face clip that holds the line.</summary>
    public IReadOnlyDictionary<string, string> Voices { get; init; } = new Dictionary<string, string>();
}

/// <summary>Scene name (first <c>Name</c> element in the chain) and its actors with Extras, in traversal order.</summary>
public sealed record SceneObjects(string? SceneName, IReadOnlyList<SceneObject> Objects)
{
    /// <summary>First declared scene nailed flag, used by the container scripts.</summary>
    public int? Nailed { get; init; }
}

/// <summary>Reads the Extras of named actors in an ISC chain using caller-owned archives. Does not dispose them.
/// ENG-33 D1-D: SceneReader keeps only the door lock flag, and its file was outside this task. Move here to Formats later.</summary>
public static class SceneObjectReader
{
    private const int MaxXmlSize = 1024 * 1024;
    private const int MaxSceneCount = 128;
    private const int MaxObjectCount = 4096;

    /// <summary>Follows <c>reference node="Scene"</c> breadth-first, like SceneReader. A later declaration of the same
    /// actor name replaces nothing: the first one wins, matching the order the wrappers are read in.</summary>
    public static SceneObjects Read(VfsArchive scenes, VfsArchive actors, string scenePath)
    {
        return Read(scenes, actors, scenePath, doorsOnly: false);
    }

    /// <summary>Reads scripted entrances and exits, including doors between interiors.</summary>
    public static SceneObjects ReadDoors(VfsArchive scenes, VfsArchive actors, string scenePath) =>
        Read(scenes, actors, scenePath, doorsOnly: true);

    /// <summary>Reads the town's entrances and its usable street objects (<see cref="TownObjectExtras"/>), the only scripted town objects other than characters.</summary>
    public static SceneObjects ReadTown(VfsArchive scenes, VfsArchive actors, string scenePath) =>
        Read(scenes, actors, scenePath, doorsOnly: true, withBins: true);

    /// <summary>Extras of the street bins of the town.</summary>
    public const string RubbishBinExtras = "rubbish_bin.xml";

    /// <summary>Extras of the usable street objects the town read keeps besides the entrances: the bins, the urns and the water sources.</summary>
    public static readonly IReadOnlyList<string> TownObjectExtras =
        [RubbishBinExtras, "urna.xml", "barrel_water.xml", "fontan_water.xml", "kolonka_water.xml"];

    /// <summary>Reads containers and optionally the beds bound alongside them, without parsing unrelated NPC properties.</summary>
    public static SceneObjects ReadContainers(VfsArchive scenes, VfsArchive actors, string scenePath, bool includeBeds = false) =>
        Read(scenes, actors, scenePath, doorsOnly: false, containersOnly: true, includeBeds: includeBeds);

    /// <summary>Mesh enabled by FindGeometry("object") in a scripted pickup's Extras.</summary>
    public static string? ReadObjectMesh(VfsArchive actors, string extras)
    {
        ArgumentNullException.ThrowIfNull(actors);
        ArgumentNullException.ThrowIfNull(extras);
        return Load(actors, actors.GetEntry(extras), isScene: false)["geometries"]?["object"]?.InnerText.Trim();
    }

    private static SceneObjects Read(VfsArchive scenes, VfsArchive actors, string scenePath, bool doorsOnly, bool containersOnly = false,
        bool withBins = false, bool includeBeds = false)
    {
        ArgumentNullException.ThrowIfNull(scenes);
        ArgumentNullException.ThrowIfNull(actors);
        ArgumentNullException.ThrowIfNull(scenePath);
        bool outdoor = scenePath.EndsWith(".osc", StringComparison.OrdinalIgnoreCase);
        var pending = new Queue<string>([scenePath]);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { scenePath };
        var objects = new List<SceneObject>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? sceneName = null;
        int? nailed = null;
        while (pending.TryDequeue(out string? current))
        {
            VfsEntry entry = scenes.GetEntry(current);
            foreach (XmlElement element in Load(scenes, entry, isScene: true).ChildNodes.OfType<XmlElement>())
            {
                if (element.Name == "Name" && sceneName == null) sceneName = element.InnerText.Trim();
                else if (containersOnly && element.Name == "Properties" && element["nailed"] is { } flag)
                    nailed ??= Integer(flag, entry);
                else if (element.Name == "reference" && element.GetAttribute("node") == "Scene")
                {
                    string target = element.GetAttribute("filename").Trim();
                    if (!target.EndsWith(outdoor ? ".osc" : ".isc", StringComparison.OrdinalIgnoreCase)) continue;
                    if (seen.Add(target)) pending.Enqueue(target);
                    if (seen.Count > MaxSceneCount)
                        throw new UnsupportedFormatException("Too many referenced scenes.", entry.Path, entry.Offset);
                }
                else if (element.Name == "Actor" && element.HasAttribute("Name") && element.HasAttribute("Extras"))
                {
                    string name = element.GetAttribute("Name").Trim();
                    string extras = element.GetAttribute("Extras").Trim();
                    if (containersOnly && !extras.StartsWith("container", StringComparison.OrdinalIgnoreCase) &&
                        !(includeBeds && extras.Equals("bed.xml", StringComparison.OrdinalIgnoreCase))) continue;
                    // Both directions between the two interiors use the same one-link wrapper as a town entrance.
                    bool doorName = name.Contains("@door", StringComparison.OrdinalIgnoreCase);
                    bool interiorLink = !outdoor && doorName && extras.Equals("outdoor_door.xml", StringComparison.OrdinalIgnoreCase);
                    bool fatherDoor = scenePath.Equals("city_burah.osc", StringComparison.OrdinalIgnoreCase) &&
                        doorName && extras.Equals("burah_father_door.xml", StringComparison.OrdinalIgnoreCase);
                    if (doorsOnly && !fatherDoor && !interiorLink && !(withBins && TownObjectExtras.Contains(extras, StringComparer.OrdinalIgnoreCase)) &&
                        (!doorName || !extras.StartsWith(outdoor ? "outdoor_door" : "indoor_door", StringComparison.OrdinalIgnoreCase) ||
                         !extras.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))) continue;
                    if (!names.Add(name)) continue;
                    if (objects.Count == MaxObjectCount)
                        throw new UnsupportedFormatException("Too many scene objects.", entry.Path, entry.Offset);
                    objects.Add(ReadExtras(actors, name, extras, outdoor ? 2 : interiorLink ? 1 : 0));
                }
            }
        }
        return new SceneObjects(sceneName, objects.AsReadOnly()) { Nailed = nailed };
    }

    /// <summary>Reads only the script binding of an actor spawned by AddActor. Voice property references are not integers.</summary>
    public static SceneObject ReadCharacter(VfsArchive actors, string name, string extras)
    {
        ArgumentNullException.ThrowIfNull(actors);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(extras);
        XmlElement root = Load(actors, actors.GetEntry(extras), isScene: false);
        string? script = root["Script"]?.InnerText.Trim();
        // Guards declare no script of their own and inherit one through a single Extras reference.
        if (script == null && root["reference"] is { } link && link.GetAttribute("node") == "Extras")
            script = Load(actors, actors.GetEntry(link.GetAttribute("filename").Trim()), isScene: false)["Script"]?.InnerText.Trim();
        return new SceneObject(name, extras, script, new Dictionary<string, int>(),
            new Dictionary<string, string>(), null, true)
        { Voices = root["Properties"] is { } properties && IsVoiceTable(properties, extras) ? ReadVoices(actors, properties) : new Dictionary<string, string>() };
    }

    // A campaign table names its own lines by day and adds the ones all campaigns share.
    private static Dictionary<string, string> ReadVoices(VfsArchive actors, XmlElement table)
    {
        var voices = new Dictionary<string, string>(StringComparer.Ordinal);
        XmlElement? next = table;
        for (int depth = 0; depth < 2 && next?["reference"] is { } link; depth++)
        {
            string file = link.GetAttribute("filename").Trim();
            if (!actors.Contains(file)) break;
            VfsEntry entry = actors.GetEntry(file);
            string[] path = link.GetAttribute("node").Split('/');
            next = path.Length == 2 ? Load(actors, entry, isScene: false, path[0])[path[1]] : null;
            foreach (XmlElement line in next?.ChildNodes.OfType<XmlElement>() ?? [])
                if (line.Name != "reference") voices.TryAdd(line.Name, line.InnerText.Trim());
        }
        return voices;
    }

    private static SceneObject ReadExtras(VfsArchive actors, string name, string extras, int remainingLinks)
    {
        VfsEntry entry = actors.GetEntry(extras);
        XmlElement root = Load(actors, entry, isScene: false);
        var properties = new Dictionary<string, int>(StringComparer.Ordinal);
        var sounds = new Dictionary<string, string>(StringComparer.Ordinal);
        string? script = null;
        int? capacity = null;
        foreach (XmlElement element in root.ChildNodes.OfType<XmlElement>())
        {
            switch (element.Name)
            {
                case "Script":
                    script = element.InnerText.Trim();
                    break;
                case "ContainerCapacity":
                    capacity = Integer(element, entry);
                    break;
                case "Properties":
                    // Voice table references are metadata, not script integers. Only the single empty
                    // reference is known here. Mixed layouts (e.g. inherited properties) still fail.
                    if (IsVoiceTable(element, extras)) break;
                    foreach (XmlElement property in element.ChildNodes.OfType<XmlElement>())
                    {
                        if (property.GetAttribute("type") != "int")
                            throw new UnsupportedFormatException("Unsupported Extras property type.", entry.Path, entry.Offset);
                        if (!properties.TryAdd(property.Name, Integer(property, entry)))
                            throw new MalformedDataException("Duplicate Extras property.", entry.Path, entry.Offset);
                    }
                    break;
                case "Sounds":
                    foreach (XmlElement sound in element.ChildNodes.OfType<XmlElement>())
                        sounds[sound.Name] = sound.InnerText.Trim();
                    break;
            }
        }
        var item = new SceneObject(name, extras, script, properties, sounds, capacity, root["usable"] != null);
        // The warehouse ID wrapper references the ordinary usable container and declares no script of its own.
        if (extras.Equals("container_id.xml", StringComparison.OrdinalIgnoreCase) &&
            root["reference"] is { } container && container.GetAttribute("node") == "Extras" &&
            container.GetAttribute("filename") == "container.xml" && script == null)
            return ReadExtras(actors, name, "container.xml", 0) with { Extras = extras };
        if (root["reference"] is not { } link || !extras.StartsWith("outdoor_", StringComparison.OrdinalIgnoreCase)) return item;
        // Region wrapper -> region defaults -> script and sounds. No conflicting fields observed.
        if (remainingLinks == 0 || link.GetAttribute("node") != "Extras" || root.GetElementsByTagName("reference").Count != 1 ||
            script != null || sounds.Count != 0)
            throw new UnsupportedFormatException("Unsupported outdoor door inheritance.", entry.Path);
        SceneObject inherited = ReadExtras(actors, name, link.GetAttribute("filename").Trim(), remainingLinks - 1);
        foreach (var property in inherited.Properties)
            if (!properties.TryAdd(property.Key, property.Value))
                throw new UnsupportedFormatException("Ambiguous outdoor door property.", entry.Path);
        return inherited with { Extras = extras, Properties = properties };
    }

    private static bool IsVoiceTable(XmlElement properties, string extras)
    {
        if (Protagonist.All.FirstOrDefault(hero => extras.StartsWith(hero.TalkPrefix, StringComparison.OrdinalIgnoreCase))?.TalkPrefix is not { } prefix ||
            !extras.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) || extras.Length <= prefix.Length + 4 ||
            properties.ChildNodes.OfType<XmlElement>().Take(2).ToArray() is not [{ Name: "reference", HasChildNodes: false } link] ||
            !string.IsNullOrWhiteSpace(properties.InnerText) ||
            link.Attributes.Count != 2 || link.GetAttribute("filename") is not ("voiceover_danko.xml" or "voiceover_burah.xml" or "voiceover_klara.xml"))
            return false;
        return link.GetAttribute("node").Equals("voiceover/" + extras[prefix.Length..^4], StringComparison.OrdinalIgnoreCase);
    }

    private static int Integer(XmlElement element, VfsEntry entry) =>
        int.TryParse(element.InnerText.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int value)
            ? value : throw new MalformedDataException("Invalid Extras integer.", entry.Path, entry.Offset);

    private static XmlElement Load(VfsArchive archive, VfsEntry entry, bool isScene, string? rootName = null)
    {
        if (entry.Size > MaxXmlSize) throw new UnsupportedFormatException("XML exceeds the size limit.", entry.Path, entry.Offset);
        byte[] bytes = new byte[entry.Size];
        archive.ReadPrefix(entry.Path, bytes);
        // Five unrelated OSC actor names contain bare ampersands. Preserve byte values and XML entities.
        if (isScene && entry.Path.EndsWith(".osc", StringComparison.OrdinalIgnoreCase) && bytes.Contains((byte)'&'))
        {
            string text = System.Text.Encoding.Latin1.GetString(bytes);
            bytes = System.Text.Encoding.Latin1.GetBytes(System.Text.RegularExpressions.Regex.Replace(text,
                "&(?!(?:amp|quot|apos|lt|gt|#[0-9]+|#x[0-9A-Fa-f]+);)", "&amp;",
                System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(1)));
        }
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            // ISC files may carry trailing elements after the root; only the first element is read.
            ConformanceLevel = isScene ? ConformanceLevel.Fragment : ConformanceLevel.Document
        };
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            using var reader = XmlReader.Create(stream, settings);
            var document = new XmlDocument { XmlResolver = null };
            XmlElement? root = reader.MoveToContent() == XmlNodeType.Element ? document.ReadNode(reader) as XmlElement : null;
            string expected = rootName ?? (isScene ? "Scene" : "Extras");
            return root?.Name == expected ? root
                : throw new MalformedDataException("Unexpected XML root.", entry.Path, entry.Offset);
        }
        catch (XmlException error)
        {
            throw new MalformedDataException("Invalid scene object XML.", entry.Path, entry.Offset, error);
        }
    }
}
