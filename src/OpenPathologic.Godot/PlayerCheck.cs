#if IMPORTED_SCENE
using Godot;
using OpenPathologic.Formats.Scripts;
using OpenPathologic.Formats.Vfs;
using OpenPathologic.Runtime;
using System.Buffers.Binary;
using System.Globalization;
using static OpenPathologic.Godot.CheckTools;

namespace OpenPathologic.Godot;

/// <summary>player-check: the player's stats at the new-game start and at capture 18's time, the lantern, the crouch,
/// the bed's sleep window with a six-hour sleep, and the rate constants against the script bytes (ENG-33 D1-F).
/// The session runs on injected frame time, so every number is reproducible.</summary>
internal static class PlayerCheck
{
    internal static void Run(RoomView view, RoomScriptServices services, PlayerSession session, GameClock clock, string directory)
    {
        CheckScriptConstants(directory);
        PlayerState state = session.State;

        // Start: the values of player_danko.xml and the new-game clock.
        Require(clock.Day == 1 && clock.TimeOfDay == new TimeOnly(6, 0), "Expected day 1 at 06:00.");
        Require(state.Health == 1 && state.Immunity == 0.5 && state.Hunger == 0 && state.Tiredness == 0 && state.Disease == 0 &&
            state.Money == 1430 && state.DiseaseSpeed == 1 && state.Kerosene == 30 && state.EyesHeightCentimeters == 160,
            "The initial player state differs from player_danko.xml.");
        session.Refresh();
        Require(PlayerHud.FormatClock(clock) == "6 : 00, Day 1" && !session.Hud.ShownBars.Any(), "The HUD must start with no status bar on the screen.");
        GD.Print($"player_start health={state.Health} immunity={state.Immunity} hunger={state.Hunger} exhaustion={state.Tiredness} " +
            $"infection={state.Disease} money={state.Money} kerosene={state.Kerosene} eyes_cm={state.EyesHeightCentimeters}");

        // Capture 18 was taken at 06:21: health full, immunity about half, hunger and exhaustion near empty, no infection.
        view.AdvanceFrame(21 * 60 / (GameClock.GameMinutesPerRealSecond * 60));
        session.Refresh();
        GD.Print($"player_0621 time={clock.TimeOfDay:HH:mm} health={F(state.Health)} immunity={F(state.Immunity)} hunger={F(state.Hunger)} " +
            $"exhaustion={F(state.Tiredness)} infection={F(state.Disease)} hud={PlayerHud.FormatClock(clock)}");
        Require(clock.TimeOfDay == new TimeOnly(6, 21) && PlayerHud.FormatClock(clock) == "6 : 21, Day 1", "Expected 06:21 on the clock.");
        Require(state.Health == 1 && Math.Abs(state.Immunity - 0.5) < 0.01 && state.Hunger is >= 0 and < 0.03 &&
            state.Tiredness is > 0 and < 0.05 && state.Disease == 0, "Stats at 06:21 differ from capture 18.");

        CheckBars(session);
        CheckCrouch(session);
        CheckLantern(session);
        CheckFinder(session);
        CheckSleep(view, services, session, clock);
        CheckRunning(view, session);
        CheckJump(session);
        CheckDeath(view, services, session);
        GD.Print("Player check passed.");
    }

    // The bars of ui_playerstat.bin: nothing while all is well, a changed stat for two seconds, a critical one for as long as it lasts.
    private static void CheckBars(PlayerSession session)
    {
        PlayerState state = session.State;
        (double health, double hunger) = (state.Health, state.Hunger);
        session.Hud.Tick(5);
        session.Refresh();
        Require(!session.Hud.ShownBars.Any(), $"No bar must show while all is well, got {string.Join(',', session.Hud.ShownBars)}.");
        state.Health = 0.8;
        session.Refresh();
        Require(session.Hud.ShownBars.SequenceEqual(["health"]), "A lost fifth of the health must show its bar.");
        session.Hud.Tick(2.1);
        session.Refresh();
        Require(!session.Hud.ShownBars.Any(), "The bar must leave after two seconds.");
        (state.Health, state.Hunger) = (0.3, 0.7);
        session.Refresh();
        session.Hud.Tick(5);
        session.Refresh();
        Require(session.Hud.ShownBars.SequenceEqual(["health", "hunger"]), "Critical bars must stay.");
        (state.Health, state.Hunger) = (health, hunger);
        session.Refresh();
        session.Hud.Tick(5);
        session.Refresh();
    }

