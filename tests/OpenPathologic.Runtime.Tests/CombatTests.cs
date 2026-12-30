using System.Numerics;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Scenes;

namespace OpenPathologic.Runtime.Tests;

internal static class CombatTests
{
    internal static void Reach()
    {
        var (quests, foe, state) = Duel();
        Combat combat = quests.Combat;
        Check(!quests.ResolvePlayerVictory(foe.Handle) && !quests.Use(foe.Handle, 1));
        quests.PlayerPosition = Vector3.UnitX * 101;
        Check(!combat.Attack(foe.Handle) && foe.Health == 1);
        quests.Advance(1);
        Check(foe.MovementTarget == quests.PlayerPosition && state.Health == 1);
        quests.PlayerPosition = Vector3.UnitX * 100;
        Check(!combat.Attack(null) && !combat.Attack(foe.Handle));
        quests.Advance(0.61);
        Check(combat.Attack(foe.Handle) && !combat.Attack(foe.Handle));
        Check(Math.Abs(foe.Health!.Value - 0.775) < 0.00001 && state.ScalpelDurability == 48);
        quests.World.PlayerScene = "elsewhere";
        quests.PlayerPosition = Vector3.UnitX;
        quests.Advance(10);
        Check(!combat.Attack(foe.Handle) && state.Health == 1 && state.ScalpelDurability == 48);
    }

    // ENG-43c: the swing follows the equipped weapon, not whatever is carried.
    internal static void Equipment()
    {
        var (quests, foe, state) = Duel();
        Combat combat = quests.Combat;
        Inventory inventory = quests.World.Inventory!;
        var gear = new PlayerGear(0);
        combat.Gear = gear;
        quests.PlayerPosition = Vector3.UnitX * 100;
        // Carried but not equipped: empty hands, the punch (0.2 against armor 50).
        Check(combat.WeaponInUse == null);
        quests.Advance(0.61);
        Check(combat.Attack(foe.Handle) && Math.Abs(foe.Health!.Value - 0.9) < 0.00001 && state.ScalpelDurability == 50);
        Check(gear.ToggleEquipped(inventory, "scalpel") && combat.WeaponInUse == "Scalpel");
        quests.Advance(0.61);
        Check(combat.Attack(foe.Handle) && Math.Abs(foe.Health!.Value - 0.675) < 0.00001 && state.ScalpelDurability == 48);
        // The knife has its own damage and wears nothing.
        Check(inventory.Add("Knife", 1) && gear.ToggleEquipped(inventory, "Knife") && gear.Weapon == "Knife" && !gear.IsEquipped("Scalpel"));
        quests.Advance(0.61);
        Check(combat.Attack(foe.Handle) && Math.Abs(foe.Health!.Value - 0.475) < 0.00001 && state.ScalpelDurability == 48);
        Check(quests.Requests.Contains("player: ReportAttack knife"));
        // The weapon leaves the inventory: the swing falls back to the punch and the gear lets go of it.
        Check(inventory.Remove("Knife", 1) && combat.WeaponInUse == null);
        gear.Prune(inventory);
        Check(gear.Weapon == null);
    }

    // ENG-47c: the blow from behind, the block and the revolver, all against armor 50.
    internal static void Weapons()
    {
        var (quests, foe, state) = Duel();
        Combat combat = quests.Combat;
        Inventory inventory = quests.World.Inventory!;
        var gear = new PlayerGear(0);
        combat.Gear = gear;
        Vector3 facing = foe.Direction!.Value;
        Check(combat.IsBehind(foe.Handle, facing) && !combat.IsBehind(foe.Handle, -facing) && !combat.IsBehind(null, facing));
        Hits(0.1, -facing);
        Hits(0.15, facing);
        combat.IsBlocking = true;
        Hits(0.05, -facing);
        // A block adds 25 to the armour of 25.
        quests.Advance(0.9);
        Check(combat.BlowsTaken == 1 && combat.LastStriker == foe && Math.Abs(combat.LastBlow - 0.05) < 0.00001 && Math.Abs(state.Health - 0.95) < 0.00001);
        combat.IsBlocking = false;

        Check(inventory.Add("Knife", 1) && gear.ToggleEquipped(inventory, "Knife"));
        Hits(0.2, -facing);
        // The first blow wore it to 96.
        Hits(0.343, facing);

        void Hits(double damage, Vector3 look)
        {
            float before = foe.Health!.Value;
            Check(combat.Attack(foe.Handle, look, paced: true) && Math.Abs(before - foe.Health!.Value - damage) < 0.00001);
        }
    }

