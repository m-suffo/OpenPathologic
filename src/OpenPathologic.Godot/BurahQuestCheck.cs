#if IMPORTED_SCENE
using Godot;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Runtime;
using static OpenPathologic.Godot.CheckTools;

namespace OpenPathologic.Godot;

/// <summary>ENG-85 (<c>b1q01-check</c>): the Haruspex's first quest with the real talks. He is caught by the first dead and wakes up at
/// Notkin's; Vlad gives him the quest, Notkin and Grif tell him who is after him, Eva where he lives, and the Bachelor lets him go.
/// Midnight then lets the game go on. A save made before the last talk is loaded, everyone else he can visit talks, and midnight without
/// that last talk ends the game.</summary>
internal static class BurahQuestCheck
{
    private const string Quest = "b1q01", Eva = "cot_eva_burah.isc", Notkin = "warehouse_notkin_burah.isc", Grif = "warehouse_grif_burah.isc";
    private static readonly string Path = ProjectSettings.GlobalizePath("user://checks/b1q01-check.json");
    private static bool _loads;

    // Everyone else with a talk for the first day, where the scenes and their scripts put them. Block's office is not among the
    // interiors of world_burah.xml, and the hunchback's script is not translated.
    private static readonly (string Npc, string Scene)[] Others =
    [
        ("Georg", "cot_georg_burah.isc"), ("Maria", "cot_maria_burah.isc"), ("Viktor", "cot_viktor_burah.isc"), ("Alexandr", "cot_alexandr_burah.isc"),
        ("Anna", "cot_anna_burah.isc"), ("Julia", "cot_julia_burah.isc"), ("Lara", "cot_lara_burah.isc"), ("Katerina", "cot_katerina_burah.isc"),
        ("Ospina", "dt_house_1_04_burah.isc"), ("Petr", "house_petr_burah.isc"), ("Andrei", "shouse1_kabak_burah.isc"), ("Mat", "termitnik_mat_burah.isc"),
        ("Mark", "theater_burah.isc"), ("Han", "mnogogrannik_han_burah.isc"), ("Starshina", "boiny_burah.isc"),
        ("Mishka", "vagon_mishka_burah.isc"), ("Laska", "storojka_burah.isc")
    ];

