#if IMPORTED_SCENE
using Godot;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Vfs;
using OpenPathologic.Runtime;
using System.Text.Json;

namespace OpenPathologic.Godot;

internal static class DoorAuditCheck
{
    internal static void Run(string directory, RoomScriptServices services)
    {
        using var scenes = VfsArchive.Open(Path.Combine(directory, "Scenes.vfs"), useCp1251: true);
        using var actors = VfsArchive.Open(Path.Combine(directory, "Actors.vfs"), useCp1251: true);
        var world = services.World!;
        var bindings = services.Town ?? throw new UnsupportedFormatException("Missing outdoor door scripts.");
        ObjectRoom town = bindings.Room;
        // Use the actual imported handlers without moving the player or playing hundreds of sounds.
        var sounds = new List<SoundRequest>();
        town.SoundRequested = sounds.Add;
        int mapped = 0, loaded = 0, unlocked = 0;
        // The town's room also holds the bins, the urns and the water sources.
        ObjectNatives[] doors = [.. town.Objects.Where(item => item.Name.Contains('@'))];
        var groups = doors.GroupBy(item => world.GetSceneByName(item.Name.Split('@')[0]), StringComparer.OrdinalIgnoreCase);
        foreach (var group in groups)
        {
            string? scene = group.Key;
            int count = group.Count();
            foreach (ObjectNatives door in group)
            {
                bool open = door.GetProperty("locked") == 0 && door.GetProperty("dlocked") == 0;
                sounds.Clear();
                bindings.Scripts[door.Name].Use!(ObjectRoom.PlayerHandle);
                PlayerPlacement? request = town.TakeTeleport();
                if (open)
                {
                    unlocked++;
                    if (request == null || request.Scene != scene || sounds is not [{ Key: "door_open", IsShared: true }])
                        throw new InvalidOperationException("Open entrance did not request its scene and sound.");
                }
                else if (request != null || sounds is not [{ Key: "door_closed", IsShared: false }])
                    throw new InvalidOperationException("Locked entrance did not request just the locked sound.");
            }
            string status = "unmapped";
            if (scene != null)
            {
                mapped += count;
                var root = new Node3D();
                try
                {
                    var room = RoomBuilder.Build(root, directory, scene);
                    loaded += count;
                    status = "loaded";
                    var exits = SceneObjectReader.ReadDoors(scenes, actors, scene);
                    foreach (ObjectNatives door in group)
                    {
                        string suffix = door.Name.Split('@')[1];
                        if (WorldStart.FindLocator(room.Points, "pt_" + suffix) == null ||
                            !exits.Objects.Any(exit => exit.Name.EndsWith("@" + suffix, StringComparison.OrdinalIgnoreCase)))
                            status = "missing point or exit";
                    }
                }
                catch (Exception error) when (error is PathologicDataException or KeyNotFoundException or IOException)
                {
                    status = error.Message;
                }
                finally { root.Free(); }
            }
            GD.Print("door_audit=" + JsonSerializer.Serialize(new { scene, status, count, doors = group.Select(item => item.Name) }));
        }
        GD.Print($"door_count={doors.Length} mapped={mapped} loaded={loaded} unlocked={unlocked}");
    }
}
#endif
