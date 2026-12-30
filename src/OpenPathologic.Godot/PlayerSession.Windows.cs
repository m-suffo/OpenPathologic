using Godot;
using OpenPathologic.Runtime;
using System.Runtime.CompilerServices;

namespace OpenPathologic.Godot;

// The windows over the game: which one is open, the keys that open and close them, and the ones a script asks for.
internal sealed partial class PlayerSession
{
    // Every visit to a house makes a room: what was seen of one goes with it.
    private sealed class Seen
    {
        internal int Requests { get; set; }
        internal int Windows { get; set; }
    }

    private readonly ConditionalWeakTable<ObjectRoom, Seen> _seen = [];
    private RoomPlayer? _frozen;
    private Input.MouseModeEnum _previousMouse;

    // Windows that no key of the player opens or closes.
    private bool IsModal => Scope.Visible || Repair.Visible;

    /// <summary>Whether the inventory, the diary, the character sheet, the people list or the sleep window is open. A game is not saved while one is.</summary>
    internal bool HasOpenWindow => HasWindowBesides(null);

    // Whether a window other than the given one is open: each window opens only over the ones it replaces.
    private bool HasWindowBesides(Node? own) => Window.Visible || IsModal || Items.Visible && own != Items || Character.Visible && own != Character ||
        People.Visible && own != People || Journal?.Visible == true && own != Journal;

    // ENG-43m: a script's Barter on a corpse asks for its stock; it opens in the container window, as a piece of furniture does.
    // The request is dropped when another window is up (the player cannot have used the body then).
    private void ShowLoot()
    {
        if (_quests?.TakeLootRequest() is not { } loot || Window.Visible || IsOver || Journal?.Visible == true || Items.IsTrading) return;
        GD.Print($"corpse_loot actor={loot.Name} items={string.Join(',', loot.Items.Select(i => $"{i.Name}:{i.Count}"))}");
        if (!Items.Visible) ToggleInventory();
        Items.ShowContainer(loot);
    }

    // ENG-41o: a citizen's DoTrade opens the barter panel in the inventory window; a script that ends the trade closes it.
    private void ShowTrade(QuestTrade trade)
    {
        if (trade.IsOpen && Items.Trade != trade && !Window.Visible && !IsOver && Journal?.Visible != true)
        {
            if (!Items.Visible)
            {
                FreezeForDeal();
                Items.Open();
            }
            Items.ShowTrade(trade);
        }
        else if (!trade.IsOpen && Items.Trade == trade) Items.Close();
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        // At the end of the change the player gets the controls and the mouse back, whatever is open by then.
        if (IsOver || GetParent() is RoomView { IsChangingScene: true }) return;
        // The view of a camera sequence is not at the player's eyes: a window opened then would not stop him.
        if (_quests?.IsWaitingForCamera == true && !HasOpenWindow) return;
        Key page = KeyMap.IsPressed(@event, KeyMap.Diary) ? Key.J : KeyMap.IsPressed(@event, KeyMap.Map) ? Key.M : KeyMap.IsPressed(@event, KeyMap.Message) ? Key.L :
            Journal?.Visible == true && IsEscape(@event) ? Key.Escape : Key.None;
        if (Journal != null && page != Key.None &&
            !HasWindowBesides(Journal) && (Journal.Visible || Input.MouseMode == Input.MouseModeEnum.Captured))
        {
            ToggleJournal(page);
            GetViewport().SetInputAsHandled();
            return;
        }
        if (Journal?.Visible == true) return;
        // init.cfg: "holster" puts the weapon away or takes it out, "shoot" strikes and "altshoot" is the second action; "reload" loads.
        if (Hands != null && !HasOpenWindow && Input.MouseMode == Input.MouseModeEnum.Captured)
        {
            if (KeyMap.IsPressed(@event, KeyMap.Holster)) Hands.Toggle();
            else if (KeyMap.IsPressed(@event, KeyMap.HandCombat)) Hands.ToggleBare();
            else if (KeyMap.IsPressed(@event, KeyMap.Shoot)) Hands.Strike();
            else if (KeyMap.IsPressed(@event, KeyMap.AltShoot) || KeyMap.IsPressed(@event, KeyMap.Reload)) Hands.Second();
        }
        // The key to use things picks up a stack the player left on the ground (ENG-43s, provisional); before the room's own use of the key.
        if (KeyMap.IsPressed(@event, KeyMap.Use) && Input.MouseMode == Input.MouseModeEnum.Captured &&
            !HasOpenWindow && GetParent() is not RoomView { DialogueUi: { Visible: true } } && PickUpAimed())
        {
            GetViewport().SetInputAsHandled();
            return;
        }
        // Escape closes the sheet in the window itself.
        if (KeyMap.IsPressed(@event, KeyMap.Stats) &&
            (Character.Visible || Input.MouseMode == Input.MouseModeEnum.Captured))
        {
            ToggleCharacter();
            GetViewport().SetInputAsHandled();
            return;
        }
        if (KeyMap.IsPressed(@event, KeyMap.Flashlight) &&
            Input.MouseMode == Input.MouseModeEnum.Captured && !HasOpenWindow)
            ToggleLantern();
        if (KeyMap.IsPressed(@event, KeyMap.Finder) && !HasOpenWindow && Input.MouseMode == Input.MouseModeEnum.Captured) ToggleFinder();
        if (KeyMap.IsPressed(@event, KeyMap.People) && (People.Visible || !HasOpenWindow && Input.MouseMode == Input.MouseModeEnum.Captured))
        {
            TogglePeople();
            GetViewport().SetInputAsHandled();
            return;
        }
        // The window closes with the same key or Escape; the sleep window has its own.
        if (!HasWindowBesides(Items) &&
            (KeyMap.IsPressed(@event, KeyMap.Inventory) || IsEscape(@event) && Items.Visible) &&
            (Items.Visible || Input.MouseMode == Input.MouseModeEnum.Captured))
        {
            ToggleInventory();
            // Or the same Escape reaches the player, who frees the mouse with it.
            GetViewport().SetInputAsHandled();
        }
    }

