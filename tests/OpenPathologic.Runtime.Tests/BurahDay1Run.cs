using System.Globalization;
using System.Numerics;
using System.Text.Json;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Formats.Strings;
using OpenPathologic.Formats.Vfs;

namespace OpenPathologic.Runtime.Tests;

// ENG-85 (b1-quests): the Haruspex's first quest from the local import, in one world, with the talks as they are.
internal static class BurahDay1Run
{
    private const int MaxTurns = 100;

    internal static int Run(string directory, string[] options)
    {
#if IMPORTED_HARUSPEX
        // --route A,B,@18 replaces everything below: talks, and waits until an hour. --want lists the replies to prefer, by reply id.
        string? route = null;
        for (int i = 0; i + 1 < options.Length; i += 2)
        {
            if (options[i] == "--route") route = options[i + 1];
            else if (options[i] == "--want") _wanted = [.. options[i + 1].Split(',').Select(id => int.Parse(id, NumberStyles.None, CultureInfo.InvariantCulture))];
            else throw new ArgumentException("Expected --route <A,B,@18> or --want <reply>,<reply>.");
        }
        if (route != null) return Play(directory, route) != null ? 0 : 1;

        // The quest by its talks, the same day without it, and everyone else who lives in his interiors.
        bool played = Play(directory, "BigVlad,Kapella,MladVlad,Notkin,Notkin,Grif,Grif,Eva,Eva,@18,Danko,@24.1") is (1000, false);
        bool failed = Play(directory, "Notkin,Grif,@24.1") is (not 1000, true);
        bool ambushed = Ambush(directory);
        bool met = Play(directory, string.Join(',', Residents)) != null;
        bool side = SideQuests(directory);
        bool expired = Expire(directory);
        Console.WriteLine($"summary side={side} expired={expired} played={played} midnight_without={failed} ambush={ambushed} residents={met}");
        return played && failed && ambushed && met && side && expired ? 0 : 1;
#else
        _ = directory;
        _ = options;
        throw new InvalidOperationException("Import the Haruspex's scripts into output/generated-scripts first.");
#endif
    }

#if IMPORTED_HARUSPEX
    // Notkin and Grif, asked who has been looking for the player, and Eva, asked for the Bachelor.
    private static int[] _wanted = [21229, 19253, 21403];

    private static readonly string[] Residents = ["Georg", "Maria", "Viktor", "Alexandr", "Anna", "Julia", "Lara", "Katerina", "Ospina", "Petr", "Andrei", "Mat",
        "Mark", "Block", "Han", "Starshina", "Mishka", "Laska", "Spi4ka"];

    // Plays one route in a new game. Null when a talk did not open and end.
    private static (int Quest, bool Over)? Play(string directory, string route)
    {
        Console.WriteLine($"==== {route}");
        using var game = new Game(directory);
        bool ended = true;
        foreach (string stop in route.Split(','))
        {
            if (stop.StartsWith('@')) game.Until(float.Parse(stop[1..], CultureInfo.InvariantCulture));
            else ended &= game.Talk(stop);
        }
        return ended ? (game.World.Variables.GetValueOrDefault("b1q01") as int? ?? 0, game.World.IsGameOver) : null;
    }

