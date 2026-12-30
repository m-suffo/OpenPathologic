namespace OpenPathologic.Runtime;

/// <summary>What a compiled actor script waits for before it continues: a number of seconds (Sleep) a dialogue reply, the end of
/// the animation it started (WaitForAnimEnd) or of the camera sequence (CameraWaitForPlayFinish). The <see cref="QuestWorld"/> scheduler resumes it. ENG-33 D1-R.</summary>
public readonly record struct QuestWait(double Seconds, bool UntilAnimationEnd = false, object?[]? Arguments = null,
    Func<int, int, bool>? DialogueReply = null, bool UntilArrival = false, bool UntilCombatOutcome = false, bool UntilCameraEnd = false);
