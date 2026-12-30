using System.Globalization;
using System.Numerics;
using System.Xml.Linq;
using OpenPathologic.Formats;

namespace OpenPathologic.Runtime;

/// <summary>The day-one fights: the butcher's duel, and the fighters that chase the player or each other. Borrows the quest world and its inventory. Not thread-safe.
/// Damage constants follow player_danko and quest_d1_03_butcher. Timing is provisional.</summary>
public sealed partial class Combat
{
    private const double PlayerCooldownSeconds = 0.6;
    private const double WindupSeconds = 0.5;
    private const double RecoverySeconds = 1;
    private readonly QuestWorld _quests;
    private float _initialHealth;
    private float _armor;
    private float _reach;
    private double _ready;
    private bool _windingUp;
    private QuestActor? _enemy;

    internal Combat(QuestWorld quests) => _quests = quests;

    /// <summary>The active challenger, including while the player is in another scene.</summary>
    public QuestActor? Enemy => _enemy is { IsFightingPlayer: true } ? _enemy : null;

    private QuestActor? _lastHit;

    /// <summary>The last opponent hit while still engaged, otherwise the duel or first active local fighter.
    /// A dialogue pauses combat without ending it.</summary>
    public QuestActor? CurrentTarget
    {
        get
        {
            if (IsPlayerDead) return null;
            if (_lastHit != null && IsEngaged(_lastHit)) return _lastHit;
            if (Enemy != null) return Enemy;
            foreach (QuestActor actor in _quests.Actors)
                if (IsEngaged(actor)) return actor;
            return null;
        }
    }

    private bool IsEngaged(QuestActor actor) =>
        actor is { Fighter: not null, IsFightingPlayer: true, IsDead: false, IsRemoved: false } &&
        actor.Scene.Equals(_quests.World.PlayerScene, StringComparison.OrdinalIgnoreCase);

    /// <summary>The player's equipment, or null (then the carried scalpel is used, as before the equipment existed). The host
    /// sets it; Combat only reads it.</summary>
    public PlayerGear? Gear { get; set; }

    /// <summary>The weapon the next swing uses: the equipped weapon the player still carries, or null for the punch. Without
    /// <see cref="Gear"/> it is the carried scalpel. ENG-43c.</summary>
    public string? WeaponInUse
    {
        get
        {
            if (_quests.World.Inventory is not { } inventory) return null;
            string? weapon = Gear == null ? "Scalpel" : Gear.Weapon;
            return weapon != null && inventory.Count(weapon) > 0 ? inventory.Catalog.Find(weapon)?.Name : null;
        }
    }

    /// <summary>Health below which the player dies (the float 0.001 of player_danko R3574).</summary>
    public const double DeathThreshold = 0.001;

    /// <summary>The UI form <c>play_death_danko.bin</c> hands to GameOver (UI.vfs, which runs <c>ui_gameover.bin</c>).</summary>
    public const string GameOverForm = "gameover.xml";

    /// <summary>True after the player's death signal, in the fight or from the stats.</summary>
    public bool IsPlayerDead { get; private set; }

    /// <summary>The killer's name, <c>stats</c> when health ran out by itself, or null while the player lives.</summary>
    public string? DeathCause { get; private set; }

    /// <summary>Whether solid geometry interrupts the enemy's approach and strike. Updated by the adapter.</summary>
    public bool IsBlocked { get; set; }

    internal double? Due { get; private set; }

    /// <summary>Reads the day-one butcher's Extras and the referenced common attack distance.</summary>
    public void Configure(string butcherXml, string commonXml)
    {
        ArgumentNullException.ThrowIfNull(butcherXml);
        ArgumentNullException.ThrowIfNull(commonXml);
        if (Enemy != null) throw new InvalidOperationException("Cannot change an active fight.");
        try
        {
            XElement? properties = XElement.Parse(butcherXml).Element("Properties");
            float health = Read(properties?.Element("health"));
            float armor = Read(properties?.Element("armor"));
            float reach = Read(XElement.Parse(commonXml).Element("AttackDistance"));
            if (health is <= 0 or > 1 || armor is < 0 or > 100 || reach <= 0)
                throw new MalformedDataException("Invalid combat parameters.");
            _initialHealth = health;
            _armor = armor;
            _reach = reach;
        }
        catch (System.Xml.XmlException error)
        {
            throw new MalformedDataException("Malformed combat Extras.", innerException: error);
        }

        static float Read(XElement? element) =>
            float.TryParse(element?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float number) && float.IsFinite(number)
                ? number : throw new MalformedDataException("Missing or invalid combat value.");
    }

