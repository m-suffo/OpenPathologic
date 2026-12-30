using Godot;

namespace OpenPathologic.Godot;

/// <summary>Our playtest tools: the light sliders (F10), the hour that passes at once (F11), the map click that moves the player and,
/// in the choice of the character, the Haruspex, who is not finished. A game started from the menu (<c>play</c>)
/// has them only with <c>OPENPATHOLOGIC_TOOLS=1</c>, so that a player cannot run into them.</summary>
internal static class DevTools
{
    internal static bool AreOn { get; } = OS.IsDebugBuild() &&
        (OS.GetCmdlineUserArgs() is not ["play", ..] || OS.GetEnvironment("OPENPATHOLOGIC_TOOLS") == "1");
}
