using System.Globalization;
using OpenPathologic.Formats;

namespace OpenPathologic.Runtime;

/// <summary>The natives of an item's <c>OnUse</c> script (<c>items.xml</c> names it; for example <c>item_bread.bin</c>) and the
/// use itself. These scripts are flat routines whose implicit <c>self</c> is the player: they add fractions to the player's
/// <c>health</c>, <c>immunity</c>, <c>disease</c>, <c>hunger</c> and <c>tiredness</c>, play a sound and announce the change with
/// <c>SendWorldWndMessage</c>. The effects are only in the scripts, never in this class. The tinctures and vaccines also wait for
/// game hours: they poll <c>GetGameTime</c>, one <c>sync</c> per frame, and run on after the use (<see cref="Run"/>, <see cref="Step"/>).
/// Borrows the inventory; not thread-safe. ENG-43a, ENG-43n, ENG-43p.</summary>
public sealed class ItemUse
{
    private readonly Inventory _inventory;
    private readonly ItemNatives _items;
    private readonly Action<object?, WorldVector>? _notify;
    private readonly List<string> _records = [];
    private readonly List<RunningEffect> _running = [];
    private int _loopCount;
    private (string Item, TimeSpan Started)? _starting;
    private bool _isReplaying;

    private sealed record RunningEffect(string Item, TimeSpan Started, IEnumerator<QuestWait> Steps);

