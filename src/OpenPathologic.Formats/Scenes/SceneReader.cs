using System.Globalization;
using System.Numerics;
using System.Xml;
using OpenPathologic.Formats.Vfs;

namespace OpenPathologic.Formats.Scenes;

/// <summary>Level declaration and its stored geometry key.</summary>
public sealed record SceneLevel(string Name, string GeometryName);

/// <summary>Terrain declaration (<c>Land</c>) and the geometry key stored in its Actors.vfs record.</summary>
public sealed record SceneLand(string Name, string GeometryName);

/// <summary>A reference the original data leaves dangling. Kind is one of <c>actor-record</c>,
/// <c>door-extras</c> or <c>typed-actor-point</c>. Name is the missing resource or point, Scene the declaring scene.</summary>
public sealed record SceneMissingReference(string Kind, string Name, string Scene);

/// <summary>Named actor occurrence with its decoded binary record.</summary>
public sealed record SceneActorDeclaration(string Name, SceneActor Actor)
{
    /// <summary>Group declared by an outdoor static actor's Extras, used by EnableSubsets.</summary>
    public int? GroupId { get; init; }

    /// <summary>Extras key of the declaration, or null without one.</summary>
    public string? Extras { get; init; }

    /// <summary>Door lock flag from Extras, or null if no flag was declared.</summary>
    public bool? IsLocked { get; init; }

    /// <summary>Point selected by a type-4 or type-5 declaration.</summary>
    public ScenePoint? Location { get; init; }
}

/// <summary>Direct XML actor with a point and Extras key instead of a named binary record.</summary>
public sealed record SceneTypedActor(string Type, string Extras, ScenePoint Location);

/// <summary>Point in the original coordinate system.</summary>
public sealed record ScenePoint(string Name, Vector3 Position, Vector3 Direction);

/// <summary>Declarations from each reachable scene once, without runtime overrides.</summary>
public sealed record SceneDeclarations(IReadOnlyList<SceneLevel> Levels,
    IReadOnlyList<SceneActorDeclaration> Actors, IReadOnlyList<ScenePoint> Points)
{
    /// <summary>Ambient triple in the original ISC units, if declared.</summary>
    public Vector3? Ambient { get; init; }

    /// <summary>Dangling references that were skipped, in traversal order.</summary>
    public IReadOnlyList<SceneMissingReference> MissingReferences { get; init; } = [];

    /// <summary>Terrain declarations in traversal order. Only OSC scenes declare them.</summary>
    public IReadOnlyList<SceneLand> Lands { get; init; } = [];

    /// <summary>Script names in traversal order. Not executed.</summary>
    public IReadOnlyList<string> Scripts { get; init; } = [];

    /// <summary>Unnamed XML actors in traversal order. Scripts and sounds are not executed.</summary>
    public IReadOnlyList<SceneTypedActor> TypedActors { get; init; } = [];
}

/// <summary>Reads ISC and OSC chains using caller-owned archives. Does not dispose them. Not thread-safe.</summary>
public sealed class SceneReader
{
    private const int MaxSceneCount = 128;
    private const int MaxXmlSize = 1024 * 1024;
    private const int MaxActorSize = 16 * 1024 * 1024;
    private const int MaxTotalSize = 64 * 1024 * 1024;
    private const int MaxDeclarationCount = 8192;
    private const int MaxMissingReferenceCount = 256;
    private readonly VfsArchive _scenes;
    private readonly VfsArchive _actors;

    /// <summary>Uses the Scenes and Actors archives, respectively.</summary>
    public SceneReader(VfsArchive scenes, VfsArchive actors)
    {
        ArgumentNullException.ThrowIfNull(scenes);
        ArgumentNullException.ThrowIfNull(actors);
        _scenes = scenes;
        _actors = actors;
    }

