using System.Globalization;
using System.Numerics;
using System.Xml;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Formats.Scripts;
using OpenPathologic.Formats.Vfs;

namespace OpenPathologic.Runtime;

/// <summary>An actor a scene file declares whose Extras name a script the import has. Position is in scene units.</summary>
public sealed record ScenePlacedActor(string Name, string Extras, string Script, Vector3 Position, Vector3 Direction, string? Point = null);

/// <summary>Finds direct scripted actors and the town's referenced fire lights and barricades. Uses caller-owned archives.</summary>
public static class SceneQuestActorReader
{
    private const int MaxXmlSize = 1024 * 1024;
    private const int MaxActorCount = 4096;

    /// <summary>Reads <paramref name="scenePath"/>. <paramref name="loadPoints"/> returns the points of its scene chain and is
    /// called only for a Location. Static records and lights use their stored centre, including grouped lights.</summary>
    public static IReadOnlyList<ScenePlacedActor> Read(VfsArchive scenes, VfsArchive actors, string scenePath,
        Func<IReadOnlyList<ScenePoint>> loadPoints, Func<string, bool> isImported)
    {
        ArgumentNullException.ThrowIfNull(scenes);
        ArgumentNullException.ThrowIfNull(actors);
        ArgumentNullException.ThrowIfNull(scenePath);
        ArgumentNullException.ThrowIfNull(loadPoints);
        ArgumentNullException.ThrowIfNull(isImported);
        var placed = new List<ScenePlacedActor>();
        foreach (XmlElement element in Declarations(scenes, scenePath))
        {
            string name = element.GetAttribute("Name").Trim();
            string extras = element.GetAttribute("Extras").Trim();
            if (!extras.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)) continue;
            VfsEntry extrasEntry;
            try { extrasEntry = actors.GetEntry(extras); }
            catch (KeyNotFoundException) { continue; }
            string? script = Load(actors, extrasEntry)["Script"]?.InnerText.Trim();
            if (string.IsNullOrEmpty(script) || script != QuestNatives.BurnScript && !isImported(script)) continue;
            string location = element.GetAttribute("Location").Trim();
            if (location.Length != 0)
            {
                if (WorldStart.FindLocator(loadPoints(), location) is { } point)
                    placed.Add(new ScenePlacedActor(name, extras, script, point.Position, point.Direction,
                        scenePath.EndsWith(".isc", StringComparison.OrdinalIgnoreCase) ? location : null));
                continue;
            }
            // A static record: its bounds centre stands for the place (the model carries its own world coordinates).
            VfsEntry record;
            try { record = actors.GetEntry(name); }
            catch (KeyNotFoundException) { continue; }
            if (record.Size > MaxXmlSize) throw new UnsupportedFormatException("Actor record exceeds the size limit.", record.Path, record.Offset);
            byte[] bytes = new byte[record.Size];
            actors.ReadPrefix(record.Path, bytes);
            if (script == QuestNatives.BurnScript)
            {
                placed.Add(new ScenePlacedActor(name, extras, script, TriggerArea.Parse(bytes).Center, Vector3.UnitZ));
                continue;
            }
            SceneActor actor = SceneActorParser.Parse(bytes);
            if (actor.RecordType == 0 || (actor.RecordType is 1 or 2 && script == "light_fire.bin"))
                placed.Add(new ScenePlacedActor(name, extras, script, actor.Center, Vector3.UnitZ));
        }
        return placed.AsReadOnly();
    }

    /// <summary>The integers and numbers an Extras file or a scene file declares, by name. The files it refers to are not followed.</summary>
    public static IReadOnlyDictionary<string, object> Properties(VfsArchive archive, string path)
    {
        ArgumentNullException.ThrowIfNull(archive);
        ArgumentNullException.ThrowIfNull(path);
        var values = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (XmlElement property in Load(archive, archive.GetEntry(path))["Properties"]?.ChildNodes.OfType<XmlElement>() ?? [])
        {
            string text = property.InnerText.Trim();
            object? value = property.GetAttribute("type") switch
            {
                "int" => int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int whole) ? whole : null,
                "float" => float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float number) && float.IsFinite(number) ? number : null,
                _ => text
            };
            values[property.Name] = value ?? throw new MalformedDataException("An Extras property is not a number.", path);
        }
        return values;
    }

    private static IEnumerable<XmlElement> Declarations(VfsArchive scenes, string scenePath, bool triggers = false)
    {
        const int maxScenes = 128;
        bool isHouse = scenePath.EndsWith(".isc", StringComparison.OrdinalIgnoreCase);
        var pending = new Queue<string>([scenePath]);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { scenePath };
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int count = 0;
        while (pending.TryDequeue(out string? path))
        {
            VfsEntry entry = scenes.GetEntry(path);
            foreach (XmlElement element in Load(scenes, entry).ChildNodes.OfType<XmlElement>())
            {
                if (element.Name == "reference" && element.GetAttribute("node") == "Scene")
                {
                    string target = element.GetAttribute("filename").Trim();
                    if ((target.EndsWith(".osc", StringComparison.OrdinalIgnoreCase) ||
                        (triggers || isHouse) && target.EndsWith(".isc", StringComparison.OrdinalIgnoreCase)) && seen.Add(target))
                    {
                        if (seen.Count > maxScenes) throw new UnsupportedFormatException("Too many referenced scenes.", path, entry.Offset);
                        pending.Enqueue(target);
                    }
                    continue;
                }
                if (element.Name != "Actor" || !element.HasAttribute("Name") || !element.HasAttribute("Extras")) continue;
                if (++count > MaxActorCount) throw new UnsupportedFormatException("Too many scene actors.", path, entry.Offset);
                // Several idle people of a house have the same name, each at a point of its own.
                string point = isHouse ? "@" + element.GetAttribute("Location").Trim() : "";
                if (!names.Add(element.GetAttribute("Name").Trim() + point)) continue;
                // Other referenced scripts belong to the door, object and NPC readers.
                if (triggers || path == scenePath || element.GetAttribute("Extras").Trim() is "light_fire.xml" or "light_fire_id.xml" or "barricade.xml" ||
                    isHouse && element.GetAttribute("Extras").Trim() == "disp_idler.xml")
                    yield return element;
            }
        }
    }

    /// <summary>Reads the town laughter volumes and indoor exits, including the referenced base scene.</summary>
    public static IEnumerable<SceneTrigger> ReadTriggers(VfsArchive scenes, VfsArchive actors, string scenePath)
    {
        ArgumentNullException.ThrowIfNull(scenes);
        ArgumentNullException.ThrowIfNull(actors);
        ArgumentNullException.ThrowIfNull(scenePath);
        foreach (XmlElement element in Declarations(scenes, scenePath, triggers: true))
        {
            string extras = element.GetAttribute("Extras").Trim();
            if (extras is not ("tower_trigger.xml" or "trigger_indoor_door.xml")) continue;
            string name = element.GetAttribute("Name").Trim();
            XmlElement root = Load(actors, actors.GetEntry(extras));
            string? script = root["Script"]?.InnerText.Trim();
            var properties = new Dictionary<string, int>(StringComparer.Ordinal);
            var sounds = new Dictionary<string, string>(StringComparer.Ordinal);
            if (script == "trigger_tower.bin")
            {
                // This Extras uses lowercase sounds, unlike the Sounds tables in SoundCatalog.
                foreach (string key in new[] { "sound1", "sound2" })
                    sounds.Add(key, root["sounds"]?[key]?.InnerText.Trim() ?? throw new MalformedDataException("Missing laughter file.", extras));
            }
            else if (script == "trigger_idoor.bin" && int.TryParse(root["Properties"]?["locked"]?.InnerText,
                System.Globalization.CultureInfo.InvariantCulture, out int locked))
                properties.Add("locked", locked);
            else throw new MalformedDataException("Unexpected trigger script or lock.", extras);

            VfsEntry entry = actors.GetEntry(name);
            if (entry.Size > MaxXmlSize) throw new UnsupportedFormatException("Trigger exceeds size limit.", name, entry.Offset);
            byte[] bytes = new byte[entry.Size];
            actors.ReadPrefix(name, bytes);
            yield return new SceneTrigger(new SceneObject(name, extras, script, properties, sounds, null, false), TriggerArea.Parse(bytes));
        }
    }

    /// <summary>Day-one normal houses. Reads the three locator loops and parallel actor and Extras tables
    /// of scene_normal. The same seeded, exclusive irand approximation as furniture gives repeatable choices.</summary>
    public static IEnumerable<HouseCitizen> Citizens(WorldDefinition world, VfsArchive scenes, VfsArchive actors, VfsArchive scripts)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(scenes);
        ArgumentNullException.ThrowIfNull(actors);
        ArgumentNullException.ThrowIfNull(scripts);
        VfsEntry entry = scripts.GetEntry("scene_normal.bin");
        if (entry.Size > ScriptReader.MaxSize) throw new UnsupportedFormatException("House script exceeds the size limit.", entry.Path);
        byte[] bytes = new byte[entry.Size];
        scripts.ReadPrefix(entry.Path, bytes);
        ScriptData data = ScriptReader.Parse(bytes);
        var code = data.Instructions;
        if (data.UnknownOpcode != null || data.EntryIndex != 254 || code.Count != 750 ||
            code[567].TargetIndex != 0 || code[612].TargetIndex != 88 || code[618].TargetIndex != 171 ||
            !Calls(724, "AddActor")) throw Unsupported();

        var random = new Random(1);
        var reader = new SceneReader(scenes, actors);
        foreach (string scene in world.IndoorScenes.Values.Order(StringComparer.Ordinal))
        {
            XmlElement root = Load(scenes, scenes.GetEntry(scene));
            if (root["Script"]?.InnerText.Trim() != entry.Path || root["Properties"]?["nailed"]?.InnerText.Trim() != "0") continue;
            var points = reader.Read(scene).Points;
            foreach ((int first, int table, int count) in new[] { (2, 95, 5), (23, 128, 2), (44, 143, 5) })
            {
                if (code[first].Literal is not string prefix || !Calls(first + 2, "GetLocator") ||
                    !Calls(first + 13, "irand") || !Equals(SceneOperation.Decode(code[first + 12]).Value, count))
                    throw Unsupported();
                for (int i = 1; i <= points.Count; i++)
                {
                    string location = FormattableString.Invariant($"{prefix}{i}");
                    if (WorldStart.FindLocator(points, location) is not { } point) break;
                    int index = table + 6 * random.Next(count);
                    if (code[index] is not { Opcode: 4, Literal: { } name } ||
                        code[index + 83] is not { Opcode: 4, Literal: { } extras }) throw Unsupported();
                    string? script = Load(actors, actors.GetEntry(extras))["Script"]?.InnerText.Trim();
                    if (script == null || !script.StartsWith("icitizen_", StringComparison.Ordinal)) throw Unsupported();
                    yield return new HouseCitizen(scene, location, new ScenePlacedActor(name, extras, script, point.Position, point.Direction));
                }
            }
        }

        bool Calls(int pc, string name) => code[pc].ImportIndex is int index && data.Imports[index].Name == name;
        UnsupportedFormatException Unsupported() => new("Unsupported house population script layout.", entry.Path);
    }

    /// <summary>Reads the two fixed child slots of the day-one powder house. Borrows the archives.</summary>
    public static IEnumerable<ScenePlacedActor> Dobermans(VfsArchive scenes, VfsArchive actors, VfsArchive scripts, string scene)
    {
        ArgumentNullException.ThrowIfNull(scenes);
        ArgumentNullException.ThrowIfNull(actors);
        ArgumentNullException.ThrowIfNull(scripts);
        ArgumentNullException.ThrowIfNull(scene);
        const string script = "quest_d1_04_scene.bin";
        if (Load(scenes, scenes.GetEntry(scene))["Script"]?.InnerText.Trim() != script) yield break;
        VfsEntry entry = scripts.GetEntry(script);
        if (entry.Size > ScriptReader.MaxSize) throw new UnsupportedFormatException("House script exceeds the size limit.", entry.Path);
        byte[] bytes = new byte[entry.Size];
        scripts.ReadPrefix(entry.Path, bytes);
        ScriptData data = ScriptReader.Parse(bytes);
        var code = data.Instructions;
        if (data.EntryIndex != 57 || code.Count != 553 || code[370].TargetIndex != 0 ||
            !Equals(SceneOperation.Decode(code[1]).Value, 1) || !Equals(SceneOperation.Decode(code[2]).Value, 2) ||
            code[3].Opcode != 43 || code[5].Literal != "pt_child" || code[26].TargetIndex != 2 ||
            code[38].Literal != "pers_doberman" || code[527].ImportIndex is not int add || data.Imports[add].Name != "AddActor")
            throw new UnsupportedFormatException("Unsupported powder house population script.", entry.Path);
        var points = new SceneReader(scenes, actors).Read(scene).Points;
        for (int i = 0; i < 2; i++)
        {
            string location = FormattableString.Invariant($"pt_child{i + 1}");
            if (WorldStart.FindLocator(points, location) is not { } point) yield break;
            if (code[47 + 6 * i] is not { Opcode: 4, Literal: { } extras } ||
                Load(actors, actors.GetEntry(extras))["Script"]?.InnerText.Trim() is not { } actorScript)
                throw new UnsupportedFormatException("Missing powder house actor script.", entry.Path);
            yield return new ScenePlacedActor("pers_doberman", extras, actorScript, point.Position, point.Direction, location);
        }
    }

    internal static XmlElement Load(VfsArchive archive, VfsEntry entry)
    {
        if (entry.Size > MaxXmlSize) throw new UnsupportedFormatException("XML exceeds the size limit.", entry.Path, entry.Offset);
        byte[] bytes = new byte[entry.Size];
        archive.ReadPrefix(entry.Path, bytes);
        // city_base.osc contains bare ampersands in unrelated names. Match SceneObjectReader,
        // preserving existing entities and the source encoding.
        if (entry.Path.EndsWith(".osc", StringComparison.OrdinalIgnoreCase) && bytes.Contains((byte)'&'))
        {
            string text = System.Text.Encoding.Latin1.GetString(bytes);
            bytes = System.Text.Encoding.Latin1.GetBytes(System.Text.RegularExpressions.Regex.Replace(text,
                "&(?!(?:amp|quot|apos|lt|gt|#[0-9]+|#x[0-9A-Fa-f]+);)", "&amp;",
                System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(1)));
        }
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            using var reader = XmlReader.Create(stream, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                // Scene files may carry trailing elements after the root; only the first element is read.
                ConformanceLevel = ConformanceLevel.Fragment
            });
            var document = new XmlDocument { XmlResolver = null };
            return reader.MoveToContent() == XmlNodeType.Element && document.ReadNode(reader) is XmlElement root
                ? root : throw new MalformedDataException("Unexpected XML root.", entry.Path, entry.Offset);
        }
        catch (XmlException error)
        {
            throw new MalformedDataException("Invalid scene XML.", entry.Path, entry.Offset, error);
        }
    }
}
