#if IMPORTED_SCENE
using Godot;
using OpenPathologic.Runtime;

namespace OpenPathologic.Godot;

/// <summary>The menus (<c>menu-check</c>): the entries of the original, which of them can be used, who of the three starts a
/// game, that Escape stops the game, saves, lists, loads and changes the settings, and that "New game" over a game or after the
/// death opens the theatre too.</summary>
internal static class MenuCheck
{
    // Kept across the scene starts of this run.
    private static bool _hasTriedPause;

    /// <summary>Returns true when the check goes on in the scene that starts next.</summary>
    internal static async Task<bool> Run(RoomView view, PlayerSession session, string directory)
    {
        if (RoomView.IsNewGamePending)
        {
            if (!_hasTriedPause) CheckStartedAgain(view);
            await CheckNewGame(view, directory, Protagonist.Bachelor);
            if (_hasTriedPause)
            {
                GD.Print("Menu check passed.");
                return false;
            }
            _hasTriedPause = true;
            session.Death.Open();
            return Require(session.Death.Press("newgame") && RoomView.IsNewGamePending, "New game after the death must start again.");
        }
        string folder = Path.Combine(Path.GetTempPath(), $"openpathologic-menu-{Guid.NewGuid():N}");
        try
        {
            CheckMain(view, directory, folder, isDemo: false);
            CheckMain(view, directory, folder, isDemo: true);
            await CheckHall(view, directory, folder);
            CheckPage(view, directory);
            CheckIntro(view, directory);
            await CheckPause(view, session, directory, folder);
        }
        finally
        {
            view.GetTree().Paused = false;
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
        // The new game takes the view out of the tree.
        SceneTree tree = view.GetTree();
        // For the scene that starts next.
        GameSettings settings = GameSettings.Of(tree)!;
        settings.Apply(VideoQuality.Presets[^1].Set(settings.Values));
        return Require(session.OpenPause() && session.Pause.Press("newgame") && !tree.Paused && RoomView.IsNewGamePending,
            "New game over a game must start again.");
    }

    // A load and a new game build the scene again: what it brings must take the quality in use.
    private static void CheckStartedAgain(RoomView view)
    {
        GameSettings settings = GameSettings.Of(view.GetTree())!;
        Light3D[] lamps = [.. view.FindChildren("*", "OmniLight3D", owned: false).OfType<Light3D>()];
        WorldEnvironment[] airs = [.. view.FindChildren("*", "WorldEnvironment", owned: false).OfType<WorldEnvironment>()];
        Require(VideoQuality.PresetOf(settings.Values) == "Low" && lamps.Length > 0 && lamps.All(lamp => lamp.DistanceFadeEnabled) &&
            airs.Length > 0 && airs.All(air => !air.Environment.SsaoEnabled), "The scene that started again did not take the low preset.");
        settings.Apply(new SettingValues());
        Require(lamps.All(lamp => !lamp.DistanceFadeEnabled), "The scene that started again did not go back to the high preset.");
    }

    // The next start: the theatre, the choice, the introduction and then the game.
    internal static async Task CheckNewGame(RoomView view, string directory, Protagonist hero)
    {
        bool pending = RoomView.IsNewGamePending;
        Task start = view.ShowMenu(directory);
        MainMenu menu = view.GetChildren().OfType<MainMenu>().Single();
        if (!pending) Require(menu.Press("newgame"), "The menu must offer a new game.");
        IntroHall hall = view.GetChildren().OfType<IntroHall>().Single();
        Require(!menu.Visible && !hall.IsOver && !RoomView.IsNewGamePending, "New game must open the theatre.");
        hall.Leave();
        Require(menu.Visible && menu.IsChoosing && menu.Press(hero.Key), $"The theatre must allow choosing {hero.Key}.");
        using var press = new InputEventKey { Keycode = Key.Space, Pressed = true };
        for (int i = 0; i < 10 && !view.GetChildren().OfType<IntroPage>().Any(); i++) await view.ToSignal(view.GetTree(), SceneTree.SignalName.ProcessFrame);
        Require(!start.IsCompleted && !view.GetChildren().OfType<IntroFilm>().Any(), $"The page for {hero.Key} must follow the choice.");
        view.GetChildren().OfType<IntroPage>().Single()._Input(press);
        for (int i = 0; i < 10 && !view.GetChildren().OfType<IntroFilm>().Any(); i++) await view.ToSignal(view.GetTree(), SceneTree.SignalName.ProcessFrame);
        Require(!start.IsCompleted, "The introduction must follow the page.");
        view.GetChildren().OfType<IntroFilm>().Single()._Input(press);
        for (int i = 0; i < 10 && !start.IsCompleted; i++) await view.ToSignal(view.GetTree(), SceneTree.SignalName.ProcessFrame);
        Require(start.IsCompletedSuccessfully, "The game must follow the introduction.");
    }

    private static async Task CheckPause(RoomView view, PlayerSession session, string directory, string folder)
    {
        SceneTree tree = view.GetTree();
        Require(session.OpenPause() && tree.Paused && session.Pause.Visible && !session.OpenPause(), "Escape must open one menu and stop the game.");
        Require(session.Pause.Entries.SequenceEqual(["continue", "newgame", "loadgame", "savegame", "gameoptions", "quitgame"]),
            $"Unexpected entries over the game: {string.Join(',', session.Pause.Entries)}.");
        session.Pause.Back();
        Require(!tree.Paused && !session.Pause.Visible, "Escape again must go back to the game.");

        // The same menu over a folder of its own, with real saves of this game.
        string? loaded = null;
        int continued = 0;
        var menu = new MainMenu(new PlayerArt(directory), folder, inGame: true) { Saving = path => view.Save(path, Picture()) };
        view.AddChild(menu);
        menu.Loading = path =>
        {
            if (!File.Exists(path)) return session.Pause.Loading!(path);
            loaded = path;
            return null;
        };
        menu.Continued += () => continued++;
        menu.Open();
        Require(!menu.CanLoad && !menu.Press("loadgame") && menu.Press("savegame") && menu.Slots is { Slots: [null] }, "An empty folder must offer one empty place.");
        menu.Slots!.Pick(0);
        Require(continued == 1 && menu.Notice.Length == 0 && Directory.GetFiles(folder).Length == 2, $"The game was not saved: {menu.Notice}");
        Require(view.Save(Path.Combine(folder, SaveSlots.QuickName), null) == null, "The quick save was not written.");
        File.WriteAllText(Path.Combine(folder, "broken.json"), "{");
        File.SetLastWriteTime(Path.Combine(folder, "broken.json"), new DateTime(2020, 1, 1));

        menu.Open();
        Require(menu.Press("savegame") && menu.Slots!.Slots is [null, { IsQuick: false, Picture: not null }, { Elapsed: null }], "Saving must list the empty place first and leave the quick save out.");
        menu.Back();
        Require(menu.Slots == null && menu.Press("loadgame") && menu.Slots!.Slots is [_, _, { Elapsed: null }] && menu.Slots.Slots.Count(slot => slot!.IsQuick) == 1,
            "Loading must list every game, the newest first.");
        menu.Slots!.Pick(2);
        Require(loaded == null, "A broken file must not load.");
        int row = menu.Slots.Slots.ToList().FindIndex(slot => !slot!.IsQuick);
        Require(menu.Slots.Slots[row]!.Elapsed is { } elapsed && Math.Abs((elapsed - view.WorldHost!.Clock.Elapsed).TotalMinutes) < 1, "The list shows another game time.");
        string path = menu.Slots.Slots[row]!.Path;
        File.Move(path, path + ".away");
        tree.Paused = true;
        menu.Slots.Pick(row);
        Require(tree.Paused && loaded == null && menu.Notice == "There is no saved game.", "A refused load must keep the pause and explain why.");
        tree.Paused = false;
        File.Move(path + ".away", path);
        menu.Slots.Pick(row);
        Require(loaded == menu.Slots.Slots[row]!.Path, "The chosen game must load.");
        Require(SaveWindow.Fill("Day %d, %d:%02d", 1, 6, 5) == "Day 1, 6:05", "The game's text pattern was filled wrongly.");

        await CheckSettings(view, menu, Path.Combine(folder, "settings.cfg"));
        menu.QueueFree();
    }

    private static Image Picture() => Image.CreateEmpty(240, 180, false, Image.Format.Rgb8);

    private static async Task CheckSettings(RoomView view, MainMenu menu, string path)
    {
        SceneTree tree = view.GetTree();
        menu.Open();
        Require(!menu.Press("gameoptions"), "Without settings the entry must do nothing.");
        await CheckBrightness(view, menu, Path.Combine(Path.GetDirectoryName(path)!, "brightness.cfg"));
        await CheckFirstStart(view, Path.Combine(Path.GetDirectoryName(path)!, "first-start.cfg"));
        GameSettings settings = GameSettings.Install(tree, path);
        await view.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        Camera3D camera = view.GetViewport().GetCamera3D();
        float fov = camera.Fov;
        Require(settings.Values == new SettingValues() && settings.Values.Fov == 80 && Math.Abs(fov - settings.Values.VerticalFov) < 0.001f && fov is > 60 and < 70, "Without a file the settings must be the defaults.");
        Require(menu.Press("gameoptions") && menu.Settings is { Page: "video" }, "The settings did not open on the video page.");
        SettingsWindow window = menu.Settings!;
        Viewport root = tree.Root;
        CheckQuality(window, settings, root);
        window.Parts.MoveSlider("fov_scrollbar", 0);
        Require(settings.Values.Fov == 70 && camera.Fov < fov - 5 && window.ValueText("fov_scrollbar") == "70", "The field of view did not change at once.");
        Require(camera.Attributes is CameraAttributesPractical { DofBlurFarEnabled: true, DofBlurFarDistance: GameSettings.FarFocusMeters } && camera.Compositor == null, "What is far must be out of focus.");
        window.Parts.Toggle("dof_check");
        window.Parts.Toggle("motionblur_check");
        Require(camera.Attributes == null && camera.Compositor?.CompositorEffects.Count == 1, "The two effects of the lens did not change.");
        if (DisplayServer.GetName() != "headless")
        {
            Basis before = camera.Basis;
            window.Press("quality");
            foreach (int samples in new[] { 4, 8, 1, 2 })
            {
                Require(settings.Values.Msaa == samples, $"The picture has {settings.Values.Msaa} samples and not {samples}.");
                var blur = (MotionBlur)camera.Compositor!.CompositorEffects[0];
                int smeared = blur.Frames;
                for (int i = 1; i <= 5; i++)
                {
                    camera.Basis = before.Rotated(Vector3.Up, i * 0.02f);
                    await view.ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                }
                camera.Basis = before;
                Require(blur.Frames > smeared, $"A turn of the view must smear the picture with {samples} samples.");
                window.Next("msaa");
            }
            window.Press("video");
            string? shot = view.TakeScreenshot();
            Require(shot != null && new FileInfo(shot).Length > 0, "The screenshot was not saved.");
            File.Delete(shot!);
            // The key works with a window open too, and says so.
            string folder = Path.GetDirectoryName(shot!)!;
            string[] already = Directory.GetFiles(folder);
            Input.ParseInputEvent(new InputEventKey { PhysicalKeycode = Key.F12, Pressed = true });
            await view.ToSignal(view.GetTree(), SceneTree.SignalName.ProcessFrame);
            await view.ToSignal(view.GetTree(), SceneTree.SignalName.ProcessFrame);
            string[] made = [.. Directory.GetFiles(folder).Except(already)];
            Require(made.Length == 1, $"F12 saved {made.Length} pictures.");
            File.Delete(made[0]);
        }
        Require(window.ValueText("anisotropic_scrollbar") == "16x" && root.AnisotropicFilteringLevel == Viewport.AnisotropicFiltering.Anisotropy16X, "The texture filter must start at 16x.");
        window.Parts.MoveSlider("anisotropic_scrollbar", 0.5);
        Require(window.ValueText("anisotropic_scrollbar") == "4x" && root.AnisotropicFilteringLevel == Viewport.AnisotropicFiltering.Anisotropy4X, "The texture filter did not change.");
        window.Parts.MoveSlider("anisotropic_scrollbar", 0);
        Require(window.ValueText("anisotropic_scrollbar") == "Off" && root.AnisotropicFilteringLevel == Viewport.AnisotropicFiltering.Disabled, "The texture filter must turn off.");
        window.ToggleFullscreen();
        Require(settings.Values.Fullscreen && window.ValueText("fullscreen") == "On", "The full screen did not turn on.");
        if (DisplayServer.GetName() != "headless")
        {
            float scale = Math.Min(1, settings.Values.Height / (float)DisplayServer.ScreenGetSize().Y);
            Require(DisplayServer.WindowGetMode() == DisplayServer.WindowMode.Fullscreen && Math.Abs(root.Scaling3DScale - scale) < 0.001f, "The screen was not filled at the chosen size.");
            // Both sizes count, each once, and only for the scene: the windows are drawn at the size of the screen.
            window.Press("quality");
            window.Next(SettingsWindow.RenderScale);
            window.Next(SettingsWindow.RenderScale);
            GD.Print($"menu_fullscreen screen={DisplayServer.ScreenGetSize()} size={settings.Values.Width}x{settings.Values.Height} render_scale={settings.Values.RenderScale} drawn={root.Scaling3DScale} windows={root.GetVisibleRect().Size}");
            Require(settings.Values.RenderScale == 75 && Math.Abs(root.Scaling3DScale - scale * 0.75f) < 0.001f && root.GetVisibleRect().Size == DisplayServer.ScreenGetSize(), "The two sizes of the picture do not go together.");
            for (int i = 0; i < 3; i++) window.Next(SettingsWindow.RenderScale);
            window.Press("video");
            window.ToggleFullscreen();
            Require(DisplayServer.WindowGetMode() == DisplayServer.WindowMode.Windowed && root.Scaling3DScale == 1, "The window did not come back.");
            window.ToggleFullscreen();
        }
        // A room has both effects, and its boxes take them away.
        {
            var place = new Node3D();
            RoomBuilder.AddAmbient(place, new System.Numerics.Vector3(1, 2, 3));
            global::Godot.Environment air = place.GetChildren().OfType<WorldEnvironment>().Single().Environment;
            Require(air is { SsaoEnabled: true, GlowEnabled: true }, "A room must have the effects.");
            root.AddChild(place);
            window.Parts.Toggle("ssao_check");
            window.Parts.Toggle("bloom_check");
            Require(air is { SsaoEnabled: false, GlowEnabled: false }, "The effects of a room did not turn off.");
            window.Parts.Toggle("ssao_check");
            window.Parts.Toggle("bloom_check");
            Require(air is { SsaoEnabled: true, GlowEnabled: true }, "The effects of a room did not come back.");
            root.RemoveChild(place);
            place.Free();
        }
        window.Press("audio");
        // Each volume starts as the original's and moves its own channel only.
        (string Bar, string Bus, float First)[] volumes =
            [("master_scrollbar", "Master", 1), ("music_scrollbar", GameSettings.MusicBus, 0.45f), ("voice_scrollbar", GameSettings.VoiceBus, 0.6f), ("sounds_scrollbar", GameSettings.SoundsBus, 0.6f)];
        for (int moved = 0; moved <= volumes.Length; moved++)
        {
            for (int i = 0; i < volumes.Length; i++)
            {
                (string bar, string bus, float first) = volumes[i];
                float expected = i < moved ? 0.25f : first;
                Require(Math.Abs(AudioServer.GetBusVolumeDb(AudioServer.GetBusIndex(bus)) - Mathf.LinearToDb(expected)) < 0.01f &&
                    window.ValueText(bar) == FormattableString.Invariant($"{expected * 100:F0}%"), $"The volume of {bus} is not {expected}: {window.ValueText(bar)}.");
            }
            if (moved < volumes.Length) window.Parts.MoveSlider(volumes[moved].Bar, 0.25);
        }
        // A key that was the map's: the map is left without one, and Escape changes nothing.
        window.Press("controls");
        Require(window.ValueText(KeyMap.Shoot) == "Mouse 1" && window.ValueText(KeyMap.Jump) == "Space" &&
            window.ValueText(KeyMap.Finder) == "V" && window.ValueText(KeyMap.People) == "T" && window.ValueText(KeyMap.HandCombat) == "X" && window.ValueText(KeyMap.Diary) == "Q , J", $"Unexpected keys: {window.ValueText(KeyMap.Shoot)}.");
        Pick(window, KeyMap.Use, Key.M);
        Pick(window, KeyMap.Flashlight, Key.Escape);
        Require(window.ValueText(KeyMap.Use) == "M" && window.ValueText(KeyMap.Map).Length == 0 && window.ValueText(KeyMap.Flashlight) == "F" && window.Picking == null, "The keys did not change.");
        Require(Does(Key.M, KeyMap.Use) && !Does(Key.E, KeyMap.Use) && !Does(Key.M, KeyMap.Map) && Does(Key.F, KeyMap.Flashlight), "The new key is not in use.");
        Pick(window, KeyMap.Finder, Key.B);
        Pick(window, KeyMap.People, Key.V);
        Require(Does(Key.B, KeyMap.Finder) && Does(Key.V, KeyMap.People) && !Does(Key.V, KeyMap.Finder) && !Does(Key.T, KeyMap.People), "The detector and the list did not take their new keys.");
        window.Press("cancel");
        await view.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        Require(menu.Settings == null && settings.Values == new SettingValues() && Does(Key.E, KeyMap.Use) && Does(Key.M, KeyMap.Map) && Math.Abs(camera.Fov - fov) < 0.001f && !File.Exists(path), "Cancel must take everything back.");

        menu.Press("gameoptions");
        menu.Settings!.Press("controls");
        menu.Settings.Parts.Toggle("invert_mouse_check");
        Pick(menu.Settings, KeyMap.Sneak, Key.Shift);
        using (var click = new InputEventMouseButton { ButtonIndex = MouseButton.Middle, Pressed = true })
        {
            menu.Settings.Picking = KeyMap.Inventory;
            menu.Settings._Input(click);
        }
        Require(!KeyMap.IsFree(Key.Shift), "Shift still runs.");
        menu.Settings.Press("video");
        menu.Settings.Press("quality");
        for (int i = 0; i < 3; i++) menu.Settings.Next(SettingsWindow.SunShadows);
        for (int i = 0; i < 3; i++) menu.Settings.Next(SettingsWindow.LampShadows);
        menu.Settings.Next(SettingsWindow.Grass);
        menu.Settings.Next(SettingsWindow.RenderScale);
        Require(menu.Settings.ValueText(SettingsWindow.FrameLimit) == "Off" && Engine.MaxFps == 0, "The game must start without a frame limit of its own.");
        menu.Settings.Next(SettingsWindow.FrameLimit);
        menu.Settings.Next(SettingsWindow.FrameLimit);
        Require(menu.Settings.ValueText(SettingsWindow.FrameLimit) == "60" && Engine.MaxFps == 60, "The frame limit is not in use.");
        menu.Settings.Press("video");
        menu.Settings.Parts.MoveSlider("gamma_scrollbar", 1);
        menu.Settings.Parts.MoveSlider("anisotropic_scrollbar", 0.75);
        menu.Settings.ToggleFullscreen();
        menu.Settings.Press("apply");
        SettingValues kept = settings.Values;
        Require(kept is { InvertMouse: true, SunShadows: QualityLevel.Off, LampShadows: QualityLevel.Off, Grass: QualityLevel.Medium, RenderScale: 85, FrameLimit: 60, Gamma: 1.25f, Anisotropy: 8, Fullscreen: true, Keys: "sneak=Shift;inventory=Mouse3" } && tree.Root.PositionalShadowAtlasSize == 0, "The changes were not in use.");
        tree.Root.RemoveChild(settings);
        settings.Free();
        GameSettings again = GameSettings.Install(tree, path);
        await view.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        Require(again.Values == kept, "The kept settings were not read again.");
        await CheckFiles(view, again);
        Require(KeyMap.Clean("use=Nothing,Escape,G;other=A;map=Mouse99;;=") == "use=G;map=", "A damaged list of keys must keep what it can.");
        // Space given away before the jump had it stays where the player put it.
        Require(KeyMap.Names("use=Space", KeyMap.Jump).Length == 0 && KeyMap.Clean("use=Space") == "use=Space;jump=", "The jump must not share a key the player chose.");
        again.Apply(new SettingValues());
        GamepadCheck.Run(view, menu, again);
        CheckHints(view, menu, again, path);
        again.Apply(new SettingValues());
        Require(KeyMap.IsFree(Key.Shift), "The first keys did not come back.");
        GD.Print($"menu_settings kept={kept}");
    }

    // ENG-173: the page of the first start shows once, keeps what is chosen, and works on the scene.
    private static async Task CheckBrightness(RoomView view, MainMenu menu, string path)
    {
        SceneTree tree = view.GetTree();
        var place = new Node3D();
        RoomBuilder.AddAmbient(place, new System.Numerics.Vector3(1, 2, 3));
        global::Godot.Environment air = place.GetChildren().OfType<WorldEnvironment>().Single().Environment;
        tree.Root.AddChild(place);
        GameSettings settings = await Install();
        menu.AskBrightness(settings);
        BrightnessPage page = menu.Brightness!;
        Require(page != null && !menu.Press("newgame"), "The first start must ask for the brightness.");
        Require(air.AdjustmentColorCorrection == null, "The picture must start as it is made.");
        page!.Move(BrightnessPage.Gamma, 1);
        page.Move(BrightnessPage.White, 0.5f);
        Require(settings.Values is { Gamma: 1.25f, White: 0.75f } && air.AdjustmentColorCorrection is GradientTexture1D { Gradient: { } curve } &&
            curve.Colors[0].R == 0 && Math.Abs(curve.Colors[^1].R - 0.75f) < 0.001f && Math.Abs(curve.Colors[16].R - 0.75f * MathF.Pow(0.5f, 0.8f)) < 0.001f, "The scene does not follow the bars.");
        page.Reset();
        Require(settings.Values is { Gamma: 1, White: 1 } && air.AdjustmentColorCorrection == null, "The first picture did not come back.");
        page.Move(BrightnessPage.White, 0.5f);
        page.Accept();
        await view.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        SettingValues kept = settings.Values;
        Require(menu.Brightness == null && kept is { White: 0.75f, AskedBrightness: true }, "The page did not close with its values.");
        Remove(settings);
        settings = await Install();
        menu.AskBrightness(settings);
        Require(settings.Values == kept && menu.Brightness == null, "The brightness must be kept and asked for once.");
        // From the options: Escape leaves the page first, without its changes.
        menu.Press("gameoptions");
        menu.Settings!.Press("quality");
        menu.Settings.OpenBrightness();
        menu.Settings.BrightnessPage!.Move(BrightnessPage.White, 0);
        Require(settings.Values.White == 0.5f, "The page of the options does not work.");
        menu.Back();
        Require(menu.Settings is { BrightnessPage: null, Page: "quality" } && settings.Values == kept, "Escape must take the page back and stay in the options.");
        menu.Back();
        await view.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        Remove(settings);
        tree.Root.RemoveChild(place);
        place.Free();
        File.Delete(path);

        async Task<GameSettings> Install()
        {
            GameSettings installed = GameSettings.Install(tree, path);
            await view.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            return installed;
        }

        void Remove(GameSettings installed)
        {
            tree.Root.RemoveChild(installed);
            installed.Free();
        }
    }

    // The preset of the very first start, with a file of its own (ENG-145).
    private static async Task CheckFirstStart(RoomView view, string path)
    {
        SceneTree tree = view.GetTree();
        const RenderingDevice.DeviceType integrated = RenderingDevice.DeviceType.IntegratedGpu;
        foreach (RenderingDevice.DeviceType card in Enum.GetValues<RenderingDevice.DeviceType>().Where(card => card != RenderingDevice.DeviceType.Max))
            Require(GameSettings.StartsLow(card, hasFile: false) == (card == integrated) && !GameSettings.StartsLow(card, hasFile: true), $"The wrong first preset for {card}.");

        SettingValues low = VideoQuality.Presets[2].Set(new SettingValues());
        SettingValues first = await Start(integrated, settings => { });
        Require(first == low && VideoQuality.PresetOf(first) == "Low" && File.Exists(path), "The first start on an integrated card must be low and kept.");
        Require(await Start(integrated, settings => { }) == low, "The kept low preset was not read again.");
        SettingValues own = VideoQuality.Presets[0].Set(low) with { Fov = 90 };
        await Start(integrated, settings =>
        {
            settings.Apply(own);
            settings.Save();
        });
        Require(await Start(integrated, settings => { }) == own, "The second start must keep what the player chose.");

        // A file with almost nothing in it is still the player's.
        const string old = "[settings]\n\nfov=90\n";
        File.WriteAllText(path, old);
        Require(await Start(integrated, settings => { }) == new SettingValues() with { Fov = 90 } && File.ReadAllText(path) == old, "An existing file must not be touched.");
        File.Delete(path);
        Require(await Start(RenderingDevice.DeviceType.DiscreteGpu, settings => { }) == new SettingValues() && !File.Exists(path), "Another card must start high, as before.");
        Require(await Start(RenderingDevice.DeviceType.Other, settings => { }) == new SettingValues() && !File.Exists(path), "A check must not depend on the card.");
        GD.Print($"menu_first_start card={RenderingServer.GetVideoAdapterType()} integrated_preset={VideoQuality.PresetOf(first)}");

        async Task<SettingValues> Start(RenderingDevice.DeviceType card, Action<GameSettings> use)
        {
            GameSettings settings = GameSettings.Install(tree, path, card);
            await view.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            SettingValues values = settings.Values;
            use(settings);
            tree.Root.RemoveChild(settings);
            settings.Free();
            return values;
        }
    }

    // Each line of the quality page and each preset, on the page, in the viewport and on what a town has.
    private static void CheckQuality(SettingsWindow window, GameSettings settings, Viewport root)
    {
        float fullScale = root.Scaling3DScale;
        var place = new Node3D();
        TownEnvironment.Add(place, false, _ => throw new InvalidOperationException("No weather, no sky."), null);
        TownEnvironment town = place.GetChildren().OfType<TownEnvironment>().Single();
        global::Godot.Environment air = town.GetChildren().OfType<WorldEnvironment>().Single().Environment;
        DirectionalLight3D[] suns = [.. town.GetChildren().OfType<DirectionalLight3D>()];
        // A bush near the eye and one far away, and a thing that is too far to cast a shadow.
        using var leaves = new StandardMaterial3D();
        using var bush = new ArrayMesh();
        using (var box = new BoxMesh { Size = Vector3.One })
        using (global::Godot.Collections.Array arrays = box.GetMeshArrays()) RoomGeometry.AddTriangles(bush, arrays);
        bush.SurfaceSetMaterial(0, leaves);
        using MultiMesh batch = Batch(), farBatch = Batch();
        var plants = new MultiMeshInstance3D { Multimesh = batch, Layers = TownEnvironment.GroundCoverLayer };
        var farPlants = new MultiMeshInstance3D { Multimesh = farBatch, Layers = TownEnvironment.GroundCoverLayer, Position = new Vector3(500, 0, 0) };
        var shed = new MeshInstance3D { Mesh = bush, Position = new Vector3(0, 0, 500) };
        place.AddChild(farPlants);
        place.AddChild(shed);
        var lamp = new OmniLight3D { ShadowEnabled = true };
        place.AddChild(plants);
        place.AddChild(lamp);
        // As the game looked before there were levels, both without the settings and with their defaults.
        Require(IsToday(), "The town must start with the high quality.");
        Require(LampPlaces() == "4,4,16,64", "A house must keep the large shadows of its lamps.");
        root.AddChild(place);
        Require(LampPlaces() == "16,16,16,16", "The street must have one size of lamp shadow.");
        Require(IsToday() && root.PositionalShadowAtlasSize == 8192 && fullScale == 1 && root.Msaa3D == Viewport.Msaa.Msaa4X, "The defaults must change nothing.");
        // The filters and the size of the sun's map cannot be read back: the project has the values the high level sets.
        Require(ProjectSettings.GetSetting("rendering/lights_and_shadows/directional_shadow/size").AsInt32() == 4096 && ProjectSettings.GetSetting("rendering/lights_and_shadows/directional_shadow/16_bits").AsBool() &&
            ProjectSettings.GetSetting("rendering/lights_and_shadows/directional_shadow/soft_shadow_filter_quality").AsInt32() == (int)RenderingServer.ShadowQuality.SoftLow &&
            ProjectSettings.GetSetting("rendering/lights_and_shadows/positional_shadow/soft_shadow_filter_quality").AsInt32() == (int)RenderingServer.ShadowQuality.SoftMedium &&
            ProjectSettings.GetSetting("rendering/lights_and_shadows/positional_shadow/atlas_size").AsInt32() == 8192, "The project's shadows are not those of the high level.");

        Require(window.ValueText(SettingsWindow.Preset) == "High" && VideoQuality.PresetOf(new SettingValues()) == "High", "The defaults must be the high preset.");
        SettingValues own = new SettingValues() with { Gamma = 1.1f, Fov = 90, VSync = false, FrameLimit = 90, Width = 1600, Height = 900, Music = 0.2f, InvertMouse = true, Keys = "use=G" };
        foreach ((string name, Func<SettingValues, SettingValues> set) in VideoQuality.Presets)
        {
            SettingValues with = set(own);
            Require(VideoQuality.PresetOf(with) == name && !with.MotionBlur && VideoQuality.RenderScales.Contains(with.RenderScale) && SettingValues.Smoothings.Contains(with.Msaa) &&
                SettingValues.Anisotropies.Contains(with.Anisotropy) && VideoQuality.Presets[0].Set(with) == own, $"The preset {name} must set the quality and nothing else.");
        }

        window.Next(SettingsWindow.Preset);
        Require(window.ValueText(SettingsWindow.Preset) == "Medium" && window.ValueText("anisotropic_scrollbar") == "8x" && root.Msaa3D == Viewport.Msaa.Disabled &&
            Math.Abs(root.Scaling3DScale - 0.67f) < 0.001f && root.Scaling3DMode == Viewport.Scaling3DModeEnum.Fsr && air is { SsaoEnabled: false, GlowEnabled: true } && !window.Parts.IsChecked("dof_check"),
            "The medium preset was not in use.");
        Require(suns.All(sun => sun.ShadowEnabled && sun.DirectionalShadowMode == DirectionalLight3D.ShadowMode.Parallel4Splits) && plants.CastShadow == GeometryInstance3D.ShadowCastingSetting.On &&
            batch.VisibleInstanceCount == -1 && bush.SurfaceGetMaterial(0) is ShaderMaterial && plants.Visible && lamp is { ShadowEnabled: true, DistanceFadeShadow: 40 } && root.PositionalShadowAtlasSize == 8192, "The medium level must keep every near shadow.");
        Require(LampPlaces() == "16,16,16,16", "The street of the medium level must have one size of lamp shadow.");
        Require(!farPlants.Visible && shed is { Visible: true, CastShadow: GeometryInstance3D.ShadowCastingSetting.Off }, "The medium level must leave out what is far.");
        // The same metres near the eye.
        Require(suns.All(sun => Math.Abs(sun.DirectionalShadowSplit1 * sun.DirectionalShadowMaxDistance - 4.2f) < 0.01f && Math.Abs(sun.DirectionalShadowSplit2 * sun.DirectionalShadowMaxDistance - 12) < 0.01f &&
            Math.Abs(sun.DirectionalShadowSplit3 * sun.DirectionalShadowMaxDistance - 30) < 0.01f && Math.Abs(sun.DirectionalShadowFadeStart * sun.DirectionalShadowMaxDistance - 36) < 0.01f), "The near shadows of the medium level changed.");
        window.Next(SettingsWindow.Preset);
        Require(window.ValueText(SettingsWindow.Preset) == "Low" && root.Scaling3DMode == Viewport.Scaling3DModeEnum.Bilinear && !window.Parts.IsChecked("ssao_check") && !window.Parts.IsChecked("bloom_check") && !window.Parts.IsChecked("dof_check") && window.Parts.IsChecked("fxaa_check") &&
            air is { SsaoEnabled: false, GlowEnabled: false } && plants is { Visible: true, CastShadow: GeometryInstance3D.ShadowCastingSetting.On } && batch.VisibleInstanceCount == 6 &&
            lamp is { ShadowEnabled: true, DistanceFadeEnabled: true, DistanceFadeShadow: 15 } && suns.All(sun => sun is { ShadowEnabled: true, DirectionalShadowMode: DirectionalLight3D.ShadowMode.Parallel2Splits }), "The low preset was not in use.");
        Require(LampPlaces() == "4,4,16,64", "The small map of the low level must keep its large shadows.");
        window.Parts.Toggle("ssao_check");
        Require(window.ValueText(SettingsWindow.Preset) == "Custom", "Values of the player's own must show as custom.");
        window.Next(SettingsWindow.Preset);
        Require(window.ValueText(SettingsWindow.Preset) == "High" && window.Parts.IsChecked("ssao_check") && IsToday() && root.PositionalShadowAtlasSize == 8192, "The high preset did not come back.");
        Require(LampPlaces() == "16,16,16,16", "The high preset must share the shadow map of the street again.");

        // The other page: every line goes through its values and back, and the preset follows.
        window.Press("quality");
        foreach ((string line, string[] texts) in new (string, string[])[]
        {
            (SettingsWindow.RenderScale, ["100%", "85%", "75%", "67%", "50%"]), (SettingsWindow.SunShadows, ["High", "Medium", "Low", "Off"]),
            (SettingsWindow.LampShadows, ["High", "Medium", "Low", "Off"]), (SettingsWindow.Grass, ["High", "Medium", "Low"]), ("msaa", ["4x", "8x", "Off", "2x"]),
            (SettingsWindow.Enlarging, ["Off", "FSR 1", "FSR 2"])
        })
        {
            foreach (string text in texts)
            {
                Require(window.ValueText(line) == text && window.ValueText(SettingsWindow.Preset) == (text == texts[0] ? "High" : "Custom"), $"The line {line} shows {window.ValueText(line)} and not {text}.");
                if (text == "Off" && line == SettingsWindow.SunShadows) Require(suns.All(sun => !sun.ShadowEnabled) && root.PositionalShadowAtlasSize == 8192, "Only the sun and the moon must lose their shadows.");
                if (text == "Off" && line == SettingsWindow.LampShadows) Require(suns.All(sun => sun.ShadowEnabled) && root.PositionalShadowAtlasSize == 0, "Only the lamps must lose their shadows.");
                if (text == "FSR 2" && line == SettingsWindow.Enlarging)
                {
                    Require(root is { Scaling3DMode: Viewport.Scaling3DModeEnum.Fsr2, Scaling3DScale: 1, Msaa3D: Viewport.Msaa.Disabled, ScreenSpaceAA: Viewport.ScreenSpaceAAEnum.Disabled }, "FSR 2 must smooth the edges alone, also at full size.");
                    window.Next("msaa");
                    Require(window.ValueText("msaa") == "FSR 2" && settings.Values.Msaa == 4, "The smoothing must wait while FSR 2 does it.");
                }
                if (text == "FSR 1") Require(root.Scaling3DMode == Viewport.Scaling3DModeEnum.Bilinear, "A scene of full size needs no enlarging.");
                if (text == "50%") Require(root.Scaling3DScale == 0.5f, "The scene is not drawn at half the size.");
                if (text == "Off" && line == "msaa") Require(root.Msaa3D == Viewport.Msaa.Disabled, "The smoothing of the edges did not turn off.");
                window.Next(line);
            }
            Require(window.ValueText(line) == texts[0], $"The line {line} did not come around.");
        }
        // FSR never draws at half the size: turning it on goes up to 67%, and the line of the scale leaves 50% out.
        for (int i = 0; i < 4; i++) window.Next(SettingsWindow.RenderScale);
        Require(window.ValueText(SettingsWindow.RenderScale) == "50%", "The scene is not at half the size.");
        window.Next(SettingsWindow.Enlarging);
        Require(window.ValueText(SettingsWindow.RenderScale) == "67%" && root.Scaling3DMode == Viewport.Scaling3DModeEnum.Fsr, "FSR 1 must not draw at half the size.");
        window.Next(SettingsWindow.Enlarging);
        Require(window.ValueText(SettingsWindow.RenderScale) == "67%" && root.Scaling3DMode == Viewport.Scaling3DModeEnum.Fsr2, "FSR 2 must not draw at half the size.");
        window.Next(SettingsWindow.RenderScale);
        Require(window.ValueText(SettingsWindow.RenderScale) == "100%", "With FSR, full size must come after 67%.");
        window.Next(SettingsWindow.Enlarging);
        Require(IsToday() && VideoQuality.PresetOf(settings.Values) == "High", "The lines did not go back to the defaults.");
        window.Press("video");
        root.RemoveChild(place);
        Require(LampPlaces() == "4,4,16,64", "The large lamp shadows did not come back in the house.");
        place.Free();

        string LampPlaces() => string.Join(',', Enumerable.Range(0, 4).Select(i => root.GetPositionalShadowAtlasQuadrantSubdiv(i) switch
        {
            Viewport.PositionalShadowAtlasQuadrantSubdiv.Subdiv4 => 4,
            Viewport.PositionalShadowAtlasQuadrantSubdiv.Subdiv16 => 16,
            Viewport.PositionalShadowAtlasQuadrantSubdiv.Subdiv64 => 64,
            _ => 0
        }));

        MultiMesh Batch()
        {
            var copies = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, Mesh = bush, InstanceCount = 10 };
            for (int i = 0; i < 10; i++) copies.SetInstanceTransform(i, Transform3D.Identity.Translated(new Vector3(i, 0, 0)));
            return copies;
        }

        bool IsToday() => suns.Length == 2 && suns.All(sun => sun is
        {
            ShadowEnabled: true, DirectionalShadowMode: DirectionalLight3D.ShadowMode.Parallel4Splits, DirectionalShadowMaxDistance: 60, DirectionalShadowSplit1: 0.07f, DirectionalShadowSplit2: 0.2f,
            DirectionalShadowSplit3: 0.5f, DirectionalShadowBlendSplits: true, DirectionalShadowFadeStart: 0.6f, DirectionalShadowPancakeSize: 150
        }) && air is { SsaoEnabled: true, GlowEnabled: true } && plants.CastShadow == GeometryInstance3D.ShadowCastingSetting.On && batch.VisibleInstanceCount == -1 &&
            bush.SurfaceGetMaterial(0) == leaves && farPlants.Visible && farBatch.VisibleInstanceCount == -1 && shed.CastShadow == GeometryInstance3D.ShadowCastingSetting.On &&
            suns[0].ShadowBlur == 1 && suns[1].ShadowBlur == 1.5f && lamp is { ShadowEnabled: true, DistanceFadeEnabled: false };
    }