    private static bool IsEscape(InputEvent input) => input is InputEventKey { PhysicalKeycode: Key.Escape, Pressed: true, Echo: false };

    /// <summary>Opens the inventory window, or closes it. Opening frees the mouse and stops the player, as the sleep window does.</summary>
    internal void ToggleInventory()
    {
        if (IsOver || HasWindowBesides(Items)) return;
        if (Items.Visible)
        {
            Items.Close();
            return;
        }
        FreezeForWindow();
        Items.Open();
    }

    internal void ToggleJournal(Key key)
    {
        if (Journal == null || HasWindowBesides(Journal)) return;
        if (Journal.Visible && (key == Key.Escape || Journal.IsMap == (key == Key.M) && Journal.IsLetters == (key == Key.L)))
        {
            Journal.Close();
            OnWindowClosed();
            return;
        }
        if (!Journal.Visible) FreezeForWindow();
        Journal.Open(key == Key.M, key == Key.L);
    }

    /// <summary>Opens the character sheet, or closes it. Opening frees the mouse and stops the player, as the inventory does.</summary>
    internal void ToggleCharacter()
    {
        if (IsOver || HasWindowBesides(Character)) return;
        if (Character.Visible)
        {
            Character.Close();
            return;
        }
        FreezeForWindow();
        Character.Open();
    }

    /// <summary>Opens the list of known people, replacing the character sheet when that is open (the player stays frozen).
    /// Ignored while another window is open.</summary>
    internal void OpenPeople()
    {
        if (IsOver || HasWindowBesides(Character)) return;
        if (Character.Visible) Character.Visible = false;
        else FreezeForWindow();
        People.Open();
    }

    /// <summary>Opens the list of known people, or closes it.</summary>
    internal void TogglePeople()
    {
        if (People.Visible) People.Close();
        else OpenPeople();
    }

    /// <summary>Opens the microscope, replacing the character sheet when that is open. Ignored while another window is open.</summary>
    internal void OpenScope()
    {
        if (IsOver || HasWindowBesides(Character)) return;
        if (Character.Visible) Character.Visible = false;
        else FreezeForWindow();
        Scope.Open();
    }

