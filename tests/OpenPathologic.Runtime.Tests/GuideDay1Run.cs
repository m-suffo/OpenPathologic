using System.Numerics;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Formats.Strings;
using OpenPathologic.Formats.Vfs;

namespace OpenPathologic.Runtime.Tests;

internal static class GuideDay1Run
{
    internal static int Run(string directory)
    {
#if IMPORTED_SCENE
        WorldScript script = Generated.ImportedScene.World ?? throw new InvalidOperationException("Import world start first.");
        using var worlds = VfsArchive.Open(Path.Combine(directory, "World.vfs"), useCp1251: true);
        using var scenes = VfsArchive.Open(Path.Combine(directory, "Scenes.vfs"), useCp1251: true);
        using var actors = VfsArchive.Open(Path.Combine(directory, "Actors.vfs"), useCp1251: true);
        using var strings = VfsArchive.Open(Path.Combine(directory, "Strings.vfs"), useCp1251: true);
        var texts = MainStringsReader.Read(strings);
        var reader = new SceneReader(scenes, actors);
        var city = reader.Read("city_danko.osc").Points;
        var definition = WorldReader.Read(worlds, scenes, script.Path);
        var catalog = ItemCatalog.Read(worlds);
        string[] singles = ["meradorm", "morfin", "alpha_pills", "tourniquet", "bottle_water", "glove", "Scalpel"];
        int failures = 0;
        foreach (string route in new[] { "leave", "Vlad", "idle", "rescue", "Anna", "refuse", "donation", "payment", "decline" })
        {
            Console.WriteLine(route);
            Play(route);
        }
        Console.WriteLine($"Failures: {failures}");
        return failures == 0 ? 0 : 1;

        string Extras(string name)
        {
            using var stream = new MemoryStream();
            actors.CopyEntryTo(name, stream);
            return System.Text.Encoding.UTF8.GetString(stream.ToArray());
        }

        void Play(string route)
        {
            var trace = new List<string>();
            var met = new HashSet<string>();
            var host = new ScriptHost(GameClock.NewGame(), trace.Add, texts);
            var world = new WorldStart(definition, key => reader.Read(key).Points, trace.Add);
            var quests = new QuestWorld(world, host, Generated.ImportedScene.Quests,
                extras => SceneObjectReader.ReadCharacter(actors, "x", extras).Script, () => city, host.Trace);
            world.Quests = quests;
            PlayerState player = PlayerState.FromExtras(Extras("player_danko.xml"));
            var inventory = new Inventory(catalog, player, player.StartingItems)
            {
                ExtrasItems = extras => ItemExtras.Parse(Extras(extras))
            };
            world.Inventory = inventory;
            quests.Combat.Configure(Extras("d1q03_butcher.xml"), Extras("butcher_common.xml"));
            host.Run(script.Create(host, world));
            quests.Diary.IncludeMission();
            quests.AddSceneActors(SceneQuestActorReader.Read(scenes, actors, "city_danko.osc", () => city,
                name => Generated.ImportedScene.Quests.ContainsKey(name)));
            string scene = world.Placement!.Scene;
            if (route == "idle")
            {
                Check(scene == "cot_eva_danko.isc" && player.Money == 1430 && inventory.Stacks.Count == 8 &&
                    inventory.Count("kerosene") == 30 && singles.All(name => inventory.Count(name) == 1), "1 start");
                Check(ItemExtras.Parse(Extras("d1q01_worker.xml")).Contains(new ItemAmount("revolver_ammo", 5)) &&
                    ItemExtras.Parse(Extras("d1q01_morlok.xml")).Contains(new ItemAmount("needle", 2)), "3 courtyard items");
                QuestActor? burn = quests.Find("cutscene_d1_01");
                Check(burn is { IsScripted: true } && quests.Find("cs_cannibal_worker1") == null, "burn area");
                if (burn != null) quests.Enter(burn.Handle, world.FindActor("player"));
                Check(!quests.IsWaitingForCamera && !Has("cutscene_burn_d1", 1), "burn inactive");
                Until(7);
                QuestActor[] figures = quests.Actors.Where(a => a.Name.StartsWith("cs_cannibal_", StringComparison.Ordinal)).ToArray();
                Check(figures.Length == 7 && figures.All(a => a.IsScripted && !a.IsRemoved), "burn start");
                Until(18);
                Check(burn is { IsRemoved: true } && figures.All(a => a.IsRemoved) &&
                    !quests.IsWaitingForCamera && !Has("cutscene_burn_d1", 1), "burn end without entry");
                Until(21);
                Check(!world.IsGameOver && quests.Find("NPC_Rubin") == null, "24 idle at 21");
                TimeSpan deadline = host.PendingEvents.Single(e => e.Id == 42024).Due;
                Check(deadline > TimeSpan.FromMinutes(1439) && deadline < TimeSpan.FromDays(1), "26 final minute");
                host.Advance(deadline - host.Clock.Elapsed - TimeSpan.FromTicks(1));
                Check(!world.IsGameOver, "26 before deadline");
                host.Advance(TimeSpan.FromTicks(1));
                Check(world.IsGameOver && trace.Contains("GameOver gameover_fail.xml"), "26 failure");
                return;
            }
            quests.Send("quest_d1_01", "cutscene_end");
            quests.Advance(20);
            double reputation = player.Reputation;
            Check(quests.Find("pers_worker") != null && quests.Find("pers_morlok") != null, "2 courtyard");
            Talk("Eva");
            Check(world.Marks.ContainsKey("d1EvaGotoMaria"), "6 Maria");
            Talk("Georg");
            Check(Has("d1q01", 1) && world.Marks.ContainsKey("d1q01GeorgGotoViktor"), "5/6 Georg");
            Check(player.Reputation == reputation && quests.Find("pers_worker") == null && quests.Find("pers_morlok") == null, "2 cleanup");
            Talk("Maria");
            Check(Has("resque_list", 1), "6 list");
            Talk("Viktor");
            // The six Termite Mound guards (world start, guard_term.xml) share the model name; count only the d1q01 patrol.
            Check(world.Marks.ContainsKey("d1q01ViktorGotoIsidor") && quests.Actors.Count(a => a.Name == "pers_patrool" && !a.IsRemoved &&
                !string.Equals(a.Extras, "guard_term.xml", StringComparison.OrdinalIgnoreCase)) == 2, "7/8 guards");
            quests.PlayerPosition = quests.Find("pers_patrool")!.Position + Vector3.UnitZ * 150;
            quests.Advance(8);
            Use("pers_patrool");
            Check(world.Marks.ContainsKey("d1q01PatrolGotoAlexandr"), "9 Alexandr");
            Talk("Alexandr");
            Check(world.Marks.ContainsKey("d1q01AlexandrGotoJulia"), "10 Julia");
            if (route is "Anna" or "refuse")
            {
                Talk("Anna");
                Talk("Julia", 2);
                Check(Has("d1q02", 1) && quests.Find("cot_anna_corpse")?.Scene == "cot_anna_danko.isc", "22 corpse");
                Talk("Anna", 0, 0, 0, 0, 0, 0, route == "Anna" ? 0 : 1);
                if (route == "Anna")
                {
                    Check(Has("d1q02", 2), "22 accepted");
                    player.Money += 2000;
                    Use("pers_salesman");
                    Use("pers_gorbun");
                    Check(Has("d1q02", 1000) && player.Money == 1430 && trace.Contains("PlaySound givemoney"), "22 payment");
                    Talk("Anna");
                    Check(Has("d1q02", 1000) && player.Money == 2430 && inventory.Count("beads") == 1 &&
                        inventory.Count("bracelet") == 1 && inventory.Count("gold_ring") == 1 &&
                        inventory.Count("silver_ring") == 1, "22 Anna reward");
                }
                else
                {
                    Check(Has("d1q02", 3), "23 referral");
                    Talk("Viktor");
                    Check(Has("d1q02", -1) && inventory.Log.Count == 0, "23 no reward");
                }
                return;
            }
            Talk("BigVlad");

            if (route == "rescue")
            {
                Talk("Julia");
                Talk("Lara");
                Talk("Eva");
                Check(Has("d1q03", 1) && Has("d1q03IsKapella", 1), "15 Eva");
                Talk("Ospina");
                Check(Has("d1q03", 1000) && inventory.Log.Count == 0, "19 rescue");
                Talk("Eva", 1);
                Check(inventory.Count("bracelet") == 1 && inventory.Count("gold_ring") == 1 &&
                    inventory.Count("ear_ring") == 1 && player.Money == 1430, "19 jewelry");
                return;
            }
            Talk("MladVlad");
            Check(Has("d1q03", 1) && Has("d1q03IsKapella", 0) && quests.Find("pers_butcher")?.Scene == "ospina_kabak.isc", "14/15 Vlad");
            Talk("Anna");
            Talk("Julia");
            Talk("Lara");
            if (route == "Vlad")
            {
                Talk("Ospina");
                Talk("Eva");
                Check(Has("d1q03", -1) && inventory.Log.Count == 0, "15 Vlad without reward");
                return;
            }
            Check(trace.Contains("Door ospina_kabak@door1 locked=True"), "16 locked");
            int start = trace.Count;
            Talk("Ospina", 0, 0, 0, 1);
            Check(trace.Skip(start).Contains("Door ospina_kabak@door1 locked=False"), "16 unlocked");
            Use("pers_butcher");
            QuestActor butcher = quests.Find("pers_butcher")!;
            Check(butcher.IsFightingPlayer && quests.Combat.Enemy == butcher, "17 challenge");
            if (route == "leave")
            {
                world.PlayerScene = WorldStart.OutdoorScene;
                quests.Advance(2);
                Check(butcher.IsRemoved && !butcher.IsDead, "20 exit");
                Check(Has("d1q03", -1) && inventory.Log.Count == 0 &&
                    quests.Requests.Contains("Trigger actor=quest_d1_03 text=butcher_fail"), "20 failure without reward");
                return;
            }
            for (int i = 0; i < 10 && butcher.IsFightingPlayer; i++)
            {
                quests.Advance(0.75);
                Check(quests.Combat.Attack(butcher.Handle), "17 melee");
            }
            Check(butcher.IsDead && Has("d1q03", 1000), "18 resolution");
            Talk("BigVlad");
            Check(Has("d1q01", 6) && quests.Find("pers_morlok")?.ScriptName == "quest_d1_01_morlok_run.bin", "12/13 runner");
            int before = player.Money;
            (int choice, int reward) = route switch
            {
                "donation" => (0, 2000),
                "payment" => (1, 3000),
                "decline" => (2, 0),
                _ => throw new InvalidOperationException("Unexpected reward route.")
            };
            Talk("MladVlad", 2, 0, choice);
            Check(player.Money - before == reward, "18 reward");
            if (route != "donation") return;
            Talk("MladVlad", 1);
            Check(Has("d1q01", 7) && quests.Find("NPC_Rubin")?.Scene == "cot_viktor_danko.isc", "24 Rubin");
            Until(21);
            Check(Has("d1q01", 7) && !world.IsGameOver, "24 at 21");
            Use("NPC_Rubin");
            Talk("Georg");
            Check(Has("d1q01", 1000), "24 closure");
            Use(quests.Actors.Single(a => a.Extras == "d1q04_item_powder.xml").Name);
            Check(Has("d1q04", 1) && inventory.Count("powder") == 1, "21 pickup");
            before = player.Money;
            Talk("Lara");
            Check(Has("d1q04", 1000) && inventory.Count("powder") == 0 && player.Money == before + 1000, "21 Lara");
            Use("d1_corpse1");
            // The corpse opens the container window (ENG-43): the player takes all.
            quests.TakeLootRequest()?.TakeAll();
            Check(inventory.Count("revolver_ammo") == 3, "11 first corpse");
            Use("d1_corpse2");
            quests.TakeLootRequest()?.TakeAll();
            Check(inventory.Count("Revolver") == 1 && inventory.Count("revolver_ammo") == 5, "11 loot");
            Until(24);
            Check(!world.IsGameOver && host.Clock.Day == 2, "26 success");

            void Until(double hour) => host.Advance(TimeSpan.FromHours(hour) - host.Clock.Elapsed);
            bool Has(string key, int value) => Equals(world.Variables.GetValueOrDefault(key), value);

            void Talk(string npc, params int[] replies)
            {
                // Like day1-quests, host indoor dialogues in the starting room and simulate the cottage trigger.
                SceneObject character = SceneObjectReader.ReadCharacter(actors, "NPC_" + npc, $"NPC_Danko_{npc}.xml");
                SceneObjects objects = SceneObjectReader.Read(scenes, actors, scene);
                var room = new ObjectRoom(scene, objects with { Objects = [.. objects.Objects, character] },
                    reader.Read(scene).Points, trace.Add, world, texts, () => city);
                ObjectNatives services = room.Find(character.Name)!;
                ObjectScript actor = Generated.ImportedScene.Objects[character.Script!](host, services);
                services.Script = actor;
                actor.Entry();
                if (npc == "Viktor") room.EnterActorTrigger("icot_viktor_NPC_Trigger", character.Name, ObjectRoom.PlayerHandle);
                actor.Use!(ObjectRoom.PlayerHandle);
                // The replies are for the day's conversation. A first meeting (ENG-71) comes before it and takes the first ones.
                bool isMeeting = NpcRun.Meetings.Contains(npc) && met.Add(npc);
                Finish(room.Dialogue, npc, replies, isMeeting);
            }

            void Use(string name)
            {
                QuestActor actor = quests.Find(name)!;
                world.PlayerScene = actor.Scene;
                quests.PlayerPosition = actor.Position + Vector3.UnitZ * 110;
                Check(quests.Use(actor.Handle, world.FindActor("player")), name);
                if (quests.Dialogue.IsOpen) Finish(quests.Dialogue, name, []);
                else Check(name is not ("pers_gorbun" or "pers_butcher" or "NPC_Rubin" or "pers_patrool"), name);
            }

            void Finish(Dialogue dialogue, string name, int[] replies, bool isMeeting = false)
            {
                for (int i = 0; isMeeting && dialogue.IsOpen && dialogue.Openings == 1 && i < 100; i++) dialogue.Choose(0);
                if (isMeeting) Check(dialogue.Openings == 2, $"{name} meeting");
                int turn = 0;
                while (dialogue.IsOpen && turn < 100)
                {
                    if (name == "pers_gorbun" && turn == 5)
                        Check(dialogue.Replies[0].ReplyId == 34194, "22 payment offered");
                    dialogue.Choose(turn < replies.Length ? replies[turn] : 0);
                    turn++;
                }
                if (name == "pers_gorbun") Check(turn > 5, "22 payment reached");
                Check(turn > 0 && turn >= replies.Length && dialogue.HasEnded && !dialogue.IsOpen, name);
            }
        }

        void Check(bool condition, string label)
        {
            if (condition) return;
            Console.Error.WriteLine($"FAIL {label}");
            failures++;
        }
#else
        throw new InvalidOperationException("Import the world, NPC dialogue and quests into output/generated-scripts first.");
#endif
    }
}
