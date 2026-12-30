#if IMPORTED_SCENE
using Godot;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Formats.Vfs;
using OpenPathologic.Runtime;
using static OpenPathologic.Godot.CheckTools;

namespace OpenPathologic.Godot;

/// <summary>town-containers-check: leaves the house for the town and uses the street bins nearest to Eva's door with the camera ray,
/// as the player does. The first stocked bin must open the "take all" window with the stock the bin script rolls, hand over each
/// item once, open empty on the next visit, and log no theft (the bin script has no BroadcastSteal). Then the same ray opens one urn
/// (<c>urna.bin</c>, same window) and uses a barrel or pump (<c>barrel_water</c>, <c>kolonka_water</c>) holding an empty bottle, which must
/// become a water bottle, and a fountain (<c>fontan_water</c>), which must lower hunger. Needs the world import.</summary>
internal static class TownContainersCheck
{
    private const int MaxBins = 12;

    internal static async Task Run(RoomView view, RoomScriptServices services, PlayerSession session, string directory)
    {
        Inventory inventory = session.Inventory;
        InventoryWindow window = session.Items;
        RoomPlayer player = await view.EnterTown();
        ObjectRoom town = services.Town!.Room;
        Require(services.Objects == town, "The player must be in the town.");
        Camera3D camera = view.GetViewport().GetCamera3D();
        SceneDeclarations scene;
        using (var scenes = VfsArchive.Open(Path.Combine(directory, "Scenes.vfs"), useCp1251: true))
        using (var actors = VfsArchive.Open(Path.Combine(directory, "Actors.vfs"), useCp1251: true))
            scene = new SceneReader(scenes, actors).Read(Protagonist.Bachelor.Town);
        ScenePoint door = scene.Points.Single(point => point.Name == TownBuilder.DoorPoint);
        var all = town.Objects.Where(item => item.Definition.Script == "rubbish_bin.bin").ToList();
        var bins = scene.Actors.Where(declaration => declaration.Actor.RecordType == 0 && town.Find(declaration.Name)?.Definition.Script == "rubbish_bin.bin")
            .OrderBy(declaration => Distance(declaration.Actor.Center, door.Position)).ToList();
        GD.Print($"town_bins declared={all.Count} drawn={bins.Count} nearest={bins.FirstOrDefault()?.Name} " +
            $"nearest_m={(bins.Count == 0 ? -1 : Distance(bins[0].Actor.Center, door.Position) / RoomGeometry.UnitsPerMeter)}");
        Require(all.Count > 0 && bins.Count > 0, "The town declares no usable street bin.");

        int theftsBefore = inventory.Thefts.Count;
        string? emptied = null;
        int opened = 0;
        foreach (SceneActorDeclaration bin in bins.Take(MaxBins))
        {
            Vector3 target = RoomGeometry.PositionMeters(bin.Actor.Center);
            bool used = await UseThroughRay(bin);
            if (!used) continue;
            opened++;
            ItemContainer stock = window.Stock ?? throw new InvalidOperationException($"{bin.Name} opened no container.");
            Require(window.Visible && stock.Scene == "OUTDOOR" && stock.Name.Equals(bin.Name, StringComparison.OrdinalIgnoreCase), $"{bin.Name} opened the wrong container.");
            string items = string.Join(',', stock.Items.Select(i => $"{i.Name}:{i.Count}"));
            GD.Print($"town_bin name={bin.Name} items={items}");
            if (stock.Items.Count == 0)
            {
                window.Close();
                continue;
            }
            var wanted = stock.Items.ToList();
            var before = wanted.ToDictionary(i => i.Name, i => inventory.Count(i.Name));
            int money = inventory.State.Money;
            ContainerClicks.Empty(window);
            foreach (ItemAmount item in wanted)
                Require(item.Name == Inventory.MoneyName ? inventory.State.Money == money + item.Count : inventory.Count(item.Name) == before[item.Name] + item.Count,
                    $"{item.Name} from {bin.Name} did not reach the inventory.");
            Require(!window.Visible || window.Stock?.Items.Count == 0, "Taking everything must leave the bin empty.");
            window.Close();
            camera.LookAt(target);
            // Without a window the mouse is never captured, so the key does nothing: there the bin is used directly.
            if (DisplayServer.GetName() == "headless") services.TryUse(camera);
            else
            {
                Input.MouseMode = Input.MouseModeEnum.Captured;
                using var use = new InputEventAction { Action = KeyMap.Use, Pressed = true };
                view._UnhandledInput(use);
                session.ToggleInventory();
                view._PhysicsProcess(0);
                Require(window.Bag.Visible && window.Stock == null, "Opening the bag must discard the queued use.");
                session.ToggleInventory();
                view._PhysicsProcess(0);
                Require(!window.Visible, "Closing the bag must not replay the discarded use.");
                view._UnhandledInput(use);
                view._PhysicsProcess(0);
                GD.Print("town_bin_queued_use discarded=True");
            }
            Require(window.Stock is { Items.Count: 0 } && window.Stock.Name.Equals(bin.Name, StringComparison.OrdinalIgnoreCase),
                "A taken bin must open empty.");
            window.Close();
            emptied = bin.Name;
            GD.Print($"town_bin_taken name={bin.Name} items={items} reopened_empty=True");
            break;
        }
        Require(opened > 0, "No street bin near Eva's door answered the use ray.");
        Require(emptied != null, "None of the nearest bins held an item.");
        Require(inventory.Thefts.Count == theftsBefore, "A street bin must not log a theft.");

        // Slot by slot (ENG-43b): reopen the emptied bin, put two kinds in with left clicks on inventory slots, take one stack by clicking
        // its container slot (the other stays), and take the rest.
        if (inventory.Count("bread") > 0) inventory.Remove("bread", inventory.Count("bread"));
        if (inventory.Count("powder") > 0) inventory.Remove("powder", inventory.Count("powder"));
        inventory.Add("bread", 2);
        inventory.Add("powder", 1);
        SceneActorDeclaration shelf = bins.First(b => b.Name == emptied);
        Require(await UseThroughRay(shelf) && window.Stock is { Items.Count: 0 } && window.StockSlots == 4 && window.StockSlot(0) == null,
            "The emptied bin must reopen with four empty slots.");
        ItemContainer stash = window.Stock!;
        window.Select(3);
        Require(window.PutSlot(Enumerable.Range(0, 12).First(i => window.SlotItem(i) == "bread")) && inventory.Count("bread") == 1 &&
            window.PutSlot(Enumerable.Range(0, 12).First(i => window.SlotItem(i) == "bread")) && inventory.Count("bread") == 0, "Each click must put one bread.");
        window.Select(2);
        Require(window.PutSlot(Enumerable.Range(0, 12).First(i => window.SlotItem(i) == "powder")) && inventory.Count("powder") == 0, "Putting the powder failed.");
        Require(stash.Items.Count == 2 && window.StockSlot(0) == "bread:2" && window.StockSlot(1) == "powder:1" && window.StockSlot(2) == null,
            "The container must show the two stacks in its first slots.");
        Require(window.TakeSlot(0) && inventory.Count("bread") == 1 && window.StockSlot(0) == "bread:1" && window.Tab == 3, "A click must take one unit and show its tab.");
        Require(window.TakeSlot(0) && inventory.Count("bread") == 2 && inventory.Count("powder") == 0 && stash.Items is [{ Name: "powder", Count: 1 }] &&
            window.StockSlot(0) == "powder:1" && window.Visible, "Taking slot 0 must move that stack only.");
        Require(!window.TakeSlot(3), "An empty slot must take nothing.");
        Require(window.TakeSlot(0) && inventory.Count("powder") == 1 && stash.Items.Count == 0 && !window.Visible, "Taking the last stack must close the window.");
        await Keys(shelf);
        window.Close();
        Require(!window.PutSlot(0) && window.Stock == null, "Without a container an inventory click must not put anything.");
        GD.Print($"town_bin_slots name={emptied} put_two=True take_one=True");

        // One urn: the same window, with the stock its script rolls (bottle_empty only).
        window.Close();
        var urns = Drawn("urna.bin");
        GD.Print($"town_urns declared={town.Objects.Count(item => item.Definition.Script == "urna.bin")} drawn={urns.Count}");
        Require(urns.Count > 0, "The town declares no usable urn.");
        string? urnOpened = null;
        ItemContainer? taken = null;
        foreach (SceneActorDeclaration urn in urns.Take(MaxBins))
        {
            if (!await UseThroughRay(urn)) continue;
            ItemContainer stock = window.Stock ?? throw new InvalidOperationException($"{urn.Name} opened no container.");
            Require(window.Visible && stock.Scene == "OUTDOOR" && stock.Name.Equals(urn.Name, StringComparison.OrdinalIgnoreCase), $"{urn.Name} opened the wrong container.");
            Require(stock.Items.All(i => i.Name == Inventory.EmptyBottle), $"{urn.Name} stocked something other than bottle_empty.");
            Require(stock.NextRefill != null && town.Requests.Contains($"{urn.Name}: RemoveAllItems"), "Missing scripted urn roll.");
            string urnItems = string.Join(',', stock.Items.Select(i => $"{i.Name}:{i.Count}"));
            GD.Print($"town_urn name={urn.Name} items={urnItems}");
            if (stock.Items.Count == 0)
            {
                window.Close();
                continue;
            }
            taken = stock;
            urnOpened = urn.Name;
            Require(stock.Items is [{ Count: 1 or 2 }] && town.Requests.Contains($"{urn.Name}: AddItem urn bottle_empty x{stock.Items[0].Count}"),
                "Urn stock did not match script AddItem.");
            int bottles = inventory.Count(Inventory.EmptyBottle);
            int carried = stock.Items.Sum(i => i.Count);
            ContainerClicks.Empty(window);
            Require(inventory.Count(Inventory.EmptyBottle) == bottles + carried, $"The bottles from {urn.Name} did not reach the inventory.");
            window.Close();
            break;
        }
        if (taken == null || urnOpened == null) throw new InvalidOperationException("No stocked urn answered the use ray.");
        TimeSpan first = taken.NextRefill!.Value - services.Host.Clock.Elapsed;
        Require(first.TotalHours is >= 1 and <= 14, "Wrong first urn wait.");

        // Water: an empty bottle at a barrel or pump becomes a water bottle; the fountain lowers hunger.
        inventory.Remove(Inventory.EmptyBottle, inventory.Count(Inventory.EmptyBottle));
        inventory.Add(Inventory.EmptyBottle, 1);
        int water = inventory.Count(Inventory.WaterBottle);
        string? filledAt = null;
        var sources = Drawn("barrel_water.bin").Concat(Drawn("kolonka_water.bin")).OrderBy(d => Distance(d.Actor.Center, door.Position)).ToList();
        GD.Print($"town_water declared={town.Objects.Count(item => item.Definition.Script is "barrel_water.bin" or "kolonka_water.bin")} drawn={sources.Count}");
        foreach (SceneActorDeclaration source in sources.Take(MaxBins))
        {
            if (!await UseThroughRay(source)) continue;
            Require(inventory.Count(Inventory.EmptyBottle) == 0 && inventory.Count(Inventory.WaterBottle) == water + 1, $"{source.Name} did not fill the bottle.");
            // The imported use handler did it: stack walk, removal and one fill sound.
            Require(town.Requests.Contains($"{source.Name}: RemoveItem bottle_empty x1") && town.Requests.Count(line => line.StartsWith($"{source.Name}: PlaySound fill", StringComparison.Ordinal)) == 1,
                $"{source.Name} did not run its use script.");
            filledAt = source.Name;
            break;
        }
        Require(filledAt != null, "No barrel or pump answered the use ray.");
        // Without an empty bottle the same source changes nothing.
        int logged = inventory.Log.Count;
        SceneActorDeclaration again = sources.First(d => d.Name == filledAt);
        Require(await UseThroughRay(again) && inventory.Log.Count == logged, "A water source without an empty bottle must change nothing.");
        string pump = Drawn("kolonka_water.bin").First().Name;
        string barrel = Drawn("barrel_water.bin").First().Name;
        inventory.Add(Inventory.EmptyBottle, 1);
        Require(services.Use(pump, camera.GlobalPosition) && inventory.Count(Inventory.WaterBottle) == water + 2,
            "The pump did not fill a bottle before its timer.");
        string? drunkAt = null;
        inventory.State.Hunger = 0.5;
        double tiredness = inventory.State.Tiredness;
        foreach (SceneActorDeclaration fountain in Drawn("fontan_water.bin").Take(MaxBins))
        {
            if (!await UseThroughRay(fountain)) continue;
            Require(Math.Abs(inventory.State.Hunger - 0.49) < 1e-6, $"{fountain.Name} did not lower hunger.");
            Require(Math.Abs(inventory.State.Tiredness - Math.Min(1, tiredness + 0.03)) < 1e-6 && town.Requests.Contains($"{fountain.Name}: SetProperty player hunger=0.49") &&
                town.Requests.Count(line => line.StartsWith($"{fountain.Name}: PlaySound drink", StringComparison.Ordinal)) == 1, $"{fountain.Name} did not run its use script.");
            drunkAt = fountain.Name;
            break;
        }
        if (drunkAt == null) throw new InvalidOperationException("No fountain answered the use ray.");
        // Advance the room clock synchronously so frame time cannot cross the boundary between probes.
        services.Host.Advance(first - TimeSpan.FromTicks(1));
        Require(services.Use(urnOpened, camera.GlobalPosition) && window.Stock == taken && taken.Items.Count == 0 &&
            town.Requests.Count(line => line == $"{urnOpened}: RemoveAllItems") == 1, "Urn refilled early.");
        window.Close();
        for (int roll = 1; roll <= 12; roll++)
        {
            TimeSpan due = taken.NextRefill!.Value;
            services.Host.Advance(due - services.Host.Clock.Elapsed);
            Require(services.Use(urnOpened, camera.GlobalPosition) && window.Stock == taken &&
                town.Requests.Count(line => line == $"{urnOpened}: RemoveAllItems") == roll + 1, "Missing scheduled roll.");
            window.Close();
            TimeSpan next = taken.NextRefill!.Value - due;
            Require(next.TotalHours is >= 12 and <= 14, "Wrong recurring urn wait.");
            GD.Print($"urn_refill name={urnOpened} first={first} roll={roll} due={due} next_wait={next} stacks={taken.Items.Count}");
            if (taken.Items.Count > 0) break;
        }
        Require(taken.Items is [{ Name: Inventory.EmptyBottle, Count: 1 or 2 }], "No bottles after repeated urn rolls.");
        Require(inventory.Thefts.Count == theftsBefore, "An urn must not log a theft.");
        TimeSpan midnight = TimeSpan.FromDays(1);
        if (services.Host.Clock.Elapsed < midnight) services.Host.Advance(midnight - services.Host.Clock.Elapsed);
        inventory.Add(Inventory.EmptyBottle, 1);
        double hunger = inventory.State.Hunger;
        Require(services.Use(pump, camera.GlobalPosition) && inventory.Count(Inventory.EmptyBottle) == 1 &&
            services.Use(drunkAt, camera.GlobalPosition) && inventory.State.Hunger == hunger, "A timed source still worked after event 0.");
        Require(services.Use(barrel, camera.GlobalPosition) && inventory.Count(Inventory.WaterBottle) == water + 3,
            "The untimed barrel stopped working.");
        GD.Print($"Town containers check passed. opened={opened} taken_from={emptied} urn={urnOpened} filled_at={filledAt} drunk_at={drunkAt} pump={pump} timed_sources_expired=True");

        List<SceneActorDeclaration> Drawn(string script) => [.. scene.Actors.Where(d => d.Actor.RecordType == 0 && town.Find(d.Name)?.Definition.Script == script)
            .OrderBy(d => Distance(d.Actor.Center, door.Position))];

        // ENG-168: E or a new press of a walking key closes a container, Q takes what fits, and the player stays still until a key is pressed again.
        async Task Keys(SceneActorDeclaration shelf)
        {
            void Push(Key key, bool isEcho = false)
            {
                using var press = new InputEventKey { PhysicalKeycode = key, Keycode = key, Pressed = true, Echo = isEcho };
                view.GetTree().Root.PushInput(press);
            }

            void Hold(Key key, bool isDown)
            {
                using var press = new InputEventKey { PhysicalKeycode = key, Keycode = key, Pressed = isDown };
                Input.ParseInputEvent(press);
                Input.FlushBufferedEvents();
            }

            bool wasWalking = player.IsPhysicsProcessing();
            player.SetPhysicsProcess(true);
            Hold(Key.W, true);
            Require(await UseThroughRay(shelf) && window.Visible && player.Pace == 0, "The container must open and stop the player.");
            Push(Key.W, isEcho: true);
            Require(window.Visible, "A key held since before must not close the container.");
            await view.ToSignal(view.GetTree(), SceneTree.SignalName.ProcessFrame);
            Require(window.Foot == "Close  [E]      Take all  [Q]", $"Wrong keys under the container: {window.Foot}.");
            Push(Key.E);
            Require(!window.Visible, "E must close the container.");
            for (int i = 0; i < 10; i++) await view.ToSignal(view.GetTree(), SceneTree.SignalName.PhysicsFrame);
            Require(player.CanProcess() && player.Pace < 0.05f, $"The key held under the window still moves the player: {player.Pace}.");
            Hold(Key.W, false);
            player.ForgetReleasedKeys();
            Hold(Key.W, true);
            for (int i = 0; i < 10; i++) await view.ToSignal(view.GetTree(), SceneTree.SignalName.PhysicsFrame);
            float pace = player.Pace;
            Hold(Key.W, false);
            player.SetPhysicsProcess(wasWalking);
            Require(pace > 0.5f, $"The key pressed again does not move the player: {pace}.");

            Require(await UseThroughRay(shelf) && window.Visible, "The container did not open again.");
            Push(Key.A);
            Require(!window.Visible, "A new press of a walking key must close the container.");

            if (inventory.Count("glove") == 0) inventory.Add("glove", 1);
            window.Open();
            window.ShowContainer(inventory.Stash("check", "full", [new ItemAmount("glove", 1), new ItemAmount("bread", 1)]));
            int bread = inventory.Count("bread");
            Push(Key.Q);
            Require(window.Visible && window.StockSlot(0) == "glove:1" && window.StockSlot(1) == null && inventory.Count("bread") == bread + 1, "Q must take what fits and leave the rest.");
            Require(window.Foot.EndsWith("(1 of 1)", StringComparison.Ordinal) && Enumerable.Range(0, 12).Any(i => window.SlotItem(i) == "glove" && window.SlotState(i) == "selected"),
                $"What does not fit must show where it is: {window.Foot}.");
            for (int i = 0; i < 5; i++) await view.ToSignal(view.GetTree(), SceneTree.SignalName.ProcessFrame);
            using (Image picture = view.GetViewport().GetTexture().GetImage())
                if (OS.HasEnvironment("CONTAINER_SHOT")) picture.SavePng(OS.GetEnvironment("CONTAINER_SHOT"));
            window.Close();
            window.Open();
            window.ShowContainer(inventory.Stash("check", "all", [new ItemAmount("bread", 1), new ItemAmount("powder", 1)]));
            Push(Key.Q);
            Require(!window.Visible && inventory.Count("bread") == bread + 2, "Q must empty the container and close it.");
            GD.Print($"container_keys pace={pace:F2}");
        }

        // Stands on the floor around the object and presses the use key with the camera aimed at it, as the player does.
        async Task<bool> UseThroughRay(SceneActorDeclaration declaration)
        {
            Vector3 target = RoomGeometry.PositionMeters(declaration.Actor.Center);
            view.Collisions.Update(view.Active, target);
            await view.ToSignal(view.GetTree(), SceneTree.SignalName.PhysicsFrame);
            int stands = 0;
            for (int side = 0; side < 8; side++)
            {
                Vector3 start = target + Vector3.Right.Rotated(Vector3.Up, side * Mathf.Pi / 4) * 0.9f;
                using var ray = PhysicsRayQueryParameters3D.Create(start + Vector3.Up * 2, start + Vector3.Down * 4, RoomGeometry.SolidLayers);
                using var ground = player.GetWorld3D().DirectSpaceState.IntersectRay(ray);
                if (ground.Count == 0 || Math.Abs(ground["position"].AsVector3().Y - target.Y) > 1.2f) continue;
                stands++;
                player.GlobalPosition = ground["position"].AsVector3() + Vector3.Up * 0.05f;
                await view.ToSignal(view.GetTree(), SceneTree.SignalName.PhysicsFrame);
                camera.LookAt(target);
                int requests = town.Requests.Count;
                if (!services.TryUse(camera)) continue;
                // None of them is an entrance: no blocked-door sound.
                Require(!town.Requests.Skip(requests).Any(line => line.Contains("door_closed", StringComparison.Ordinal)), $"{declaration.Name} played a door sound.");
                return true;
            }
            GD.Print($"town_use_miss name={declaration.Name} target_m={target} stands={stands}");
            return false;
        }
    }

    private static float Distance(System.Numerics.Vector3 a, System.Numerics.Vector3 b) =>
        new System.Numerics.Vector2(a.X - b.X, a.Z - b.Z).Length();
}
#endif
