using Godot;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Strings;
using OpenPathologic.Formats.Vfs;
using OpenPathologic.Runtime;
using System.Text;

namespace OpenPathologic.Godot;

/// <summary>The protagonist's own state in the running game (ENG-33 D1-F): stats and money, the lantern (F), the crouch
/// (Ctrl, with Shift reserved for running), the HUD readout and the sleep window the bed opens. It follows
/// whichever player owns the current camera, so the room and the town share one session. Since ENG-33 D1-V it also owns the
/// player's items (<see cref="Inventory"/>, the window of key <c>I</c>) and shares them with the world's scripts. Not thread-safe.</summary>
internal sealed partial class PlayerSession : Node
{
    private static readonly StringName EyeBaseMeta = "player_eye_base";

    private readonly GameClock _clock;
    private readonly Action<TimeSpan> _advance;
    private readonly IReadOnlyDictionary<int, string> _uiStrings;
    private readonly QuestWorld? _quests;
    private string _directory = "";
    private readonly PlayerArt _art;

    private PlayerSession(PlayerState state, Inventory inventory, IReadOnlyDictionary<int, string> texts, PlayerArt art, GameClock clock,
        Action<TimeSpan> advance, QuestWorld? quests, PeopleTable? people, Protagonist hero)
    {
        State = state;
        _uiStrings = art.Strings;
        _art = art;
        Inventory = inventory;
        Gear = new PlayerGear(state.Kerosene) { Inventory = inventory, Finder = new Plaguefinder(state.FinderLevel, state.FinderCharge) };
        Sleep = new PlayerSleep(state);
        Hud = new PlayerHud(art);
        Window = new PlayerSleepWindow(art, state, Sleep);
        Items = new InventoryWindow(art, inventory, texts, hero)
        {
            UseItem = UseItem,
            CanUse = CanUse,
            CanEquip = name => PlayerGear.CanEquip(inventory.Catalog.Find(name)),
            IsEquipped = Gear.IsEquipped,
            ConditionOf = name => inventory.Catalog.Find(name)?.Weapon == "scalpel" ? state.ScalpelDurability : Gear.Condition(name),
            EquipItem = ToggleEquipped,
            DropItem = DropToGround,
            TimeText = () => PlayerHud.FormatClock(clock)
        };
        Character = new CharacterWindow(art, state, Gear, clock, () => quests?.World.Variables);
        People = new PeopleWindow(art, texts, people, () => quests?.World.Variables);
        Repair = new RepairWindow(art, inventory, Items.Tip);
        Scope = new MicroscopeWindow(art, inventory, (name, value) => { if (quests != null) quests.World.Call("SetVariable", [name, value]); });
        Steps = new FootSteps(art.Directory);
        Day = new DayWindow(art);
        Ending = new GameEnding(art);
        Death = new MainMenu(art, SaveFolder);
        Pause = new MainMenu(art, SaveFolder, inGame: true);
        Ending.Finished += Death.Open;
        Death.BeforeChoice = StartAgain;
        Death.Loading = LoadSave;
        Death.Quitting += () => GetTree().Quit();
        Pause.BeforeChoice = StartAgain;
        Pause.Loading = LoadSave;
        Pause.Quitting += () => GetTree().Quit();
        Pause.Continued += ClosePause;
        Pause.Saving = WriteSave;
        _quests = quests;
        Lights?.UseWeather(quests?.Weather);
        // Hypothesis (ENG-43c): the starting scalpel is in hand, as Combat already preferred it before there was equipment.
        Gear.ToggleEquipped(inventory, PlayerGear.DefaultWeapon);
        if (quests != null)
        {
            quests.Combat.Gear = Gear;
            Hands = new PlayerHands(art, Gear, inventory, quests);
            quests.Diary.IncludeMission();
            Journal = new JournalWindow(art, quests);
            Journal.MapPicked += TeleportToMapPoint;
        }
        _clock = clock;
        _advance = advance;
    }

