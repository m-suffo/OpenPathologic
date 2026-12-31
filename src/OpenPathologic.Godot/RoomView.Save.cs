#if IMPORTED_SCENE
using Godot;
using OpenPathologic.Formats;
using OpenPathologic.Runtime;

namespace OpenPathologic.Godot;

// ENG-33 D1-AA: F5 saves the running game, F8 or F9 loads it. A load starts the scene again (a new world, as at the first frame), puts the
// saved data into it and then moves the player to the saved scene and place, so nothing of the old game is left over.
public sealed partial class RoomView
{
    private static string? _loadPath;
    // Like the pending load, it must outlive the scene that asks for it: the next start goes straight into the theatre.
    private static bool _startsNewGame;

    /// <summary>Whether this start applied a saved game.</summary>
    internal bool WasLoaded => _loaded;
    private bool _loaded;
    private Node3D? _homeRoot;
    private Protagonist _hero = Protagonist.Bachelor;

    /// <summary>The quick-save file under the user data folder (not the original game's save format).</summary>
    internal static string QuickSavePath => ProjectSettings.GlobalizePath("user://saves/quicksave.json");

    /// <summary>The save the next scene start loads, or null.</summary>
    internal static string? PendingLoad => _loadPath;

    private SaveParts? SavedParts()
    {
        if (_services?.World is not { Quests: not null } world || _worldHost == null || _playerSession == null ||
            _services.Home is not { } home || _services.Town is not { } town) return null;
        return new SaveParts(_worldHost, _services.Host, world, _playerSession.State, _playerSession.Gear, [home.Room, town.Room],
            _playerSession.Effects, _playerSession.UseScriptOf);
    }

    /// <summary>Why a save cannot be taken now, or null.</summary>
    internal string? SaveRefusal()
    {
        if (SavedParts() is not { } parts) return "there is no game with a world to save";
        if (_change?.IsChanging == true) return "the scene is changing";
        if (_playerSession!.IsOver || parts.World.IsGameOver) return "the game is over";
        if (_playerSession.HasOpenWindow) return "a window is open";
        // Of any room: the saved parts are only Eva's house and the town.
        if (_dialogue?.Visible == true) return "a conversation is open";
        if (parts.World.Quests?.Combat.CurrentTarget != null) return "a fight is in progress";
        return SaveGame.UnsafeReason(parts);
    }

    internal SaveLocation Where()
    {
        var player = GetChildren().OfType<RoomPlayer>().Single();
        return new SaveLocation(_services!.Objects!.Scene, new System.Numerics.Vector3(player.GlobalPosition.X, player.GlobalPosition.Y, player.GlobalPosition.Z),
            player.Rotation.Y, GetViewport().GetCamera3D().Rotation.X);
    }

    /// <summary>Takes a save of the running game at its safe point and writes it to <paramref name="path"/>. Returns the message shown.</summary>
    internal string QuickSave(string? path = null) => Save(path ?? QuickSavePath, _playerSession?.ViewPicture()) ?? "Game saved.";

    /// <summary>Writes the running game with a picture of its view. Returns why it could not, or null.</summary>
    internal string? Save(string path, Image? picture)
    {
        if (SaveRefusal() is { } reason) return Say($"Cannot save: {reason}.");
        TalkCamera.Finish(GetTree());
        try
        {
            SaveGame.Capture(SavedParts()!, Where()).WriteTo(path);
            SaveSlots.WritePicture(path, picture);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or PathologicDataException)
        {
            return Say($"Cannot save: {error.Message}");
        }
        Say("Game saved.");
        return null;
    }

    /// <summary>Starts the load of <paramref name="path"/>: the scene starts again and reads the file. Returns the message shown.</summary>
    internal string QuickLoad(string? path = null)
    {
        path ??= QuickSavePath;
        if (_change?.IsChanging == true) return Say("Cannot load: the scene is changing.");
        if (!File.Exists(path)) return Say("There is no saved game.");
        _loadPath = path;
        GetTree().ReloadCurrentScene();
        return "Loading.";
    }

    /// <summary>Whether the next scene start opens a new game.</summary>
    internal static bool IsNewGamePending => _startsNewGame;

    /// <summary>Starts a new game: the scene starts again, in the theatre before the character choice.</summary>
    internal void StartNewGame()
    {
        _startsNewGame = true;
        GetTree().ReloadCurrentScene();
    }

    /// <summary>What the main menu says after a game that could not go on.</summary>
    internal const string StoppedNotice = "The game had to stop because of an error. Your saved games are still there.";
    private static bool _hasStopped;
    private bool _isPastMenu;