    private static bool SideQuests(string directory)
    {
        using var game = new Game(directory);
        QuestWorld quests = game.Quests;
        Inventory inventory = game.World.Inventory!;
        if (!game.Talk("Notkin") || !game.Talk("Grif") || !game.Talk("Laska") ||
            game.Stage("b1q03") != 1 || game.Stage("b1q02") != 1) return false;
        // The donation costs as much as his starting health. The Godot check uses his tourniquet.
        game.Player.Health = 1;
        if (!game.Talk("Gorbun") || Math.Abs(game.Player.Health - 0.7) > 0.001 ||
            inventory.Count("b1q02_blood") != 1 || game.Stage("b1q02") != 2 ||
            !game.Talk("Gorbun") || !quests.Trade.IsOpen || quests.Trade.Goods.Count != 2 ||
            !quests.Trade.Goods.All(item => item.Name is "tourniquet" or "bandage" && item.Count is >= 1 and <= 5)) return false;
        quests.Trade.Close();
        if (quests.Trade.IsOpen || !game.Talk("Laska") || inventory.Count("b1q02_blood") != 0 ||
            game.Stage("b1q02") != 1000 || quests.CameraMotion != "cs_b1q02.mot" ||
            quests.Sepia != (0.5f, 0.886f) || quests.CameraKey != "space" || quests.FinishCamera("other") ||
            !quests.FinishCamera() || quests.TakeTeleport() is not { Scene: "storojka_burah.isc" } ||
            quests.CameraKey != null || quests.CameraMotion != null || quests.Sepia != default ||
            !game.Visit("b1q02_worker.xml", 19069) || inventory.Count("Knife") != 1 ||
            !game.Visit("b1q03_doberman.xml", 19225) || game.Stage("b1q03_retreat") != 1 ||
            !game.Talk("Grif", 19092) || !game.Talk("Notkin") || game.Stage("b1q03") != 1000) return false;

        foreach (string person in new[] { "BigVlad", "Kapella", "MladVlad", "Notkin", "Grif", "Eva", "Eva" })
            if (!game.Talk(person)) return false;
        if (!game.Talk("Grif", 21879) || !game.AmbushAtStation(false)) return false;
        game.Player.Health = 1;
        game.Until(11.1f);
        if (!game.Rescue(directory)) return false;
        game.Until(18);
        if (!game.Talk("Danko")) return false;
        game.Until(24.1f);
        return !game.World.IsGameOver && game.Stage("b1q01") == 1000 && game.Stage("b1q05") == 1000 && game.Stage("b1q02") == 1000 && game.Stage("b1q03") == 1000 &&
            quests.Find("pers_worker") == null && quests.Find("pers_doberman") == null && game.RanCleanly();
    }

    private static bool Expire(string directory)
    {
        using var game = new Game(directory);
        if (!game.Talk("Notkin") || !game.Talk("Laska")) return false;
        for (int i = 0; i < 4 && game.Quests.Find("quest_b1_04") == null; i++)
            if (!game.Talk("Grif")) return false;
        game.Player.Health = 1;
        if (!game.AmbushAtStation(true) || !game.Visit("b1q03_doberman.xml", 19226) ||
            !game.Actor("b1q03_doberman.xml").IsFightingPlayer || !game.Defeat(game.Actor("b1q03_doberman.xml")) ||
            game.Stage("b1q03_dead") != 1) return false;
        game.World.PlayerScene = Protagonist.Haruspex.HomeScene;
        game.Quests.Advance(1);
        game.Until(24.1f);
        return game.Stage("b1q05") == -1 && game.Stage("b1q02") == -1 && game.Stage("b1q03") == -1 && game.Quests.Find("pers_worker") == null &&
            game.Quests.Find("pers_doberman") == null && game.RanCleanly();
    }

    // The area by the first corpses: he is seen, runs, and wakes up at Notkin's. Then the bodies, which are searched by hand.
    private static bool Ambush(string directory)
    {
        Console.WriteLine("==== ambush");
        using var game = new Game(directory);
        QuestWorld quests = game.Quests;
        int player = game.World.FindActor("player");
        quests.Enter(quests.Find("b1q01_trigger")!.Handle, player);
        bool filmed = quests.CameraMotion == "cs_b1q01.mot" && quests.FinishCamera();
        PlayerPlacement? to = quests.TakeTeleport();
        Console.WriteLine($"camera={filmed} teleport={to} trigger={quests.Find("b1q01_trigger") != null} left={string.Join(' ', quests.Actors.Where(a => !a.IsRemoved && a.Name.StartsWith("cs_", StringComparison.Ordinal)).Select(a => a.Name))}");
        bool searched = true;
        foreach (QuestActor body in quests.Actors.Where(a => !a.IsRemoved && a.ScriptName is { } script && script.StartsWith("quest_b1_01_", StringComparison.Ordinal)).ToArray())
        {
            int before = quests.Requests.Count;
            // Close by, so that a mask who is told to go stays until his talk is over.
            if (body.Position is { } at) quests.PlayerPosition = at + Vector3.UnitZ * 150;
            bool used = quests.Use(body.Handle, player);
            for (int turn = 0; quests.Dialogue.IsOpen && turn < MaxTurns; turn++) quests.Dialogue.Choose(0);
            ItemContainer? loot = quests.TakeLootRequest();
            Console.WriteLine($"use {body.Name} {body.ScriptName}@{body.Point} used={used} loot={loot != null}");
            foreach (string request in quests.Requests.Skip(before)) Console.WriteLine("  " + request);
            searched &= used && !quests.Dialogue.IsOpen;
        }
        return filmed && to is { Scene: "warehouse_notkin_burah.isc" } && searched;
    }

