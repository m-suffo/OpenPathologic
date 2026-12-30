using System.Globalization;
using System.Numerics;
using System.Text.Json;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Formats.Strings;
using OpenPathologic.Formats.Vfs;

namespace OpenPathologic.Runtime.Tests;

// ENG-33 D1-H1: runs the world start with the outdoor quest scripts bound, then optional text commands, and prints the
// actors added, their points, Extras and scripts, the variables, the armed time events and the unmodelled natives.
internal static class QuestRun
{
    internal static int Run(string dataDirectory, IReadOnlyList<string> commands, bool trace)
    {
#if IMPORTED_SCENE
        WorldScript script = Generated.ImportedScene.World
            ?? throw new InvalidOperationException("The local import has no world entry.");
        using var worlds = VfsArchive.Open(Path.Combine(dataDirectory, "World.vfs"), useCp1251: true);
        using var scenes = VfsArchive.Open(Path.Combine(dataDirectory, "Scenes.vfs"), useCp1251: true);
        using var actors = VfsArchive.Open(Path.Combine(dataDirectory, "Actors.vfs"), useCp1251: true);
        using var strings = VfsArchive.Open(Path.Combine(dataDirectory, "Strings.vfs"), useCp1251: true);
        WorldDefinition world = WorldReader.Read(worlds, scenes, script.Path);
        var reader = new SceneReader(scenes, actors);
        GameClock clock = GameClock.NewGame();
        void Sink(string text)
        {
            if (trace) Console.WriteLine("trace " + JsonSerializer.Serialize(text));
        }
        var host = new ScriptHost(clock, Sink, MainStringsReader.Read(strings));
        var services = new WorldStart(world, scene => reader.Read(scene).Points, host.Trace);
        var quests = new QuestWorld(services, host, Generated.ImportedScene.Quests,
            extras => SceneObjectReader.ReadCharacter(actors, "x", extras).Script,
            () => reader.Read("city_danko.osc").Points, host.Trace);
        services.Quests = quests;
        host.Start(script.Create(host, services));
        Console.WriteLine($"start day={clock.Day} {clock.TimeOfDay:HH:mm} actors={quests.Actors.Count}");
        Print(quests, 0);
        foreach (string command in commands)
        {
            int split = command.IndexOf('=', StringComparison.Ordinal);
            if (split <= 0) throw new ArgumentException("Expected --send <actor>=<text>.");
            int before = quests.Actors.Count;
            Console.WriteLine($"send {command}");
            try
            {
                quests.Send(command[..split], command[(split + 1)..]);
            }
            catch (OpenPathologic.Formats.UnsupportedFormatException error)
            {
                // The path needs a native without evidence: report it and keep the actors added so far.
                Console.WriteLine("stopped " + JsonSerializer.Serialize(error.Message));
            }
            Print(quests, before);
        }
        foreach (var variable in services.Variables.Where(pair => pair.Key.StartsWith("d1q01", StringComparison.Ordinal)))
            Console.WriteLine($"variable {variable.Key}={variable.Value}");
        Console.WriteLine($"variables total={services.Variables.Count} time_events_armed={host.PendingEventCount}");
        foreach (var missing in quests.MissingScripts.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
            Console.WriteLine($"missing_script {missing.Key} actors={missing.Value}");
        foreach (var unknown in quests.UnknownNatives)
            Console.WriteLine($"unknown_native {unknown.Key} count={unknown.Value}");
        return quests.Find("quest_d1_01") is { IsScripted: true } && quests.Actors.Any(actor => actor.Name == "d1q01_trigger") ? 0 : 1;

        void Print(QuestWorld all, int from)
        {
            for (int i = from; i < all.Actors.Count; i++)
            {
                QuestActor actor = all.Actors[i];
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"actor handle={actor.Handle} kind={actor.Kind} name={actor.Name} scene={actor.Scene} point={actor.Point ?? "none"} " +
                    $"position={Show(actor.Position)} direction={Show(actor.Direction)} extras={actor.Extras ?? "none"} " +
                    $"script={actor.ScriptName ?? "none"} bound={actor.IsScripted} removed={actor.IsRemoved}"));
                Console.WriteLine("  definition " + Definition(actor.Name));
            }
        }

        // What Actors.vfs stores under the actor's own name: the record type and its placement fields.
        string Definition(string name)
        {
            try
            {
                VfsEntry entry = actors.GetEntry(name);
                byte[] bytes = new byte[entry.Size];
                actors.ReadPrefix(entry.Path, bytes);
                if (bytes.Length >= 4 && BitConverter.ToUInt32(bytes) == 11)
                {
                    TriggerArea area = TriggerArea.Parse(bytes);
                    return FormattableString.Invariant($"type=11 area center={Show(area.Center)} radius={area.Radius:R} planes={area.Planes.Count}");
                }
                SceneActor actor = SceneActorParser.Parse(bytes);
                return FormattableString.Invariant(
                    $"type={actor.RecordType} geometry={actor.GeometryName ?? "none"} lights={actor.LightPositions.Count} first_sample={Show(actor.FirstSamplePosition)}");
            }
            catch (KeyNotFoundException)
            {
                return "none";
            }
            catch (OpenPathologic.Formats.PathologicDataException error)
            {
                return "unreadable " + error.Message;
            }
        }

        static string Show(Vector3? value) => value is { } v ? FormattableString.Invariant($"({v.X:R},{v.Y:R},{v.Z:R})") : "none";
#else
        _ = dataDirectory;
        _ = commands;
        _ = trace;
        throw new InvalidOperationException("Import the quest scripts into output/generated-scripts first.");
#endif
    }
}
