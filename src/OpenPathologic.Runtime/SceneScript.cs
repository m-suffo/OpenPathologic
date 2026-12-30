namespace OpenPathologic.Runtime;

/// <summary>Compiled entry and optional handlers for one scene instance, bound to its host.</summary>
public sealed record SceneScript(Action Entry, Action<int, float>? OnGameTime = null,
    Action? Enter = null, Action? Leave = null, Action<string>? Receive = null);
