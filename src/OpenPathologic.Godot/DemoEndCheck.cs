#if IMPORTED_SCENE
using Godot;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Runtime;
using static OpenPathologic.Godot.CheckTools;

namespace OpenPathologic.Godot;

/// <summary>ENG-92, ENG-124 (<c>demo-end-check</c>): after midnight everybody sends the player to the theatre; the demo ends at the door that
/// leaves it after its show, or at seven for who did not go, never over something that is going on, and a game saved in the street after
/// that ends again when it is loaded.</summary>
internal static class DemoEndCheck
{
    private enum Step { People, Theatre, LoadedAfterTheatre, Morning, LoadedAfterMorning }

    private static readonly string Save = ProjectSettings.GlobalizePath("user://checks/demo-end-check.json");
    // Kept across the scene starts of this run.
    private static Step _step;

    /// <summary>Returns true when the check goes on in the scene that starts next.</summary>
    internal static async Task<bool> Run(RoomView view, RoomScriptServices services, PlayerSession session, RoomDialogue panel, string directory)
    {
        Step step = _step++;
        GD.Print($"demo_end_step={step}");
        switch (step)
        {
            case Step.People:
                await AskPeople(view, services, session, panel, directory);
                view.GetTree().ReloadCurrentScene();
                return true;
            case Step.Theatre:
                await LeaveTheatre(view, services, session);
                CheckClosing(view, session, usesKey: true);
                view.QuickLoad(Save);
                return true;
            case Step.Morning:
                await SeeMorning(view, services, session, panel);
                CheckClosing(view, session, usesKey: false);
                view.QuickLoad(Save);
                return true;
            default:
                File.Delete(Save);
                if (step == Step.LoadedAfterTheatre)
                {
                    Require(view.WasLoaded && !view.TryEndDemo(), "A game saved in the theatre must go on there.");
                    // As in a game saved in the street before the demo ended at the door.
                    await view.EnterTown();
                }
                Require(view.WasLoaded && !session.IsOver && view.TryEndDemo() && session.Ending.ClosingText == DemoEnd.Text, "A game saved after the end must end again.");
                if (step == Step.LoadedAfterMorning)
                {
                    GD.Print("Demo end check passed.");
                    return false;
                }
                view.GetTree().ReloadCurrentScene();
                return true;
        }
    }

    private static async Task LeaveTheatre(RoomView view, RoomScriptServices services, PlayerSession session)
    {
        await view.EnterTown();
        StartNight(services);
        Require(!view.TryEndDemo(), "Midnight alone must not end the demo.");
        await Cross("theater@door1");
        QuestActors hall = view.Active.GetChildren().OfType<QuestActors>().Single();
        Require(hall.Playback != null && !view.TryEndDemo(), "The hall must finish first.");
        await Until(() => hall.Night != null);
        Require(!view.TryEndDemo(), "The show must finish first.");
        using var key = new InputEventKey { PhysicalKeycode = Key.Space, Pressed = true };
        for (int i = 0; i < 60; i++) await view.ToSignal(view.GetTree(), SceneTree.SignalName.ProcessFrame);
        hall.Night!._Input(key);
        await Until(() => hall.Night == null && view.SaveRefusal() == null);
        Require(!view.TryEndDemo(), "The demo must not end inside the theatre.");

        Require(view.Save(Save, null) == null, "The theatre after its show must be a place to save.");
        Task<RoomPlayer>? arrival = view.PendingChange;
        Require(services.Use("itheater@door1", view.GetViewport().GetCamera3D().GlobalPosition), "The door of the theatre must open.");
        Require(session.IsOver && view.PendingChange == arrival, "The door that leaves the theatre must end the demo, not reach the street.");

        async Task Cross(string door)
        {
            Require(services.Use(door, view.GetViewport().GetCamera3D().GlobalPosition), $"{door} must open.");
            await view.PendingChange!;
        }

        async Task Until(Func<bool> condition)
        {
            for (double seconds = 0; seconds < 60; seconds += view.GetProcessDeltaTime())
            {
                if (condition()) return;
                await view.ToSignal(view.GetTree(), SceneTree.SignalName.ProcessFrame);
            }
            throw new InvalidOperationException("The night at the theatre did not go on.");
        }
    }

