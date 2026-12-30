namespace OpenPathologic.Runtime;

/// <summary>Melee state of one actor other than the butcher: a citizen who answers a theft with a fight, a doberman, a
/// street citizen or one of the two at the bonfire. A fighter without damage only cowers.
/// Armor, reach and the damage per blow come from <see cref="Combat.Register"/>. Not thread-safe.</summary>
internal sealed class Fighter(float armor, float reach, float damage)
{
    /// <summary>Armor percent from the actor's Extras (0 to 100).</summary>
    internal float Armor { get; } = armor;

    /// <summary>Strike distance in scene units.</summary>
    internal float Reach { get; } = reach;

    /// <summary>Damage of one blow before the player's armor, in units of full health.</summary>
    internal float Damage { get; } = damage;

    /// <summary>Simulation time of the next wind-up or blow, or null while out of reach.</summary>
    internal double? Due { get; set; }

    internal bool IsWindingUp { get; set; }

    /// <summary>Number of the attack in progress: the clips are attack_begin, attack_middle and attack_end with it.</summary>
    internal int Attack { get; set; } = 1;

    /// <summary>True between the first blow of an attack with an attack_middle clip and its second blow.</summary>
    internal bool IsFollowingUp { get; set; }

    /// <summary>Simulation time of the next look around for a victim (thieves).</summary>
    internal double NextLook { get; set; }

    internal void Rest()
    {
        Due = null;
        IsWindingUp = false;
        IsFollowingUp = false;
    }
}
