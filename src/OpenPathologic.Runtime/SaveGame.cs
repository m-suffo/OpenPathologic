using System.Numerics;
using System.Text.Json;
using OpenPathologic.Formats;

namespace OpenPathologic.Runtime;

/// <summary>Where the player stands in a save: the scene key, the feet in the adapter's metres, and the view angles in radians.</summary>
/// <param name="Scene">Scene key, <see cref="WorldStart.OutdoorScene"/> for the town.</param>
/// <param name="Position">Feet position in metres.</param>
/// <param name="Yaw">Body rotation about the vertical axis.</param>
/// <param name="Pitch">Camera rotation about the horizontal axis.</param>
public sealed record SaveLocation(string Scene, Vector3 Position, float Yaw, float Pitch);

/// <summary>The live objects a save reads and a load fills. All are borrowed. <paramref name="Rooms"/> are the rooms that stay
/// alive across scene changes (the start house and the town entrances); interiors are rebuilt on each visit and are not saved.</summary>
/// <param name="WorldHost">Script host of the world, which owns the quests' clock.</param>
/// <param name="SceneHost">Script host of the scene the game started in, or null.</param>
/// <param name="World">World services, with the inventory and the quests attached to it.</param>
/// <param name="Player">Stats and money.</param>
/// <param name="Gear">Lantern and kerosene.</param>
/// <param name="Rooms">Persistent rooms with scripted objects.</param>
/// <param name="Items">The item scripts running in game time (tinctures, vaccines), or null when the game has none.</param>
/// <param name="ItemScripts">Finds the compiled use script of an item by name, so a load can start a saved effect again; null
/// means the game cannot resume any.</param>
public sealed record SaveParts(ScriptHost WorldHost, ScriptHost? SceneHost, WorldStart World, PlayerState Player, PlayerGear Gear,
    IReadOnlyList<ObjectRoom> Rooms, ItemUse? Items = null, Func<string, Func<ScriptHost, ItemUse, ObjectScript>?>? ItemScripts = null);