    // Files of before the levels, damaged ones and values past the limits.
    private static async Task CheckFiles(RoomView view, GameSettings present)
    {
        SceneTree tree = view.GetTree();
        SettingValues kept = present.Values, first = new();
        string path = Path.Combine(Path.GetTempPath(), $"openpathologic-settings-{Guid.NewGuid():N}.cfg");
        tree.Root.RemoveChild(present);
        try
        {
            await Reads("shadows=true", first);
            await Reads("shadows=false\nmsaa=2", first with { SunShadows = QualityLevel.Off, LampShadows = QualityLevel.Off, Msaa = 2 });
            await Reads("shadows=false\nsun_shadows=\"Low\"\nlamp_shadows=\"Medium\"\ngrass=\"Low\"\nrender_scale=67",
                first with { SunShadows = QualityLevel.Low, LampShadows = QualityLevel.Medium, Grass = QualityLevel.Low, RenderScale = 67 });
            await Reads("sun_shadows=\"Off\"", first with { SunShadows = QualityLevel.Off });
            await Reads("shadows=\"no\"\nsun_shadows=\"Ultra\"\nlamp_shadows=2\ngrass=\"Off\"\nrender_scale=\"half\"", first);
            await Reads("sun_shadows=\"1\"\nlamp_shadows=\"\"\ngrass=true\nrender_scale=80", first with { RenderScale = 75 });
            await Reads("render_scale=-5", first with { RenderScale = 50 });
            await Reads("frame_limit=75", first with { FrameLimit = 60 });
            await Reads("render_scale=400", first);
            await Reads("sharp=true", first with { Upscaling = Upscaling.Fsr1 });
            await Reads("sharp=1", first);
            await Reads("sharp=true\nupscaling=\"Plain\"", first);
            await Reads("upscaling=\"Fsr2\"\nrender_scale=50", first with { Upscaling = Upscaling.Fsr2, RenderScale = 67 });
            await Reads("upscaling=\"Fsr9\"", first);
            foreach ((string name, Func<SettingValues, SettingValues> set) in VideoQuality.Presets)
            {
                GameSettings settings = await Install("");
                settings.Apply(set(settings.Values));
                settings.Save();
                Remove(settings);
                settings = await Install(null);
                Require(VideoQuality.PresetOf(settings.Values) == name, $"The preset {name} was not kept.");
                Remove(settings);
            }
        }
        finally
        {
            File.Delete(path);
            tree.Root.AddChild(present);
        }
        Require(GameSettings.Of(tree) == present && present.Values == kept, "The settings of the check were lost.");

        async Task<GameSettings> Install(string? lines)
        {
            if (lines != null) File.WriteAllText(path, $"[settings]\n\n{lines}\n");
            GameSettings settings = GameSettings.Install(tree, path);
            await view.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            return settings;
        }

        async Task Reads(string lines, SettingValues expected)
        {
            GameSettings settings = await Install(lines);
            SettingValues read = settings.Values;
            Remove(settings);
            Require(read == expected, $"The file {lines.Replace('\n', ' ')} was read as {read}.");
        }

        void Remove(GameSettings settings)
        {
            tree.Root.RemoveChild(settings);
            settings.Free();
        }
    }