    private static async Task SeeMorning(RoomView view, RoomScriptServices services, PlayerSession session, RoomDialogue panel)
    {
        Require(!view.WasLoaded, "The second way needs a new game.");
        StartNight(services);
        services.Advance(new TimeSpan(1, 6, 59, 0) - services.Host.Clock.Elapsed);
        Require(!view.TryEndDemo(), "The demo must not end before seven.");
        // Eva is asked something at seven.
        ScenePoint eva = WorldStart.FindLocator(services.Objects!.Points, "pt_eva") ?? throw new InvalidOperationException("Missing speaker locator.");
        Vector3 face = RoomGeometry.PositionMeters(eva.Position) + Vector3.Up * 1.35f;
        Camera3D camera = view.GetViewport().GetCamera3D();
        Transform3D eyes = camera.GlobalTransform;
        camera.GlobalPosition = face + RoomGeometry.PositionMeters(eva.Direction).Normalized() * 1.1f;
        camera.LookAt(face);
        Require(services.TryUse(camera), "Eva does not answer.");
        camera.GlobalTransform = eyes;
        panel.Refresh();
        services.Advance(TimeSpan.FromMinutes(2));
        Require(panel.Visible && !view.TryEndDemo(), "The talk must finish first.");
        for (int i = 0; panel.Visible && i < 100; i++)
        {
            panel.SelectReply(Key.Key1);
            await view.ToSignal(view.GetTree(), SceneTree.SignalName.ProcessFrame);
        }
        session.Refresh();
        Require(!panel.Visible && !session.HasOpenWindow, "The reminder must leave nothing open.");
        Require(view.Save(Save, null) == null, $"The talk did not end: {view.SaveRefusal()}.");
        session.OpenWindow();
        Require(!view.TryEndDemo(), "The bed's window must be closed first.");
        session.Window.Press("sleep");
        Require(session.Sleep.IsSleeping && view.TryEndDemo() && !session.Sleep.IsSleeping && !session.HasOpenWindow, "Seven o'clock must end the demo of who sleeps.");
    }

