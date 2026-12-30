using OpenPathologic.Formats;

namespace OpenPathologic.Runtime;

/// <summary>The trade window a quest actor or an indoor character opened with <c>DoTrade</c>: the actor's own goods (what its script put in sub-container 0)
/// against the player's items. The script loops its idle animation until the engine sends handler 11 of group 0, which calls
/// <c>StopTrade</c> (confirmed in <c>citizen_alkash</c>): <see cref="Close"/> sends it. The prices follow the actor's
/// <see cref="TradeTerms"/>. Single-threaded. ENG-41o, ENG-58.</summary>
public sealed class QuestTrade
{
    private readonly QuestWorld _quests;

    internal QuestTrade(QuestWorld quests) => _quests = quests;

    private TradeStock? _stock;
    private Action? _leave;

    /// <summary>The quest actor being traded with, or null when no window is open or an indoor character opened it.</summary>
    public QuestActor? Actor { get; private set; }

    /// <summary>The indoor character being traded with, by name, or null when it is a quest actor.</summary>
    public string? Name { get; private set; }

    /// <summary>Whether a window is open with a live actor.</summary>
    public bool IsOpen => _stock != null && Actor is not { IsRemoved: true };

    /// <summary>Exchanges made since the window opened.</summary>
    public int Exchanges { get; private set; }

    /// <summary>The goods the actor offers.</summary>
    public IReadOnlyList<ItemAmount> Goods => IsOpen ? _stock!.Items : [];

    /// <summary>Reads how an actor trades from the name of its Extras. Null trades for money at the plain prices.</summary>
    public Func<string, TradeTerms>? TermsOf { get; set; }

    /// <summary>How the actor of the open window trades.</summary>
    public TradeTerms Terms { get; private set; } = TradeTerms.Plain;

    /// <summary>What the player can spend before giving anything: the money, or nothing in a swap of goods.</summary>
    public int Purse => Terms.BarterProfile != null ? 0 : _quests.World.Inventory?.Count(Inventory.MoneyName) ?? 0;

    /// <summary>The price of one unit that the player buys or sells, or null when it cannot change hands (money never does).</summary>
    public int? PriceOf(string name, bool playerBuys)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (name.Equals(Inventory.MoneyName, StringComparison.OrdinalIgnoreCase) || _quests.World.Inventory is not { } inventory ||
            inventory.Catalog.Find(name) is not { } item) return null;
        // The goods of an actor have no condition of their own: they are new.
        int condition = playerBuys ? 100 : item.Weapon == "scalpel" ? inventory.State.ScalpelDurability : _quests.Combat.Gear?.Condition(item.Name) ?? 100;
        return Terms.PriceOf(item, inventory.Prices, _quests.Host.Clock.Day, playerBuys, condition);
    }

    /// <summary>Makes a whole exchange: the player gives the sales and takes the purchases. In money the difference is paid; in a swap
    /// what the sales are worth beyond the purchases is lost. False, with nothing changed, when it is empty, someone lacks the
    /// items, one has no price, the sales and the purse do not cover the purchases or something does not fit.</summary>
    public bool Exchange(IReadOnlyDictionary<string, int> purchases, IReadOnlyDictionary<string, int> sales)
    {
        ArgumentNullException.ThrowIfNull(purchases);
        ArgumentNullException.ThrowIfNull(sales);
        if (!IsOpen || purchases.Count + sales.Count == 0 || _quests.World.Inventory is not { } inventory) return false;
        long balance = Purse;
        foreach ((string name, int count) in sales)
        {
            if (count <= 0 || PriceOf(name, false) is not { } price || inventory.Count(name) < count) return false;
            balance += (long)price * count;
        }
        foreach ((string name, int count) in purchases)
        {
            if (count <= 0 || PriceOf(name, true) is not { } price || (Goods.FirstOrDefault(stack => stack.Name == name)?.Count ?? 0) < count ||
                (long)inventory.Count(name) - sales.GetValueOrDefault(name) + count > inventory.Catalog.Find(name)!.MaxCount) return false;
            balance -= (long)price * count;
        }
        bool isSwap = Terms.BarterProfile != null;
        if (balance < 0 || !isSwap && balance > (inventory.Catalog.Find(Inventory.MoneyName)?.MaxStackSize ?? 0)) return false;
        int change = isSwap ? 0 : (int)(balance - Purse);
        foreach ((string name, int count) in sales)
        {
            inventory.Remove(name, count);
            _stock!.Add(name, count);
            _quests.Record($"Trade sell {name} x{count}");
        }
        foreach ((string name, int count) in purchases)
        {
            _stock!.Remove(name, count);
            inventory.Add(name, count);
            _quests.Record($"Trade buy {name} x{count}");
        }
        if (change > 0) inventory.Add(Inventory.MoneyName, change);
        else if (change < 0) inventory.Remove(Inventory.MoneyName, -change);
        Exchanges++;
        return true;
    }

    /// <summary>The player leaves the window: sends handler 11 of group 0 to the actor, whose script calls <c>StopTrade</c>.</summary>
    public void Close()
    {
        if (Actor is not { } actor)
        {
            Action? leave = _leave;
            _leave = null;
            leave?.Invoke();
            End(null);
            return;
        }
        if (!actor.IsRemoved) _quests.Dispatch(actor.Handle, 0, 11, ObjectRoom.PlayerHandle);
        End(actor);
    }

    internal void Open(QuestActor actor)
    {
        if (IsOpen && Actor != actor) throw new UnsupportedFormatException("A second actor asked to trade while a window was open.");
        Actor = actor;
        Open(actor.Stock, actor.Extras);
        _quests.Record(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Trade opened actor={actor.Handle} goods={actor.TradeStock.Count}"));
    }

    // An indoor character: leaving the window runs the rest of its script, which calls StopTrade. ENG-71.
    internal void Open(TradeStock stock, string extras, string name, Action leave)
    {
        if (IsOpen) throw new UnsupportedFormatException("A second actor asked to trade while a window was open.");
        Actor = null;
        _leave = leave;
        Name = name;
        Open(stock, extras);
        _quests.Record(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Trade opened actor={name} goods={stock.Items.Count}"));
    }

    private void Open(TradeStock stock, string? extras)
    {
        _stock = stock;
        Exchanges = 0;
        Terms = extras != null && TermsOf is { } read ? read(extras) : TradeTerms.Plain;
    }

    internal void End(QuestActor? actor)
    {
        if (_stock == null || Actor != actor) return;
        Actor = null;
        Name = null;
        _stock = null;
        _quests.Record(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Trade closed actor={actor?.Handle ?? 0} exchanges={Exchanges}"));
    }
}