    internal PlayerState State { get; }
    /// <summary>The player's items, the ones the world's scripts give and take.</summary>
    internal Inventory Inventory { get; }
    /// <summary>The inventory window (key I).</summary>
    internal InventoryWindow Items { get; }
    internal JournalWindow? Journal { get; }
    /// <summary>The character sheet (key C).</summary>
    internal CharacterWindow Character { get; }
    /// <summary>The list of known people, opened by its key, the character sheet's button or a script's <c>ShowWindow "people.xml"</c>.</summary>
    internal PeopleWindow People { get; }
    /// <summary>The microscope, opened by a script's <c>ShowWindow "microscope.xml"</c> (ENG-43q).</summary>
    internal MicroscopeWindow Scope { get; }
    /// <summary>The repairs of the street workers and women (ENG-52).</summary>
    internal RepairWindow Repair { get; }

    /// <summary>The game data directory this session was created with (checks read more files from it).</summary>
    internal string DataDirectory => _directory;
    internal PlayerGear Gear { get; }
    internal PlayerSleep Sleep { get; }
    internal PlayerHud Hud { get; }
    internal PlayerSleepWindow Window { get; }
    /// <summary>The main menu, as it returns after the player's death (<c>GameOver("gameover.xml")</c>).</summary>
    internal MainMenu Death { get; }

    /// <summary>The menu Escape opens over the game, which stops the whole tree (<c>ingame.xml</c>).</summary>
    internal MainMenu Pause { get; }

    /// <summary>The texts of a morning and the narrator at midnight.</summary>
    internal DayWindow Day { get; }

    /// <summary>The player's fall or the picture of a failed day, before the menu.</summary>
    internal GameEnding Ending { get; }

    /// <summary>The player's hands and weapon in front of the eyes; null without the world's scripts.</summary>
    internal PlayerHands? Hands { get; }

    /// <summary>The steps of the player and of the people around.</summary>
    internal FootSteps Steps { get; }

    /// <summary>Who trades with the player looks at him.</summary>
    internal DealTurn Deal { get; } = new();

    /// <summary>Whether the fists are up.</summary>
    internal bool IsBlocking => _quests?.Combat.IsBlocking == true;

    /// <summary>Whether the game has ended: its ending or the menu is on screen.</summary>
    internal bool IsOver => _isStopped || Death.Visible || Ending.IsPlaying;
    /// <summary>The light sliders, one of the <see cref="DevTools"/>.</summary>
    internal LightPanel? Lights { get; } = DevTools.AreOn ? new LightPanel() : null;

    /// <summary>Reads the protagonist's Extras (<c>player_danko.xml</c>) and builds the session under <paramref name="parent"/>. With
    /// <paramref name="manual"/> the caller supplies frame time through <see cref="Tick"/> and no live input is read.
    /// <paramref name="advance"/> moves the game clock and everything attached to it, including <see cref="Advance"/>.
    /// With a <paramref name="world"/> the player's items become the world's, so scripts of rooms and quest actors give and
    /// take them.</summary>
    internal static PlayerSession Create(Node parent, string directory, GameClock clock, Action<TimeSpan> advance, bool manual,
        WorldStart? world = null)
    {
        using var actors = VfsArchive.Open(Path.Combine(directory, "Actors.vfs"), useCp1251: true);
        int budget = 1024 * 1024;
        Protagonist hero = world?.Hero ?? Protagonist.Bachelor;
        VfsEntry entry = actors.GetEntry(hero.Player);
        string xml = Encoding.UTF8.GetString(RoomBuilder.Read(actors, entry, budget, ref budget));
        var state = PlayerState.FromExtras(xml);
        ItemCatalog catalog;
        ItemPrices prices;
        IReadOnlyDictionary<int, string> texts;
        using (var worlds = VfsArchive.Open(Path.Combine(directory, "World.vfs"), useCp1251: true))
        {
            catalog = ItemCatalog.Read(worlds);
            prices = ItemPrices.Read(worlds);
        }
        using (var strings = VfsArchive.Open(Path.Combine(directory, "Strings.vfs"), useCp1251: true))
            texts = MainStringsReader.Read(strings);
        var inventory = new Inventory(catalog, state, state.StartingItems) { ExtrasItems = extras => ReadExtrasItems(directory, extras), Prices = prices };
        if (world != null) world.Inventory = inventory;
        if (world?.Quests is { } quests) quests.Trade.TermsOf = extras => TradeTerms.Parse(ReadExtrasText(directory, extras));
        world?.Quests?.Combat.Configure(ReadExtras("d1q03_butcher.xml"), ReadExtras("butcher_common.xml"));

        string ReadExtras(string name) => Encoding.UTF8.GetString(RoomBuilder.Read(actors, actors.GetEntry(name), budget, ref budget));
        var session = new PlayerSession(state, inventory, texts, new PlayerArt(directory), clock, advance, world?.Quests,
            PeopleWindow.ReadTable(directory), hero)
        { Name = "PlayerSession" };
        if (session.Journal != null) session.AddChild(session.Journal);
        if (session.Hands != null) session.AddChild(session.Hands);
        session.Steps.AddToGroup(nameof(FootSteps));
        session.AddChild(session.Steps);
        session.AddChild(session.Deal);
        session.AddChild(session.Hud);
        session.AddChild(session.Window);
        session.AddChild(session.Items);
        session.AddChild(session._groundHolder);
        session.AddChild(session.Character);
        session.AddChild(session.People);
        session.AddChild(session.Scope);
        session.AddChild(session.Repair);
        session.AddChild(session.Day);
        session.AddChild(session.Ending);
        session.AddChild(session.Death);
        session.AddChild(session.Pause);
        if (session.Lights != null) session.AddChild(session.Lights);
        session._directory = directory;
        session.Window.Closed += session.OnWindowClosed;
        session.Items.Closed += session.OnWindowClosed;
        session.Character.Closed += session.OnWindowClosed;
        session.People.Closed += session.OnWindowClosed;
        session.Scope.Closed += session.OnWindowClosed;
        session.Repair.Closed += session.OnWindowClosed;
        session.Character.PeopleRequested += session.OpenPeople;
        if (manual)
        {
            session.SetProcess(false);
            session.SetProcessUnhandledInput(false);
        }
        parent.AddChild(session);
        session.Refresh();
        return session;
    }

