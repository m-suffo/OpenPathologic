#if IMPORTED_SCENE
using System.Text.RegularExpressions;
using System.Globalization;
using Godot;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Runtime;
using System.Text.Json;
using static OpenPathologic.Godot.CheckTools;

namespace OpenPathologic.Godot;

// ENG-33 D1-AA: day 1 is played in the running game through Eva, the street and three houses (the same first-choice replies as
// town-quests-check) until d1q01 = 2, with items taken on the way and the quests advanced in the town. F5 saves. The game goes
// on (time, items, lantern, a house) and F9 loads: the scene starts again, so the second half of the check runs in a new world
// that must hold exactly the saved data at the saved place. Then the rest of day 1 is played to d1q01 = 1000 and the day change.
internal static class SaveLoadCheck
{
    private static readonly string Path = ProjectSettings.GlobalizePath("user://checks/save-load-check.json");

    // What the first half knew, kept for the second half across the scene reload.
    private static readonly JsonSerializerOptions WeatherJson = new() { IncludeFields = true };
    private static string? _savedJson;
    private static string? _fingerprint;
    private static Vector3 _savedFeet;
    private static string? _savedScene;
    private static TimeSpan _effectStart;
    private static System.Numerics.Vector3 _groundSpot;

    /// <summary>Returns true after the first half has asked for the load: the scene restarts and calls this again.</summary>
    internal static async Task<bool> Run(RoomView view, RoomScriptServices services, PlayerSession session, RoomDialogue panel, string directory)
    {
        var context = new Context(view, services, session, panel, directory);
        if (_savedJson == null)
        {
            await PlayFirstHalf(context);
            return true;
        }
        try
        {
            await CheckLoaded(context);
            await PlaySecondHalf(context);
        }
        catch (Exception exception)
        {
            // The caller prints only the message; the trace says which step of the second half failed.
            GD.PrintErr(exception.ToString());
            throw;
        }
        if (File.Exists(Path)) File.Delete(Path);
        GD.Print($"Save-load check passed. d1q01={context.World.Variables["d1q01"]} day={context.Host.Clock.Day}");
        return false;
    }

