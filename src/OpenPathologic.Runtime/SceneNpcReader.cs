using System.Xml;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Vfs;

namespace OpenPathologic.Runtime;

/// <summary>A scripted character a scene chain places: its actor name, Extras file, script and the name of its point.</summary>
public sealed record SceneNpc(string Name, string Extras, string Script, string Point);

/// <summary>A <c>mtrigger_actor.bin</c> area: the actor whose Actors.vfs record is its volume, and the actor it names
/// in the Extras <c>Name</c> property, which receives the area's name when the player enters.</summary>
public sealed record SceneActorTrigger(string Name, string Target);

/// <summary>Characters with a script and trigger areas of one scene chain, in traversal order.</summary>
public sealed record SceneNpcs(IReadOnlyList<SceneNpc> Npcs, IReadOnlyList<SceneActorTrigger> Triggers);

/// <summary>Finds scripted characters and actor trigger areas independently of the integer property reader.
/// Uses caller-owned archives. Not thread-safe.</summary>
public static class SceneNpcReader
{
    private const int MaxXmlSize = 1024 * 1024;
    private const int MaxSceneCount = 128;
    private const int MaxActorCount = 4096;
    private const string TriggerScript = "mtrigger_actor.bin";

    /// <summary>Follows <c>reference node="Scene"</c> breadth-first. A character is a named actor with Extras and a
    /// <c>Location</c> whose Extras name a script; a trigger is a named actor without a location whose script is
    /// <c>mtrigger_actor.bin</c>. The first declaration of a name wins.</summary>
    public static SceneNpcs Read(VfsArchive scenes, VfsArchive actors, string scenePath)
    {
        ArgumentNullException.ThrowIfNull(scenes);
        ArgumentNullException.ThrowIfNull(actors);
        ArgumentNullException.ThrowIfNull(scenePath);
        var pending = new Queue<string>([scenePath]);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { scenePath };
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var extrasCache = new Dictionary<string, XmlElement>(StringComparer.OrdinalIgnoreCase);
        var npcs = new List<SceneNpc>();
        var triggers = new List<SceneActorTrigger>();
        int count = 0;
        while (pending.TryDequeue(out string? current))
        {
            VfsEntry entry = scenes.GetEntry(current);
            foreach (XmlElement element in Load(scenes, entry, "Scene").ChildNodes.OfType<XmlElement>())
            {
                if (element.Name == "reference" && element.GetAttribute("node") == "Scene")
                {
                    string target = element.GetAttribute("filename").Trim();
                    if (!target.EndsWith(".isc", StringComparison.OrdinalIgnoreCase)) continue;
                    if (seen.Add(target)) pending.Enqueue(target);
                    if (seen.Count > MaxSceneCount)
                        throw new UnsupportedFormatException("Too many referenced scenes.", entry.Path, entry.Offset);
                    continue;
                }
                if (element.Name != "Actor" || !element.HasAttribute("Name") || !element.HasAttribute("Extras")) continue;
                if (++count > MaxActorCount) throw new UnsupportedFormatException("Too many scene actors.", entry.Path, entry.Offset);
                string name = element.GetAttribute("Name").Trim();
                string extras = element.GetAttribute("Extras").Trim();
                if (!extras.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) || names.Contains(name)) continue;
                if (!extrasCache.TryGetValue(extras, out XmlElement? root))
                {
                    VfsEntry extrasEntry;
                    try { extrasEntry = actors.GetEntry(extras); }
                    catch (KeyNotFoundException) { continue; }
                    extrasCache.Add(extras, root = Load(actors, extrasEntry, "Extras"));
                }
                string? script = root["Script"]?.InnerText.Trim();
                if (string.IsNullOrEmpty(script)) continue;
                string point = element.GetAttribute("Location").Trim();
                if (point.Length != 0)
                {
                    names.Add(name);
                    npcs.Add(new SceneNpc(name, extras, script, point));
                }
                else if (script.Equals(TriggerScript, StringComparison.OrdinalIgnoreCase) &&
                    root["Properties"]?["Name"]?.InnerText.Trim() is { Length: > 0 } targetName)
                {
                    names.Add(name);
                    triggers.Add(new SceneActorTrigger(name, targetName));
                }
            }
        }
        return new SceneNpcs(npcs.AsReadOnly(), triggers.AsReadOnly());
    }

    private static XmlElement Load(VfsArchive archive, VfsEntry entry, string rootName)
    {
        if (entry.Size > MaxXmlSize) throw new UnsupportedFormatException("XML exceeds the size limit.", entry.Path, entry.Offset);
        byte[] bytes = new byte[entry.Size];
        archive.ReadPrefix(entry.Path, bytes);
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            using var reader = XmlReader.Create(stream, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                // ISC files may carry trailing elements after the root; only the first element is read.
                ConformanceLevel = ConformanceLevel.Fragment
            });
            var document = new XmlDocument { XmlResolver = null };
            XmlElement? root = reader.MoveToContent() == XmlNodeType.Element ? document.ReadNode(reader) as XmlElement : null;
            return root?.Name == rootName ? root : throw new MalformedDataException("Unexpected XML root.", entry.Path, entry.Offset);
        }
        catch (XmlException error)
        {
            throw new MalformedDataException("Invalid scene XML.", entry.Path, entry.Offset, error);
        }
    }
}
