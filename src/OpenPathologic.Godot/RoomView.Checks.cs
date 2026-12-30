#if IMPORTED_SCENE
using Godot;
using OpenPathologic.Formats;

namespace OpenPathologic.Godot;

// The checks that play the game in a world of its own. Each is one line of the table: _Ready opens the room, makes sure that the world is
// there and runs it.
public sealed partial class RoomView
{
    /// <summary>What a check works on.</summary>
    private sealed record CheckRun(RoomView View, RoomScriptServices Services, PlayerSession Session, RoomDialogue Dialogue, RoomPlayer Player,
        string Directory, string[] Options);

    /// <summary>One check. <paramref name="Run"/> returns true when it goes on in the scene that starts next.</summary>
    private sealed record GameCheck(Func<CheckRun, Task<bool>> Run)
    {
        /// <summary>Whether the arguments after the data folder are right. None, unless the check says so.</summary>
        internal Func<string[], bool> Accepts { get; init; } = options => options.Length == 0;

        /// <summary>What comes before the room opens, such as the choice of the protagonist.</summary>
        internal Func<RoomView, string, Task>? Prepare { get; init; }

        /// <summary>Whether it needs the room where the Bachelor's game starts.</summary>
        internal bool IsBachelor { get; init; } = true;
    }

    private static readonly Dictionary<string, GameCheck> Checks = new()
    {
        ["player-check"] = Check(run => PlayerCheck.Run(run.View, run.Services, run.Session, run.View._clock, run.Directory)),
        ["journal-check"] = Check(run => JournalCheck.Run(run.Services, run.Session, run.Directory)),
        ["ui-windows-check"] = Check(run => UiWindowsCheck.Run(run.Services, run.Session)),
        ["inventory-check"] = Check(run => InventoryCheck.Run(run.Services, run.Session, run.View._clock)),
        ["ending-check"] = Check(run => EndingCheck.Run(run.View, run.Services, run.Session, failed: run.Options.Length != 0)) with
        {
            Accepts = options => options is [] or ["--failed"]
        },
        ["repair-check"] = Check(run => RepairCheck.Run(run.View, run.Services, run.Session, run.Dialogue)),
        ["talk-camera-check"] = Check(run => TalkCameraCheck.Run(run.View, run.Services, run.Session, run.Dialogue)),
        ["hands-check"] = Check(run => HandsCheck.Run(run.View, run.Session)),
        ["town-containers-check"] = Check(run => TownContainersCheck.Run(run.View, run.Services, run.Session, run.Directory)),
        ["usables-check"] = Check(run => UsablesCheck.Run(run.View, run.Services, run.Player, run.Directory)),
        ["characters-check"] = Check(run => CharactersCheck.Run(run.View, run.Services, run.Directory)),
        ["solids-check"] = Check(run => SolidsCheck.Run(run.View)),
        ["sleep-check"] = Check(run => SleepCheck.Run(run.View, run.Services, run.Session)),
        ["pace-check"] = Check(run => PaceCheck.Run(run.View, run.Services, run.Session, run.Player)),
        ["notebook-test"] = Check(run => NotebookTest.Run(run.View, run.Services, run.Session, run.Player)) with
        {
            Accepts = _ => true,
            Prepare = (view, _) => NotebookTest.Prepare(view)
        },
        ["idlers-check"] = Check(run => IdlersCheck.Run(run.View, run.Services)),
        ["clock-check"] = Check(run => ClockCheck.Run(run.View, run.Services, run.View._worldHost!)),
        ["lockpick-check"] = Check(run => LockpickCheck.Run(run.View, run.Services, run.Session, isAll: run.Options.Length != 0)) with
        {
            Accepts = options => options is [] or ["all"]
        },
        ["day-one-check"] = Check(run => DayOneCheck.Run(run.View, run.Services, run.Session, run.Directory, run.Options[0])) with
        {
            Accepts = options => options is ["1" or "2" or "3" or "4" or "5" or "6" or "whole"]
        },
        // These start the scene again, by a load or a new game, and go on there.
        ["menu-check"] = new(run => MenuCheck.Run(run.View, run.Session, run.Directory)),
        ["save-load-check"] = new(run => SaveLoadCheck.Run(run.View, run.Services, run.Session, run.Dialogue, run.Directory)),
        ["street-floor-check"] = new(run => StreetFloorCheck.Run(run.View, run.Services)),
        ["music-check"] = new(run => MusicCheck.Run(run.View, run.Services, run.Directory)),
        ["shops-check"] = new(run => ShopsCheck.Run(run.View, run.Services, run.Session)),
        ["tavern-check"] = new(run => TavernCheck.Run(run.View, run.Services, run.Session)),
        ["steal-check"] = new(run => StealCheck.Run(run.View, run.Services, run.Session, run.Directory)),
        ["d1q02-check"] = new(run => AnnaQuestCheck.Run(run.View, run.Services, run.Session)),
        ["powder-house-check"] = new(run => PowderHouseCheck.Run(run.View, run.Services, run.Session)),
        ["grave-food-check"] = new(run => GraveFoodCheck.Run(run.View, run.Services, run.Session)),
        ["demo-end-check"] = new(run => DemoEndCheck.Run(run.View, run.Services, run.Session, run.Dialogue, run.Directory)),
        ["npc-talk-check"] = new(async run =>
        {
            // Each NPC starts a new world.
            bool isMore = await NpcTalkCheck.Run(run.View, run.Services, run.View.GetViewport().GetCamera3D(), run.Dialogue, run.Directory,
                run.Options is [var expected] ? expected : null, run.Options is [_, var part] ? part[0] - '0' : null);
            if (isMore) run.View.GetTree().ReloadCurrentScene();
            return isMore;
        })
        { Accepts = options => options.Length < 2 || options is ["--part", "1" or "2" or "3"] },
        ["klara-check"] = new(run => KlaraCheck.Run(run.View, run.Services, run.Session)) { IsBachelor = false, Prepare = KlaraCheck.Prepare },
        ["haruspex-check"] = Haruspex(run => HaruspexCheck.Run(run.View, run.Services, run.Session, run.Directory)),
        ["b1q01-check"] = Haruspex(run => BurahQuestCheck.Run(run.View, run.Services, run.Session)),
        ["b1q02-check"] = Haruspex(run => BurahSideQuestCheck.Run(run.View, run.Services, run.Session, run.Options.Length != 0)) with
        {
            Accepts = options => options is [] or ["--full-film"]
        },
        ["b1q04-check"] = Haruspex(run => BurahStationCheck.Run(run.View, run.Services, run.Session))
    };

