#if IMPORTED_SCENE
using Godot;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Runtime;
using static OpenPathologic.Godot.CheckTools;

namespace OpenPathologic.Godot;

// ENG-82: d1q02 played through with the real talks, from the day's first visits to its end: Julia sends the player to Anna, Anna asks
// for help, the salesman and the hunchback wait in Laska's lodge and Anna pays. Laska is
// away from Anna's question until the day ends (the quest's hour 24): the lodge stays with the two men until then.
// A save made before Anna's question is loaded for the other answer, which Viktor closes.
internal static class AnnaQuestCheck
{
    private const string Lodge = "storojka_danko.isc", AnnaScene = "cot_anna_danko.isc", Quest = "d1q02";
    private static readonly string Path = ProjectSettings.GlobalizePath("user://checks/d1q02-check.json");
    private static bool _refuses;

    /// <summary>Returns true after asking for the load: the scene starts again and calls this once more.</summary>
    internal static async Task<bool> Run(RoomView view, RoomScriptServices services, PlayerSession session)
    {
        WorldStart world = services.World!;
        QuestWorld quests = world.Quests!;
        RoomDialogue panel = view.DialogueUi!;
        if (_refuses)
        {
            File.Delete(Path);
            Require(view.WasLoaded, "The load was not applied.");
            for (int i = 0; i < 600 && services.Objects!.Scene != AnnaScene; i++) await Frames(1);
            await Frames(30);
            RequireStage(1);
            await Talk("Anna", AnnaScene, 5451);
            RequireStage(3);
            await CheckLodge("refused", hasLaska: false);
            await Talk("Viktor", "cot_viktor_danko.isc");
            RequireStage(-1);
            await CheckLodge("closed by Viktor", hasLaska: false);
            await EndDay();
            RequireStage(-1);
            await MeetLaska();
            CheckScripts();
            GD.Print("d1q02 check passed.");
            return false;
        }

        // The skipped film of the courtyard, as the other day 1 checks do; everything after it is said in talks.
        quests.Send("quest_d1_01", "cutscene_end");
        await Frames(60);
        await CheckLodge("before", hasLaska: true);
        await Talk("Eva", "cot_eva_danko.isc");
        await Talk("Georg", "cot_georg_danko.isc");
        await Talk("Maria", "cot_maria_danko.isc");
        await Talk("Viktor", "cot_viktor_danko.isc");
        await Talk("Alexandr", "cot_alexandr_danko.isc");
        await Talk("Anna", AnnaScene);
        Require(world.Variables.GetValueOrDefault(Quest) is null or 0, "d1q02 started before Julia spoke of it.");
        await Talk("Julia", "cot_julia_danko.isc", 33076, 33007);
        RequireStage(1);
        await CheckLodge("asked", hasLaska: false);
        await Enter(AnnaScene);
        Require(quests.Find("cot_anna_corpse") is { IsRemoved: false, Scene: AnnaScene }, "The corpse is not at Anna's.");
        // Some talks open the map for the player.
        if (session.Journal is { Visible: true }) session.ToggleJournal(Key.M);
        Require(view.QuickSave(Path) == "Game saved.", "The game was not saved.");

        await Talk("Anna", AnnaScene);
        RequireStage(2);
        await CheckLodge("accepted", hasLaska: false, "pers_gorbun", "pers_salesman");
        session.State.Money += 2000;
        int money = session.State.Money;
        await TalkTo("pers_salesman");
        await TalkTo("pers_gorbun");
        RequireStage(1000);
        Require(session.State.Money < money, "The hunchback was not paid.");
        GD.Print($"d1q02_paid money={money}->{session.State.Money}");
        money = session.State.Money;
        await Talk("Anna", AnnaScene);
        Require(session.State.Money > money && session.Inventory.Count("beads") > 0, "Anna gave no reward.");
        GD.Print($"d1q02_reward money={money}->{session.State.Money} beads={session.Inventory.Count("beads")}");
        await CheckLodge("ended", hasLaska: false, "pers_gorbun", "pers_salesman");
        await EndDay();
        RequireStage(1000);
        await MeetLaska();
        CheckScripts();
        _refuses = true;
        Require(view.QuickLoad(Path) == "Loading.", "The load did not start.");
        return true;

        void RequireStage(int stage)
        {
            object? now = world.Variables.GetValueOrDefault(Quest);
            GD.Print($"d1q02_stage value={now}");
            Require(Equals(now, stage), $"d1q02 is {now}, not {stage}.");
        }

        async Task EndDay()
        {
            // Not played here: with the day's main quest undone the game would end at midnight.
            world.Call("SetVariable", ["d1q01", 1000]);
            quests.Host.Advance(TimeSpan.FromHours(24.1) - quests.Host.Clock.Elapsed);
            // Out to the town, where those told to go away do, with no frame in between: the figures of the room would play the
            // hours skipped one by one.
            await view.EnterTown();
            await Frames(5);
            Require(quests.Find("quest_d1_02") is null or { IsRemoved: true }, "The quest outlives its day.");
            await CheckLodge("next day", hasLaska: true);
        }

        async Task CheckLodge(string when, bool hasLaska, params string[] others)
        {
            await Enter(Lodge);
            string[] there = [.. quests.Actors.Where(actor => !actor.IsRemoved && actor.Kind != QuestActorKind.Scene &&
                actor.Scene.Equals(Lodge, StringComparison.OrdinalIgnoreCase)).Select(actor => actor.Name).Order(StringComparer.Ordinal)];
            GD.Print($"d1q02_lodge when=\"{when}\" people={string.Join(',', there)}");
            Require(there.SequenceEqual(hasLaska ? [.. others, "NPC_Laska"] : others, StringComparer.Ordinal), $"The lodge has {string.Join(',', there)} ({when}).");
            foreach (QuestActor actor in quests.Actors.Where(actor => there.Contains(actor.Name) && !actor.IsRemoved && actor.Scene == Lodge))
                Require(Shown().Nodes.ContainsKey(actor.Handle), $"{actor.Name} is not drawn ({when}).");
        }

        async Task MeetLaska()
        {
            await Talk("Laska", Lodge);
            Require(WorldStart.Truth(world.Variables.GetValueOrDefault("mt_laska")), "Laska did not leave her mark.");
        }

        // A person of the quests, reached on foot.
        async Task TalkTo(string name)
        {
            QuestActor actor = quests.Actors.Single(each => each.Name == name && !each.IsRemoved);
            await ShopsCheck.Approach(view, actor);
            Require(Shown().TryUse(panel) == actor.Handle && panel.Visible, $"{name} does not talk.");
            await Finish(name, quests.Dialogue, []);
        }

        async Task Talk(string npc, string scene, params int[] replies)
        {
            if (services.Objects!.Scene != scene) await Enter(scene);
            await TalkInRoom(view, services, npc, replies);
        }

        Task Finish(string name, Dialogue dialogue, int[] replies) => EndTalk(view, name, dialogue, replies);

        QuestActors Shown() => view.Active.GetChildren().OfType<QuestActors>().Single();

        void CheckScripts()
        {
            if (quests.Requests.FirstOrDefault(line => line.Contains("script stopped", StringComparison.Ordinal)) is { } stop) throw new InvalidOperationException(stop);
            Require(quests.UnknownNatives.Count == 0, "Unknown natives: " + string.Join(", ", quests.UnknownNatives));
        }

        Task Frames(int count) => Pass(view, count);

        async Task Enter(string scene)
        {
            ScenePoint point = world.GetLocator(scene, "pt_door1") ?? throw new InvalidOperationException($"No arrival point in {scene}.");
            await view.Enter(new PlayerPlacement(scene, point.Position, point.Direction));
            await Frames(5);
        }
    }

