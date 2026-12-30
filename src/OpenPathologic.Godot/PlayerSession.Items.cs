using Godot;
using OpenPathologic.Runtime;

namespace OpenPathologic.Godot;

// What the player does with items: use and equip them, and leave them on the ground.
internal sealed partial class PlayerSession
{
    private ItemUse? _itemUse;
    private ScriptHost? _itemHost;
    private readonly List<string> _itemSounds = [];
    private readonly Node3D _groundHolder = new() { Name = "GroundItems" };
    private readonly Dictionary<int, (GroundItem Item, MeshInstance3D Model)> _groundModels = [];

    private Inventory? _syncedInventory;
    private string? _syncedScene;
    private long _syncedGroundVersion;

    // Items lie on the floor, so the ray down at them is longer than the reach for doors and people.
    internal const float GroundReachMeters = 2.5f;

    /// <summary>The objects shown for the stacks on the ground of the scene the player is in. PROVISIONAL (ENG-43s).</summary>
    internal IEnumerable<MeshInstance3D> GroundModels => _groundModels.Values.Select(entry => entry.Model);

    /// <summary>Leaves the whole stack of an item on the floor in front of the player. PROVISIONAL (ENG-43s, 2026-12-22: no
    /// evidence in Classic HD). Kerosene drops too (2026-12-29); a lit lantern then burns out its current unit. False for
    /// money, items not carried, a dead player or a pile of too many stacks.</summary>
    internal bool DropToGround(string name)
    {
        if (IsOver || State.Health <= 0 || GetViewport().GetCamera3D() is not { } camera) return false;
        Vector3 spot = RoomItems.FloorAhead(camera, 1.0f);
        if (Inventory.Drop(name, CurrentScene, new System.Numerics.Vector3(spot.X, spot.Y, spot.Z)) is not { } item) return false;
        GD.Print($"ground_drop id={item.Id} item={item.Stack.Name} count={item.Stack.Count} scene={item.Scene} position_m={spot}");
        Refresh();
        SyncGround();
        return true;
    }

    /// <summary>Takes back the stack on the ground that the camera looks at, whole. PROVISIONAL (ENG-43s). True when there was one
    /// to act on; the stack stays, with a line on the HUD, when the inventory has no room for it.</summary>
    internal bool PickUpAimed()
    {
        if (GetViewport().GetCamera3D() is not { } camera || RoomItems.AimedGround(camera, GroundReachMeters) is not int id ||
            Inventory.Ground.Find(id) is not { } item) return false;
        if (Inventory.PickUp(id)) GD.Print($"ground_pickup id={id} item={item.Stack.Name} count={item.Stack.Count}");
        else ShowNoRoom(item.Stack.Name);
        Refresh();
        SyncGround();
        return true;
    }

    // Shows one object per stack lying in the scene the player is in, and none for other scenes.
    private void SyncGround()
    {
        if (_directory.Length == 0) return;
        Inventory inventory = Inventory;
        string scene = CurrentScene;
        long version = inventory.Ground.Version;
        if (inventory == _syncedInventory && scene == _syncedScene && version == _syncedGroundVersion) return;
        _syncedInventory = null; // Retry even if a partial sync fails and the scene changes back.
        var here = inventory.Ground.In(scene).ToDictionary(item => item.Id);
        foreach (int id in _groundModels.Keys.ToList())
        {
            if (here.TryGetValue(id, out GroundItem? now) && now == _groundModels[id].Item) continue;
            MeshInstance3D old = _groundModels[id].Model;
            _groundHolder.RemoveChild(old);
            old.QueueFree();
            _groundModels.Remove(id);
        }
        foreach (GroundItem item in here.Values.Where(item => !_groundModels.ContainsKey(item.Id)))
        {
            MeshInstance3D model = RoomItems.BuildGround(_directory, item, out bool marker);
            _groundHolder.AddChild(model);
            _groundModels.Add(item.Id, (item, model));
            GD.Print($"ground_item id={item.Id} item={item.Stack.Name} count={item.Stack.Count} scene={item.Scene} model={(marker ? "marker" : "inv_" + item.Stack.Name)} " +
                $"position_m={model.Position}");
        }
        _syncedInventory = inventory;
        _syncedScene = scene;
        _syncedGroundVersion = version;
    }

    /// <summary>Sound files the item scripts played, in order (the Ogg entry of Sounds.vfs).</summary>
    internal IReadOnlyList<string> ItemSounds => _itemSounds;

    /// <summary>Equips an item, or takes it off when it was equipped (right click on a weapon or clothes). The clothes' <c>OnSelect</c>
    /// scripts are not run: they wait on game time and are not flat (ENG-43c). False when the player is dead or nothing changed.</summary>
    internal bool ToggleEquipped(string name)
    {
        if (IsOver || State.Health <= 0 || !Gear.ToggleEquipped(Inventory, name)) return false;
        Refresh();
        return true;
    }

    /// <summary>The item scripts of this session: the instant ones and those that go on over game hours. A save reads and restores
    /// the running ones (ENG-43p).</summary>
    internal ItemUse Effects => _itemUse ??= new ItemUse(Inventory, (code, values) => _quests?.WindowMessages.Send(code, values)) { SoundRequested = PlayItemSound, RumbleRequested = Gamepad.Rumble };

    /// <summary>The compiled use script of an item by name, for a load to start a saved effect again; null without the import or script.</summary>
    internal Func<ScriptHost, ItemUse, ObjectScript>? UseScriptOf(string name)
    {
#if IMPORTED_SCENE
        return Inventory.Catalog.Find(name)?.UseScript is { } script && Imported.Items.TryGetValue(script, out var create) ? create : null;
#else
        return null;
#endif
    }

    /// <summary>Whether the item has an <c>OnUse</c> script in the local import. Without the import nothing is usable.</summary>
    internal bool CanUse(string name)
    {
#if IMPORTED_SCENE
        return Inventory.Catalog.Find(name)?.UseScript is { } script && Imported.Items.ContainsKey(script);
#else
        return false;
#endif
    }

    /// <summary>Uses one unit of an item through its imported script (the effect comes from that script, never from this code).
    /// False when the item is not usable, the player has none, or the player is dead.</summary>
    internal bool UseItem(string name)
    {
#if IMPORTED_SCENE
        if (!CanUse(name) || IsOver || State.Health <= 0) return false;
        if (_itemHost == null)
        {
            _itemHost = new ScriptHost(_clock, _ => { });
            _itemHost.WindowMessageSent += code => _quests?.WindowMessages.Send(code);
        }
        bool used = Effects.TryUse(name, Imported.Items[Inventory.Catalog.Find(name)!.UseScript!], _itemHost);
        if (used) Refresh();
        return used;
#else
        return false;
#endif
    }

    // The player's sound table (player_sounds_man.xml) maps eat and drink to eat.ogg and drink.ogg; the loaded tables do not
    // include it, so the file is taken by the key's own name (hypothesis for the other keys).
    private void PlayItemSound(string key)
    {
        string file = key + ".ogg";
        using SoundBank bank = SoundBank.Open(_directory);
        if (!bank.HasFile(file)) return;
        long budget = 1024 * 1024;
        var player = new AudioStreamPlayer { Stream = bank.LoadFile(file, ref budget), Bus = GameSettings.SoundsBus };
        AddChild(player);
        player.Finished += player.QueueFree;
        player.Play();
        _itemSounds.Add(file);
    }

    /// <summary>Item scripts still running in game time (a tincture or a vaccine that has not run out).</summary>
    internal int ItemEffectsRunning => _itemUse?.Pending ?? 0;
}
