using System.Xml;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Formats.Vfs;

namespace OpenPathologic.Runtime.Tests;

// ENG-33 D1-AC: lists every actor with Extras in the scene chain of a start scene (default the town) together with
// the script its Extras name and whether the local import has that script. Real-data diagnostic, not a unit test.
internal static class TownActorsRun
{
    private const int MaxScenes = 256;

    // Lists the Actors.vfs Extras files whose name contains the filter with their script and import state.
    internal static int Extras(string directory, string filter)
    {
        using var actors = VfsArchive.Open(Path.Combine(directory, "Actors.vfs"), useCp1251: true);
#if IMPORTED_SCENE
        var imported = new HashSet<string>(Generated.ImportedScene.Objects.Keys.Concat(Generated.ImportedScene.Quests.Keys),
            StringComparer.OrdinalIgnoreCase);
#else
        var imported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
#endif
        foreach (VfsEntry entry in actors.Entries.Where(e => e.Path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) &&
            e.Path.Contains(filter, StringComparison.OrdinalIgnoreCase)).OrderBy(e => e.Path, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                XmlElement root = Load(actors, entry.Path);
                string script = root["Script"]?.InnerText.Trim() ?? "";
                Console.WriteLine($"{entry.Path} class={root["Class"]?.InnerText.Trim()} script={script} imported={imported.Contains(script)}");
            }
            catch (XmlException) { Console.WriteLine($"{entry.Path} unreadable"); }
            catch (PathologicDataException) { Console.WriteLine($"{entry.Path} unreadable"); }
        }
        return 0;
    }

    // Prints the scene points whose name contains the filter, in scene units (centimetres).
    internal static int Points(string directory, string scenePath, string filter)
    {
        using var scenes = VfsArchive.Open(Path.Combine(directory, "Scenes.vfs"), useCp1251: true);
        using var actors = VfsArchive.Open(Path.Combine(directory, "Actors.vfs"), useCp1251: true);
        OpenPathologic.Formats.Scenes.SceneDeclarations scene = new OpenPathologic.Formats.Scenes.SceneReader(scenes, actors).Read(scenePath);
        foreach (var point in scene.Points.Where(p => p.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)))
            Console.WriteLine(FormattableString.Invariant($"{point.Name} position=({point.Position.X:0.#},{point.Position.Y:0.#},{point.Position.Z:0.#})"));
        foreach (var actor in scene.Actors.Where(a => a.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)))
            Console.WriteLine($"actor {actor.Name} type={actor.Actor.GetType().Name} location={actor.Location?.Name ?? "none"}");
        return 0;
    }

    internal static int Run(string directory, string scenePath)
    {
        using var scenes = VfsArchive.Open(Path.Combine(directory, "Scenes.vfs"), useCp1251: true);
        using var actors = VfsArchive.Open(Path.Combine(directory, "Actors.vfs"), useCp1251: true);
#if IMPORTED_SCENE
        var imported = new HashSet<string>(Generated.ImportedScene.Objects.Keys.Concat(Generated.ImportedScene.Quests.Keys),
            StringComparer.OrdinalIgnoreCase);
#else
        var imported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
#endif
        var pending = new Queue<string>([scenePath]);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { scenePath };
        var extrasCache = new Dictionary<string, (string Script, string Class)?>(StringComparer.OrdinalIgnoreCase);
        var byScript = new SortedDictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        while (pending.TryDequeue(out string? current))
        {
            XmlElement root = Load(scenes, current);
            int actorCount = 0;
            foreach (XmlElement element in root.ChildNodes.OfType<XmlElement>())
            {
                if (element.Name == "reference" && element.GetAttribute("node") == "Scene")
                {
                    string target = element.GetAttribute("filename").Trim();
                    if (seen.Add(target) && (target.EndsWith(".osc", StringComparison.OrdinalIgnoreCase) ||
                        target.EndsWith(".isc", StringComparison.OrdinalIgnoreCase))) pending.Enqueue(target);
                    if (seen.Count > MaxScenes) throw new UnsupportedFormatException("Too many scenes.", current, 0);
                    continue;
                }
                if (element.Name != "Actor" || !element.HasAttribute("Extras")) continue;
                actorCount++;
                string extras = element.GetAttribute("Extras").Trim();
                if (!extrasCache.TryGetValue(extras, out (string Script, string Class)? info))
                {
                    try
                    {
                        XmlElement extrasRoot = Load(actors, extras);
                        info = (extrasRoot["Script"]?.InnerText.Trim() ?? "", extrasRoot["Class"]?.InnerText.Trim() ?? "");
                    }
                    catch (KeyNotFoundException) { info = null; }
                    extrasCache.Add(extras, info);
                }
                string script = info?.Script ?? "(no extras file)";
                if (script.Length == 0) script = "(no script)";
                string where = element.GetAttribute("Location").Trim();
                if (!byScript.TryGetValue(script, out List<string>? list)) byScript.Add(script, list = []);
                list.Add($"{element.GetAttribute("Name").Trim()}@{current}{(where.Length == 0 ? "" : ":" + where)} extras={extras}");
            }
            Console.WriteLine($"scene {current} actors-with-extras={actorCount}");
        }
        foreach ((string script, List<string> list) in byScript)
        {
            Console.WriteLine($"script {script} imported={imported.Contains(script)} count={list.Count}");
            foreach (string line in list.Take(6)) Console.WriteLine("  " + line);
        }
        if (!scenePath.Equals("city_danko.osc", StringComparison.OrdinalIgnoreCase)) return 0;
        using var worlds = VfsArchive.Open(Path.Combine(directory, "World.vfs"), useCp1251: true);
        using var scripts = VfsArchive.Open(Path.Combine(directory, "Scripts.vfs"), useCp1251: true);
        WorldDefinition definition = WorldReader.Read(worlds, scenes, "world_danko.xml");
        const string house = "r2_house_2_02_d1q04.isc";
        var dobermans = SceneQuestActorReader.Dobermans(scenes, actors, scripts, house).ToArray();
        foreach (var actor in dobermans)
            Console.WriteLine($"doberman {actor.Name}@{house}:{actor.Point} extras={actor.Extras} script={actor.Script} imported={imported.Contains(actor.Script)}");
        var residents = SceneQuestActorReader.Citizens(definition, scenes, actors, scripts).ToArray();
        foreach (var group in residents.GroupBy(c => c.Actor.Script))
        {
            Console.WriteLine($"citizen script={group.Key} imported={imported.Contains(group.Key)} count={group.Count()}");
            foreach (HouseCitizen c in group)
                Console.WriteLine(FormattableString.Invariant($"  {c.Actor.Name}@{c.Scene}:{c.Point} extras={c.Actor.Extras} position={c.Actor.Position}"));
        }
        Console.WriteLine($"citizens={residents.Length} houses={residents.Select(c => c.Scene).Distinct().Count()}");
#if IMPORTED_SCENE
        var host = new ScriptHost(GameClock.NewGame(), _ => { });
        var world = new WorldStart(definition, _ => [], host.Trace);
        var quests = new QuestWorld(world, host, Generated.ImportedScene.Quests, _ => null, () => [], host.Trace);
        world.Quests = quests;
        var inventory = new Inventory(ItemCatalog.Read(worlds), new PlayerState(), []);
        world.Inventory = inventory;
        var sample = residents.DistinctBy(c => c.Actor.Script).ToArray();
        quests.BindCitizens(sample);
        foreach (HouseCitizen c in sample)
        {
            world.PlayerScene = c.Scene;
            quests.CanSeePlayer = actor => actor.Point == c.Point;
            ItemContainer stock = inventory.Container(c.Scene, c.Point, [new ItemRoll("bread", 1, 1)]);
            QuestActor actor = quests.Actors.Single(a => a.Scene == c.Scene && a.Point == c.Point);
            quests.PlayerPosition = c.Actor.Position + c.Actor.Direction * 400;
            int start = quests.Requests.Count;
            var theft = stock.Open([]);
            quests.Advance(0);
            bool alarm = actor.IsAlarmed;
            bool chase = actor.IsFightingPlayer && actor.MovementTarget.HasValue;
            quests.Advance(8);
            Console.WriteLine($"theft {c.Actor.Script} witnessed={theft?.IsWitnessed} alarm={alarm} chase={chase} reputation={inventory.State.Reputation}");
            foreach (string request in quests.Requests.Skip(start)) Console.WriteLine("  " + request);
            if (theft?.IsWitnessed != true || actor.IsAlarmed || inventory.State.Reputation != 1 ||
                chase != (c.Actor.Script is "icitizen_boy.bin" or "icitizen_worker.bin" or "icitizen_unosha.bin" or "icitizen_wasted_male.bin") ||
                alarm != (c.Actor.Script is "icitizen_girl.bin" or "icitizen_woman.bin" or "icitizen_wasted_girl.bin"))
                return 1;
        }
        world.PlayerScene = house;
        int previous = quests.Requests.Count;
        if (quests.AddSceneActors(dobermans, house) != 2 || quests.AddSceneActors(dobermans, house) != 0 ||
            quests.Actors.Count(a => a.Scene == house && a.CanUse) != 2) return 1;
        quests.Advance(2);
        foreach (string request in quests.Requests.Skip(previous)) Console.WriteLine("  " + request);
        if (sample.Length != 9 || quests.Requests.Any(line => line.Contains("script stopped", StringComparison.Ordinal))) return 1;
#endif
        return 0;
    }

    private static XmlElement Load(VfsArchive archive, string path)
    {
        VfsEntry entry = archive.GetEntry(path);
        if (entry.Size > 4 * 1024 * 1024) throw new UnsupportedFormatException("XML exceeds the size limit.", entry.Path, entry.Offset);
        byte[] bytes = new byte[entry.Size];
        archive.ReadPrefix(entry.Path, bytes);
        // Some scene files carry bare ampersands (SceneReader escapes them the same way).
        string text = System.Text.RegularExpressions.Regex.Replace(System.Text.Encoding.Latin1.GetString(bytes),
            "&(?!(amp|lt|gt|quot|apos|#[0-9]+|#x[0-9a-fA-F]+);)", "&amp;");
        using var stream = new MemoryStream(System.Text.Encoding.Latin1.GetBytes(text), writable: false);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            ConformanceLevel = ConformanceLevel.Fragment
        });
        var document = new XmlDocument { XmlResolver = null };
        return reader.MoveToContent() == XmlNodeType.Element && document.ReadNode(reader) is XmlElement root
            ? root : throw new MalformedDataException("Unexpected XML root.", entry.Path, entry.Offset);
    }
}
