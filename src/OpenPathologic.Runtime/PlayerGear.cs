namespace OpenPathologic.Runtime;

/// <summary>Armour given by the worn clothes, in percentage points per type. PROVISIONAL (ENG-43t, decision of 2026-12-22):
/// the constants of the <c>OnSelect</c> scripts, each scaled by the piece's condition (ENG-52). <c>Physical</c> is <c>armor + armor_phys</c>.</summary>
public readonly record struct ArmorTotals(int Physical, int Bullet, int Fire, int Disease);

/// <summary>Lantern and crouch state of the Bachelor (ENG-33 D1-F) and what he has equipped (ENG-43c). Constants are the
/// literals of <c>player_flashlight.bin</c> and <c>player_eyes_height.bin</c>; which operand plays which role is a hypothesis
/// where noted. Times are real seconds, as the scripts' <c>sync</c> returns frame time. Equipment is a view over the inventory:
/// it never owns items, and <see cref="Prune"/> drops what the player no longer carries. Not thread-safe.</summary>
public sealed class PlayerGear
{
    /// <summary>Crouch eye-height coefficient (player_eyes_height: push 0.8).</summary>
    public const float CrouchCoefficient = 0.8f;
    /// <summary>Coefficient change per second, both ways (player_eyes_height: push 1.2).</summary>
    public const float CoefficientPerSecond = 1.2f;
    /// <summary>Seconds of light per kerosene unit (player_flashlight: remainder and quotient by 5).</summary>
    public const int SecondsPerKerosene = 5;
    /// <summary>Beam colour before flicker (player_flashlight: vector 0.4803, 0.4333, 0.2900).</summary>
    public static readonly (float Red, float Green, float Blue) LanternColor =
        (BitConverter.UInt32BitsToSingle(0x3EF5F5F7), BitConverter.UInt32BitsToSingle(0x3EDDDDDF), BitConverter.UInt32BitsToSingle(0x3E949495));
    /// <summary>Lower flicker intensity (rand 0.92 to 1).</summary>
    public const float FlickerMin = 0.92f;
    /// <summary>Upper flicker intensity.</summary>
    public const float FlickerMax = 1f;
    /// <summary>Shortest and longest seconds between flicker draws (rand 0.075 to 0.1; hypothesis for the role).</summary>
    public const float FlickerIntervalMin = 0.075f, FlickerIntervalMax = 0.1f;

    private readonly Random _random;
    private readonly SortedDictionary<int, string> _clothes = [];
    private double _litSeconds;
    private int _kerosene;

    internal double LitSeconds => IsLanternOn ? _litSeconds : 0;

    /// <summary>The bag supplying the lantern when the host provides one.</summary>
    public Inventory? Inventory { get; init; }
    private double _flickerSeconds;

    /// <summary>Creates gear with kerosene units. A seeded random keeps the flicker reproducible.</summary>
    public PlayerGear(int kerosene, int seed = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(kerosene);
        Kerosene = kerosene;
        _random = new Random(seed);
    }

    /// <summary>The plague detector; none unless the player's data gives one.</summary>
    public Plaguefinder Finder { get; init; } = new(0, 0);
    /// <summary>Kerosene units left.</summary>
    public int Kerosene
    {
        get => Inventory?.Count("kerosene") ?? _kerosene;
        private set
        {
            if (Inventory == null) _kerosene = value;
            else if (Kerosene != value) Inventory.Sync("kerosene", value);
        }
    }
    /// <summary>Whether the lantern is lit.</summary>
    public bool IsLanternOn { get; private set; }
    /// <summary>Current flicker intensity, <see cref="FlickerMin"/> to <see cref="FlickerMax"/>.</summary>
    public double Flicker { get; private set; } = 1;
    /// <summary>Eye-height coefficient, 1 standing to <see cref="CrouchCoefficient"/> crouched.</summary>
    public double EyesCoefficient { get; private set; } = 1;

    /// <summary>The item name of the equipped weapon, or null with empty hands (the punch).</summary>
    public string? Weapon { get; private set; }

    private readonly Dictionary<Firearm, int> _rounds = [];
    private readonly Dictionary<string, int> _condition = new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<int, (string Item, double Since)> _wornSince = [];