    internal void Start(QuestActor actor)
    {
        if (_initialHealth == 0 || _quests.World.Inventory == null || actor.Position == null || Enemy != null || IsPlayerDead)
            throw new UnsupportedFormatException("Expected a configured duel with a placed opponent and player inventory.");
        _enemy = actor;
        actor.Health = _initialHealth;
        _ready = _quests.Now;
        Due = null;
        IsBlocked = false;
    }

    private bool InScene(QuestActor actor) =>
        actor.Scene.Equals(_quests.World.PlayerScene, StringComparison.OrdinalIgnoreCase) && !_quests.Dialogue.IsOpen;

    /// <summary>Whether a fighter other than the butcher is alive in the player's scene, so a swing can find a target.</summary>
    public bool HasLocalFighter => _quests.Actors.Any(IsLocalFighter);

    private bool IsLocalFighter(QuestActor actor) =>
        actor is { Fighter: not null, IsDead: false, IsRemoved: false } && InScene(actor);

    /// <summary>Whether the player holds the empty hands up (the right button, R50): blows hurt less and his own punches too.</summary>
    public bool IsBlocking { get; set; }

    /// <summary>Counts the blows the player took and the damage of the last one, for the host's reaction (<c>player_hit.bin</c>).</summary>
    public int BlowsTaken { get; private set; }

    /// <summary>Damage of the last blow the player took, after armour.</summary>
    public double LastBlow { get; private set; }

    /// <summary>The fighter that struck the last blow the player took; none after a fall.</summary>
    public QuestActor? LastStriker { get; private set; }

    // R73 of player_danko raises armor_phys by 0.25 while blocking. Hypothesis: a quarter of the damage, as the property is a percentage.
    private const double BlockArmor = 25;

    private QuestActor? Target(int? target)
    {
        if (Enemy is { Position: not null, Health: not null } enemy && InScene(enemy) && target == enemy.Handle) return enemy;
        return target is int handle && _quests.Get(handle) is { } other && IsLocalFighter(other) ? other : null;
    }

    /// <summary>Whether the target is alive and looks the way the player does, so that a knife starts its attack from behind
    /// (R1063: the cosine of both looks, on the ground, above 0.5).</summary>
    public bool IsBehind(int? target, Vector3 look) => Target(target) is { Direction: { } facing } && FacesAway(facing, look);

    private static bool FacesAway(Vector3 facing, Vector3 look)
    {
        var a = new Vector2(facing.X, facing.Z);
        var b = new Vector2(look.X, look.Z);
        return a != Vector2.Zero && b != Vector2.Zero && Vector2.Dot(Vector2.Normalize(a), Vector2.Normalize(b)) > 0.5f;
    }

