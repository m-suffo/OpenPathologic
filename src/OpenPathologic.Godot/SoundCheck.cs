using Godot;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Sounds;
using System.Text.Json;

namespace OpenPathologic.Godot;

/// <summary>Headless check: resolves and decodes every sound key the day-1 room scripts request.</summary>
public sealed partial class SoundCheck : Node
{
    // (Extras table, key). The table is the one of the actor that owns the script: the same key maps to
    // different files in other actors' tables.
    private static readonly (string Table, string Key)[] Day1Keys =
    [
        ("indoor_door_id.xml", "door_closed"),
        ("indoor_door_id.xml", "door_open"),
        ("sdoor_id.xml", "door_closed"),
    ];

    public override void _Ready()
    {
        try
        {
            string[] args = OS.GetCmdlineUserArgs();
            if (args is not ["sound-check", _]) throw new ArgumentException("Use sound-check <data>.");
            using SoundBank bank = SoundBank.Open(args[1]);
            foreach ((string table, string key) in Day1Keys)
            {
                SoundMatch match = bank.Resolve(key, table)
                    ?? throw new KeyNotFoundException($"Sound key not found: {table}:{key}.");
                AudioStreamOggVorbis stream = bank.Load(key, table);
                double length = stream.GetLength();
                if (length <= 0) throw new InvalidDataException($"Empty stream for {match.Path}.");
                GD.Print($"{table}:{key} file={match.Path} bytes={match.Size} seconds={length:F3} mono={stream.IsMonophonic()}");
            }
            // A voice in the actor's own references, and the player's steps in the shared table.
            using var actors = Formats.Vfs.VfsArchive.Open(Path.Combine(args[1], "Actors.vfs"), useCp1251: true);
            string? roar = Runtime.QuestNatives.CitizenSound(actors, "bull.xml", "idle1");
            if (roar == null || !bank.HasFile(roar) || bank.Resolve("step_wood1", FootSteps.PlayerTable) == null ||
                bank.Resolve("step_stone1", FootSteps.PeopleTable) == null || bank.Resolve("kolokol", SoundCatalog.WorldTablePath) == null)
                throw new InvalidDataException("Missing roar, steps or bell.");
            GD.Print($"roar={roar} steps=ok bell=ok");
            GetTree().Quit();
        }
        catch (Exception exception)
        {
            string message = exception.Message;
            if (exception is PathologicDataException error)
            {
                if (error.ResourcePath != null) message += $" path={error.ResourcePath}";
                if (error.Offset.HasValue) message += $" offset={error.Offset}";
            }
            GD.PrintErr(JsonSerializer.Serialize(message));
            GetTree().Quit(exception switch
            {
                ArgumentException => 2,
                MalformedDataException => 3,
                UnsupportedFormatException => 4,
                KeyNotFoundException or FileNotFoundException or DirectoryNotFoundException => 5,
                IOException or UnauthorizedAccessException => 6,
                _ => 1
            });
        }
    }
}
