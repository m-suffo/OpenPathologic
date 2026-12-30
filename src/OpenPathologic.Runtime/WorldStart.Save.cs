using System.Globalization;
using System.Numerics;
using OpenPathologic.Formats;

namespace OpenPathologic.Runtime;

public sealed partial class WorldStart
{
    private readonly SortedDictionary<string, NpcMemory> _npcs = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What the indoor character <paramref name="name"/> keeps between visits.</summary>
    internal NpcMemory MemoryOf(string name, int slots)
    {
        if (!_npcs.TryGetValue(name, out NpcMemory? memory)) _npcs[name] = memory = new NpcMemory(slots);
        return memory.Slots.Length == slots ? memory : throw new MalformedDataException($"The save was made with another script of {name}.");
    }

    internal SaveWorld Capture() => new(
        [.. _variables.Select(pair => new SaveVariable(pair.Key, SaveValue.Encode(pair.Value, $"variable {pair.Key}")))],
        [.. _marks.Values.Select(m => new SaveMark(m.Name, m.Locator, m.Kind, m.TextId, m.Hours))],
        [.. DoorLocks.Select(pair => new SaveNumber(pair.Key, pair.Value))],
        [.. _doors.Select(pair => new SaveNumber(pair.Key, pair.Value))],
        _nextHandle, [.. _diaryResults.Order()], _playerScene, IsGameOver, _random.Draws,
        _npcs.Count == 0 ? null : [.. _npcs.Select(pair => pair.Value.Capture(pair.Key))], new Dictionary<int, IReadOnlyList<RegionSpawn>>(_regions), Seed);

    // The placement is the world script's and is the same on a new game, so it is not part of the save.
    internal void Restore(SaveWorld saved)
    {
        if (saved.Regions != null)
        {
            _regions.Clear();
            foreach ((int region, IReadOnlyList<RegionSpawn> requests) in saved.Regions)
            {
                if (region < 0 || requests == null || requests.Any(request => request == null || string.IsNullOrWhiteSpace(request.Name) ||
                    string.IsNullOrWhiteSpace(request.Extras) || request.Extra is { Count: not 2 }))
                    throw new MalformedDataException("The save holds an impossible region request.");
                _regions.Add(region, requests);
            }
            RegionVersion++;
        }
        _variables.Clear();
        foreach (SaveVariable variable in saved.Variables) _variables[variable.Name] = variable.Value.Decode();
        // The map handle given to scripts is this dictionary, so it is refilled in place.
        _marks.Clear();
        foreach (SaveMark mark in saved.Marks) _marks[mark.Name] = new MapMark(mark.Name, mark.Locator, mark.Kind, mark.TextId, mark.Hours);
        DoorLocks.Clear();
        foreach (SaveNumber door in saved.DoorLocks) DoorLocks[door.Name] = door.Value;
        _doors.Clear();
        foreach (SaveNumber door in saved.Doors) _doors[door.Name] = door.Value;
        foreach (SaveNpc npc in saved.Npcs ?? []) MemoryOf(npc.Name, npc.Slots.Count);
        foreach ((string name, NpcMemory memory) in _npcs) memory.Restore(saved.Npcs?.FirstOrDefault(npc => npc.Name == name));
        _nextHandle = saved.NextHandle;
        _diaryResults.Clear();
        _diaryResults.UnionWith(saved.DiaryResults);
        _playerScene = saved.PlayerScene;
        IsGameOver = saved.IsGameOver;
        Seed = saved.Seed ?? 0;
        _random.Reseed(Seed);
        _random.Replay(saved.Draws);
        _inventory?.Reseed(OtherSeed);
    }
}