    // The world of a new game as the Haruspex, without a screen.
    private sealed class Game : IDisposable
    {
        private readonly VfsArchive _worlds, _scenes, _actors;
        private readonly SceneReader _reader;
        private readonly IReadOnlyDictionary<int, string> _texts;
        private static readonly Protagonist Hero = Protagonist.Haruspex;

        internal ScriptHost Host { get; }
        internal WorldStart World { get; }
        internal QuestWorld Quests { get; }
        internal PlayerState Player { get; }

        internal Game(string directory)
        {
            _worlds = VfsArchive.Open(Path.Combine(directory, "World.vfs"), useCp1251: true);
            _scenes = VfsArchive.Open(Path.Combine(directory, "Scenes.vfs"), useCp1251: true);
            _actors = VfsArchive.Open(Path.Combine(directory, "Actors.vfs"), useCp1251: true);
            using var strings = VfsArchive.Open(Path.Combine(directory, "Strings.vfs"), useCp1251: true);
            _texts = MainStringsReader.Read(strings);
            _reader = new SceneReader(_scenes, _actors);
            WorldScript script = Generated.ImportedHaruspex.World ?? throw new InvalidOperationException("Import his world first.");
            Host = new ScriptHost(GameClock.NewGame(), Trace, _texts);
            World = new WorldStart(WorldReader.Read(_worlds, _scenes, script.Path), key => _reader.Read(key).Points, Trace) { Hero = Hero };
            Quests = new QuestWorld(World, Host, Generated.ImportedScene.Quests.Concat(Generated.ImportedHaruspex.Quests)
                .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase),
                extras => SceneObjectReader.ReadCharacter(_actors, "x", extras).Script, () => _reader.Read(Hero.Town).Points, Trace);
            World.Quests = Quests;
            Quests.PropertiesOf = file => SceneQuestActorReader.Properties(_actors, file);
            Quests.ScriptOfScene = scene => scene == "house_spi4ka_burah.isc" ? "scene_house_spi4ka_burah.bin" : null;
            Quests.ActorAdded += actor =>
            {
                if (Combat.IsFighterScript(actor.ScriptName) && actor.Extras != null)
                    Combat.Register(actor, Extras(actor.Extras), null);
            };
            Player = PlayerState.FromExtras(Extras(Hero.Player));
            World.Inventory = new Inventory(ItemCatalog.Read(_worlds), Player, Player.StartingItems) { ExtrasItems = file => ItemExtras.Parse(Extras(file)) };
            Host.Run(script.Create(Host, World));
            Host.Advance(World.StartDelay);
            Quests.Diary.IncludeMission();
        }

        internal bool AmbushAtStation(bool helpWorkers)
        {
            QuestActor[] fighters = [.. Quests.Actors.Where(a => a.ScriptName is "quest_b1_04_grabitel.bin" or "quest_b1_04_worker.bin")];
            if (fighters.Length != 4) return false;
            World.PlayerScene = WorldStart.OutdoorScene;
            Quests.PlayerPosition = fighters[0].Position!.Value + Vector3.UnitX * 200;
            Quests.Advance(0.1);
            if (fighters.Any(a => a.Opponent == null)) return false;
            if (helpWorkers)
            {
                foreach (QuestActor thief in fighters.Where(a => a.Name == "pers_grabitel"))
                    if (!Defeat(thief)) return false;
            }
            else
            {
                // Stand in for the adapter's walk to the opponent, then let the actual blows decide.
                foreach (QuestActor thief in fighters.Where(a => a.Name == "pers_grabitel"))
                    thief.UpdatePose(Quests.Get(thief.Opponent!.Value)!.Position!.Value + Vector3.UnitX * 100, -Vector3.UnitX);
                for (int i = 0; i < 200 && fighters.Count(a => a.IsDead) < 2; i++) Quests.Advance(0.2);
            }
            Quests.Advance(3);
            Console.WriteLine($"station help={helpWorkers} dead={string.Join(',', fighters.Where(a => a.IsDead).Select(a => a.Name))}");
            return fighters.All(a => a.IsDead == (a.Name == "pers_grabitel" ? helpWorkers : !helpWorkers)) &&
                Stage("b1q04_dead") == 1 && Stage("b1q04_attack") == (helpWorkers ? 1 : 0) && RanCleanly();
        }

        internal bool Defeat(QuestActor actor)
        {
            Quests.PlayerPosition = actor.Position!.Value + Vector3.UnitZ * 75;
            for (int i = 0; i < 8 && !actor.IsDead; i++)
                if (!Quests.Combat.Attack(actor.Handle, paced: true)) return false;
            Quests.Advance(3);
            return actor.IsDead;
        }

