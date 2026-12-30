using System.Globalization;
using System.Xml.Linq;
using OpenPathologic.Formats;

namespace OpenPathologic.Runtime;

/// <summary>The Bachelor's stats and money (ENG-33 D1-F). Initial values come from the player Extras
/// (<c>player_danko.xml</c>); the baseline rates are the float constants of <c>player_stat.bin</c>, read from its bytes.
/// The script ticks once per real second with a step of (game hours per second) times 200 while sleeping,
/// so every rate here is per game hour and does not depend on the clock rate. Not thread-safe.</summary>
public sealed class PlayerState
{
    /// <summary>Game hours per stat step. The script steps once per real second, which is 1/300 hour at the
    /// provisional 12× clock; this only bounds the integration error.</summary>
    public const double StepHours = 1.0 / 300;

    // Rates per game hour, the float pushes of player_stat.bin (each is the nearest float to the fraction written here).
    /// <summary>Hunger gained per hour.</summary>
    public const float HungerPerHour = 1f / 24;
    /// <summary>Immunity gained per hour while below one half.</summary>
    public const float ImmunityRisePerHour = 0.125f;
    /// <summary>Immunity lost per hour while at or above one half.</summary>
    public const float ImmunityFallPerHour = 0.0625f;
    /// <summary>Exhaustion gained per hour awake.</summary>
    public const float TirednessPerHour = 0.0625f;
    /// <summary>Exhaustion lost per hour asleep.</summary>
    public const float RestPerHour = 0.125f;
    /// <summary>Infection below one third, per hour, times DiseaseSpeed.</summary>
    public const float EarlyDiseasePerHour = 1f / 144;
    /// <summary>Infection from one third, per hour, times DiseaseSpeed.</summary>
    public const float LateDiseasePerHour = 1f / 24;
    /// <summary>Health lost per hour per unit of infection above 0.001.</summary>
    public const float DiseaseHealthPerHour = 1f / 6;
    /// <summary>Health lost per hour at full hunger.</summary>
    public const float StarvationHealthPerHour = 1f / 3;
    /// <summary>Health lost per hour at full exhaustion.</summary>
    public const float ExhaustionHealthPerHour = 1f / 6;

    /// <summary>Player Extras reach in scene units.</summary>
    public double AttackDistance { get; private set; } = 150;
    /// <summary>Combined general and physical protection in percentage points.</summary>
    public double PhysicalArmor { get; private set; }
    /// <summary>Remaining condition of the starting scalpel, in percent.</summary>
    public int ScalpelDurability { get; internal set; } = 100;
    /// <summary>Health, 0 to 1.</summary>
    public double Health { get; set; } = 1;
    /// <summary>Immunity, 0 to 1. It drifts toward one half.</summary>
    public double Immunity { get; set; } = 0.5;
    /// <summary>Hunger, 0 to 1.</summary>
    public double Hunger { get; set; }
    /// <summary>Exhaustion (the property is called tiredness), 0 to 1.</summary>
    public double Tiredness { get; set; }
    /// <summary>Infection (the property is called disease), 0 to 1.</summary>
    public double Disease { get; set; }
    /// <summary>Reputation, 0 to 1. Nothing in the player scripts changes it over time.</summary>
    public double Reputation { get; set; } = 1;
    /// <summary>Money in coins.</summary>
    public int Money { get; set; }
    /// <summary>Multiplier of the infection rate.</summary>
    public int DiseaseSpeed { get; set; } = 1;
    /// <summary>Level of the plague detector at the start (<c>visir</c>), 0 without one.</summary>
    public int FinderLevel { get; private set; }
    /// <summary>Its charge at the start (<c>vcharge</c>).</summary>
    public int FinderCharge { get; private set; }
    /// <summary>The script's <c>sleeping</c> property: set while the sleep window runs.</summary>
    public bool IsSleeping { get; set; }
    /// <summary>Standing eye height in centimetres (<c>EyesHeight</c> of the Extras).</summary>
    public double EyesHeightCentimeters { get; private set; } = 160;
    /// <summary>Total units of kerosene in the starting items. Duplicate item tags collapse to the first
    /// (hypothesis, matching capture 21, which shows one stack of 30).</summary>
    public int Kerosene { get; private set; }
    /// <summary>The items of the Extras <c>Items</c> list (same collapse of repeated tags), for <see cref="Inventory"/>.</summary>
    public IReadOnlyList<ItemAmount> StartingItems { get; private set; } = [];

