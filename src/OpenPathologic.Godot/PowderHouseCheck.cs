#if IMPORTED_SCENE
using Godot;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Runtime;
using static OpenPathologic.Godot.CheckTools;

namespace OpenPathologic.Godot;

// ENG-82: the lockpick opens the powder house before Lara speaks of it (ENG-81). The player goes in, kills one of the dogs and leaves; the
// quest must still be whole afterwards: one powder, no new dogs, each diary entry once. Saved in the town before the talk and in the
// house after it.
internal static class PowderHouseCheck
{
    private const string House = "r2_house_2_02_d1q04.isc", Door = "r2_house_2_02@door1", LaraScene = "cot_lara_danko.isc", Quest = "d1q04";
    private const string PowderExtras = "d1q04_item_powder.xml";
    private static readonly string Path = ProjectSettings.GlobalizePath("user://checks/powder-house-check.json");
    // Kept across the two loads.
    private static int _step;
    private static string _tables = "", _dogs = "";

    /// <summary>Returns true after asking for a load: the scene starts again and calls this once more.</summary>
    internal static async Task<bool> Run(RoomView view, RoomScriptServices services, PlayerSession session)
    {
        WorldStart world = services.World!;
        QuestWorld quests = world.Quests!;
        if (_step == 0)
        {
            // The skipped film of the courtyard.
            quests.Send("quest_d1_01", "cutscene_end");
            await AnnaQuestCheck.Pass(view, 60);
            await view.EnterTown();
            string? problem = await LockpickCheck.Open(view, services, session, Door);
            Require(problem == null, $"{Door} {problem}.");
            await EnterByDoor();
            Require(Powders().Length == 0 && Stage() is null or 0, "The powder is there before Lara speaks of it.");
            Require(Dogs().Count(dog => !dog.IsDead) == 2, $"The house has the dogs {DescribeDogs()}.");
            await KillDog();
            _tables = Tables();
            _dogs = DescribeDogs();
            Report("early");
            await view.EnterTown();
            await AnnaQuestCheck.Pass(view, 5);
            return Reload();
        }

        Require(view.WasLoaded, "The load was not applied.");
        await AnnaQuestCheck.Pass(view, 60);
        if (_step == 1)
        {
            Require(services.Town!.Room.Find(Door)!.GetProperty("locked") == 0, "The door is locked again.");
            Require(Powders().Length == 0, "The load brought the powder.");
            await Enter(LaraScene);
            await AnnaQuestCheck.TalkInRoom(view, services, "Lara");
            Require(Stage() is 1, $"Lara did not ask for the powder: {Quest} is {Stage()}.");
            Report("asked");
            await view.EnterTown();
            await EnterByDoor();
            CheckHouse();
            return Reload();
        }

        File.Delete(Path);
        CheckHouse();
        QuestActor powder = Powders().Single();
        await Take(powder);
        Require(session.Inventory.Count("powder") == 1 && powder.IsRemoved, "The powder was not taken once.");
        Report("taken");
        await view.EnterTown();
        await EnterByDoor();
        Require(Powders().Length == 0, "The powder came back.");
        await Enter(LaraScene);
        int money = session.State.Money;
        await AnnaQuestCheck.TalkInRoom(view, services, "Lara");
        Require(Stage() is 1000 && session.Inventory.Count("powder") == 0 && session.State.Money == money + 1000,
            $"Lara did not end the quest: {Quest} is {Stage()}, money={money}->{session.State.Money}.");
        Report("ended");
        Require(quests.Requests.FirstOrDefault(line => line.Contains("script stopped", StringComparison.Ordinal)) is not { } stop, "A script stopped.");
        Require(quests.UnknownNatives.Count == 0, "Unknown natives: " + string.Join(", ", quests.UnknownNatives));
        GD.Print("Powder house check passed.");
        return false;

        object? Stage() => world.Variables.GetValueOrDefault(Quest);

        QuestActor[] Powders() => [.. quests.Actors.Where(actor => actor.Extras == PowderExtras && !actor.IsRemoved)];

        QuestActor[] Dogs() => [.. quests.Actors.Where(actor => actor.Name == "pers_doberman" && !actor.IsRemoved)];

        string DescribeDogs() => string.Join(',', Dogs().Select(dog => $"{dog.Point}:{(dog.IsDead ? "dead" : "alive")}"));

        string Tables() => string.Join(',', quests.Actors.Where(actor => !actor.IsRemoved && actor.Scene == House &&
            actor.Extras?.StartsWith("item_", StringComparison.Ordinal) == true).Select(actor => $"{actor.Extras}@{actor.Position}").Order(StringComparer.Ordinal));

        QuestActors Shown() => view.Active.GetChildren().OfType<QuestActors>().Single();

        void Report(string when)
        {
            int[] diary = [.. quests.Diary.Entries.Select(entry => entry.Id)];
            GD.Print($"powder_house when={when} stage={Stage()} powders={Powders().Length} dogs={DescribeDogs()} diary={string.Join(',', diary)}");
            Require(diary.Distinct().Count() == diary.Length, "The diary has an entry twice.");
        }

        void CheckHouse()
        {
            Report("house");
            Require(services.Objects!.Scene == House, $"The player is in {services.Objects.Scene}.");
            Require(Powders().Length == 1, $"The house has {Powders().Length} powders.");
            // The things on the tables are models of the room, not figures.
            int drawn = view.Active.GetChildren().OfType<MeshInstance3D>().Count(model => model.IsVisibleInTree() && model.GetChildren().OfType<Area3D>()
                .Any(area => area.HasMeta("quest_actor_handle") && area.GetMeta("quest_actor_handle").AsInt32() == Powders()[0].Handle));
            Require(drawn == 1, $"The powder is drawn {drawn} times.");
            Require(DescribeDogs() == _dogs && Dogs().All(dog => Shown().Nodes.ContainsKey(dog.Handle)), $"The dogs are {DescribeDogs()}, not {_dogs}.");
            Require(Tables() == _tables, "The things on the tables changed.");
        }

        bool Reload()
        {
            _step++;
            string answer = view.QuickSave(Path);
            Require(answer == "Game saved.", $"The game was not saved: {answer}");
            answer = view.QuickLoad(Path);
            Require(answer == "Loading.", $"The load did not start: {answer}");
            return true;
        }

        async Task EnterByDoor()
        {
            string? problem = await LockpickCheck.Open(view, services, session, Door);
            Require(problem == null, $"{Door} {problem}.");
            Task? before = view.PendingChange;
            Require(services.TryUse(view.GetViewport().GetCamera3D()) && view.PendingChange != null && view.PendingChange != before, "The door does not lead in.");
            await view.PendingChange!;
            await AnnaQuestCheck.Pass(view, 5);
            Require(services.Objects!.Scene == House, $"{Door} leads to {services.Objects.Scene}.");
        }

        async Task Enter(string scene)
        {
            ScenePoint point = world.GetLocator(scene, "pt_door1") ?? throw new InvalidOperationException($"No arrival point in {scene}.");
            await view.Enter(new PlayerPlacement(scene, point.Position, point.Direction));
            await AnnaQuestCheck.Pass(view, 5);
        }

        async Task Take(QuestActor thing)
        {
            session.State.Health = 1;
            Camera3D camera = view.GetViewport().GetCamera3D();
            Vector3 target = RoomGeometry.PositionMeters(thing.Position!.Value) + Vector3.Up * 0.03f;
            Transform3D saved = camera.GlobalTransform;
            bool used = false;
            for (int step = 0; step < 8 && !used; step++)
            {
                camera.GlobalPosition = target + (Vector3.Back.Rotated(Vector3.Up, step * Mathf.Pi / 4) + Vector3.Up) * 0.7f;
                camera.LookAt(target);
                used = Shown().TryUse(view.DialogueUi!) == thing.Handle;
            }
            camera.GlobalTransform = saved;
            Require(used, "The powder cannot be used.");
            await AnnaQuestCheck.Pass(view, 5);
        }

        // Beside the dog, blow after blow. The player is healed: the fight itself is checked in town-quests-check.
        async Task KillDog()
        {
            QuestActor dog = Dogs()[0];
            Node3D body = Shown().Nodes[dog.Handle];
            RoomPlayer player = view.GetChildren().OfType<RoomPlayer>().Single();
            Camera3D camera = view.GetViewport().GetCamera3D();
            for (int i = 0; i < 60 && !dog.IsDead; i++)
            {
                session.State.Health = 1;
                player.GlobalPosition = body.GlobalPosition + Vector3.Back.Rotated(Vector3.Up, i * Mathf.Pi / 4);
                camera.LookAt(body.GlobalPosition + Vector3.Up * 0.5f);
                await AnnaQuestCheck.Pass(view, 42);
                camera.LookAt(body.GlobalPosition + Vector3.Up * 0.5f);
                Shown().TryAttack();
            }
            session.State.Health = 1;
            Require(dog.IsDead, $"The dog does not die: health={dog.Health}.");
        }
    }
}
#endif
