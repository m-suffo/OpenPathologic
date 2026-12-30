using System.Numerics;
using System.Text;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Formats.Vfs;

namespace OpenPathologic.Runtime.Tests;

// ENG-33 D1-AH: the real scripts of the four fighting citizens and the two dobermans, driven headless. A stand-in walker moves
// each actor toward its MovementTarget (the adapter does it with the navigation graph). Real-data diagnostic, not a unit test.
internal static class CitizenCombatRun
{
    internal static int Run(string directory)
    {
#if IMPORTED_SCENE
        using var sounds = VfsArchive.Open(Path.Combine(directory, "Sounds.vfs"), useCp1251: true);
        using var scenes = VfsArchive.Open(Path.Combine(directory, "Scenes.vfs"), useCp1251: true);
        using var actors = VfsArchive.Open(Path.Combine(directory, "Actors.vfs"), useCp1251: true);
        using var scripts = VfsArchive.Open(Path.Combine(directory, "Scripts.vfs"), useCp1251: true);
        using var worlds = VfsArchive.Open(Path.Combine(directory, "World.vfs"), useCp1251: true);
        WorldDefinition definition = WorldReader.Read(worlds, scenes, "world_danko.xml");
        HouseCitizen[] residents = [.. SceneQuestActorReader.Citizens(definition, scenes, actors, scripts)];
        var failures = new List<string>();
        string[] scriptNames = ["icitizen_boy.bin", "icitizen_unosha.bin", "icitizen_worker.bin", "icitizen_wasted_male.bin"];
        foreach (string script in scriptNames)
        {
            HouseCitizen citizen = residents.First(c => c.Actor.Script == script);
            Console.WriteLine($"== {script} {citizen.Scene}:{citizen.Point} extras={citizen.Actor.Extras}");
            var (quests, state) = NewWorld(definition, worlds, actors, citizen.Scene);
            quests.BindCitizens([citizen]);
            quests.PlaceCitizens(citizen.Scene);
            QuestActor actor = quests.Actors.Single(a => a.Point == citizen.Point);
            Register(actors, actor);
            quests.PlayerPosition = citizen.Actor.Position + citizen.Actor.Direction * 400;
            quests.CanSeePlayer = a => a == actor;
            ItemContainer stock = quests.World.Inventory!.Container(citizen.Scene, citizen.Point, [new ItemRoll("bread", 1, 1)]);
            int start = quests.Requests.Count;
            var theft = stock.Open([]);
            Console.WriteLine($"  witnessed={theft?.IsWitnessed} fighting={actor.IsFightingPlayer} health={actor.Health}");
            if (!actor.IsFightingPlayer) failures.Add($"{script}: no challenge");
            double health = state.Health;
            int hits = 0;
            for (int i = 0; i < 300 && state.Health > 0.5; i++)
            {
                Step(quests, actor);
                hits = quests.Requests.Skip(start).Count(r => r.Contains($"{actor.Name}: ReportHit", StringComparison.Ordinal));
                if (hits >= 3) break;
            }
            float damage = script switch { "icitizen_boy.bin" => 0.03f, "icitizen_wasted_male.bin" => 0.1f, _ => 0.05f };
            Console.WriteLine($"  bites={hits} player_health={state.Health:0.####} (expected {1 - hits * damage:0.####}) damage={damage}");
            if (hits < 3 || Math.Abs(state.Health - (1 - hits * damage)) > 0.0001) failures.Add($"{script}: citizen damage");
            var deaths = new List<string>();
            quests.CitizenSoundFile = (extras, key) => QuestNatives.CitizenSound(actors, extras, key);
            quests.PlayCitizenSound = (source, key, file, position) =>
            {
                if (source != actor || key is not ("fdie" or "bdie")) return;
                byte[] header = new byte[4];
                sounds.ReadPrefix(file, header);
                if (!header.AsSpan().SequenceEqual("OggS"u8) || position.Y <= source.Position!.Value.Y)
                    failures.Add($"{script}: invalid death sound or position");
                deaths.Add(file);
                Console.WriteLine($"  death_sound={key} file={file} at={position}");
            };
            // The player answers.
            int swings = 0;
            for (int i = 0; i < 200 && !actor.IsDead && swings < 60; i++)
            {
                quests.Advance(0.65);
                MoveActor(actor);
                if (quests.Combat.Attack(actor.Handle)) swings++;
            }
            quests.Advance(5);
            Console.WriteLine($"  hits_landed={swings} dead={actor.IsDead} health={actor.Health} reputation={state.Reputation:0.###} fighting={actor.IsFightingPlayer}");
            if (!actor.IsDead || actor.Health != 0 || actor.IsFightingPlayer) failures.Add($"{script}: not killed");
            if (deaths.Count != 1) failures.Add($"{script}: expected one death sound, got {deaths.Count}");
            ReportStops(quests, start, script, failures);
            Console.WriteLine($"  can_use={actor.CanUse}");
            int before = quests.World.Inventory!.Stacks.Count;
            bool used = quests.Use(actor.Handle, 1);
            Console.WriteLine($"  use={used} inventory_stacks={before}->{quests.World.Inventory.Stacks.Count} log={string.Join(",", quests.World.Inventory.Log.Select(c => c.ToString()))}");
        }

        // The powder house dobermans.
        const string house = "r2_house_2_02_d1q04.isc";
        ScenePlacedActor[] dogs = [.. SceneQuestActorReader.Dobermans(scenes, actors, scripts, house)];
        {
            var (quests, state) = NewWorld(definition, worlds, actors, house);
            quests.World.PlayerScene = house;
            quests.AddSceneActors(dogs, house);
            QuestActor[] pair = [.. quests.Actors.Where(a => a.Scene == house && a.ScriptName!.Contains("doberman", StringComparison.Ordinal))];
            foreach (QuestActor dog in pair) Register(actors, dog);
            QuestActor target = pair[0];
            quests.PlayerPosition = target.Position!.Value + new Vector3(0, 0, 500);
            int start = quests.Requests.Count;
            quests.Advance(1);
            if (pair.Any(d => d.IsFighting)) failures.Add("dobermans: attack who only looks at them");
            quests.PlayerPosition = target.Position!.Value + new Vector3(0, 0, 90);
            quests.Combat.Attack(target.Handle);
            Console.WriteLine($"== dobermans fighting={string.Join(',', pair.Select(d => d.IsFightingPlayer))} at distance {Vector3.Distance(target.Position!.Value, quests.PlayerPosition!.Value):0}");
            for (int i = 0; i < 300 && state.Health > 0.9; i++) Step(quests, pair);
            Console.WriteLine($"  player_health={state.Health:0.####} fighting={string.Join(',', pair.Select(d => d.IsFightingPlayer))}");
            if (state.Health >= 1) failures.Add("dobermans: no bite");
            foreach (QuestActor dog in pair)
            {
                int swings = 0;
                for (int i = 0; i < 200 && !dog.IsDead && swings < 40; i++)
                {
                    quests.Advance(0.65);
                    foreach (QuestActor each in pair) MoveActor(each);
                    if (Vector3.Distance(dog.Position!.Value, quests.PlayerPosition!.Value) > 100)
                        quests.PlayerPosition = dog.Position - Vector3.Normalize(dog.Position!.Value - quests.PlayerPosition!.Value) * 90;
                    if (quests.Combat.Attack(dog.Handle)) swings++;
                }
                quests.Advance(5);
                Console.WriteLine($"  {dog.Name}@{dog.Point} landed={swings} dead={dog.IsDead} health={dog.Health}");
                if (!dog.IsDead) failures.Add($"{dog.Name}: not killed");
            }
            ReportStops(quests, start, "dobermans", failures);
        }
        foreach (string failure in failures) Console.WriteLine("FAIL " + failure);
        return failures.Count == 0 ? 0 : 1;

        (QuestWorld Quests, PlayerState State) NewWorld(WorldDefinition world, VfsArchive worldArchive, VfsArchive extras, string scene)
        {
            var host = new ScriptHost(GameClock.NewGame(), _ => { });
            var start = new WorldStart(world, _ => [], host.Trace);
            var quests = new QuestWorld(start, host, Generated.ImportedScene.Quests, _ => null, () => [], host.Trace);
            start.Quests = quests;
            PlayerState state = PlayerState.FromExtras(Text(extras, "player_danko.xml"));
            var inventory = new Inventory(ItemCatalog.Read(worldArchive), state, state.StartingItems)
            {
                ExtrasItems = name => ItemExtras.Parse(Text(extras, name))
            };
            start.Inventory = inventory;
            start.PlayerScene = scene;
            quests.Combat.Configure(Text(extras, "d1q03_butcher.xml"), Text(extras, "butcher_common.xml"));
            return (quests, state);
        }

        void Register(VfsArchive extras, QuestActor actor)
        {
            string xml = Text(extras, actor.Extras!);
            string? common = Combat.CommonFile(xml);
            Combat.Register(actor, xml, common == null ? null : Text(extras, common));
        }

        void Step(QuestWorld quests, params QuestActor[] movers)
        {
            quests.Advance(0.1);
            foreach (QuestActor mover in movers) MoveActor(mover);
        }

        // The death handlers stop at opcode 32 of GenerateMoney (the importer does not translate it): printed, not a failure.
        static void ReportStops(QuestWorld quests, int start, string label, List<string> failures)
        {
            foreach (string stop in quests.Requests.Skip(start).Where(r => r.Contains("script stopped", StringComparison.Ordinal)).Distinct())
            {
                Console.WriteLine("  stop: " + stop);
                if (!stop.Contains("operation 32", StringComparison.Ordinal)) failures.Add($"{label}: {stop}");
            }
        }

        static void MoveActor(QuestActor actor)
        {
            if (actor.MovementTarget is not { } target || actor.Position is not { } at || actor.IsDead) return;
            Vector3 offset = (target - at) with { Y = 0 };
            if (offset.Length() < 1) return;
            Vector3 next = at + Vector3.Normalize(offset) * Math.Min(offset.Length(), 12);
            actor.UpdatePose(next, offset);
        }

        static string Text(VfsArchive archive, string path)
        {
            VfsEntry entry = archive.GetEntry(path);
            byte[] bytes = new byte[entry.Size];
            archive.ReadPrefix(entry.Path, bytes);
            return Encoding.UTF8.GetString(bytes);
        }
#else
        Console.WriteLine("The local import is absent: nothing to run.");
        return 1;
#endif
    }
}