    private static async Task PlayFirstHalf(Context c)
    {
        if (File.Exists(Path)) File.Delete(Path);
        Require(c.Host.Clock.Day == 1 && c.Host.Clock.TimeOfDay == new TimeOnly(6, 0), "Expected day 1 06:00.");
        Require(c.View.SaveRefusal() == null, "A new game must be at a safe point.");

        await RoomDoorCheck.Converse(c.View, c.Services, c.Camera, c.Panel);
        Require(c.Services.Use("icot_eva@door1", c.Camera.GlobalPosition) && c.View.PendingChange != null, "Eva's door did not open.");
        await c.View.PendingChange!;
        Require(c.Services.Objects == c.Services.Town!.Room, "Expected the town.");

        int items = c.Session.Inventory.Stacks.Sum(stack => stack.Count);
        await Visit(c, "Georg", "cot_georg_danko.isc");
        Stage(c, 1);
        await Visit(c, "Maria", "cot_maria_danko.isc");
        // ENG-88: her talk asks for the list of people, which shows as soon as it ends and stays until the player closes it.
        Require(c.Session.People.Visible, "Maria's list of people did not open after her talk.");
        c.Session.TogglePeople();
        await Visit(c, "Viktor", "cot_viktor_danko.isc");
        await Forage(c, "House6_01.isc");
        Stage(c, 2);
        Require(c.Session.Inventory.Stacks.Sum(stack => stack.Count) + c.Session.State.Money > items, "No item was taken.");

        await c.View.EnterTown();
        await Advance(c, 6);
        GD.Print($"quest_now={c.Quests.Now} town_active={c.View.Active.Name} players={c.View.GetChildren().OfType<RoomPlayer>().Count()}");
        Require(c.Quests.Now > 5.99, "The quests did not advance in the town.");
        // The player stands somewhere particular: a few metres from the door.
        RoomPlayer player = c.View.TownPlayer!;
        player.GlobalPosition += new Vector3(2.5f, 0, 1.5f);
        player.Rotation = Vector3.Up * 0.7f;
        c.Camera.Rotation = Vector3.Right * -0.2f;
        await c.View.ToSignal(c.View.GetTree(), SceneTree.SignalName.PhysicsFrame);

        // ENG-43g: equipment and a container the player changed are part of the save point.
        Inventory inventory = c.Session.Inventory;
        inventory.Add("Knife", 1);
        inventory.Add("glove", 1);
        Require(inventory.Count("Knife") == 1 && inventory.Count("glove") == 1 && c.Session.ToggleEquipped("Knife") && c.Session.ToggleEquipped("glove") &&
            c.Session.Gear is { Weapon: "Knife" } gear && gear.Clothes[4] == "glove", "The knife and glove did not equip.");
        Require(inventory.Add(Firearm.Shotgun.Ammo, 1) && c.Session.Gear.Reload(inventory, Firearm.Shotgun), "The shotgun did not load.");
        c.Session.Gear.Wear("Knife", 30);
        ItemContainer box = inventory.Container("save-load-check.isc", "box", [new ItemRoll("bread", 1, 1)]);
        Require(box.Take(0) && inventory.Add("bottle_water", 1) && box.Put("bottle_water", 1) && box.Items is [{ Name: "bottle_water", Count: 1 }],
            "The container did not change.");
        // ENG-43m: the stock of a looted body is saved too; the data's full list does not refill it after the load.
        ItemAmount[] bodyItems = [new ItemAmount("bread", 2), new ItemAmount("powder", 1)];
        ItemContainer body = inventory.Stash("save-load-check.isc", "body", bodyItems);
        Require(body.Items.Count == 2 && body.Take(0) && body.Items is [{ Name: "powder", Count: 1 }], "The body stock did not change.");

        // ENG-43p: a tincture in use is a script waiting for game hours; the save keeps its item and start time.
        if (inventory.Count("meradorm") == 0) inventory.Add("meradorm", 1);
        Require(c.Session.UseItem("meradorm") && c.Session.ItemEffectsRunning == 1, "The meradorm did not start.");
        _effectStart = c.Host.Clock.Elapsed;
        await Advance(c, 6);

        // ENG-43s (provisional): a stack left on the ground of the town is part of the save point.
        int pills = inventory.Count("alpha_pills");
        Require(pills > 0 && c.Session.DropToGround("alpha_pills") && inventory.Count("alpha_pills") == 0 &&
            inventory.Ground.All is [{ Scene: WorldStart.OutdoorScene, Stack: { Name: "alpha_pills" } stack }] && stack.Count == pills,
            "The stack was not left in the town.");
        GroundItem left = inventory.Ground.All[0];
        _groundSpot = left.Position;
        c.Session.Tick(1.0 / 60, sneak: false);
        GD.Print($"ground_town models={c.Session.GroundModels.Count()} spot_y={left.Position.Y:0.###} feet_y={player.GlobalPosition.Y:0.###}");
        Require(c.Session.GroundModels.Count() == 1 && Math.Abs(left.Position.Y - player.GlobalPosition.Y) < 1.5f, "The stack in the town is not shown on the ground.");

        Require(c.Session.ToggleFinder(), "The detector did not turn on.");
        // F5.
        Require(c.View.SaveRefusal() == null, "The town must be a safe point.");
        Require(c.View.QuickSave(Path) == "Game saved." && File.Exists(Path), "The save was not written.");
        _savedJson = SaveGame.ReadFrom(Path).ToJson();
        Require(_savedJson.Contains("\"Effects\"", StringComparison.Ordinal) && _savedJson.Contains("\"Item\": \"meradorm\"", StringComparison.Ordinal),
            "The running tincture is not in the save.");
        _fingerprint = Fingerprint(c);
        _savedFeet = player.GlobalPosition;
        _savedScene = c.Services.Objects!.Scene;
        GD.Print($"save_point {_fingerprint}");
        GD.Print($"save_bytes={new FileInfo(Path).Length}");

        // The game goes on: an hour, more items, the lantern, another house. None of it may survive the load.
        c.Services.Advance(TimeSpan.FromHours(1));
        c.World.Inventory!.Add("bread", 1);
        c.Session.State.Money += 7;
        Require(c.Session.ToggleEquipped("Knife") && c.Session.ToggleEquipped("glove") && box.Take(0), "Equipment did not change after the save.");
        Require(c.Session.ToggleLantern(), "The lantern did not light.");
        // The stack on the ground goes back to the player after the save; the load must leave it lying again.
        await Physics(c);
        await Physics(c);
        c.Camera.LookAt(GroundCenter(c));
        Require(c.Session.PickUpAimed() && inventory.Count("alpha_pills") == pills && inventory.Ground.All.Count == 0, "The stack in the town was not taken back.");
        player.GlobalPosition += new Vector3(-3, 0, 0);
        c.World.Call("SetVariable", ["after_save", 1]);
        Require(Fingerprint(c) != _fingerprint, "The game did not change after the save.");
        await Advance(c, 2);

        // Provoke a registered resident after the save. F5 must preserve the old slot until we leave.
        const string house = "House6_01.isc";
        ScenePoint door = c.World.GetLocator(house, "pt_door1") ?? throw new InvalidOperationException("Missing house door.");
        await c.View.Enter(new PlayerPlacement(house, door.Position, door.Direction));
        QuestActor resident = c.Quests.Actors.First(a => a.Scene == house && a.IsFighter);
        c.Quests.PlayerPosition = resident.Position + System.Numerics.Vector3.UnitX * 100;
        Require(c.Quests.Combat.Attack(resident.Handle) && resident.IsFightingPlayer, "No fight with the resident.");
        while (c.Session.Hud.UpdateText.Length > 0) c.Session.Hud.Tick(5);
        const string refusal = "Cannot save: a fight is in progress.";
        Require(c.View.QuickSave(Path) == refusal && c.Session.Hud.UpdateText == refusal &&
            SaveGame.ReadFrom(Path).ToJson() == _savedJson, "F5 did not refuse the fight or damaged the save.");
        await c.View.EnterTown();
        await Advance(c, 1);
        string after = Path + ".after";
        Require(!resident.IsFightingPlayer && c.View.QuickSave(after) == "Game saved." && File.Exists(after),
            "Cannot save after leaving the fight.");
        File.Delete(after);

        // The settings outlive the load: the town that comes back takes the quality in use.
        GameSettings settings = await QualityCheck.Install(c.View);
        QualityCheck.Use(settings, "Low");
        QualityCheck.RequireTown(c.View.Active, "Low");
        // F9.
        Require(c.View.QuickLoad(Path) == "Loading.", "The load did not start.");
    }

