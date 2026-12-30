using System.Diagnostics.CodeAnalysis;

namespace OpenPathologic.Godot;

/// <summary>What the checks share.</summary>
internal static class CheckTools
{
    /// <summary>Fails the check with <paramref name="message"/> unless the condition holds.</summary>
    internal static void Require([DoesNotReturnIf(false)] bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