/// <summary>One save of the running game: our own JSON format (not the original game's), version <see cref="CurrentVersion"/>.
/// It holds what the game keeps as data: both clocks and their armed events, the player's stats, items and containers, the world's
/// variables, map marks, door locks and handles, the diary, every outdoor actor with its place and flags, the actors' timers,
/// the state of the persistent rooms' objects, the random sources and the player's place.
/// <para>It cannot hold what compiled scripts keep in local variables or where a suspended script routine stands. A load runs
/// each live actor's script from its entry on the saved data, so a save is taken only at a safe point (no conversation,
/// camera sequence or fight; see <see cref="UnsafeReason"/>). The one exception is an item effect that waits for game hours
/// (tincture, vaccine): it is saved as its item and start time, and the load runs the script again to the saved moment. Not thread-safe.</para></summary>
public sealed class SaveGame
{
    /// <summary>Format version written and accepted.</summary>
    public const int CurrentVersion = 1;
    private const long MaxBytes = 16 * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true
    };

    private readonly SaveData _data;

    private SaveGame(SaveData data) => _data = data;

    /// <summary>The player's place, or null when the save has none.</summary>
    public SaveLocation? Location => _data.Location is { } spot
        ? new SaveLocation(spot.Scene, spot.Position.ToVector(), spot.Yaw, spot.Pitch) : null;

    /// <summary>Game time on the world's clock when the save was made.</summary>
    public TimeSpan Elapsed => TimeSpan.FromTicks(_data.WorldHost.ElapsedTicks);

    /// <summary>What the game draws its chances from; zero in the saves that had none of their own.</summary>
    public int Seed => _data.World.Seed ?? 0;

    /// <summary>Whose game it is: the <c>branch</c> its world script set.</summary>
    public Protagonist Hero => Protagonist.OfBranch(_data.World.Variables.FirstOrDefault(variable => variable.Name == "branch")?.Value.Decode());

    /// <summary>Why the game cannot be saved now, or null at a safe point.</summary>
    public static string? UnsafeReason(SaveParts parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        if (parts.Player.IsSleeping) return "the player is asleep";
        if (parts.World.Quests?.UnsafeToSave is { } quests) return quests;
        return parts.Rooms.Select(room => room.UnsafeToSave).FirstOrDefault(reason => reason != null);
    }

    /// <summary>Reads the state of <paramref name="parts"/>. Throws <see cref="InvalidOperationException"/> away from a safe point
    /// and <see cref="UnsupportedFormatException"/> for a script value that cannot be written.</summary>
    public static SaveGame Capture(SaveParts parts, SaveLocation? location)
    {
        ArgumentNullException.ThrowIfNull(parts);
        if (UnsafeReason(parts) is { } reason) throw new InvalidOperationException($"Cannot save while {reason}.");
        PlayerState player = parts.Player;
        return new SaveGame(new SaveData(CurrentVersion, parts.WorldHost.Capture(), parts.SceneHost?.Capture(),
            new SavePlayer(player.Health, player.Immunity, player.Hunger, player.Tiredness, player.Disease, player.Reputation, player.Money,
                player.DiseaseSpeed, player.IsSleeping, player.ScalpelDurability, parts.Gear.Kerosene, parts.Gear.IsLanternOn,
                parts.Gear.Finder.Charge, parts.Gear.Finder.IsOn, parts.Gear.LitSeconds, parts.Gear.Finder.Seconds),
            parts.World.Inventory?.Capture(), parts.World.Capture(), parts.World.Quests?.Diary.Capture(), parts.World.Quests?.Capture(),
            [.. parts.Rooms.Select(room => room.Capture())],
            location is null ? null : new SaveSpot(location.Scene, SaveVector.Of(location.Position)!, location.Yaw, location.Pitch),
            parts.Gear.CaptureEquipment(), parts.Items?.Capture() is { Count: > 0 } effects ? effects : null));
    }

    /// <summary>Puts the saved state into <paramref name="parts"/>, which must belong to a game that has just run its start
    /// (the same world import as the one saved). The player's place is not moved: the adapter reads <see cref="Location"/>.</summary>
    public void Restore(SaveParts parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        SaveData data = _data;
        if ((data.Quests == null) != (parts.World.Quests == null) || (data.Inventory == null) != (parts.World.Inventory == null) ||
            (data.SceneHost == null) != (parts.SceneHost == null))
            throw new MalformedDataException("The save was made with different game parts.");
        // Quest scripts read variables, items and time while their entries run again, so the data goes in first and again at the end.
        RestoreData(parts, data);
        if (data.Quests != null) parts.World.Quests!.Restore(data.Quests);
        RestoreData(parts, data);
        // Last, over the restored player: the effects replay their scripts and give the player back as they found it.
        if (data.Effects is { Count: > 0 } && (parts.Items == null || parts.ItemScripts == null))
            throw new MalformedDataException("The save runs item effects that this game cannot resume.");
        parts.Items?.Restore(data.Effects ?? [], parts.WorldHost, parts.ItemScripts ?? (_ => null));
    }

    private static void RestoreData(SaveParts parts, SaveData data)
    {
        parts.WorldHost.Restore(data.WorldHost);
        if (data.SceneHost != null) parts.SceneHost!.Restore(data.SceneHost);
        PlayerState player = parts.Player;
        SavePlayer saved = data.Player;
        player.Health = saved.Health;
        player.Immunity = saved.Immunity;
        player.Hunger = saved.Hunger;
        player.Tiredness = saved.Tiredness;
        player.Disease = saved.Disease;
        player.Reputation = saved.Reputation;
        player.Money = saved.Money;
        player.DiseaseSpeed = saved.DiseaseSpeed;
        player.IsSleeping = saved.IsSleeping;
        player.ScalpelDurability = saved.ScalpelDurability;
        if (saved.FinderCharge is { } charge) parts.Gear.Finder.Restore(charge, saved.IsFinderOn, saved.FinderSeconds ?? 0);
        else if (saved.FinderSeconds.GetValueOrDefault() != 0) throw new MalformedDataException("Detector interval without charge.");
        parts.World.Restore(data.World);
        if (data.Inventory != null) parts.World.Inventory!.Restore(data.Inventory);
        parts.Gear.Restore(saved.Kerosene, saved.IsLanternOn, saved.LitSeconds ?? 0);
        if (parts.World.Inventory != null) parts.Gear.RestoreEquipment(parts.World.Inventory, data.Gear);
        if (data.Diary != null) parts.World.Quests!.Diary.Restore(data.Diary);
        foreach (SaveRoom room in data.Rooms)
        {
            ObjectRoom target = parts.Rooms.FirstOrDefault(candidate => candidate.Scene.Equals(room.Scene, StringComparison.OrdinalIgnoreCase))
                ?? throw new MalformedDataException("The save names a room that is not running.");
            target.Restore(room);
        }
    }

    /// <summary>The save as indented JSON.</summary>
    public string ToJson() => JsonSerializer.Serialize(_data, Json);

    /// <summary>Reads a save from JSON. Throws <see cref="MalformedDataException"/> for text that is not a save and
    /// <see cref="UnsupportedFormatException"/> for another version.</summary>
    public static SaveGame FromJson(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        SaveData? data;
        try { data = JsonSerializer.Deserialize<SaveData>(json, Json); }
        catch (JsonException error) { throw new MalformedDataException("The save is not valid.", innerException: error); }
        if (data == null) throw new MalformedDataException("The save is empty.");
        if (data.Version != CurrentVersion) throw new UnsupportedFormatException($"Save version {data.Version} is not supported.");
        return new SaveGame(data);
    }

    /// <summary>Writes the save to <paramref name="path"/> through a temporary file, so a failed write keeps the old save.</summary>
    public void WriteTo(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        string temporary = path + ".tmp";
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(temporary, ToJson());
        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>Reads a save file of at most 16 MiB.</summary>
    public static SaveGame ReadFrom(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (new FileInfo(path).Length > MaxBytes) throw new MalformedDataException("The save file is too large.");
        return FromJson(File.ReadAllText(path));
    }
}
