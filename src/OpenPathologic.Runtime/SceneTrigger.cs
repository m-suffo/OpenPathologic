namespace OpenPathologic.Runtime;

/// <summary>A player volume with its actor definition and the handler 23 indoor exit lookup.</summary>
public sealed record SceneTrigger(SceneObject Definition, TriggerArea Area)
{
    /// <summary>Resolves the suffix after @ against the current scene name and the main outdoor points.</summary>
    public static PlayerPlacement? Exit(ObjectRoom room, string actor)
    {
        ArgumentNullException.ThrowIfNull(room);
        ArgumentNullException.ThrowIfNull(actor);
        int separator = actor.IndexOf('@', StringComparison.Ordinal);
        if (separator < 0 || room.SceneName is not { Length: > 0 } scene || room.Find(actor) is not { } door ||
            door.Definition.Script != "trigger_idoor.bin" || door.GetProperty("locked") != 0 || room.OutdoorPoints == null)
            return null;
        string name = $"pt_{scene}{actor[separator..]}";
        return WorldStart.FindLocator(room.OutdoorPoints, name) is { } point
            ? new PlayerPlacement(WorldStart.OutdoorScene, point.Position, point.Direction) : null;
    }
}
