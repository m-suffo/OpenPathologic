using OpenPathologic.Formats;

namespace OpenPathologic.Runtime;

/// <summary>One actor's animation natives. The adapter writes query results into descriptor zero and
/// owns the continuation until playback ends. No engine state is retained here.</summary>
public sealed class ScriptAnimation
{
    /// <summary>Receives the native name, descriptors in script order and an optional continuation.</summary>
    public Action<string, object?[], Action?>? Requested { get; set; }

    /// <summary>Seconds of a clip of the "all" group, or null when the model lacks it. Null while no adapter plays clips.</summary>
    public Func<string, double?>? LengthOf { get; set; }

    /// <summary>True once the script holds the last frame of a clip (LockAnimationEnd): the body has fallen.</summary>
    internal bool IsLockedAtEnd { get; private set; }

    internal void WaitForEnd(Action resume, object?[] arguments)
    {
        ArgumentNullException.ThrowIfNull(resume);
        ArgumentNullException.ThrowIfNull(arguments);
        if (arguments.Length > 1) throw new UnsupportedFormatException("Unexpected WaitForAnimEnd arity.");
        if (Requested == null) throw new UnsupportedFormatException("Animation wait requires a playback adapter.");
        Requested("WaitForAnimEnd", arguments, resume);
    }

    internal bool TryCall(string name, object?[] arguments)
    {
        switch (name, arguments.Length)
        {
            case ("PlayAnimation", 0) when Requested != null:
            case ("PlayAnimation", 2 or 3):
            case ("WaitForAnimEnd", 0 or 1):
            case ("StopAnimation" or "StopGroup0" or "StopSecondaryAnimation" or "lshStopAnimation" or "lshWaitForAnimEnd" or "lshStopSpeech", 0):
            case ("lshPlaySpeech", 1):
            case ("GetAnimationOffset" or "LockAnimation" or "lshGetAnimTimes" or "lshPlayAnimation", 3):
                break;
            case ("LockAnimationEnd", 2):
                IsLockedAtEnd = true;
                break;
            case ("FadeSecondaryAnimation", 4):
            case ("GetSecondaryAnimationType", 1):
                break;
            case ("HasAnimation", 3):
            case ("HasAnimationTrack" or "lshHasAnimation" or "lshHasSpeech", 2):
            case ("IsAnimationPlaying", 1):
                arguments[0] = false;
                break;
            // The length of the figure's own record; nothing without a model.
            case ("GetAnimationLength", 1):
                arguments[0] = 0f;
                break;
            default:
                return false;
        }
        Requested?.Invoke(name, arguments, null);
        return true;
    }
}
