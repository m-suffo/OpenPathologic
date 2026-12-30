namespace OpenPathologic.Runtime;

public sealed partial class ObjectNatives
{
    private sealed class UrnSleepingException : Exception;

    private ItemContainer? _urn;
    private bool _skipInitialRoll;
    private bool _resumeUrn;
    private bool _bartering;
    private TimeSpan _urnTime;
    private TimeSpan _now;

    /// <summary>Runs the imported urn up to the next future GameSleep, then handler 0. Returns stock only on Barter.
    /// Like bins, urns start on first use. Subsequent uses catch up even across several elapsed waits.</summary>
    public ItemContainer? UseUrn(ObjectScript script, TimeSpan now)
    {
        ArgumentNullException.ThrowIfNull(script);
        if (Definition.Script != "urna.bin" || _room.World?.Inventory is not { } inventory)
            throw new InvalidOperationException("An urn requires a world inventory.");
        bool existing = inventory.HasStockRecord(_room.Scene, Name);
        ItemContainer stock = inventory.Container(_room.Scene, Name, []);
        _urn = stock;
        try
        {
            if (stock.NextRefill == null || stock.NextRefill <= now)
            {
                // ObjectScript exposes only Entry. On resume, silence the prefix through the first sleep:
                // the loop at 14 has no live inputs from the prefix. Preserve loaded stock until its first new wait.
                _resumeUrn = stock.NextRefill != null;
                _skipInitialRoll = existing;
                _urnTime = stock.NextRefill ?? now;
                _now = now;
                try { script.Entry(); }
                catch (UrnSleepingException) { }
            }
            _bartering = false;
            script.Use?.Invoke(ObjectRoom.PlayerHandle);
            return _bartering ? stock : null;
        }
        finally { _urn = null; }
    }

    private bool TryUrnCall(string name, object?[] a)
    {
        Inventory inventory = _room.World!.Inventory!;
        switch (name, a.Length)
        {
            case ("RemoveAllItems", 0):
                if (!_skipInitialRoll)
                {
                    _urn!.ClearStock();
                    Record(name);
                }
                return true;
            case ("irand", 2) when a[1] is int bound and > 0:
                a[0] = _skipInitialRoll ? 0 : inventory.Roll(bound);
                return true;
            case ("AddItem", 4) when a is [_, string item, 0, int count and > 0] && inventory.Catalog.Find(item) is { } definition:
                if (!_skipInitialRoll)
                {
                    _urn!.Stock(new ItemAmount(definition.Name, count));
                    Record($"AddItem urn {definition.Name} x{count}");
                }
                a[0] = true;
                return true;
            case ("rand", 2) when a[1] is int hours and > 0:
                a[0] = _resumeUrn ? 0f : inventory.RollHours(hours);
                return true;
            case ("GameSleep", 1) when a[0] is float delay and > 0 && float.IsFinite(delay):
                _skipInitialRoll = false;
                if (_resumeUrn)
                {
                    _resumeUrn = false;
                    return true;
                }
                _urnTime += TimeSpan.FromHours(delay);
                _urn!.NextRefill = _urnTime;
                Record(FormattableString.Invariant($"GameSleep {delay} due={_urnTime}"));
                if (_urnTime > _now) throw new UrnSleepingException();
                return true;
            case ("Barter", 1) when a[0] is ObjectRoom.PlayerHandle:
                _bartering = true;
                Record("Barter urn");
                return true;
            default:
                return false;
        }
    }
}
