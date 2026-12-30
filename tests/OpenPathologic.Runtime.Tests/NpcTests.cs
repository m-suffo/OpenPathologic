using OpenPathologic.Formats;
using OpenPathologic.Formats.Scenes;

namespace OpenPathologic.Runtime.Tests;

// ENG-33 D1-K: synthetic checks of the world requests an NPC dialogue makes from a room.
internal static class NpcTests
{
    internal static void ActorTrigger()
    {
        var lines = new List<string>();
        ObjectRoom room = ObjectTests.Room(lines);
        ObjectNatives box = room.Find("box")!;
        ObjectNatives door = room.Find("lab@door1")!;
        bool ready = false;
        bool used = false;
        box.Script = new ObjectScript(() => { }, Use: _ => used = ready, Receive: text => ready |= WorldStart.Same(text, "Zone"));
        room.EnterActorTrigger("Zone", "box", door.Handle);
        room.EnterActorTrigger("Zone", "missing", ObjectRoom.PlayerHandle);
        room.EnterActorTrigger("Zone", door.Name, ObjectRoom.PlayerHandle);
        room.EnterActorTrigger("zone", "box", ObjectRoom.PlayerHandle);
        box.Script.Use!(ObjectRoom.PlayerHandle);
        Check(!used && lines.Count(line => line.StartsWith("Trigger ", StringComparison.Ordinal)) == 2);
        room.EnterActorTrigger("Zone", "box", ObjectRoom.PlayerHandle);
        box.Script.Use(ObjectRoom.PlayerHandle);
        Check(used && lines.SequenceEqual(room.Requests) && lines[^1] == "Trigger actor=box text=Zone");
    }

    internal static void ObjectMessages()
    {
        var lines = new List<string>();
        var received = new List<string>();
        (ObjectRoom room, _) = Setup(lines, received, advanceHandles: 2);
        ObjectNatives box = room.Find("box")!;
        ObjectNatives door = room.Find("lab@door1")!;
        box.Script = new ObjectScript(() => { }, Receive: text => box.Trigger(door.Handle, text));
        door.Script = new ObjectScript(() => { }, Receive: text => door.Trigger(box.Handle, text));
        Throws<UnsupportedFormatException>(() => door.Trigger(box.Handle, "loop"));
        box.Script = new ObjectScript(() => { }, Receive: received.Add);
        door.Trigger(box.Handle, "local");
        object?[] quest = [null, "outdoor", "quest", "quest.bin"];
        door.Call("AddBlankActor", quest);
        door.Trigger(quest[0], "outdoor");
        door.Trigger(99, "missing");
        Check(received is ["local", "outdoor"] && lines.Contains("Trigger actor=99 text=missing"));
    }

    internal static void WorldNatives()
    {
        var lines = new List<string>();
        var received = new List<string>();
        (ObjectRoom room, WorldStart world) = Setup(lines, received, advanceHandles: 2);
        ObjectNatives box = room.Find("box")!;

        // The room finds an outdoor quest actor by name, and Trigger delivers the text to its handler.
        object?[] blank = [null, "outdoor", "quest", "quest.bin"];
        box.Call("AddBlankActor", blank);
        object?[] found = [null, "quest"];
        box.Call("FindActor", found);
        Check(found[0] is int handle && handle == (int)blank[0]! && handle > box.Handle);
        box.Call("Trigger", [found[0], "place_masks"]);
        Check(received is ["place_masks"] && lines.Contains("box: Trigger quest handle=4 text=place_masks") &&
            lines.Contains("Trigger actor=quest text=place_masks"));
        // Any other target is recorded by the world and reaches no handler.
        box.Call("Trigger", [99, "lost"]);
        Check(received.Count == 1 && lines.Contains("Trigger actor=99 text=lost"));
        found = [null, "absent"];
        box.Call("FindActor", found);
        Check(found[0] is 0);

        // Vectors, diary records, random numbers and the one request kept as text.
        object?[] vector = [null];
        box.Call("CreateIntVector", vector);
        box.Method("add", vector[0], [5]);
        object?[] size = [null];
        box.Method("size", vector[0], size);
        Check(vector[0] is WorldVector { Kind: "Int" } && size[0] is 1);
        object?[] diary = [null];
        box.Call("GetDiaryRoot", diary);
        box.Call("SetDiarySection", ["notes"]);
        box.Call("CreateDiaryEntry", [null, "a", 1, 2]);
        object?[] node = [7, null];
        box.Method("Find", diary[0], node);
        box.Method("Remove", node[1], []);
        Check(lines.Contains("SetDiarySection notes") && lines.Contains($"DiaryRemove node={node[1]}"));
        object?[] number = [null, 4];
        box.Call("irand", number);
        Check(number[0] is >= 0 and < 4);
        box.Call("TriggerWorld", ["playsound", "giveitem"]);
        Check(lines.Contains("box: TriggerWorld playsound giveitem"));
        Check(world.Variables.Count == 0);

        // No evidence for these: they fail by name.
        Throws<UnsupportedFormatException>(() => box.Call("CreateInvItem", [null]));
        Throws<UnsupportedFormatException>(() => box.Method("Remove", box.Handle, []));
    }

    internal static void ReturnValue()
    {
        ObjectNatives box = ObjectTests.Room([]).Find("box")!;
        Dialogue dialogue = box.Dialogue;
        object?[] result = [null];
        box.Method("SetReturnValue", dialogue, [2000]);
        box.Method("GetReturnValue", dialogue, result);
        Check(result[0] is 2000);
        Throws<UnsupportedFormatException>(() => box.Method("SetReturnValue", dialogue, ["2000"]));
    }

    internal static void QuestHandleCollision()
    {
        // The first world handle is also the first room object's: the lookup refuses to pick one.
        var lines = new List<string>();
        (ObjectRoom room, _) = Setup(lines, [], advanceHandles: 0);
        ObjectNatives box = room.Find("box")!;
        box.Call("AddBlankActor", [null, "outdoor", "quest", "quest.bin"]);
        Throws<UnsupportedFormatException>(() => box.Call("FindActor", [null, "quest"]));
    }

    internal static void NoWorld()
    {
        ObjectNatives box = ObjectTests.Room([]).Find("box")!;
        Throws<UnsupportedFormatException>(() => box.Call("Trigger", [5, "text"]));
        Throws<UnsupportedFormatException>(() => box.Call("GetDiaryRoot", [null]));
        Throws<UnsupportedFormatException>(() => box.Method("size", new WorldVector("Int"), [null]));
    }

    private static (ObjectRoom Room, WorldStart World) Setup(List<string> lines, List<string> received, int advanceHandles)
    {
        var host = new ScriptHost(new GameClock(), lines.Add);
        var world = new WorldStart(new WorldDefinition("w.bin", new Dictionary<string, string>()), _ => [], host.Trace);
        for (int i = 0; i < advanceHandles; i++) world.FindActor($"d{i}@door1");
        var factories = new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>
        {
            ["quest.bin"] = (_, _) => new QuestScript(() => { }, received.Add)
        };
        world.Quests = new QuestWorld(world, host, factories, _ => null, () => [], host.Trace);
        return (ObjectTests.Room(lines, world), world);
    }

    private static void Check(bool condition)
    {
        if (!condition) throw new InvalidOperationException("Failed assertion.");
    }

    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }
}
