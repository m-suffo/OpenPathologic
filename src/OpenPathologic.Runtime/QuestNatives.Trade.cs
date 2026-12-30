using System.Globalization;

namespace OpenPathologic.Runtime;

// Barter with a street citizen (ENG-41o). The citizen scripts call DoTrade/0 after the reply that returns 1000 and StopTrade/0 from
// handler 11 of group 0 (confirmed in the imported citizen_alkash). Their goods are the AddItem calls of their start routine.
// A shopkeeper (salesman.bin, ENG-74) trades the same way, for money, and rolls new goods at the first use of each day.
public sealed partial class QuestNatives
{
    private bool TryTradeCall(string name, object?[] a)
    {
        switch (name, a.Length)
        {
            case ("DoTrade", 0):
                if (Actor.IsSalesman && _quests.World.TalkInstead?.Invoke() != null) TalkInsteadOfTrade();
                else _quests.Trade.Open(Actor);
                Record(name);
                return true;
            case ("StopTrade", 0):
                _quests.Trade.End(Actor);
                Record(name);
                return true;
            // The start routine empties sub-container 0 and rolls its goods in (result, item name, container, optional count).
            case ("ClearSubContainer", 1) when (Actor.IsStroller || Actor.IsSalesman) && a[0] is 0:
                Actor.Stock.Clear();
                Record("ClearSubContainer 0");
                return true;
            case ("AddItem", 3 or 4) when (Actor.IsStroller || Actor.IsSalesman) && a[1] is string item && a[2] is 0 && (a.Length == 3 || a[3] is int and > 0):
                int count = a.Length == 4 ? Convert.ToInt32(a[3], CultureInfo.InvariantCulture) : 1;
                Actor.Stock.Add(_quests.World.Inventory?.Catalog.Find(item)?.Name ?? item, count);
                a[0] = true;
                Record(string.Create(CultureInfo.InvariantCulture, $"AddItem stock {item} x{count}"));
                return true;
            default:
                return false;
        }
    }

    // Shopkeepers only talk when the player's reputation is bad (R40 of salesman.bin) and the barman never does: both go straight to the
    // trade. What everybody says takes its place, under the name and the picture of that talk, or for the barman those of the street
    // people with his body (R6018 to R6024 of citizen_dohodyaga.bin). The script has already brought the view near, and ends as after a trade.
    private void TalkInsteadOfTrade()
    {
        Dialogue talk = _quests.Dialogue;
        QuestActor keeper = Actor;
        (int name, int description, string photo) = keeper.ScriptName == "salesman_kabak.bin" ? (503348, 515563, "ui/NPC_Citizen3") : (531556, 531557, "ui/NPC_Citizen1");
        talk.Create();
        talk.Method("SetNPCName", [name]);
        talk.Method("SetNPCDescription", [description]);
        talk.Method("SetPhoto", [photo + ".png"]);
        talk.Method("SetPhoto2", [photo + "_b.png"]);
        _quests.OpenDialogue(keeper);
        talk.Bind((_, _) => true, () =>
        {
            _quests.CloseDialogue();
            _quests.Dispatch(keeper.Handle, 0, 11, ObjectRoom.PlayerHandle);
        });
    }

    // The script of the tavern takes the barman's goods into its own vectors when the player leaves and gives them to the new barman of
    // the next visit (R210, R235 and R255 of scene_kabak_danko). Nothing is ever marked as selected here. ENG-77.
    // The Haruspex's tavern does the same with Andrei, whose talk and trade run in the room: his goods already outlast the visit in his
    // NpcMemory, so for the script he has none (ENG-85).
    private bool TryStockMethod(string name, object? receiver, object?[] a)
    {
        if (receiver is not int handle || _quests.Get(handle) is not { } keeper ||
            !keeper.IsSalesman && (keeper.ScriptName is not { } script || _quests.IsRoomScript?.Invoke(script) != true)) return false;
        IReadOnlyList<ItemAmount> goods = keeper.Stock.Items;
        switch (name, a.Length)
        {
            // Result first and the container last, always 0.
            case ("GetItemCount", 2) when a[1] is 0:
                a[0] = goods.Count;
                return true;
            case ("GetItem", 3) when a[1] is int index && index < goods.Count && a[2] is 0:
                a[0] = new InventoryItem { Name = goods[index].Name };
                return true;
            case ("GetItemAmount", 3) when a[1] is int index && index < goods.Count && a[2] is 0:
                a[0] = goods[index].Count;
                return true;
            case ("IsItemSelected", 3) when a[2] is 0:
                a[0] = false;
                return true;
            case ("RemoveAllItems", 1) when a[0] is 0:
                keeper.Stock.Clear();
                return true;
            case ("AddItem", 4) when a[1] is InventoryItem { Name: { } item } && a[2] is 0 && a[3] is int count and > 0:
                keeper.Stock.Add(item, count);
                a[0] = true;
                return true;
            default:
                return false;
        }
    }
}
