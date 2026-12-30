namespace OpenPathologic.Runtime;

/// <summary>A gun as <c>player_danko</c> defines it: the item it is loaded with, the rounds it holds, the bullets of one shot, the damage
/// they share and how far, in radians, each one strays at full condition.</summary>
public sealed record Firearm(string Name, string Ammo, int Capacity, int Bullets, float Damage, float Spread)
{
    /// <summary>Condition, out of 100, lost with each shot.</summary>
    public const int Wear = 2;

    /// <summary>Share of the damage left to a bullet that killed somebody and goes on.</summary>
    public const float PiercedShare = 0.75f;

    /// <summary>How far the bullets of a gun in that condition stray: up to 1/1.5 of a radian when it is ruined.</summary>
    public float SpreadAt(int condition) => 1 / (1.5f + (1 / Spread - 1.5f) * condition / 100);

    /// <summary>One shot, one bullet.</summary>
    public static Firearm Rifle { get; } = new("rifle", "rifle_ammo", 1, 1, 1.5f, float.Pi / 180);

    /// <summary>Six rounds.</summary>
    public static Firearm Revolver { get; } = new("revolver", "revolver_ammo", 6, 1, 0.8f, float.Pi / 120);

    /// <summary>The sawn-off shotgun: two shells of five pellets.</summary>
    public static Firearm Shotgun { get; } = new("samopal", "samopal_ammo", 2, 5, 1.8f, float.Pi / 80);

    /// <summary>The gun with that <c>Weapon</c> name in the item data, or null for any other weapon.</summary>
    public static Firearm? Find(string? weapon) => weapon?.ToLowerInvariant() switch
    {
        "rifle" => Rifle,
        "revolver" => Revolver,
        "samopal" => Shotgun,
        _ => null
    };
}
