using System.Globalization;
using OpenPathologic.Formats;

namespace OpenPathologic.Runtime.Tests;

// ENG-43a: item use. The scripts are only imported from local data, so these tests play the native calls of the compiled
// flat scripts (item_bread R15/R34/R45 and the like) from synthetic items.
internal static class ItemUseTests
{
    private const string ItemsXml = """
        <Items>
          <Item ID="34" Name="bread" MaxStackSize="10">
            <Properties><Category type="int">3</Category><OnUse><Script>item_bread.bin</Script></OnUse></Properties>
          </Item>
          <Item ID="35" Name="plank" MaxStackSize="10">
            <Properties><Category type="int">4</Category></Properties>
          </Item>
        </Items>
        """;

    private static void Check(bool condition)
    {
        if (!condition) throw new InvalidOperationException("Failed assertion.");
    }

    private static Inventory NewInventory(out PlayerState state, int bread = 2)
    {
        state = PlayerState.FromExtras("<Extras><Properties><hunger type=\"float\">0.5</hunger><health type=\"float\">0.4</health></Properties></Extras>");
        return new Inventory(ItemCatalog.Parse(ItemsXml), state, [new ItemAmount("bread", bread), new ItemAmount("plank", 1)]);
    }

    // The sequence of the compiled helper: probe, read, add, clamp to 0..1, write.
    internal static void AddToStat(ItemUse use, string property, float delta)
    {
        object?[] has = [property, false];
        use.Call("HasProperty", has);
        if (has[0] is not string || has[1] is not true) return;
        object?[] current = [property, 0f];
        use.Call("GetProperty", current);
        float next = Convert.ToSingle(WorldStart.Add(current[1], delta), CultureInfo.InvariantCulture);
        use.Call("SetProperty", [property, next < 0 ? 0 : next >= 1 ? 1 : next]);
    }

    private static Func<ScriptHost, ItemUse, ObjectScript> Eat(float hungerDelta) => (_, use) => new ObjectScript(() => { }, Use: _ =>
    {
        use.Call("PlaySound", ["eat"]);
        use.Call("RumblePlay", [0.7f, 500]);
        AddToStat(use, "hunger", hungerDelta);
        object?[] vector = [null];
        use.Call("CreateFloatVector", vector);
        use.Method("add", vector[0], [hungerDelta]);
        use.Call("SendWorldWndMessage", [12, vector[0]]);
    });

    internal static void Catalogue()
    {
        ItemCatalog catalog = ItemCatalog.Parse(ItemsXml);
        Check(catalog.Find("bread")!.UseScript == "item_bread.bin" && catalog.Find("plank")!.UseScript == null);
    }

    internal static void Effects()
    {
        Inventory inventory = NewInventory(out PlayerState state);
        var messages = new List<string>();
        var sounds = new List<string>();
        var shakes = new List<(float Strength, int Milliseconds)>();
        var use = new ItemUse(inventory, (code, values) => messages.Add($"{code}:{values.Count}"))
        {
            SoundRequested = sounds.Add,
            RumbleRequested = (strength, milliseconds) => shakes.Add((strength, milliseconds))
        };
        var host = new ScriptHost(new GameClock(), _ => { });
        Func<ScriptHost, ItemUse, ObjectScript> script = Eat(-0.24f);
        // One use: the stat moves by the script's value, one unit leaves the stack, the sound and message follow.
        Check(use.TryUse("bread", script, host));
        Check(Math.Abs(state.Hunger - 0.26) < 1e-6 && state.Health == 0.4 && inventory.Count("bread") == 1);
        Check(shakes is [(0.7f, 500)] && sounds is ["eat"] && messages is ["12:1"] && use.Records.Contains("SetProperty player hunger=0.26"));
        Check(use.TryUse("bread", script, host));
        Check(Math.Abs(state.Hunger - 0.02) < 1e-6 && inventory.Count("bread") == 0);
        // The script clamps at zero.
        inventory.Add("bread", 1);
        Check(use.TryUse("bread", script, host) && state.Hunger == 0 && inventory.Count("bread") == 0);
        // Nothing left, no script, or an unknown item: nothing changes.
        Check(!use.TryUse("bread", script, host) && !use.TryUse("plank", null, host) && !use.TryUse("ghost", script, host));
        Check(inventory.Count("plank") == 1 && sounds.Count == 3);
    }

    internal static void WindowLog()
    {
        // ENG-43j: the message of the script reaches the shared log with its code and float, for the HUD notice.
        Inventory inventory = NewInventory(out _);
        var log = new WindowMessageLog();
        var use = new ItemUse(inventory, log.Send);
        Check(use.TryUse("bread", Eat(-0.24f), new ScriptHost(new GameClock(), _ => { })));
        Check(log.Messages is [{ Code: WindowMessageCode.Hunger }] && Math.Abs(log.Messages[0].Number!.Value + 0.24) < 1e-6);
    }

    internal static void Stats()
    {
        Inventory inventory = NewInventory(out PlayerState state);
        var use = new ItemUse(inventory);
        // Health, immunity, infection and reputation are readable and writable like hunger and tiredness; values clamp to 0..1.
        AddToStat(use, "health", 0.25f);
        AddToStat(use, "immunity", -0.2f);
        AddToStat(use, "disease", 0.5f);
        AddToStat(use, "tiredness", 2f);
        Check(Math.Abs(state.Health - 0.65) < 1e-6 && Math.Abs(state.Immunity - 0.3) < 1e-6 && state.Disease == 0.5 && state.Tiredness == 1);
        // A property the player does not have is not offered; writing it fails by name instead of inventing it.
        object?[] has = ["durability", true];
        use.Call("HasProperty", has);
        Check(has[1] is false);
        try { use.Call("SetProperty", ["durability", 1]); }
        catch (UnsupportedFormatException) { return; }
        throw new InvalidOperationException("Expected UnsupportedFormatException.");
    }