    private static void CheckRunning(RoomView view, PlayerSession session)
    {
        var player = (RoomPlayer)session.GetViewport().GetCamera3D().GetParent();
        Vector3 spawn = player.GlobalPosition;
        // Isolate horizontal travel above the room. Town walks exercise ground contact separately.
        player.GlobalPosition += Vector3.Up * 100;
        float delta = (float)player.GetPhysicsProcessDeltaTime();
        double before = session.State.Tiredness;
        player.Walk(Vector2.Zero, delta, run: true);
        Vector3 idle = player.GlobalPosition;
        player.Walk(Vector2.Up, delta, run: true, sneak: true);
        float crouched = (player.GlobalPosition - idle).Dot(-player.Basis.Z);
        Require(Math.Abs(crouched - 1.05f * delta) < 0.00001f, "Crouch must take priority over running.");
        Require(session.State.Tiredness == before, "Idle and crouched movement must not pay the running surcharge.");
        Vector3 start = player.GlobalPosition;
        int ticks = Engine.PhysicsTicksPerSecond;
        for (int i = 0; i < ticks; i++)
            player.Walk(Vector2.Up, delta, run: true);
        view.AdvanceFrame(1);
        Vector3 travel = player.GlobalPosition - start;
        float distance = new Vector2(travel.X, travel.Z).Length();
        double cost = session.State.Tiredness - before;
        GD.Print($"player_run seconds=1 distance_m={distance:F5} exhaustion_delta={cost:F9}");
        Require(Math.Abs(distance - 3.6) < 0.001 && Math.Abs(cost - 2 * PlayerState.TirednessPerHour *
            GameClock.GameMinutesPerRealSecond / 60) < 1e-8, "Unexpected provisional run speed or exhaustion.");
        player.GlobalPosition = spawn;
        player.Velocity = Vector3.Zero;
    }

