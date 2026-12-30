using OpenPathologic.Formats.Scenes;
using OpenPathologic.Formats.Strings;
using OpenPathologic.Formats.Vfs;
using System.Globalization;
using System.Text.Json;

namespace OpenPathologic.Runtime.Tests;

internal static class DialogueRun
{
    internal static int Run(string directory, string[] options)
    {
#if IMPORTED_SCENE
        string[] choices = options switch
        {
            [] => [],
            ["--replies", var sequence] => sequence.Split(','),
            _ => ["invalid"]
        };
        if (choices.Any(value => !int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out _)))
        {
            Console.Error.WriteLine("Expected --replies with comma-separated zero-based indices.");
            return 2;
        }
        WorldScript script = Generated.ImportedScene.World ?? throw new InvalidOperationException("Import world start first.");
        using var worlds = VfsArchive.Open(Path.Combine(directory, "World.vfs"), useCp1251: true);
        using var scenes = VfsArchive.Open(Path.Combine(directory, "Scenes.vfs"), useCp1251: true);
        using var actors = VfsArchive.Open(Path.Combine(directory, "Actors.vfs"), useCp1251: true);
        using var strings = VfsArchive.Open(Path.Combine(directory, "Strings.vfs"), useCp1251: true);
        var texts = MainStringsReader.Read(strings);
        var reader = new SceneReader(scenes, actors);
        var diary = new List<string>();
        bool started = false;
        void Trace(string text)
        {
            if (!started) return;
            if (text.StartsWith("Diary", StringComparison.Ordinal) || text.StartsWith("CreateDiaryEntry", StringComparison.Ordinal))
                diary.Add(text);
            Console.WriteLine("trace " + JsonSerializer.Serialize(text));
        }
        var host = new ScriptHost(GameClock.NewGame(), Trace, texts);
        var world = new WorldStart(WorldReader.Read(worlds, scenes, script.Path), key => reader.Read(key).Points, Trace);
        host.Run(script.Create(host, world));
        string scene = world.Placement!.Scene;
        SceneObjects objects = SceneObjectReader.Read(scenes, actors, scene);
        SceneObject npc = SceneObjectReader.ReadCharacter(actors, "NPC_Eva", "NPC_Danko_Eva.xml");
        var room = new ObjectRoom(scene, objects with { Objects = [.. objects.Objects, npc] },
            reader.Read(scene).Points, Trace, world, texts);
        foreach (string door in ObjectRoom.NewGameLockedDoors)
            room.Find(door)?.SetProperty("locked", 1);
        var variables = world.Variables.ToDictionary();
        var marks = world.Marks.ToDictionary();
        started = true;
        ObjectScript actor = Generated.ImportedScene.Objects[npc.Script!](host, room.Find(npc.Name)!);
        actor.Entry();
        actor.Use!(ObjectRoom.PlayerHandle);
        Dialogue dialogue = room.Dialogue;
        Console.WriteLine("speaker " + JsonSerializer.Serialize(dialogue.NpcName));
        int turn = 0;
        while (dialogue.IsOpen && turn < 100)
        {
            Console.WriteLine($"NPC {dialogue.MessageId} {dialogue.Emotion} {JsonSerializer.Serialize(dialogue.Message)}");
            for (int i = 0; i < dialogue.Replies.Count; i++)
                Console.WriteLine($"[{i}] {JsonSerializer.Serialize(dialogue.Replies[i])}");
            int index = turn < choices.Length ? int.Parse(choices[turn], CultureInfo.InvariantCulture) : 0;
            if (index >= dialogue.Replies.Count)
            {
                Console.Error.WriteLine($"Reply {index} unavailable on turn {turn}.");
                return 2;
            }
            dialogue.Choose(index);
            turn++;
        }
        if (turn < choices.Length)
        {
            Console.Error.WriteLine("Unused reply indices.");
            return 2;
        }
        Console.WriteLine("variables " + JsonSerializer.Serialize(world.Variables.Where(p => !Equals(variables.GetValueOrDefault(p.Key), p.Value))));
        Console.WriteLine("marks " + JsonSerializer.Serialize(world.Marks.Values.Where(m => marks.GetValueOrDefault(m.Name) != m)));
        Console.WriteLine("diary " + JsonSerializer.Serialize(diary));
        int locked = room.Find("icot_eva@door1")!.GetProperty("locked");
        Console.WriteLine($"turns={turn} locked={locked}");
        return turn > 0 && dialogue.HasEnded && !dialogue.IsOpen && locked == 0 ? 0 : 1;
#else
        throw new InvalidOperationException("Import the world and NPC dialogue into output/generated-scripts first.");
#endif
    }
}