    internal static void Failure()
    {
        Inventory inventory = NewInventory(out PlayerState state);
        var use = new ItemUse(inventory);
        var host = new ScriptHost(new GameClock(), _ => { });
        // A script that stops on an unsupported native leaves the stack as it was.
        Func<ScriptHost, ItemUse, ObjectScript> broken = (_, item) => new ObjectScript(() => { }, Use: _ => item.Call("Teleport", [0, 0, 0, 0]));
        try { use.TryUse("bread", broken, host); }
        catch (UnsupportedFormatException) { Check(inventory.Count("bread") == 2 && state.Hunger == 0.5); return; }
        throw new InvalidOperationException("Expected UnsupportedFormatException.");
    }

    // ENG-43n: the shape of the compiled tincture scripts (item_meradorm R0/R50/R27): an instant change, then a loop of one sync per
    // frame that reads the game clock, counts the hours since its last pass (the last pass up to the end only) and, while the player
    // sleeps, adds a rate per hour. The numbers here are synthetic.
    internal static IEnumerable<QuestWait> Tincture(ScriptHost host, ItemUse use, float hours, float restPerHour)
    {
        AddToStat(use, "health", 0.1f);
        float end = host.GetGameTime() + hours;
        float last = host.GetGameTime();
        while (true)
        {
            yield return ItemUse.Sync;
            float now = host.GetGameTime();
            if (now <= last) continue;
            bool done = now > end;
            float elapsed = (done ? end : now) - last;
            object?[] sleeping = ["sleeping", false];
            use.Call("GetProperty", sleeping);
            if (sleeping[1] is true) AddToStat(use, "tiredness", -restPerHour * elapsed);
            if (done) yield break;
            last = now;
        }
    }

    /// <summary>A use routine over <see cref="Tincture"/>: what the compiled tincture factories return.</summary>
    internal static Func<ScriptHost, ItemUse, ObjectScript> TinctureScript(float hours, float restPerHour) =>
        (h, u) => new ObjectScript(() => { }, Use: _ => u.Run(Tincture(h, u, hours, restPerHour)));

    internal static void Timed()
    {
        Inventory inventory = NewInventory(out PlayerState state);
        state.Tiredness = 0.8;
        var clock = new GameClock();
        var host = new ScriptHost(clock, _ => { });
        var use = new ItemUse(inventory);
        Func<ScriptHost, ItemUse, ObjectScript> script = (h, u) => new ObjectScript(() => { }, Use: _ => u.Run(Tincture(h, u, 5f, 0.1f)));
        // The instant part runs at the use; the rest waits for the clock.
        Check(use.TryUse("bread", script, host) && use.Pending == 1 && inventory.Count("bread") == 1);
        Check(Math.Abs(state.Health - 0.5) < 1e-6 && state.Tiredness == 0.8);
        use.Step();
        Check(use.Pending == 1 && state.Tiredness == 0.8);
        // Awake: the hours pass and nothing happens.
        clock.Advance(TimeSpan.FromHours(1));
        use.Step();
        Check(state.Tiredness == 0.8);
        // Asleep: each pass counts the hours since the last one.
        state.IsSleeping = true;
        clock.Advance(TimeSpan.FromHours(1));
        use.Step();
        clock.Advance(TimeSpan.FromHours(1));
        use.Step();
        Check(Math.Abs(state.Tiredness - 0.6) < 1e-5 && use.Pending == 1);
        // A time skip past the end counts only the hours up to the end (5 - 3), then the script finishes.
        clock.Advance(TimeSpan.FromHours(10));
        use.Step();
        Check(Math.Abs(state.Tiredness - 0.4) < 1e-5 && use.Pending == 0);
        use.Step();
        Check(Math.Abs(state.Tiredness - 0.4) < 1e-5);
    }

    internal static void TimedLoopBudget()
    {
        // A wait-free loop is still caught, but a script that waits for hours may pass more than 4096 frames.
        Inventory inventory = NewInventory(out _);
        var clock = new GameClock();
        var host = new ScriptHost(clock, _ => { });
        var use = new ItemUse(inventory);
        Func<ScriptHost, ItemUse, ObjectScript> slow = (h, u) => new ObjectScript(() => { }, Use: _ => u.Run(Tincture(h, u, 100f, 0.1f)));
        Check(use.TryUse("bread", slow, host));
        for (int frame = 0; frame < 6000; frame++)
        {
            clock.Advance(TimeSpan.FromSeconds(1));
            use.Step();
            use.Loop();
        }
        Check(use.Pending == 1);
        Func<ScriptHost, ItemUse, ObjectScript> spin = (_, u) => new ObjectScript(() => { }, Use: _ => u.Run(Spin(u)));
        try { use.TryUse("bread", spin, host); }
        catch (UnsupportedFormatException) { return; }
        throw new InvalidOperationException("Expected UnsupportedFormatException.");
    }

    private static IEnumerable<QuestWait> Spin(ItemUse use)
    {
        while (true) use.Loop();
#pragma warning disable CS0162
        yield break;
#pragma warning restore CS0162
    }
}