    // Each hint shows once, one after another, with the player's own keys and never under a talk; the file keeps which ones, and they can be turned off.
    private static void CheckHints(RoomView view, MainMenu menu, GameSettings settings, string path)
    {
        settings.Apply(settings.Values with { Keys = "use=G;map=" });
        var hints = new KeyHints(5) { ProcessMode = Node.ProcessModeEnum.Disabled };
        view.AddChild(hints);
        foreach (KeyHint hint in new[] { KeyHint.Use, KeyHint.Map, KeyHint.Diary, KeyHint.Use }) hints.Offer(hint);
        hints.Tick(0.1, isCovered: true);
        Require(hints.Text.Length == 0, "A hint must not cover a talk.");
        hints.Tick(0.1);
        Require(hints.Text == "Use  [G]", $"The hint must name the player's key: {hints.Text}.");
        hints.Tick(1, isCovered: true);
        Require(hints.Text.Length == 0 && settings.Needs(KeyHint.Use), "A hint that was covered must wait.");
        for (int i = 0; i < 70; i++) hints.Tick(0.1);
        Require(hints.Text.Length == 0 && !settings.Needs(KeyHint.Use) && File.ReadAllText(path).Contains("seen_hints=\"Use\"", StringComparison.Ordinal), "A hint shown must be kept with the settings.");
        for (int i = 0; i < 20; i++) hints.Tick(0.1);
        Require(hints.Text == "Diary  [Q]" && settings.Needs(KeyHint.Map), $"An action without a key has no hint, and the next one follows: {hints.Text}.");
        for (int i = 0; i < 100; i++) hints.Tick(0.1);
        hints.Offer(KeyHint.Use);
        hints.Tick(2);
        Require(hints.Text.Length == 0, "A hint must show once.");
        hints.Remind(KeyHint.Move);
        hints.Tick(2);
        Require(hints.Text == "Walk  [W A S D]  [Arrows]      Run  [Shift]      Jump  [Space]      Sneak  [Ctrl]", $"Wrong keys to move: {hints.Text}.");
        hints.Remind(KeyHint.Fight, isUrgent: true);
        hints.Tick(0.1);
        Require(hints.Text.StartsWith("Weapon out or away  [Tab]", StringComparison.Ordinal), $"A fight must not wait for another hint: {hints.Text}.");
        for (int i = 0; i < 100; i++) hints.Tick(0.1);
        hints.Remind(KeyHint.Move);
        hints.Tick(0.1);
        Require(hints.Text.StartsWith("Walk", StringComparison.Ordinal), "A reminder must show again.");
        for (int i = 0; i < 100; i++) hints.Tick(0.1);

        menu.Open();
        menu.Press("gameoptions");
        menu.Settings!.Press("controls");
        menu.Settings.ToggleHints();
        Require(menu.Settings.ValueText("hints") == "Off" && !settings.Needs(KeyHint.Move), "The hints were not turned off.");
        hints.Offer(KeyHint.Move);
        hints.Tick(2);
        Require(hints.Text.Length == 0, "Hints turned off must not show.");
        menu.Settings.ToggleHints();
        Require(settings.Needs(KeyHint.Use), "Hints turned on again must show again.");
        menu.Settings.Press("cancel");
        hints.QueueFree();
    }