        private SaveParts Parts => new(Host, null, World, Player, new PlayerGear(0), []);

        internal bool Rescue(string directory)
        {
            const string house = "d2q01_house1.isc", door = "d2q01_house1@door1", key = "burah_father_key";
            Inventory bag = World.Inventory!;
            World.PlayerScene = WorldStart.OutdoorScene;
            var room = new ObjectRoom(WorldStart.OutdoorScene, SceneObjectReader.ReadTown(_scenes, _actors, Hero.Town), [], Trace, World);
            ObjectNatives entry = room.Find(door)!;
            ObjectScript script = Generated.ImportedHaruspex.Objects[entry.Definition.Script!](Host, entry);
            script.Entry();
            script.Use!(ObjectRoom.PlayerHandle);
            if (room.TakeTeleport() != null || bag.Catalog.Find("b1q05_key") != null ||
                !Visit("b1q05_patrol_house.xml", 32281) || !World.Marks.ContainsKey("b1q05PatrolGroup") ||
                !Search("b1q05_patrol_house.xml") || bag.Count(key) != 0 ||
                !Visit("b1q05_patrol_key.xml", 32267) || !Actor("b1q05_patrol.xml").IsFightingPlayer ||
                !Search("b1q05_patrol_key.xml") || bag.Count(key) != 1 || !Defeat(Actor("b1q05_patrol.xml"))) return false;
            script.Use(ObjectRoom.PlayerHandle);
            if (room.TakeTeleport()?.Scene != house || bag.Count(key) != 0) return false;
            World.PlayerScene = house;
            Quests.VisitScene(house, "d2q01_house1.bin", true);
            QuestActor[] rats = Rats();
            if (rats.Length != 4 || !Defeat(rats[0])) return false;
            Quests.VisitScene(house, "d2q01_house1.bin", false);
            Quests.VisitScene(house, "d2q01_house1.bin", true);
            rats = Rats();
            if (rats.Length != 3 || !rats.All(Defeat) || !Visit("b1q05_spi4ka.xml", 32289)) return false;
            Quests.VisitScene(house, "d2q01_house1.bin", false);
            World.PlayerScene = WorldStart.OutdoorScene;
            Quests.Advance(1);
            return Stage("b1q05") == 1000 && Rats().Length == 0 && Equals(room.Find("vagon_mishka@door1")?.GetProperty("locked"), 0) &&
                World.Marks.ContainsKey("b1q05Spi4kaGotoMishka") && World.Marks.ContainsKey("b1q05Spi4kaGotoLaska") && RanCleanly();

            QuestActor[] Rats() => [.. Quests.Actors.Where(a => !a.IsRemoved && a.Extras == "b1q05_rat.xml")];

            bool Search(string extras)
            {
                QuestActor actor = Actor(extras);
                if (!Defeat(actor)) return false;
                if (extras == "b1q05_patrol_key.xml")
                {
                    // Loading after the death, before searching, must not strand the only usable key.
                    using var loaded = new Game(directory);
                    SaveGame.FromJson(SaveGame.Capture(Parts, null).ToJson()).Restore(loaded.Parts);
                    if (!loaded.Quests.Use(loaded.Actor(extras).Handle, loaded.World.FindActor("player")) ||
                        loaded.Quests.TakeLootRequest()?.Items.Any(stack => stack.Name == key) != true) return false;
                    Console.WriteLine("carrier key after loading");
                }
                if (!Quests.Use(actor.Handle, World.FindActor("player")) || Quests.TakeLootRequest() is not { } loot) return false;
                Console.WriteLine($"search {extras} {string.Join(',', loot.Items.Select(item => item.Name))}");
                loot.TakeAll();
                return true;
            }
        }

        internal QuestActor Actor(string extras) => Quests.Actors.Single(actor => !actor.IsRemoved && actor.Extras == extras);

        // The clock of the world and that of the actors go together, as in the game.
        internal void Until(float hour)
        {
            int before = Quests.Requests.Count;
            Host.Advance(TimeSpan.FromHours(hour) - Host.Clock.Elapsed);
            Console.WriteLine($"== {Host.Clock.Elapsed} b1q01={World.Variables.GetValueOrDefault("b1q01")} over={World.IsGameOver}");
            foreach (string request in Quests.Requests.Skip(before)) Console.WriteLine("  " + request);
        }