    private static async Task CheckLoaded(Context c)
    {
        Require(c.View.WasLoaded && RoomView.PendingLoad == null, "The load was not applied.");
        string saved = Fingerprint(c);
        GD.Print($"loaded {saved}");
        Require(saved == _fingerprint, "The loaded game differs from the save point.");
        if (c.Quests.Weather != null)
        {
            c.View.Active.GetChildren().OfType<TownEnvironment>().Single().CheckRain();
            GD.Print("Rain sky, fog and streaks restored.");
        }
        Require(c.Host.Messages.Count > 0 && c.Host.Messages.All(m => !string.IsNullOrEmpty(m.FirstText) && !string.IsNullOrEmpty(m.SecondText)),
            "The letters or their texts did not survive the load.");
        Require(c.Services.Objects!.Scene == _savedScene && c.View.TownPlayer is { } player &&
            player.GlobalPosition.DistanceTo(_savedFeet) < 0.01f, "The player is not at the saved place.");
        Require(!c.World.Variables.ContainsKey("after_save") && !c.Session.Gear.IsLanternOn, "Play after the save leaked into the load.");
        PlayerGear gear = c.Session.Gear;
        Require(gear.Rounds(Firearm.Shotgun) == 1 && gear.Rounds(Firearm.Revolver) == 0 && gear.Condition("Knife") == 70, "The loaded rounds or the wear did not come back.");
        Require(gear.Weapon == "Knife" && gear.Clothes is { Count: 1 } worn && worn[4] == "glove" &&
            c.Session.Inventory.Container("save-load-check.isc", "box", []).Items is [{ Name: "bottle_water", Count: 1 }],
            "The equipment or the container did not come back.");
        Require(c.Session.Inventory.Stash("save-load-check.isc", "body", [new ItemAmount("bread", 2), new ItemAmount("powder", 1)]).Items is [{ Name: "powder", Count: 1 }],
            "The body stock did not come back as left.");
        // The data is identical down to the last byte of the save format.
        string again = SaveGame.Capture(SavedParts(c), c.View.Where()).ToJson();
        // The detector is on and spends real time in the frames since the load: only its interval may have moved, within its second.
        const string interval = "(?<=\"FinderSeconds\": )[0-9.E+-]+";
        Match before = Regex.Match(_savedJson!, interval), since = Regex.Match(again, interval);
        Require(gear.Finder.IsOn && before.Success && since.Success && Seconds(since) >= Seconds(before) && Seconds(since) < 1, "The interval of the detector did not come back.");
        again = Regex.Replace(again, interval, before.Value);
        if (again != _savedJson)
        {
            string[] a = _savedJson!.Split('\n'), b = again.Split('\n');
            for (int i = 0; i < Math.Min(a.Length, b.Length); i++)
                if (a[i] != b[i])
                {
                    GD.Print($"save_diff line={i} saved={a[i].Trim()} loaded={b[i].Trim()}");
                    File.WriteAllText(Path + ".saved", _savedJson);
                    File.WriteAllText(Path + ".loaded", again);
                    break;
                }
            throw new InvalidOperationException("The state after the load differs from the saved data.");
        }
        GameSettings settings = GameSettings.Of(c.View.GetTree())!;
        foreach (string preset in new[] { "Low", "Medium", "High" })
        {
            if (preset != "Low") QualityCheck.Use(settings, preset);
            QualityCheck.RequireTown(c.View.Active, preset);
        }
        QualityCheck.Remove(settings);
        CheckEffect(c);
        await c.View.ToSignal(c.View.GetTree(), SceneTree.SignalName.PhysicsFrame);
        await CheckGround(c);
    }

