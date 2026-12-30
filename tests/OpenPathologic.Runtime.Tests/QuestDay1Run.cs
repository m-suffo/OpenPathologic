using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Meshes;
using OpenPathologic.Formats.Motion;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Formats.Strings;
using OpenPathologic.Formats.Vfs;

namespace OpenPathologic.Runtime.Tests;

// ENG-33 D1-O: plays the day-1 first conversations in ONE world (reply 0 throughout), so the variables one NPC sets
// reach the next, and prints per NPC the actors the quests placed (name, model, point) and every other quest request.
internal static class QuestDay1Run
{
    private const int MaxTurns = 100;

    // Eva starts the day, Georgi unlocks the doors and clears the cutscene; the rest follow the map marks.
    private static readonly string[] Order = ["Eva", "Georg", "Maria", "Viktor", "Patrol", "Alexandr", "BigVlad", "MladVlad", "Anna", "Julia", "Lara", "Ospina"];

    internal static int Run(string directory, IReadOnlyList<string> overrides)
    {
#if IMPORTED_SCENE
        WorldScript script = Generated.ImportedScene.World ?? throw new InvalidOperationException("Import world start first.");
        using var worlds = VfsArchive.Open(Path.Combine(directory, "World.vfs"), useCp1251: true);
        using var scenes = VfsArchive.Open(Path.Combine(directory, "Scenes.vfs"), useCp1251: true);
        using var actors = VfsArchive.Open(Path.Combine(directory, "Actors.vfs"), useCp1251: true);
        using var strings = VfsArchive.Open(Path.Combine(directory, "Strings.vfs"), useCp1251: true);
        var texts = MainStringsReader.Read(strings);
        var reader = new SceneReader(scenes, actors);
        bool started = false;

        void Trace(string text)
        {
            if (started && Environment.GetEnvironmentVariable("QUEST_TRACE") == "1") Console.WriteLine("trace " + JsonSerializer.Serialize(text));
        }
        var host = new ScriptHost(GameClock.NewGame(), Trace, texts);
        var world = new WorldStart(WorldReader.Read(worlds, scenes, script.Path), key => reader.Read(key).Points, Trace);
        var quests = new QuestWorld(world, host, Generated.ImportedScene.Quests,
            extras => SceneObjectReader.ReadCharacter(actors, "x", extras).Script,
            () => reader.Read("city_danko.osc").Points, host.Trace);
        world.Quests = quests;
        // ENG-33 D1-V: the player's items and money, from World.vfs/items.xml and the player's Extras.
        PlayerState player = PlayerState.FromExtras(ExtrasText("player_danko.xml"));
        var inventory = new Inventory(ItemCatalog.Read(worlds), player, player.StartingItems)
        {
            ExtrasItems = extras => ItemExtras.Parse(ExtrasText(extras))
        };
        world.Inventory = inventory;
        quests.Combat.Configure(ExtrasText("d1q03_butcher.xml"), ExtrasText("butcher_common.xml"));
        // HasAnimation answers from the clips of the actor's model, read from the original data (nothing is kept).
        using var geometries = VfsArchive.Open(Path.Combine(directory, "Geometries.vfs"), useCp1251: true);
        var clipCache = new Dictionary<string, IReadOnlyCollection<string>?>(StringComparer.OrdinalIgnoreCase);
        quests.ClipsOf = actor => clipCache.TryGetValue(actor.Name, out var known) ? known : clipCache[actor.Name] = ReadClips(actor.Name);
        host.Run(script.Create(host, world));
        quests.Diary.IncludeMission();
        // --replies Name=0,1,0: the zero-based replies of that NPC to the day's conversation; every missing one is 0. A first meeting
        // (ENG-71) before it always takes the first ones.
        var replies = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);
        var met = new HashSet<string>();
        foreach (string text in overrides)
        {
            int split = text.IndexOf('=', StringComparison.Ordinal);
            if (split <= 0) throw new ArgumentException("Expected --replies <Npc>=<n>,<n>...");
            replies[text[..split]] = [.. text[(split + 1)..].Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(n => int.Parse(n, NumberStyles.None, CultureInfo.InvariantCulture))];
        }
        // ENG-33 D1-AD: the actors city_danko.osc itself declares (the two corpses) whose script the import has.
        quests.AddSceneActors(SceneQuestActorReader.Read(scenes, actors, "city_danko.osc", () => quests.OutdoorPoints,
            script => Generated.ImportedScene.Quests.ContainsKey(script)));
        string scene = world.Placement!.Scene;
        started = true;
        Console.WriteLine($"start actors={quests.Actors.Count} stage={scene}");
        PrintActors(quests, 0);
        int logged = 0;
        PrintStep("start");
        // ENG-33 D1-AC: the intro cutscene ends beside the fire and puts Morlok and the worker there.
        Console.WriteLine("== cutscene_end");
        int cutsceneRequests = quests.Requests.Count;
        quests.Send("quest_d1_01", "cutscene_end");
        PrintActors(quests, 7);
        quests.Advance(20);
        PrintAdvance(cutsceneRequests);
        foreach (string fireman in new[] { "pers_morlok", "pers_worker" }) UseFromNear(fireman, duel: true);
        int failed = 0;
        int ran = 0;
        bool defeat = Environment.GetEnvironmentVariable("QUEST_DEFEAT") == "1";
        var route = Order.ToList();
        if (replies.GetValueOrDefault("Ospina") is [0, 0, 0, 1, ..]) route.Add("Butcher");
        replies.TryAdd("MladVlad2", [1]);
        route.AddRange(["BigVlad2", "MladVlad2", "Rubin", "Georg2"]);
        // ENG-33 D1-AC: with --replies Julia=2 (starts d1q02: Anna's mansion) and Anna2=<replies>, Anna's second visit sends
        // init_storojka, which places the salesman and the hunchback in storojka_danko.isc. That variant leaves d1q01 at 4.
        // --replies Julia2=<replies> goes back to Julia right after the first visit.
        if (replies.ContainsKey("Julia2")) route.Insert(route.IndexOf("Julia") + 1, "Julia2");
        if (replies.ContainsKey("Anna2")) route.Add("Anna2");
        foreach (string npc in route)
        {
            Console.WriteLine($"== {npc}");
            int code = Converse(npc);
            // ENG-33 D1-AD: Georg's talk happens indoors, so the "cleanup" he sends removes the two fire actors at once.
            if (npc == "Georg")
            {
                Console.WriteLine($"unload after=Georg scene={world.PlayerScene} morlok={IsFireman("quest_d1_01_morlok.bin")} worker={IsFireman("quest_d1_01_worker.bin")}");
                if (IsFireman("quest_d1_01_morlok.bin") || IsFireman("quest_d1_01_worker.bin")) code = 1;
            }
            if (npc == "Butcher" && defeat)
            {
                Console.WriteLine($"defeat player={player.Health} d1q03={world.Variables["d1q03"]}");
                return code == 0 && failed == 0 && quests.Combat.IsPlayerDead &&
                    quests.Find("player_death") != null && Equals(world.Variables["d1q03"], -1) &&
                    quests.Requests.Contains("Trigger actor=quest_d1_03 text=butcher_fail") &&
                    quests.UnknownNatives.Count == 0 ? 0 : 1;
            }
            if (npc == "MladVlad" && Environment.GetEnvironmentVariable("QUEST_EVENTS") == "1")
                ProbeEvents();
            if (npc is "Georg" or "Viktor" or "Patrol" or "Alexandr" or "Julia" or "Julia2" or "BigVlad2" or "MladVlad2" or "Rubin" or "Georg2")
            {
                object? stage = world.Variables.GetValueOrDefault("d1q01");
                Console.WriteLine($"d1q01 after={npc} stage={stage}");
                int expected = npc switch
                {
                    "Georg" => 1,
                    "Viktor" => 2,
                    "Patrol" => 3,
                    "Alexandr" => 4,
                    "Julia" => 5,
                    "BigVlad2" => 6,
                    "MladVlad2" => 7,
                    "Rubin" => 8,
                    _ => 1000
                };
                if (overrides.Count == 0 && !Equals(stage, expected)) code = 1;
            }
            if (npc == "Anna2")
                foreach (string stall in new[] { "pers_salesman", "pers_gorbun" }) UseFromNear(stall, duel: false);
            PrintStep(npc);
            if (code == 0) ran++;
            else failed++;
        }
        Console.WriteLine("== Powder");
        if (PickUpPowder() != 0) failed++;
        PrintStep("powder");
        // With the powder in hand Lara offers the reply that takes it and pays (34213: R7718 and R7604 of her script).
        Console.WriteLine("== Lara2");
        if (Converse("Lara2") == 0) ran++;
        else failed++;
        PrintStep("Lara2");
        // ENG-33 D1-AD: the street corpses declared by city_danko.osc. Using one moves its Extras items to the player (Barter).
        Console.WriteLine("== Corpses");
        foreach (string corpse in new[] { "d1_corpse1", "d1_corpse2" })
        {
            int ammo = inventory.Count("revolver_ammo");
            UseFromNear(corpse, duel: false);
            Console.WriteLine($"corpse {corpse} revolver_ammo {ammo}->{inventory.Count("revolver_ammo")}");
        }
        PrintStep("corpses");
        // ENG-33 D1-R: the placed actors' own scripts keep running; show what they do in two virtual minutes.
        Console.WriteLine("== actors advance 120s");
        int advanced = quests.Requests.Count;
        // No navigation in the runner. Acknowledge each requested leg at the exact locator.
        for (int leg = 0; leg < 100 && quests.Actors.FirstOrDefault(a => !a.IsRemoved && a.ScriptName == "quest_d1_01_morlok_run.bin") is { MovementTarget: { } target } runner; leg++)
        {
            runner.UpdatePose(target, Vector3.UnitZ);
            quests.Advance(0);
        }
        quests.Advance(120);
        PrintAdvance(advanced);
        PrintJournal("advance");
        Console.WriteLine($"day-end {string.Join(' ', host.PendingEvents.Where(e => e.Due == TimeSpan.FromHours(24)).Select(e => e.Id))}");
        try { host.Advance(TimeSpan.FromHours(24) - host.Clock.Elapsed); }
        catch (UnsupportedFormatException error) { Console.WriteLine("stopped " + error.Message); }
        Console.WriteLine($"day={host.Clock.Day} time={host.Clock.Elapsed}");
        PrintJournal("midnight");
        Console.WriteLine($"quest_actors total={quests.Actors.Count} live={quests.Actors.Count(a => !a.IsRemoved)}");
        foreach (var missing in quests.MissingScripts.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
            Console.WriteLine($"missing_script {missing.Key} actors={missing.Value}");
        foreach (var unknown in quests.UnknownNatives)
            Console.WriteLine($"unknown_native {unknown.Key} count={unknown.Value}");
        Console.WriteLine($"d1q01 stage={world.Variables.GetValueOrDefault("d1q01")}");
        Console.WriteLine($"summary conversations={route.Count} ran={ran} failed={failed} variables={world.Variables.Count}");
        return failed == 0 ? 0 : 1;

        bool IsFireman(string scriptName) => quests.Actors.Any(a => !a.IsRemoved && a.ScriptName == scriptName);

        // Talks to a placed actor from 1.5 m with the first reply on every turn. A challenge is won in melee.
        void UseFromNear(string name, bool duel)
        {
            if (quests.Find(name) is not { Position: { } at } speaker) return;
            int before = quests.Requests.Count;
            quests.PlayerPosition = at + Vector3.UnitZ * 150;
            bool used = quests.Use(speaker.Handle, world.FindActor("player"));
            int speakTurns = 0;
            while (quests.Dialogue.IsOpen && quests.Dialogue.Replies.Count > 0 && speakTurns++ < MaxTurns) quests.Dialogue.Choose(0);
            Console.WriteLine($"use {name} used={used} turns={speakTurns} ended={quests.Dialogue.HasEnded} open={quests.Dialogue.IsOpen}");
            PrintRequests(before);
            if (!duel) return;
            // Only the butcher's challenge starts the duel; the others stay flagged as fighting (recorded request).
            Console.WriteLine($"challenge after {name}: fighting={speaker.IsFightingPlayer} combat_enemy={quests.Combat.Enemy?.Name ?? "none"}");
        }

        void PrintJournal(string step)
        {
            Console.WriteLine($"diary after={step} section={quests.Diary.SelectedSection} " +
                JsonSerializer.Serialize(quests.Diary.Entries.Select(e => new { e.QuestId, e.Id, e.ParentId, e.Section, e.TextId })));
            Console.WriteLine($"marks after={step} " + JsonSerializer.Serialize(quests.LocateMarks().Select(m =>
                new { m.Mark.Name, m.Mark.Locator, m.Mark.Kind, m.Mark.TextId, X = m.Position?.X, Y = m.Position?.Y, Z = m.Position?.Z })));
        }

        // Opt-in synthetic stimuli in the real world. These can remove actors or start combat.
        void ProbeEvents()
        {
            int player = world.FindActor("player");
            Vector3? previous = quests.PlayerPosition;
            foreach (string name in new[] { "pers_birdmask", "pers_whitemask", "pers_butcher" })
            {
                if (quests.Find(name) is not { Position: { } at } speaker) continue;
                quests.PlayerPosition = at + Vector3.UnitZ * 150;
                Console.WriteLine($"probe {name} use={quests.Use(speaker.Handle, player)}");
                int turns = 0;
                while (quests.Dialogue.IsOpen && quests.Dialogue.Replies.Count > 0 && turns++ < MaxTurns)
                    quests.Dialogue.Choose(0);
                Console.WriteLine($"probe turns={turns} ended={quests.Dialogue.HasEnded}");
            }
            if (quests.Find("pers_butcher") is { } butcher)
            {
                int handle = butcher.Handle;
                Console.WriteLine($"probe 17={quests.Dispatch(handle, 2, 17, player)}");
                Console.WriteLine($"probe 22={quests.Dispatch(handle, -1, 22, player, 4, 1f, 1f)}");
                Console.WriteLine($"probe 16={quests.Dispatch(handle, -1, 16, player, "health")}");
                Console.WriteLine($"probe 43={quests.Dispatch(handle, -1, 43, player, 4, 1f, 1f, Vector3.One, Vector3.UnitY)}");
                Console.WriteLine($"probe 41={quests.Dispatch(handle, -1, 41, player)}");
            }
            quests.PlayerPosition = previous;
        }

        int Converse(string visit)
        {
            string npc = visit.TrimEnd('2');
            var variables = world.Variables.ToDictionary();
            int actorsBefore = quests.Actors.Count;
            int requestsBefore = quests.Requests.Count;
            Dialogue dialogue;
            int turn = 0;
            var offered = new List<string>();
            try
            {
                if (npc is "Patrol" or "Butcher" or "Rubin")
                {
                    string name = npc switch { "Patrol" => "pers_patrool", "Butcher" => "pers_butcher", _ => "NPC_Rubin" };
                    QuestActor? speaker = quests.Find(name);
                    if (speaker?.Position is not { } position) throw new UnsupportedFormatException("No quest speaker was placed.");
                    // Approach the first guard, let the timer sample the player, then use that same handle.
                    quests.PlayerPosition = position + Vector3.UnitZ * 150;
                    if (npc == "Butcher")
                    {
                        world.PlayerScene = speaker.Scene;
                        quests.PlayerPosition = position + Vector3.UnitZ * 110;
                    }
                    if (npc == "Patrol") quests.Advance(8);
                    PrintAdvance(requestsBefore);
                    requestsBefore = quests.Requests.Count;
                    dialogue = quests.Dialogue;
                    if (!quests.Use(speaker.Handle, world.FindActor("player")))
                        throw new UnsupportedFormatException("Missing actor use handler.");
                }
                else
                {
                    SceneObject character = SceneObjectReader.ReadCharacter(actors, "NPC_" + npc, $"NPC_Danko_{npc}.xml");
                    if (character.Script is not { } scriptName ||
                        !Generated.ImportedScene.Objects.TryGetValue(scriptName, out Func<ScriptHost, ObjectNatives, ObjectScript>? create))
                    {
                        Console.WriteLine($"npc {npc} not imported");
                        return 3;
                    }
                    SceneObjects objects = SceneObjectReader.Read(scenes, actors, scene);
                    var room = new ObjectRoom(scene, objects with { Objects = [.. objects.Objects, character] },
                        reader.Read(scene).Points, Trace, world, texts, () => reader.Read("city_danko.osc").Points);
                    dialogue = room.Dialogue;
                    ObjectNatives services = room.Find(character.Name)!;
                    ObjectScript actor = create(host, services);
                    services.Script = actor;
                    actor.Entry();
                    if (scriptName.Equals("NPC_Danko_Viktor.bin", StringComparison.OrdinalIgnoreCase))
                        EnterCottageTrigger(scenes, actors, room);
                    actor.Use!(ObjectRoom.PlayerHandle);
                }
                if (NpcRun.Meetings.Contains(npc) && met.Add(npc))
                    while (dialogue.IsOpen && dialogue.Openings == 1 && turn++ < MaxTurns) dialogue.Choose(0);
                turn = 0;
                while (dialogue.IsOpen && turn < MaxTurns)
                {
                    offered.Add(string.Join('/', dialogue.Replies.Select(r => r.ReplyId)));
                    if (Environment.GetEnvironmentVariable("QUEST_TEXT") == "1")
                    {
                        Console.WriteLine($"say {JsonSerializer.Serialize(dialogue.Message)}");
                        foreach (DialogueReply reply in dialogue.Replies)
                            Console.WriteLine($"  reply {reply.ReplyId} {JsonSerializer.Serialize(reply.Text)}");
                    }
                    int[] chosen = replies.GetValueOrDefault(visit) ?? [];
                    int index = turn < chosen.Length ? chosen[turn] : 0;
                    if (index >= dialogue.Replies.Count)
                    {
                        Console.WriteLine($"reply {index} unavailable on turn {turn} ({dialogue.Replies.Count} replies)");
                        return 2;
                    }
                    dialogue.Choose(index);
                    turn++;
                }
                if (npc == "Butcher" && defeat) quests.Advance(30);
                else if (npc == "Butcher")
                {
                    QuestActor butcher = quests.Find("pers_butcher")!;
                    for (int i = 0; i < 10 && butcher.IsFightingPlayer; i++)
                    {
                        quests.Advance(0.75);
                        if (!quests.Combat.Attack(butcher.Handle)) throw new UnsupportedFormatException("Melee attack missed.");
                    }
                    if (!butcher.IsDead || !Equals(world.Variables["d1q03"], 1000))
                        throw new UnsupportedFormatException("Missing combat resolution.");
                }
            }
            catch (UnsupportedFormatException error)
            {
                Console.WriteLine($"stopped turns={turn} " + JsonSerializer.Serialize(error.Message));
                PrintRequests(requestsBefore);
                PrintActors(quests, actorsBefore);
                return 1;
            }
            Console.WriteLine($"turns={turn} ended={dialogue.HasEnded} offered_reply_ids={string.Join(' ', offered)}");
            Console.WriteLine("variables " + JsonSerializer.Serialize(world.Variables.Where(p => !Equals(variables.GetValueOrDefault(p.Key), p.Value))));

            PrintRequests(requestsBefore);
            PrintActors(quests, actorsBefore);
            return turn > 0 && dialogue.HasEnded && !dialogue.IsOpen ? 0 : 1;
        }

        // Quest-side requests only: texts delivered to quest actors, removals, property changes, the rest of the quest log.
        void PrintRequests(int from)
        {
            for (int i = from; i < quests.Requests.Count; i++)
            {
                string text = quests.Requests[i];
                if (text.StartsWith("Add ", StringComparison.Ordinal)) continue;
                Console.WriteLine("request " + JsonSerializer.Serialize(text));
            }
        }

        // Per actor: the first requests in order, then how many of each kind followed (the loops repeat every few seconds).
        void PrintAdvance(int from)
        {
            foreach (var group in quests.Requests.Skip(from).GroupBy(text => text[..Math.Max(text.IndexOf(':', StringComparison.Ordinal), 0)]))
            {
                string[] lines = [.. group];
                Console.WriteLine($"actor {group.Key} requests={lines.Length}");
                foreach (string line in lines.Take(12)) Console.WriteLine("  request " + JsonSerializer.Serialize(line));
                foreach (var kind in lines.Skip(12).GroupBy(line => string.Join(' ', line.Split(' ').Skip(1).Take(1)))
                    .OrderByDescending(kind => kind.Count()))
                    Console.WriteLine($"  then {kind.Key} x{kind.Count()}");
            }
        }

        IReadOnlyCollection<string>? ReadClips(string name)
        {
            try
            {
                VfsEntry entry = actors.GetEntry(name);
                byte[] bytes = new byte[entry.Size];
                actors.ReadPrefix(entry.Path, bytes);
                if (SceneActorParser.Parse(bytes).GeometryName is not { } key) return null;
                VfsEntry mesh = geometries.GetEntry(key);
                byte[] data = new byte[mesh.Size];
                geometries.ReadPrefix(mesh.Path, data);
                SkinnedMesh body = StaticMeshParser.ParseSkinned(data, mesh.Path, mesh.Offset);
                return [.. SkeletalMotion.ParseClips(data.AsSpan(data.Length - body.TrailingDataLength), body.Bones.Count, "all").Keys];
            }
            catch (Exception error) when (error is KeyNotFoundException or PathologicDataException)
            {
                return null;
            }
        }

        // The d1q04 powder is a quest actor in the house: using it runs the actor's own handler, which gives the item.
        int PickUpPowder()
        {
            QuestActor? powder = quests.Actors.FirstOrDefault(actor => actor.Extras == "d1q04_item_powder.xml" && !actor.IsRemoved);
            if (powder == null)
            {
                Console.WriteLine("no powder actor");
                return 1;
            }
            // The player stands in the actor's house (the runner has no movement).
            world.PlayerScene = powder.Scene;
            int before = inventory.Count("powder");
            int requestsBefore = quests.Requests.Count;
            try
            {
                if (!quests.Use(powder.Handle, world.FindActor("player")))
                {
                    Console.WriteLine("powder cannot be used");
                    return 1;
                }
            }
            catch (UnsupportedFormatException error)
            {
                Console.WriteLine("stopped " + JsonSerializer.Serialize(error.Message));
                PrintRequests(requestsBefore);
                return 1;
            }
            PrintRequests(requestsBefore);
            Console.WriteLine($"powder {before} -> {inventory.Count("powder")} removed={powder.IsRemoved}");
            return inventory.Count("powder") == before + 1 && powder.IsRemoved ? 0 : 1;
        }

        // Current journal and inventory, including any changes since the last step.
        void PrintStep(string step)
        {
            PrintJournal(step);
            string changes = string.Join(' ', inventory.Log.Skip(logged));
            logged = inventory.Log.Count;
            Console.WriteLine($"inventory after={step} money={player.Money} items={string.Join(',', inventory.Stacks.Select(stack => $"{stack.Name}:{stack.Count}"))}" +
                (changes.Length == 0 ? "" : $" changes={changes}"));
        }

        string ExtrasText(string name)
        {
            VfsEntry entry = actors.GetEntry(name);
            byte[] bytes = new byte[entry.Size];
            actors.ReadPrefix(entry.Path, bytes);
            return System.Text.Encoding.UTF8.GetString(bytes);
        }

        void PrintActors(QuestWorld all, int from)
        {
            for (int i = from; i < all.Actors.Count; i++)
            {
                QuestActor actor = all.Actors[i];
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"placed {actor.Kind} {actor.Name} model={Model(actor.Name)} point={actor.Point ?? "none"} scene={actor.Scene} " +
                    $"position={Show(actor.Position)} extras={actor.Extras ?? "none"} script={actor.ScriptName ?? "none"} bound={actor.IsScripted} removed={actor.IsRemoved}"));
            }
        }

        // The geometry named by the actor's own record in Actors.vfs, or the volume type.
        string Model(string name)
        {
            try
            {
                VfsEntry entry = actors.GetEntry(name);
                byte[] bytes = new byte[entry.Size];
                actors.ReadPrefix(entry.Path, bytes);
                if (bytes.Length >= 4 && BitConverter.ToUInt32(bytes) == 11) return "area";
                SceneActor record = SceneActorParser.Parse(bytes);
                return $"type{record.RecordType}:{record.GeometryName ?? "none"}";
            }
            catch (KeyNotFoundException)
            {
                return "none";
            }
            catch (PathologicDataException error)
            {
                return "unreadable:" + error.Message;
            }
        }

        static string Show(Vector3? value) => value is { } v ? FormattableString.Invariant($"({v.X:R},{v.Y:R},{v.Z:R})") : "none";
#else
        _ = directory;
        _ = overrides;
        throw new InvalidOperationException("Import the world, NPC dialogue and quests into output/generated-scripts first.");
#endif
    }

#if IMPORTED_SCENE
    // The stage has no player movement. Supply the one player crossing Viktor's cottage waits for (as NpcRun does).
    private static void EnterCottageTrigger(VfsArchive scenes, VfsArchive actors, ObjectRoom room)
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
#endif
}
