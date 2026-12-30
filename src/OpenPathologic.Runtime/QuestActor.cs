using System.Numerics;

namespace OpenPathologic.Runtime;

/// <summary>How an outdoor actor was added: blank by script name, placed from Extras, scripted without a transform,
/// stationary on a scene, or by type.</summary>
public enum QuestActorKind
{
    /// <summary>AddBlankActor: no transform and a script file name.</summary>
    Blank,
    /// <summary>AddActor: a position, a direction and an Extras file.</summary>
    Placed,
    /// <summary>AddScriptedActor: a script file and a position argument.</summary>
    Scripted,
    /// <summary>The AddStationaryActor method of a scene.</summary>
    Stationary,
    /// <summary>AddActorByType: a type name and an Extras file.</summary>
    ByType,
    /// <summary>A street citizen the world's region population asked for (ENG-41a). Not saved: it is streamed in and out
    /// around the player.</summary>
    Street,
    /// <summary>An interior itself, whose own script runs in it (ENG-64).</summary>
    Scene
}

/// <summary>What an actor's head turns toward (LookAsync "head"): the target actor's handle and an offset from the target's
/// feet in scene units, as the script computed it (the target's eye height).</summary>
public sealed record ActorLook(int Target, Vector3 Offset);

/// <summary>A sound that repeats at an actor for as long as it stands (PlayLoopedGlobalSound): the key in its Extras and an offset
/// from it in scene units.</summary>
public sealed record ActorLoop(string Key, Vector3 Offset);

/// <summary>One outdoor actor added by a world or quest script. Positions are original scene units.</summary>
public sealed class QuestActor
{
    internal QuestActor(int handle, string name, QuestActorKind kind, string scene)
    {
        Handle = handle;
        Name = name;
        Kind = kind;
        Scene = scene;
    }

    /// <summary>Handle returned to the script.</summary>
    public int Handle { get; internal set; }

    /// <summary>Actor name, or the type name for <see cref="QuestActorKind.ByType"/>.</summary>
    public string Name { get; }

    /// <summary>How the actor was added.</summary>
    public QuestActorKind Kind { get; }

    /// <summary>Scene key the script named.</summary>
    public string Scene { get; }

    /// <summary>Position, or null when the call has none or only a zero argument that is not a place.</summary>
    public Vector3? Position { get; internal set; }

    /// <summary>Facing, or null with <see cref="Position"/>.</summary>
    public Vector3? Direction { get; internal set; }

    /// <summary>Destination requested by FollowPath, in scene units. The host supplies the walkable surface.</summary>
    public Vector3? MovementTarget { get; internal set; }

    /// <summary>The host could not walk the requested leg: the script goes on as if it had arrived.</summary>
    public void CancelMovement() => MovementTarget = null;

    /// <summary>Reports the host's grounded pose so position and direction queries see the moving actor.</summary>
    public void UpdatePose(Vector3 position, Vector3 direction)
    {
        if (Position == null || IsRemoved) throw new InvalidOperationException("Expected a live placed actor.");
        if (!float.IsFinite(position.LengthSquared())) throw new ArgumentOutOfRangeException(nameof(position));
        if (!float.IsFinite(direction.LengthSquared()) || direction == Vector3.Zero)
            throw new ArgumentOutOfRangeException(nameof(direction));
        Position = position;
        Direction = Vector3.Normalize(direction);
        if (MovementTarget is { } target && target.X == position.X && target.Z == position.Z)
            MovementTarget = null;
    }

    /// <summary>The head look the script requested with LookAsync and not yet released with UnlookAsync, or null. The host turns
    /// the head toward it.</summary>
    public ActorLook? Look { get; internal set; }

    /// <summary>True once the script called SensePlayerOnly(true): the engine then reports the player coming near with handler 1
    /// of the entry group (hypothesis, ENG-41s).</summary>
    public bool SensesPlayer { get; internal set; }

    internal bool IsPlayerNear { get; set; }

    /// <summary>The sound the script keeps repeating at the actor, or null. The host plays it with the actor's node.</summary>
    public ActorLoop? Loop { get; internal set; }

    /// <summary>Animation requests and waits for this actor, bound when the host creates its model.</summary>
    public ScriptAnimation Animation { get; } = new();

