using System.Numerics;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Scenes;

namespace OpenPathologic.Runtime.Tests;

// ENG-33 D1-AH: citizens and dobermans that fight the player. Synthetic scripts stand in for the compiled ones: the same
// handlers (theft 40, sight 17, health 16, death 41, hit 43) with the natives the real scripts call.
internal static class FighterTests
{
    private const string FoeExtras = "<Extras><Properties><health type=\"float\">0.5</health><armor type=\"int\">50</armor></Properties></Extras>";
    private const string Common = "<Extras><AttackDistance>100</AttackDistance></Extras>";

    private sealed record Setup(QuestWorld Quests, QuestActor Foe, PlayerState Player, Inventory Inventory);

    internal static void FallAndReputation()
    {
        Setup s = Build("icitizen_boy.bin", 3);
        s.Quests.Combat.Land(7.7);
        Check(s.Player.Health == 1 && s.Quests.Combat.BlowsTaken == 0);
        s.Quests.Combat.Land(8.7);
        Check(Math.Abs(s.Player.Health - 0.65) < 0.00001 && s.Quests.Combat is { BlowsTaken: 1, LastStriker: null });

        object player = s.Quests.World.FindActor("player");
        s.Quests.Dispatch(s.Foe.Handle, -1, 90, player);
        s.Quests.Dispatch(s.Foe.Handle, -1, 90, player);
        Check(Math.Abs(s.Player.Reputation - 0.95) < 0.00001);
        s.Quests.Dispatch(s.Foe.Handle, -1, 91, player);
        Check(Math.Abs(s.Player.Reputation - 0.85) < 0.00001);
        // Each change that counts plays its sound and shows the bar; the repeated blow does neither.
        Check(s.Quests.WindowMessages.Messages.Select(message => message.Code).SequenceEqual(
            [WindowMessageCode.ReputationLowered, WindowMessageCode.Reputation, WindowMessageCode.ReputationLowered, WindowMessageCode.Reputation]));

        s.Quests.Combat.Land(12);
        Check(s.Quests.Combat is { IsPlayerDead: true, DeathCause: "fall" });
    }

    // The body can be searched only when it lies there, and no save brings the rest of the fall back.
    internal static void NoSaveWhileFalling()
    {
        bool hasFallen = false;
        Setup s = Build("icitizen_boy.bin", 3, hasFallen: () => hasFallen);
        QuestWorld quests = s.Quests;
        Check(quests.UnsafeToSave == null);
        for (int i = 0; i < 40 && !s.Foe.IsDead; i++)
        {
            quests.Combat.Attack(s.Foe.Handle);
            if (!s.Foe.IsDead) quests.Advance(0.65);
        }
        Check(s.Foe is { IsDead: true, IsCorpse: false } && quests.UnsafeToSave == "somebody is falling dead");
        hasFallen = true;
        Check(quests.UnsafeToSave == null);
        // A fall that never ends does not take saving away.
        hasFallen = false;
        quests.Advance(11);
        Check(quests.UnsafeToSave == null);
    }