    private static double Seconds(Match interval) => double.Parse(interval.Value, CultureInfo.InvariantCulture);

    // ENG-43s: the stack left in the town before the save lies at the same spot after the load, is shown again and can be taken.
    private static async Task CheckGround(Context c)
    {
        Inventory inventory = c.Session.Inventory;
        Require(inventory.Ground.All is [{ Scene: WorldStart.OutdoorScene, Stack.Name: "alpha_pills" }] && inventory.Ground.All[0].Position == _groundSpot &&
            inventory.Count("alpha_pills") == 0, "The stack on the ground did not come back as left.");
        GroundItem left = inventory.Ground.All[0];
        c.Session.Tick(1.0 / 60, sneak: false);
        Require(c.Session.GroundModels.Count() == 1, "The stack on the ground is not shown after the load.");
        await Physics(c);
        await Physics(c);
        c.Camera.LookAt(GroundCenter(c));
        Require(c.Session.PickUpAimed() && inventory.Count("alpha_pills") == left.Stack.Count && inventory.Ground.All.Count == 0,
            "The stack on the ground was not taken back after the load.");
        GD.Print($"ground_resumed item=alpha_pills count={left.Stack.Count} spot=({_groundSpot.X:0.###},{_groundSpot.Y:0.###},{_groundSpot.Z:0.###})");
    }

    private static Vector3 GroundCenter(Context c)
    {
        MeshInstance3D model = c.Session.GroundModels.Single();
        return model.GlobalTransform * model.Mesh.GetAabb().GetCenter();
    }

