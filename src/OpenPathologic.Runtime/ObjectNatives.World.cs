using System.Globalization;
using OpenPathologic.Formats;

namespace OpenPathologic.Runtime;

// Day-one NPCs share the world's services and the quest actors' diary.
public sealed partial class ObjectNatives
{
    private NpcMemory? _memory;

    private TradeStock Stock => (_memory ??= new NpcMemory(0)).Stock;

    /// <summary>The slots this character's script keeps for the whole game, such as whether the player met it. The world holds them, so
    /// they outlast the visit and go into the save (hypothesis: the original keeps the actor while its house is unloaded). ENG-71.</summary>
    public object?[] Globals(int count) =>
        (_memory = _room.World?.MemoryOf(Name, count) ?? new NpcMemory(count)).Slots;

    /// <summary>Runs the initial stock routine once, preserving trades across visits and loads.</summary>
    public void InitializeStock(int slots, Action fill)
    {
        ArgumentNullException.ThrowIfNull(fill);
        _memory ??= _room.World?.MemoryOf(Name, slots) ?? new NpcMemory(slots);
        if (_memory.HasStockRecord) return;
        fill();
        _memory.HasStockRecord = true;
    }

    /// <summary>DoTrade: opens the trade window with this character's goods. <paramref name="leave"/> runs when the player closes it.</summary>
    public void Trade(Action leave)
    {
        ArgumentNullException.ThrowIfNull(leave);
        Record("DoTrade");
        if (_room.World?.Quests is not { } quests) throw new UnsupportedFormatException("Trading needs the world's quests.");
        quests.Trade.Open(Stock, Definition.Extras, Name, leave);
    }

    private bool TryWorldCall(string name, object?[] a)
    {
        // Grif's stock routine empties container 0 before adding items: what he sells (ENG-71).
        if (name == "ClearSubContainer" && a is [0])
        {
            Stock.Clear();
            Record("ClearSubContainer 0");
            return true;
        }
        // The stock the routine fills after clearing it: result, item, container, count.
        if (name == "AddItem" && a is [_, InventoryItem { Name: { } stocked }, 0, var amount])
        {
            a[0] = true;
            Stock.Add(stocked, Integer(amount));
            Record(string.Create(CultureInfo.InvariantCulture, $"AddItem stock {stocked} x{Show(amount)}"));
            return true;
        }
        WorldStart? world = _room.World;
        if (world == null) return false;
        if (name == "StopTrade" && a.Length == 0)
        {
            world.Quests?.Trade.End(null);
            Record(name);
            return true;
        }
        // The random stock helpers pass the name directly, with a count only in the ranged form.
        if (name == "AddItem" && a is [_, string item, 0, ..] && (a.Length == 3 || a is [_, _, _, int and > 0]) &&
            world.Inventory?.Catalog.Find(item) is { } definition)
        {
            a[0] = true;
            Stock.Add(definition.Name, a.Length == 3 ? 1 : Integer(a[3]));
            Record($"AddItem stock {definition.Name} x{(a.Length == 3 ? "1" : Show(a[3]))}");
            return true;
        }
        switch (name, a.Length)
        {
            // Text for an outdoor quest actor reaches its handler; any other target is only recorded by the world.
            case ("Trigger", 2) when a[0] is int target && _room.IsQuestHandle(target):
                Record(string.Create(CultureInfo.InvariantCulture, $"Trigger quest handle={target} text={Show(a[1])}"));
                world.Quests!.Send(target, Text(a[1]));
                return true;
            case ("GetDiaryRoot", 1):
            case ("CreateDiaryEntry", 4):
            case ("SetDiarySection", 1):
                if (world.Quests is { } quests) quests.Diary.Call(name, a);
                else world.Call(name, a);
                return true;
            case ("Trigger", 2):
            case ("CreateIntVector" or "CreateStringVector" or "CreateObjectVector" or "CreateFloatVector", 1):
            case ("AddBlankActor", 4):
            case ("irand", 2):
                world.Call(name, a);
                return true;
            // Both arguments are literals at the one corpus site (playsound, giveitem). Only the request is kept.
            case ("TriggerWorld", 2):
                Record($"TriggerWorld {Show(a[0])} {Show(a[1])}");
                return true;
            default:
                return false;
        }
    }

    private bool TryWorldMethod(string name, object? receiver, object?[] a)
    {
        if (_room.World is not { } world) return false;
        if (world.Quests?.Diary.TryMethod(name, receiver, a) == true) return true;
        if (receiver is WorldVector || (receiver is int && name is "Find" or "AddChild" or "GetCategory" or "Remove"))
        {
            world.Method(name, receiver, a);
            return true;
        }
        return false;
    }
}
