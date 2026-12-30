namespace OpenPathologic.Runtime;

/// <summary>One indoor resident selected by the normal house script, keyed by scene and locator.</summary>
public sealed record HouseCitizen(string Scene, string Point, ScenePlacedActor Actor);