    // ENG-43p: the meradorm used before the save runs on after the load and ends five hours after its use, not after the load.
    private static void CheckEffect(Context c)
    {
        Require(c.Session.ItemEffectsRunning == 1, "The tincture in use did not come back running.");
        GameClock clock = c.Host.Clock;
        (int day, TimeOnly time) = (clock.Day, clock.TimeOfDay);
        TimeSpan almost = _effectStart + TimeSpan.FromHours(4.99);
        Require(clock.Elapsed < almost, "The load must come before the tincture ends.");
        clock.Advance(almost - clock.Elapsed);
        c.Session.Tick(1.0 / 60, sneak: false);
        Require(c.Session.ItemEffectsRunning == 1, "The tincture ended too early.");
        clock.Advance(TimeSpan.FromHours(0.02));
        c.Session.Tick(1.0 / 60, sneak: false);
        Require(c.Session.ItemEffectsRunning == 0, "The tincture did not end five hours after its use.");
        clock.Set(day, time);
        GD.Print($"effect_resumed start_hours={_effectStart.TotalHours:0.###}");
    }

    // The rest of day 1 as town-quests-check plays it (no butcher): the guard, the houses, the masks, Rubin, Georg and midnight.
    private static async Task PlaySecondHalf(Context c)
    {
        Stage(c, 2);
        RoomPlayer player = c.View.TownPlayer!;
        QuestActors shown = Shown(c);
        QuestActor guard = c.Quests.Find("pers_patrool")!;
        QuestActor[] guards = [.. c.Quests.Actors.Where(a => !a.IsRemoved && a.ScriptName == "quest_d1_01_patrol.bin")];
        Require(guards.Length == 2, "Expected two guards after the load.");
        for (int i = 0; i < 32; i++) await Advance(c, 0.25);
        // Approach from the clear side so the other guard cannot intercept the use ray.
        Vector3 other = shown.Nodes[guards.Single(a => a.Handle != guard.Handle).Handle].Position;
        await UseActor(c, shown, guard, (shown.Nodes[guard.Handle].Position - other).Slide(Vector3.Up).Normalized());
        Stage(c, 3);
        await Visit(c, "Alexandr", "cot_alexandr_danko.isc");
        Stage(c, 4);
        await Visit(c, "BigVlad", "cot_bigvlad_danko.isc");
        await Visit(c, "MladVlad", "house_vlad_danko.isc");
        await Visit(c, "Anna", "cot_anna_danko.isc");
        await Visit(c, "Julia", "cot_julia_danko.isc");
        Stage(c, 5);
        await Visit(c, "Lara", "cot_lara_danko.isc");
        await Visit(c, "Ospina", "dt_house_1_04_danko.isc");
        await Visit(c, "BigVlad", "cot_bigvlad_danko.isc");
        Stage(c, 6);
        Require(c.Quests.Find("pers_morlok") is { IsScripted: true, MovementTarget: not null }, "Missing Morlok path.");
        await c.View.EnterTown();
        for (int i = 0; i < 120; i++) await Advance(c, 1);
        Stage(c, 6);
        shown = Shown(c);
        // The tutorial pair at Eva's gate (never used here) shares the names; Find returns the pair place_masks added later.
        QuestActor[] pair = [c.Quests.Find("pers_birdmask")!, c.Quests.Find("pers_whitemask")!];
        foreach ((string name, int turns) in new[] { ("pers_birdmask", 5), ("pers_whitemask", 3) })
        {
            await UseActor(c, shown, c.Quests.Find(name) ?? throw new InvalidOperationException($"{name} is missing."), null);
            GD.Print($"masks_used={name} expected_turns={turns}");
        }
        // ENG-47a: dismissed in the player's sight, they go when the player leaves.
        Require(pair.All(a => a is { IsLeaving: true, CanUse: false }), "The mask conversations did not dismiss both actors.");
        await Visit(c, "MladVlad", "house_vlad_danko.isc");
        c.Quests.Advance(0);
        Require(pair.All(a => c.Quests.Get(a.Handle) == null), "The masks did not go once the player was indoors.");
        Stage(c, 7);
        await VisitActor(c, "cot_viktor_danko.isc", "NPC_Rubin");
        Stage(c, 8);
        await Visit(c, "Georg", "cot_georg_danko.isc");
        Stage(c, 1000);
        // The night: only the clocks, without simulating the town's navigation.
        c.Services.Advance(TimeSpan.FromHours(24) - c.Host.Clock.Elapsed);
        Stage(c, 1000);
        Require(c.Host.Clock.Day == 2 && c.Quests.Find("quest_d2_01")?.IsScripted == true && c.Quests.Find("quest_d1_01") == null &&
            c.Quests.UnknownNatives.Count == 0 && !c.Quests.Requests.Any(line => line.Contains(": script stopped:", StringComparison.Ordinal)),
            "Day transition or quest execution failed.");
        if (c.Quests.Weather != null) await CheckStorm(c);
    }

