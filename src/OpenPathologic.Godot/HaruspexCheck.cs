#if IMPORTED_SCENE
using Godot;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Runtime;
using static OpenPathologic.Godot.CheckTools;

namespace OpenPathologic.Godot;

/// <summary>ENG-83 (<c>haruspex-check</c>): a new game as the Haruspex starts in the street, with his own state, things, figure, diary
/// and map; he walks, goes through a door and back, and his game saves and loads. Then a Bachelor's game starts and saves, and each save
/// loads from the other's game. Every start builds the scene again, so the step is kept outside it.</summary>
internal static class HaruspexCheck
{
    private enum Step { NewHaruspex, SameLoad, NewBachelor, LoadFromBachelor, LoadFromHaruspex }

    private static readonly string Folder = ProjectSettings.GlobalizePath("user://haruspex-check");
    private static Step _step;
    private static Vector3 _saved;

    private static string HisSave => Path.Combine(Folder, "haruspex.json");
    private static string OtherSave => Path.Combine(Folder, "bachelor.json");

    /// <summary>Chooses who the next new game is, as the menu does. A pending load decides by itself.</summary>
    internal static void Prepare(ref Protagonist hero)
    {
        if (!Imported.CanPlay(Protagonist.Haruspex)) throw new UnsupportedFormatException("Missing the Haruspex's import.");
        hero = _step == Step.NewBachelor ? Protagonist.Bachelor : Protagonist.Haruspex;
    }

    /// <summary>Runs one step. True when the scene starts again for the next one.</summary>
    internal static async Task<bool> Run(RoomView view, RoomScriptServices services, PlayerSession session, string directory)
    {
        WorldStart world = services.World!;
        GD.Print($"haruspex_step={_step} hero={world.Hero.Key} clock={services.Host.Clock.Elapsed} scene={world.PlayerScene}");
        switch (_step)
        {
            case Step.NewHaruspex:
                if (Directory.Exists(Folder)) Directory.Delete(Folder, recursive: true);
                CheckStart(view, services, session);
                CheckWindows(view, session, world, "model:NPC_Burah", 300);
                await CheckWalk(view);
                await CheckDoor(view, services);
                Save(view, HisSave);
                _step = Step.SameLoad;
                view.QuickLoad(HisSave);
                return true;
            case Step.SameLoad:
                CheckLoaded(view, world, Protagonist.Haruspex);
                Require(session.State.Money == 480 && world.Quests!.Diary.Entries.Count(entry => entry.Id == 562) == 1, "His game did not come back.");
                _step = Step.NewBachelor;
                view.GetTree().ReloadCurrentScene();
                return true;
            case Step.NewBachelor:
                Require(world.Hero == Protagonist.Bachelor && Equals(world.Variables["branch"], 0) && world.PlayerScene == "cot_eva_danko.isc" &&
                    session.State.Money == 1430 && services.Host.Clock.TimeOfDay == GameClock.NewGameTime, "The Bachelor's new game changed.");
                Save(view, OtherSave);
                IReadOnlyList<SaveSlot> slots = SaveSlots.List(Folder);
                Require(slots.Count == 2 && slots.Single(slot => slot.Path == HisSave).Hero == Protagonist.Haruspex &&
                    slots.Single(slot => slot.Path == OtherSave).Hero == Protagonist.Bachelor, "The list must tell whose game each one is.");
                _step = Step.LoadFromBachelor;
                view.QuickLoad(HisSave);
                return true;
            case Step.LoadFromBachelor:
                CheckLoaded(view, world, Protagonist.Haruspex);
                _step = Step.LoadFromHaruspex;
                view.QuickLoad(OtherSave);
                return true;
            default:
                CheckLoaded(view, world, Protagonist.Bachelor);
                Require(world.PlayerScene == "cot_eva_danko.isc" && session.State.Money == 1430, "The Bachelor's game did not come back.");
                Directory.Delete(Folder, recursive: true);
                GD.Print("Haruspex check passed.");
                return false;
        }
    }

    private static RoomPlayer Player(RoomView view) => view.GetChildren().OfType<RoomPlayer>().Single();

    // world_burah.bin R21 and R59, player_burah.xml.
    private static void CheckStart(RoomView view, RoomScriptServices services, PlayerSession session)
    {
        WorldStart world = services.World!;
        ScenePoint birth = WorldStart.FindLocator(world.Quests!.OutdoorPoints, "pt_birth_Burah") ?? throw new InvalidOperationException("No birth point.");
        float offset = Player(view).GlobalPosition.DistanceTo(RoomGeometry.PositionMeters(birth.Position));
        PlayerState state = session.State;
        GD.Print($"haruspex_start offset_m={offset} position_m={Player(view).GlobalPosition} health={state.Health} hunger={state.Hunger} tiredness={state.Tiredness} " +
            $"reputation={state.Reputation} money={state.Money} items={string.Join(',', session.Inventory.Stacks.Select(stack => $"{stack.Name}:{stack.Count}"))} weapon={session.Gear.Weapon ?? "none"}");
        Require(world.Hero == Protagonist.Haruspex && Equals(world.Variables["branch"], 1), "The world is not his.");
        Require(view.TownPlayer != null && world.PlayerScene == WorldStart.OutdoorScene && offset < 1.5f, "He must start in the street.");
        Require(Math.Abs(services.Host.Clock.Elapsed.TotalHours - (GameClock.NewGameTime.Hour + 2 / 3.0)) < 0.01 &&
            view.WorldHost!.Clock.Elapsed == services.Host.Clock.Elapsed, "His script lets forty minutes pass.");
        Require(Math.Abs(state.Health - 0.3) < 0.02 && Math.Abs(state.Reputation - 0.2) < 1e-6 && Math.Abs(state.Hunger - 0.45) < 0.05 &&
            Math.Abs(state.Tiredness - 0.55) < 0.05 && state.Money == 480, "His state is not that of player_burah.xml.");
        Require(session.Inventory.Stacks.Count == 7 && session.Inventory.Count("Scalpel") == 0 && session.Gear.Weapon == null, "His things are not those of player_burah.xml.");
        Require(world.Quests.Diary.Entries is [{ Id: 562, Text.Length: > 0 }], "The diary must open with his mission.");
    }

