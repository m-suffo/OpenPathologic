using OpenPathologic.Runtime;

namespace OpenPathologic.Godot;

/// <summary>Where the demo ends (ENG-92, ENG-124), which is ours: the Bachelor's first day, closed by the night at the theatre. It is told from the
/// world alone, so a game saved later ends again when it is loaded.</summary>
internal static class DemoEnd
{
    /// <summary>What the closing screen says.</summary>
    internal const string Text = "This is the end of the demo.\n\nThank you for playing.";

    private const string Theatre = "theater_danko.isc";
    // The theatre's script sets it when the show that follows the first day starts.
    private const string ShowSeen = "Performance2";
    // From midnight there is nothing left to do but the show.
    private static readonly FixedTalk Reminder = new(
        "It is past midnight, Bachelor. The day is over, and there is nothing left for you out here. You should go to the Theatre.",
        ["A play at this hour? How very provincial.", "Very well. I shall see it with my own eyes."]);
    // From this hour of the second day the theatre has no show.
    private static readonly TimeSpan LastHour = new(1, 7, 0, 0);

    /// <summary>What everybody tells the player from midnight on, or null before it and in the theatre itself.</summary>
    internal static FixedTalk? Talk(WorldStart world, TimeSpan elapsed) =>
        world.Hero == Protagonist.Bachelor && elapsed >= TimeSpan.FromDays(1) && !IsInTheatre(world) ? Reminder : null;

    /// <summary>Whether a door opened towards <paramref name="scene"/> leaves the theatre after its show, which ends the demo at that door.</summary>
    internal static bool IsLeaving(WorldStart world, string scene) => world.Hero == Protagonist.Bachelor && HasSeenShow(world) &&
        IsInTheatre(world) && !Theatre.Equals(scene, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether the player is out of the theatre after its show, as in a game saved there, or did not go and the night is over.</summary>
    internal static bool IsDue(WorldStart world, TimeSpan elapsed) => world.Hero == Protagonist.Bachelor &&
        (elapsed >= LastHour || HasSeenShow(world) && !IsInTheatre(world));

    private static bool HasSeenShow(WorldStart world) => Equals(world.Variables.GetValueOrDefault(ShowSeen), 1);

    private static bool IsInTheatre(WorldStart world) => Theatre.Equals(world.PlayerScene, StringComparison.OrdinalIgnoreCase);
}