    // The drum takes what is carried, up to six, and a bullet has no reach.
    internal static void Revolver()
    {
        var (quests, foe, _) = Duel();
        Inventory inventory = quests.World.Inventory!;
        var gear = new PlayerGear(0);
        quests.Combat.Gear = gear;
        Firearm gun = Firearm.Revolver;
        Check(inventory.Add("revolver", 1) && gear.ToggleEquipped(inventory, "revolver") && !gear.Fire(gun) && !gear.Reload(inventory, gun));
        Check(inventory.Add(gun.Ammo, 8) && gear.Reload(inventory, gun) && gear.Rounds(gun) == gun.Capacity && !gear.Reload(inventory, gun));
        Check(inventory.Count(gun.Ammo) == 2 && gear.Fire(gun) && gear.Rounds(gun) == 5 && gear.Rounds(Firearm.Rifle) == 0);
        quests.PlayerPosition = Vector3.UnitX * 5000;
        Check(quests.Combat.Attack(foe.Handle, foe.Direction, paced: true) && Math.Abs(foe.Health!.Value - 0.6) < 0.00001);
        Check(quests.Requests.Contains("player: ReportAttack revolver"));
    }

    internal static void Wear()
    {
        var (quests, foe, _) = Duel();
        Inventory inventory = quests.World.Inventory!;
        var gear = new PlayerGear(0);
        quests.Combat.Gear = gear;
        // The knife loses 4 of condition with each hit, and half its damage by the end.
        Check(inventory.Add("Knife", 1) && gear.ToggleEquipped(inventory, "Knife") && gear.Condition("Knife") == 100);
        gear.Wear("Knife", 60);
        Hits(0.4 * 0.7 / 2);
        Check(gear.Condition("knife") == 36);
        gear.Wear("Knife", 90);
        Check(gear.Condition("Knife") == 0);
        Hits(0.4 * 0.5 / 2);
        // Another knife, once this one is gone, is new.
        Check(inventory.Remove("Knife", 1));
        gear.Prune(inventory);
        Check(gear.Condition("Knife") == 100);

        Hits(0.2 * 3 / 2, head: true);
        Check(inventory.Add("samopal", 1) && gear.ToggleEquipped(inventory, "samopal"));
        Hits(0.36 * 0.75 / 2, share: Firearm.PiercedShare);

        Check(Math.Abs(Firearm.Rifle.SpreadAt(100) - Firearm.Rifle.Spread) < 0.0001 && Math.Abs(Firearm.Rifle.SpreadAt(0) - 2 / 3f) < 0.0001 &&
            Firearm.Rifle.SpreadAt(50) > Firearm.Rifle.SpreadAt(51));

        void Hits(double damage, bool head = false, float share = 1)
        {
            float before = foe.Health!.Value;
            Check(quests.Combat.Attack(foe.Handle, -foe.Direction!.Value, paced: true, head, share) && Math.Abs(before - foe.Health!.Value - damage) < 0.00001);
        }
    }

    // Against armor 50: the rifle's 1.5 in one bullet, the shotgun's 1.8 over five pellets. Each keeps its own rounds.
    internal static void Guns()
    {
        foreach ((Firearm gun, double left) in new[] { (Firearm.Rifle, 0.25), (Firearm.Shotgun, 0.82) })
        {
            var (quests, foe, _) = Duel();
            Inventory inventory = quests.World.Inventory!;
            var gear = new PlayerGear(0);
            quests.Combat.Gear = gear;
            Check(inventory.Add(gun.Name, 1) && gear.ToggleEquipped(inventory, gun.Name) && inventory.Add(gun.Ammo, 9));
            Check(gear.Reload(inventory, gun) && gear.Rounds(gun) == gun.Capacity && inventory.Count(gun.Ammo) == 9 - gun.Capacity);
            Check(quests.Combat.Attack(foe.Handle, foe.Direction, paced: true) && Math.Abs(foe.Health!.Value - left) < 0.00001);
            Check(gear.Fire(gun) && gear.Rounds(gun) == gun.Capacity - 1 && gear.Rounds(Firearm.Revolver) == 0);
        }
    }

