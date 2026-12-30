using System.Text.Json;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Formats.Vfs;

namespace OpenPathologic.Runtime.Tests;

// ENG-33 D1-D: runs handler 0 of every scripted object in Eva's house from the local import and prints the requests.
internal static class ObjectRun
{
    private const string Scene = "cot_eva_danko.isc";
    private const string ExitDoor = "icot_eva@door1";

    internal static int Run(string dataDirectory)
    {
#if IMPORTED_SCENE
        using var scenes = VfsArchive.Open(Path.Combine(dataDirectory, "Scenes.vfs"), useCp1251: true);
        using var actors = VfsArchive.Open(Path.Combine(dataDirectory, "Actors.vfs"), useCp1251: true);
        SceneObjects objects = SceneObjectReader.Read(scenes, actors, Scene);
        var host = new ScriptHost(GameClock.NewGame(), text => Console.WriteLine("trace " + JsonSerializer.Serialize(text)));
        var room = new ObjectRoom(Scene, objects, new SceneReader(scenes, actors).Read(Scene).Points, host.Trace);
        foreach (string door in ObjectRoom.NewGameLockedDoors)
            room.Find(door)?.SetProperty("locked", 1);
        var scripts = new Dictionary<string, ObjectScript>(StringComparer.OrdinalIgnoreCase);
        foreach (ObjectNatives item in room.Objects)
        {
            Console.WriteLine($"object {item.Name} extras={item.Definition.Extras} script={item.Definition.Script} " +
                $"usable={item.Definition.IsUsable} capacity={item.Definition.ContainerCapacity?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none"}");
            if (item.Definition.Script is not { } name ||
                !Generated.ImportedScene.Objects.TryGetValue(name, out Func<ScriptHost, ObjectNatives, ObjectScript>? create))
            {
                Console.WriteLine($"object {item.Name} not imported");
                continue;
            }
            ObjectScript script = create(host, item);
            script.Entry();
            scripts.Add(item.Name, script);
        }
        foreach (ObjectNatives item in room.Objects)
            Use(item.Name);
        // The inner door again, from the other side: it closes, then reopens away from the new side.
        if (room.Objects.FirstOrDefault(item => item.Name == "icot_eva_door") is { } inner)
        {
            Use(inner.Name);
            Use(inner.Name);
            inner.IsActorClassified = !inner.IsActorClassified;
            Use(inner.Name);
        }
        // What Eva's dialogue (replies 4900, 4915) and quest_d1_01 cleanup do: FindActor(exit).SetProperty("locked", false).
        Console.WriteLine("release " + ExitDoor);
        room.Find(ExitDoor)?.SetProperty("locked", 0);
        Use(ExitDoor);
        ProveOutdoorDoor();
        return 0;

        // ENG-33 D1-G: the opcode 88 branch of indoor_door.bin. With a door named "<scene>@door1" in the same room
        // that has an "lp" property, the script probes HasProperty, reads lp, unlocks that door and teleports.
        void ProveOutdoorDoor()
        {
            var props = new Dictionary<string, int> { ["lp"] = 1, ["locked"] = 1 };
            SceneObject partner = new("cot_eva@door1", "synthetic", null, props, new Dictionary<string, string>(), null, false);
            SceneObject exit = objects.Objects.Single(item => item.Name == ExitDoor);
            var second = new ObjectRoom(Scene, new SceneObjects(objects.SceneName, [exit, partner]),
                new SceneReader(scenes, actors).Read(Scene).Points, host.Trace,
                loadOutdoorPoints: () => new SceneReader(scenes, actors).Read("city_danko.osc").Points);
            ObjectNatives door = second.Find(ExitDoor)!;
            Generated.ImportedScene.Objects["indoor_door.bin"](host, door).Use!(ObjectRoom.PlayerHandle);
            Console.WriteLine($"partner locked={second.Find("cot_eva@door1")!.GetProperty("locked")} teleport={second.TakeTeleport()}");
            if (!second.Requests.Any(line => line.Contains("HasMethod HasProperty/2 value=True", StringComparison.Ordinal)) ||
                second.Find("cot_eva@door1")!.GetProperty("locked") != 0)
                throw new InvalidOperationException("The opcode 88 branch did not unlock the outdoor door.");
        }

        void Use(string name)
        {
            if (!scripts.TryGetValue(name, out ObjectScript? script) || script.Use == null) return;
            int before = room.Requests.Count;
            Console.WriteLine($"use {name}");
            script.Use(ObjectRoom.PlayerHandle);
            ObjectNatives item = room.Find(name)!;
            Console.WriteLine($"used {name} requests={room.Requests.Count - before} open_side={item.OpenSide} locked={item.GetProperty("locked")}");
        }
#else
        _ = dataDirectory;
        throw new InvalidOperationException("Import room object scripts into output/generated-scripts first.");
#endif
    }
}
