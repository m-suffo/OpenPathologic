#if IMPORTED_SCENE
using Godot;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Runtime;
using static OpenPathologic.Godot.CheckTools;

namespace OpenPathologic.Godot;

// ENG-117: save at Grif's, intervene at the station, follow the patrol and open the father's house.
internal static class BurahStationCheck
{
    private const string Grif = "warehouse_grif_burah.isc", Nest = "house_spi4ka_burah.isc";
    private const string House = "d2q01_house1.isc", Door = "d2q01_house1@door1", KeyItem = "burah_father_key";

    internal static async Task<bool> Run(RoomView view, RoomScriptServices services, PlayerSession session)
    {
        string save = ProjectSettings.GlobalizePath("user://checks/b1q04-check.json");
        WorldStart world = services.World!;
        QuestWorld quests = world.Quests!;
        RoomPlayer player = view.GetChildren().OfType<RoomPlayer>().Single();
        RoomDialogue panel = view.DialogueUi!;
        Require(world.Hero == Protagonist.Haruspex, "Wrong protagonist.");
        if (!view.WasLoaded)
        {
            await Enter(Nest);
            Require(quests.Actors.All(a => a.IsRemoved || a.Extras != "NPC_Burah_Spi4ka.xml"), "Spi4ka never left.");
            await Enter(Grif);
            for (int i = 0; i < 4 && quests.Find("quest_b1_04") == null; i++)
            {
                await AnnaQuestCheck.TalkInRoom(view, services, "Grif");
                BurahQuestCheck.CloseWindows(session, "Grif");
            }
            Until(11.1);
            CheckCast();
            Require(view.QuickSave(save) == "Game saved.", "Could not save at Grif's.");
            Require(view.QuickLoad(save) == "Loading.", "Could not load.");
            return true;
        }

        for (int i = 0; i < 600 && world.PlayerScene != Grif; i++) await Frames(1);
        await Frames(10);
        Require(world.PlayerScene == Grif, "Wrong scene after load.");
        CheckCast();
        await view.EnterTown();
        await Frames(5);
        QuestActor first = Actor("b1q04_grabitel.xml");
        Near(first);
        await Frames(15);
        Require(first.Opponent != null, "The two sides did not meet.");
        Defeat(first);
        Defeat(Actor("b1q04_grabitel2.xml"));
        Require(Stage("b1q04_attack") == 1 && Stage("b1q04_dead") == 1, "Missing fight results.");

        await Talk(Actor("b1q05_patrol_house.xml"), 32281);
        Require(world.Marks.ContainsKey("b1q05PatrolGroup"), "No patrol mark.");
        Defeat(Actor("b1q05_patrol_house.xml"));
        QuestActor carrier = Actor("b1q05_patrol_key.xml");
        await Talk(carrier, 32267);
        Require(Actor("b1q05_patrol.xml").IsFightingPlayer, "The partner did not join.");
        Defeat(carrier);
        Defeat(Actor("b1q05_patrol.xml"));
        // The longer of the two falls (fdie) lasts 8.1 s.
        for (int i = 0; i < 600 && !carrier.CanUse; i++) await Frames(1);
        Require(quests.Use(carrier.Handle, world.FindActor("player")), "The carrier cannot be searched.");
        ItemContainer loot = quests.TakeLootRequest() ?? throw new InvalidOperationException("No patrol loot.");
        Require(loot.Take(loot.Items.ToList().FindIndex(item => item.Name == KeyItem)) && session.Inventory.Count(KeyItem) == 1, "Missing key.");
        Require(services.Use(Door, player.Eyes.GlobalPosition) && services.LastTeleport?.Scene == House, "The key did not open the house.");
        await view.PendingChange!;
        await Frames(5);
        Require(world.PlayerScene == House && session.Inventory.Count(KeyItem) == 0, "Wrong arrival or key not consumed.");
        QuestActor[] rats = [.. quests.Actors.Where(a => !a.IsRemoved && a.Extras == "b1q05_rat.xml")];
        Require(rats.Length == 4, "Expected four rats.");
        foreach (QuestActor rat in rats) Defeat(rat);
        await Talk(Actor("b1q05_spi4ka.xml"), 32289);
        Require(Stage("b1q05") == 1000 && world.Marks.ContainsKey("b1q05Spi4kaGotoMishka"), "Missing rescue.");
        await Enter(Nest);
        await AnnaQuestCheck.TalkInRoom(view, services, "Spi4ka");
        BurahQuestCheck.CloseWindows(session, "Spi4ka");
        world.Call("SetVariable", ["b1q01", 1000]);
        Until(24.1);
        await Frames(5);
        Require(quests.Host.Clock.Day == 2 && !world.IsGameOver && Stage("b1q05") == 1000 &&
            quests.Find("quest_b1_04") == null && quests.Find("quest_b1_05") == null, "Wrong midnight.");
        CheckScripts();
        GD.Print("b1q04 and b1q05 check passed.");
        return false;

        int Stage(string key) => world.Variables.GetValueOrDefault(key) as int? ?? 0;
        QuestActor Actor(string extras) => quests.Actors.Single(a => !a.IsRemoved && a.Extras == extras);
        Task Frames(int count) => AnnaQuestCheck.Pass(view, count);
        void Until(double hour) => quests.Host.Advance(TimeSpan.FromHours(hour) - quests.Host.Clock.Elapsed);
        void Near(QuestActor actor) => player.GlobalPosition = RoomGeometry.PositionMeters(actor.Position!.Value) + Vector3.Back;

        async Task Enter(string scene)
        {
            ScenePoint point = world.GetLocator(scene, "pt_door1")!;
            await view.Enter(new PlayerPlacement(scene, point.Position, point.Direction));
            await Frames(5);
        }

        void CheckCast()
        {
            Require(quests.Actors.Count(a => !a.IsRemoved && a.Extras == "b1q04_worker.xml") == 2 &&
                Actor("b1q04_grabitel.xml") != Actor("b1q04_grabitel2.xml") &&
                Actor("b1q05_woman.xml").IsScripted && Actor("b1q05_spi4ka.xml").Scene == House, "Incomplete cast.");
            CheckScripts();
        }

        void CheckScripts()
        {
            if (quests.Requests.FirstOrDefault(line => line.Contains("script stopped", StringComparison.Ordinal)) is { } stop)
                throw new InvalidOperationException(stop);
            Require(quests.UnknownNatives.Count == 0, "Unknown natives: " + string.Join(", ", quests.UnknownNatives));
        }

        void Defeat(QuestActor actor)
        {
            Near(actor);
            quests.PlayerPosition = actor.Position!.Value + System.Numerics.Vector3.UnitZ * 100;
            for (int i = 0; i < 8 && !actor.IsDead; i++)
                Require(quests.Combat.Attack(actor.Handle, paced: true), $"Missed {actor.Extras}.");
            Require(actor.IsDead, $"Still alive: {actor.Extras}.");
        }

        async Task Talk(QuestActor actor, int reply)
        {
            Near(actor);
            QuestActors shown = view.Active.GetChildren().OfType<QuestActors>().Single();
            Transform3D eyes = player.Eyes.Transform;
            if (actor.Scene == House)
            {
                // Aim at the figure on the floor. Its locator is above the floor of the house.
                await Frames(3);
                Vector3 chest = shown.Nodes[actor.Handle].GlobalPosition + Vector3.Up;
                for (int step = 0; step < 8 && shown.Aimed() != actor.Handle; step++)
                {
                    player.Eyes.GlobalPosition = chest + Vector3.Back.Rotated(Vector3.Up, step * Mathf.Pi / 4);
                    player.Eyes.LookAt(chest);
                }
            }
            else await ShopsCheck.Approach(view, actor);
            Require(shown.TryUse(panel) == actor.Handle, $"Cannot use {actor.Name}.");
            player.Eyes.Transform = eyes;
            bool selected = false;
            for (int turn = 0; panel.Visible && turn < 100; turn++)
            {
                int wanted = quests.Dialogue.Replies.ToList().FindIndex(choice => choice.ReplyId == reply);
                selected |= wanted >= 0;
                panel.SelectReply(Key.Key1 + Math.Max(0, wanted));
            }
            Require(selected && !panel.Visible, $"Missing reply {reply}.");
            BurahQuestCheck.CloseWindows(session, actor.Name);
            await Frames(5);
            CheckScripts();
        }
    }
}
#endif