    // ENG-43t (provisional): worn clothes add their fixed physical armour to the player's 25 (armor 20 + armor_phys 5).
    internal static void WornArmor()
    {
        var (quests, _, state) = Duel();
        Inventory inventory = quests.World.Inventory!;
        var gear = new PlayerGear(0);
        quests.Combat.Gear = gear;
        quests.Advance(0.4);
        Check(inventory.Add("vest", 1) && gear.ToggleEquipped(inventory, "vest") && gear.PhysicalArmor(state) == 50);
        quests.Advance(0.5);
        Check(Math.Abs(state.Health - 0.95) < 0.00001);
    }

    internal static void Victory()
    {
        var (quests, foe, state) = Duel();
        Check(quests.World.Inventory!.Remove("Scalpel", 1));
        for (int i = 0; i < 10 && foe.IsFightingPlayer; i++)
        {
            quests.Advance(0.75);
            Check(quests.Combat.Attack(foe.Handle));
            if (i == 0) Check(Math.Abs(foe.Health!.Value - 0.9) < 0.00001);
        }
        Check(foe is { Health: 0, IsDead: true, IsFightingPlayer: false } && state.ScalpelDurability == 50);
        double health = state.Health;
        quests.Advance(30);
        Check(health is > 0 and < 1 && state.Health == health && !quests.Combat.Attack(foe.Handle));
        Check(quests.Requests.Count(line => line.Contains("handler=41", StringComparison.Ordinal)) == 1);
        Check(!quests.Requests.Contains("Trigger actor=quest text=fail"));
    }

    internal static void Defeat()
    {
        var (quests, foe, state) = Duel();
        quests.Advance(0.4);
        quests.Combat.IsBlocked = true;
        quests.Advance(5);
        Check(state.Health == 1 && foe.Health == 1);
        quests.Combat.IsBlocked = false;
        quests.Advance(0.5);
        Check(Math.Abs(state.Health - 0.925) < 0.00001);
        quests.Advance(60);
        Check(state.Health == 0 && quests.Combat.IsPlayerDead && !foe.IsDead && !foe.IsFightingPlayer);
        Check(quests.Find("player_death")?.ScriptName == "play_death_danko.bin");
        Check(quests.Requests.Count(line => line == "Trigger actor=quest text=fail") == 1);
        Check(!quests.Combat.Attack(foe.Handle));
    }

    internal static void StatsDeath()
    {
        var (quests, foe, state) = Duel();
        Combat combat = quests.Combat;
        Check(!combat.CheckPlayerDeath() && combat.DeathCause == null && state.Health == 1);
        state.Health = 0.002;
        Check(!combat.CheckPlayerDeath() && !combat.IsPlayerDead);
        state.Health = 0.0005;
        Check(combat.CheckPlayerDeath() && combat.IsPlayerDead && combat.DeathCause == "stats" && state.Health == 0);
        Check(quests.Find("player_death")?.ScriptName == "play_death_danko.bin");
        Check(quests.Requests.Contains("player: SignalDeath cause=stats") && quests.Requests.Contains("player_death: GameOver gameover.xml"));
        // The fight in progress ends in its defeat branch; asking again repeats nothing.
        quests.Advance(1);
        Check(!foe.IsFightingPlayer && quests.Requests.Count(line => line == "Trigger actor=quest text=fail") == 1);
        Check(combat.CheckPlayerDeath() && quests.Requests.Count(line => line.StartsWith("player: SignalDeath", StringComparison.Ordinal)) == 1);
        Check(!combat.Attack(foe.Handle));

        // The blow that kills names its killer, and god_mode keeps the player alive at zero.
        (quests, foe, state) = Duel();
        quests.Advance(60);
        Check(quests.Combat.DeathCause == foe.Name && quests.Requests.Contains($"player: SignalDeath killer={foe.Handle}"));
        (quests, _, state) = Duel();
        quests.World.Call("SetVariable", ["god_mode", true]);
        state.Health = 0;
        Check(!quests.Combat.CheckPlayerDeath() && !quests.Combat.IsPlayerDead && quests.Find("player_death") == null);
    }