    internal static void CheckWindows(RoomView view, PlayerSession session, WorldStart world, string figure, int title)
    {
        session.ToggleInventory();
        Require(session.Items.Bag.FigureKind == figure, $"The inventory shows {session.Items.Bag.FigureKind}.");
        session.ToggleInventory();
        session.ToggleJournal(Key.M);
        JournalWindow journal = session.Journal!;
        Vector3 feet = Player(view).GlobalPosition;
        Require(journal.Visible && journal.TownMap?.PlayerSpot is { } spot &&
            spot.DistanceTo(journal.TownMap.ToMap(feet.X * RoomGeometry.UnitsPerMeter, -feet.Z * RoomGeometry.UnitsPerMeter)) < 2, "The map does not show the player.");
        // The drawing is another file; a missing one would throw.
        journal.ShowDrawing(true);
        Require(journal.DrawingShown, "The drawing does not show.");
        session.ToggleJournal(Key.Escape);
        Require(!session.HasOpenWindow, "The map did not close.");
        Require(world.Quests!.World.Hero.FirstTitle == title && MorningReport.TitleText(1, world.Hero) == title, "The days have other titles.");
    }

    internal static async Task CheckWalk(RoomView view, string key = "haruspex")
    {
        RoomPlayer player = Player(view);
        Vector3 start = player.GlobalPosition;
        float farthest = 0;
        // One of the four ways out of the start must be free.
        for (int side = 0; side < 4; side++)
        {
            player.GlobalPosition = start;
            player.Rotation = Vector3.Up * side * Mathf.Pi / 2;
            for (int i = 0; i < 120; i++)
            {
                await view.ToSignal(view.GetTree(), SceneTree.SignalName.PhysicsFrame);
                player.Walk(new Vector2(0, -1), 1 / 60f);
            }
            farthest = Math.Max(farthest, new Vector2(player.GlobalPosition.X - start.X, player.GlobalPosition.Z - start.Z).Length());
            Require(player.GlobalPosition.Y > start.Y - 3, "The player fell through the ground.");
        }
        GD.Print($"{key}_walk farthest_m={farthest}");
        Require(farthest > 2, "The player cannot walk.");
        player.GlobalPosition = start;
    }

    // The nearest door of the town that is open and leads inside, in and out again.
    internal static async Task CheckDoor(RoomView view, RoomScriptServices services, string key = "haruspex")
    {
        ObjectRoom town = services.Town!.Room;
        Vector3 start = Player(view).GlobalPosition;
        IReadOnlyList<ScenePoint> points = services.World!.Quests!.OutdoorPoints;
        var doors = from door in town.Objects
                    where door.Name.Contains("@door", StringComparison.Ordinal) && door.GetProperty("locked") == 0
                    let point = WorldStart.FindLocator(points, "pt_" + door.Name)
                    where point != null
                    orderby RoomGeometry.PositionMeters(point.Position).DistanceTo(start)
                    select door.Name;
        foreach (string door in doors.Take(10))
        {
            Task? before = view.PendingChange;
            if (!await LockpickCheck.Stand(view, services, door) || !services.TryUse(view.GetViewport().GetCamera3D()) ||
                view.PendingChange == null || view.PendingChange == before)
            {
                GD.Print($"{key}_door_skipped={door}");
                continue;
            }
            await view.PendingChange;
            string inside = services.Objects!.Scene;
            string? exit = services.Objects.Objects.FirstOrDefault(item => item.Name.StartsWith('i') && item.Name.Contains("@door1", StringComparison.Ordinal))?.Name;
            GD.Print($"{key}_door={door} scene={inside} exit={exit}");
            Require(inside != WorldStart.OutdoorScene && exit != null, $"{door} does not lead inside.");
            before = view.PendingChange;
            Require(services.Use(exit, view.GetViewport().GetCamera3D().GlobalPosition) && view.PendingChange != before, $"{exit} does not lead out.");
            await view.PendingChange;
            Require(view.TownPlayer != null, "The player did not come back to the street.");
            return;
        }
        throw new InvalidOperationException("No open door leads inside.");
    }

    private static void Save(RoomView view, string path)
    {
        _saved = Player(view).GlobalPosition;
        string? reason = view.Save(path, null);
        Require(reason == null && File.Exists(path), $"The game was not saved: {reason}");
    }

    private static void CheckLoaded(RoomView view, WorldStart world, Protagonist hero)
    {
        Require(view.WasLoaded && world.Hero == hero && Equals(world.Variables["branch"], hero.Branch), $"The save must open as {hero.Key}.");
        if (hero == Protagonist.Haruspex && _step == Step.SameLoad)
            Require(Player(view).GlobalPosition.DistanceTo(_saved) < 0.1f && view.TownPlayer != null, "He is not where he was.");
    }
}
#endif
