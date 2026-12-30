namespace OpenPathologic.Demo;

/// <summary>Something the player can read and act on; the message is shown as it is.</summary>
internal sealed class DemoException(string message) : Exception(message);