    internal static void InvalidExtras()
    {
        var host = new ScriptHost(new GameClock(), _ => { });
        var world = new WorldStart(new WorldDefinition("test", new Dictionary<string, string>()), _ => [], host.Trace);
        var quests = new QuestWorld(world, host, new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>(),
            _ => null, () => [], host.Trace);
        foreach (string distance in new[] { "NaN", "0", "-1", "Infinity", "<" })
        {
            try { quests.Combat.Configure(FoeXml, $"<Extras><AttackDistance>{distance}</AttackDistance></Extras>"); }
            catch (MalformedDataException) { continue; }
            throw new InvalidOperationException("Invalid melee reach accepted.");
        }
    }

    private const string FoeXml = "<Extras><Properties><health>1</health><armor>50</armor></Properties></Extras>";

    private static (QuestWorld Quests, QuestActor Enemy, PlayerState Player) Duel()
    {
        const string script = "quest_d1_03_butcher.bin";
        QuestWorld? quests = null;
        var host = new ScriptHost(new GameClock(), _ => { });
        var world = new WorldStart(new WorldDefinition("test", new Dictionary<string, string>()), _ => [], host.Trace);
        var scripts = new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>
        {
            ["place"] = (_, n) => new QuestScript(() => n.Call("AddActor",
                [null, "foe", "room", Vector3.Zero, Vector3.UnitZ, "actor.xml"])),
            [script] = (_, n) => new QuestScript(() => n.Run(Fight(n)), Use: _ => { },
                Dispatch: (group, id, args) =>
                {
                    if ((group, id, args) is (-1, 16, [int who, "health"]))
                    {
                        object?[] query = ["health", null];
                        n.Call("GetProperty", query);
                        if (query[1] is 0f) n.Call("SignalDeath", [who]);
                        return true;
                    }
                    if ((group, id, args) is not (-1, 41, [1])) return false;
                    n.Call("SetDeathState", []);
                    return true;
                })
        };
        quests = new QuestWorld(world, host, scripts, _ => script, () => [], host.Trace);
        world.Quests = quests;
        world.PlayerScene = "room";
        quests.PlayerPosition = Vector3.UnitX * 80;
        var state = PlayerState.FromExtras("""
            <Extras><AttackDistance>100</AttackDistance><Properties><armor>20</armor><armor_phys>5</armor_phys></Properties>
            <Items><Item1><Name>Scalpel</Name><Properties><durability>50</durability></Properties></Item1></Items></Extras>
            """);
        var catalog = ItemCatalog.Parse("""
            <Items>
              <Item ID="1" Name="Scalpel" MaxStackSize="1"><Properties><Category>0</Category><Weapon>scalpel</Weapon></Properties></Item>
              <Item ID="2" Name="Knife" MaxStackSize="1"><Properties><Category>0</Category><Weapon>knife</Weapon></Properties></Item>
              <Item ID="3" Name="vest" MaxStackSize="1"><Properties><Category>1</Category><Group>3</Group><OnSelect><Script>item_vest.bin</Script></OnSelect></Properties></Item>
              <Item ID="4" Name="revolver" MaxStackSize="1"><Properties><Category>0</Category><Weapon>revolver</Weapon></Properties></Item>
              <Item ID="21" Name="rifle" MaxStackSize="1"><Properties><Category>0</Category><Weapon>Rifle</Weapon></Properties></Item>
              <Item ID="22" Name="samopal" MaxStackSize="1"><Properties><Category>0</Category><Weapon>Samopal</Weapon></Properties></Item>
              <Item ID="23" Name="rifle_ammo" MaxStackSize="50" />
              <Item ID="24" Name="samopal_ammo" MaxStackSize="50" />
              <Item ID="5" Name="revolver_ammo" MaxStackSize="20"><Properties><Category>0</Category></Properties></Item>
            </Items>
            """, armorOf: script => script == "item_vest.bin" ? new ClothesArmor(20, 0, 5, 0, 0) : null);
        world.Inventory = new Inventory(catalog, state, state.StartingItems);
        quests.Combat.Configure(FoeXml, "<Extras><AttackDistance>80</AttackDistance></Extras>");
        world.Call("AddBlankActor", [null, "room", "quest", "place"]);
        return (quests, quests.Find("foe")!, state);

        IEnumerable<QuestWait> Fight(QuestNatives n)
        {
            yield return n.RequestCombat(world.FindActor("player"), n.Actor.Handle);
            quests!.Send("quest", "fail");
        }
    }

    private static void Check(bool condition)
    {
        if (!condition) throw new InvalidOperationException("Combat assertion failed.");
    }
}