    // Not the save that was being loaded: it would fail again without asking.
    private void ReturnToMenu()
    {
        (_loadPath, _startsNewGame, _hasStopped) = (null, false, true);
        GetTree().Paused = false;
        GetTree().ReloadCurrentScene();
    }

    // The main menu before the first game, and the introduction before a new one. A load asked for from inside a game skips
    // the menu, and a new game goes on from its "New game".
    internal async Task ShowMenu(string directory)
    {
        bool startsNewGame = _startsNewGame;
        _startsNewGame = false;
        if (_loadPath != null) return;
        var menu = new MainMenu(new PlayerArt(directory), Path.GetDirectoryName(QuickSavePath)!);
        AddChild(menu);
        var choice = new TaskCompletionSource<string?>();
        menu.Started += hero =>
        {
            _hero = hero;
            choice.TrySetResult(null);
        };
        menu.Loading = path =>
        {
            if (!File.Exists(path)) return "There is no saved game.";
            choice.TrySetResult(path);
            return null;
        };
        menu.Quitting += () => GetTree().Quit();
        menu.BeforeChoice = () => ShowHall(menu, directory);
        menu.Open();
        if (_hasStopped) menu.Notify(StoppedNotice);
        else if (!startsNewGame && GameSettings.Of(GetTree()) is { } settings) menu.AskBrightness(settings);
        _hasStopped = false;
        if (startsNewGame) menu.Press("newgame");
        _loadPath = await choice.Task;
        if (_loadPath == null)
        {
            menu.Close();
            await ShowIntro(directory);
        }
        _menu = menu;
    }

    // ui_game.bin: "New game" starts world_intro.xml, whose door opens the character choice.
    internal void ShowHall(MainMenu menu, string directory)
    {
        var hall = new IntroHall(directory);
        hall.Finished += () =>
        {
            hall.QueueFree();
            menu.Open();
            menu.ShowPage(choosing: true);
        };
        menu.Close();
        AddChild(hall);
    }

    // What the original shows before the game of each character (ui_choose_pers.bin): his page and then his film. intro.wmv is not part of a
    // new game: ui_game.bin plays it once, when the program opens, before the main menu.
    private async Task ShowIntro(string directory)
    {
        var page = new IntroPage(new PlayerArt(directory), _hero);
        var read = new TaskCompletionSource();
        page.Finished += () => read.TrySetResult();
        AddChild(page);
        await read.Task;
        page.QueueFree();
        var film = new IntroFilm(directory, _hero);
        var over = new TaskCompletionSource();
        film.Finished += () => over.TrySetResult();
        AddChild(film);
        var hints = new KeyHints(film.Layer + 1);
        AddChild(hints);
        hints.Offer(KeyHint.Skip);
        await over.Task;
        hints.QueueFree();
        film.QueueFree();
    }

    private void CloseMenu()
    {
        _menu?.QueueFree();
        _menu = null;
        _loading?.QueueFree();
        _loading = null;
    }

    private MainMenu? _menu;
    private LoadingScreen? _loading;

    private string Say(string message)
    {
        GD.Print($"save_message={System.Text.Json.JsonSerializer.Serialize(message)}");
        _playerSession?.Hud.ShowUpdate(message);
        return message;
    }

    // Called once the new game has run its start: reads the pending save, restores the data and moves the player.
    private async Task<RoomPlayer> ApplyPendingLoad(RoomPlayer player)
    {
        if (_loadPath is not { } path) return player;
        _loadPath = null;
        SaveGame save = SaveGame.ReadFrom(path);
        save.Restore(SavedParts() ?? throw new UnsupportedFormatException("A save needs the local world import."));
        _playerSession!.Resync();
        if (save.Location is { } where)
        {
            // The scene change expects original scene units. It builds the scene and puts the player at the saved place.
            var units = new System.Numerics.Vector3(where.Position.X * RoomGeometry.UnitsPerMeter, where.Position.Y * RoomGeometry.UnitsPerMeter,
                -where.Position.Z * RoomGeometry.UnitsPerMeter);
            player = await Enter(new PlayerPlacement(where.Scene, units, System.Numerics.Vector3.UnitX));
            player.GlobalPosition = new Vector3(where.Position.X, where.Position.Y, where.Position.Z);
            player.Rotation = Vector3.Up * where.Yaw;
            GetViewport().GetCamera3D().Rotation = Vector3.Right * where.Pitch;
            player.Velocity = Vector3.Zero;
        }
        // The start house's door leaves follow the saved sides, wherever the player is.
        foreach (RoomDoor door in _homeRoot?.GetChildren().OfType<RoomDoor>() ?? [])
            if (_services!.Home!.Room.Find(door.ActorName) is { } item) door.SetSide(item.OpenSide);
        _loaded = true;
        Say("Game loaded.");
        return player;
    }
}
#endif
