using OpenPathologic.Formats;

namespace OpenPathologic.Runtime;

/// <summary>The window a script opened with <c>ChooseItem(items, chosen, costs, "repair.xml")</c>: worn things and what repairing each
/// one costs. The script works out the costs, takes the money and makes the chosen things new; this only holds the choice.
/// The rules of the choice are those of <c>ui_repair.bin</c>. Single-threaded. ENG-52.</summary>
public sealed class QuestRepair
{
    private readonly QuestWorld _quests;
    private readonly List<(string Item, int Cost)> _offers = [];
    private readonly SortedSet<int> _chosen = [];
    private WorldVector? _result;

    internal QuestRepair(QuestWorld quests) => _quests = quests;

    /// <summary>The actor who repairs, or null when no window is open.</summary>
    public QuestActor? Actor { get; private set; }

    /// <summary>Whether a window is open with a live actor.</summary>
    public bool IsOpen => Actor is { IsRemoved: false };

    /// <summary>The worn things in the script's order, with their costs.</summary>
    public IReadOnlyList<(string Item, int Cost)> Offers => _offers;

    /// <summary>The cost of everything chosen.</summary>
    public int Total => _chosen.Sum(index => _offers[index].Cost);

    /// <summary>The money left after paying for it.</summary>
    public int MoneyLeft => (_quests.World.Inventory?.State.Money ?? 0) - Total;

    /// <summary>Whether an offer is chosen.</summary>
    public bool IsChosen(int index) => _chosen.Contains(index);

    /// <summary>Chooses an offer. False when it already was, does not exist or costs more than the money left.</summary>
    public bool Choose(int index) => IsOpen && index >= 0 && index < _offers.Count && _offers[index].Cost <= MoneyLeft && _chosen.Add(index);

    /// <summary>Takes an offer back. False when it was not chosen.</summary>
    public bool TakeBack(int index) => _chosen.Remove(index);

    /// <summary>Closes the window. The script goes on with what was chosen, or with nothing when it was cancelled.</summary>
    public void Close(bool accept)
    {
        if (Actor == null) return;
        if (accept)
            foreach (int index in _chosen) _result!.Add(index);
        _quests.Record(FormattableString.Invariant($"Repair closed actor={Actor.Handle} accept={accept} chosen={_chosen.Count} cost={Total}"));
        Actor = null;
        _result = null;
    }

    internal void Open(QuestActor actor, IEnumerable<(string Item, int Cost)> offers, WorldVector result)
    {
        if (IsOpen) throw new UnsupportedFormatException("A script asked for a choice of items while another was open.");
        _offers.Clear();
        _chosen.Clear();
        _offers.AddRange(offers);
        _result = result;
        Actor = actor;
        _quests.Record(FormattableString.Invariant($"Repair opened actor={actor.Handle} offers={_offers.Count}"));
    }
}