    private static void Pick(SettingsWindow window, string action, Key key)
    {
        using var press = new InputEventKey { PhysicalKeycode = key, Pressed = true };
        window.Picking = action;
        window._Input(press);
    }

    private static bool Does(Key key, string action)
    {
        using var press = new InputEventKey { PhysicalKeycode = key, Pressed = true };
        return KeyMap.IsPressed(press, action);
    }

    private static void CheckMain(RoomView view, string directory, string folder, bool isDemo)
    {
        var menu = new MainMenu(new PlayerArt(directory), folder, isDemo: isDemo);
        view.AddChild(menu);
        int started = 0, loaded = 0;
        Protagonist? chosen = null;
        menu.Started += hero =>
        {
            started++;
            chosen = hero;
        };
        menu.Loading = _ =>
        {
            loaded++;
            return null;
        };
        menu.Open();
        Require(menu.Visible && !menu.IsChoosing && menu.Entries.ToHashSet().SetEquals(["newgame", "loadgame", "gameoptions", "credits", "quitgame"]),
            $"Unexpected entries: {string.Join(',', menu.Entries)}.");
        Require(!menu.Press("loadgame") && !menu.Press("gameoptions") && !menu.Press("credits") && !menu.Press("danko") && loaded + started == 0,
            "An entry without a saved game or a screen of its own must do nothing.");
        Require(menu.Press("newgame") && menu.IsChoosing && menu.Entries.SequenceEqual(["danko", "burah", "klara"]), "New game must open the character choice.");
        Protagonist[] playable = [.. Protagonist.All.Where(hero => Imported.CanPlay(hero) && (!isDemo || hero == Protagonist.Bachelor))];
        foreach (Protagonist hero in Protagonist.All)
        {
            menu.Select(hero.Key);
            Require(menu.Selected == hero.Key, $"{hero.Key} must be selected.");
            bool disabled = menu.Description.EndsWith("|" + MainMenu.NotYet, StringComparison.Ordinal);
            Require(disabled == !playable.Contains(hero), $"Wrong availability for {hero.Key}.");
            if (disabled) Require(!menu.Press(hero.Key) && started == 0, $"{hero.Key} must start nothing.");
            else Require(menu.Description.Length > 100, $"{hero.Key} must show a name and text.");
        }
        menu.ShowPage(choosing: false);
        Require(!menu.IsChoosing && menu.Selected.Length == 0, "The choice must go back to the entries.");
        for (int i = 0; i < playable.Length; i++)
        {
            if (i > 0) menu.Open();
            menu.Press("newgame");
            Protagonist hero = playable[i];
            Require(menu.Press(hero.Key) && !menu.Press(hero.Key) && started == i + 1 && chosen == hero, $"{hero.Key} must start one game.");
        }
        menu.QueueFree();
    }