    /// <summary>Swings at the host's first ray contact (null on a miss). Only a hit returns true.
    /// Empty hands use the punch; the scalpel, the knife and the guns have their own constants, and any other weapon falls back to
    /// the punch. The target is the butcher in his duel or a registered fighter of the scene. No opponent is needed to swing, as in
    /// player_danko. A host that plays the swing's clips is <paramref name="paced"/> by them; otherwise a fixed pause applies.
    /// <paramref name="look"/> is the player's look direction, for the blow from behind. The head takes three times the damage, and
    /// <paramref name="share"/> is what a bullet keeps after going through somebody.</summary>
    public bool Attack(int? target, Vector3? look = null, bool paced = false, bool head = false, float share = 1)
    {
        if (!paced && _quests.Now < _ready || _quests.PlayerPosition is not { } player || _quests.World.Inventory is not { } inventory ||
            inventory.State.Health < 0.001 || inventory.State.IsSleeping) return false;
        _ready = _quests.Now + PlayerCooldownSeconds;
        PlayerState state = inventory.State;
        string? weapon = WeaponInUse;
        string? kind = weapon == null ? null : inventory.Catalog.Find(weapon)?.Weapon?.ToLowerInvariant() ?? weapon.ToLowerInvariant();
        bool scalpel = kind == "scalpel";
        // One bullet of the gun: the host calls once for each.
        Firearm? gun = paced ? Firearm.Find(kind) : null;
        bool shot = gun != null;
        _quests.Record(scalpel || shot || kind == "knife" ? $"player: ReportAttack {kind}" : weapon == null ? "player: ReportAttack punch" :
            $"player: ReportAttack punch with {weapon}");
        QuestActor? actor = Target(target);
        if (actor is not { Position: { } feet, Health: float health }) return false;
        Vector3 delta = feet - player;
        if (!shot && delta.Length() > state.AttackDistance || delta == Vector3.Zero) return false;

        // R720, R731, R1002, R1732 and R3469: the blades' base times (condition + (1 - condition) * 0.5).
        // R454 and R188: the punch, and the punch out of a block. A blow from behind hurts more, except with the scalpel and the bullet.
        // Material 4 of the body is the head.
        bool behind = look is { } eyes && actor.Direction is { } facing && FacesAway(facing, eyes);
        float raw = kind switch
        {
            "scalpel" => 0.6f * (0.5f + state.ScalpelDurability / 200f),
            "knife" => (behind ? 0.7f : 0.4f) * (0.5f + (Gear?.Condition(weapon!) ?? 100) / 200f),
            _ when gun != null => gun.Damage / gun.Bullets,
            _ => (behind ? 0.3f : 0.2f) - (IsBlocking ? 0.1f : 0)
        };
        raw *= (head ? 3 : 1) * share;
        QuestActor? duel = Enemy;
        float damage = raw * (1 - (actor == duel ? _armor : actor.Fighter!.Armor) / 100);
        _lastHit = actor;
        actor.Health = Math.Max(0, health - damage);
        if (scalpel) state.ScalpelDurability = Math.Max(0, state.ScalpelDurability - 2);
        else if (kind == "knife") Gear?.Wear(weapon!, KnifeWear);
        _quests.Record(FormattableString.Invariant($"player: ReportHit damage={damage:0.####} health={actor.Health:0.####}"));
        int attacker = ObjectRoom.PlayerHandle;
        ReportHit(actor, attacker, shot ? 2 : kind is "scalpel" or "knife" ? 1 : 0, damage, raw, Vector3.Normalize(delta));
        // BroadcastPlayerDamage: who sees the blow runs from it as from a fight.
        _quests.Frighten(QuestWorld.Battle, player);
        if (actor.Health > 0)
        {
            if (actor != duel && !actor.IsFightingPlayer) Provoke(actor, attacker);
        }
        else if (actor == duel) Due = null;
        return true;
    }

    // R1011: twice as fast as the scalpel.
    private const int KnifeWear = 4;

    /// <summary>The player landed at this speed: over 7.7 m/s it hurts, 0.35 for each further metre per second, less the armour
    /// (<c>player_danko.bin</c>, handler 39).</summary>
    public void Land(double metersPerSecond)
    {
        const double harmless = 7.7, damagePerSpeed = 0.35;
        if (metersPerSecond <= harmless || IsPlayerDead || _quests.World.Inventory is not { } inventory) return;
        double damage = (metersPerSecond - harmless) * damagePerSpeed * Math.Max(0, 1 - PlayerArmor(inventory.State) / 100);
        inventory.State.Health = Math.Max(0, inventory.State.Health - damage);
        _quests.Record(FormattableString.Invariant($"player: fall speed={metersPerSecond:0.##} damage={damage:0.####} player={inventory.State.Health:0.####}"));
        TakeBlow(null, damage);
        if (inventory.State.Health < DeathThreshold && !IsGodMode) Die(null, "fall");
    }

    private void TakeBlow(QuestActor? actor, double damage)
    {
        BlowsTaken++;
        LastBlow = damage;
        LastStriker = actor;
    }

    // R1987 calls SignalDeath at zero. R1977 supplies the directional hit reaction on survivors.
    private void ReportHit(QuestActor actor, int attacker, int type, float damage, float raw, Vector3 direction)
    {
        if (!_quests.Dispatch(actor.Handle, actor.IsQuestRat ? 0 : -1, 16, attacker, "health"))
            throw new UnsupportedFormatException("Missing enemy health handler.");
        if (actor.Health > 0 && !actor.IsQuestRat)
            _quests.Dispatch(actor.Handle, -1, 43, attacker, type, damage, raw, actor.Position!.Value + Vector3.UnitY * 120, direction);
    }

