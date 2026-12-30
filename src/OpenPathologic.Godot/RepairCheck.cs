#if IMPORTED_SCENE
using Godot;
using OpenPathologic.Runtime;
using static OpenPathologic.Godot.CheckTools;

namespace OpenPathologic.Godot;

/// <summary>ENG-52 (<c>repair-check</c>): a worker of the street repairs the player's worn weapons and a woman the worn clothes, from
/// the use ray to the imported routine that works out the costs and takes the money.</summary>
internal static class RepairCheck
{
    internal static async Task Run(RoomView view, RoomScriptServices services, PlayerSession session, RoomDialogue panel)
    {
        QuestWorld quests = services.World!.Quests!;
        RoomPlayer player = await view.EnterTown();
        Inventory inventory = session.Inventory;
        PlayerGear gear = session.Gear;
        RepairWindow window = session.Repair;
        if (inventory.Count("Scalpel") == 0) inventory.Add("Scalpel", 1);
        foreach (string weapon in new[] { "Knife", "rifle", "revolver", "samopal" })
        {
            Require(inventory.Count(weapon) > 0 || inventory.Add(weapon, 1), $"Could not give {weapon}.");
            gear.Wear(weapon, 20);
        }
        // The Bachelor starts with a worn scalpel (his Extras).
        int worn = session.State.ScalpelDurability, scalpelCost = (int)(600 * (1 + worn / 50f) * (100 - worn) / 300);
        Require(worn < 100, "The scalpel must start worn.");
        Require(inventory.Count("cloak_repel") > 0 || inventory.Add("cloak_repel", 1), "Could not give the cloak.");
        if (!gear.IsEquipped("cloak_repel")) gear.ToggleEquipped(inventory, "cloak_repel");
        int armor = gear.Armor.Physical;
        gear.HitClothes(inventory.Catalog, session.State, 0.4);
        int clothes = gear.Condition("cloak_repel");
        Require(clothes < 100 && gear.Armor.Physical < armor, "A blow must wear the cloak.");
        Pay(700);

        // The tooltips say the condition of what wears, and of nothing else.
        session.ToggleInventory();
        string[] tips = [.. session.Items.FindChildren("*", nameof(TextureRect), owned: false).Cast<TextureRect>().Select(icon => icon.TooltipText)];
        session.ToggleInventory();
        Require(new[] { $" {worn}%", " 80%", $" {clothes}%" }.All(end => tips.Any(tip => tip.Contains(end, StringComparison.Ordinal))),
            "The tooltips lack the condition: " + string.Join(" | ", tips.Where(tip => tip.Length > 0)));
        Require(!session.Items.Tip(inventory.Catalog.Find("bread")!).Contains('%') &&
            session.Items.Tip(inventory.Catalog.Find("Knife")!, false).EndsWith(" 100%", StringComparison.Ordinal), "Only what wears has a condition.");
        GD.Print($"repair_tip {System.Text.Json.JsonSerializer.Serialize(session.Items.Tip(inventory.Catalog.Find("Knife")!))}");

        // Day 1: price * (1 + condition / 50) * (100 - condition) / 300, with the base price.
        await Ask("pers_worker", "worker.xml");
        Require(quests.Repair.Offers.Count == 5 && quests.Repair.Offers.Contains(("Scalpel", scalpelCost)) && quests.Repair.Offers.Contains(("Knife", 52)) &&
            quests.Repair.Offers.Contains(("Samopal", 364)), "Unexpected costs: " + string.Join(", ", quests.Repair.Offers));
        // The scrollbar reaches the fifth thing, one step at a time.
        string? second = window.SlotItem(1);
        window.Scroll(1);
        Require(window.SlotItem(0) == second && window.SlotItem(3) != null, "The slots did not move by one.");
        window.Scroll(0);
        int scalpel = SlotOf("Scalpel");
        await Click(scalpel, MouseButton.Left);
        Require(quests.Repair.Total == scalpelCost && quests.Repair.MoneyLeft == 700 - scalpelCost, "A click must choose the scalpel.");
        await Click(scalpel, MouseButton.Right);
        Require(quests.Repair.Total == 0, "A right click must take it back.");
        // Leaving changes nothing.
        window.Pick(scalpel, true);
        window.Close(accept: false);
        await Frames(10);
        Require(inventory.State.Money == 700 && session.State.ScalpelDurability == worn && !session.HasOpenWindow, "Cancelling must change nothing.");

        await Ask("pers_worker", "worker.xml");
        window.Pick(SlotOf("Scalpel"), true);
        window.Close(accept: true);
        await Frames(10);
        Require(inventory.State.Money == 700 - scalpelCost && session.State.ScalpelDurability == 100 && gear.Condition("Knife") == 80,
            $"The scalpel must be new for {scalpelCost}: money {inventory.State.Money}, condition {session.State.ScalpelDurability}.");

        await Ask("pers_woman", "woman.xml");
        Require(quests.Repair.Offers is [("cloak_repel", > 0)], "The woman must offer the cloak only: " + string.Join(", ", quests.Repair.Offers));
        int cost = quests.Repair.Offers[0].Cost;
        Pay(cost);
        window.Pick(0, true);
        window.Close(accept: true);
        await Frames(10);
        Require(inventory.State.Money == 0 && gear.Condition("cloak_repel") == 100 && gear.Armor.Physical == armor, "The cloak must be new.");
        GD.Print($"repair scalpel={scalpelCost} scalpel_condition={worn} cloak={cost} cloak_condition={clothes} armor={armor}");

        void Pay(int money)
        {
            if (inventory.State.Money > 0) inventory.Remove(Inventory.MoneyName, inventory.State.Money);
            inventory.Add(Inventory.MoneyName, money);
        }

        int SlotOf(string item)
        {
            for (int slot = 0; slot < RepairWindow.Slots; slot++)
                if (window.SlotItem(slot) == item) return slot;
            throw new InvalidOperationException($"{item} is not in the window.");
        }

        async Task Click(int slot, MouseButton button)
        {
            Vector2 at = window.SlotCenter(slot);
            foreach (bool pressed in new[] { true, false })
                view.GetViewport().PushInput(new InputEventMouseButton { ButtonIndex = button, Pressed = pressed, Position = at, GlobalPosition = at }, true);
            await Frames(2);
        }

        async Task Frames(int count)
        {
            for (int frame = 0; frame < count; frame++)
            {
                view.AdvanceFrame(1.0 / 60);
                await view.ToSignal(view.GetTree(), SceneTree.SignalName.ProcessFrame);
            }
        }

        // Stands by one of these citizens, uses it and takes the reply that asks for the repair.
        async Task Ask(string model, string extras)
        {
            QuestActors shown = view.Active.GetChildren().OfType<QuestActors>().Single();
            StreetRegion district = quests.Streets!.Regions.Where(region => quests.World.Regions.ContainsKey(region.Index) && region.Spots.Count != 0)
                .OrderBy(region => RoomGeometry.PositionMeters(region.Center).DistanceTo(player.GlobalPosition)).First();
            QuestActor? citizen = null;
            for (int frame = 0; frame < 3600 && citizen == null; frame++)
            {
                if (frame % 600 == 0) quests.World.Method("SetRegionActorCount", WorldStart.OutdoorScene, [district.Index, model, extras, 6]);
                await Frames(1);
                citizen = quests.StreetActors.FirstOrDefault(actor => actor.Name == model && actor.Extras == extras && actor.CanUse && shown.Nodes.ContainsKey(actor.Handle));
            }
            if (citizen == null) throw new InvalidOperationException($"No {extras} appeared in the town.");
            Node3D body = shown.Nodes[citizen.Handle];
            Camera3D camera = view.GetViewport().GetCamera3D();
            int? used = null;
            for (int attempt = 0; attempt < 32 && used != citizen.Handle; attempt++)
            {
                Vector3 feet = body.GlobalPosition;
                player.GlobalPosition = feet + Vector3.Forward.Rotated(Vector3.Up, attempt * Mathf.Pi / 4) * 1.1f;
                camera.LookAt(feet + Vector3.Up * 1.35f);
                await view.ToSignal(view.GetTree(), SceneTree.SignalName.PhysicsFrame);
                used = shown.TryUse(panel);
            }
            Require(used == citizen.Handle && quests.Dialogue.IsOpen, $"The use ray did not reach {citizen.Name}.");
            // These replies return 100 (R5294 of the worker, R4013 of the woman).
            int[] asks = [40087, 45510, 45517, 40085, 40086, 45638, 45639, 45643, 45664, 40043];
            int reply = quests.Dialogue.Replies.ToList().FindIndex(option => asks.Contains(option.ReplyId));
            Require(reply >= 0, $"{citizen.Name} does not repair: " + string.Join(" | ", quests.Dialogue.Replies.Select(option => option.ReplyId)));
            GD.Print($"repair_reply actor={model} reply={quests.Dialogue.Replies[reply].ReplyId}");
            panel.SelectReply(Key.Key1 + reply);
            for (int frame = 0; frame < 120 && !window.Visible; frame++) await Frames(1);
            Require(window.Visible && quests.Repair.Actor == citizen, $"{citizen.Name} did not open the repairs: " + string.Join(" | ", quests.Requests.TakeLast(6)));
            await Frames(2);
        }
    }
}
#endif