    // "New game" opens the theatre; its door and a key lead to the choice, the walking keys do not, and the lamps go out after the talk.
    private static async Task CheckHall(RoomView view, string directory, string folder)
    {
        SceneTree tree = view.GetTree();
        var menu = new MainMenu(new PlayerArt(directory), folder);
        menu.BeforeChoice = () => view.ShowHall(menu, directory);
        view.AddChild(menu);
        menu.Open();

        IntroHall hall = await Enter();
        Require(hall.HasSound && hall.Figures.Count == 3 && hall.Figures.All(figure => figure.GetAnimation(CharacterAnimation.Record).Length > 1),
            "The three characters must have their movement and the talk.");
        GD.Print($"hall_records={string.Join(',', hall.Figures.Select(figure => figure.GetAnimation(CharacterAnimation.Record).Length.ToString("F1", System.Globalization.CultureInfo.InvariantCulture)))} lamps={hall.Lamps.Count}");
        Require(hall.Faces.Count == 3 && hall.Faces.All(face => face.ShowClip(20)), "The three characters must turn their heads.");
        var before = hall.Figures.Select(Turns).ToArray();
        hall.Tick(20);
        Require(hall.Figures.Select(Turns).Zip(before).All(pair => !pair.First.SequenceEqual(pair.Second)), "Somebody stands still.");
        hall.Tick(IntroHall.TalkSeconds - 25);
        Require(hall.Lamps is { Count: > 0 } lit && lit.LitCount == lit.Count, "The lamps went out during the talk.");
        float[] energies = [.. hall.LampEnergies.Order()];
        Require(energies.Length == 8 && energies.Count(energy => energy == energies[^1]) == 2 && energies[0] < energies[^1] / 2, "Only the two lamps over the stage stay whole during the talk.");
        hall.Tick(10);
        Require(hall.Lamps.LitCount == 0 && !hall.IsOver, "The lamps must go out after the talk, and the player stays.");
        // The two whose record ends in the middle of a step finished it, and stand.
        var stood = hall.Figures.Take(2).Select(Turns).ToArray();
        hall.Tick(1);
        Require(hall.Figures.Take(2).Select(Turns).Zip(stood).All(pair => pair.First.SequenceEqual(pair.Second)), "Somebody still moves after the talk.");
        foreach (AnimationPlayer figure in hall.Figures.Take(2)) figure.Seek(figure.GetAnimation(CharacterAnimation.Record).Length, update: true);
        Require(hall.Figures.Take(2).Select(Turns).Zip(stood).All(pair => !pair.First.SequenceEqual(pair.Second)), "Somebody stopped in the middle of a step.");
        foreach (Key key in new[] { Key.W, Key.Space, Key.Enter, Key.I }) Send(hall, key);
        Require(!hall.IsOver && !menu.Visible, "Only Escape and the door may leave the theatre.");
        Require(!hall.TryUse(), "Only the door may lead out.");
        // In front of the door, looking at it, with the key a player uses.
        RoomPlayer player = hall.Player!;
        Vector3 door = hall.Exit.GetCenter(), start = player.GlobalPosition;
        Vector3 toward = (start - door) with { Y = 0 };
        player.GlobalPosition = (door + toward.Normalized() * 1.1f) with { Y = start.Y };
        player.LookAt(door with { Y = start.Y });
        await view.ToSignal(tree, SceneTree.SignalName.PhysicsFrame);
        Require(hall.TryUse() && hall.IsOver && menu.Visible && menu.IsChoosing, "The door must lead to the choice of the character.");

        menu.ShowPage(choosing: false);
        hall = await Enter();
        Send(hall, Key.Escape);
        Send(hall, Key.Escape);
        Require(hall.IsOver && menu.IsChoosing && menu.Press("danko"), "Escape must skip the theatre and leave the choice open.");
        await view.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        Require(!view.GetChildren().OfType<IntroHall>().Any(), "The theatre is still there.");
        menu.QueueFree();

        async Task<IntroHall> Enter()
        {
            Require(menu.Press("newgame") && !menu.Visible, "New game must open the theatre.");
            IntroHall entered = view.GetChildren().OfType<IntroHall>().Single(each => !each.IsOver);
            for (int i = 0; i < 10 && entered.Player == null; i++) await view.ToSignal(tree, SceneTree.SignalName.PhysicsFrame);
            Require(entered.Player != null, "The player did not enter the theatre.");
            return entered;
        }

        static Quaternion[] Turns(AnimationPlayer figure)
        {
            var rig = figure.GetNode<Skeleton3D>("../Rig");
            return [.. Enumerable.Range(0, rig.GetBoneCount()).Select(rig.GetBonePoseRotation)];
        }

        static void Send(IntroHall hall, Key key)
        {
            using var press = new InputEventKey { PhysicalKeycode = key, Pressed = true };
            hall._Input(press);
        }
    }