    /// <summary>Condition of a carried weapon or piece of clothes, from 100 to 0. The scalpel's is in <see cref="PlayerState"/>. Ours:
    /// one for all the items of the same type, and a new one when none is left.</summary>
    public int Condition(string item) => _condition.GetValueOrDefault(item, 100);

    /// <summary>Wears a weapon (R3451).</summary>
    public void Wear(string item, int amount)
    {
        ArgumentNullException.ThrowIfNull(item);
        _condition[item] = Math.Clamp(Condition(item) - amount, 0, 100);
    }

    /// <summary>Makes an item as good as new (ENG-52).</summary>
    public void Repair(ItemCatalog catalog, string item)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(item);
        _condition.Remove(item);
        UpdateArmor(catalog);
    }

    /// <summary>The worn clothes lose one point every so many game hours (the entry loop of their scripts, instructions 28 to 78). The
    /// count starts when a piece is put on; ours: it starts again after loading.</summary>
    public void AgeClothes(ItemCatalog catalog, double gameHours)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        bool changed = false;
        foreach ((int group, string item) in _clothes)
        {
            if (!_wornSince.TryGetValue(group, out (string Item, double Since) worn) || worn.Item != item || worn.Since > gameHours)
                worn = (item, gameHours);
            if (catalog.Find(item)?.Armor is { WearHours: > 0 and var hours } && (int)((gameHours - worn.Since) / hours) is > 0 and var points)
            {
                worn.Since += points * (double)hours;
                Wear(item, points);
                changed = true;
            }
            _wornSince[group] = worn;
        }
        if (changed) UpdateArmor(catalog);
    }

    /// <summary>A physical blow wears the clothes that took it (handler 43 of their scripts, R287): each piece loses 75 points of the
    /// raw damage times its share of the armour, or the whole of it when the player has none.</summary>
    public void HitClothes(ItemCatalog catalog, PlayerState state, double raw)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        double total = PhysicalArmor(state);
        foreach (string item in _clothes.Values)
            if (catalog.Find(item)?.Armor is { } armor)
            {
                double share = total == 0 ? 1 : (Scaled(item, armor.General) + Scaled(item, armor.Physical)) / total;
                Wear(item, (int)(raw * share * 0.75 * 100));
            }
        UpdateArmor(catalog);
    }

    // R274 of the clothes scripts: the constant times the condition over 100, in an integer slot.
    private int Scaled(string item, int armor) => armor * Condition(item) / 100;

    /// <summary>Rounds loaded in a gun. All the guns of a kind share them.</summary>
    public int Rounds(Firearm gun) => _rounds.GetValueOrDefault(gun);

    /// <summary>Takes one round for a shot. False with an empty gun.</summary>
    public bool Fire(Firearm gun)
    {
        if (Rounds(gun) == 0) return false;
        _rounds[gun]--;
        return true;
    }

    /// <summary>Fills the gun from the inventory (R3404). False when nothing was put in.</summary>
    public bool Reload(Inventory inventory, Firearm gun)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentNullException.ThrowIfNull(gun);
        int before = Rounds(gun), rounds = before;
        while (rounds < gun.Capacity && inventory.Remove(gun.Ammo, 1)) rounds++;
        _rounds[gun] = rounds;
        return rounds > before;
    }

    /// <summary>The worn clothes by <c>Group</c> (1 to 4 in <c>items.xml</c>), at most one item per group.</summary>
    public IReadOnlyDictionary<int, string> Clothes => _clothes;

    /// <summary>Armour of the worn clothes (one item per group), summed per type; see <see cref="ArmorTotals"/>. PROVISIONAL (ENG-43t):
    /// scaled by the condition of each piece (ENG-52). Refreshed whenever the clothes or their condition change.</summary>
    public ArmorTotals Armor { get; private set; }

    /// <summary>The player's physical protection in percentage points: his own plus the clothes', at most 100. Combat and the
    /// character sheet use it. Hypothesis: the clothes' physical armour is added like the player's own.</summary>
    public double PhysicalArmor(PlayerState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return Math.Min(100, state.PhysicalArmor + Armor.Physical);
    }

    private void UpdateArmor(ItemCatalog catalog)
    {
        int physical = 0, bullet = 0, fire = 0, disease = 0;
        foreach (string name in _clothes.Values)
            if (catalog.Find(name)?.Armor is { } armor)
            {
                physical += Scaled(name, armor.General) + Scaled(name, armor.Physical);
                bullet += Scaled(name, armor.Bullet);
                fire += Scaled(name, armor.Fire);
                disease += Scaled(name, armor.Disease);
            }
        Armor = new ArmorTotals(Math.Min(100, physical), Math.Min(100, bullet), Math.Min(100, fire), Math.Min(100, disease));
    }

    /// <summary>Whether the item is a weapon (it has a <c>Weapon</c> property) or clothes (<c>Category</c> 1 with a <c>Group</c>).
    /// Hypothesis: those are the equippable items; the 13 clothes of <c>items.xml</c> all carry a group from 1 to 4.</summary>
    public static bool CanEquip(ItemDefinition? item) =>
        item != null && (item.Weapon != null || item is { Category: 1, Group: > 0 });

    /// <summary>Whether this item is equipped, by name (case-insensitive).</summary>
    public bool IsEquipped(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return string.Equals(Weapon, name, StringComparison.OrdinalIgnoreCase) ||
            _clothes.Values.Any(worn => string.Equals(worn, name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Equips an item the player carries, replacing what held its place (the weapon, or the clothes of its group), or
    /// takes it off when it was already equipped (hypothesis: the same click does both). Returns false, and changes nothing,
    /// when the item is unknown, not equippable or not in the inventory. The <c>OnSelect</c> scripts of the clothes are not run:
    /// they are event handlers with timed waits, outside the flat subset (ENG-43c); their armour and wear are done here.</summary>
    public bool ToggleEquipped(Inventory inventory, string name)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentNullException.ThrowIfNull(name);
        ItemDefinition? item = inventory.Catalog.Find(name);
        if (!CanEquip(item) || inventory.Count(item!.Name) <= 0) return false;
        if (item.Weapon == null) _wornSince.Remove(item.Group!.Value);
        if (IsEquipped(item.Name))
        {
            if (item.Weapon != null) Weapon = null;
            else _clothes.Remove(item.Group!.Value);
        }
        else if (item.Weapon != null) Weapon = item.Name;
        else _clothes[item.Group!.Value] = item.Name;
        UpdateArmor(inventory.Catalog);
        return true;
    }

    /// <summary>The weapon a new game starts with, and the one a save without equipment loads with.</summary>
    public const string DefaultWeapon = "Scalpel";

    internal SaveGear CaptureEquipment() => new(Weapon, [.. _clothes.Select(worn => new SaveWorn(worn.Key, worn.Value))],
        Rounds(Firearm.Revolver), Rounds(Firearm.Rifle), Rounds(Firearm.Shotgun),
        new Dictionary<string, int>(_condition));

    /// <summary>Puts back the saved equipment. A save from before equipment existed (<paramref name="saved"/> null) gives the
    /// default weapon, if carried, and no clothes. Throws <see cref="Formats.MalformedDataException"/> for an item that is not
    /// carried, not equippable, or in the wrong slot.</summary>
    internal void RestoreEquipment(Inventory inventory, SaveGear? saved)
    {
        Weapon = null;
        _clothes.Clear();
        Armor = default;
        foreach ((Firearm gun, int rounds) in new[] { (Firearm.Revolver, saved?.Rounds ?? 0), (Firearm.Rifle, saved?.RifleRounds ?? 0), (Firearm.Shotgun, saved?.ShotgunRounds ?? 0) })
            _rounds[gun] = rounds >= 0 && rounds <= gun.Capacity ? rounds : throw new Formats.MalformedDataException("The save holds an impossible number of rounds.");
        _condition.Clear();
        _wornSince.Clear();
        foreach ((string item, int condition) in saved?.Condition ?? new Dictionary<string, int>())
            _condition[item] = condition is >= 0 and <= 100 ? condition : throw new Formats.MalformedDataException("The save holds an impossible condition.");
        if (saved == null)
        {
            ToggleEquipped(inventory, DefaultWeapon);
            return;
        }
        if (saved.Weapon != null)
        {
            if (inventory.Catalog.Find(saved.Weapon) is not { Weapon: not null } || !ToggleEquipped(inventory, saved.Weapon))
                throw new Formats.MalformedDataException("The save equips a weapon the player cannot hold.");
        }
        foreach (SaveWorn worn in saved.Clothes)
        {
            if (inventory.Catalog.Find(worn.Name) is not { Weapon: null, Category: 1 } item || item.Group != worn.Group ||
                _clothes.ContainsKey(worn.Group) || !ToggleEquipped(inventory, worn.Name))
                throw new Formats.MalformedDataException("The save wears clothes the player cannot wear.");
        }
    }

    /// <summary>The lockpick in hand opened a lock (R2404 to R2455): with one use left, as every lockpick of the game has, it is gone and
    /// the hands stay empty even when the player carries more.</summary>
    public void SpendLockpick(Inventory inventory)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        if (Weapon is not { } item || !inventory.Remove(item, 1)) return;
        Weapon = null;
    }

    /// <summary>Takes off whatever the player no longer carries.</summary>
    public void Prune(Inventory inventory)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        if (Weapon != null && inventory.Count(Weapon) <= 0) Weapon = null;
        foreach (string item in _condition.Keys.Where(item => inventory.Count(item) <= 0).ToList()) _condition.Remove(item);
        foreach (int group in _clothes.Where(worn => inventory.Count(worn.Value) <= 0).Select(worn => worn.Key).ToList())
            _clothes.Remove(group);
        UpdateArmor(inventory.Catalog);
    }

    /// <summary>Puts back the saved kerosene and lantern.</summary>
    internal void Restore(int kerosene, bool isLanternOn, double seconds = 0)
    {
        if (kerosene < 0 || Inventory != null && kerosene > (Inventory.Catalog.Find("kerosene")?.MaxCount ?? 0))
            throw new Formats.MalformedDataException("The save holds an impossible kerosene count.");
        if (!double.IsFinite(seconds) || seconds < 0 || seconds > SecondsPerKerosene || !isLanternOn && seconds != 0)
            throw new Formats.MalformedDataException("The save holds an impossible lantern state.");
        Kerosene = kerosene;
        IsLanternOn = isLanternOn;
        _litSeconds = seconds;
        _flickerSeconds = 0;
    }

    /// <summary>Switches the lantern. Lighting needs one kerosene unit, taken at once (player_flashlight R21),
    /// and the script refuses while the player sleeps (R95). Returns the new state.</summary>
    public bool Toggle(bool isSleeping)
    {
        if (IsLanternOn)
        {
            IsLanternOn = false;
            return false;
        }
        if (isSleeping || Kerosene < 1) return false;
        Kerosene--;
        IsLanternOn = true;
        _litSeconds = 0;
        _flickerSeconds = 0;
        return true;
    }

    /// <summary>Moves the eyes toward the crouch or standing coefficient at <see cref="CoefficientPerSecond"/>.</summary>
    public void UpdateEyes(bool sneak, double realSeconds)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(realSeconds);
        double step = CoefficientPerSecond * realSeconds;
        EyesCoefficient = sneak ? Math.Max(CrouchCoefficient, EyesCoefficient - step) : Math.Min(1, EyesCoefficient + step);
    }

    /// <summary>Burns the lantern for a frame: redraws the flicker and removes kerosene after each five lit seconds.
    /// The lantern goes out when the kerosene runs out or the player sleeps.</summary>
    public void Burn(double realSeconds, bool isSleeping)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(realSeconds);
        if (!IsLanternOn) return;
        if (isSleeping)
        {
            IsLanternOn = false;
            return;
        }
        _flickerSeconds -= realSeconds;
        if (_flickerSeconds <= 0)
        {
            Flicker = FlickerMin + _random.NextDouble() * (FlickerMax - FlickerMin);
            _flickerSeconds = FlickerIntervalMin + _random.NextDouble() * (FlickerIntervalMax - FlickerIntervalMin);
        }
        _litSeconds += realSeconds;
        if (_litSeconds <= SecondsPerKerosene) return;
        int units = (int)(_litSeconds / SecondsPerKerosene);
        if (Kerosene < units)
        {
            IsLanternOn = false;
            return;
        }
        Kerosene -= units;
        _litSeconds %= SecondsPerKerosene;
    }
}