    // Seed zero's first storm spans midnight. Verify the real bank and town lifecycle
    // after the quest assertions, with no change to the save under test.
    private static async Task CheckStorm(Context c)
    {
        await c.View.EnterTown();
        TownAmbience ambience = c.View.Active.GetChildren().OfType<TownAmbience>().Single();
        await Advance(c, 0.5);
        Require(ambience.IsRainPlaying, "Expected the outdoor rain loop at midnight.");
        for (int i = 0; i < 250 && !ambience.IsThunderPlaying; i++) await Advance(c, 0.5);
        Require(ambience.IsThunderPlaying, "Expected a thunder one-shot.");
        const string house = "cot_georg_danko.isc";
        ScenePoint door = c.World.GetLocator(house, "pt_door1") ?? throw new InvalidOperationException("Missing door.");
        await c.View.Enter(new PlayerPlacement(house, door.Position, door.Direction));
        Require(!ambience.IsRainPlaying && !ambience.IsThunderPlaying, "Weather sounds continued indoors.");
        GD.Print("Rain and thunder played outdoors and stopped indoors.");
    }

    private static QuestActors Shown(Context c) => c.View.Active.GetChildren().OfType<QuestActors>().Single();

    private static async Task Physics(Context c) => await c.View.ToSignal(c.View.GetTree(), SceneTree.SignalName.PhysicsFrame);

    private static void Aim(Context c, Vector3 feet, Vector3 direction)
    {
        c.View.GetChildren().OfType<RoomPlayer>().Single().Position = feet + direction * 1.1f;
        c.Camera.LookAt(feet + Vector3.Up * 1.35f);
    }

    // A quest actor in the active scene (town or house): aim at its model and use it through the ray, then answer.
    private static async Task UseActor(Context c, QuestActors actors, QuestActor actor, Vector3? approach)
    {
        Aim(c, actors.Nodes[actor.Handle].Position, approach ?? Vector3.Forward);
        await Physics(c);
        await Physics(c);
        Require(actors.TryUse(c.Panel) == actor.Handle, $"The use ray missed {actor.Name} handle {actor.Handle}.");
        await Replies(c, c.Quests.Dialogue, actor.Name);
    }

    private static async Task VisitActor(Context c, string scene, string name)
    {
        ScenePoint arrival = c.World.GetLocator(scene, "pt_door1") ?? throw new InvalidOperationException($"No arrival point in {scene}.");
        await c.View.Enter(new PlayerPlacement(scene, arrival.Position, arrival.Direction));
        await UseActor(c, Shown(c), c.Quests.Find(name) ?? throw new InvalidOperationException($"{name} is missing."), null);
    }

    private static async Task Replies(Context c, Dialogue dialogue, string name)
    {
        await c.View.ToSignal(c.View.GetTree(), SceneTree.SignalName.ProcessFrame);
        Require(dialogue.IsOpen && c.Panel.Visible && c.Panel.HasVisibleText, $"No visible dialogue for {name}.");
        int turns = 0;
        while (c.Panel.Visible && turns < 100)
        {
            // Reply 1 throughout, except MladVlad's first choice once d1q01 is 6 (day1-quests does the same).
            bool second = name is "MladVlad" or "NPC_MladVlad" && Equals(c.World.Variables.GetValueOrDefault("d1q01"), 6) && turns == 0;
            c.Panel.SelectReply(second ? Key.Key2 : Key.Key1);
            turns++;
        }
        Require(dialogue.HasEnded && !c.Panel.Visible, $"{name} did not end the conversation.");
        // The map some of them show opens on the next tick, and is closed as the player would.
        await c.View.ToSignal(c.View.GetTree(), SceneTree.SignalName.ProcessFrame);
        await c.View.ToSignal(c.View.GetTree(), SceneTree.SignalName.ProcessFrame);
        if (c.Session.Journal!.Visible) c.Session.ToggleJournal(Key.M);
        GD.Print($"talk={name} turns={turns}");
    }