    /// <summary>Creates the natives over the player's inventory. <paramref name="notify"/> receives every window message the
    /// script sends (code and values), or is null.</summary>
    public ItemUse(Inventory inventory, Action<object?, WorldVector>? notify = null)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        _inventory = inventory;
        _notify = notify;
        _items = new ItemNatives(inventory, ObjectRoom.PlayerHandle, null, _records.Add);
    }

    /// <summary>Called with the key of every <c>PlaySound</c> of a script, for example <c>eat</c> or <c>drink</c>.</summary>
    public Action<string>? SoundRequested { get; set; }

    /// <summary>Shakes the gamepad: a strength from 0 to 1 and milliseconds.</summary>
    public Action<float, int>? RumbleRequested { get; set; }

    /// <summary>One wait of a script that polls the game clock: <c>sync</c> yields until the next <see cref="Step"/> (ENG-43n).</summary>
    public static QuestWait Sync { get; } = new(0);

    /// <summary>Scripts that started (their item was used) and have not finished: the effects still running in game time.</summary>
    public int Pending => _running.Count;

    /// <summary>Starts a script that waits on the game clock. It runs now to its first <c>sync</c> and continues from <see cref="Step"/>.
    /// Called by the script's own use routine, so it takes the item and the start time from the use in progress (ENG-43p).</summary>
    public void Run(IEnumerable<QuestWait> routine)
    {
        ArgumentNullException.ThrowIfNull(routine);
        IEnumerator<QuestWait> steps = routine.GetEnumerator();
        _loopCount = 0;
        if (steps.MoveNext()) _running.Add(new RunningEffect(_starting?.Item ?? "", _starting?.Started ?? TimeSpan.Zero, steps));
        else steps.Dispose();
    }

    /// <summary>Resumes every running script once, after the game clock moved (the host calls it once per frame).</summary>
    public void Step()
    {
        _loopCount = 0;
        for (int i = 0; i < _running.Count;)
        {
            if (_running[i].Steps.MoveNext()) { i++; continue; }
            _running[i].Steps.Dispose();
            _running.RemoveAt(i);
        }
    }

    /// <summary>The effects still running, each as the item and the game time it started: the least state the scripts need to be
    /// replayed (<see cref="Restore"/>). Every timed item script keeps only its start, its end and its last pass.</summary>
    internal IReadOnlyList<SaveEffect> Capture() => [.. _running.Select(effect => effect.Item.Length > 0
        ? new SaveEffect(effect.Item, effect.Started.Ticks)
        : throw new UnsupportedFormatException("Cannot save an item effect that no item use started."))];

    /// <summary>Drops the running effects and starts again those saved, each as the original did: the script runs at its start time,
    /// then once more at <paramref name="host"/>'s present time, which leaves its internal state (end and last pass) where the
    /// save found it. What that replay does to the player, to the window messages and to the sounds is thrown away: the saved player
    /// already holds it. Throws <see cref="MalformedDataException"/> for an item without a script, or one that does not wait.</summary>
    internal void Restore(IReadOnlyList<SaveEffect> saved, ScriptHost host, Func<string, Func<ScriptHost, ItemUse, ObjectScript>?> scripts)
    {
        ArgumentNullException.ThrowIfNull(saved);
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(scripts);
        foreach (RunningEffect effect in _running) effect.Steps.Dispose();
        _running.Clear();
        if (saved.Count == 0) return;
        GameClock clock = host.Clock;
        (TimeSpan now, double fraction) = (clock.Elapsed, clock.FractionalTicks);
        PlayerState state = _inventory.State;
        (double health, double immunity, double disease, double hunger, double tiredness, double reputation, int money) =
            (state.Health, state.Immunity, state.Disease, state.Hunger, state.Tiredness, state.Reputation, state.Money);
        int records = _records.Count;
        _isReplaying = true;
        try
        {
            foreach (SaveEffect effect in saved)
            {
                if (scripts(effect.Item)?.Invoke(host, this).Use is not { } use || effect.StartTicks < 0 || effect.StartTicks > now.Ticks)
                    throw new MalformedDataException("The save runs an item effect that the game cannot run.");
                int before = _running.Count;
                clock.Restore(TimeSpan.FromTicks(effect.StartTicks), 0);
                _starting = (effect.Item, TimeSpan.FromTicks(effect.StartTicks));
                use(ObjectRoom.PlayerHandle);
                _starting = null;
                clock.Restore(now, fraction);
                if (_running.Count != before + 1)
                    throw new MalformedDataException("The save runs an item effect that does not wait.");
                // One pass at the saved time: the script learns how far its hours have gone. It may even finish.
                _loopCount = 0;
                if (_running[^1].Steps.MoveNext()) continue;
                _running[^1].Steps.Dispose();
                _running.RemoveAt(_running.Count - 1);
            }
        }
        finally
        {
            _starting = null;
            _isReplaying = false;
            clock.Restore(now, fraction);
            (state.Health, state.Immunity, state.Disease, state.Hunger, state.Tiredness, state.Reputation, state.Money) =
                (health, immunity, disease, hunger, tiredness, reputation, money);
            _records.RemoveRange(records, _records.Count - records);
        }
    }

    /// <summary>Everything the scripts did to the player, in order.</summary>
    public IReadOnlyList<string> Records => _records;

    /// <summary>Uses one unit of an item: runs its script and, once the script finished, takes that unit from the inventory.
    /// Hypothesis: the engine consumes one unit per use, since no flat item script calls RemoveItem for itself.
    /// Returns false, and changes nothing, when the player has none of the item or <paramref name="create"/> is null.</summary>
    public bool TryUse(string itemName, Func<ScriptHost, ItemUse, ObjectScript>? create, ScriptHost host)
    {
        ArgumentNullException.ThrowIfNull(itemName);
        ArgumentNullException.ThrowIfNull(host);
        if (create == null || _inventory.Catalog.Find(itemName) is not { } item || _inventory.Count(item.Name) <= 0) return false;
        _records.Add($"Use {item.Name}");
        _starting = (item.Name, host.Clock.Elapsed);
        try { create(host, this).Use!(ObjectRoom.PlayerHandle); }
        finally { _starting = null; }
        _inventory.Remove(item.Name, 1);
        return true;
    }

    /// <summary>Runs one direct native of a use script.</summary>
    public void Call(string name, object?[] a)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(a);
        switch (name, a.Length)
        {
            case ("self", 1): a[0] = ObjectRoom.PlayerHandle; return;
            case ("PlaySound" or "PlaySharedSound", 1) when a[0] is string key:
                _records.Add($"{name} {key}");
                if (!_isReplaying) SoundRequested?.Invoke(key);
                return;
            case ("CreateFloatVector", 1): a[0] = new WorldVector("Float"); return;
            case ("CreateIntVector", 1): a[0] = new WorldVector("Int"); return;
            case ("SendWorldWndMessage", 2) when a[1] is WorldVector values:
                _records.Add(string.Create(CultureInfo.InvariantCulture,
                    $"SendWorldWndMessage {a[0]} {string.Join(',', Enumerable.Range(0, values.Count).Select(i => Convert.ToString(values.Get(i), CultureInfo.InvariantCulture)))}"));
                if (!_isReplaying) _notify?.Invoke(a[0], values);
                return;
            case ("RumblePlay", 2):
                _records.Add("RumblePlay");
                if (!_isReplaying) RumbleRequested?.Invoke(Convert.ToSingle(a[0], CultureInfo.InvariantCulture), Convert.ToInt32(a[1], CultureInfo.InvariantCulture));
                return;
            // Whether the player is asleep (the sleep window sets it): the tinctures act only then (ENG-43n).
            case ("HasProperty", 2) when a[0] is "sleeping":
                a[1] = true;
                return;
            case ("GetProperty", 2) when a[0] is "sleeping":
                a[1] = _inventory.State.IsSleeping;
                return;
            // The property natives of the script act on the player, its implicit self.
            case ("HasProperty" or "GetProperty" or "SetProperty", 2) when _items.TryMethod(name, ObjectRoom.PlayerHandle, a): return;
        }
        if (_items.TryCall(name, a)) return;
        throw new UnsupportedFormatException($"Unsupported item native {name}/{a.Length}.");
    }

    /// <summary>Runs one method: vector operations, the item values and the player's inventory methods.</summary>
    public void Method(string name, object? receiver, object?[] a)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(a);
        if (receiver is WorldVector vector && (name, a.Length) is ("add", 1))
        {
            vector.Add(a[0]);
            return;
        }
        if (_items.TryMethod(name, receiver, a)) return;
        throw new UnsupportedFormatException($"Unsupported item method {name}/{a.Length}.");
    }

    /// <summary>Stops on an instruction form without corpus evidence.</summary>
    public bool Unproven(int index, int opcode)
    {
        string text = string.Create(CultureInfo.InvariantCulture, $"Unproven item operation {opcode} at instruction {index}.");
        _records.Add(text);
        throw new UnsupportedFormatException(text);
    }

    /// <summary>Counts backward transfers between two waits so a wrong interpretation cannot hang a run (a script that polls the clock
    /// goes back once per <c>sync</c>, so the count starts again at every resume).</summary>
    public void Loop()
    {
        if (++_loopCount > 4096) throw new UnsupportedFormatException("Too many item script loop iterations.");
    }
}