    private bool IsOutdoors => _quests?.TownShown ?? CurrentScene == WorldStart.OutdoorScene;

    /// <summary>The key of the scene the player is in.</summary>
    internal string CurrentScene => _quests?.World.PlayerScene ?? WorldStart.OutdoorScene;

    // A later script may ask for the items of any Extras: read them when asked, never keeping the archive open.
    private static IReadOnlyList<ItemAmount> ReadExtrasItems(string directory, string extras) => ItemExtras.Parse(ReadExtrasText(directory, extras));

    private static string ReadExtrasText(string directory, string extras)
    {
        using var actors = VfsArchive.Open(Path.Combine(directory, "Actors.vfs"), useCp1251: true);
        int budget = 1024 * 1024;
        return Encoding.UTF8.GetString(RoomBuilder.Read(actors, actors.GetEntry(extras), budget, ref budget));
    }

    /// <summary>Applies game time that already passed on the clock to the stats.</summary>
    internal void Advance(TimeSpan duration) => State.Advance(duration);

    internal void Refresh()
    {
        // Health from any cause, not only the fight: the stats can run it out too (player_danko handler 16).
        if (_quests != null && !IsOver && _quests.Combat.CheckPlayerDeath()) ShowDeath();
        else if (_quests is { World.IsGameOver: true } && !IsOver) ShowDeath(failed: true);
        Gear.Prune(Inventory);
        Gear.AgeClothes(Inventory.Catalog, _clock.Elapsed.TotalHours);
        Hud.Refresh(State);
        Hud.ShowFinder(Gear.Finder);
        Hud.Cover(Items.Visible);
        if (Window.Visible) Window.Refresh();
        if (Character.Visible) Character.Refresh();
        Journal?.Refresh();
        ShowInventoryChanges();
        if (_refusals != Inventory.Refused.Count)
        {
            _refusals = Inventory.Refused.Count;
            ShowNoRoom(Inventory.Refused[^1].Name);
        }
        if (_quests == null) return;
        ShowTrade(_quests.Trade);
        if (_quests.Repair.IsOpen && !HasOpenWindow && !IsOver)
        {
            FreezeForDeal();
            Repair.Open(_quests.Repair);
        }
        if (!_quests.Trade.IsOpen && !_quests.Repair.IsOpen) Deal.Leave();
        ShowLoot();
        // Another window keeps the request waiting; the open map is what was asked for, and must not come back once closed.
        if (Journal is { Visible: true }) _quests.TakeMapRequest();
        if (Journal is { Visible: false } && !IsOver && !HasOpenWindow && _quests.TakeMapRequest()) ToggleJournal(Key.M);
        // One-argument messages go straight to ScriptHost. Day-one helpers send 7 after AddChild and 6 after AddMessage.
        Diary diary = _quests.Diary;
        if (_updates != diary.UpdateCount)
        {
            _updates = diary.UpdateCount;
            Hud.ShowNotice("diary");
            PlayItemSound("diary_update");
        }
        ShowWindowMessages(_quests.WindowMessages);
        if (_letters < _quests.Host.Messages.Count)
        {
            _letters = _quests.Host.Messages.Count;
            Hud.ShowNotice("mail");
            PlayItemSound("mail_received");
        }
    }