    // The page before the film: the text goes up with the voice, the corners show their pictures by turns, and it ends by itself.
    private static void CheckPage(RoomView view, string directory)
    {
        int finished = 0;
        var page = new IntroPage(new PlayerArt(directory), Protagonist.Bachelor);
        page.Finished += () => finished++;
        view.AddChild(page);
        page.ProcessMode = Node.ProcessModeEnum.Disabled;
        Require(page.VoiceSeconds > 10 && page.Text.TextHeight > 200, "The page must have the Bachelor's voice and text.");
        page.Tick(1);
        float normal = page.Text.Scroll;
        page.Tick(1, isFaster: true);
        float fast = page.Text.Scroll - normal;
        page.Tick(1, isSlower: true);
        Require(Math.Abs(normal - 16) < 0.01f && Math.Abs(fast - 64) < 0.01f && Math.Abs(page.Text.Scroll - 84) < 0.01f, "Up and Down must change the speed of the text.");
        var turns = new List<string>();
        double seconds = 3;
        for (; seconds < 300 && !page.IsOver; seconds += 0.05)
        {
            page.Tick(0.05);
            string shown = $"{page.Picture.Corner}{page.Picture.Number}";
            if (page.Picture.Alpha > 0.99f && (turns.Count == 0 || turns[^1] != shown)) turns.Add(shown);
        }
        GD.Print($"intro_page voice_s={page.VoiceSeconds:0.0} text_height={page.Text.TextHeight:0} seconds={seconds:0.0} pictures={string.Join(',', turns)}");
        Require(page.IsOver && finished == 1 && seconds > page.VoiceSeconds + 0.9 && seconds > page.Text.TextHeight / 16 - 3, $"The page ended after {seconds:0.0} s.");
        string[] order = ["ul2", "ur1", "br2", "ul3", "br1", "ul1", "bl1", "ul2"];
        Require(turns.Count > 2 && turns.SequenceEqual(order.Take(turns.Count)), "The pictures come in another order.");
        page.QueueFree();

        foreach (Protagonist hero in Protagonist.All.Where(hero => hero != Protagonist.Bachelor))
        {
            int before = finished;
            var skipped = new IntroPage(new PlayerArt(directory), hero);
            skipped.Finished += () => finished++;
            view.AddChild(skipped);
            Require(skipped.VoiceSeconds > 10 && skipped.Text.TextHeight > 200, $"Missing voice or text for {hero.Key}.");
            using var up = new InputEventKey { PhysicalKeycode = Key.Up, Pressed = true };
            using var space = new InputEventKey { PhysicalKeycode = Key.Space, Pressed = true };
            skipped._Input(up);
            Require(!skipped.IsOver, "Up must not skip the page.");
            skipped._Input(space);
            skipped._Input(space);
            Require(skipped.IsOver && finished == before + 1, "A key must skip the page once.");
            skipped.QueueFree();
        }
    }

