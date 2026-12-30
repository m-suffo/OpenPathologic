#if IMPORTED_SCENE
using Godot;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Runtime;
using static OpenPathologic.Godot.CheckTools;

namespace OpenPathologic.Godot;

// ENG-77: the people that the scripts of four interiors place on day 1. Andrei, the dancer, the barman and five customers in the tavern,
// Laska, Spi4ka and the rats under MladVlad's house. A second visit and a load must bring the same people once, and the barman's goods.
internal static class TavernCheck
{
    private const string Tavern = "shouse1_kabak_danko.isc";
    private const string Lodge = "storojka_danko.isc";
    private const string Nest = "house_spi4ka_danko.isc";
    private const string Maze = "house_vlad_danko.isc";
    private static readonly string Path = ProjectSettings.GlobalizePath("user://checks/tavern-check.json");
    private static readonly string[] Staff = ["pers_dohodyaga", "pers_nudegirl_dance", "ps_kabak_alkash1", "ps_kabak_alkash2", "ps_kabak_unosha1", "ps_kabak_woman1", "ps_kabak_worker1"];
    private static string? _goods;

    /// <summary>Returns true after asking for the load: the scene starts again and calls this once more.</summary>
    internal static async Task<bool> Run(RoomView view, RoomScriptServices services, PlayerSession session)
    {
        QuestWorld quests = services.World!.Quests!;
        QuestTrade trade = quests.Trade;
        Camera3D camera = view.GetViewport().GetCamera3D();
        if (_goods != null)
        {
            File.Delete(Path);
            Require(view.WasLoaded, "The load was not applied.");
            for (int i = 0; i < 600 && services.Objects!.Scene != Tavern; i++) await Frames(1);
            Require(services.Objects!.Scene == Tavern, "The load did not bring the player back to the tavern.");
            await Frames(30);
            await CheckTavern("loaded");
            await OpenTrade();
            Require(Describe(trade.Goods) == _goods, $"The barman offers other goods after the load: {Describe(trade.Goods)}.");
            Buy();
            await CloseTrade();
            await Talk("NPC_Andrei", "mt_andrei", isFirst: false);
            CheckScripts();
            GD.Print("Tavern check passed.");
            return false;
        }

        await EnterByDoor(Tavern);
        await CheckTavern("first");
        await Talk("NPC_Andrei", "mt_andrei", isFirst: true);
        await Talk("NPC_Andrei", "mt_andrei", isFirst: false);
        await OpenTrade();
        GD.Print($"tavern_goods {Describe(trade.Goods)}");
        Buy();
        string left = Describe(trade.Goods);
        await CloseTrade();

        await EnterByDoor(Lodge);
        Require(Placed(Lodge).SequenceEqual(["NPC_Laska"]), $"The lodge has {string.Join(',', Placed(Lodge))}.");
        await Talk("NPC_Laska", "mt_laska", isFirst: true);
        await Talk("NPC_Laska", "mt_laska", isFirst: false);
        await EnterByDoor(Nest);
        Require(Placed(Nest).SequenceEqual(["NPC_Spi4ka"]), $"Spi4ka's house has {string.Join(',', Placed(Nest))}.");
        await Talk("NPC_Spi4ka", "mt_spi4ka", isFirst: true);
        await Talk("NPC_Spi4ka", "mt_spi4ka", isFirst: false);

        // The quest of Anna's request sends Laska away while it lasts.
        services.World.Call("AddBlankActor", [null, WorldStart.OutdoorScene, "quest_d1_02", "quest_d1_02.bin"]);
        await Frames(10);
        await Enter(Lodge);
        Require(!Placed(Lodge).Contains("NPC_Laska"), "Laska stays during d1q02.");
        quests.SendScene(Lodge, "laska");
        await Enter(Nest);
        await Enter(Lodge);
        Require(Placed(Lodge).Contains("NPC_Laska"), "Laska did not come back.");

        await Enter(Maze);
        QuestActor[] rats = [.. quests.Actors.Where(actor => actor.IsHouseRat && !actor.IsRemoved)];
        Require(rats.Length == 5, $"There are {rats.Length} rats, not 5.");
        var from = rats.ToDictionary(rat => rat.Handle, rat => rat.Position!.Value);
        var reached = rats.ToDictionary(rat => rat.Handle, _ => 0f);
        for (int i = 0; i < 1800; i++)
        {
            await Frames(1);
            foreach (QuestActor rat in rats)
                reached[rat.Handle] = Math.Max(reached[rat.Handle], (rat.Position!.Value - from[rat.Handle]).Length() / RoomGeometry.UnitsPerMeter);
        }
        foreach (QuestActor rat in rats)
        {
            GD.Print($"rat handle={rat.Handle} position={rat.Position} reached_m={reached[rat.Handle]:0.0}");
            Require(Shown().Nodes.ContainsKey(rat.Handle), "A rat is not drawn.");
        }
        Require(reached.Values.Count(metres => metres > 1) >= 4, "The rats stand still.");

        int before = quests.Actors.Count;
        await Enter(Tavern);
        await CheckTavern("second");
        await OpenTrade();
        Require(Describe(trade.Goods) == left, $"The goods changed from {left} to {Describe(trade.Goods)}.");
        await CloseTrade();
        await Enter(Maze);
        Require(quests.Actors.Count == before, $"The visits leave actors behind: {before}, then {quests.Actors.Count}.");
        await Enter(Tavern);
        CheckScripts();
        _goods = left;
        Require(view.QuickSave(Path) == "Game saved.", "The game was not saved.");
        Require(view.QuickLoad(Path) == "Loading.", "The load did not start.");
        return true;

        QuestActors Shown() => view.Active.GetChildren().OfType<QuestActors>().Single();

        string[] Placed(string scene) => [.. quests.Actors.Where(actor => !actor.IsRemoved && actor.Kind != QuestActorKind.Scene &&
            actor.Scene.Equals(scene, StringComparison.OrdinalIgnoreCase)).Select(actor => actor.Name).Order(StringComparer.Ordinal)];

        void CheckScripts()
        {
            if (quests.Requests.FirstOrDefault(line => line.Contains("script stopped", StringComparison.Ordinal)) is { } stop) throw new InvalidOperationException(stop);
            Require(quests.UnknownNatives.Count == 0, "Unknown natives: " + string.Join(", ", quests.UnknownNatives));
        }

        async Task Frames(int count)
        {
            for (int i = 0; i < count; i++)
            {
                view.AdvanceFrame(1.0 / 60);
                await view.ToSignal(view.GetTree(), SceneTree.SignalName.PhysicsFrame);
            }
        }

        // The street door is open on day 1 and leads there.
        async Task EnterByDoor(string scene)
        {
            await view.EnterTown();
            string door = scene.Replace("_danko.isc", "@door1", StringComparison.Ordinal);
            Transform3D marker = RoomGeometry.CameraTransform(WorldStart.FindLocator(quests.OutdoorPoints, "pt_" + door)!)!.Value;
            RoomPlayer player = view.TownPlayer!;
            player.Position = marker.Origin;
            player.Rotation = Vector3.Up * (marker.Basis.GetEuler().Y + Mathf.Pi);
            camera.Rotation = Vector3.Zero;
            await view.ToSignal(view.GetTree(), SceneTree.SignalName.PhysicsFrame);
            Task? before = view.PendingChange;
            Require(services.TryUse(camera) && view.PendingChange != null && view.PendingChange != before, $"{door} is closed.");
            await view.PendingChange!;
            Require(services.Objects!.Scene == scene, $"{door} leads to {services.Objects.Scene}.");
            await Frames(5);
        }

        async Task Enter(string scene)
        {
            ScenePoint point = services.World!.GetLocator(scene, "pt_door1") ?? throw new InvalidOperationException($"No arrival point in {scene}.");
            await view.Enter(new PlayerPlacement(scene, point.Position, point.Direction));
            await Frames(5);
        }

        async Task CheckTavern(string visit)
        {
            string[] expected = [.. Staff.Append("NPC_Andrei").Order(StringComparer.Ordinal)];
            Require(Placed(Tavern).SequenceEqual(expected), $"The tavern has {string.Join(',', Placed(Tavern))}.");
            QuestActor[] people = [.. quests.Actors.Where(actor => !actor.IsRemoved && expected.Contains(actor.Name))];
            var moved = people.ToDictionary(person => person.Name, _ => 0);
            var last = new Dictionary<string, double>();
            for (int i = 0; i < 900; i++)
            {
                await Frames(1);
                foreach (QuestActor person in people)
                {
                    Node3D figure = Shown().Nodes.GetValueOrDefault(person.Handle) ?? throw new InvalidOperationException($"{person.Name} is not drawn.");
                    if (CharacterAnimation.Player(figure) is not { } player || !player.IsPlaying()) continue;
                    if (last.GetValueOrDefault(person.Name, -1) != player.CurrentAnimationPosition) moved[person.Name]++;
                    last[person.Name] = player.CurrentAnimationPosition;
                }
            }
            foreach (QuestActor person in people)
                GD.Print($"tavern visit={visit} name={person.Name} position_m={Shown().Nodes[person.Handle].GlobalPosition} moving_frames={moved[person.Name]}");
            Require(moved.Values.All(frames => frames > 700), "Somebody in the tavern stands still.");
        }

        async Task Talk(string name, string mark, bool isFirst)
        {
            object? met = services.World!.Variables.GetValueOrDefault(mark);
            Require(isFirst == met is null or 0 or false, $"{mark} is {met}.");
            QuestActor person = quests.Actors.Single(actor => actor.Name == name && !actor.IsRemoved);
            Vector3 chest = Shown().Nodes[person.Handle].GlobalPosition + Vector3.Up * 1.2f;
            Transform3D saved = camera.GlobalTransform;
            bool used = false;
            for (int step = 0; step < 8 && !used; step++)
            {
                camera.GlobalPosition = chest + Vector3.Back.Rotated(Vector3.Up, step * Mathf.Pi / 4) * 1.1f;
                camera.LookAt(chest);
                used = services.TryUse(camera);
            }
            camera.GlobalTransform = saved;
            RoomDialogue panel = view.DialogueUi!;
            panel.Refresh();
            await Frames(1);
            Require(used && panel.Visible && services.Objects!.Dialogue.IsOpen, $"{name} did not open a dialogue.");
            int first = services.Objects!.Dialogue.MessageId, turns = 0;
            bool portrait = panel.HasPortrait;
            for (; panel.Visible && turns < 100; turns++) panel.SelectReply(Key.Key1);
            Require(!panel.Visible, $"{name} does not end the talk.");
            met = services.World.Variables.GetValueOrDefault(mark);
            GD.Print($"tavern_talk name={name} first_meeting={isFirst} first_id={first} portrait={portrait} turns={turns} {mark}={met}");
            Require(met is not (null or 0 or false), $"{name} did not leave its mark {mark}.");
            await Frames(5);
        }

        async Task OpenTrade()
        {
            QuestActor barman = quests.Actors.Single(actor => actor.IsSalesman && !actor.IsRemoved && actor.Scene.Equals(Tavern, StringComparison.OrdinalIgnoreCase));
            float metres = await ShopsCheck.Approach(view, barman);
            Require(Shown().TryUse(view.DialogueUi!) == barman.Handle, "The barman cannot be used.");
            GD.Print($"tavern_barman walked_m={metres:0.0}");
            for (int i = 0; i < 600 && !session.Items.IsTrading; i++) await Frames(1);
            Require(session.Items.IsTrading && trade.IsOpen && trade.Actor == barman, "The barman did not open the trade window.");
        }

        void Buy()
        {
            Require(trade.Goods.Count > 0, "The barman has nothing to sell.");
            string item = trade.Goods[0].Name;
            int buys = trade.PriceOf(item, true)!.Value;
            session.State.Money = Math.Max(session.State.Money, buys * 2);
            int money = trade.Purse, owned = session.Inventory.Count(item);
            Require(trade.Exchange(new Dictionary<string, int> { [item] = 1 }, new Dictionary<string, int>()) && trade.Purse == money - buys &&
                session.Inventory.Count(item) == owned + 1, "The barman did not sell.");
        }

        async Task CloseTrade()
        {
            session.ToggleInventory();
            await Frames(10);
            Require(!trade.IsOpen && !session.Items.Visible, "The trade did not end.");
        }
    }

    private static string Describe(IReadOnlyList<ItemAmount> goods) => string.Join(',', goods.Select(item => $"{item.Name}:{item.Count}"));
}
#endif
