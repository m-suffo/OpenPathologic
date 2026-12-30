namespace OpenPathologic.Runtime;

public sealed partial class ObjectNatives
{
    /// <summary>Compiled instance bound by the host. Receive and Use share this instance's group slots.</summary>
    public ObjectScript? Script { get; set; }

    /// <summary>Trigger/2 for compiled object scripts. Quest, scene and unknown targets retain the world binding.</summary>
    public void Trigger(object? target, object? text)
    {
        if (target is int handle && _room.Get(handle) is { } actor)
            _room.Send(actor, Text(text));
        else
            Call("Trigger", [target, text]);
    }
}