    // The introduction shows every shot, ends once by itself, and a key ends it at any time.
    private static void CheckIntro(RoomView view, string directory)
    {
        int finished = 0;
        var film = new IntroFilm(directory, Protagonist.Bachelor);
        film.Finished += () => finished++;
        view.AddChild(film);
        Require(!film.IsOver && film.Scene!.CurrentShot == -1, "The introduction must start in the dark.");
        Require(film.HasSound || !OperatingSystem.IsWindows(), "The introduction must have the sound of its video.");
        var shots = new HashSet<int>();
        for (double at = 0; at < IntroScene.Seconds && !film.IsOver; at += 0.25)
        {
            film.Tick(0.25);
            shots.Add(film.Scene!.CurrentShot);
        }
        Require(film.IsOver && finished == 1 && shots.Count(shot => shot >= 0) == IntroScene.ShotCount, $"The introduction showed {shots.Count} shots and finished {finished} times.");
        film.QueueFree();

        var cards = new HashSet<string>();
        foreach (Protagonist hero in Protagonist.All.Where(hero => hero != Protagonist.Bachelor))
        {
            int before = finished;
            var skipped = new IntroFilm(directory, hero);
            skipped.Finished += () => finished++;
            view.AddChild(skipped);
            string card = skipped.GetChildren().OfType<ColorRect>().Single().GetChildren().OfType<Label>().Single().Text;
            Require(card.Length > 0 && cards.Add(card), $"The film of {hero.Key} must show a name of its own.");
            skipped.Tick(3);
            using var press = new InputEventKey { Keycode = Key.Space, Pressed = true };
            skipped._Input(press);
            skipped._Input(press);
            Require(skipped.Scene == null && skipped.IsOver && finished == before + 1, "A key must skip the introduction once.");
            skipped.QueueFree();
        }
    }

    private static bool Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        return true;
    }
}
#endif
