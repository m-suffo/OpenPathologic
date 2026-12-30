using System.Globalization;
using System.Text.Json;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Formats.Strings;
using OpenPathologic.Formats.Vfs;

namespace OpenPathologic.Runtime.Tests;

// The local world import supports an entry trace or a day of timed events.
internal static class WorldRun
{
    internal static int Run(string dataDirectory, int seed, bool advance, bool trace)
    {
#if IMPORTED_SCENE
        WorldScript script = Generated.ImportedScene.World
            ?? throw new InvalidOperationException("The local import has no world entry.");
        using var worlds = VfsArchive.Open(Path.Combine(dataDirectory, "World.vfs"), useCp1251: true);
        using var scenes = VfsArchive.Open(Path.Combine(dataDirectory, "Scenes.vfs"), useCp1251: true);
        using var actors = VfsArchive.Open(Path.Combine(dataDirectory, "Actors.vfs"), useCp1251: true);
        WorldDefinition world = WorldReader.Read(worlds, scenes, script.Path);
        if (!world.Script.Equals(script.Name, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("World script differs from the local import.");
        var reader = new SceneReader(scenes, actors);
        using var strings = VfsArchive.Open(Path.Combine(dataDirectory, "Strings.vfs"), useCp1251: true);
        int traceCount = 0;
        // New-game start (Classic HD observation). R8954 skips city hours already past.
        GameClock clock = GameClock.NewGame();
        int? eventId = null;
        int dispatchCount = 0;
        var host = new ScriptHost(clock, text =>
        {
            traceCount++;
            if (!trace && (eventId == null || !IsVisible(text))) return;
            string escaped = JsonSerializer.Serialize(text);
            if (eventId == null) Console.WriteLine("trace " + escaped);
            else Console.WriteLine(FormattableString.Invariant($"day={clock.Day} {clock.TimeOfDay:HH:mm:ss} handler=9 id={eventId} {escaped}"));
        }, MainStringsReader.Read(strings));
        var services = new WorldStart(world, scene => reader.Read(scene).Points, host.Trace, seed);
        host.Trace(string.Create(CultureInfo.InvariantCulture, $"{world.Script} seed={seed}"));
        SceneScript compiled = script.Create(host, services);
        host.Start(compiled with
        {
            OnGameTime = compiled.OnGameTime == null ? null : (id, time) =>
            {
                eventId = id;
                dispatchCount++;
                bool wasGameOver = services.IsGameOver;
                compiled.OnGameTime(id, time);
                if (!wasGameOver && services.IsGameOver)
                    Console.WriteLine("diagnostic continuation after GameOver");
            }
        });
        if (trace) Summarize(host, services, traceCount);
        if (services.Placement == null || services.IsGameOver) return 1;
        if (advance)
        {
            // With no quest progress the script requests GameOver before midnight. Keep tracing the remaining callbacks.
            host.Advance(TimeSpan.FromHours(24.5) - clock.Elapsed);
            Console.WriteLine(FormattableString.Invariant(
                $"summary day={clock.Day} {clock.TimeOfDay:HH:mm} dispatched={dispatchCount} pending={host.PendingEventCount} messages={host.Messages.Count} marks={services.Marks.Count} game_over={services.IsGameOver}"));
        }
        return 0;
#else
        _ = dataDirectory;
        _ = seed;
        throw new InvalidOperationException("Import a world entry into output/generated-scripts first.");
#endif
    }

    // The compact view keeps the native records in execution order. --trace includes every lookup and diagnostic.
    private static bool IsVisible(string text) =>
        text.StartsWith("AddMessage ", StringComparison.Ordinal) ||
        text.StartsWith("AddMark ", StringComparison.Ordinal) ||
        text.StartsWith("RemoveMark ", StringComparison.Ordinal) ||
        text.StartsWith("Door ", StringComparison.Ordinal) ||
        text.StartsWith("GameOver ", StringComparison.Ordinal) ||
        text.StartsWith("SetVariable ", StringComparison.Ordinal) ||
        text.EndsWith("cleanup", StringComparison.Ordinal);

    private static void Summarize(ScriptHost host, WorldStart services, int traceCount)
    {
        IReadOnlyList<(int Id, TimeSpan Due)> events = host.PendingEvents;
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"summary trace_lines={traceCount} events_armed={events.Count} clock_day={host.Clock.Day} clock_time={host.Clock.TimeOfDay:HH\\:mm}"));
        foreach (var group in events.GroupBy(e => Family(e.Id)).OrderBy(g => g.Key, StringComparer.Ordinal))
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"summary events family={group.Key} count={group.Count()} first={group.Min(e => e.Due.TotalHours):R}h last={group.Max(e => e.Due.TotalHours):R}h"));
        foreach ((int id, TimeSpan due) in events)
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"event {id} {due.TotalHours:R}"));
        Console.WriteLine("summary placement=" + JsonSerializer.Serialize(services.Placement?.ToString()));
        foreach (var variable in services.Variables)
            Console.WriteLine("summary variable " + JsonSerializer.Serialize($"{variable.Key}={variable.Value}"));
        Console.WriteLine($"summary game_over={services.IsGameOver} seed={services.Seed}");
    }

    // Grouping only for the summary; ids carry no further meaning here.
    private static string Family(int id) => id switch
    {
        >= 16384 and < 32768 => "16384+k",
        >= 32768 and < 40000 => "32768+k",
        >= 40000 and < 45000 => "40000-44999",
        _ => "constant"
    };
}
