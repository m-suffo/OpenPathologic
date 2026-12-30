using OpenPathologic.Formats;
using OpenPathologic.Formats.Vfs;

namespace OpenPathologic.Runtime.Tests;

// ENG-33 D1-N: synthetic checks of the scene reader for characters and trigger areas, and of late object addition.
internal static class NpcInteriorTests
{
    internal static void Reader()
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory();
        try
        {
            TranspilerTests.Archive(folder, "Scenes.vfs",
                ("wrapper.isc", "<Scene><reference filename=\"base.isc\" node=\"Scene\"/><Actor Name=\"NPC_Test\" Extras=\"npc.xml\" Location=\"pt_test\"/></Scene>"u8.ToArray()),
                ("base.isc", "<Scene><Actor Name=\"area\" Extras=\"zone.xml\"/><Actor Name=\"lab@door1\" Extras=\"door.xml\"/><Actor Name=\"NPC_Test\" Extras=\"other.xml\" Location=\"pt_x\"/><Actor Name=\"lost\" Extras=\"missing.xml\"/></Scene>"u8.ToArray()));
            TranspilerTests.Archive(folder, "Actors.vfs",
                ("npc.xml", "<Extras><Script>speaker.bin</Script><Properties><reference node=\"voice\"/></Properties></Extras>"u8.ToArray()),
                ("other.xml", "<Extras><Script>other.bin</Script></Extras>"u8.ToArray()),
                ("zone.xml", "<Extras><Script>mtrigger_actor.bin</Script><Properties><Name>NPC_Test</Name></Properties></Extras>"u8.ToArray()),
                ("door.xml", "<Extras><Script>door.bin</Script></Extras>"u8.ToArray()));
            using var scenes = VfsArchive.Open(Path.Combine(folder.FullName, "Scenes.vfs"));
            using var actors = VfsArchive.Open(Path.Combine(folder.FullName, "Actors.vfs"));
            SceneNpcs read = SceneNpcReader.Read(scenes, actors, "wrapper.isc");
            Check(read.Npcs is [{ Name: "NPC_Test", Extras: "npc.xml", Script: "speaker.bin", Point: "pt_test" }]);
            Check(read.Triggers is [{ Name: "area", Target: "NPC_Test" }]);
        }
        finally { folder.Delete(recursive: true); }
    }

    internal static void LateObject()
    {
        var lines = new List<string>();
        ObjectRoom room = ObjectTests.Room(lines);
        int doorHandle = room.Find("lab@door1")!.Handle;
        var item = new SceneObject("NPC_Test", "npc.xml", "speaker.bin", new Dictionary<string, int>(),
            new Dictionary<string, string>(), null, true);
        ObjectNatives npc = room.Add(item);
        Check(npc.Handle == room.Objects.Count + 1 && room.Get(npc.Handle) == npc && room.Get(doorHandle)!.Name == "lab@door1");
        Throws<InvalidOperationException>(() => room.Add(item));
        room.UseStrings(new Dictionary<int, string> { [7] = "seven" });
        object?[] created = [null];
        npc.Call("CreateDialog", created);
        npc.Method("SetNPCName", created[0], [7]);
        Check(room.Dialogue.NpcName == "seven");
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