    /// <summary>Reads the player Extras XML. Missing numeric properties keep the type defaults.</summary>
    public static PlayerState FromExtras(string xml)
    {
        ArgumentNullException.ThrowIfNull(xml);
        XElement root;
        try { root = XDocument.Parse(xml).Root ?? throw new MalformedDataException("Player Extras have no root."); }
        catch (System.Xml.XmlException)
        {
            throw new MalformedDataException("Player Extras are not well-formed XML.");
        }
        var state = new PlayerState();
        if (root.Element("EyesHeight") is { } eyes) state.EyesHeightCentimeters = Number(eyes.Value);
        if (root.Element("AttackDistance") is { } reach)
        {
            state.AttackDistance = Number(reach.Value);
            if (state.AttackDistance <= 0) throw new MalformedDataException("Invalid player attack distance.");
        }
        foreach (XElement item in root.Element("Items")?.Elements() ?? [])
        {
            if (!string.Equals(item.Element("Name")?.Value, "Scalpel", StringComparison.OrdinalIgnoreCase)) continue;
            if (item.Element("Properties")?.Element("durability") is { } condition)
            {
                if (!int.TryParse(condition.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) || value is < 0 or > 100)
                    throw new MalformedDataException("Invalid scalpel durability.");
                state.ScalpelDurability = value;
            }
            break;
        }
        foreach (XElement property in root.Element("Properties")?.Elements() ?? [])
        {
            double value = Number(property.Value);
            switch (property.Name.LocalName)
            {
                case "armor" or "armor_phys": state.PhysicalArmor += Math.Clamp(value, 0, 100); break;
                case "health": state.Health = Unit(value); break;
                case "immunity": state.Immunity = Unit(value); break;
                case "hunger": state.Hunger = Unit(value); break;
                case "tiredness": state.Tiredness = Unit(value); break;
                case "disease": state.Disease = Unit(value); break;
                case "reputation": state.Reputation = Unit(value); break;
                case "money": state.Money = (int)Math.Clamp(value, 0, int.MaxValue); break;
                case "visir": state.FinderLevel = (int)Math.Clamp(value, 0, 4); break;
                case "vcharge": state.FinderCharge = (int)Math.Clamp(value, 0, Plaguefinder.MaxCharge); break;
                case "DiseaseSpeed": state.DiseaseSpeed = (int)Math.Clamp(value, 0, 1000); break;
            }
        }
        state.StartingItems = ItemExtras.Read(root);
        state.Kerosene = state.StartingItems.Where(item => item.Name == "kerosene").Sum(item => item.Count);
        return state;
    }

    /// <summary>Advances the stats by game time, in steps of <see cref="StepHours"/> or less. The order within a step is
    /// the script's: hunger, immunity, infection, exhaustion, health.</summary>
    public void Advance(TimeSpan gameTime)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(gameTime, TimeSpan.Zero);
        double remaining = gameTime.TotalHours;
        while (remaining > 0)
        {
            double hours = Math.Min(remaining, StepHours);
            Step(hours);
            remaining -= hours;
        }
    }

    /// <summary>Adds only the running surcharge for real seconds spent moving. Provisional policy
    /// (ENG-33 AF): double the awake rate. Advance still handles regular time and health damage.</summary>
    public void ApplyRunningCost(double realSeconds)
    {
        if (!double.IsFinite(realSeconds) || realSeconds < 0)
            throw new ArgumentOutOfRangeException(nameof(realSeconds));
        if (!IsSleeping)
            Tiredness = Math.Min(1, Tiredness + realSeconds * GameClock.GameMinutesPerRealSecond / 60 * TirednessPerHour);
    }

    private void Step(double hours)
    {
        Hunger = Math.Clamp(Hunger + HungerPerHour * hours, 0, 1);
        if (Immunity < 0.5) Immunity = Math.Min(Immunity + ImmunityRisePerHour * hours, 0.5);
        else Immunity = Math.Max(Immunity - ImmunityFallPerHour * hours, 0);
        if (Disease < 0.001) Disease = 0;
        else
        {
            double rate = Disease < 1.0 / 3 ? EarlyDiseasePerHour : LateDiseasePerHour;
            Disease = Math.Min(Disease + rate * hours * DiseaseSpeed, 1);
        }
        Tiredness = Math.Clamp(Tiredness + (IsSleeping ? -RestPerHour : TirednessPerHour) * hours, 0, 1);
        double damage = 0;
        if (Disease > 0.001) damage += DiseaseHealthPerHour * Disease;
        if (Hunger >= 1) damage += StarvationHealthPerHour;
        if (Tiredness >= 1) damage += ExhaustionHealthPerHour;
        Health = Math.Clamp(Health - damage * hours, 0, 1);
    }

    private static double Number(string text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value)
            ? value : throw new MalformedDataException("Player Extras hold a non-numeric value.");

    private static double Unit(double value) => Math.Clamp(value, 0, 1);
}
