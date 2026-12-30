using System.Globalization;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Formats.Strings;
using OpenPathologic.Formats.Vfs;

namespace OpenPathologic.Runtime.Tests;

// ENG-33 D1-K: runs one NPC's first conversation of the new game headless, from the local import, and prints every request
// it makes. The NPC stands in Eva's room as a stage; where the town places it is printed separately from the scene files.
internal static class NpcRun
{
    private const int NotImported = 3;
    private const int MaxTurns = 100;

    // Day-one NPCs whose script has a day 1 branch (static scan of NPC_Danko_*.bin, ENG-33 D1-K).
    private static readonly string[] FirstDay = ["Eva", "Maria", "Georg", "Viktor", "Alexandr", "BigVlad", "MladVlad", "Anna", "Julia", "Lara", "Ospina", "Katerina", "Kapella", "Petr", "Mat", "Block", "Mishka", "Grif", "Notkin"];

    // The ones whose script opens a first meeting before the day's conversation (ENG-71). Notkin has nothing to say after his on day 1.
    internal static readonly string[] Meetings = ["Viktor", "Alexandr", "BigVlad", "MladVlad", "Anna", "Julia", "Lara", "Ospina", "Katerina", "Kapella", "Petr", "Mishka", "Grif", "Maria", "Andrei", "Notkin"];

    // Imported day-1 NPCs the player can reach whose conversation stops at an unsupported native (npc-import-audit report):
    // the import must exist, the stop is reported but does not fail the run.
    private static readonly string[] Blocked = [];

    /// <summary>npc-dialogue: one NPC with zero-based replies. Missing replies choose the first option.</summary>
    internal static int Dialogue(string directory, string npc, string[] replies)
    {
        var choices = new List<int>();
        foreach (string reply in replies)
        {
            if (!int.TryParse(reply, NumberStyles.None, CultureInfo.InvariantCulture, out int index))
            {
                Console.Error.WriteLine("Expected zero-based reply indices after the NPC name.");
                return 2;
            }
            choices.Add(index);
        }
        if (npc.Length == 0 || !npc.All(char.IsAsciiLetterOrDigit))
        {
            Console.Error.WriteLine("Expected an NPC name such as Maria (NPC_Danko_Maria.bin).");
            return 2;
        }
        return Converse(directory, npc, choices);
    }

    /// <summary>npc-text: the local text of each message id, one JSON line per id, for reading a static dump of a script.</summary>
    internal static int Texts(string directory, string[] ids)
    {
        using var strings = VfsArchive.Open(Path.Combine(directory, "Strings.vfs"), useCp1251: true);
        var texts = MainStringsReader.Read(strings);
        foreach (string id in ids)
        {
            if (!int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out int key))
            {
                Console.Error.WriteLine("Expected message ids.");
                return 2;
            }
            Console.WriteLine($"{key} {JsonSerializer.Serialize(texts.GetValueOrDefault(key))}");
        }
        return 0;
    }

    /// <summary>day1-npcs: where each NPC is declared, then its first conversation with reply 0 throughout.</summary>
    internal static int Day1(string directory)
    {
#if IMPORTED_SCENE
        PrintWhere(directory);
        int failed = 0;
        int missing = 0;
        foreach (string npc in FirstDay)
        {
            Console.WriteLine($"== {npc}");
            int code = Converse(directory, npc, []);
            if (code == NotImported) missing++;
            else if (code != 0) failed++;
        }
        int stopped = 0;
        foreach (string npc in Blocked)
        {
            Console.WriteLine($"== {npc} (known stop)");
            int code = Converse(directory, npc, []);
            if (code == NotImported) missing++;
            else if (code != 0) stopped++;
        }
        Console.WriteLine($"summary npcs={FirstDay.Length} not_imported={missing} failed={failed} ran={FirstDay.Length - missing - failed} blocked_stopped={stopped}");
        return failed == 0 && missing == 0 ? 0 : 1;
#else
        throw new InvalidOperationException("Import the world and NPC dialogue into output/generated-scripts first.");
#endif
    }

