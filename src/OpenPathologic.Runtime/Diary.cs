using OpenPathologic.Formats;

namespace OpenPathologic.Runtime;

/// <summary>One attached entry. Parent -1 denotes a quest heading. Text is absent for an unknown message ID.</summary>
public sealed record DiaryEntry(int Id, int Section, int TextId, string? Text, int ParentId, int QuestId);

/// <summary>Day-one diary shared by room and quest scripts. Borrows world handles and the host's table and clock.
/// Not thread-safe. Creation alone does not publish an entry. AddChild does.</summary>
public sealed partial class Diary
{
    private const int RootId = -1;
    private readonly WorldStart _world;
    private readonly ScriptHost _host;
    private readonly Dictionary<int, DiaryEntry> _created = [];
    private readonly Dictionary<int, int> _handles = [];
    private readonly List<DiaryEntry> _entries = [];
    private int? _root;
    private bool _hasUnmodelledIds;
    private bool _hasBachelorMission;
    private bool _clearedDayOne;

    internal Diary(WorldStart world, ScriptHost host)
    {
        _world = world;
        _host = host;
    }

    /// <summary>Include the mission that the protagonist's world creates on entry, once per new game.</summary>
    public void IncludeMission()
    {
        // The world script calls WorldStart directly. Mirror R12424 (R12181 of world_burah) and event 45003 until
        // WorldStart can dispatch through the same diary as room and quest scripts.
        if (_hasBachelorMission) return;
        _hasBachelorMission = true;
        Protagonist hero = _world.Hero;
        var entry = new DiaryEntry(hero.MissionId, 0, hero.MissionText, _host.Strings?.GetValueOrDefault(hero.MissionText), RootId, hero.MissionId);
        int handle = _world.NewHandle();
        _created.Add(handle, entry);
        _handles.Add(entry.Id, handle);
        _entries.Insert(0, entry);
        SelectedSection ??= 0;
        UpdateCount++;
    }

    /// <summary>Active entries in attachment order.</summary>
    public IReadOnlyList<DiaryEntry> Entries
    {
        get
        {
            ApplyDayChange();
            return _entries;
        }
    }

    private void ApplyDayChange()
    {
        if (!_hasBachelorMission || _clearedDayOne || _host.Clock.Day == 1) return;
        _clearedDayOne = true;
        // These ids are the Bachelor's day one.
        if (_world.Hero != Protagonist.Bachelor) return;
        foreach (int id in new[] { 2, 7, 37, 43 })
            if (_handles.TryGetValue(id, out int handle)) Remove(handle);
    }

    /// <summary>Last category selected by SetDiarySection.</summary>
    public int? SelectedSection { get; private set; }

    /// <summary>Remembers the section the player picked in the diary window (<c>SetDiarySelectedSection</c> of ui_diary.bin).</summary>
    public void SelectSection(int section)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(section);
        SelectedSection = section;
    }

    /// <summary>Number of successful attachments, each followed by window message 7 in the day-one helpers.</summary>
    public int UpdateCount { get; private set; }

    internal void Call(string name, object?[] arguments)
    {
        if (name == "GetDiaryRoot" && _root.HasValue)
        {
            arguments[0] = _root;
            return;
        }
        _world.Call(name, arguments);
        switch (name)
        {
            case "GetDiaryRoot":
                _root = (int)arguments[0]!;
                break;
            case "CreateDiaryEntry" when arguments is [int handle, int id, int section, int textId]:
                _created.Add(handle, new DiaryEntry(id, section, textId, _host.Strings?.GetValueOrDefault(textId), RootId, id));
                break;
            case "CreateDiaryEntry":
                // Keep WorldStart's symbolic lookup for the older, non-numeric request shape.
                _hasUnmodelledIds = true;
                break;
            case "SetDiarySection":
                SelectedSection = arguments[0] as int?;
                break;
        }
    }

    internal bool TryMethod(string name, object? receiver, object?[] arguments)
    {
        ApplyDayChange();
        if (receiver is not int handle || (handle != _root && !_created.ContainsKey(handle))) return false;
        switch (name, arguments.Length)
        {
            case ("Find", 2) when handle == _root && arguments[0] is int id:
                if (id == RootId) arguments[1] = _root;
                else if (_handles.TryGetValue(id, out int found)) arguments[1] = found;
                else if (_hasUnmodelledIds) return false;
                else arguments[1] = null;
                return true;
            case ("GetCategory", 1) when _created.TryGetValue(handle, out DiaryEntry? entry):
                arguments[0] = entry.Section;
                return true;
            case ("AddChild", 1) when arguments[0] is int child && _created.TryGetValue(child, out DiaryEntry? value):
                if (handle != _root)
                {
                    DiaryEntry parent = _created[handle];
                    if (_handles.GetValueOrDefault(parent.Id) != handle)
                        throw new UnsupportedFormatException("Diary parent is not attached.");
                    value = value with { ParentId = parent.Id, QuestId = parent.QuestId };
                }
                if (value.Id == RootId || !_handles.TryAdd(value.Id, child))
                    throw new UnsupportedFormatException("Duplicate diary entry ID.");
                _created[child] = value;
                _entries.Add(value);
                UpdateCount++;
                return true;
            case ("Remove", 0) when handle != _root && _handles.GetValueOrDefault(_created[handle].Id) == handle:
                Remove(handle);
                return true;
            default:
                return false;
        }
    }

    private void Remove(int handle)
    {
        var removed = new HashSet<int> { _created[handle].Id };
        // Parents always precede their children.
        foreach (DiaryEntry entry in _entries)
            if (removed.Contains(entry.ParentId)) removed.Add(entry.Id);
        _entries.RemoveAll(entry => removed.Contains(entry.Id));
        foreach (int id in removed)
            if (_handles.Remove(id, out int key)) _created.Remove(key);
    }
}
