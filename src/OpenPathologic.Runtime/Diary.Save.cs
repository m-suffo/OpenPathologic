namespace OpenPathologic.Runtime;

public sealed partial class Diary
{
    internal SaveDiary Capture() => new(
        [.. _created.Select(pair => new SaveDiaryNode(pair.Key, pair.Value.Id, pair.Value.Section, pair.Value.TextId, pair.Value.ParentId, pair.Value.QuestId))],
        [.. _entries.Select(entry => entry.Id)],
        [.. _handles.Select(pair => new SavePair(pair.Key, pair.Value))],
        _root, _hasUnmodelledIds, _hasBachelorMission, _clearedDayOne, SelectedSection, UpdateCount);

    internal void Restore(SaveDiary saved)
    {
        string? Text(int id) => _host.Strings?.GetValueOrDefault(id);
        _created.Clear();
        foreach (SaveDiaryNode node in saved.Nodes)
            _created[node.Handle] = new DiaryEntry(node.Id, node.Section, node.TextId, Text(node.TextId), node.ParentId, node.QuestId);
        _handles.Clear();
        foreach (SavePair handle in saved.Handles) _handles[handle.Key] = handle.Value;
        _entries.Clear();
        foreach (int id in saved.Entries)
            _entries.Add(_created[_handles[id]]);
        _root = saved.Root;
        _hasUnmodelledIds = saved.HasUnmodelledIds;
        _hasBachelorMission = saved.HasBachelorMission;
        _clearedDayOne = saved.ClearedDayOne;
        SelectedSection = saved.SelectedSection;
        UpdateCount = saved.UpdateCount;
    }
}