    // A plain-text summary of what a player sees and keeps, to compare the loaded game with the save point.
    private static string Fingerprint(Context c)
    {
        PlayerState state = c.Session.State;
        QuestWorld quests = c.Quests;
        // Street citizens are streamed around the player and never saved (ENG-41a).
        string actors = string.Join(',', quests.Actors.Where(actor => !actor.IsRemoved && !actor.IsAmbient).Select(actor => $"{actor.Name}#{actor.Handle}"));
        c.Session.Tick(1.0 / 60, sneak: false);
        return string.Join(' ',
            $"hud={PlayerHud.FormatClock(c.Host.Clock)}|{state.Money}",
            $"scene={c.Services.Objects!.Scene}",
            $"time={c.Host.Clock.Day}/{c.Host.Clock.TimeOfDay:HH:mm:ss}",
            $"d1q01={c.World.Variables.GetValueOrDefault("d1q01")}",
            $"weather={JsonSerializer.Serialize(quests.Weather?.Current, WeatherJson)}",
            $"variables={c.World.Variables.Count}",
            $"marks={string.Join('|', c.World.Marks.Keys.Order())}",
            $"money={state.Money}",
            $"items={string.Join(',', c.Session.Inventory.Stacks.Select(stack => $"{stack.Name}:{stack.Count}"))}",
            $"ground={string.Join(',', c.Session.Inventory.Ground.All.Select(item => $"{item.Id}:{item.Scene}:{item.Stack.Name}:{item.Stack.Count}"))}",
            $"effects={c.Session.ItemEffectsRunning}",
            $"health={state.Health:0.0000}",
            $"hunger={state.Hunger:0.0000}",
            $"gear={c.Session.Gear.Weapon}/{string.Join(',', c.Session.Gear.Clothes.Select(worn => $"{worn.Key}:{worn.Value}"))}",
            $"lantern={c.Session.Gear.IsLanternOn}/{c.Session.Gear.Kerosene}",
            $"finder={c.Session.Gear.Finder.IsOn}/{c.Session.Gear.Finder.Charge}",
            $"diary={string.Join(',', quests.Diary.Entries.Select(entry => entry.Id))}",
            $"letters={string.Join(',', c.Host.Messages.Select(m => $"{m.FirstId}:{m.SecondText?.Length}"))}",
            $"quest_now={quests.Now:0.###}",
            $"actors={actors}");
    }

    private static SaveParts SavedParts(Context c) =>
        new(c.View.WorldHost!, c.Services.Host, c.World, c.Session.State, c.Session.Gear, [c.Services.Home!.Room, c.Services.Town!.Room],
            c.Session.Effects, c.Session.UseScriptOf);

    private static void Stage(Context c, int expected)
    {
        object? value = c.World.Variables.GetValueOrDefault("d1q01");
        Require(Equals(value, expected), $"Expected d1q01={expected}, got {value}.");
        GD.Print($"d1q01={expected}");
    }

    private static async Task Advance(Context c, double seconds)
    {
        c.Services.Advance(c.Host.Clock.FrameDuration(seconds));
        await c.View.ToSignal(c.View.GetTree(), SceneTree.SignalName.PhysicsFrame);
        await c.View.ToSignal(c.View.GetTree(), SceneTree.SignalName.PhysicsFrame);
    }