    public override void _Process(double delta) => Tick(delta, Sneaking());

    private void TickHands(double realSeconds, Camera3D? camera)
    {
        if (Hands == null) return;
        // A check says itself what is held; live input counts only while the mouse looks around.
        if (IsProcessing())
        {
            bool live = Input.MouseMode == Input.MouseModeEnum.Captured && !HasOpenWindow;
            Hands.Held = live ? (KeyMap.IsHeld(KeyMap.Shoot), KeyMap.IsHeld(KeyMap.AltShoot)) : default;
        }
        Hands.Tick(realSeconds, camera?.GetParent() is RoomPlayer ? camera : null, IsOver || State.IsSleeping);
    }

    /// <summary>One frame of real time: crouch, lantern, sleep clock and readouts.</summary>
    internal void Tick(double realSeconds, bool sneak)
    {
        Camera3D? camera = GetViewport().GetCamera3D();
        Day.Tick(realSeconds);
        Ending.Tick(realSeconds);
        Gear.UpdateEyes(sneak, realSeconds);
        // During a talk the view is elsewhere: the last step dies out meanwhile, and not when it comes back.
        if (((camera as TalkCamera)?.Listener ?? camera?.GetParent() as RoomPlayer) is { } player)
        {
            player.State = State;
            player.ForgetReleasedKeys();
            player.Landed ??= speed => _quests?.Combat.Land(speed);
            Camera3D eyes = player.Eyes;
            if (!eyes.HasMeta(EyeBaseMeta)) eyes.SetMeta(EyeBaseMeta, eyes.Position.Y);
            // In a cutscene or a window the player stands still, whatever the last speed was.
            Vector3 sway = player.IsPhysicsProcessing() ? Steps.Tick(realSeconds, player, sneak, IsOutdoors) : Vector3.Zero;
            eyes.Position = new Vector3(sway.X, eyes.GetMeta(EyeBaseMeta).AsSingle() * (float)Gear.EyesCoefficient + sway.Y, eyes.Position.Z);
        }
        TickHands(realSeconds, camera);
        Gear.Burn(realSeconds, State.IsSleeping);
        Gear.Finder.Tick(realSeconds, State.IsSleeping);
        if (Input.MouseMode == Input.MouseModeEnum.Captured || !IsProcessing()) Hud.Tick(realSeconds);
        UpdateLantern(camera);
        SyncGround();
        if (Sleep.IsSleeping)
        {
            // Hours per real second of the normal clock, the unit the stat script's timescale has (hypothesis).
            TimeSpan duration = Sleep.Step(realSeconds, GameClock.GameMinutesPerRealSecond / 60);
            if (duration > TimeSpan.Zero) _advance(duration);
            if (Sleep.IsFinished)
            {
                Sleep.Stop();
                Window.Refresh();
                Window.Close();
            }
        }
        // ENG-43n: tinctures and vaccines wait for game hours; each frame resumes them after the clock moved.
        if (!IsOver) _itemUse?.Step();
        Refresh();
    }

    /// <summary>Presses the plague detector's key. It has no sound in the data. Returns whether it is on afterwards.</summary>
    internal bool ToggleFinder()
    {
        Gear.Finder.Toggle();
        Hud.ShowFinder(Gear.Finder);
        return Gear.Finder.IsOn;
    }
}
