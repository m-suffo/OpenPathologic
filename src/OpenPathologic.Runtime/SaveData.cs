using System.Globalization;
using System.Numerics;
using System.Text.Json.Serialization;
using OpenPathologic.Formats;

namespace OpenPathologic.Runtime;

// The data model of a save file: plain records that System.Text.Json reads and writes. Names are the JSON names.
internal sealed record SaveData(int Version, SaveHost WorldHost, SaveHost? SceneHost, SavePlayer Player, SaveInventory? Inventory,
    SaveWorld World, SaveDiary? Diary, SaveQuests? Quests, IReadOnlyList<SaveRoom> Rooms, SaveSpot? Location, SaveGear? Gear = null,
    IReadOnlyList<SaveEffect>? Effects = null);

internal sealed record SaveHost(long ElapsedTicks, double FractionalTicks, long Order, IReadOnlyList<SaveEvent> Events,
    IReadOnlyList<SaveMessage> Messages);

internal sealed record SaveEvent(int Id, long DueTicks, long Order);

internal sealed record SaveMessage(int FirstId, int SecondId, float Hours);

// FinderCharge: the plague detector (ENG-80). Absent from older saves, which keep the charge of a new game.
internal sealed record SavePlayer(double Health, double Immunity, double Hunger, double Tiredness, double Disease, double Reputation,
    int Money, int DiseaseSpeed, bool IsSleeping, int ScalpelDurability, int Kerosene, bool IsLanternOn,
    int? FinderCharge = null, bool IsFinderOn = false, double? LitSeconds = null, double? FinderSeconds = null);

/// <summary>What the player has equipped (ENG-43g). Absent from older saves, which load with the default weapon.</summary>
internal sealed record SaveGear(string? Weapon, IReadOnlyList<SaveWorn> Clothes, int Rounds = 0, int RifleRounds = 0, int ShotgunRounds = 0,
    IReadOnlyDictionary<string, int>? Condition = null);

internal sealed record SaveWorn(int Group, string Name);

/// <summary>An item effect still running in game time (ENG-43p): the item and the game time of its use, in clock ticks. Absent from
/// older saves and when nothing runs.</summary>
internal sealed record SaveEffect(string Item, long StartTicks);

internal sealed record SaveStack(string Name, int Count);

internal sealed record SaveContainer(string Scene, string Name, IReadOnlyList<SaveStack> Items);

// Ground: stacks the player left on the ground (ENG-43s, provisional). Absent from older saves.
internal sealed record SaveInventory(IReadOnlyList<SaveStack> Stacks, IReadOnlyList<SaveContainer> Containers, IReadOnlyList<int> Draws,
    IReadOnlyList<SaveGround>? Ground = null);

internal sealed record SaveGround(int Id, string Scene, SaveVector Position, string Name, int Count);

internal sealed record SaveNumber(string Name, int Value);

internal sealed record SavePair(int Key, int Value);

internal sealed record SaveMark(string Name, string Locator, int Kind, int TextId, float Hours);

internal sealed record SaveVariable(string Name, SaveValue Value);

internal sealed record SaveWorld(IReadOnlyList<SaveVariable> Variables, IReadOnlyList<SaveMark> Marks, IReadOnlyList<SaveNumber> DoorLocks,
    IReadOnlyList<SaveNumber> Doors, int NextHandle, IReadOnlyList<int> DiaryResults, string? PlayerScene, bool IsGameOver,
    IReadOnlyList<int> Draws, IReadOnlyList<SaveNpc>? Npcs = null, IReadOnlyDictionary<int, IReadOnlyList<RegionSpawn>>? Regions = null,
    int? Seed = null);

/// <summary>What an indoor character keeps between visits (ENG-71). Absent from older saves, which load as if nobody had been met.</summary>
internal sealed record SaveNpc(string Name, IReadOnlyList<SaveValue> Slots, IReadOnlyList<SaveStack> Stock);

internal sealed record SaveDiaryNode(int Handle, int Id, int Section, int TextId, int ParentId, int QuestId);

internal sealed record SaveDiary(IReadOnlyList<SaveDiaryNode> Nodes, IReadOnlyList<int> Entries, IReadOnlyList<SavePair> Handles, int? Root,
    bool HasUnmodelledIds, bool HasBachelorMission, bool ClearedDayOne, int? SelectedSection, int UpdateCount);