    // Everybody of the houses, then people of the street, each asked once with either reply.
    private static async Task AskPeople(RoomView view, RoomScriptServices services, PlayerSession session, RoomDialogue panel, string directory)
    {
        Camera3D camera = view.GetViewport().GetCamera3D();
        WorldStart world = services.World!;
        Require(world.TalkInstead!() == null, "Before midnight people must say their own lines.");
        StartNight(services);
        int asked = 0;
        foreach ((string npc, string scene, _) in NpcTalkCheck.FindHouses(directory))
        {
            // The army's building stands in no part of the first night.
            if (npc == "Block") continue;
            ScenePoint arrival = NpcTalkCheck.Arrival(world, directory, scene, npc) ?? throw new InvalidOperationException($"No arrival point in {scene}.");
            RoomPlayer player = await view.Enter(new PlayerPlacement(scene, arrival.Position, arrival.Direction));
            // Viktor talks once the player has come near.
            Vector3 door = player.GlobalPosition;
            foreach (RoomTriggerAreas areas in view.Active.GetChildren().OfType<RoomTriggerAreas>())
                foreach ((_, _, TriggerArea area) in areas.Areas)
                {
                    player.GlobalPosition = RoomGeometry.PositionMeters(area.Center) with { Y = door.Y };
                    areas.Update();
                }
            player.GlobalPosition = door;
            string actor = services.Objects!.Objects.Select(item => item.Name).FirstOrDefault(name => name.Equals("NPC_" + npc, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException($"{npc} is not there after midnight.");
            Require(services.Use(actor, camera.GlobalPosition), $"{npc} does not answer.");
            Answer(npc, services.Objects.Dialogue);
        }

        // The barman and a shopkeeper say it instead of selling. Andrei belongs to the tavern by its own script.
        QuestWorld quests = world.Quests!;
        foreach (string scene in new[] { "house2_shop_dt05.isc", "shouse1_kabak_danko.isc" })
        {
            ScenePoint entrance = world.GetLocator(scene, "pt_door1") ?? throw new InvalidOperationException($"No arrival point in {scene}.");
            await view.Enter(new PlayerPlacement(scene, entrance.Position, entrance.Direction));
            QuestActor keeper = quests.Actors.Single(actor => actor is { IsSalesman: true, IsRemoved: false } && actor.Scene.Equals(scene, StringComparison.OrdinalIgnoreCase));
            for (int visit = 0; visit < 2; visit++)
            {
                Require(quests.Use(keeper.Handle, world.FindActor("player")) && quests.Dialogue.IsOpen && !quests.Trade.IsOpen, $"The keeper of {scene} does not talk.");
                panel.Attach(quests.Dialogue);
                Answer(keeper.ScriptName!, quests.Dialogue);
                Require(!quests.Trade.IsOpen, $"The keeper of {scene} sells after midnight.");
                panel.Attach(services.Objects!.Dialogue);
            }
        }
        Require(services.Use("NPC_Andrei", camera.GlobalPosition), "Andrei does not answer.");
        Answer("NPC_Andrei", services.Objects!.Dialogue);

        await view.EnterTown();
        var kinds = new HashSet<string>();
        for (int frame = 0; frame < 1800 && kinds.Count < 4; frame++)
        {
            view.AdvanceFrame(1.0 / 60);
            await view.ToSignal(view.GetTree(), SceneTree.SignalName.ProcessFrame);
            foreach (QuestActor person in quests.Actors.Where(each => each is { CanUse: true, IsDead: false } && each.Scene == WorldStart.OutdoorScene && !kinds.Contains(each.ScriptName!)).ToArray())
            {
                if (!quests.Use(person.Handle, world.FindActor("player")) || !quests.Dialogue.IsOpen) continue;
                kinds.Add(person.ScriptName!);
                panel.Attach(quests.Dialogue);
                Answer(person.ScriptName!, quests.Dialogue);
                panel.Attach(services.Objects!.Dialogue);
            }
        }
        Require(kinds.Count > 0, "Nobody of the street answered.");
        GD.Print($"demo_reminder indoors={asked - kinds.Count} street={string.Join('+', kinds.Order())}");

        void Answer(string who, Dialogue dialogue)
        {
            panel.Refresh();
            FixedTalk expected = world.TalkInstead!() ?? throw new InvalidOperationException("The reminder stopped.");
            Require(panel.Visible && dialogue.Message == expected.Message && dialogue.Replies.Select(reply => reply.Text).SequenceEqual(expected.Replies) &&
                expected.Replies.Count == 2, $"{who} does not send the player to the theatre.");
            Require(dialogue.NpcName.Length != 0, $"{who} has no name.");
            panel.SelectReply(asked++ % 2 == 0 ? Key.Key1 : Key.Key2);
            session.Refresh();
            GD.Print($"demo_reminder_talk who={who} speaker={dialogue.NpcName} portrait={dialogue.Photo} open={panel.Visible} window={session.HasOpenWindow}");
            Require(!panel.Visible && !dialogue.IsOpen && !session.HasOpenWindow, $"{who} did not end the talk.");
        }
    }

    // The day's main quest is done, or the game would be lost at midnight.
    private static void StartNight(RoomScriptServices services)
    {
        services.World!.Call("SetVariable", ["d1q01", 1000]);
        services.Advance(new TimeSpan(1, 0, 30, 0) - services.Host.Clock.Elapsed);
    }

    private static void CheckClosing(RoomView view, PlayerSession session, bool usesKey)
    {
        Require(session.IsOver && !view.TryEndDemo() && view.SaveRefusal() != null, "The demo must end once and refuse a save.");
        Require(session.Ending.ClosingText == DemoEnd.Text && session.Ending.Darkness == 0 && !session.Ending.Leave(), "The game must go dark before the text can be left.");
        Pass(3);
        Require(session.Ending.Darkness == 1 && !session.Death.Visible, "The text must be on black.");
        if (usesKey) Require(session.Ending.Leave(), "A key must leave the text.");
        else Pass(20);
        Require(session.Death.Visible && !session.Ending.IsPlaying && session.Ending.ClosingText.Length == 0 && session.Death.Entries.Contains("newgame"), "The menu must follow.");

        void Pass(double seconds)
        {
            for (double left = seconds; left > 0; left -= 0.1) session.Tick(0.1, sneak: false);
        }
    }
}
#endif
