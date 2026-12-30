using Godot;
using OpenPathologic.Runtime;

namespace OpenPathologic.Godot;

// What the scripts changed, told to the player: pickups, stats, letters, the diary, the morning and midnight.
internal sealed partial class PlayerSession
{
    private int _noticed;
    private int _refusals;
    private int _itemMessages;
    private int _windowMessages;
    private int _updates;
    private int _letters;

    // Ours: the scripts say nothing when the inventory refuses a thing.
    private void ShowNoRoom(string name) =>
        Hud.ShowUpdate("No room for " + (Inventory.Catalog.Find(name) is { } found ? Items.TitleOf(found) : name));

    /// <summary>After a load: what the loaded game already holds is not announced again as a new pickup, diary entry or letter.</summary>
    internal void Resync()
    {
        _noticed = Inventory.Log.Count;
        _refusals = Inventory.Refused.Count;
        _itemMessages = _quests?.ItemMessages.Count ?? 0;
        _windowMessages = _quests?.WindowMessages.Messages.Count ?? 0;
        _updates = _quests?.Diary.UpdateCount ?? 0;
        _letters = _quests?.Host.Messages.Count ?? 0;
        Refresh();
    }

    // ENG-43j: a script's stat message shows that stat's bar, as ui_playerstat.bin does (its reputation code looks up a misspelt name and
    // never shows; ours does). Items (3, 4) have their own pictures. ENG-43u: 5 (bottles filled) gets a text line of ours. ENG-47b: 100
    // (seven in the morning) opens the morning window and 101 (midnight) the narrator. 6 and 7 are announced from the letters and the
    // diary count, and 8 and 9 give the sign of the 16 that follows, with their sounds.
    private void ShowWindowMessages(WindowMessageLog log)
    {
        var parts = new List<string>();
        for (; _windowMessages < log.Messages.Count; _windowMessages++)
        {
            WindowMessage message = log.Messages[_windowMessages];
            string? stat = message.Code switch
            {
                WindowMessageCode.Health => "health",
                WindowMessageCode.Immunity => "immunity",
                WindowMessageCode.Hunger => "hunger",
                WindowMessageCode.Tiredness => "tiredness",
                WindowMessageCode.Infection => "infection",
                WindowMessageCode.Reputation => "reputation",
                _ => null
            };
            if (stat != null) Hud.ShowStat(stat, State);
            else if (message.Code == WindowMessageCode.ReputationRaised) PlayItemSound("ReputationUp");
            else if (message.Code == WindowMessageCode.ReputationLowered) PlayItemSound("ReputationDown");
            else if (message.Code == WindowMessageCode.ShowText && message.Number is { } text && _uiStrings.TryGetValue((int)text, out string? line))
                parts.Add(line);
            else if (message.Code == WindowMessageCode.DayChanged)
                ShowMidnight();
            else if (message.Code == WindowMessageCode.Morning)
                ShowMorning();
            else if (message.Code == WindowMessageCode.WaterFilled)
                parts.Add("Bottles filled with water");
        }
        if (parts.Count > 0) Hud.ShowUpdate(string.Join("   ", parts));
    }

    /// <summary>Shows what the town lost and the title of the day. The host calls it for a new game: the world sends the first
    /// message before this session exists.</summary>
    internal void ShowMorning()
    {
        if (_quests == null) return;
        int day = _clock.Day;
        string? losses = null;
        if (MorningReport.LossesText(day) is { } id && _uiStrings.TryGetValue(id, out string? text))
        {
            // The day seeds the numbers, so a loaded game reads the same ones.
            foreach (int count in MorningReport.Losses(day, new Random(day), _quests.World))
            {
                int at = text.IndexOf("%d", StringComparison.Ordinal);
                if (at < 0) break;
                text = string.Concat(text.AsSpan(0, at), count.ToString(System.Globalization.CultureInfo.InvariantCulture), text.AsSpan(at + 2));
            }
            losses = text;
        }
        Day.ShowMorning(losses, MorningReport.TitleText(day, _quests.World.Hero) is { } title ? _uiStrings.GetValueOrDefault(title) : null);
    }

    private void ShowMidnight()
    {
        if (_quests != null && MorningReport.Verdict(_quests.World) is { } verdict)
            Day.ShowMidnight(_uiStrings.GetValueOrDefault(verdict.Text, ""), verdict.Voice, verdict.Seconds);
    }

    // Everything the scripts changed since the last frame: one pickup line, and a redraw of the open window.
    private void ShowInventoryChanges()
    {
        IReadOnlyList<ItemChange> log = Inventory.Log;
        IReadOnlyList<ItemChange> requests = _quests?.ItemMessages ?? [];
        if (_noticed == log.Count && _itemMessages == requests.Count) return;
        // Match each explicit notice with at most one actual change. Container transfers have no script notice.
        var changes = log.Skip(_noticed).ToList();
        while (_itemMessages < requests.Count)
        {
            ItemChange request = requests[_itemMessages++];
            changes.Remove(request);
            Show(request);
        }
        // Without a notice of its own, a change shows only when no window has the items in view.
        if (!Items.Visible) foreach (ItemChange change in changes) Show(change);

        // Only what is received shows, as in the original; what is given away does not.
        void Show(ItemChange change)
        {
            if (change.Delta <= 0) return;
            ItemDefinition? item = Inventory.Catalog.Find(change.Name);
            Hud.ShowItem(item != null ? Items.TitleOf(item) : change.Name, item?.Sprite == null ? null : _art.Texture(item.Sprite), change.Delta);
        }
        _noticed = log.Count;
        if (Items.Visible) Items.Refresh();
    }
}
