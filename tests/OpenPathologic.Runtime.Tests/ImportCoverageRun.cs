using System.Text.RegularExpressions;
using System.Xml;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Formats.Vfs;

namespace OpenPathologic.Runtime.Tests;

internal enum Coverage { Imported, RefusedKnown, IgnoredKnown, Unexplained }

// Import coverage of day 1: every script a day-1 actor or object can name must be imported, or be in an explicit allowlist.
// Real-data diagnostic (the local import is needed); the classification is a pure function with a synthetic unit test.
internal static class ImportCoverageRun
{
    private const int MaxScenes = 256;
    private const string TownScene = "city_danko.osc";
    private const string World = "world_danko.xml";

    // The transpiler refuses these scripts (npc-transpile 2026-12-20 for the three NPC left; import-coverage report for the objects).
    // Each is a known gap: a day-1 behaviour that is not run, not a decision that it does not matter.
    internal static readonly IReadOnlyDictionary<string, string> RefusedKnown = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["NPC_Danko_Mark.bin"] = "Unsupported NPC dialogue layout: the day-one branch has no dialogue",
        ["NPC_Danko_Aglaja.bin"] = "Unsupported NPC dialogue layout: a dialogue is entered before the day tests (not day 1)",
        ["NPC_Danko_Nudegirl.bin"] = "Unsupported NPC dialogue layout (quest-added NPC)",
        ["bonfire.bin"] = "object importer: no use handler",
        ["fireplace.bin"] = "object importer: no use handler",
        ["torch.bin"] = "object importer: no use handler",
        ["trigger_idoor.bin"] = "object importer: no use handler",
        ["trigger_tower.bin"] = "object importer: no use handler",
        ["boiny_shaft_trigger.bin"] = "object importer: no use handler",
        ["cutscene_d1_01.bin"] = "object importer: no use handler (day 1 cutscene)",
        ["disp_idler.bin"] = "object importer: no use handler (idle citizens of interiors)",
        ["salesman.bin"] = "object importer: no use handler (shop salesman)",
        ["barricade.bin"] = "object importer: no use handler (town barricades, 13)",
        ["soldier_fire.bin"] = "neither object nor quest layout is accepted",
        ["big_gun.bin"] = "neither object nor quest layout is accepted",
        ["splash_object_wo_pf.bin"] = "neither object nor quest layout is accepted"
    };

    internal static readonly string[] BlockedKnown = [];

    // Scripts with no day-1 behaviour to import, one reason each.
    internal static readonly IReadOnlyDictionary<string, string> IgnoredKnown = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["container_tumba.bin"] = "item rolls read from Scripts.vfs by ItemContainer.DayOneRolls",
        ["container_wardrobe.bin"] = "item rolls read from Scripts.vfs by ItemContainer.DayOneRolls",
        ["container_kitchen_cabinet.bin"] = "item rolls read from Scripts.vfs by ItemContainer.DayOneRolls",
        ["container_supply.bin"] = "no rolls (ItemContainer.DayOneRolls returns none)",
        ["rubbish_bin.bin"] = "street bins bound natively by RoomItems.BindBins and ItemContainer.DayOneRolls",
        ["mtrigger_actor.bin"] = "trigger areas read natively by SceneNpcReader",
        ["sound_fake3d.bin"] = "script is not in Scripts.vfs (ambient sound emitter)",
        ["burah_father_door.bin"] = "door of the d2q01 house (day 2 quest)",
        ["quest_d2_01_woman.bin"] = "day 2 quest actor",
        ["quest_d2_01_zombie_woman.bin"] = "day 2 quest actor",
        ["quest_d9_01_wagon.bin"] = "day 9 quest actor",
        ["scene_eva_danko.bin"] = "world-start scene script, imported by --script, not by --objects or --quests",
        ["world_danko.bin"] = "world script, imported by --world-start, not by --objects or --quests",
        ["quest_b10_01_stone.bin"] = "altar stone of the b10 quest (not day 1; hypothesis)"
    };

    internal static Coverage Classify(string script, IReadOnlySet<string> imported, IReadOnlySet<string> refused,
        IReadOnlyDictionary<string, string> ignored)
    {
        if (imported.Contains(script)) return Coverage.Imported;
        if (refused.Contains(script)) return Coverage.RefusedKnown;
        return ignored.ContainsKey(script) ? Coverage.IgnoredKnown : Coverage.Unexplained;
    }

    internal static int Run(string directory)
    {
#if IMPORTED_SCENE
        using var scenes = VfsArchive.Open(Path.Combine(directory, "Scenes.vfs"), useCp1251: true);
        using var actors = VfsArchive.Open(Path.Combine(directory, "Actors.vfs"), useCp1251: true);
        using var worlds = VfsArchive.Open(Path.Combine(directory, "World.vfs"), useCp1251: true);
        var imported = new HashSet<string>(Generated.ImportedScene.Objects.Keys.Concat(Generated.ImportedScene.Quests.Keys)
            .Concat(Generated.ImportedScene.Items.Keys),
            StringComparer.OrdinalIgnoreCase);
        var refused = new HashSet<string>(RefusedKnown.Keys, StringComparer.OrdinalIgnoreCase);
        var blocked = new HashSet<string>(BlockedKnown, StringComparer.OrdinalIgnoreCase);
        var sources = new SortedDictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var scriptOf = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

        string? ScriptOf(string extras)
        {
            if (scriptOf.TryGetValue(extras, out string? known)) return known;
            string? script = null;
            try { script = Load(actors, extras)["Script"]?.InnerText.Trim(); }
            catch (KeyNotFoundException) { }
            catch (XmlException) { }
            catch (PathologicDataException) { }
            scriptOf[extras] = script;
            return script;
        }

        void Add(string script, string where)
        {
            if (!sources.TryGetValue(script, out List<string>? list)) sources.Add(script, list = []);
            list.Add(where);
        }

        // 1. Actors declared by the town scene chain and by every interior of the day-1 world (the scenes the entrances lead to).
        WorldDefinition world = WorldReader.Read(worlds, scenes, World);
        int sceneCount = 0;
        foreach (string root in new[] { TownScene }.Concat(world.IndoorScenes.Values.Distinct(StringComparer.OrdinalIgnoreCase)))
        {
            var pending = new Queue<string>([root]);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { root };
            while (pending.TryDequeue(out string? current))
            {
                sceneCount++;
                foreach (XmlElement element in Load(scenes, current).ChildNodes.OfType<XmlElement>())
                {
                    if (element.Name == "reference" && element.GetAttribute("node") == "Scene")
                    {
                        string target = element.GetAttribute("filename").Trim();
                        if (seen.Add(target) && (target.EndsWith(".osc", StringComparison.OrdinalIgnoreCase) ||
                            target.EndsWith(".isc", StringComparison.OrdinalIgnoreCase))) pending.Enqueue(target);
                        if (seen.Count > MaxScenes) throw new UnsupportedFormatException("Too many scenes.", current, 0);
                    }
                    else if (element.Name == "Actor" && element.HasAttribute("Extras") &&
                        ScriptOf(element.GetAttribute("Extras").Trim()) is { Length: > 0 } script)
                        Add(script, $"scene {root}:{element.GetAttribute("Name").Trim()}");
                }
            }
        }

        // 2. Extras files the imported scripts name in string literals (AddActor and similar take the Extras by name).
        int literals = 0;
        foreach (Match match in Regex.Matches(File.ReadAllText(ImportPath()), "\"([A-Za-z0-9_]+\\.xml)\"", RegexOptions.None, TimeSpan.FromSeconds(10)))
        {
            string extras = match.Groups[1].Value;
            if (extras.Equals(World, StringComparison.OrdinalIgnoreCase) || ScriptOf(extras) is not { Length: > 0 } script) continue;
            literals++;
            Add(script, $"quest literal {extras}");
        }

        // 3. Scripts named directly as <c>.bin</c> literals (AddScriptedActor and similar) that exist in Scripts.vfs.
        using var scriptArchive = VfsArchive.Open(Path.Combine(directory, "Scripts.vfs"), useCp1251: true);
        foreach (Match match in Regex.Matches(File.ReadAllText(ImportPath()), "\"([A-Za-z0-9_]+\\.bin)\"", RegexOptions.None, TimeSpan.FromSeconds(10)))
        {
            string name = match.Groups[1].Value;
            try { scriptArchive.GetEntry(name); }
            catch (KeyNotFoundException) { continue; }
            literals++;
            Add(name, $"script literal {name}");
        }

        var counts = new int[4];
        foreach ((string script, List<string> where) in sources)
        {
            Coverage status = Classify(script, imported, refused, IgnoredKnown);
            counts[(int)status]++;
            string note = status switch
            {
                Coverage.Imported => blocked.Contains(script) ? "imported (known stop)" : "imported",
                Coverage.IgnoredKnown => "ignored-known: " + IgnoredKnown[script],
                Coverage.RefusedKnown => "refused-known: " + RefusedKnown[script],
                _ => "UNEXPLAINED"
            };
            if (status != Coverage.Imported) Console.WriteLine($"{note} {script} count={where.Count} kind={Kind(where)} e.g. {where[0]}");
        }
        Console.WriteLine($"summary scenes={sceneCount} literals={literals} scripts={sources.Count} imported={counts[0]} " +
            $"refused_known={counts[1]} ignored_known={counts[2]} unexplained={counts[3]}");
        return counts[3] == 0 ? 0 : 1;
#else
        throw new InvalidOperationException("Import the world into output/generated-scripts first.");
#endif
    }

    private static string Kind(List<string> where) =>
        where.Any(w => w.StartsWith("scene", StringComparison.Ordinal)) ? (where.Any(w => w.StartsWith("quest", StringComparison.Ordinal) || w.StartsWith("script", StringComparison.Ordinal)) ? "both" : "scene") : "quest";

    private static string ImportPath()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            string path = Path.Combine(dir.FullName, "output", "generated-scripts", "ImportedScene.g.cs");
            if (File.Exists(path)) return path;
        }
        throw new FileNotFoundException("output/generated-scripts/ImportedScene.g.cs not found above the test binaries.");
    }

    internal static XmlElement Load(VfsArchive archive, string path)
    {
        VfsEntry entry = archive.GetEntry(path);
        if (entry.Size > 4 * 1024 * 1024) throw new UnsupportedFormatException("XML exceeds the size limit.", entry.Path, entry.Offset);
        byte[] bytes = new byte[entry.Size];
        archive.ReadPrefix(entry.Path, bytes);
        // Some scene files carry bare ampersands.
        string text = Regex.Replace(System.Text.Encoding.Latin1.GetString(bytes),
            "&(?!(amp|lt|gt|quot|apos|#[0-9]+|#x[0-9a-fA-F]+);)", "&amp;", RegexOptions.None, TimeSpan.FromSeconds(1));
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

    internal static void ClassifyTest()
    {
        var imported = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "a.bin" };
        var refused = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "b.bin" };
        var ignored = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["c.bin"] = "decorative" };
        if (Classify("A.BIN", imported, refused, ignored) != Coverage.Imported ||
            Classify("b.bin", imported, refused, ignored) != Coverage.RefusedKnown ||
            Classify("c.bin", imported, refused, ignored) != Coverage.IgnoredKnown ||
            Classify("d.bin", imported, refused, ignored) != Coverage.Unexplained ||
            Classify("a.bin", imported, new HashSet<string> { "a.bin" }, ignored) != Coverage.Imported)
            throw new InvalidOperationException("Failed assertion.");
    }
}
