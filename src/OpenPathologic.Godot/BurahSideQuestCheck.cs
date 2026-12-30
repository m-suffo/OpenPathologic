#if IMPORTED_SCENE
using Godot;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Runtime;
using static OpenPathologic.Godot.CheckTools;

namespace OpenPathologic.Godot;

// ENG-115: save with the sample and both errands open. After loading, give the sample, skip the film,
// ask the worker for his knife, spare the fugitive and report back to both employers.
internal static class BurahSideQuestCheck
{
    private const string Lodge = "storojka_burah.isc", Lender = "lc_house6_05_burah.isc";
    private const string Grif = "warehouse_grif_burah.isc", Notkin = "warehouse_notkin_burah.isc";
    private static ItemAmount[]? _goods;
    private static readonly int[] Endings = [203, 207, 211];
    private const string Sample = "b1q02_blood";

    internal static async Task<bool> Run(RoomView view, RoomScriptServices services, PlayerSession session, bool fullFilm)
    {
        string savePath = ProjectSettings.GlobalizePath(fullFilm ? "user://checks/b1q02-full.json" : "user://checks/b1q02-check.json");
        WorldStart world = services.World!;
        QuestWorld quests = world.Quests!;
        RoomDialogue panel = view.DialogueUi!;
        RoomPlayer player = view.GetChildren().OfType<RoomPlayer>().Single();
        Require(world.Hero == Protagonist.Haruspex, "Wrong protagonist.");
        if (!view.WasLoaded)
        {
            await Enter(Notkin);
            await Talk("Notkin");
            await Enter(Grif);
            await Talk("Grif");
            await Enter(Lodge);
            await Talk("Laska");
            Require(Stage("b1q02") == 1 && Shown().Nodes.ContainsKey(Actor("b1q02_agony.xml").Handle), "Missing patient.");
            Require(session.UseItem("tourniquet") && session.State.Health > 0.3, "The donation would kill the player.");
            await Enter(Lender);
            double before = session.State.Health;
            await Gorbun();
            Require(Math.Abs(before - session.State.Health - 0.3) < 0.001, "Wrong cost of donating blood.");
            await Gorbun(trade: true);
            ActiveQuests();
            CheckScripts();
            Require(view.QuickSave(savePath) == "Game saved.", "Could not save the two errands.");
            Require(view.QuickLoad(savePath) == "Loading.", "Could not load.");
            return true;
        }

        File.Delete(savePath);
        for (int i = 0; i < 600 && world.PlayerScene != Lender; i++) await Frames(1);
        await Frames(10);
        Require(world.PlayerScene == Lender, "Wrong room after loading.");
        ActiveQuests();
        await Gorbun(trade: true);
        await Enter(Lodge);
        await Frames(240);
        QuestActors room = Shown();
        await Talk("Laska", 19044);
        Require(Stage("b1q02") == 1000 && session.Inventory.Count(Sample) == 0, "The sample was not used.");
        Require(room.Playback != null && quests.CameraMotion == "cs_b1q02.mot" && quests.CameraKey == "space" &&
            quests.Sepia == (0.5f, 0.886f) && view.SaveRefusal() != null, "The film did not start.");
        Require(room.Nodes.ContainsKey(quests.Find("cs_b1q02_worker")!.Handle), "Missing figure in the film.");
        if (fullFilm)
        {
            for (int i = 0; i < 1000 && room.Playback != null; i++) await Frames(1);
        }
        else
        {
            using var key = new InputEventKey { PhysicalKeycode = Key.Space, Pressed = true };
            room._UnhandledInput(key);
        }
        await Frames(4);
        ScenePoint target = world.GetLocator(Lodge, "pt_cs_player")!;
        Require(Shown() == room && room.Playback == null && quests.CameraMotion == null && quests.CameraKey == null &&
            quests.Sepia == default && quests.PlayerNoAccess is null or 0 && quests.Find("cs_b1q02_worker") == null &&
            player.Position.DistanceTo(RoomGeometry.PositionMeters(target.Position)) < 0.25f, "The film did not return control in the lodge.");
        await Visit(Actor("b1q02_worker.xml"), 19069);
        Require(session.Inventory.Count("Knife") == 1, "No knife.");

        await view.EnterTown();
        QuestActor fugitive = Actor("b1q03_doberman.xml");
        player.Position = RoomGeometry.PositionMeters(fugitive.Position!.Value) + Vector3.Back;
        await Visit(fugitive, 19225);
        Require(Stage("b1q03_retreat") == 1, "The fugitive did not leave.");
        await Enter(Grif);
        await Talk("Grif", 19092);
        await Enter(Notkin);
        await Talk("Notkin");
        Require(Stage("b1q03") == 1000 && Endings.All(id => quests.Diary.Entries.Any(entry => entry.Id == id)), "Missing quest endings.");
        // The main quest and both outcomes of the midnight test have a check of their own.
        world.Call("SetVariable", ["b1q01", 1000]);
        quests.Host.Advance(TimeSpan.FromHours(24.1) - quests.Host.Clock.Elapsed);
        await view.EnterTown();
        await Frames(5);
        Require(quests.Actors.All(actor => actor.IsRemoved || actor.Extras != "b1q02_worker.xml"), "The worker stayed past midnight.");
        Require(quests.Host.Clock.Day == 2 && !world.IsGameOver && Stage("b1q02") == 1000 && Stage("b1q03") == 1000, "Midnight lost a quest.");
        CheckScripts();
        GD.Print("b1q02 and b1q03 check passed.");
        return false;

        int Stage(string key) => world.Variables.GetValueOrDefault(key) as int? ?? 0;
        QuestActor Actor(string extras) => quests.Actors.Single(a => !a.IsRemoved && a.Extras == extras);
        QuestActors Shown() => view.Active.GetChildren().OfType<QuestActors>().Single();
        Task Frames(int count) => AnnaQuestCheck.Pass(view, count);

        void ActiveQuests()
        {
            Require(Stage("b1q02") == 2 && Stage("b1q03") == 1 && session.Inventory.Count(Sample) == 1 &&
                Actor("b1q03_doberman.xml").CanUse && Actor("b1q02_agony.xml").IsScripted, "Missing errands or sample.");
        }

        async Task Enter(string scene)
        {
            ScenePoint point = world.GetLocator(scene, "pt_door1") ?? throw new InvalidOperationException($"No door in {scene}.");
            await view.Enter(new PlayerPlacement(scene, point.Position, point.Direction));
            await Frames(5);
        }

        async Task Talk(string name, params int[] replies)
        {
            await AnnaQuestCheck.TalkInRoom(view, services, name, replies);
            BurahQuestCheck.CloseWindows(session, name);
        }

        async Task Gorbun(bool trade = false)
        {
            Area3D figure = view.Active.GetChildren().OfType<Area3D>().Single(node =>
                node.HasMeta(RoomBuilder.ActorMeta) && node.GetMeta(RoomBuilder.ActorMeta).AsString() == "pers_gorbun");
            Transform3D saved = player.Eyes.GlobalTransform;
            player.Eyes.GlobalPosition = figure.GlobalPosition + Vector3.Back;
            player.Eyes.LookAt(figure.GlobalPosition);
            Require(services.TryUse(player.Eyes), "Gorbun is not usable.");
            player.Eyes.GlobalTransform = saved;
            panel.Refresh();
            await Finish(services.Objects!.Dialogue, trade ? 19310 : 19051);
            Require(quests.Trade.IsOpen == trade && session.Items.Visible == trade, "Unexpected trade state.");
            if (trade)
            {
                Require(quests.Trade.Goods.Count == 2 && quests.Trade.Terms.BarterProfile == 10, "Wrong stock or barter profile.");
                if (!view.WasLoaded) _goods = [.. quests.Trade.Goods];
                else Require(quests.Trade.Goods.SequenceEqual(_goods!), "The load changed the lender's stock.");
            }
            BurahQuestCheck.CloseWindows(session, "Gorbun");
            Require(!quests.Trade.IsOpen, "Trade did not close.");
        }

        async Task Visit(QuestActor actor, int reply)
        {
            await ShopsCheck.Approach(view, actor);
            Require(Shown().TryUse(panel) == actor.Handle, $"Cannot use {actor.Name}.");
            await Finish(quests.Dialogue, reply);
            BurahQuestCheck.CloseWindows(session, actor.Name);
        }

        async Task Finish(Dialogue dialogue, int reply)
        {
            bool selected = false;
            for (int turn = 0; panel.Visible && turn < 100; turn++)
            {
                int wanted = dialogue.Replies.ToList().FindIndex(choice => choice.ReplyId == reply);
                selected |= wanted >= 0;
                panel.SelectReply(Key.Key1 + Math.Max(0, wanted));
            }
            Require(selected && !panel.Visible && dialogue.HasEnded, $"Missing reply {reply}.");
            await Frames(5);
        }

        void CheckScripts()
        {
            if (quests.Requests.FirstOrDefault(line => line.Contains("script stopped", StringComparison.Ordinal)) is { } stop)
                throw new InvalidOperationException(stop);
            Require(quests.UnknownNatives.Count == 0, "Unknown natives: " + string.Join(", ", quests.UnknownNatives));
        }
    }
}
#endif