    /// <summary>Reads direct declarations, following Scene references in breadth-first order.
    /// Resolves character and typed actor locations after reading the referenced scenes.</summary>
    public SceneDeclarations Read(string scenePath)
    {
        string path = VfsArchive.NormalizeLookupPath(scenePath);
        if (!IsSceneFile(path))
            throw new ArgumentException("Expected an ISC or OSC path.", nameof(scenePath));

        var pending = new Queue<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { path };
        var levels = new List<SceneLevel>();
        var lands = new List<SceneLand>();
        var missing = new List<SceneMissingReference>();
        var actors = new List<SceneActorDeclaration>();
        var points = new List<ScenePoint>();
        var scripts = new List<string>();
        var references = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var scenePoints = new Dictionary<string, Dictionary<string, ScenePoint?>>(StringComparer.OrdinalIgnoreCase);
        var locations = new List<(VfsEntry Scene, int Index, string Name)>();
        var typed = new List<(VfsEntry Scene, string Type, string Extras, string Location)>();
        Vector3? ambient = null;
        int remainingSize = MaxTotalSize;
        pending.Enqueue(path);
        while (pending.TryDequeue(out string? current))
        {
            VfsEntry scene = _scenes.GetEntry(current);
            XmlElement root = ParseXml(ReadBytes(_scenes, scene, MaxXmlSize), scene);
            references[current] = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            scenePoints[current] = new Dictionary<string, ScenePoint?>(StringComparer.OrdinalIgnoreCase);
            foreach (XmlNode node in root.ChildNodes)
            {
                if (node is not XmlElement element) continue;
                if (element.Name is "Actor" or "Level" or "Land" or "Point" &&
                    levels.Count + lands.Count + actors.Count + typed.Count + points.Count >= MaxDeclarationCount)
                    throw new UnsupportedFormatException("Too many scene declarations.", current, scene.Offset);
                switch (element.Name)
                {
                    case "reference":
                        string target = Key(element.GetAttribute("filename"), scene);
                        if (element.GetAttribute("node") == "Music" &&
                            target.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)) break;
                        bool isSceneXml = target.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) &&
                            !target.Contains('/') && element.Attributes.Count == 2 && !element.HasChildNodes;
                        if (element.GetAttribute("node") != "Scene" ||
                            !(IsSceneFile(target) || isSceneXml))
                            throw new UnsupportedFormatException("Unsupported scene reference.", current, scene.Offset);
                        references[current].Add(target);
                        if (seen.Add(target)) pending.Enqueue(target);
                        if (seen.Count > MaxSceneCount)
                            throw new UnsupportedFormatException("Too many referenced scenes.", current, scene.Offset);
                        break;
                    case "Actor":
                        if (!element.HasAttribute("Name") && element.HasAttribute("Type"))
                        {
                            string type = element.GetAttribute("Type");
                            if (type is not ("scripted" or "sound-fake3d") || element.HasChildNodes ||
                                element.Attributes.Count != 3)
                                throw new UnsupportedFormatException("Unsupported typed actor.", current, scene.Offset);
                            string extras = Key(element.GetAttribute("Extras"), scene);
                            VfsEntry extra = _actors.GetEntry(extras);
                            ParseXml(ReadBytes(_actors, extra, MaxXmlSize), extra, "Extras");
                            typed.Add((scene, type, extras, element.GetAttribute("Location")));
                            break;
                        }
                        AddRecord(element, scene);
                        break;
                    case "Ambient":
                        if (ambient != null)
                            throw new UnsupportedFormatException("Multiple ambient declarations are unsupported.", current, scene.Offset);
                        Vector3 color = Vector(ReadText(element, scene), scene);
                        if (Vector3.Clamp(color, Vector3.Zero, new Vector3(255)) != color)
                            throw new MalformedDataException("Ambient color outside byte range.", current, scene.Offset);
                        ambient = color;
                        break;
                    case "Script":
                        string script = element.InnerText.Trim();
                        if (script.Length != 0) scripts.Add(script);
                        break;
                    case "Level":
                    case "Land":
                        AddRecord(element, scene);
                        break;
                    case "Point":
                        string name = element.GetAttribute("Name");
                        if (string.IsNullOrWhiteSpace(name))
                            throw new MalformedDataException("Missing point name.", current, scene.Offset);
                        var point = new ScenePoint(name, Vector(element.GetAttribute("Position"), scene),
                            Vector(element.GetAttribute("Direction"), scene));
                        points.Add(point);
                        if (!scenePoints[current].TryAdd(name, point)) scenePoints[current][name] = null;
                        break;
                }
            }
        }
        foreach (var location in locations)
            actors[location.Index] = actors[location.Index] with { Location = Resolve(location.Scene, location.Name) };
        var typedActors = new List<SceneTypedActor>(typed.Count);
        foreach (var item in typed)
        {
            ScenePoint? location = Resolve(item.Scene, item.Location, allowMissing: true);
            if (location == null) AddMissing("typed-actor-point", item.Location, item.Scene.Path);
            else typedActors.Add(new SceneTypedActor(item.Type, item.Extras, location));
        }
        return new SceneDeclarations(levels.AsReadOnly(), actors.AsReadOnly(), points.AsReadOnly())
        {
            Ambient = ambient,
            Lands = lands.AsReadOnly(),
            MissingReferences = missing.AsReadOnly(),
            Scripts = scripts.AsReadOnly(),
            TypedActors = typedActors.AsReadOnly()
        };

        // Only an absent key counts as a dangling reference. Every other failure still propagates.
        VfsEntry? FindActor(string key)
        {
            try { return _actors.GetEntry(key); }
            catch (KeyNotFoundException) { return null; }
        }

        void AddMissing(string kind, string name, string scene)
        {
            if (missing.Count >= MaxMissingReferenceCount)
                throw new UnsupportedFormatException("Too many missing references.", scene, 0);
            missing.Add(new SceneMissingReference(kind, name, scene));
        }

        ScenePoint? Resolve(VfsEntry source, string name, bool allowMissing = false)
        {
            // A sibling or referring scene cannot supply a missing base point.
            if (string.IsNullOrWhiteSpace(name))
                throw new MalformedDataException("Missing actor location.", source.Path, source.Offset);
            ScenePoint? match = null;
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { source.Path };
            var queue = new Queue<string>();
            queue.Enqueue(source.Path);
            while (queue.TryDequeue(out string? path))
            {
                if (scenePoints[path].TryGetValue(name, out ScenePoint? point))
                {
                    if (match != null || point == null)
                        throw new UnsupportedFormatException("Ambiguous actor location.", source.Path, source.Offset);
                    match = point;
                }
                foreach (string target in references[path])
                    if (visited.Add(target)) queue.Enqueue(target);
            }
            if (match == null && !allowMissing)
                throw new MalformedDataException("Unknown actor location.", source.Path, source.Offset);
            return match;
        }

        byte[] ReadBytes(VfsArchive archive, VfsEntry entry, int limit)
        {
            if (entry.Size > limit || entry.Size > remainingSize)
                throw new UnsupportedFormatException("Scene data exceeds the size limit.", entry.Path, entry.Offset);
            remainingSize -= (int)entry.Size;
            var bytes = new byte[entry.Size];
            archive.ReadPrefix(entry.Path, bytes);
            return bytes;
        }

        void AddRecord(XmlElement element, VfsEntry scene)
        {
            bool isLevel = element.Name == "Level";
            bool isLand = element.Name == "Land";
            string name = Key(isLevel || isLand ? ReadText(element, scene) : element.GetAttribute("Name"), scene);
            VfsEntry? found = isLevel || isLand ? _actors.GetEntry(name) : FindActor(name);
            if (found == null)
            {
                AddMissing("actor-record", name, scene.Path);
                return;
            }
            VfsEntry entry = found;
            byte[] bytes = ReadBytes(_actors, entry, MaxActorSize);
            SceneActor actor;
            try
            {
                if (isLevel)
                {
                    levels.Add(new SceneLevel(name, SceneActorParser.ParseLevelGeometryName(bytes)));
                    return;
                }
                if (isLand)
                {
                    lands.Add(new SceneLand(name, SceneActorParser.ParseLandGeometryName(bytes)));
                    return;
                }
                actor = SceneActorParser.Parse(bytes);
            }
            catch (MalformedDataException exception)
            {
                throw new MalformedDataException(exception.Message, entry.Path, entry.Offset, exception);
            }
            catch (UnsupportedFormatException exception)
            {
                throw new UnsupportedFormatException(exception.Message, entry.Path, entry.Offset, exception);
            }
            bool? isLocked = null;
            if (actor.Door != null && element.HasAttribute("Extras"))
            {
                string extrasKey = Key(element.GetAttribute("Extras"), scene);
                VfsEntry? extraEntry = FindActor(extrasKey);
                if (extraEntry == null) AddMissing("door-extras", extrasKey, scene.Path);
                XmlElement? root = extraEntry == null ? null
                    : ParseXml(ReadBytes(_actors, extraEntry, MaxXmlSize), extraEntry, "Extras");
                foreach (XmlElement flag in root?.SelectNodes("Properties/locked")?.Cast<XmlElement>() ?? [])
                {
                    if (isLocked.HasValue)
                        throw new MalformedDataException("Duplicate door lock flag.", extraEntry!.Path, extraEntry!.Offset);
                    if (flag.HasAttribute("type") && flag.GetAttribute("type") != "int")
                        throw new UnsupportedFormatException("Unsupported door lock type.", extraEntry!.Path, extraEntry!.Offset);
                    isLocked = ReadText(flag, extraEntry!) switch
                    {
                        "0" => false,
                        "1" => true,
                        _ => throw new MalformedDataException("Invalid door lock flag.", extraEntry!.Path, extraEntry!.Offset)
                    };
                }
            }
            if (actor.RecordType is 4 or 5)
                locations.Add((scene, actors.Count, element.GetAttribute("Location")));
            int? groupId = null;
            if (actor.RecordType == 0 && scene.Path.EndsWith(".osc", StringComparison.OrdinalIgnoreCase) &&
                element.HasAttribute("Extras") && FindActor(Key(element.GetAttribute("Extras"), scene)) is { } extras)
            {
                XmlElement root = ParseXml(ReadBytes(_actors, extras, MaxXmlSize), extras, "Extras");
                foreach (XmlElement group in root.SelectNodes("Group")!.Cast<XmlElement>())
                {
                    if (groupId.HasValue)
                        throw new UnsupportedFormatException("Multiple outdoor actor groups.", extras.Path, extras.Offset);
                    if (!int.TryParse(group.GetAttribute("id"), NumberStyles.None, CultureInfo.InvariantCulture, out int id))
                        throw new MalformedDataException("Invalid outdoor actor group.", extras.Path, extras.Offset);
                    groupId = id;
                }
            }
            string declaredExtras = element.GetAttribute("Extras").Trim();
            actors.Add(new SceneActorDeclaration(name, actor)
            {
                Extras = declaredExtras.Length == 0 ? null : declaredExtras,
                IsLocked = isLocked,
                GroupId = groupId
            });
        }
    }

    // Accept only a single text node. InnerText would also flatten arbitrary nested elements.
    internal static string ReadText(XmlElement element, VfsEntry entry) =>
        element.FirstChild is XmlText text && text.NextSibling == null
            ? text.InnerText.Trim()
            : throw new MalformedDataException("Expected a plain text value.", entry.Path, entry.Offset);

    private static bool IsSceneFile(string path) =>
        path.EndsWith(".isc", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".osc", StringComparison.OrdinalIgnoreCase);

    internal static XmlElement ParseXml(byte[] bytes, VfsEntry entry, string rootName = "Scene")
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaxXmlSize
        };
        bool isScene = rootName == "Scene";
        // Scene files only: the original OSC data has bare ampersands, and its root files append a Cache element.
        if (isScene)
        {
            bytes = EscapeBareAmpersands(bytes);
            settings.ConformanceLevel = ConformanceLevel.Fragment;
        }
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            using var reader = XmlReader.Create(stream, settings);
            var document = new XmlDocument { XmlResolver = null };
            XmlElement? root;
            if (isScene)
            {
                // Fragment mode allows several top-level nodes. Accept only the first Scene and trailing Cache elements.
                root = reader.MoveToContent() == XmlNodeType.Element ? document.ReadNode(reader) as XmlElement : null;
                while (root != null && reader.MoveToContent() != XmlNodeType.None)
                {
                    if (reader.NodeType != XmlNodeType.Element || reader.Name != "Cache" || reader.NamespaceURI != "")
                        throw new MalformedDataException("Unexpected content after the scene root.", entry.Path, entry.Offset);
                    reader.Skip();
                }
            }
            else
            {
                document.Load(reader);
                root = document.DocumentElement;
            }
            if (root is not { NamespaceURI: "" } || root.Name != rootName)
                throw new MalformedDataException("Unexpected XML root.", entry.Path, entry.Offset);
            return root;
        }
        catch (XmlException exception)
        {
            throw new MalformedDataException("Invalid scene XML.", entry.Path, entry.Offset, exception);
        }
    }

    /// <summary>Replaces each ampersand that does not start an entity or character reference with
    /// <c>&amp;amp;</c>. Works on bytes, so it assumes an ASCII-compatible encoding. UTF-16 input is returned unchanged.</summary>
    private static byte[] EscapeBareAmpersands(byte[] bytes)
    {
        if (bytes.Length >= 2 && (bytes[0], bytes[1]) is (0xFE, 0xFF) or (0xFF, 0xFE) or (0, 0x3C) or (0x3C, 0))
            return bytes;
        List<byte>? output = null;
        for (int i = 0; i < bytes.Length; i++)
        {
            if (bytes[i] == (byte)'&' && !IsReference(bytes, i + 1))
            {
                if (output == null)
                {
                    output = new List<byte>(bytes.Length + 16);
                    output.AddRange(bytes.AsSpan(0, i));
                }
                output.AddRange("&amp;"u8);
            }
            else output?.Add(bytes[i]);
        }
        return output?.ToArray() ?? bytes;

        static bool IsReference(byte[] data, int start)
        {
            int end = start;
            if (end < data.Length && data[end] == (byte)'#')
            {
                end++;
                bool hex = end < data.Length && data[end] == (byte)'x';
                if (hex) end++;
                int digits = end;
                while (end < data.Length && (hex ? Uri.IsHexDigit((char)data[end]) : data[end] is >= (byte)'0' and <= (byte)'9'))
                    end++;
                return end > digits && end < data.Length && data[end] == (byte)';';
            }
            if (end >= data.Length || !(char.IsAsciiLetter((char)data[end]) || data[end] is (byte)'_' or (byte)':'))
                return false;
            while (end < data.Length &&
                (char.IsAsciiLetterOrDigit((char)data[end]) || data[end] is (byte)'_' or (byte)':' or (byte)'-' or (byte)'.'))
                end++;
            return end < data.Length && data[end] == (byte)';';
        }
    }

    internal static string Key(string value, VfsEntry scene) =>
        !string.IsNullOrWhiteSpace(value) && VfsArchive.TryNormalizePath(value, out string? key)
            ? key : throw new MalformedDataException("Invalid scene resource key.", scene.Path, scene.Offset);

    private static Vector3 Vector(string value, VfsEntry scene)
    {
        string[] fields = value.Split((char[]?)null, 4, StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length != 3)
            throw new MalformedDataException("Expected a three-component vector.", scene.Path, scene.Offset);
        return new Vector3(Component(fields[0]), Component(fields[1]), Component(fields[2]));

        float Component(string field) =>
            float.TryParse(field, NumberStyles.Float, CultureInfo.InvariantCulture, out float result) && float.IsFinite(result)
                ? result : throw new MalformedDataException("Invalid vector component.", scene.Path, scene.Offset);
    }
}