    // ReportAttack reaches the struck actor as handler 17 of its running group: Morlok (R214) answers it by calling the worker too,
    // the street citizens by lowering the player's reputation and fighting back. Residents keep the direct answer.
    private void Provoke(QuestActor actor, int attacker)
    {
        actor.Opponent = null;
        actor.Fighter!.Rest();
        if (!actor.IsCitizen && !actor.IsQuestRat && actor.Script is { } script)
            _quests.Dispatch(actor.Handle, script.EntryGroup, 17, attacker);
        actor.IsFightingPlayer = true;
        if (!actor.IsDoberman) return;
        // Handler 30: who sees the other one attacked joins in (R700). Hypothesis: how far he sees.
        foreach (QuestActor other in _quests.Actors.ToArray())
            if (other is { IsDoberman: true, Fighter: not null, IsFightingPlayer: false, IsDead: false, IsRemoved: false, IsObstructed: false, Position: { } at } &&
                other.Scene.Equals(actor.Scene, StringComparison.OrdinalIgnoreCase) && _quests.PlayerPosition is { } player &&
                Vector3.Distance(at, player) <= SightRadius)
                _quests.Dispatch(other.Handle, other.Script!.EntryGroup, 30, attacker, actor.Handle, true);
    }

    internal void UpdateReach()
    {
        UpdateFighters();
        if (Enemy is not { Position: { } feet } actor || !InScene(actor) || IsBlocked ||
            _quests.PlayerPosition is not { } player)
        {
            if (Enemy != null) Enemy.MovementTarget = null;
            Due = null;
            return;
        }
        if (Vector3.Distance(feet, player) > _reach)
        {
            actor.MovementTarget = player;
            Due = null;
            return;
        }
        actor.MovementTarget = null;
        if (Due == null)
        {
            _windingUp = false;
            Due = _quests.Now;
        }
    }

    internal void Step()
    {
        QuestActor actor = Enemy!;
        if (!_windingUp)
        {
            actor.Animation.TryCall("PlayAnimation", ["all", "attack_begin1"]);
            _windingUp = true;
            Due = _quests.Now + WindupSeconds;
            return;
        }
        _windingUp = false;
        actor.Animation.TryCall("PlayAnimation", ["all", "attack_end1"]);
        PlayerState player = _quests.World.Inventory!.State;
        double damage = 0.1 * Math.Max(0, 1 - PlayerArmor(player) / 100);
        Gear?.HitClothes(_quests.World.Inventory.Catalog, player, 0.1);
        player.Health = Math.Max(0, player.Health - damage);
        _quests.Record(FormattableString.Invariant($"{actor.Name}: ReportHit damage={damage:0.####} player={player.Health:0.####}"));
        TakeBlow(actor, damage);
        Due = _quests.Now + RecoverySeconds;
        // player_danko R3567 (16) and R3601 (41) are outside the compiled import.
        if (player.Health >= DeathThreshold || IsGodMode) return;
        Die(actor);
    }

    // Damage of one blow before armor, from the constant routine each script calls between GetVictim and ReportHit (the one
    // that returns 0.03f, 0.05f or 0.1f, followed by the routine that returns armor type 0, physical).
    private static float? DamageOf(string? script) => script switch
    {
        "icitizen_boy.bin" or "quest_d1_04_doberman1.bin" or "quest_d1_04_doberman2.bin" => 0.03f,
        "icitizen_unosha.bin" or "icitizen_worker.bin" => 0.05f,
        "icitizen_wasted_male.bin" => 0.1f,
        // ENG-47a: the two at the bonfire and the street (R418 of quest_d1_01_morlok and the same constant routine elsewhere).
        "quest_d1_01_morlok.bin" or "quest_d1_01_worker.bin" or "citizen_wasted_male.bin" or
            "patrol_wanderer.bin" or "patrol_stationary.bin" => 0.1f,
        "citizen_unosha.bin" or "citizen_worker.bin" or "citizen_unosha_attacker.bin" or "citizen_worker_attacker.bin" or
            "citizen_alkash.bin" or "citizen_butcher.bin" or "guard.bin" => 0.05f,
        "cutscene_d1_01_worker.bin" or "cutscene_d1_01_alkash.bin" => 0.05f,
        "citizen_dog.bin" or RunnerScript => 0.2f,
        "grabitel.bin" or "quest_b1_04_grabitel.bin" => 0.15f,
        "quest_b1_04_worker.bin" or "quest_b1_03_doberman.bin" => 0.03f,
        "quest_b1_05_patrol.bin" or "quest_b1_05_patrol_group.bin" => 0.1f,
        "quest_b1_05_rat.bin" => 0.025f,
        // No blow in their scripts: they cower (attack_on, attack_stay). Children are not registered, so nobody can hit them.
        "citizen_woman.bin" or "citizen_woman_victim.bin" or "citizen_wasted_girl.bin" or "citizen_dohodyaga.bin" or
            "cutscene_d1_01_woman.bin" => 0f,
        _ => null
    };

