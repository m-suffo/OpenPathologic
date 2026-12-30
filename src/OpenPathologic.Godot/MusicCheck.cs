#if IMPORTED_SCENE
using Godot;
using OpenPathologic.Formats.Sounds;
using OpenPathologic.Formats.Vfs;
using OpenPathologic.Runtime;
using static OpenPathologic.Godot.CheckTools;

namespace OpenPathologic.Godot;

// ENG-72: which piece sounds in each place, hour and fight, in the running game. It reads names and times: nobody listens here.
internal static class MusicCheck
{
    private static readonly string SavePath = ProjectSettings.GlobalizePath("user://checks/music-check.json");
    private static bool _hasSaved;

    /// <summary>Returns true after asking for the load: the scene starts again and calls this once more.</summary>
    internal static async Task<bool> Run(RoomView view, RoomScriptServices services, string directory)
    {
        BackgroundMusic music = services.Music!;
        QuestWorld quests = services.World!.Quests!;
        GameClock clock = services.Host.Clock;
        if (_hasSaved)
        {
            File.Delete(SavePath);
            Require(view.WasLoaded && music.File == null, "Nothing may sound before the loaded game goes on.");
            Expect("loaded_town", "dt_main.ogg");
            GD.Print("Music check passed.");
            return false;
        }

        CheckFiles();
        Expect("eva", "IndoorMain.ogg");
        Expect("eva_later", "IndoorMain.ogg", 60);
        Require(Starts() == 1, "The same piece must go on.");
        music.GetChildren().OfType<AudioStreamPlayer>().Single().Stop();
        Expect("eva_ended", "IndoorMain.ogg");
        Require(Starts() == 2, "A piece that ends must start again.");

        // Three districts and the steppe at 7:00, 12:00, 19:30, with the music of the place where the player comes out.
        await view.EnterTown();
        services.Advance(TimeSpan.FromHours(7) - clock.Elapsed);
        Walk(8);
        Expect("town_after_house", "mt_night.ogg");
        (int District, string Day, string Night)[] places =
            [(2, "dt_main.ogg", "dt_main.ogg"), (8, "mt_main.ogg", "mt_night.ogg"), (15, "ut_main.ogg", "ut_night.ogg"), (7, "st_main.ogg", "st_night.ogg")];
        foreach ((double hour, bool isDay) in new[] { (7.0, false), (9.0, false), (12.0, true), (19.0, true), (19.5, false) })
        {
            services.Advance(TimeSpan.FromHours(hour) - clock.Elapsed);
            foreach (var place in places)
            {
                Walk(place.District);
                Expect($"district{place.District}_{clock.TimeOfDay:HH:mm}", isDay ? place.Day : place.Night, 16);
                Require(music.District == place.District, $"Expected district {place.District}, not {music.District}.");
            }
        }

        // A new district is noticed at the next look, not at once.
        Walk(8);
        Expect("before_the_look", "st_night.ogg", 5);
        Expect("after_the_look", "mt_night.ogg", 11);
        services.World.SetVariable("Region7State", 1);
        Expect("infected", "mt_disease.ogg", 16);
        services.World.SetVariable("Region7State", 0);
        Expect("healthy", "mt_night.ogg", 16);

        // An actor's call: ten seconds from the last one, two of fade and the place again.
        quests.PlayAttackMusic!(WorldStart.OutdoorScene);
        Expect("attack", "mt_agression.ogg", 8);
        quests.PlayAttackMusic!(WorldStart.OutdoorScene);
        Expect("attack_again", "mt_agression.ogg", 8);
        Expect("attack_fades", null, 2.5);
        Expect("after_attack", "mt_night.ogg", 2.5);

        // A blow to somebody of the street starts the same without a call, and lasts while the fight does.
        QuestActor man = quests.Actors.First(actor => actor.IsFighter && !actor.IsDead && !actor.IsRemoved && actor.Position != null && actor.Scene == WorldStart.OutdoorScene);
        view.TownPlayer!.GlobalPosition = RoomGeometry.PositionMeters(man.Position!.Value + System.Numerics.Vector3.UnitX * 80);
        quests.PlayerPosition = man.Position.Value + System.Numerics.Vector3.UnitX * 80;
        Expect("beside_him", MainHere(), 16);
        string attack = music.File!.Split('_')[0] + "_agression.ogg";
        Require(quests.Combat.Attack(man.Handle) && quests.Combat.CurrentTarget == man, "The blow did not start a fight.");
        Expect("fight", attack);
        Expect("fight_goes_on", attack, 30);

        // The door leaves the fight behind; a house, a shop, places with a piece of their own and one with none.
        foreach ((string scene, string? file) in new (string, string?)[] { ("House6_01.isc", "IndoorMain.ogg"), ("house3_shop_up02.isc", "ShopMusic.ogg"),
            ("warehouse_notkin_danko.isc", "WarehouseNotkin.ogg"), ("theater_danko.isc", null) })
        {
            var arrival = services.World.GetLocator(scene, "pt_door1") ?? throw new InvalidOperationException($"No door in {scene}.");
            await view.Enter(new PlayerPlacement(scene, arrival.Position, arrival.Direction));
            Expect(scene, file);
            Require(music.District == null, "A house is in no district.");
        }

        // A script's piece, its end and the way back to the street.
        quests.PlayMusic!("nightmask1.ogg");
        Expect("script", "nightmask1.ogg", 60);
        quests.PlayMusic!("");
        Expect("script_ends", null, 30);
        await view.EnterTown();
        Walk(2);
        // The man of the street gives up once the player is far.
        for (int i = 0; i < 120 && quests.Combat.CurrentTarget != null; i++)
        {
            view.AdvanceFrame(1.0 / 60);
            await view.ToSignal(view.GetTree(), SceneTree.SignalName.PhysicsFrame);
        }
        Require(quests.Combat.CurrentTarget == null, "The fight did not end.");
        Expect("town_again", "dt_main.ogg");

        // The end of the game is silent. The pause stops the piece where it is.
        music.Tick(0.1, view.TownPlayer!.GlobalPosition, isQuiet: true);
        Require(music.File == null, "The ending has its own sound.");
        Expect("after_quiet", "dt_main.ogg");
        AudioStreamPlayer voice = music.GetChildren().OfType<AudioStreamPlayer>().Last();
        view.GetTree().Paused = true;
        Require(!voice.CanProcess() && music.GetChildren().OfType<AudioStreamPlayer>().All(each => each == voice || each.IsQueuedForDeletion()),
            "The menu must stop the piece and end the fades.");
        view.GetTree().Paused = false;
        Require(voice.CanProcess() && voice.Playing, "The piece must go on after the menu.");

        for (int i = 0; i < 180; i++) await view.ToSignal(view.GetTree(), SceneTree.SignalName.ProcessFrame);
        Require(music.GetChildCount() == 1, "The old pieces were not freed.");
        Require(view.Save(SavePath, null) == null, "The town must be a safe point.");
        _hasSaved = true;
        view.QuickLoad(SavePath);
        return true;

        void Walk(int district)
        {
            var center = services.Home!.Room.OutdoorPoints!.FirstOrDefault(point => point.Name == $"pt_region{district:00}_center01")?.Position ??
                // The steppe has no centre: beyond the last houses.
                new System.Numerics.Vector3(42000, 1000, 0);
            view.TownPlayer!.GlobalPosition = RoomGeometry.PositionMeters(center);
        }

        string MainHere()
        {
            music.Tick(16, view.TownPlayer!.GlobalPosition, isQuiet: false);
            return music.File!;
        }

        int Starts() => services.SoundPlays.Count(play => play.Key == MusicReader.General && play.Seconds > 0);

        void Expect(string name, string? file, double seconds = 0.1)
        {
            for (double left = seconds; left > 0; left -= 0.1) music.Tick(0.1, view.TownPlayer?.GlobalPosition, isQuiet: false);
            GD.Print($"music {name} file={music.File ?? "none"}");
            Require(string.Equals(music.File, file, StringComparison.OrdinalIgnoreCase), $"{name}: expected {file ?? "silence"}, not {music.File ?? "silence"}.");
        }

        // Every place of the Bachelor's world names files that exist.
        void CheckFiles()
        {
            using var worlds = VfsArchive.Open(Path.Combine(directory, "World.vfs"), useCp1251: true);
            using var scenes = VfsArchive.Open(Path.Combine(directory, "Scenes.vfs"), useCp1251: true);
            using SoundBank bank = SoundBank.Open(directory);
            var world = Formats.Scenes.WorldReader.Read(worlds, scenes, Imported.World(Protagonist.Bachelor)!.Path);
            var themes = world.IndoorScenes.Values.Select(scene => MusicReader.ReadScene(scenes, scene)).ToArray();
            var districts = MusicReader.ReadDistricts(scenes);
            string[] files = [.. themes.OfType<MusicTheme>().Concat(districts.Values.SelectMany(each => each.Values))
                .SelectMany(theme => theme.Attacks.Append(theme.Main)).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)];
            GD.Print($"music_scenes={themes.Length} silent={themes.Count(theme => theme == null)} districts={districts.Count} files={files.Length}");
            Require(districts.Count == 16 && files.All(bank.HasFile), "A piece is missing.");
        }
    }
}
#endif
