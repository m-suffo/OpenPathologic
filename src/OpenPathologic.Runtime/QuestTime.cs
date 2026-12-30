using OpenPathologic.Formats;

namespace OpenPathologic.Runtime;

public sealed partial class QuestWorld
{
    // The host already orders absolute times, catches up after sleep and saves its queue. Reserve
    // 0x8....... for actor callbacks in this import (world registrations use nonnegative IDs).
    private const int ActorEvent = int.MinValue;
    private const int IdBits = 12;

    internal void SetTimeEvent(QuestActor actor, int id, float hours)
    {
        if (actor.Handle is <= 0 or > ushort.MaxValue || id is < 0 or >= (1 << IdBits))
            throw new UnsupportedFormatException("Actor time event exceeds the supported handle or ID range.");
        Host.SetTimeEvent(ActorEvent | (actor.Handle << IdBits) | id, hours);
    }

    /// <summary>Routes a host callback to its original actor, even after a save. Returns false for world callbacks.</summary>
    public bool DispatchTimeEvent(int token, float hours)
    {
        if ((token >> 28) != (ActorEvent >> 28)) return false;
        int handle = (token >> IdBits) & ushort.MaxValue;
        if (Get(handle) is not { Script: { } script } actor) return true;
        int id = token & ((1 << IdBits) - 1);
        // The cured worker calls his cleanup routine directly from handler 9, without a Trigger.
        if (actor.ScriptName == "quest_b1_02_worker.bin") actor.IsCleanupRequested = true;
        if (!Dispatch(handle, script.EntryGroup, 9, id, hours))
            throw new UnsupportedFormatException("Missing actor time handler.");
        // R12 defers removal of a loaded body to R26. With no district streaming, use
        // the day boundary as the unload point for these two static actors.
        if (!actor.IsRemoved && actor.IsStreetBody)
            Dispatch(handle, script.EntryGroup, 6);
        return true;
    }
}