#if IMPORTED_SCENE
    private static int Converse(string directory, string npc, List<int> choices)
    {
        WorldScript script = Generated.ImportedScene.World ?? throw new InvalidOperationException("Import world start first.");
        using var worlds = VfsArchive.Open(Path.Combine(directory, "World.vfs"), useCp1251: true);
        using var scenes = VfsArchive.Open(Path.Combine(directory, "Scenes.vfs"), useCp1251: true);
        using var actors = VfsArchive.Open(Path.Combine(directory, "Actors.vfs"), useCp1251: true);
        using var strings = VfsArchive.Open(Path.Combine(directory, "Strings.vfs"), useCp1251: true);
        SceneObject character = SceneObjectReader.ReadCharacter(actors, "NPC_" + npc, $"NPC_Danko_{npc}.xml");
        if (character.Script is not { } scriptName ||
            !Generated.ImportedScene.Objects.TryGetValue(scriptName, out Func<ScriptHost, ObjectNatives, ObjectScript>? create))
        {
            Console.WriteLine($"npc {npc} not imported: script {character.Script ?? "none"} is not in the local import");
            return NotImported;
        }
        var texts = MainStringsReader.Read(strings);
        var reader = new SceneReader(scenes, actors);
        var diary = new List<string>();
        bool started = false;
        void Trace(string text)
        {
            if (!started) return;
            if (text.StartsWith("Diary", StringComparison.Ordinal) || text.StartsWith("CreateDiaryEntry", StringComparison.Ordinal))
                diary.Add(text);
            Console.WriteLine("trace " + JsonSerializer.Serialize(text));
        }
        var host = new ScriptHost(GameClock.NewGame(), Trace, texts);
        var world = new WorldStart(WorldReader.Read(worlds, scenes, script.Path), key => reader.Read(key).Points, Trace);
        // The world entry starts the quest scripts. Their actors answer the Trigger requests of the dialogue.
        var quests = new QuestWorld(world, host, Generated.ImportedScene.Quests,
            extras => SceneObjectReader.ReadCharacter(actors, "x", extras).Script,
            () => reader.Read("city_danko.osc").Points, host.Trace);
        world.Quests = quests;
        // Item natives need the player's inventory (Grif's stock routine reads item definitions).
        world.Inventory = new Inventory(ItemCatalog.Read(worlds), PlayerState.FromExtras("<Extras/>"), []);
        host.Run(script.Create(host, world));
        string scene = world.Placement!.Scene;
        SceneObjects objects = SceneObjectReader.Read(scenes, actors, scene);
        var room = new ObjectRoom(scene, objects with { Objects = [.. objects.Objects, character] },
            reader.Read(scene).Points, Trace, world, texts, () => reader.Read("city_danko.osc").Points);
        var variables = world.Variables.ToDictionary();
        var marks = world.Marks.ToDictionary();
        int actorsBefore = quests.Actors.Count;
        int requestsBefore = room.Requests.Count;
        started = true;
        Dialogue dialogue = room.Dialogue;
        int turn = 0;
        try
        {
            ObjectNatives services = room.Find(character.Name)!;
            ObjectScript actor = create(host, services);
            services.Script = actor;
            actor.Entry();
            if (scriptName.Equals("NPC_Danko_Viktor.bin", StringComparison.OrdinalIgnoreCase))
                EnterCottageTrigger(scenes, actors, room);
            actor.Use!(ObjectRoom.PlayerHandle);
            Console.WriteLine("speaker " + JsonSerializer.Serialize(dialogue.NpcName));
            while (dialogue.IsOpen && turn < MaxTurns)
            {
                Console.WriteLine($"NPC {dialogue.MessageId} {dialogue.Emotion} {JsonSerializer.Serialize(dialogue.Message)}");
                for (int i = 0; i < dialogue.Replies.Count; i++)
                    Console.WriteLine($"[{i}] {JsonSerializer.Serialize(dialogue.Replies[i])}");
                int index = turn < choices.Count ? choices[turn] : 0;
                if (index >= dialogue.Replies.Count)
                {
                    Console.Error.WriteLine($"Reply {index} unavailable on turn {turn}.");
                    return 2;
                }
                dialogue.Choose(index);
                turn++;
            }
        }
        catch (UnsupportedFormatException error)
        {
            // A native or form without evidence stops the run by name; the requests so far stay in the output.
            Console.WriteLine($"stopped turns={turn} " + JsonSerializer.Serialize(error.Message));
            return 1;
        }
        if (turn < choices.Count)
        {
            Console.Error.WriteLine("Unused reply indices.");
            return 2;
        }
        Console.WriteLine("variables " + JsonSerializer.Serialize(world.Variables.Where(p => !Equals(variables.GetValueOrDefault(p.Key), p.Value))));
        Console.WriteLine("marks " + JsonSerializer.Serialize(world.Marks.Values.Where(m => marks.GetValueOrDefault(m.Name) != m)));
        Console.WriteLine("diary " + JsonSerializer.Serialize(diary));
        Console.WriteLine("outdoor_actors_added " + JsonSerializer.Serialize(quests.Actors.Skip(actorsBefore).Select(a => $"{a.Kind} {a.Name} point={a.Point ?? "none"} extras={a.Extras ?? "none"}")));
        Console.WriteLine($"turns={turn} requests={room.Requests.Count - requestsBefore} ended={dialogue.HasEnded}");
        return turn > 0 && dialogue.HasEnded && !dialogue.IsOpen ? 0 : 1;
    }

    // The stage has no player movement. Supply one player crossing before Use, with the area name
    // from the ISC and the target from its string property (SceneObjectReader supports integers).
    internal static void EnterCottageTrigger(VfsArchive scenes, VfsArchive actors, ObjectRoom room)
    {
        const string extras = "trigger_NPC_Viktor.xml";
        XElement scene = ReadXml(scenes, "cot_viktor_base.isc");
        string? name = scene.Elements("Actor").FirstOrDefault(a => (string?)a.Attribute("Extras") == extras)?.Attribute("Name")?.Value;
        XElement definition = ReadXml(actors, extras);
        string? target = definition.Element("Properties")?.Element("Name")?.Value.Trim();
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrEmpty(target) || definition.Element("Script")?.Value.Trim() != "mtrigger_actor.bin")
            throw new UnsupportedFormatException("Expected a named actor trigger in the cottage.");
        room.EnterActorTrigger(name, target, ObjectRoom.PlayerHandle);

        static XElement ReadXml(VfsArchive archive, string path)
        {
            if (archive.GetEntry(path).Size > 1 << 20) throw new UnsupportedFormatException("Trigger XML exceeds the size limit.", path);
            using var stream = new MemoryStream();
            archive.CopyEntryTo(path, stream);
            stream.Position = 0;
            using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            return XElement.Load(reader);
        }
    }

    // Declared placement: the Danko variant of an indoor scene lists its NPC as an Actor with Extras and a Location point.
    // Read as plain XML: the scene object reader refuses these Extras, whose voice properties are not integers.
    private static void PrintWhere(string directory)
    {
        using var scenes = VfsArchive.Open(Path.Combine(directory, "Scenes.vfs"), useCp1251: true);
        var found = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (VfsEntry entry in scenes.Entries.Where(e => e.Path.EndsWith("_danko.isc", StringComparison.OrdinalIgnoreCase) && e.Size < 1 << 20))
        {
            using var stream = new MemoryStream();
            scenes.CopyEntryTo(entry.Path, stream);
            var document = new System.Xml.XmlDocument { XmlResolver = null };
            try { document.LoadXml(System.Text.Encoding.UTF8.GetString(stream.ToArray())); }
            catch (System.Xml.XmlException) { continue; }
            foreach (System.Xml.XmlElement actor in document.SelectNodes("//Actor")!)
            {
                string extras = actor.GetAttribute("Extras");
                string? npc = FirstDay.Concat(Blocked).FirstOrDefault(n => extras.Equals($"NPC_Danko_{n}.xml", StringComparison.OrdinalIgnoreCase));
                if (npc == null) continue;
                if (!found.TryGetValue(npc, out List<string>? places)) found[npc] = places = [];
                places.Add($"{entry.Path}:{actor.GetAttribute("Name")}@{actor.GetAttribute("Location")}");
            }
        }
        foreach (string npc in FirstDay.Concat(Blocked))
            Console.WriteLine($"where {npc} {JsonSerializer.Serialize(found.GetValueOrDefault(npc) ?? [])}");
    }
#else
    private static int Converse(string directory, string npc, List<int> choices) =>
        throw new InvalidOperationException("Import the world and NPC dialogue into output/generated-scripts first.");
#endif
}
