#if IMPORTED_SCENE
using Godot;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Runtime;
using static OpenPathologic.Godot.CheckTools;

namespace OpenPathologic.Godot;

// ENG-74: the 18 shops on day 1, one each hour from 6:00 to 23:00. Each is entered through its street door, its keeper is reached on
// foot and used with the ray, and something is bought and sold at the day's price. The goods must be the same after leaving, and after
// a load made inside a shop, which starts the scene again there; the next day brings new ones.
internal static class ShopsCheck
{
    private const int ShopCount = 18;
    private static readonly string Path = ProjectSettings.GlobalizePath("user://checks/shops-check.json");
    private static readonly Dictionary<string, string> Goods = [];
    private static readonly Dictionary<string, string> Kinds = [];
    private static string _savedIn = "";

    /// <summary>Returns true after asking for the load: the scene starts again and calls this once more.</summary>
    internal static async Task<bool> Run(RoomView view, RoomScriptServices services, PlayerSession session)
    {
        QuestWorld quests = services.World!.Quests!;
        QuestTrade trade = quests.Trade;
        GameClock clock = services.Host.Clock;
        Camera3D camera = view.GetViewport().GetCamera3D();
        if (Goods.Count > 0)
        {
            File.Delete(Path);
            Require(view.WasLoaded, "The load was not applied.");
            foreach ((string scene, string goods) in Goods)
                Require(Describe(Keeper(scene).TradeStock) == goods, $"{scene} lost its goods in the load.");
            for (int i = 0; i < 600 && services.Objects!.Scene != _savedIn; i++) await Frames(1);
            Require(services.Objects!.Scene == _savedIn, $"The load did not bring the player back to {_savedIn}.");
            await Frames(30);
            await OpenTrade(_savedIn);
            Require(Describe(trade.Goods) == Goods[_savedIn], $"{_savedIn} offers other goods to the player who saved inside: {Describe(trade.Goods)}.");
            ItemAmount first = trade.Goods[0];
            int price = trade.PriceOf(first.Name, true)!.Value, had = session.Inventory.Count(first.Name);
            session.State.Money = Math.Max(session.State.Money, price * 2);
            Require(trade.Exchange(new Dictionary<string, int> { [first.Name] = 1 }, new Dictionary<string, int>()) && session.Inventory.Count(first.Name) == had + 1,
                $"{_savedIn} does not sell after the load.");
            Goods[_savedIn] = Describe(trade.Goods);
            GD.Print($"shop_loaded_inside scene={_savedIn} item={first.Name} goods={Goods[_savedIn]}");
            await Leave();
            string[] two = [.. Kinds.GroupBy(kind => kind.Value).Select(kind => kind.First().Key).Take(2)];
            foreach (string scene in two)
            {
                await Enter(scene);
                await OpenTrade(scene);
                Require(Describe(trade.Goods) == Goods[scene], $"{scene} offers other goods after the load: {Describe(trade.Goods)}.");
                await Leave();
            }
            // Without the main quest of the day the game would end at midnight.
            services.World.SetVariable("d1q01", 1000);
            services.Advance(TimeSpan.FromHours(30) - clock.Elapsed);
            await Enter(two[0]);
            await OpenTrade(two[0]);
            Require(clock.Day == 2 && Describe(trade.Goods) != Goods[two[0]], "The next day did not bring new goods.");
            GD.Print($"shop_next_day scene={two[0]} goods={Describe(trade.Goods)}");
            await Leave();
            CheckScripts();
            GD.Print("Shops check passed.");
            return false;
        }

        await view.EnterTown();
        string[] shops = [.. services.Town!.Room.Objects.Select(door => door.Name)
            .Where(name => name.Contains("_shop_", StringComparison.Ordinal) && name.EndsWith("@door1", StringComparison.Ordinal)).Order(StringComparer.Ordinal)];
        Require(shops.Length == ShopCount, $"Expected {ShopCount} shop doors, not {shops.Length}.");
        Inventory inventory = session.Inventory;
        var bought = new HashSet<string>();
        for (int i = 0; i < shops.Length; i++)
        {
            services.Advance(TimeSpan.FromHours(6 + i) - clock.Elapsed);
            string scene = await EnterByDoor(shops[i]);
            float metres = await OpenTrade(scene);
            string kind = string.Join('+', SceneKinds(scene));
            Kinds[scene] = kind;
            string all = Describe(trade.Goods);
            if (trade.Goods.Count > 0)
            {
                ItemAmount item = trade.Goods.MinBy(goods => inventory.Prices!.OnDay(goods.Name, clock.Day) ?? int.MaxValue)!;
                int plain = inventory.Prices!.OnDay(item.Name, clock.Day) ?? throw new InvalidOperationException($"{item.Name} has no price.");
                int buys = trade.PriceOf(item.Name, true)!.Value, sells = trade.PriceOf(item.Name, false)!.Value;
                Require(trade.Terms.BarterProfile == null && buys == plain * 110 / 100 && sells == plain * 90 / 100,
                    $"{scene} asks {buys} and pays {sells} for a price of {plain}.");
                session.State.Money = Math.Max(session.State.Money, buys * 2);
                int money = trade.Purse, owned = inventory.Count(item.Name);
                var one = new Dictionary<string, int> { [item.Name] = 1 };
                var none = new Dictionary<string, int>();
                Require(trade.Exchange(one, none) && trade.Purse == money - buys && inventory.Count(item.Name) == owned + 1, $"{scene} did not sell.");
                Require(trade.Exchange(none, one) && trade.Purse == money - buys + sells && inventory.Count(item.Name) == owned, $"{scene} did not buy.");
                // One unit stays with the player, so the goods to find again are not the ones the shop rolled.
                Require(trade.Exchange(one, none), $"{scene} did not sell twice.");
                bought.Add(kind);
                GD.Print($"shop_trade scene={scene} item={item.Name} price={plain} buys={buys} sells={sells}");
            }
            Goods[scene] = Describe(trade.Goods);
            GD.Print($"shop scene={scene} time={clock.TimeOfDay:HH:mm} kind={kind} walked_m={metres:0.0} rolled={all}");
            await Leave();
        }
        Require(bought.Count >= 2, "Nothing was traded in two kinds of shop.");
        Require(Goods.Values.Distinct().Count() > ShopCount / 2, "The shops share their goods.");

        string again = Kinds.First(kind => kind.Value == "food").Key;
        await Enter(again);
        await OpenTrade(again);
        Require(Describe(trade.Goods) == Goods[again], "The goods changed within the day.");
        await Leave();

        // A reputation below the shop's own: the keeper talks and does not trade.
        double reputation = session.State.Reputation;
        session.State.Reputation = 0.1;
        await Enter(again);
        await Approach(view, Keeper(again));
        Require(Shown().TryUse(view.DialogueUi!) == Keeper(again).Handle, "The keeper did not answer.");
        await Frames(60);
        Require(!trade.IsOpen && !session.Items.IsTrading, "The keeper trades with a player of bad reputation.");
        GD.Print($"shop_refusal scene={again} dialogue={quests.Dialogue.IsOpen}");
        Require(quests.Dialogue.IsOpen, "The keeper refused without a word.");
        for (int turn = 0; view.DialogueUi!.Visible && turn < 20; turn++) view.DialogueUi.SelectReply(Key.Key1);
        session.State.Reputation = reputation;
        await Frames(10);

        _savedIn = again;
        CheckScripts();
        Require(view.QuickSave(Path) == "Game saved.", "The game was not saved.");
        Require(view.QuickLoad(Path) == "Loading.", "The load did not start.");
        return true;

        QuestActor Keeper(string scene) => quests.Actors.Single(actor => actor.IsSalesman && actor.Scene.Equals(scene, StringComparison.OrdinalIgnoreCase));

        IEnumerable<string> SceneKinds(string scene) =>
            quests.PropertiesOf!(Keeper(scene).Extras!).Where(p => p.Key is "clothes" or "medcine" or "food" or "weapon" or "other" && p.Value is not 0)
                .Select(p => p.Key).Order();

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

        async Task<string> EnterByDoor(string door)
        {
            await view.EnterTown();
            Transform3D marker = RoomGeometry.CameraTransform(WorldStart.FindLocator(quests.OutdoorPoints, "pt_" + door)!)!.Value;
            RoomPlayer player = view.TownPlayer!;
            player.Position = marker.Origin;
            player.Rotation = Vector3.Up * (marker.Basis.GetEuler().Y + Mathf.Pi);
            camera.Rotation = Vector3.Zero;
            await view.ToSignal(view.GetTree(), SceneTree.SignalName.PhysicsFrame);
            Task? before = view.PendingChange;
            Require(services.TryUse(camera) && view.PendingChange != null && view.PendingChange != before, $"{door} is closed at {clock.TimeOfDay:HH:mm}.");
            await view.PendingChange!;
            return services.Objects!.Scene;
        }

        async Task Enter(string scene)
        {
            ScenePoint point = services.World!.GetLocator(scene, "pt_door1") ?? throw new InvalidOperationException($"No arrival point in {scene}.");
            await view.Enter(new PlayerPlacement(scene, point.Position, point.Direction));
        }

        async Task<float> OpenTrade(string scene)
        {
            float metres = await Approach(view, Keeper(scene));
            Require(Shown().TryUse(view.DialogueUi!) == Keeper(scene).Handle, $"The keeper of {scene} cannot be used.");
            for (int i = 0; i < 600 && !session.Items.IsTrading; i++) await Frames(1);
            Require(session.Items.IsTrading && trade.IsOpen && trade.Actor == Keeper(scene), $"{scene} did not open the trade window.");
            await Frames(60);
            Require(session.Deal.OffDegrees < 2, $"The keeper of {scene} is {session.Deal.OffDegrees} degrees from the player.");
            return metres;
        }

        async Task Leave()
        {
            session.ToggleInventory();
            await Frames(10);
            Require(!trade.IsOpen && !session.Items.Visible, "The trade did not end.");
        }

        QuestActors Shown() => view.Active.GetChildren().OfType<QuestActors>().Single();
    }