    /// <summary>Uses a person of the room with the ray from around them and ends the talk. The replies are the ids to choose where
    /// they are offered; everything else takes the first one.</summary>
    internal static async Task TalkInRoom(RoomView view, RoomScriptServices services, string npc, params int[] replies)
    {
        string name = "NPC_" + npc;
        RoomDialogue panel = view.DialogueUi!;
        Camera3D camera = view.GetViewport().GetCamera3D();
        if (view.Active.GetChildren().OfType<RoomTriggerAreas>().SingleOrDefault() is { } areas)
        {
            RoomPlayer player = view.GetChildren().OfType<RoomPlayer>().Single();
            foreach ((_, _, TriggerArea area) in areas.Areas)
            {
                player.GlobalPosition = RoomGeometry.PositionMeters(area.Center) with { Y = player.GlobalPosition.Y };
                areas.Update();
            }
        }
        // Eva's hangs from her figure, the others' from the room.
        Area3D body = view.Active.FindChildren("*", nameof(Area3D), owned: false).OfType<Area3D>().SingleOrDefault(node => node.HasMeta(RoomBuilder.ActorMeta) &&
            node.GetMeta(RoomBuilder.ActorMeta).AsString().Equals(name, StringComparison.OrdinalIgnoreCase)) ??
            throw new InvalidOperationException($"{name} is not in {services.Objects!.Scene}.");
        Vector3 chest = body.GlobalPosition + Vector3.Up * 0.5f;
        Transform3D saved = camera.GlobalTransform;
        bool used = false;
        for (int step = 0; step < 8 && !used; step++)
        {
            camera.GlobalPosition = chest + Vector3.Back.Rotated(Vector3.Up, step * Mathf.Pi / 4) * 1.1f;
            camera.LookAt(chest);
            used = services.TryUse(camera);
        }
        camera.GlobalTransform = saved;
        panel.Refresh();
        await Pass(view, 1);
        Require(used && panel.Visible, $"{name} does not talk.");
        await EndTalk(view, npc, services.Objects!.Dialogue, replies);
    }

    private static async Task EndTalk(RoomView view, string name, Dialogue dialogue, int[] replies)
    {
        RoomDialogue panel = view.DialogueUi!;
        int first = dialogue.MessageId, turns = 0, chosen = 0;
        for (; panel.Visible && turns < 100; turns++)
        {
            int wanted = dialogue.Replies.ToList().FindIndex(reply => replies.Contains(reply.ReplyId));
            chosen += wanted < 0 ? 0 : 1;
            panel.SelectReply(Key.Key1 + Math.Max(wanted, 0));
        }
        GD.Print($"quest_talk name={name} first_id={first} openings={dialogue.Openings} turns={turns}");
        Require(!panel.Visible && dialogue.HasEnded, $"{name} does not end the talk.");
        Require(chosen == replies.Length, $"{name} offered {chosen} of the {replies.Length} replies to choose.");
        await Pass(view, 5);
    }

    /// <summary>Lets frames of a sixtieth of a second pass.</summary>
    internal static async Task Pass(RoomView view, int count)
    {
        for (int i = 0; i < count; i++)
        {
            view.AdvanceFrame(1.0 / 60);
            await view.ToSignal(view.GetTree(), SceneTree.SignalName.PhysicsFrame);
        }
    }
}
#endif