    /// <summary>Playtest tool (<see cref="DevTools"/>): closes the map and stands the player on the ground at the
    /// clicked town point, keeping the facing. Only in the town; elsewhere, or with no ground below, it says so and does nothing.</summary>
    internal void TeleportToMapPoint(Vector2 town)
    {
#if IMPORTED_SCENE
        RoomPlayer? player = GetParent() is RoomView view ? view.TownPlayer : GetViewport().GetCamera3D()?.GetParent() as RoomPlayer;
        if (player == null)
        {
            Hud.ShowUpdate("Teleport: solo en el pueblo");
            return;
        }
        Vector3 target = RoomGeometry.PositionMeters(new System.Numerics.Vector3(town.X, 0, town.Y));
        using var ray = PhysicsRayQueryParameters3D.Create(target with { Y = 400 }, target with { Y = -200 }, RoomGeometry.SolidLayers);
        using var hit = player.GetWorld3D().DirectSpaceState.IntersectRay(ray);
        if (hit.Count == 0)
        {
            Hud.ShowUpdate("Teleport: fuera del mapa");
            return;
        }
        Journal?.Close();
        OnWindowClosed();
        player.GlobalPosition = hit["position"].AsVector3();
        player.Velocity = Vector3.Zero;
        GD.Print(string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"map_teleport x={player.GlobalPosition.X} z={player.GlobalPosition.Z} y={player.GlobalPosition.Y}"));
#endif
    }

    private void FreezeForWindow()
    {
        if (GetParent() is RoomView { DialogueUi: { } talk }) talk.Settle();
        // A dialogue that shows the map already stopped the player, and stays when the map closes.
        _frozen = GetViewport().GetCamera3D()?.GetParent() is RoomPlayer { ProcessMode: not ProcessModeEnum.Disabled } player ? player : null;
        if (_frozen != null) _frozen.ProcessMode = ProcessModeEnum.Disabled;
        _previousMouse = Input.MouseMode;
        Input.MouseMode = Input.MouseModeEnum.Visible;
    }

    // The talk that led here ends with the freeze, and whoever trades stands as before it: he goes on from how he was seen.
    private void FreezeForDeal()
    {
        HeadLook? head = null;
        if (_quests is { } quests && (quests.Trade.Actor ?? quests.Repair.Actor) is { } actor)
            head = GetTree().GetNodesInGroup(nameof(QuestActors)).OfType<QuestActors>().Select(each => each.HeadLookOf(actor.Handle)).FirstOrDefault(each => each != null);
        else if (_quests?.Trade.Name is { } name) head = HeadLook.Of(GetParent(), name);
        var figure = head?.GetSkeleton()?.GetParent() as Node3D;
        Basis seen = figure?.GlobalBasis ?? Basis.Identity;
        FreezeForWindow();
        if (head != null && figure != null && GetViewport().GetCamera3D()?.GetParent() is RoomPlayer player) Deal.Begin(figure, head, player.Eyes, seen);
    }

    private bool Sneaking() => !HasWindowBesides(Journal) && Input.MouseMode == Input.MouseModeEnum.Captured &&
        KeyMap.IsHeld(KeyMap.Sneak);

    /// <summary>Call after a use: opens the sleep window when the bed's script asked for sleep mode in this room.</summary>
    internal void AfterUse(ObjectRoom room)
    {
        ArgumentNullException.ThrowIfNull(room);
        Seen seen = _seen.GetOrCreateValue(room);
        bool asked = false;
        for (int i = seen.Requests; i < room.Requests.Count; i++)
            asked |= room.Requests[i].Contains("ActivateSleepMode", StringComparison.Ordinal);
        seen.Requests = room.Requests.Count;
        if (asked && !Window.Visible) OpenWindow();
        // ShowWindow: the windows scripts asked for since the last use, caught up from the room's list.
        int shown = seen.Windows;
        seen.Windows = room.WindowRequests.Count;
        for (int i = shown; i < room.WindowRequests.Count; i++) ShowWindow(room.WindowRequests[i]);
    }

    /// <summary>Opens the window a script named with <c>ShowWindow</c>. Only <c>people.xml</c> and <c>microscope.xml</c> are built so far;
    /// others are logged.</summary>
    internal void ShowWindow(string name)
    {
        if (name.Equals("people.xml", StringComparison.OrdinalIgnoreCase)) OpenPeople();
        else if (name.Equals(Microscope.WindowName, StringComparison.OrdinalIgnoreCase)) OpenScope();
        else GD.Print($"show_window unsupported name={name}");
    }

    internal void OpenWindow()
    {
        FreezeForWindow();
        Window.Open(_clock);
    }

    private void OnWindowClosed()
    {
        if (_frozen != null && IsInstanceValid(_frozen)) _frozen.ProcessMode = ProcessModeEnum.Inherit;
        _frozen = null;
        Input.MouseMode = _previousMouse;
        Refresh();
    }
}