    // Hypothesis: the scripts stop their chase at the player's reach plus 50, capped at 150 (R1540), and only the wasted male's
    // common Extras give no AttackDistance, so 150 is used for him.
    private const float DefaultReach = 150;

    // R406 of Morlok and R3450 of the street attackers pass 180 as the distance to strike from; ReachSlack completes it.
    private const float OutdoorReach = 160;

    // Citizens stop 1.5 m from the player's feet, so a blow lands a little beyond the nominal reach.
    private const float ReachSlack = 20;

    /// <summary>Hypothesis: how far a doberman sees the player when no solid geometry is between them, in scene units. The
    /// scripts only receive the sight event (handler 17 of the entry group); the engine's range is not in the data.</summary>
    public const float SightRadius = 800;

    /// <summary>The morlok the player follows to Vlad the Younger.</summary>
    public const string RunnerScript = "quest_d1_01_morlok_run.bin";

    // His handler 1 of group 0, which is his only from the end of the way: there he takes the player's handle to look at him (R59).
    private static bool HasArrived(QuestActor actor) =>
        actor.ScriptName == RunnerScript && actor.Script?.Locals?.Invoke() is { Count: > 1 } slots && slots[1] is [_, _, _, _, not null];

    /// <summary>Whether an actor script is one of the day-one fighters: the four citizens whose theft reaction is a challenge, the
    /// two dobermans, the two at the bonfire and the grown street citizens.</summary>
    public static bool IsFighterScript(string? script) => DamageOf(script) != null;

    /// <summary>The common Extras file a fighter's Extras reference (the one named <c>*_common.xml</c>), or null.</summary>
    public static string? CommonFile(string extrasXml)
    {
        ArgumentNullException.ThrowIfNull(extrasXml);
        try
        {
            return XElement.Parse(extrasXml).Descendants("reference")
                .Select(r => (string?)r.Attribute("filename"))
                .FirstOrDefault(name => name?.EndsWith("_common.xml", StringComparison.OrdinalIgnoreCase) == true);
        }
        catch (System.Xml.XmlException error)
        {
            throw new MalformedDataException("Malformed fighter Extras.", innerException: error);
        }
    }

    /// <summary>Makes a placed citizen or doberman a fighter. Health and armor come from its Extras, the reach from its common
    /// Extras (null or without <c>AttackDistance</c>: the default). A health that a loaded save already holds is kept.</summary>
    public static void Register(QuestActor actor, string extrasXml, string? commonXml)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(extrasXml);
        if (actor.Fighter != null) return;
        float damage = DamageOf(actor.ScriptName) ?? throw new UnsupportedFormatException("Not a day-one fighter script.");
        try
        {
            XElement? properties = XElement.Parse(extrasXml).Element("Properties");
            float health = properties?.Element("health") == null ? 1 : Read(properties.Element("health"));
            float armor = properties?.Element("armor") == null ? 0 : Read(properties.Element("armor"));
            float reach = commonXml != null && XElement.Parse(commonXml).Element("AttackDistance") is { } element ? Read(element) : DefaultReach;
            if (health is <= 0 or > 1 || armor is < 0 or > 100 || reach <= 0)
                throw new MalformedDataException("Invalid fighter parameters.");
            actor.Fighter = new Fighter(armor, actor.IsCitizen || actor.IsDoberman || actor.IsQuestRat ? reach : OutdoorReach, damage);
            actor.Health ??= health;
        }
        catch (System.Xml.XmlException error)
        {
            throw new MalformedDataException("Malformed fighter Extras.", innerException: error);
        }