    /// <summary>True for a street citizen streamed in for a region of the world's population table.</summary>
    public bool IsAmbient => Kind == QuestActorKind.Street;

    /// <summary>What is left on the body of a street citizen, once it was opened.</summary>
    internal ItemContainer? Loot { get; set; }

    /// <summary>One of the three who stay where the woman was burnt (<c>cutscene_d1_01.bin</c>): then they walk about and talk like anybody in
    /// the street, whose script theirs is without the trade.</summary>
    public bool IsBurnWitness => ScriptName?.StartsWith("cutscene_d1_01_", StringComparison.Ordinal) == true;

    /// <summary>Whoever walks about the town at will.</summary>
    public bool IsStroller => IsAmbient || IsBurnWitness;

    /// <summary>The zero-based region a street citizen belongs to, or -1.</summary>
    public int Region { get; internal init; } = -1;

    /// <summary>Extras file name, or null.</summary>
    public string? Extras { get; internal init; }

    /// <summary>Script file that drives the actor, from the call or from the Extras, or null.</summary>
    public string? ScriptName { get; internal init; }

    // Keep the existing quest fire on its original random sequence for saves and quest replays.
    internal bool IsAmbientFireLight => ScriptName == "light_fire.bin" && Name != "d1q01_light";

    /// <summary>The point the script named, when the actor was placed at a locator.</summary>
    public string? Point { get; internal set; }

    /// <summary>True once the actor received the text "cleanup". Not saved: a game saved and loaded afterwards treats the actor
    /// as loaded again.</summary>
    public bool IsCleanupRequested { get; internal set; }

    /// <summary>Whether the unload handler (6) was sent for the present absence of the player from the actor's scene.</summary>
    internal bool IsUnloadSent { get; set; }

    /// <summary>The player has been in the town with the running Morlok, who was placed while they were in a house.</summary>
    internal bool WasLoaded { get; set; }

    /// <summary>True once a script removed the actor.</summary>
    public bool IsRemoved { get; internal set; }

    /// <summary>True when an imported script is bound. Citizens only run the theft handler.</summary>
    public bool IsScripted => Script != null;

    /// <summary>Whether PlayAnimation requested the scripted model's tracks.</summary>
    public bool IsAnimationRequested { get; internal set; }

    /// <summary>Current per-channel scale requested by the flickering light script.</summary>
    public Vector3 LightScale { get; internal set; } = Vector3.One;

    /// <summary>Whether the imported actor has a use handler. A registered fighter is used as a corpse and, outdoors, while it is
    /// not fighting: the street citizens, the two at the bonfire and the two boys of the powder house talk.</summary>
    public bool CanUse => !IsRemoved && !IsLeaving && (IsDead ? Fighter != null && IsCorpse && (CorpseGroup != null || Script?.Use != null) :
        Script?.Use != null && !IsCitizen && !IsFighting && !IsFleeing);

    /// <summary>A fighter whose death handler has finished: the six fighter scripts set their global slot 0 at its end (R3721 of
    /// the doberman, the same routine in the citizens), and the use handler then trades the stock instead of talking.</summary>
    public bool IsCorpse => IsDead && (CorpseGroup != null ? Animation.IsLockedAtEnd :
        Script?.Locals?.Invoke() is { Count: > 0 } slots && slots[0].Length > 0 && slots[0][0] is true);

    /// <summary>When it died, on the clock of <see cref="QuestWorld"/>, or null for a body that a save brought. Not saved.</summary>
    internal double? DiedAt { get; set; }

    /// <summary>The handler group a script changes to when it dies, for those whose body is opened by that group's handler 0 and
    /// not by their use handler (R1357 of Morlok). Null for the others.</summary>
    internal int? CorpseGroup => ScriptName switch
    {
        "quest_d1_01_morlok.bin" or "quest_d1_01_worker.bin" => 5,
        Combat.RunnerScript => 4,
        "quest_b1_04_grabitel.bin" or "quest_b1_04_worker.bin" => 1,
        "quest_b1_05_patrol.bin" or "quest_b1_05_patrol_group.bin" => 5,
        "quest_b1_03_doberman.bin" => 6,
        "patrol_stationary.bin" => 6,
        "patrol_wanderer.bin" => 7,
        Combat.ThiefScript => 8,
        _ => null
    };