    private static GameCheck Check(Action<CheckRun> run) => new(each =>
    {
        run(each);
        return Task.FromResult(false);
    });

    private static GameCheck Check(Func<CheckRun, Task> run) => new(async each =>
    {
        await run(each);
        return false;
    });

    private static GameCheck Haruspex(Func<CheckRun, Task<bool>> run) => new(run)
    {
        IsBachelor = false,
        Prepare = (view, _) =>
        {
            HaruspexCheck.Prepare(ref view._hero);
            return Task.CompletedTask;
        }
    };

    // Returns true when the check goes on in the scene that starts next.
    private async Task<bool> RunCheck(string name, GameCheck check, string directory, string[] options, Func<string, Task<RoomPlayer>> openRoom, bool isDefault)
    {
        if (!check.Accepts(options)) throw new ArgumentException($"Unexpected options of {name}.");
        if (check.Prepare != null) await check.Prepare(this, directory);
        RoomPlayer player = await openRoom(directory);
        if (_services?.World?.Quests == null || _worldHost == null || _playerSession == null || _dialogue == null || check.IsBachelor && !isDefault)
            throw new UnsupportedFormatException($"{name} requires the local world and scene scripts.");
        return await check.Run(new CheckRun(this, _services, _playerSession, _dialogue, player, directory, options));
    }
}
#endif