        internal int Stage(string name) => World.Variables.GetValueOrDefault(name) as int? ?? 0;

        internal bool RanCleanly() => Quests.UnknownNatives.Count == 0 &&
            !Quests.Requests.Any(line => line.Contains("script stopped", StringComparison.Ordinal));

        internal bool Visit(string extras, int replyId)
        {
            QuestActor actor = Actor(extras);
            World.PlayerScene = actor.Scene;
            Quests.PlayerPosition = actor.Position!.Value + Vector3.UnitZ * 100;
            Quests.Advance(4);
            if (!Quests.Use(actor.Handle, World.FindActor("player"))) return false;
            int turns = Answer(Quests.Dialogue, replyId);
            Console.WriteLine($"visit {extras} turns={turns}");
            Quests.Advance(1);
            return turns > 0 && !Quests.Dialogue.IsOpen;
        }

        internal bool Talk(string npc, int? replyId = null)
        {
            Console.WriteLine($"== {npc} {Host.Clock.Elapsed}");
            var before = World.Variables.ToDictionary();
            var marks = World.Marks.Keys.ToHashSet();
            var diary = Quests.Diary.Entries.Select(entry => entry.Id).ToHashSet();
            int requests = Quests.Requests.Count;
            SceneObject character = SceneObjectReader.ReadCharacter(_actors, npc == "Gorbun" ? "pers_gorbun" : "NPC_" + npc, $"NPC_Burah_{npc}.xml");
            string scene = Hero.HomeScene;
            SceneObjects objects = SceneObjectReader.Read(_scenes, _actors, scene);
            var room = new ObjectRoom(scene, objects with { Objects = [.. objects.Objects, character] }, _reader.Read(scene).Points, Trace, World, _texts,
                () => Quests.OutdoorPoints);
            ObjectNatives services = room.Find(character.Name)!;
            ObjectScript actor = Generated.ImportedHaruspex.Objects[character.Script!](Host, services);
            services.Script = actor;
            actor.Entry();
            // Viktor only talks to whoever has stepped into his room.
            if (npc == "Viktor") NpcRun.EnterCottageTrigger(_scenes, _actors, room);
            actor.Use!(ObjectRoom.PlayerHandle);
            Dialogue dialogue = room.Dialogue;
            int turn = Answer(dialogue, replyId);
            Console.WriteLine($"turns={turn} openings={dialogue.Openings} variables " + JsonSerializer.Serialize(World.Variables.Where(p => !Equals(before.GetValueOrDefault(p.Key), p.Value))) +
                $" marks {string.Join(',', World.Marks.Keys.Except(marks))} diary {string.Join(',', Quests.Diary.Entries.Select(entry => entry.Id).Except(diary))}");
            foreach (string request in Quests.Requests.Skip(requests)) Console.WriteLine("  " + request);
            return turn > 0 && !dialogue.IsOpen;
        }

        private static int Answer(Dialogue dialogue, int? replyId)
        {
            int turn = 0;
            bool selected = false;
            for (; dialogue.IsOpen && turn < MaxTurns; turn++)
            {
                if (Environment.GetEnvironmentVariable("QUEST_TEXT") == "1")
                {
                    Console.WriteLine($"[{dialogue.Openings}:{turn}] {dialogue.Emotion} {JsonSerializer.Serialize(dialogue.Message)}");
                    foreach (DialogueReply reply in dialogue.Replies) Console.WriteLine($"     {reply.ReplyId} {JsonSerializer.Serialize(reply.Text)}");
                }
                int wanted = dialogue.Replies.ToList().FindIndex(reply => replyId == null ? _wanted.Contains(reply.ReplyId) : replyId == reply.ReplyId);
                selected |= wanted >= 0;
                dialogue.Choose(Math.Max(0, wanted));
            }
            return replyId == null || selected ? turn : 0;
        }

        private static void Trace(string text)
        {
            if (Environment.GetEnvironmentVariable("QUEST_TRACE") == "1") Console.WriteLine("trace " + JsonSerializer.Serialize(text));
        }

        private string Extras(string name)
        {
            VfsEntry entry = _actors.GetEntry(name);
            byte[] bytes = new byte[entry.Size];
            _actors.ReadPrefix(entry.Path, bytes);
            return System.Text.Encoding.UTF8.GetString(bytes);
        }

        public void Dispose()
        {
            _worlds.Dispose();
            _scenes.Dispose();
            _actors.Dispose();
        }
    }
#endif
}