    // One house: arrive by teleport, step into its trigger areas, talk to the NPC with reply 1 until the conversation ends, and
    // optionally take what a container in the room holds.
    private static async Task Visit(Context c, string npc, string scene, bool takeItems = false)
    {
        ScenePoint arrival = c.World.GetLocator(scene, "pt_door1") ?? throw new InvalidOperationException($"No arrival point in {scene}.");
        RoomPlayer player = await c.View.Enter(new PlayerPlacement(scene, arrival.Position, arrival.Direction));
        ObjectRoom room = c.Services.Objects!;
        Vector3 arrived = player.GlobalPosition;
        foreach (RoomTriggerAreas areas in c.View.Active.GetChildren().OfType<RoomTriggerAreas>())
        {
            foreach (var trigger in areas.Areas)
            {
                player.GlobalPosition = RoomGeometry.PositionMeters(trigger.Area.Center);
                areas.Update();
            }
            player.GlobalPosition = arrived;
            areas.Update();
        }
        ScenePoint point = WorldStart.FindLocator(room.Points, "pt_" + npc) ?? throw new InvalidOperationException($"No point for {npc}.");
        Vector3 chest = RoomGeometry.PositionMeters(point.Position) + Vector3.Up * 1.35f;
        Vector3 facing = RoomGeometry.PositionMeters(point.Direction).Normalized();
        Transform3D before = c.Camera.GlobalTransform;
        bool used = false;
        for (int step = 0; step < 8 && !used; step++)
        {
            c.Camera.GlobalPosition = chest + facing.Rotated(Vector3.Up, step * Mathf.Pi / 4) * 1.1f;
            c.Camera.LookAt(chest);
            used = c.Services.TryUse(c.Camera);
        }
        c.Camera.GlobalTransform = before;
        c.Panel.Refresh();
        Require(used, $"{npc} did not open a conversation.");
        await Replies(c, room.Dialogue, npc);
        GD.Print($"containers scene={scene} objects={string.Join(',', room.Objects.Select(o => o.Name + ":" + o.Definition.Script))}");
        if (takeItems) TakeFromContainer(c, room);
    }

    // A house with furniture that holds things: the first container with a stock is emptied through the window's "take all".
    private static async Task Forage(Context c, string scene)
    {
        ScenePoint arrival = c.World.GetLocator(scene, "pt_door1") ?? throw new InvalidOperationException($"No arrival point in {scene}.");
        await c.View.Enter(new PlayerPlacement(scene, arrival.Position, arrival.Direction));
        ObjectRoom room = c.Services.Objects!;
        GD.Print($"containers scene={scene} objects={string.Join(',', room.Objects.Select(o => o.Name + ":" + o.Definition.Script))}");
        TakeFromContainer(c, room);
    }

    // The container furniture of the room: its use opens the window; "take all" moves the stacks to the inventory.
    private static void TakeFromContainer(Context c, ObjectRoom room)
    {
        foreach (ObjectNatives item in room.Objects.Where(item => item.Definition.Script?.StartsWith("container", StringComparison.Ordinal) == true))
        {
            int count = c.Session.Inventory.Stacks.Sum(stack => stack.Count) + c.Session.State.Money;
            if (!c.Services.Use(item.Name, c.Camera.GlobalPosition) || !c.Session.Items.Visible) continue;
            bool stocked = c.Session.Items.Stock?.Items.Count > 0;
            if (stocked) ContainerClicks.Empty(c.Session.Items);
            if (c.Session.Items.Visible) c.Session.ToggleInventory();
            if (stocked && c.Session.Inventory.Stacks.Sum(stack => stack.Count) + c.Session.State.Money > count)
            {
                GD.Print($"took_items from={item.Name} log={string.Join(' ', c.Session.Inventory.Log)}");
                return;
            }
        }
        GD.Print("took_items none");
    }

    private sealed record Context(RoomView View, RoomScriptServices Services, PlayerSession Session, RoomDialogue Panel, string Directory)
    {
        internal WorldStart World => Services.World!;
        internal QuestWorld Quests => World.Quests!;
        internal ScriptHost Host => View.WorldHost!;
        internal Camera3D Camera => View.GetViewport().GetCamera3D();
    }
}
#endif