    /// <summary>Returns true after asking for the load: the scene starts again and calls this once more.</summary>
    internal static async Task<bool> Run(RoomView view, RoomScriptServices services, PlayerSession session)
    {
        WorldStart world = services.World!;
        QuestWorld quests = world.Quests!;
        if (_loads)
        {
            File.Delete(Path);
            Require(view.WasLoaded && world.Hero == Protagonist.Haruspex, "The load was not applied.");
            for (int i = 0; i < 600 && services.Objects!.Scene != Eva; i++) await Frames(1);
            await Frames(30);
            RequireStage(1);
            foreach (string variable in new[] { "b1q01NotkinGotoGrif", "b1q01GrifToldAboutDanko", "oob1Eva2", "mt_eva" })
                Require(Equals(world.Variables.GetValueOrDefault(variable), 1), $"The save lost {variable}.");
            Require(world.Marks.ContainsKey("b1q01BakWillBeAt18"), "The save lost Eva's mark.");
            Require(quests.Find("b1q01_trigger") == null, "The ambush came back.");
            foreach ((string npc, string scene) in Others) await Talk(npc, scene);
            await EndDay();
            RequireStage(1);
            Require(world.IsGameOver && session.Ending.IsFailure, "The day without the quest must end the game.");
            CheckScripts();
            GD.Print("b1q01 check passed.");
            return false;
        }

        await Ambush();
        await Talk("Notkin", Notkin);
        // Vlad's door opens at eleven.
        Require(Equals(Locked("cot_bigvlad@door1"), 1), "Vlad's door must be locked in the morning.");
        quests.Host.Advance(TimeSpan.FromHours(11.1) - quests.Host.Clock.Elapsed);
        await Frames(2);
        await Talk("BigVlad", "cot_bigvlad_burah.isc");
        RequireStage(1);
        await Talk("Kapella", "cot_kapella_burah.isc");
        await Talk("MladVlad", "house_vlad_burah.isc");
        await Talk("Notkin", Notkin, 21229);
        await Talk("Grif", Grif);
        await Talk("Grif", Grif, 19253);
        Require(Equals(world.Variables.GetValueOrDefault("b1q01GrifToldAboutDanko"), 1), "Grif did not tell where the Bachelor lives.");
        await Talk("Eva", Eva);
        await Talk("Eva", Eva);
        foreach (string mark in new[] { "b1q01BigVladGotoKapella", "b1q01NotkinGotoGrif", "b1q01GrifGotoDanko", "b1q01BakWillBeAt18" })
            Require(world.Marks.ContainsKey(mark), $"The map has no {mark}.");
        Require(view.QuickSave(Path) == "Game saved.", "The game was not saved.");

        await Talk("Bakalavr", Eva);
        RequireStage(1000);
        Require(quests.Diary.Entries.Any(entry => entry.Id == 244), "The diary does not say how it ended.");
        await EndDay();
        RequireStage(1000);
        Require(!world.IsGameOver && !session.IsOver, "The game must go on after the quest.");
        CheckScripts();
        _loads = true;
        Require(view.QuickLoad(Path) == "Loading.", "The load did not start.");
        return true;

        // He walks into the area by the first dead: the film, and then Notkin's warehouse without a door in between.
        async Task Ambush()
        {
            QuestActors shown = view.Active.GetChildren().OfType<QuestActors>().Single();
            QuestActor[] bodies = [.. quests.Actors.Where(actor => actor.IsStreetBody)];
            Require(bodies.Length == 2 && bodies.All(body => shown.Bodies.ContainsKey(body.Handle)), "The two dead of the street are not bound.");
            QuestActor trigger = quests.Find("b1q01_trigger") ?? throw new InvalidOperationException("There is no ambush.");
            TriggerArea area = shown.Areas[trigger.Handle];
            RoomPlayer player = view.GetChildren().OfType<RoomPlayer>().Single();
            Task? before = view.PendingChange;
            player.GlobalPosition = RoomGeometry.PositionMeters(area.Center);
            await Frames(3);
            Cutscene film = shown.Playback ?? throw new InvalidOperationException("No film on area entry.");
            string[] cast = [.. quests.Actors.Where(actor => !actor.IsRemoved && actor.Name.StartsWith("cs_b1q01", StringComparison.Ordinal)).Select(actor => actor.Name)];
            double seconds = film.Motion.Keys[^1].TimeSeconds;
            GD.Print($"b1q01_film keys={film.Motion.Keys.Count} seconds={seconds} cast={string.Join(',', cast)}");
            Require(cast.Length == 10 && quests.Actors.Where(actor => cast.Contains(actor.Name)).All(actor => actor.IsAnimationRequested && shown.Nodes.ContainsKey(actor.Handle)),
                "Somebody of the film is missing.");
            for (int i = 0; i < seconds * 60 + 120 && view.PendingChange == before; i++) await Frames(1);
            Require(view.PendingChange != before, "The film does not lead anywhere.");
            await view.PendingChange!;
            await Frames(5);
            GD.Print($"b1q01_after_film scene={services.Objects!.Scene} clock={services.Host.Clock.Elapsed}");
            Require(services.Objects.Scene == Notkin && quests.CameraMotion == null && quests.PlayerNoAccess is null or 0, "He does not wake up at Notkin's.");
            Require(quests.Actors.All(actor => actor.IsRemoved || !cast.Contains(actor.Name)), "The figures of the film stay.");
        }

        void RequireStage(int stage)
        {
            object? now = world.Variables.GetValueOrDefault(Quest);
            GD.Print($"b1q01_stage value={now}");
            Require(Equals(now, stage), $"b1q01 is {now}, not {stage}.");
        }

        async Task EndDay()
        {
            quests.Host.Advance(TimeSpan.FromHours(24.1) - quests.Host.Clock.Elapsed);
            session.Refresh();
            if (world.IsGameOver)
            {
                // Nobody goes on after the end; the last frame would play those hours too.
                view.Active.ProcessMode = Node.ProcessModeEnum.Disabled;
                return;
            }
            // Out to the town with no frame in between: the figures of the room would play the hours skipped one by one.
            await view.EnterTown();
            await Frames(5);
        }

        async Task Talk(string npc, string scene, params int[] replies)
        {
            if (services.Objects!.Scene != scene)
            {
                object? locked = Locked(scene.Replace("_burah.isc", "@door1", StringComparison.Ordinal));
                GD.Print($"b1q01_door scene={scene} locked={locked}");
                // The people of the quest can be visited; the rest only have to talk.
                Require(_loads || !Equals(locked, 1), $"The door of {scene} is locked.");
                ScenePoint point = world.GetLocator(scene, "pt_door1") ?? throw new InvalidOperationException($"No arrival point in {scene}.");
                await view.Enter(new PlayerPlacement(scene, point.Position, point.Direction));
                await Frames(5);
            }
            await AnnaQuestCheck.TalkInRoom(view, services, npc, replies);
            CloseWindows(session, npc);
        }

        object? Locked(string door) => services.Town!.Room.Find(door)?.GetProperty("locked");

        void CheckScripts()
        {
            if (quests.Requests.FirstOrDefault(line => line.Contains("script stopped", StringComparison.Ordinal)) is { } stop) throw new InvalidOperationException(stop);
            Require(quests.UnknownNatives.Count == 0, "Unknown natives: " + string.Join(", ", quests.UnknownNatives));
        }

        Task Frames(int count) => AnnaQuestCheck.Pass(view, count);
    }

    // Kapella opens the people list. Other replies can open the map or a trade.
    internal static void CloseWindows(PlayerSession session, string npc)
    {
        if (session.People.Visible)
        {
            GD.Print($"quest_people after={npc}");
            session.TogglePeople();
        }
        if (session.Items.Visible) session.ToggleInventory();
        if (session.Journal?.Visible == true) session.ToggleJournal(Key.Escape);
        Require(!session.HasOpenWindow, $"A window stayed open after {npc}.");
    }
}
#endif