    internal static void CitizenBrawl()
    {
        Setup s = Build("icitizen_boy.bin", 3);
        QuestWorld quests = s.Quests;
        QuestActor foe = s.Foe;
        Check(foe is { Health: 0.5f, IsFighter: true, IsFightingPlayer: false } && !foe.CanUse);
        // A swing with nobody to hit does nothing; one at a citizen who is not fighting yet still lands.
        quests.PlayerPosition = Vector3.UnitX * 300;
        Check(!quests.Combat.Attack(foe.Handle) && foe.Health == 0.5f);
        Check(quests.Dispatch(foe.Handle, 3, 40, quests.World.FindActor("player")) && foe.IsFightingPlayer);
        quests.Advance(0.1);
        Check(foe.MovementTarget != null && s.Player.Health == 1);
        // The walker brings him to 1.1 m: wind-up 0.5 s, then a blow of 0.03 and 1 s of recovery.
        foe.UpdatePose(Vector3.UnitX * 190, Vector3.UnitX);
        quests.Advance(0);
        quests.Advance(0.5);
        Check(s.Player.Health == 1);
        quests.Advance(0.1);
        Check(Math.Abs(s.Player.Health - 0.97) < 0.00001 && quests.Requests.Contains("foe: ReportHit damage=0.03 player=0.97"));
        quests.Advance(0.9);
        Check(Math.Abs(s.Player.Health - 0.97) < 0.00001);
        quests.Advance(0.2);
        quests.Advance(0.6);
        quests.Advance(0.1);
        Check(Math.Abs(s.Player.Health - 0.94) < 0.00001);

        // The player's fists do 0.2 through 50 armor: five blows kill. The death handler runs once and leaves a corpse.
        quests.Advance(0.7);
        Check(quests.Combat.Attack(foe.Handle) && Math.Abs(foe.Health!.Value - 0.4) < 0.00001 && !quests.Combat.Attack(foe.Handle));
        int swings = 1;
        while (!foe.IsDead && swings < 20)
        {
            quests.Advance(0.65);
            if (quests.Combat.Attack(foe.Handle)) swings++;
        }
        Check(swings is 5 or 6 && /* float rounding may leave a residue for a sixth blow */ foe is { Health: 0, IsDead: true, IsFightingPlayer: false, IsCorpse: true, CanUse: true });
        Check(quests.Requests.Count(line => line.Contains("handler=41", StringComparison.Ordinal)) == 1);
        Check(Math.Abs(s.Player.Reputation - 0.9) < 0.00001 && s.Player.Health is > 0 and < 0.94);
        double health = s.Player.Health;
        quests.Advance(20);
        Check(s.Player.Health == health && !quests.Combat.Attack(foe.Handle) && foe.MovementTarget == null);
        // The body's stock goes to the player once.
        // The dead fighter's stock is offered in the container window (ENG-43m): nothing reaches the player until a slot is taken.
        Check(s.Inventory.Count("bread") == 0 && quests.Use(foe.Handle, 1) && s.Inventory.Count("bread") == 0);
        ItemContainer? loot = quests.TakeLootRequest();
        Check(loot is { Name: "FOE" } && loot.Items is [{ Name: "bread", Count: 2 }] && loot.Take(0) && s.Inventory.Count("bread") == 2);
        Check(quests.Use(foe.Handle, 1) && ReferenceEquals(quests.TakeLootRequest(), loot) && loot!.Items.Count == 0 && s.Inventory.Count("bread") == 2);
    }

    internal static void CitizenKillsPlayer()
    {
        Setup s = Build("icitizen_wasted_male.bin", 3);
        QuestWorld quests = s.Quests;
        QuestActor foe = s.Foe;
        quests.PlayerPosition = Vector3.UnitX * 150;
        foe.UpdatePose(Vector3.UnitX * 50, Vector3.UnitX);
        quests.Dispatch(foe.Handle, 3, 40, quests.World.FindActor("player"));
        for (int i = 0; i < 200 && !quests.Combat.IsPlayerDead; i++) quests.Advance(0.1);
        Check(quests.Combat.IsPlayerDead && quests.Combat.DeathCause == "foe" && s.Player.Health == 0);
        // Ten blows of 0.1 through no armor, each 1.5 s after the last.
        Check(quests.Requests.Count(line => line.StartsWith("foe: ReportHit", StringComparison.Ordinal)) == 10);
        Check(!foe.IsFightingPlayer && foe.MovementTarget == null && !quests.Combat.Attack(foe.Handle));
        quests.Advance(10);
        Check(quests.Requests.Count(line => line.StartsWith("player: SignalDeath", StringComparison.Ordinal)) == 1);
    }

    internal static void Dobermans()
    {
        Setup s = Build("quest_d1_04_doberman1.bin", 3);
        QuestWorld quests = s.Quests;
        QuestActor dog = s.Foe;
        dog.UpdatePose(Vector3.Zero, Vector3.UnitX);
        // Whoever only comes near is left alone and can talk to him.
        quests.PlayerPosition = Vector3.UnitX * 80;
        quests.Advance(1);
        Check(dog is { IsFightingPlayer: false, MovementTarget: null, CanUse: true });
        // Struck, the event reaches the script, which asks for the fight; he runs at the player and stops at reach.
        Check(quests.Combat.Attack(dog.Handle) && dog is { IsFightingPlayer: true, CanUse: false });
        quests.PlayerPosition = Vector3.UnitX * 500;
        quests.Advance(0.1);
        Check(dog.MovementTarget == quests.PlayerPosition);
        dog.UpdatePose(Vector3.UnitX * 300, Vector3.UnitX);
        quests.Advance(0.1);
        Check(dog.MovementTarget == quests.PlayerPosition && s.Player.Health == 1);
        dog.UpdatePose(Vector3.UnitX * 420, Vector3.UnitX);
        quests.Advance(0);
        Check(dog.MovementTarget == null);
        quests.Advance(0.6);
        quests.Advance(0.1);
        Check(Math.Abs(s.Player.Health - 0.97) < 0.00001);
        // A wall between them stops the bite and the walk.
        dog.IsObstructed = true;
        quests.Advance(5);
        Check(Math.Abs(s.Player.Health - 0.97) < 0.00001 && dog.MovementTarget == null);
        dog.IsObstructed = false;
        // Leaving the room ends the fight, and only another blow starts it again.
        quests.World.PlayerScene = "elsewhere";
        quests.Advance(1);
        Check(!dog.IsFightingPlayer && dog.MovementTarget == null);
        quests.World.PlayerScene = "room";
        quests.Advance(0.1);
        Check(!dog.IsFightingPlayer);
        // Fists do 0.1 through his armor: five blows kill a dog of health 0.5.
        int swings = 1;
        while (!dog.IsDead && swings < 20)
        {
            quests.Advance(0.65);
            if (quests.Combat.Attack(dog.Handle)) swings++;
        }
        Check(swings is 5 or 6 && /* float rounding may leave a residue for a sixth blow */ dog is { Health: 0, IsDead: true, IsFightingPlayer: false });
    }