    // ENG-75: the jump, on a floor of the check's own above the room, and what it takes the player over.
    private static void CheckJump(PlayerSession session)
    {
        var player = (RoomPlayer)session.GetViewport().GetCamera3D().GetParent();
        (Vector3 spawn, Basis facing) = (player.GlobalPosition, player.Basis);
        float delta = (float)player.GetPhysicsProcessDeltaTime();
        var ground = new Vector3(0, 100, 0);
        using var space = new InputEventKey { PhysicalKeycode = Key.Space, Keycode = Key.Space, Pressed = true };
        Require(KeyMap.IsPressed(space, KeyMap.Jump), "The space bar must jump.");
        Box(player.GetParent(), ground + Vector3.Down * 0.5f, new Vector3(20, 1, 20));
        player.Basis = Basis.Identity;

        void Stand()
        {
            (player.GlobalPosition, player.Velocity) = (ground + Vector3.Up * 0.01f, Vector3.Zero);
            for (int i = 0; i < 10; i++) player.Walk(Vector2.Zero, delta);
            Require(player.IsOnFloor() && !player.IsJumping, "The player must stand before a jump.");
        }

        Stand();
        float floor = player.GlobalPosition.Y, apex = 0;
        double tiredness = session.State.Tiredness;
        player.Walk(Vector2.Zero, delta, jump: true);
        int ticks = 1;
        for (; player.IsJumping && ticks < 120; ticks++)
        {
            float before = player.Velocity.Y;
            apex = Math.Max(apex, player.GlobalPosition.Y - floor);
            // Asking again in the air does nothing.
            player.Walk(Vector2.Zero, delta, jump: true);
            Require(!player.IsJumping || player.Velocity.Y < before, "A second jump started in the air.");
            if (player.IsOnFloor()) break;
        }
        GD.Print($"player_jump apex_m={apex:F3} seconds={ticks * delta:F3}");
        Require(apex is > 0.3f and < 0.45f && ticks * delta is > 0.45f and < 0.7f && player.IsOnFloor() && !player.IsJumping &&
            Math.Abs(player.GlobalPosition.Y - floor) < 0.01f && session.State.Tiredness == tiredness, "The player did not jump and land.");

        // Two metres do nothing; four hurt.
        session.Tick(0, sneak: false);
        double health = session.State.Health;
        Fall(2);
        Require(session.State.Health == health, "A fall of two metres must not hurt.");
        Fall(4);
        Require(health - session.State.Health is > 0.2 and < 0.5, $"A fall of four metres took {health - session.State.Health:F2}.");
        session.State.Health = health;

        void Fall(float meters)
        {
            Stand();
            player.GlobalPosition += Vector3.Up * meters;
            for (int i = 0; i < 120; i++) player.Walk(Vector2.Zero, delta);
        }

        // The highest ledge passed, taking off at any distance from it, walking or running.
        float walked = Highest(false), jumped = Highest(true);
        GD.Print($"player_jump_ledge walked_m={walked:F2} jumped_m={jumped:F2}");
        Require(walked < 0.3f && jumped is >= 0.4f and < 0.6f, "A jump must pass a low ledge and nothing like a fence.");

        float Highest(bool jump)
        {
            float highest = 0;
            for (int centimeters = 20; centimeters <= 100; centimeters++)
            {
                float height = centimeters / 100f;
                StaticBody3D ledge = Box(player.GetParent(), ground + new Vector3(0, height / 2, -2.5f), new Vector3(4, height, 2));
                bool passed = false;
                for (float from = 0.1f; !passed && from < 1.6f; from += 0.1f)
                    foreach (bool run in new[] { false, true })
                    {
                        Stand();
                        player.GlobalPosition += Vector3.Forward * (1.5f - RoomPlayer.RadiusMeters - from);
                        bool asked = false;
                        for (int i = 0; i < 100 && !passed; i++)
                        {
                            player.Walk(Vector2.Up, delta, run, jump: jump && !asked);
                            asked = true;
                            passed = player.IsOnFloor() && player.GlobalPosition.Y > floor + height - 0.02f;
                        }
                        if (passed) break;
                    }
                ledge.Free();
                if (passed) highest = height;
            }
            return highest;
        }

        (player.GlobalPosition, player.Basis, player.Velocity) = (spawn, facing, Vector3.Zero);
        // A window stops the player: the engine then gives it neither the key nor a step.
        session.ToggleInventory();
        Require(session.Items.Visible && !player.CanProcess(), "No jump may start with a window open.");
        session.ToggleInventory();
        Require(!session.Items.Visible && player.CanProcess(), "The window did not release the player.");

        static StaticBody3D Box(Node parent, Vector3 center, Vector3 size)
        {
            var body = new StaticBody3D { Position = center, CollisionLayer = RoomGeometry.SolidLayers };
            body.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = size } });
            parent.AddChild(body);
            return body;
        }
    }

    // ENG-33 D1-AB: death without a fight. Full hunger takes a third of the health per hour (player_stat.bin), so four game hours end it;
    // the session then shows the death screen, stops the player and refuses a save. Last step of the check: the game is over.
    private static void CheckDeath(RoomView view, RoomScriptServices services, PlayerSession session)
    {
        Combat combat = services.World?.Quests?.Combat ?? throw new InvalidOperationException("The check needs the quests.");
        QuestWorld quests = services.World!.Quests!;
        PlayerState state = session.State;
        session.Refresh();
        Require(!combat.IsPlayerDead && !session.Death.Visible && state.Health > 0.5, "The player must be alive before the death check.");
        state.Health = 1;
        state.Hunger = 1;
        view.AdvanceFrame(240.0 / GameClock.GameMinutesPerRealSecond);
        session.Refresh();
        GD.Print($"player_death_check health={F(state.Health)} dead={combat.IsPlayerDead} cause={combat.DeathCause} menu={string.Join(',', session.Death.Entries)} " +
            $"load_enabled={session.Death.CanLoad}");
        Require(state.Health == 0 && combat.IsPlayerDead && combat.DeathCause == "stats", "Starvation did not kill the player.");
        // ENG-47b: the fall first (danko_death.mot, 3.3 s), then the menu.
        Require(session.Ending.IsPlaying && session.IsOver && !session.Death.Visible && session.Ending.Camera is { Current: true }, "The player did not fall.");
        Vector3 eye = session.Ending.Camera!.GlobalPosition;
        for (int i = 0; i < 60; i++) session.Tick(0.05, sneak: false);
        Require(session.Ending.Darkness > 0.99f && eye.Y - session.Ending.Camera.GlobalPosition.Y > 1, "The eye must reach the floor in the dark.");
        for (int i = 0; i < 10; i++) session.Tick(0.05, sneak: false);
        // ENG-54: the scene of the masks and its four shots, before the menu.
        Require(session.Ending.Masks is { CurrentCut: -1 } && !session.Death.Visible, "The scene of the masks must follow the fall.");
        var shots = new HashSet<int>();
        for (double each = 0; each < DeathScene.Death.Seconds - 0.3; each += 0.2)
        {
            session.Tick(0.2, sneak: false);
            if (session.Ending.Masks is { CurrentCut: >= 0 } masks) shots.Add(masks.CurrentCut);
        }
        Require(shots.SetEquals([0, 1, 2, 3]) && !session.Death.Visible, $"The scene of the masks must show its four shots, not {string.Join(',', shots)}.");
        session.Tick(0.5, sneak: false);
        Require(session.Ending.Masks == null, "The scene of the masks must end.");
        Require(session.Death.Visible && !session.Death.IsChoosing && session.Death.Entries.Contains("loadgame"), "The main menu did not return after the death.");
        Require(session.Death.CanLoad == SaveSlots.Any(Path.GetDirectoryName(RoomView.QuickSavePath)!), "The load button must follow the saved games.");
        Require(session.GetParent().FindChildren("*", nameof(CharacterBody3D), true, false).OfType<RoomPlayer>().Single().ProcessMode == Node.ProcessModeEnum.Disabled &&
            Input.MouseMode == Input.MouseModeEnum.Visible, "The player must be stopped with the mouse free.");
        Require(quests.Find("player_death")?.ScriptName == "play_death_danko.bin" &&
            quests.Requests.Count(line => line == "player: SignalDeath cause=stats") == 1 &&
            quests.Requests.Contains("player_death: GameOver gameover.xml"), "The death was not signalled to the scripts once.");
        session.ToggleInventory();
        session.Refresh();
        Require(!session.Items.Visible && view.SaveRefusal() != null && quests.Requests.Count(line => line.StartsWith("player: SignalDeath", StringComparison.Ordinal)) == 1,
            "A dead player must not open windows, save or die twice.");
    }

    /// <summary>The same session in the town, after a scene change from a house with the lantern lit (ENG-33 D1-P): it is the one
    /// session of the game, the lantern is still lit on the same camera, the HUD follows the clock, the crouch eases down and the
    /// sleep window sleeps six hours. Call it with the player standing in the town and the lantern lit in the house just left.</summary>
    internal static void CheckTown(RoomView view, PlayerSession session, GameClock clock)
    {
        RoomPlayer player = view.TownPlayer ?? throw new InvalidOperationException("The player is not in the town.");
        Camera3D camera = session.GetViewport().GetCamera3D();
        Require(view.GetChildren().OfType<PlayerSession>().Count() == 1 && session.GetParent() == view && camera.GetParent() == player,
            "There must be one session for the whole game, on the player's camera.");

        // The lantern lit in the house is still lit, on the same camera, and costs one unit when lit again.
        session.Tick(1.0 / 60, sneak: false);
        Require(session.Gear.IsLanternOn && session.Lantern is { Visible: true } light && light.GetParent() == camera,
            "The lantern lit in the house went out on the scene change.");
        int kerosene = session.Gear.Kerosene;
        Require(!session.ToggleLantern() && !session.Lantern!.Visible, "The lantern did not go out in the town.");
        Require(session.ToggleLantern() && session.Lantern!.Visible && session.Gear.Kerosene == kerosene - 1,
            "Lighting the lantern in the town must take one kerosene unit.");
        Require(!session.ToggleLantern(), "The lantern did not go out again.");

        // The lantern burns what the bag holds, so kerosene that is bought or found stays (ENG-150).
        int held = session.Inventory.Count("kerosene");
        Require(held == session.Gear.Kerosene && session.Inventory.Add("kerosene", 3), "The bag and the lantern count different kerosene.");
        session.Tick(1.0 / 60, sneak: false);
        Require(session.Inventory.Count("kerosene") == held + 3 && session.Gear.Kerosene == held + 3, "Kerosene that the player gained was lost.");
        Require(session.Inventory.Remove("kerosene", 3), "The added kerosene did not come out.");

        CheckLights(view, session);

        // The HUD follows the clock outside.
        session.Refresh();
        string before = PlayerHud.FormatClock(clock);
        view.AdvanceFrame(10.0 / GameClock.GameMinutesPerRealSecond);
        session.Refresh();
        Require(PlayerHud.FormatClock(clock) != before, "The clock did not run in the town.");
        GD.Print($"player_town_hud from=\"{before}\" to=\"{PlayerHud.FormatClock(clock)}\" money={session.State.Money}");

        CheckCrouch(session);

        // The sleep window opens, freezes the player and wakes at the same clock as in a house.
        PlayerSleepWindow window = session.Window;
        session.OpenWindow();
        Require(window.Visible && player.ProcessMode == Node.ProcessModeEnum.Disabled && window.HoursText == "6",
            "The sleep window must open in the town and freeze the player.");
        TimeSpan start = clock.Elapsed;
        window.Press("sleep");
        int frames = 0;
        while (window.Visible && frames < 2000)
        {
            session.Tick(1.0 / 60, sneak: false);
            frames++;
        }
        TimeSpan slept = clock.Elapsed - start;
        GD.Print($"player_town_sleep frames={frames} slept_h={slept.TotalHours:F4} time={clock.TimeOfDay:HH:mm} day={clock.Day}");
        Require(frames is >= 539 and <= 541 && slept == TimeSpan.FromHours(6) && !session.State.IsSleeping &&
            player.ProcessMode == Node.ProcessModeEnum.Inherit, "Six hours must pass in nine real seconds in the town, and release the player.");
        GD.Print("Player town check passed.");
    }

    private static string F(double value) => value.ToString("0.0000", CultureInfo.InvariantCulture);

    private static void CheckCrouch(PlayerSession session)
    {
        Camera3D camera = session.GetViewport().GetCamera3D();
        float standing = camera.Position.Y;
        for (int i = 0; i < 3; i++) session.Tick(1.0 / 60, sneak: true);
        Require(session.Gear.EyesCoefficient > 0.8 && camera.Position.Y < standing, "The crouch must ease down, not jump.");
        for (int i = 0; i < 20; i++) session.Tick(1.0 / 60, sneak: true);
        float crouched = camera.Position.Y;
        GD.Print($"player_crouch standing_m={standing:F4} crouched_m={crouched:F4} ratio={crouched / standing:F4}");
        Require(Math.Abs(crouched - standing * PlayerGear.CrouchCoefficient) < 0.0005f, "Crouched eye height is not 0.8 of standing.");
        for (int i = 0; i < 20; i++) session.Tick(1.0 / 60, sneak: false);
        Require(Math.Abs(camera.Position.Y - standing) < 0.0005f, "The eyes did not rise after releasing the crouch.");
    }

    private static void CheckLights(RoomView view, PlayerSession session)
    {
        LightPanel panel = session.Lights ?? throw new InvalidOperationException("A debug build must have the light sliders.");
        TownEnvironment town = view.GetTree().GetFirstNodeInGroup(TownEnvironment.GroupName) as TownEnvironment ??
            throw new InvalidOperationException("The town has no environment in the tree.");
        for (int i = 0; i < panel.Sliders.Count; i++) panel.Sliders[i].Value = 0.5 + 0.25 * i;
        panel.Apply();
        Require(town.Tuning == new LightTuning(0.5f, 0.75f, 1, 1.25f, 1.5f, 1.75f, 2), "The sliders must reach the town in order.");

        // The sky preview waits for the slider to rest, and never moves the game clock.
        TownWeather weather = town.Weather ?? throw new InvalidOperationException("The town has no weather.");
        double hours = weather.Hours;
        panel.Hour.Value = 23;
        Require(weather.Preview.HourOfDay == null, "The hour must wait until the slider rests.");
        panel.ApplyHour();
        panel.SkyButtons[^1].EmitSignal(BaseButton.SignalName.Pressed);
        Require(weather.Hours == hours && weather.SkyHours % 24 == 23 && weather.Current.RainLevel == 1,
            "The sky must show the chosen hour and rain without moving the clock.");
        GD.Print($"player_light_panel {panel.Describe()}");
        panel.Reset();
        panel.Apply();
        Require(town.Tuning == new LightTuning() && weather.Preview == default, "Reset must restore the committed lights and the world's sky.");
    }

    private static void CheckLantern(PlayerSession session)
    {
        PlayerState state = session.State;
        Require(session.Lantern == null || !session.Lantern.Visible, "The lantern must start dark.");
        Require(session.ToggleLantern() && session.Lantern is { Visible: true } light && session.Gear.Kerosene == state.Kerosene - 1,
            "Lighting the lantern must take one kerosene unit.");
        Color color = session.Lantern!.LightColor;
        Require(color.IsEqualApprox(PlayerSession.LanternFlame) && session.Lantern.LightEnergy > 0, "The lantern must burn with its flame colour.");
        for (int i = 0; i < 660; i++)
        {
            session.Tick(1.0 / 60, sneak: false);
            Require(session.Gear.Flicker is >= PlayerGear.FlickerMin and <= PlayerGear.FlickerMax, "Flicker out of range.");
        }
        GD.Print($"player_lantern colour=({color.R:F4},{color.G:F4},{color.B:F4}) energy={session.Lantern.LightEnergy:F3} " +
            $"kerosene={session.Gear.Kerosene} after_11s");
        Require(session.Gear.IsLanternOn && session.Gear.Kerosene == state.Kerosene - 3, "Eleven lit seconds must cost two more units.");
        Require(!session.ToggleLantern() && !session.Lantern.Visible, "The lantern did not go out.");
        // Kerosene is one stack of 30 here; 29 units remain after lighting plus the burn.
    }

    // ENG-80: the Bachelor has the detector from the start, with one lens and a full charge.
    private static void CheckFinder(PlayerSession session)
    {
        Plaguefinder finder = session.Gear.Finder;
        Require(finder is { Level: 1, Charge: 100, IsOn: false } && session.Hud.FinderLevel == 0, "The detector must start charged and off.");
        Require(session.ToggleFinder() && finder.Charge == 95 && session.Hud.FinderLevel == 1 && Math.Abs(session.Hud.FinderCharge - 0.95f) < 0.001f,
            "Turning the detector on must show one lit part and take five points.");
        for (int i = 0; i < 630; i++) session.Tick(1.0 / 60, sneak: false);
        Require(finder is { IsOn: true, Charge: 85 } && Math.Abs(session.Hud.FinderCharge - 0.85f) < 0.001f, $"Ten seconds on must take ten points: {finder.Charge}.");
        Require(!session.ToggleFinder() && session.Hud.FinderLevel == 0, "The detector did not turn off.");
        for (int i = 0; i < 630; i++) session.Tick(1.0 / 60, sneak: false);
        Require(finder.Charge == 88, $"Ten seconds off must give three points back: {finder.Charge}.");
        GD.Print($"player_finder level={finder.Level} charge={finder.Charge}");
    }

    private static void CheckSleep(RoomView view, RoomScriptServices services, PlayerSession session, GameClock clock)
    {
        ObjectRoom room = services.Objects!;
        Vector3 eye = session.GetViewport().GetCamera3D().GlobalPosition;
        foreach (ObjectNatives item in room.Objects.Where(o => o.Name is not ("icot_eva@door1" or "NPC_Eva" or "icot_eva_door")))
        {
            if (!services.Use(item.Name, eye)) continue;
            session.AfterUse(room);
            if (session.Window.Visible)
            {
                GD.Print($"player_sleep_opened_by={item.Name}");
                break;
            }
        }
        PlayerSleepWindow window = session.Window;
        Require(window.Visible, "No scripted object opened the sleep window.");
        PlayerState state = session.State;
        string[] labels = ["Health", "Immunity", "Hunger", "Exhaustion", "Infection"];
        string[] names = ["health", "immunity", "hunger", "tiredness", "infection"];
        for (int i = 0; i < 5; i++)
            Require(window.StatLabel(names[i] + "_text") == labels[i], $"Unexpected label {names[i]}.");
        float[] widths = [.. window.BarWidths];
        GD.Print($"player_window time=\"{window.TimeText}\" hours={window.HoursText} bars_px={string.Join('/', widths.Select(w => w.ToString("F1", CultureInfo.InvariantCulture)))} " +
            $"progress_px={window.ProgressFill:F1}");
        Require(window.TimeText == $"{clock.TimeOfDay.Hour} : {clock.TimeOfDay.Minute:00} Day {clock.Day}" && window.HoursText == "6",
            "Unexpected sleep window time or hour box.");
        // Capture 18 has the interface mod, whose bars are twice as wide as the original's (ENG-180).
        float scale = widths[0] / 408;
        Require((Math.Abs(scale - 1) < 0.001f || Math.Abs(scale - 0.5f) < 0.001f) && Math.Abs(widths[1] - 204 * scale) < 4 * scale &&
            widths[2] < 16 * scale && widths[3] < 24 * scale && widths[4] == 0,
            "The bars do not match capture 18.");

        window.Press("button_minus");
        Require(window.HoursText == "5", "The minus button did not lower the hours.");
        window.Press("button_plus");
        window.Press("button_plus");
        Require(window.HoursText == "6", "The plus button went past six.");

        TimeSpan start = clock.Elapsed;
        double hunger = state.Hunger;
        window.Press("sleep");
        Require(state.IsSleeping && window.ShowsStop, "Pressing the button must start the sleep.");
        int frames = 0;
        while (window.Visible && frames < 2000)
        {
            session.Tick(1.0 / 60, sneak: false);
            frames++;
        }
        TimeSpan slept = clock.Elapsed - start;
        GD.Print($"player_sleep frames={frames} real_s={frames / 60.0:F2} slept_h={slept.TotalHours:F4} time={clock.TimeOfDay:HH:mm} day={clock.Day} " +
            $"health={F(state.Health)} immunity={F(state.Immunity)} hunger={F(state.Hunger)} exhaustion={F(state.Tiredness)} infection={F(state.Disease)}");
        Require(!window.Visible && !state.IsSleeping, "The window must close when the sleep ends.");
        // Six hours at 200 times the clock rate take nine real seconds.
        Require(frames is >= 539 and <= 541 && slept == TimeSpan.FromHours(6), "Six hours must pass in nine real seconds, exactly.");
        Require(state.Tiredness == 0 && Math.Abs(state.Hunger - hunger - 0.25) < 0.001 && state.Health == 1 && state.Disease == 0 &&
            Math.Abs(state.Immunity - 0.5) < 0.01, "Stats after six hours of sleep differ from the script's rates.");

        // Pressing the button again stops a sleep early. One real second sleeps 200/300 hour.
        session.OpenWindow();
        window.Press("sleep");
        TimeSpan before = clock.Elapsed;
        for (int i = 0; i < 60; i++) session.Tick(1.0 / 60, sneak: false);
        window.Press("sleep");
        Require(!window.Visible && !state.IsSleeping, "The second press must stop the sleep and close the window.");
        Require(Math.Abs((clock.Elapsed - before).TotalHours - 2.0 / 3) < 0.001, "One second of sleep must be 200/300 hour.");
        GD.Print($"player_sleep_stop slept_h={(clock.Elapsed - before).TotalHours:F4}");
    }

    // The constants of PlayerState, PlayerGear and PlayerSleep against the instruction stream of the original scripts.
    private static void CheckScriptConstants(string directory)
    {
        using var scripts = VfsArchive.Open(Path.Combine(directory, "Scripts.vfs"), useCp1251: true);
        List<float> Floats(string name, out List<(float, float, float)> vectors)
        {
            int budget = ScriptReader.MaxSize;
            ScriptData script = ScriptReader.Parse(RoomBuilder.Read(scripts, scripts.GetEntry(name), ScriptReader.MaxSize, ref budget));
            var values = new List<float>();
            vectors = [];
            foreach (ScriptInstruction instruction in script.Instructions)
            {
                byte[] bytes = [.. instruction.Operands];
                switch (instruction.Opcode)
                {
                    case 19: values.Add(BinaryPrimitives.ReadSingleLittleEndian(bytes)); break;
                    case 3 when bytes.Length == 8: values.Add(BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(4))); break;
                    case 22 when bytes.Length == 12:
                        vectors.Add((BinaryPrimitives.ReadSingleLittleEndian(bytes), BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(4)),
                            BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(8))));
                        break;
                    case 10 when bytes.Length == 8: values.Add(BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(4))); break;
                }
            }
            return values;
        }

        List<float> stat = Floats("player_stat.bin", out _);
        float[] expected =
        [
            PlayerState.HungerPerHour, PlayerState.ImmunityRisePerHour, PlayerState.ImmunityFallPerHour, PlayerState.TirednessPerHour,
            -PlayerState.RestPerHour, PlayerState.EarlyDiseasePerHour, PlayerState.LateDiseasePerHour, PlayerState.DiseaseHealthPerHour,
            PlayerState.StarvationHealthPerHour, PlayerState.ExhaustionHealthPerHour, (float)PlayerSleep.ClockFactor, 0.001f, 1f / 3, 0.5f
        ];
        foreach (float value in expected)
            Require(stat.Contains(value), $"player_stat.bin has no float {value.ToString("R", CultureInfo.InvariantCulture)}.");
        // Both infection thresholds and the three damage terms appear as the script's own pairs.
        Require(stat.Count(v => v == PlayerState.HungerPerHour) == 2 && stat.Count(v => v == PlayerState.DiseaseHealthPerHour) == 2,
            "player_stat.bin repeats 1/24 and 1/6 exactly twice.");

        List<float> eyes = Floats("player_eyes_height.bin", out _);
        Require(eyes.Contains(PlayerGear.CrouchCoefficient) && eyes.Contains(PlayerGear.CoefficientPerSecond), "Eye constants differ.");

        List<float> lantern = Floats("player_flashlight.bin", out var vectors);
        Require(lantern.Contains(PlayerGear.FlickerMin) && lantern.Contains(PlayerGear.FlickerMax) &&
            lantern.Contains(PlayerGear.FlickerIntervalMin) && lantern.Contains(PlayerGear.FlickerIntervalMax), "Flicker constants differ.");
        var (red, green, blue) = PlayerGear.LanternColor;
        Require(vectors is [(var r, var g, var b)] && r == red && g == green && b == blue, "The lantern colour differs.");

        List<float> dream = Floats("ui_dream.bin", out _);
        Require(dream.Contains(PlayerSleep.MaxHours) && dream.Contains((float)PlayerSleep.ClockFactor), "Sleep window constants differ.");
        GD.Print($"player_script_constants stat_floats={stat.Count} eyes_floats={eyes.Count} lantern_floats={lantern.Count} dream_floats={dream.Count} all_match=True");
    }
}
#endif