    // Floods the floor from the arrival point with the player's own body, up to the first spot whose ray meets the keeper.
    internal static async Task<float> Approach(RoomView view, QuestActor keeper, float aimHeight = 1.35f)
    {
        const float step = 0.25f;
        for (int i = 0; i < 3; i++)
        {
            view.AdvanceFrame(1.0 / 60);
            await view.ToSignal(view.GetTree(), SceneTree.SignalName.PhysicsFrame);
        }
        Camera3D camera = view.GetViewport().GetCamera3D();
        QuestActors shown = view.Active.GetChildren().OfType<QuestActors>().Single();
        RoomPlayer player = view.GetChildren().OfType<RoomPlayer>().Single();
        Vector3 start = player.GlobalPosition;
        Vector3 chest = RoomGeometry.PositionMeters(keeper.Position!.Value) + Vector3.Up * aimHeight;
        var open = new Queue<(Vector2I Cell, float Metres)>([(Vector2I.Zero, 0)]);
        var seen = new HashSet<Vector2I> { Vector2I.Zero };
        while (open.TryDequeue(out var next))
        {
            Vector3 feet = start + new Vector3(next.Cell.X, 0, next.Cell.Y) * step;
            player.GlobalPosition = feet;
            if (new Vector2(chest.X - feet.X, chest.Z - feet.Z).Length() < 1.6f)
            {
                camera.LookAt(chest);
                if (shown.Aimed() == keeper.Handle) return next.Metres;
            }
            foreach (Vector2I way in new[] { Vector2I.Up, Vector2I.Down, Vector2I.Left, Vector2I.Right })
                if (seen.Count < 20_000 && !seen.Contains(next.Cell + way) &&
                    !player.TestMove(new Transform3D(player.GlobalBasis, feet + Vector3.Up * 0.05f), new Vector3(way.X, 0, way.Y) * step))
                {
                    seen.Add(next.Cell + way);
                    open.Enqueue((next.Cell + way, next.Metres + step));
                }
        }
        throw new InvalidOperationException($"{keeper.Name} of {keeper.Scene} cannot be reached (cells={seen.Count}, start={start}, keeper={chest}).");
    }

    private static string Describe(IReadOnlyList<ItemAmount> goods) => goods.Count == 0 ? "none" : string.Join(',', goods.Select(item => $"{item.Name}:{item.Count}"));
}
#endif