    internal static void RegisterRules()
    {
        QuestActor Fresh(string script) => Build(script, 3, register: false).Foe;
        Throws<MalformedDataException>(() => Combat.Register(Fresh("icitizen_boy.bin"), "<Extras><Properties><health>2</health></Properties></Extras>", null));
        Throws<MalformedDataException>(() => Combat.Register(Fresh("icitizen_boy.bin"), "<Extras>", null));
        Throws<MalformedDataException>(() => Combat.Register(Fresh("icitizen_boy.bin"), FoeExtras, "<Extras><AttackDistance>0</AttackDistance></Extras>"));
        Throws<MalformedDataException>(() => Combat.Register(Fresh("icitizen_boy.bin"), FoeExtras, "<Extras><AttackDistance>NaN</AttackDistance></Extras>"));
        Throws<UnsupportedFormatException>(() => Combat.Register(Fresh("icitizen_girl.bin"), FoeExtras, null));
        Check(Combat.IsFighterScript("icitizen_worker.bin") && !Combat.IsFighterScript("icitizen_woman.bin") && !Combat.IsFighterScript(null));
        Check(Combat.CommonFile("<Extras><reference filename=\"actor_heights.xml\" node=\"x\"/><reference filename=\"boy_common.xml\" node=\"Extras\"/></Extras>") == "boy_common.xml");
        Check(Combat.CommonFile("<Extras/>") == null);
        // A second registration keeps the first, and a health the actor already holds is not replaced.
        QuestActor boy = Fresh("icitizen_boy.bin");
        Combat.Register(boy, FoeExtras, null);
        Combat.Register(boy, "<Extras><Properties><health>1</health></Properties></Extras>", null);
        Check(boy is { Health: 0.5f, IsFighter: true });
    }

    // ENG-47a: a woman cries out, the man who hears her kills her, and the player's reputation does not change. The man, struck by
    // the player, then turns on the player; his own idle loop waits for the end of the fight.
    internal static void MenAttackTheWoman()
    {
        QuestWorld? quests = null;
        int idle = 0;
        var host = new ScriptHost(new GameClock(), _ => { });
        var world = new WorldStart(new WorldDefinition("test", new Dictionary<string, string>()), _ => [], host.Trace);
        QuestNatives? woman = null;
        QuestScript Citizen(QuestNatives n, bool loops)
        {
            var global = new object?[1];
            return new QuestScript(() => { if (loops) n.Run(Idle(n)); }, Use: _ => { }, EntryGroup: 3, Locals: () => [global],
                Dispatch: (group, id, args) =>
                {
                    if ((group, id) == (-1, 16) && n.Actor.Health == 0) n.Call("SignalDeath", [args[0]]);
                    else if ((group, id) == (-1, 41))
                    {
                        n.Call("SetDeathState", []);
                        global[0] = true;
                    }
                    return true;
                });
        }
        IEnumerable<QuestWait> Idle(QuestNatives n)
        {
            while (true)
            {
                idle++;
                yield return n.Sleep(1f);
            }
        }
        var scripts = new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>
        {
            ["place"] = (_, n) => new QuestScript(() =>
            {
                n.Call("AddActor", [null, "man", "room", Vector3.UnitX * 100, Vector3.UnitZ, "citizen_worker.bin"]);
                n.Call("AddActor", [null, "woman", "room", Vector3.Zero, Vector3.UnitZ, "citizen_woman_victim.bin"]);
            }),
            ["citizen_worker.bin"] = (_, n) => Citizen(n, true),
            ["citizen_woman_victim.bin"] = (_, n) => Citizen(woman = n, false)
        };
        quests = new QuestWorld(world, host, scripts, extras => extras, () => [], host.Trace);
        world.Quests = quests;
        world.PlayerScene = "room";
        quests.PlayerPosition = Vector3.UnitX * 3000;
        var state = new PlayerState();
        world.Inventory = new Inventory(ItemCatalog.Parse(InventoryTests.ItemsXml), state, []) { ExtrasItems = _ => [] };
        world.Call("AddBlankActor", [null, "room", "quest", "place"]);
        QuestActor man = quests.Find("man")!, victim = quests.Find("woman")!;
        Combat.Register(man, FoeExtras, null);
        Combat.Register(victim, "<Extras><Properties><health type=\"float\">0.1</health></Properties></Extras>", null);
        woman!.Call("BroadcastMessage", ["killme", victim.Handle, "room"]);
        Check(man.Opponent == victim.Handle && victim.Opponent == man.Handle && !man.CanUse);
        int before = idle;
        for (int i = 0; i < 100 && !victim.IsDead; i++) quests.Advance(0.1);
        Check(victim is { IsDead: true, IsCorpse: true, Opponent: null } && idle == before && state.Reputation == 1);
        quests.Advance(3);
        Check(!man.IsFighting && idle > before);
        // Beside the player now. One blow of his, and the man answers.
        quests.PlayerPosition = Vector3.UnitX * 200;
        Check(quests.Combat.Attack(man.Handle) && man is { IsFightingPlayer: true, Opponent: null });
        for (int i = 0; i < 40 && state.Health == 1; i++) quests.Advance(0.1);
        Check(Math.Abs(state.Health - 0.95) < 0.00001);
    }

