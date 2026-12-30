#if IMPORTED_SCENE
using Godot;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Runtime;
using static OpenPathologic.Godot.CheckTools;

namespace OpenPathologic.Godot;

/// <summary>ENG-118: start in the street, save after visiting a house, then load in both directions with each other campaign.</summary>
internal static class KlaraCheck
{
    private enum Step { Start, Reload, StartOther, LoadKlara, LoadOther }

    private static readonly string Folder = ProjectSettings.GlobalizePath("user://klara-check");
    private static string SaveOf(Protagonist hero) => Path.Combine(Folder, hero.Key + ".json");

    // Reloading the scene replaces the view, but the check continues.
    private static Step _step;
    private static Protagonist _other = Protagonist.Bachelor;
    private static Vector3 _saved;

    internal static async Task Prepare(RoomView view, string directory)
    {
        if (!Imported.CanPlay(Protagonist.Klara)) throw new UnsupportedFormatException("Missing Klara's import.");
        if (_step is Step.Start or Step.StartOther)
            await MenuCheck.CheckNewGame(view, directory, _step == Step.Start ? Protagonist.Klara : _other);
    }

    internal static async Task<bool> Run(RoomView view, RoomScriptServices services, PlayerSession session)
    {
        WorldStart world = services.World!;
        GD.Print($"klara_step={_step} hero={world.Hero.Key} clock={services.Host.Clock.Elapsed} scene={world.PlayerScene}");
        Protagonist expected = _step is Step.StartOther or Step.LoadOther ? _other : Protagonist.Klara;
        Require(world.Hero == expected && Equals(world.Variables["branch"], expected.Branch) && services.Self == expected.HomeScene,
            $"Wrong world for {expected.Key}.");
        Require(view.WasLoaded == (_step is Step.Reload or Step.LoadKlara or Step.LoadOther), "Unexpected load state.");
        if (expected == Protagonist.Klara)
        {
            Require(view.TownPlayer != null && world.PlayerScene == WorldStart.OutdoorScene, "Klara must be outside.");
            Require(world.Quests!.Diary.Entries is [{ Id: 567, TextId: 530581, Text.Length: > 0 }], "Missing Klara's mission.");
            CheckState(session);
        }
        else if (expected == Protagonist.Bachelor)
            Require(world.PlayerScene == "cot_eva_danko.isc" && session.State.Money == 1430, "Wrong Bachelor's game.");
        else
            Require(view.TownPlayer != null && session.State.Money == 480, "Wrong Haruspex's game.");

        switch (_step)
        {
            case Step.Start:
                if (Directory.Exists(Folder)) Directory.Delete(Folder, recursive: true);
                ScenePoint birth = WorldStart.FindLocator(world.Quests!.OutdoorPoints, "pt_birth_Klara") ?? throw new InvalidOperationException("No birth point.");
                float offset = view.TownPlayer!.GlobalPosition.DistanceTo(RoomGeometry.PositionMeters(birth.Position));
                GD.Print($"klara_start offset_m={offset} items={string.Join(',', session.Inventory.Stacks.Select(stack => $"{stack.Name}:{stack.Count}"))}");
                // The absolute start hour is provisional. Unlike Burah, her script adds no time.
                Require(offset < 1.5f && services.Host.Clock.Day == 1 && services.Host.Clock.TimeOfDay == GameClock.NewGameTime &&
                    view.WorldHost!.Clock.Elapsed == services.Host.Clock.Elapsed, "Wrong placement or start delay.");
                session.ToggleJournal(Key.J);
                Require(session.Journal is { Visible: true, IsMap: false, IsLetters: false }, "The diary did not open.");
                session.ToggleJournal(Key.Escape);
                HaruspexCheck.CheckWindows(view, session, world, "model:NPC_Klara", 324);
                await HaruspexCheck.CheckWalk(view, "klara");
                await HaruspexCheck.CheckDoor(view, services, "klara");
                _saved = view.TownPlayer!.GlobalPosition;
                Save();
                _step = Step.Reload;
                view.QuickLoad(SaveOf(Protagonist.Klara));
                return true;
            case Step.Reload:
            case Step.LoadKlara:
                Require(view.TownPlayer!.GlobalPosition.DistanceTo(_saved) < 0.1f, "Klara's saved position changed.");
                if (_step == Step.Reload) return StartOther();
                _step = Step.LoadOther;
                view.QuickLoad(SaveOf(_other));
                return true;
            case Step.StartOther:
                Save();
                _step = Step.LoadKlara;
                view.QuickLoad(SaveOf(Protagonist.Klara));
                return true;
            default:
                if (_other == Protagonist.Bachelor && Imported.CanPlay(Protagonist.Haruspex))
                {
                    _other = Protagonist.Haruspex;
                    return StartOther();
                }
                IReadOnlyList<SaveSlot> slots = SaveSlots.List(Folder);
                Require(slots.Count == Protagonist.All.Count(Imported.CanPlay), "One save per imported campaign is expected.");
                foreach (Protagonist hero in Protagonist.All.Where(Imported.CanPlay))
                    Require(slots.Single(slot => slot.Path == SaveOf(hero)).Hero == hero, $"Wrong save slot for {hero.Key}.");
                Directory.Delete(Folder, recursive: true);
                GD.Print("Klara check passed.");
                return false;
        }

        void Save()
        {
            string path = SaveOf(world.Hero);
            string? reason = view.Save(path, null);
            Require(reason == null && File.Exists(path), $"The game was not saved: {reason}");
        }

        bool StartOther()
        {
            _step = Step.StartOther;
            view.GetTree().ReloadCurrentScene();
            return true;
        }
    }

    private static void CheckState(PlayerSession session)
    {
        PlayerState state = session.State;
        Require(state.Health == 1 && Math.Abs(state.Reputation - 0.33) < 1e-6 && state.Hunger == 0.5 && state.Tiredness == 0.5 &&
            state.Money == 0 && state.Immunity == 1 && state.Disease == 0 && state.FinderLevel == 1 && state.FinderCharge == 100 &&
            state.AttackDistance == 160 && state.EyesHeightCentimeters == 140, "Wrong player_klara.xml state.");
        Inventory bag = session.Inventory;
        Require(bag.Count("lockpick") == 2 && bag.Count("drapery") == 1 && bag.Count("tourniquet") == 1 && bag.Count("morfin") == 1 &&
            bag.Count("milk") == 1 && bag.Count("fresh_meat") == 1 && bag.Count("hook") == 3 && bag.Count("flower") == 2 &&
            bag.Count("needle") == 2 && bag.Count("kerosene") == 30 && bag.Stacks.Count == 10 && session.Gear.Weapon == null, "Wrong starting items.");
    }
}
#endif