    /// <summary>An indoor resident placed by the normal house script.</summary>
    public bool IsCitizen => ScriptName?.StartsWith("icitizen_", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>A shopkeeper (ENG-74) or the barman of the tavern (ENG-77).</summary>
    public bool IsSalesman => ScriptName is "salesman.bin" or "salesman_kabak.bin";

    internal bool IsQuestRat => ScriptName == "quest_b1_05_rat.bin";

    internal bool IsQuestPatrol => ScriptName is "quest_b1_05_patrol.bin" or "quest_b1_05_patrol_group.bin";

    internal bool IsGrifFighter => ScriptName is "quest_b1_04_grabitel.bin" or "quest_b1_04_worker.bin";

    /// <summary>A rat of MladVlad's cellar or the house where Spi4ka is hiding.</summary>
    public bool IsHouseRat => ScriptName == "rat_indoor.bin" || IsQuestRat;

    /// <summary>Somebody who belongs to a house and to no quest: a shopkeeper, one of the idle people (ENG-74), the dancer and the
    /// customers of the tavern or a rat (ENG-77). The script only goes on while the player is in the same house.</summary>
    public bool IsHouseholder => IsSalesman || IsHouseRat || ScriptName is "disp_idler.bin" or "nudegirl_dance.bin" or "cs_play_cycle.bin";

    /// <summary>A bull of the pens in the town: its script only plays idle clips and sounds, for whoever is there (ENG-84).</summary>
    internal bool IsBull => ScriptName == "bull.bin";

    /// <summary>An ordinary house, or the powder house, whose own script puts the plates, the food and the knives on its tables once
    /// (ENG-79).</summary>
    internal bool IsHouse => Kind == QuestActorKind.Scene && ScriptName is "scene_normal.bin" or "quest_d1_04_scene.bin";

    /// <summary>One of the two dead of the first morning, which the street scene of each protagonist has as part of the town.</summary>
    public bool IsStreetBody => ScriptName is "quest_d1_01_corpse.bin" or "quest_b1_01_corpse.bin";

    internal bool IsDoberman => ScriptName is "quest_d1_04_doberman1.bin" or "quest_d1_04_doberman2.bin";

    /// <summary>Remaining health of a melee opponent, in units of full health.</summary>
    public float? Health { get; internal set; }

    internal Fighter? Fighter { get; set; }

    /// <summary>Whether the player can fight this actor (see <see cref="Combat.Register"/>).</summary>
    public bool IsFighter => Fighter != null;

    /// <summary>Set by the adapter: solid geometry lies between the actor and the player, so it cannot approach or strike.</summary>
    public bool IsObstructed { get; set; }

    /// <summary>True between SendPlayerEnemy and combat resolution.</summary>
    public bool IsFightingPlayer { get; internal set; }

    /// <summary>The handle of the actor, not the player, this one attacks or cowers from, or null.</summary>
    public int? Opponent { get; internal set; }

    /// <summary>Whether the actor is in a fight with anybody.</summary>
    public bool IsFighting => IsFightingPlayer || Opponent != null;

    // While an outdoor fighter fights, Combat drives it and its own routines wait. Residents and dobermans have no ambient loop.
    internal bool IsBrawling => Fighter != null && !IsDead && IsFighting && !IsCitizen && !IsDoberman;

    /// <summary>What a street citizen runs from (ENG-106), or null.</summary>
    internal Vector3? Threat { get; set; }

    internal int FleeLegs { get; set; }

    /// <summary>Whether a street citizen is running away.</summary>
    public bool IsFleeing => Threat != null;

    // Its own routines wait while it fights or runs away.
    internal bool IsDiverted => IsBrawling || IsFleeing;

    /// <summary>True once a quest removed a stationary actor the player may still see: it goes when it is out of sight.</summary>
    public bool IsLeaving { get; internal set; }

    /// <summary>The citizen has faced the thief for the warning animation.</summary>
    public bool IsAlarmed { get; internal set; }

    /// <summary>True once the actor's script calls SetDeathState.</summary>
    public bool IsDead { get; internal set; }

    internal QuestScript? Script { get; set; }

    /// <summary>The goods the barter window offers. Saved, except a street citizen's, who is streamed in again.</summary>
    internal TradeStock Stock { get; } = new();

    /// <summary>What the actor offers in the barter window.</summary>
    public IReadOnlyList<ItemAmount> TradeStock => Stock.Items;
}
