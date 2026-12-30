namespace OpenPathologic.Runtime;

/// <summary>Compiled entry, use (0, one object) and text (26, one string) handlers of one room object.</summary>
public sealed record ObjectScript(Action Entry, Action<object?>? Use = null, Action<string>? Receive = null);