    // One fighter two metres east of nowhere in the scene "room", the player at the origin of an inventory with bread in stock.
    private static Setup Build(string script, int entryGroup, bool register = true, Func<bool>? hasFallen = null)
    {
        QuestWorld? quests = null;
        var host = new ScriptHost(new GameClock(), _ => { });
        var world = new WorldStart(new WorldDefinition("test", new Dictionary<string, string>()), _ => [], host.Trace);
        var scripts = new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>
        {
            ["place"] = (_, n) => new QuestScript(() => n.Call("AddActor", [null, "foe", "room", Vector3.Zero, Vector3.UnitZ, "actor.xml"])),
            [script] = (_, n) =>
            {
                var global = new object?[1];
                return new QuestScript(() => { }, Use: _ => n.Call("Barter", [1]), EntryGroup: entryGroup,
                    Locals: () => [hasFallen?.Invoke() == false ? [false] : global],
                    Dispatch: (group, id, args) =>
                    {
                        switch (group, id)
                        {
                            case (_, 40) when group == entryGroup:
                            case (_, 17) when group == entryGroup:
                                n.Run(Challenge(n));
                                return true;
                            case (-1, 16):
                                object?[] query = ["health", null];
                                n.Call("GetProperty", query);
                                if (query[1] is 0f) n.Call("SignalDeath", [args[0]]);
                                return true;
                            case (-1, 43):
                                return true;
                            case (-1, 90):
                                n.Call("ReportReputationChange", [args[0], n.Actor.Handle, -0.05f]);
                                return true;
                            case (-1, 91):
                                n.Call("ReportReputationChange", [args[0], n.Actor.Handle, -0.1f, true]);
                                return true;
                            case (-1, 41):
                                n.Call("SetDeathState", []);
                                n.Call("ReportReputationChange", [args[0], n.Actor.Handle, -0.1f, true]);
                                n.Call("ClearSubContainer", [0]);
                                n.Call("AddItem", [false, "bread", 0, 2]);
                                global[0] = true;
                                return true;
                            default:
                                return false;
                        }
                    });
            }
        };
        quests = new QuestWorld(world, host, scripts, _ => script, () => [], host.Trace);
        world.Quests = quests;
        world.PlayerScene = "room";
        quests.PlayerPosition = Vector3.UnitX * 150;
        var state = new PlayerState();
        var catalog = ItemCatalog.Parse(InventoryTests.ItemsXml);
        var inventory = new Inventory(catalog, state, []) { ExtrasItems = _ => [] };
        world.Inventory = inventory;
        world.Call("AddBlankActor", [null, "room", "quest", "place"]);
        QuestActor foe = quests.Actors.Single(a => a.Name == "foe");
        if (register) Combat.Register(foe, FoeExtras, Common);
        return new Setup(quests, foe, state, inventory);

        IEnumerable<QuestWait> Challenge(QuestNatives n)
        {
            yield return n.RequestCombat(world.FindActor("player"), n.Actor.Handle);
        }
    }

    private static void Check(bool condition)
    {
        if (!condition) throw new InvalidOperationException("Fighter assertion failed.");
    }

    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }
}