// Stock: the goods of a shopkeeper (ENG-74). Absent from older saves, where nobody had any.
internal sealed record SaveActor(int Handle, string Name, string Kind, string Scene, string? Extras, string? ScriptName, string? Point,
    SaveVector? Position, SaveVector? Direction, SaveVector? MovementTarget, bool IsRemoved, bool IsDead, bool IsAnimationRequested,
    float? Health, SaveVector LightScale, bool IsObjectEnabled, IReadOnlyList<SaveLocal> Locals,
    IReadOnlyList<SaveStack>? Stock = null);

internal sealed record SaveLocal(string Name, IReadOnlyList<SaveValue> Values);

internal sealed record SaveTimer(int ActorHandle, int Id, double Period, double Due, int? Group);

internal sealed record SaveQuests(double Now, IReadOnlyList<SaveActor> Actors, IReadOnlyList<SaveTimer> Timers, int? PlayerNoAccess,
    float SepiaFirst, float SepiaSecond, IReadOnlyList<int> Draws);

internal sealed record SaveObject(string Name, int OpenSide, bool IsVisible, IReadOnlyList<SaveNumber> Properties);

internal sealed record SaveRoom(string Scene, IReadOnlyList<SaveObject> Objects);

internal sealed record SaveSpot(string Scene, SaveVector Position, float Yaw, float Pitch);

internal sealed record SaveVector(float X, float Y, float Z)
{
    internal static SaveVector? Of(Vector3? value) => value is { } v ? new SaveVector(v.X, v.Y, v.Z) : null;

    internal Vector3 ToVector() => new(X, Y, Z);
}

/// <summary>A script value as text with its type, for the variable kinds the day-one scripts store. A vector is a <c>list</c> with its
/// kind as text and its elements in <paramref name="Items"/>; an <c>item</c> has its name as text and its catalog ID there (ENG-77).</summary>
internal sealed record SaveValue(string Type, string? Text,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<SaveValue>? Items = null)
{
    internal static readonly SaveValue Null = new("null", null);

    /// <summary>The value as text, or null for a kind that is not a plain script value.</summary>
    internal static SaveValue? TryEncode(object? value) => value switch
    {
        null or int or float or double or bool or string or Vector3 => Encode(value, "value"),
        WorldVector list => new("list", list.Kind, [.. Enumerable.Range(0, list.Count).Select(i => TryEncode(list.Get(i)) ?? Null)]),
        InventoryItem { Name: { } name, Properties.Count: 0 } item => new("item", name, item.Id is { } id ? [Encode(id, "value")] : null),
        _ => null
    };

    internal static SaveValue Encode(object? value, string what) => value switch
    {
        null => Null,
        int i => new("int", i.ToString(CultureInfo.InvariantCulture)),
        float f => new("float", f.ToString("R", CultureInfo.InvariantCulture)),
        double d => new("double", d.ToString("R", CultureInfo.InvariantCulture)),
        bool b => new("bool", b ? "true" : "false"),
        string s => new("string", s),
        Vector3 v => new("vector", string.Create(CultureInfo.InvariantCulture, $"{v.X:R} {v.Y:R} {v.Z:R}")),
        _ => throw new UnsupportedFormatException($"Cannot save the {what}: {value.GetType().Name} values are not supported.")
    };

    internal object? Decode()
    {
        try
        {
            return Type switch
            {
                "null" => null,
                "int" => int.Parse(Text!, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture),
                "float" => float.Parse(Text!, NumberStyles.Float, CultureInfo.InvariantCulture),
                "double" => double.Parse(Text!, NumberStyles.Float, CultureInfo.InvariantCulture),
                "bool" => Text == "true" ? true : Text == "false" ? false : throw new FormatException(),
                "string" => Text ?? throw new FormatException(),
                "vector" => ParseVector(Text!),
                "list" => ReadList(),
                "item" => new InventoryItem { Name = Text ?? throw new FormatException(), Id = Items is [var id, ..] ? id.Decode() as int? : null },
                _ => throw new FormatException()
            };
        }
        catch (Exception error) when (error is FormatException or OverflowException or NullReferenceException)
        {
            throw new MalformedDataException("The save holds an unreadable value.", innerException: error);
        }
    }

    private WorldVector ReadList()
    {
        var list = new WorldVector(Text ?? throw new FormatException());
        foreach (SaveValue item in Items ?? throw new FormatException()) list.Add(item.Decode());
        return list;
    }

    private static Vector3 ParseVector(string text)
    {
        string[] parts = text.Split(' ');
        if (parts.Length != 3) throw new FormatException();
        return new Vector3(float.Parse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture),
            float.Parse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture),
            float.Parse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture));
    }
}