        static float Read(XElement? element) =>
            float.TryParse(element?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float number) && float.IsFinite(number)
                ? number : throw new MalformedDataException("Missing or invalid combat value.");
    }

    // Chases and strikes for every fighter that is fighting. Runs at the start of each
    // advance, so a wind-up or blow is placed within one step of its time.
    private void UpdateFighters()
    {
        // By index: the player's death adds an actor while the loop runs.
        for (int index = 0; index < _quests.Actors.Count; index++)
        {
            QuestActor actor = _quests.Actors[index];
            if (actor.Fighter is not { } fighter || actor.IsRemoved || actor.IsDead || actor == Enemy)
                continue;
            if (_quests.Dialogue.IsOpen) continue;
            if (actor.Opponent != null)
            {
                Brawl(actor, fighter);
                continue;
            }
            if (!actor.Scene.Equals(_quests.World.PlayerScene, StringComparison.OrdinalIgnoreCase) || IsPlayerDead ||
                actor.Position is not { } feet || _quests.PlayerPosition is not { } player)
            {
                // The player left the room, or died: the fight is over.
                if (actor.IsFightingPlayer) StopFighting(actor);
                fighter.Rest();
                continue;
            }
            float distance = Vector3.Distance(feet, player);
            if (!actor.IsFightingPlayer)
            {
                // Hypothesis: he senses as far as the people of the street do. On the way only a blow stops him.
                if (HasArrived(actor) && !actor.IsObstructed && distance <= QuestWorld.SenseRadius && _quests.PlayerNoAccess is not > 0)
                    Provoke(actor, ObjectRoom.PlayerHandle);
                if (actor.ScriptName == ThiefScript) LookForVictim(actor, fighter, distance);
                if (actor.IsGrifFighter && distance <= PursuitRadius) LookForRival(actor, feet);
                // The rat's sense and attack handlers both enter R228 directly, without SendPlayerEnemy.
                if (actor.IsQuestRat && !actor.IsObstructed && distance <= QuestWorld.SenseRadius && _quests.PlayerNoAccess is not > 0)
                    actor.IsFightingPlayer = true;
                if (!actor.IsFightingPlayer) continue;
            }
            // An outdoor pursuit is given up at a distance (hypothesis; the scripts pass 10000 as the longest path).
            if (actor.IsBrawling && distance > PursuitRadius)
            {
                StopFighting(actor);
                continue;
            }
            if (fighter.Damage == 0)
            {
                Cower(actor, fighter, distance);
                continue;
            }
            // A citizen's pursuit belongs to QuestWorld.FollowPlayer; a doberman walks straight at the player, and an outdoor
            // fighter walks around what stands between them.
            // R228 closes to the rat's own attack distance plus ten.
            if (actor.IsObstructed || distance > fighter.Reach + (actor.IsQuestRat ? 10 : ReachSlack))
            {
                if (actor.IsBrawling) Chase(actor, player);
                else if (!actor.IsCitizen) actor.MovementTarget = actor.IsObstructed ? null : player;
                fighter.Rest();
                continue;
            }
            if (!actor.IsCitizen) actor.MovementTarget = null;
            fighter.Due ??= _quests.Now;
            if (fighter.Due <= _quests.Now && Strike(actor, fighter)) StrikePlayer(actor, fighter);
        }
    }

    // Own armour plus the worn clothes' fixed physical armour (PROVISIONAL, ENG-43t; the formula is the existing one).
    private double PlayerArmor(PlayerState player) =>
        Math.Min(100, (Gear?.PhysicalArmor(player) ?? player.PhysicalArmor) + (IsBlocking ? BlockArmor : 0));

    // One step of an attack, as R727 of the scripts plays it: attack_beginN, the blow, attack_middleN and a second blow when the
    // model has that clip, attack_endN. Returns whether the blow lands now. Without an adapter the old provisional times stand in.
    private bool Strike(QuestActor actor, Fighter fighter)
    {
        if (!fighter.IsWindingUp)
        {
            int variants = 1;
            while (actor.Animation.LengthOf?.Invoke($"attack_begin{variants + 1}") != null) variants++;
            fighter.Attack = variants == 1 ? 1 : 1 + (int)(_quests.StreetRandom.NextDouble() * variants);
            fighter.IsWindingUp = true;
            fighter.Due = _quests.Now + Play(actor, actor.IsQuestRat ? "attack_begin" : $"attack_begin{fighter.Attack}", WindupSeconds);
            return false;
        }
        if (!fighter.IsFollowingUp && actor.Animation.LengthOf?.Invoke($"attack_middle{fighter.Attack}") != null)
        {
            fighter.IsFollowingUp = true;
            fighter.Due = _quests.Now + Play(actor, $"attack_middle{fighter.Attack}", WindupSeconds);
            return true;
        }
        fighter.IsWindingUp = false;
        fighter.IsFollowingUp = false;
        fighter.Due = _quests.Now + Play(actor, actor.IsQuestRat ? "attack_end" : $"attack_end{fighter.Attack}", RecoverySeconds);
        return true;
    }

    internal static double Play(QuestActor actor, string clip, double seconds)
    {
        actor.Animation.TryCall("PlayAnimation", ["all", clip]);
        return actor.Animation.LengthOf?.Invoke(clip) is > 0 and double length ? length : seconds;
    }

    private void StrikePlayer(QuestActor actor, Fighter fighter)
    {
        PlayerState player = _quests.World.Inventory!.State;
        double damage = fighter.Damage * Math.Max(0, 1 - PlayerArmor(player) / 100);
        Gear?.HitClothes(_quests.World.Inventory.Catalog, player, fighter.Damage);
        player.Health = Math.Max(0, player.Health - damage);
        _quests.Record(FormattableString.Invariant($"{actor.Name}: ReportHit damage={damage:0.####} player={player.Health:0.####}"));
        TakeBlow(actor, damage);
        if (player.Health >= DeathThreshold || IsGodMode) return;
        Die(actor);
    }

    /// <summary>A blow brought the fighter to zero (its script's SignalDeath): the fight with it is over and its death handler
    /// runs.</summary>
    internal void FinishFighter(QuestActor actor, int killer)
    {
        actor.IsFightingPlayer = false;
        actor.Opponent = null;
        actor.MovementTarget = null;
        actor.Fighter?.Rest();
        // The walk or the idle loop of the living must not go on in the dead. Residents and dobermans keep their routines as before.
        if (!actor.IsCitizen && !actor.IsDoberman) _quests.StopRoutines(actor);
        _quests.Record(killer == ObjectRoom.PlayerHandle ? $"{actor.Name}: combat outcome=player_victory" :
            $"{actor.Name}: killed by {_quests.Get(killer)?.Name ?? "nobody"}");
        if (!_quests.Dispatch(actor.Handle, -1, 41, killer))
            throw new UnsupportedFormatException("Missing death handler.");
    }

    /// <summary>player_danko R3567 (handler 16, property <c>health</c> changed) calls SignalDeath when health is below 0.001, and
    /// R3601 (handler 41) then adds the <c>player_death</c> blank actor unless <c>god_mode</c> is set. The same test covers the
    /// stats: hunger, exhaustion and infection lower health through the property. The adapter calls this every frame.
    /// Returns whether the player is dead.</summary>
    public bool CheckPlayerDeath()
    {
        if (IsPlayerDead || _quests.World.Inventory is not { } inventory) return IsPlayerDead;
        if (inventory.State.Health >= DeathThreshold || IsGodMode) return false;
        Die(null);
        return true;
    }

    private bool IsGodMode => _quests.World.Variables.GetValueOrDefault("god_mode") is true;

    // killer is the opponent whose blow did it, or null for the stats and a fall. A fight in progress ends in the defeat branch either way.
    private void Die(QuestActor? killer, string cause = "stats")
    {
        PlayerState player = _quests.World.Inventory!.State;
        QuestActor? fighter = Enemy;
        Due = null;
        player.Health = 0;
        IsPlayerDead = true;
        DeathCause = killer?.Name ?? cause;
        _quests.Record(killer != null ? $"player: SignalDeath killer={killer.Handle}" : $"player: SignalDeath cause={cause}");
        _quests.AddBlank(WorldStart.OutdoorScene, "player_death", _quests.World.Hero.DeathScript);
        // play_death_danko.bin ends with GameOver("gameover.xml") after the camera, blur and darkening steps; the adapter shows it.
        _quests.Record($"player_death: GameOver {GameOverForm}");
        foreach (QuestActor each in _quests.Actors)
            if (each.Fighter != null && each.IsFightingPlayer)
            {
                each.IsFightingPlayer = false;
                each.MovementTarget = null;
                each.Fighter.Rest();
            }
        if (fighter != null) _quests.FinishCombat(fighter, playerWon: false);
    }
}
