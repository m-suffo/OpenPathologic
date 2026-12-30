#if IMPORTED_SCENE
using Godot;
using OpenPathologic.Formats.Vfs;
using OpenPathologic.Runtime;
using static OpenPathologic.Godot.CheckTools;

namespace OpenPathologic.Godot;

/// <summary>inventory-check (ENG-33 D1-V): the player's starting items in the window, the powder of the d1q04 quest picked up by
/// its own script, a ring and money given by the item natives the dialogues call, and the powder taken again, with the HUD, the
/// pickup line and the window following each step. Needs the local world import; the session runs on injected frame time.</summary>
internal static class InventoryCheck
{
    internal static void Run(RoomScriptServices services, PlayerSession session, GameClock clock)
    {
        WorldStart world = services.World ?? throw new InvalidOperationException("The check needs the world.");
        QuestWorld quests = world.Quests ?? throw new InvalidOperationException("The check needs the quests.");
        Inventory inventory = session.Inventory;
        InventoryWindow window = session.Items;
        Require(ReferenceEquals(world.Inventory, inventory), "The world must share the session's inventory.");

        // Start: the items of player_danko.xml, by category, with their icons and the lantern's kerosene.
        session.Tick(1.0 / 60, sneak: false);
        string start = string.Join(',', inventory.Stacks.Select(stack => $"{stack.Name}:{stack.Count}"));
        GD.Print($"inventory_start money={inventory.State.Money} items={start}");
        Require(start == "meradorm:1,morfin:1,alpha_pills:1,tourniquet:1,bottle_water:1,glove:1,kerosene:30,Scalpel:1" && inventory.State.Money == 1430,
            "The starting items differ from player_danko.xml.");
        Require(StreetFinds.Trinkets.Append(Inventory.MoneyName).All(name => inventory.Catalog.Find(name) != null), "The catalogue lacks something the street gives.");
        session.ToggleInventory();
        Require(window.Visible && Input.MouseMode == Input.MouseModeEnum.Visible, "The inventory key must open the window.");
        string[] tabs = [.. Enumerable.Range(0, 5).Select(tab =>
        {
            window.Select(tab);
            return $"{tab}:{string.Join('|', window.Rows)}:slots={window.FilledSlots}";
        })];
        GD.Print("inventory_tabs " + string.Join(' ', tabs));
        window.Select(4);
        Require(window.Rows.SequenceEqual(["KEROSENE x30"]) && window.SlotText(0) == "30" && window.MoneyText == "1430",
            "Unexpected kerosene slot or money in the window.");
        window.Select(2);
        Require(window.Rows.Count == 4 && window.FilledSlots == 4 && window.Rows[0] == "MERADORM x1", "Unexpected medicine tab.");
        Require(window.AllRows.Count() == 8, "Expected one row per starting item.");

        // ENG-43a: day-1 consumables used from the window (the right-click path), with the effects of their imported scripts.
        // Extra units keep the starting stacks of the later steps intact.
        PlayerState state = inventory.State;
        int SlotOf(string name) => Enumerable.Range(0, 12).First(slot => window.SlotItem(slot) == name);
        inventory.Add("tourniquet", 1);
        window.Refresh();
        state.Health = 0.5;
        Require(window.CanUse?.Invoke("tourniquet") == true && window.CanUse("alpha_pills") && window.CanUse("bottle_water") && window.CanUse("meradorm") && window.CanUse("morfin"),
            "The flat day-1 items and the timed tinctures must be usable.");
        // ENG-43j: the stat messages of the item scripts (code 15 for health, 14 for infection, 13 for immunity) show their bars.
        void ClearNotices() { for (int i = 0; i < 8; i++) session.Hud.Tick(5); }
        ClearNotices();
        Require(window.UseSlot(SlotOf("tourniquet")) && Math.Abs(state.Health - 0.6) < 1e-5 && inventory.Count("tourniquet") == 1,
            "The tourniquet must add 0.1 health and leave one unit.");
        Require(session.Hud.ShownBars.SequenceEqual(["health"]), $"The tourniquet must show the health bar, got {string.Join(',', session.Hud.ShownBars)}.");
        ClearNotices();
        double immunity = state.Immunity;
        inventory.Add("alpha_pills", 1);
        window.Refresh();
        Require(window.UseSlot(SlotOf("alpha_pills")) && Math.Abs(state.Immunity - Math.Min(1, immunity + 0.1)) < 1e-5 && Math.Abs(state.Health - 0.585) < 1e-5 &&
            inventory.Count("alpha_pills") == 1, "The alpha pills must add 0.1 immunity and take 0.015 health.");
        Require(session.Hud.ShownBars.SequenceEqual(["health", "immunity"]),
            $"The alpha pills must show both bars, got {string.Join(',', session.Hud.ShownBars)}.");
        // Reputation (16, one float) and a text notice (200, the ui.txt id) sent by a script reach the bar and the text line.
        ClearNotices();
        var reputation = new WorldVector("Float");
        reputation.Add(0.05f);
        // As in ui_playerstat, a value equal to the last one shown is not announced: the message goes with a real change.
        state.Reputation = Math.Clamp(state.Reputation + (state.Reputation > 0.5 ? -0.05 : 0.05), 0, 1);
        quests.WindowMessages.Send(WindowMessageCode.Reputation, reputation);
        session.Tick(1.0 / 60, sneak: false);
        Require(session.Hud.ShownBars.SequenceEqual(["reputation"]), $"A reputation message must show its bar, got {string.Join(',', session.Hud.ShownBars)}.");
        ClearNotices();
        var bottle = new WorldVector("Int");
        bottle.Add(400);
        quests.WindowMessages.Send(WindowMessageCode.ShowText, bottle);
        session.Tick(1.0 / 60, sneak: false);
        Require(session.Hud.UpdateText == "An empty bottle is required.", $"The text message 400 must show its ui.txt line, got \"{session.Hud.UpdateText}\".");
        ClearNotices();
        // ENG-43u: codes sent without values go through the world's script host to the same log. The filled bottles get a
        // line (provisional wording; ending-check has the day windows); a diary code shows nothing more than the diary's own line.
        quests.Host.SendWorldWndMessage(WindowMessageCode.WaterFilled);
        quests.Host.SendWorldWndMessage(WindowMessageCode.ReputationRaised);
        session.Tick(1.0 / 60, sneak: false);
        Require(session.Hud.UpdateText == "Bottles filled with water", $"Message 5 must show one line, got \"{session.Hud.UpdateText}\".");
        ClearNotices();
        state.Hunger = 0.5;
        inventory.Add("bottle_water", 1);
        window.Select(3);
        Require(window.UseSlot(SlotOf("bottle_water")) && Math.Abs(state.Hunger - 0.49) < 1e-5 && inventory.Count("bottle_water") == 1 &&
            inventory.Count("bottle_empty") == 1 && session.ItemSounds.Contains("drink.ogg"), "Drinking the bottle must lower hunger, leave an empty bottle and play its sound.");
        // The water tires by 0.03; what goes over one comes out of the health.
        (double tired, double healthy) = (state.Tiredness, state.Health);
        state.Tiredness = 0.99;
        inventory.Add("bottle_water", 1);
        window.Refresh();
        Require(window.UseSlot(SlotOf("bottle_water")) && Math.Abs(state.Tiredness - 1) < 1e-5 && Math.Abs(state.Health - healthy + 0.02) < 1e-5,
            $"Water must cost an exhausted player 0.02 of health, not {healthy - state.Health:0.###}.");
        (state.Tiredness, state.Health, state.Hunger) = (tired, healthy, 0.49);
        inventory.Remove("bottle_empty", 2);
        window.Select(2);
        GD.Print($"inventory_use health={state.Health:0.###} immunity={state.Immunity:0.###} hunger={state.Hunger:0.###} sounds={string.Join(',', session.ItemSounds)} slots={window.FilledSlots}");
        state.Hunger = 0;
        session.Tick(1.0 / 60, sneak: false);

        // ENG-43n: a tincture and a vaccine act over game hours (their scripts poll the clock once per frame). Extra units keep the
        // starting stacks. Sleeping is set on the state, as the sleep window does; the clock is moved by hand.
        ClearNotices();
        (int day, TimeOnly time) = (clock.Day, clock.TimeOfDay);
        inventory.Add("meradorm", 1);
        window.Refresh();
        state.Health = 0.5;
        state.Tiredness = 0.5;
        Require(window.UseSlot(SlotOf("meradorm")) && inventory.Count("meradorm") == 1 && session.ItemEffectsRunning == 1 &&
            Math.Abs(state.Health - 0.53) < 1e-5 && Math.Abs(state.Tiredness - 0.75) < 1e-5,
            "The meradorm must change health and tiredness at once and stay running.");
        Require(session.Hud.ShownBars.Contains("health"), $"The meradorm must show the health bar, got {string.Join(',', session.Hud.ShownBars)}.");
        clock.Advance(TimeSpan.FromHours(1));
        session.Tick(1.0 / 60, sneak: false);
        Require(Math.Abs(state.Health - 0.53) < 1e-5 && Math.Abs(state.Tiredness - 0.75) < 1e-5, "Awake, the meradorm must add nothing over the hours.");
        state.IsSleeping = true;
        clock.Advance(TimeSpan.FromHours(1));
        session.Tick(1.0 / 60, sneak: false);
        Require(Math.Abs(state.Health - 0.61) < 1e-4 && Math.Abs(state.Tiredness - 0.70) < 1e-4 && session.ItemEffectsRunning == 1,
            $"Asleep, the meradorm must add 0.08 health and take 0.05 tiredness per hour, got {state.Health:0.####} and {state.Tiredness:0.####}.");
        clock.Advance(TimeSpan.FromHours(10));
        session.Tick(1.0 / 60, sneak: false);
        state.IsSleeping = false;
        Require(Math.Abs(state.Health - 0.85) < 1e-4 && Math.Abs(state.Tiredness - 0.55) < 1e-4 && session.ItemEffectsRunning == 0,
            $"The meradorm must stop after five hours, got {state.Health:0.####} and {state.Tiredness:0.####}.");
        string tincture = $"health={state.Health:0.###} tiredness={state.Tiredness:0.###}";
        ClearNotices();
        inventory.Add("black_vaccine", 1);
        window.Refresh();
        state.Immunity = 0.2;
        Require(window.UseSlot(SlotOf("black_vaccine")) && inventory.Count("black_vaccine") == 0 && Math.Abs(state.Immunity - 0.7) < 1e-5 && session.ItemEffectsRunning == 1,
            "The black vaccine must lift immunity to 0.7 at once.");
        state.Immunity = 0.3;
        clock.Advance(TimeSpan.FromHours(1));
        session.Tick(1.0 / 60, sneak: false);
        Require(Math.Abs(state.Immunity - 0.7) < 1e-5, $"The vaccine must keep lifting immunity during its hours, got {state.Immunity:0.####}.");
        state.Immunity = 0.3;
        clock.Advance(TimeSpan.FromHours(6));
        session.Tick(1.0 / 60, sneak: false);
        Require(session.ItemEffectsRunning == 0 && Math.Abs(state.Immunity - 0.7) < 1e-5, "The vaccine must act for its four hours and then stop.");
        state.Immunity = 0.3;
        clock.Advance(TimeSpan.FromHours(1));
        session.Tick(1.0 / 60, sneak: false);
        Require(Math.Abs(state.Immunity - 0.3) < 1e-5, "After the four hours the immunity must be left alone.");
        clock.Set(day, time); // the later steps run at the hour the check started
        GD.Print($"inventory_timed {tincture} vaccine_immunity=0.7 running={session.ItemEffectsRunning}");
        window.Select(2);

        // ENG-43c: weapons and clothes equip from the window (right click, as they have no OnUse) and Combat follows the weapon.
        PlayerGear gear = session.Gear;
        Combat combat = quests.Combat;
        window.Select(0);
        Require(window.CanEquip?.Invoke("Scalpel") == true && !window.CanUse!("Scalpel") && !window.CanEquip("bottle_water"), "Only weapons and clothes can be equipped.");
        Require(gear.Weapon == "Scalpel" && combat.WeaponInUse == "Scalpel" && window.Rows.Single().EndsWith("[equipped]", StringComparison.Ordinal),
            "The starting scalpel must be in hand and marked in the list.");
        Require(window.UseSlot(SlotOf("Scalpel")) && gear.Weapon == null && combat.WeaponInUse == null && !window.Rows.Single().Contains("[equipped]", StringComparison.Ordinal),
            "Taking the scalpel off must leave Combat with the punch.");
        inventory.Add("Knife", 1);
        window.Refresh();
        Require(window.UseSlot(SlotOf("Knife")) && gear.Weapon == "Knife" && combat.WeaponInUse == "Knife", "The knife must be in hand.");
        Require(window.UseSlot(SlotOf("Scalpel")) && gear.Weapon == "Scalpel" && combat.WeaponInUse == "Scalpel" && !gear.IsEquipped("Knife"),
            "Equipping the scalpel must replace the knife.");
        inventory.Remove("Knife", 1);
        window.Refresh();
        string weaponText = $"weapon={gear.Weapon} in_use={combat.WeaponInUse}";
        window.Select(0);
        Require(window.SlotState(SlotOf("Scalpel")) == "selected" && window.SlotState(5) == "default", "The equipped scalpel must show the selected slot image.");
        window.Select(1);
        Require(window.Rows.Count == 1 && !gear.IsEquipped("glove") && window.UseSlot(SlotOf("glove")) && gear.Clothes[4] == "glove" &&
            window.Rows.Single().EndsWith("[equipped]", StringComparison.Ordinal), "The glove must be worn from the clothes tab.");
        // ENG-43p/43t: the clothes' OnSelect scripts are not run; their fixed armour is added by PlayerGear (provisional, ENG-43t),
        // so wearing the glove leaves the player's own armour as the data has it.
        Require(state.PhysicalArmor == 0, "Wearing the glove must not change the player's own armour (the clothes add theirs in PlayerGear).");
        session.Character.Refresh();
        GD.Print($"inventory_equip {weaponText} clothes={string.Join(',', gear.Clothes.Values)}");
        Require(window.UseSlot(SlotOf("glove")) && gear.Clothes.Count == 0, "A second click must take the glove off.");
        window.Select(2);

        // ENG-43d: dragging with synthetic mouse events. Order of the medicine tab, by item name.
        string Order() => string.Join(',', Enumerable.Range(0, 12).Select(slot => window.SlotItem(slot)).Where(name => name != null));
        void Drag(bool stock, int slot, Vector2 to, bool partway = false)
        {
            Rect2 from = window.SlotRect(stock, slot);
            Vector2 start = from.Size / 2;
            window.SlotInput(stock, slot, new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = start });
            window.SlotInput(stock, slot, new InputEventMouseMotion { ButtonMask = MouseButtonMask.Left, Position = start + new Vector2(3, 0) });
            Vector2 end = to - from.Position;
            window.SlotInput(stock, slot, new InputEventMouseMotion { ButtonMask = MouseButtonMask.Left, Position = end });
            if (partway) return;
            window.SlotInput(stock, slot, new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = false, Position = end });
        }
        Vector2 Center(int slot) => window.SlotRect(false, slot).GetCenter();
        string baseline = Order();
        Require(baseline == "meradorm,morfin,alpha_pills,tourniquet", $"Unexpected medicine order {baseline}.");
        // A press that does not travel past the threshold is a click, not a drag.
        window.SlotInput(false, 0, new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = new Vector2(26, 26) });
        window.SlotInput(false, 0, new InputEventMouseMotion { ButtonMask = MouseButtonMask.Left, Position = new Vector2(29, 26) });
        Require(!window.IsDragging, "A press moved by three units must not start a drag.");
        window.SlotInput(false, 0, new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = false, Position = new Vector2(29, 26) });
        Require(window.LastDrop == null && Order() == baseline, "A click without movement must not reorder.");
        // Mid-drag the slot under the pointer is selected; letting go of it moves the stack there.
        Drag(false, 0, Center(2), partway: true);
        Require(window.IsDragging && window.SlotState(2) == "selected" && window.SlotState(1) == "default", "The drop target must show the selected slot image.");
        window.SlotInput(false, 0, new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = false, Position = Center(2) - window.SlotRect(false, 0).Position });
        Require(!window.IsDragging && window.LastDrop == "move" && Order() == "morfin,alpha_pills,meradorm,tourniquet" && window.SlotState(2) == "default",
            "Dragging onto a slot must reorder the tab.");
        Drag(false, 2, Center(0));
        Require(Order() == baseline && window.LastDrop == "move", "Dragging back must restore the order.");
        Drag(false, 0, Center(9));
        Require(Order() == "morfin,alpha_pills,tourniquet,meradorm", "Dragging onto an empty slot must send the stack last.");
        Drag(false, 3, Center(0));
        Require(Order() == baseline, "The stack must come back to the first slot.");
        Drag(false, 1, Center(1) + new Vector2(15, 0));
        Require(window.LastDrop == "cancel" && Order() == baseline, "Dropping on the same slot must change nothing.");
        // ENG-43s (provisional rule, Martin 2026-12-22): let go away from the window, the whole stack lies on the floor in front of the player.
        // The state is in Runtime, the object is the item's inv_ mesh (a grey marker without one), and E at it takes the stack back.
        Camera3D eyes = window.GetViewport().GetCamera3D();
        Vector3 CenterOf(MeshInstance3D model) => model.GlobalTransform * model.Mesh.GetAabb().GetCenter();
        Drag(false, 1, new Vector2(100, 100));
        Require(window.LastDrop == "drop" && Order() == "meradorm,alpha_pills,tourniquet" && inventory.Count("morfin") == 0 &&
            inventory.Ground.All is [{ Stack: { Name: "morfin", Count: 1 } }] && inventory.Ground.All[0].Scene == world.PlayerScene,
            "A drop outside the window must leave the stack on the ground of this scene.");
        GroundItem lying = inventory.Ground.All[0];
        session.Tick(1.0 / 60, sneak: false);
        MeshInstance3D shownDrop = session.GroundModels.Single();
        Require(shownDrop.IsVisibleInTree() && shownDrop.Mesh.GetSurfaceCount() > 0 && Math.Abs(shownDrop.GlobalPosition.Y - lying.Position.Y) < 0.5f &&
            Math.Abs(shownDrop.Mesh.GetAabb().Position.Y + shownDrop.GlobalPosition.Y - lying.Position.Y) < 1e-3f,
            "The dropped stack must be shown resting on the floor spot.");
        GD.Print($"inventory_drop item=morfin model={(shownDrop.Mesh is ArrayMesh ? "mesh" : "marker")} spot=({lying.Position.X:0.###},{lying.Position.Y:0.###},{lying.Position.Z:0.###}) " +
            $"size={shownDrop.Mesh.GetAabb().Size}");
        eyes.LookAt(eyes.GlobalPosition + eyes.GlobalBasis.Z.Slide(Vector3.Up) * -1 + Vector3.Up * 0.1f);
        Require(!session.PickUpAimed() && inventory.Count("morfin") == 0, "Looking away from the stack must not take it.");
        eyes.LookAt(CenterOf(shownDrop));
        Require(session.PickUpAimed() && inventory.Count("morfin") == 1 && inventory.Ground.All.Count == 0, "Looking at the stack must take it back whole.");
        session.Tick(1.0 / 60, sneak: false);
        Require(!session.GroundModels.Any(), "The taken stack's object must go.");
        Drag(false, SlotOf("morfin"), Center(1));
        Require(Order() == baseline, "Moving the morfin back must restore the tab order.");
        // A stack with an inv_ mesh is drawn with it; one that would not fit when taken back stays where it lies.
        window.Select(3);
        int bottles = inventory.Count("bottle_water");
        Drag(false, SlotOf("bottle_water"), new Vector2(100, 100));
        Require(window.LastDrop == "drop" && inventory.Count("bottle_water") == 0 && inventory.Ground.All.Count == 1, "The water bottle must drop.");
        session.Tick(1.0 / 60, sneak: false);
        MeshInstance3D bottleDrop = session.GroundModels.Single();
        Require(bottleDrop.Mesh is ArrayMesh && bottleDrop.Mesh.GetSurfaceCount() > 0, "The bottle must use its inv_ mesh.");
        GD.Print($"inventory_drop item=bottle_water model=mesh size={bottleDrop.Mesh.GetAabb().Size}");
        int max = inventory.Catalog.Find("bottle_water")!.MaxStackSize;
        inventory.Add("bottle_water", max);
        eyes.LookAt(CenterOf(bottleDrop));
        Require(session.PickUpAimed() && inventory.Count("bottle_water") == max && inventory.Ground.All.Count == 1 && session.GroundModels.Count() == 1,
            "A stack that does not fit must stay on the ground.");
        inventory.Remove("bottle_water", max);
        Require(session.PickUpAimed() && inventory.Count("bottle_water") == bottles && inventory.Ground.All.Count == 0, "The bottle must come back whole.");
        // Kerosene drops like the rest (ENG-153): without it the lantern does not light, and it comes back whole.
        window.Select(4);
        Drag(false, SlotOf("kerosene"), new Vector2(100, 100));
        Require(window.LastDrop == "drop" && inventory.Count("kerosene") == 0 && session.Gear.Kerosene == 0 &&
            inventory.Ground.All is [{ Stack: { Name: "kerosene", Count: 30 } }], "The kerosene must drop whole.");
        Require(!session.ToggleLantern(), "The lantern must not light without kerosene.");
        session.Tick(1.0 / 60, sneak: false);
        eyes.LookAt(CenterOf(session.GroundModels.Single()));
        Require(session.PickUpAimed() && inventory.Count("kerosene") == 30 && session.Gear.Kerosene == 30 && inventory.Ground.All.Count == 0,
            "The kerosene must come back whole.");
        window.Select(2);
        session.Tick(1.0 / 60, sneak: false);
        Require(!session.GroundModels.Any(), "Nothing may lie about after the drops.");
        string tabBefore = Order();
        GD.Print($"inventory_drag order={tabBefore} last={window.LastDrop}");

        window.ShowContainer(inventory.Stash("check", "scroll", [new("tourniquet", 1), new("morfin", 1), new("meradorm", 1), new("alpha_pills", 1), new("bottle_water", 1)]));
        window.ScrollStock(1);
        Require(window.StockSlot(0) == "morfin:1", "The container must scroll before a press.");
        window.ScrollStock(-1);
        window.SlotInput(true, 0, new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true });
        window._Input(new InputEventMouseButton { ButtonIndex = MouseButton.WheelDown, Pressed = true });
        Require(window.GetViewport().IsInputHandled() && window.StockSlot(0) == "tourniquet:1", "A held slot must consume the wheel without scrolling.");
        window.SlotInput(true, 0, new InputEventMouseMotion { ButtonMask = MouseButtonMask.Left, Position = new Vector2(32, 32) });
        window.ScrollStock(1);
        Require(window.IsDragging && window.StockSlot(0) == "tourniquet:1", "Scrolling must keep the held stack in its slot.");

        // The d1q04 quest places the powder; using it runs the actor's own handler, which gives the item and removes the actor.
        session.ToggleInventory();
        string directory = OS.GetCmdlineUserArgs()[1];
        var view = (RoomView)session.GetParent();
        Camera3D camera = view.GetViewport().GetCamera3D();
        var player = (RoomPlayer)camera.GetParent();
        var home = services.Home!;
        using var actors = VfsArchive.Open(Path.Combine(directory, "Actors.vfs"), useCp1251: true);
        void VisitLara()
        {
            SceneObject npc = SceneObjectReader.ReadCharacter(actors, "NPC_Lara", "NPC_Danko_Lara.xml");
            var room = new ObjectRoom(home.Room.Scene, new SceneObjects(null, [npc]), home.Room.Points, services.Log,
                world, view.WorldHost!.Strings, () => quests.OutdoorPoints);
            ObjectNatives lara = room.Objects.Single();
            ObjectScript script = Imported.Objects[npc.Script!](view.WorldHost, lara);
            lara.Script = script;
            script.Entry();
            script.Use!(ObjectRoom.PlayerHandle);
            for (int i = 0; room.Dialogue.IsOpen && i < 64; i++) room.Dialogue.Choose(0);
            Require(room.Dialogue.HasEnded, "Lara's conversation did not finish.");
        }
        VisitLara();
        Require(world.Variables["d1q04"] is 1, "Lara must start d1q04.");
        QuestActor powder = quests.Actors.FirstOrDefault(actor => actor.Extras == "d1q04_item_powder.xml" && !actor.IsRemoved)
            ?? throw new InvalidOperationException("The quest did not place the powder.");
        GD.Print($"inventory_powder scene={powder.Scene} handle={powder.Handle}");
        var interior = new Node3D();
        int gained;
        try
        {
            var bindings = SceneChange.BuildInterior(view, interior, directory, powder.Scene, services, player);
            view.RemoveChild(view.Active);
            view.AddChild(interior);
            services.Activate(bindings);
            QuestActors shown = interior.GetChildren().OfType<QuestActors>().Single();
            var model = interior.GetChildren().OfType<MeshInstance3D>().Single(node =>
                node.GetChildren().OfType<Area3D>().Any(area => area.HasMeta("quest_actor_handle") && area.GetMeta("quest_actor_handle").AsInt32() == powder.Handle));
            Vector3 target = model.GlobalPosition;
            Require(model.IsVisibleInTree() && model.Mesh.GetSurfaceCount() > 0 && world.PlayerScene == powder.Scene,
                "Expected an active pickup in the quest house.");
            // Start on the floor on the open side of the table, outside use range. Walk with the actual capsule.
            player.GlobalPosition = new Vector3(target.X, -0.66f, target.Z - 2.1f);
            player.Rotation = Vector3.Zero;
            camera.LookAt(target);
            Require(shown.TryUse(view.DialogueUi!) == null, "The powder was reachable from too far away.");
            for (int step = 0; step < 60 && player.Position.Z < target.Z - 0.85f; step++)
                player.Walk(Vector2.Down, 1f / 60);
            camera.LookAt(target);
            GD.Print($"inventory_approach feet={player.Position} grounded={player.IsOnFloor()} reach={camera.GlobalPosition.DistanceTo(target)}");
            Require(player.IsOnFloor() && player.Position.Z > target.Z - 1.2f, "Could not approach the powder.");
            Require(shown.TryUse(view.DialogueUi!) == powder.Handle && inventory.Count("powder") == 1 && powder.IsRemoved,
                "Using the powder must give one powder and remove the actor.");
            session.ToggleInventory();
            session.Tick(1.0 / 60, sneak: false);
            GD.Print($"inventory_after_powder notice=\"{session.Hud.ItemText}\" rows={string.Join('|', window.Rows)}");
            Require(session.Hud.ItemText.StartsWith("+1", StringComparison.Ordinal) && session.Hud.ItemText.Contains("SHMOWDER", StringComparison.Ordinal) &&
                window.Rows.Count == 5 && window.Rows.Any(row => row.Contains("SHMOWDER", StringComparison.Ordinal)), "The powder must show on the line and in the medicine tab.");

            session.ToggleInventory();
            Require(!model.Visible && shown.TryUse(view.DialogueUi!) == null && inventory.Count("powder") == 1,
                "Removed powder must disappear and cannot be used again.");
            // ENG-43s: a stack left in the house lies there only while the player is in the house.
            Require(session.DropToGround("alpha_pills") && inventory.Ground.All is [{ Stack.Name: "alpha_pills" }] && inventory.Ground.All[0].Scene == powder.Scene,
                "A stack dropped in the house must be left in the house scene.");
            session.Tick(1.0 / 60, sneak: false);
            MeshInstance3D onFloor = session.GroundModels.Single();
            Require(onFloor.IsVisibleInTree() && onFloor.GetParent().GetParent() == session, "The dropped stack must be shown.");
            world.PlayerScene = WorldStart.OutdoorScene;
            session.Tick(1.0 / 60, sneak: false);
            Require(!session.GroundModels.Any() && inventory.Ground.All.Count == 1, "Away from the house its stack must not be shown but must stay.");
            world.PlayerScene = powder.Scene;
            session.Tick(1.0 / 60, sneak: false);
            Require(session.GroundModels.Count() == 1, "Back in the house its stack must be shown again.");
            camera.LookAt(CenterOf(session.GroundModels.Single()));
            Require(session.PickUpAimed() && inventory.Ground.All.Count == 0 && inventory.Count("alpha_pills") > 0, "The stack in the house must be taken back.");
            GD.Print($"inventory_drop_interior scene={powder.Scene} left_and_taken=True");
            player.Position = new Vector3(2.85f, -4.21f, -8.91f);
            camera.LookAt(new Vector3(1.77f, -3.13f, -8.91f));
            Require(services.TryUse(camera) && window.Visible && window.Stock?.Items.Count > 0,
                "Expected a stocked wardrobe in the camera ray.");
            // ENG-33 D1-AB: using a stocked container broadcasts a steal, whoever owns it. First with nobody of the room added by this
            // check, then with Lara standing in the room as the owner: the second use names her as a witness.
            Require(inventory.Thefts.Count == 1 && inventory.Thefts[0].Items.Count > 0, "Opening a stocked wardrobe must log one theft.");
            int bystanders = inventory.Thefts[0].Witnesses.Count;
            window.Close();
            bindings.Room.Add(SceneObjectReader.ReadCharacter(actors, "NPC_Lara", "NPC_Danko_Lara.xml"));
            Require(services.TryUse(camera) && window.Visible && inventory.Thefts.Count == 2 &&
                inventory.Thefts[1].IsWitnessed && inventory.Thefts[1].Witnesses.Count == bystanders + 1 && inventory.Thefts[1].Witnesses.Contains("NPC_Lara"),
                "Using the wardrobe with the owner in the room must log a witnessed theft.");
            GD.Print($"inventory_theft first_witnesses={bystanders} second_witnesses={string.Join(',', inventory.Thefts[1].Witnesses)} items={inventory.Thefts[1].Items.Count}");
            // ENG-43d: drag into and out of the open container, with the player's tourniquet (the wardrobe holds only money, which has
            // no icon and so cannot be dragged: its click takes it, as before).
            window.Select(2);
            GD.Print($"inventory_stock slots={window.StockSlots} items={string.Join(',', window.Stock!.Items.Select(stack => $"{stack.Name}:{stack.Count}"))}");
            int stockBefore = window.Stock.Items.Count;
            Drag(false, SlotOf("tourniquet"), window.SlotRect(true, 0).GetCenter());
            Require(window.LastDrop == "put" && inventory.Count("tourniquet") == 0 && window.Stock.Items.Count == stockBefore + 1 &&
                window.Stock.Items.Any(stack => stack.Name == "tourniquet"), "Dragging an inventory stack onto the container must put it there.");
            int cell = Enumerable.Range(0, window.StockSlots).First(slot => window.StockSlot(slot) == "tourniquet:1");
            Drag(true, cell, new Vector2(100, 100));
            Require(window.LastDrop == "cancel:outside" && inventory.Count("tourniquet") == 0 && window.Stock.Items.Count == stockBefore + 1,
                "Dragging a container stack out of the window must cancel.");
            Drag(true, cell, new Vector2(1000, 1040), partway: true);
            Require(window.IsDragging && window.SlotState(2) == "default", "Dragging a stack that fits must not disable the slots.");
            window.SlotInput(true, cell, new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = false, Position = new Vector2(1000, 1040) - window.SlotRect(true, cell).Position });
            Require(window.LastDrop == "take" && inventory.Count("tourniquet") == 1 && window.Stock.Items.Count == stockBefore,
                "Dragging a container stack onto the bar must take it.");
            GD.Print($"inventory_drag_container stock_before={stockBefore} last={window.LastDrop}");
            int before = inventory.State.Money;
            ContainerClicks.Empty(window);
            gained = inventory.State.Money - before;
            Require(!window.Visible && gained > 0 && services.TryUse(camera) && window.Stock?.Items.Count == 0,
                "Taking the wardrobe contents should leave it empty.");
            Require(inventory.Thefts.Count == 2, "An emptied wardrobe must not log another theft.");
            GD.Print($"inventory_wardrobe gained={gained} reopened_empty=True");
            window.Close();
        }
        finally
        {
            services.Activate(home);
            interior.Free();
            if (!view.Active.IsInsideTree()) view.AddChild(view.Active);
        }
        // Exercise the ring gift separately, then let Lara take the powder and pay via her own replies.
        ObjectNatives giver = services.Objects!.Objects[0];
        Require(Give(giver, "gold_ring", 1) && inventory.Count("gold_ring") == 1, "The ring was not given.");
        VisitLara();
        session.ToggleInventory();
        Require(world.Variables["d1q04"] is 1000, "Lara did not finish d1q04.");
        session.Tick(1.0 / 60, sneak: false);
        window.Select(4);
        GD.Print($"inventory_gifts money={session.State.Money} money_slot={window.MoneyText} rows={string.Join('|', window.Rows)} notice=\"{session.Hud.ItemText}\"");
        Require(window.MoneyText == $"{2430 + gained}" && window.Rows.Contains("GOLD RING x1"), "The ring or the money is not on screen.");

        window.Select(2);
        Require(inventory.Count("powder") == 0 && window.Rows.Count == 4, "The powder was not taken.");
        GD.Print($"inventory_taken log={string.Join(' ', inventory.Log)}");

        session.ToggleInventory();
        Require(!window.Visible, "The key must close the window.");
        GD.Print($"inventory_end day={clock.Day} money={inventory.State.Money} items={string.Join(',', inventory.Stacks.Select(stack => $"{stack.Name}:{stack.Count}"))}");
        GD.Print("Inventory check passed.");
    }

    // CreateInvItem, SetItemName, GetItemID, GetInvItemProperty, AddItem: what the dialogue's give routine compiles to.
    private static bool Give(ObjectNatives actor, string name, int count)
    {
        object?[] made = [null];
        actor.Call("CreateInvItem", made);
        actor.Method("SetItemName", made[0], [name]);
        object?[] id = [0];
        actor.Method("GetItemID", made[0], id);
        object?[] category = [0, id[0], "Category"];
        actor.Call("GetInvItemProperty", category);
        object?[] added = [false, made[0], category[0], count];
        actor.Method("AddItem", ObjectRoom.PlayerHandle, added);
        return added[0] is true;
    }
}
#endif
