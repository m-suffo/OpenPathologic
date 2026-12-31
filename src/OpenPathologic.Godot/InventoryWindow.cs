using Godot;
using OpenPathologic.Runtime;
using System.Globalization;
using System.Xml.Linq;

namespace OpenPathologic.Godot;

/// <summary>The inventory window. With a container open it is the original bar of <c>inventory_base_1920x1080.xml</c> (five tabs by
/// item <c>Category</c>, twelve slots, money and clock) under the four slots of <c>container_1920x1080.xml</c>, both drawn from the
/// forms (1920×1080 design units, scaled by height) and compared with Classic HD captures 21 and 22. Clicks follow
/// <c>ui_container.bin</c>. With nothing else open it shows <see cref="InventoryBag"/>. Not thread-safe.</summary>
internal sealed partial class InventoryWindow : CanvasLayer
{
    private const int SlotCount = 12;
    private static readonly string[] TabForms = ["button_weapon", "button_clothes", "button_medcine", "button_food", "button_other"];
    private readonly PlayerArt _art;
    private readonly Inventory _inventory;
    private readonly IReadOnlyDictionary<int, string> _texts;
    private readonly Control _canvas = new();
    private readonly TextureRect[] _tabs = new TextureRect[TabForms.Length];
    private readonly ItemPicture[] _icons = new ItemPicture[SlotCount];
    private readonly Label[] _counts = new Label[SlotCount];
    private readonly Label _money = new() { VerticalAlignment = VerticalAlignment.Bottom, MouseFilter = Control.MouseFilterEnum.Ignore };
    private readonly Label _time = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        MouseFilter = Control.MouseFilterEnum.Ignore
    };
    private readonly string?[] _slotNames = new string?[SlotCount];
    private readonly TextureRect[] _marks = new TextureRect[SlotCount];
    private readonly AtlasTexture?[] _selectedImages = new AtlasTexture?[SlotCount];
    private readonly AtlasTexture?[] _disabledImages = new AtlasTexture?[SlotCount];
    private readonly TextureRect _ghost = new()
    {
        Visible = false,
        MouseFilter = Control.MouseFilterEnum.Ignore,
        Modulate = new Color(1, 1, 1, 0.75f),
        ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
        StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered
    };
    private const float DragThreshold = 6;
    // Read from the forms: the interface mod's are twice as large as the original's (ENG-180).
    private Rect2 _barArea;
    private Rect2 _trackArea;
    // Ours, small and under the row: the keys of an open container, or for a moment what did not fit.
    private readonly Label _foot = new() { HorizontalAlignment = HorizontalAlignment.Center, MouseFilter = Control.MouseFilterEnum.Ignore };
    private const double FullSeconds = 3;
    private string? _full;
    private double _fullSeconds;
    private int _hover = -1;
    private int _dropSlot = -1;
    private Drag? _press;
    private int _tab = -1;
    private readonly Control _slotsPanel = new() { Visible = false, MouseFilter = Control.MouseFilterEnum.Ignore };
    private readonly List<ItemPicture> _stockIcons = [];
    private readonly List<Label> _stockCounts = [];
    private readonly TextureRect _slider = new()
    {
        Visible = false,
        ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
        StretchMode = TextureRect.StretchModeEnum.Scale,
        MouseFilter = Control.MouseFilterEnum.Ignore
    };
    private int _stockOffset;
    private ItemContainer? _stock;
    private QuestTrade? _trade;
    private readonly TradeWindow _barter;
    // The original bar and its list (containers and trade use them) and the bag view shown when only the inventory is open.
    private readonly Control _bar = new() { MouseFilter = Control.MouseFilterEnum.Ignore };
    private readonly InventoryBag _bag;

    internal InventoryWindow(PlayerArt art, Inventory inventory, IReadOnlyDictionary<int, string> texts, Protagonist hero)
    {
        _art = art;
        _inventory = inventory;
        _texts = texts;
        Layer = 20;
        Visible = false;
        AddChild(_canvas);
        _canvas.AddChild(_bar);
        BuildBar();
        BuildContainerSlots();
        _bag = new InventoryBag(this, art, inventory, hero) { Visible = false };
        _canvas.AddChild(_bag);
        _canvas.AddChild(_ghost);
        // The barter window (trade_1920x1080.xml) covers the whole screen above the inventory.
        _barter = new TradeWindow(art, inventory, Tip, Close, () => Refresh());
        _canvas.AddChild(_barter);
        Select(4);
    }

    // The frame, tabs, slots, money and clock of inventory_base_1920x1080.xml, in the order of the form.
    private void BuildBar()
    {
        _canvas.Theme = ItemPicture.TooltipTheme();
        foreach (XElement part in _art.Form("inventory_base_1920x1080.xml").Descendants("form"))
        {
            string name = (string?)part.Attribute("name") ?? string.Empty;
            // The two "dummy" pieces lie beyond the sides of a 16:9 screen.
            if (name.StartsWith("dummy", StringComparison.Ordinal)) continue;
            var rect = new Rect2(Number(part, "x"), Number(part, "y"), Number(part, "w"), Number(part, "h"));
            if (StateImage(part, "default") is { } image) PlaceIn(_bar, Picture(image, _art), rect);
            // The bar goes from the panel with the tabs down to the edge of the screen.
            if (name == "panel") _barArea = new Rect2(rect.Position, new Vector2(rect.Size.X, 1080 - rect.Position.Y));
            int tab = Array.IndexOf(TabForms, name);
            if (tab >= 0) AddTab(part, rect, tab);
            else if (name.StartsWith("slot", StringComparison.Ordinal)) AddSlot(part, rect, int.Parse(name.AsSpan(4), CultureInfo.InvariantCulture) - 1);
            else if (name == "money")
            {
                if (StateImage(part, "money") is { } coins)
                {
                    TextureRect picture = Picture(coins, _art);
                    picture.StretchMode = TextureRect.StretchModeEnum.Keep;
                    PlaceIn(_bar, picture, new Rect2(rect.Position + Vector2.One, rect.Size));
                }
                _money.AddThemeFontSizeOverride("font_size", FontSize(part));
                PlaceIn(_bar, _money, rect.Grow(-CountMargin));
            }
            else if (name == "time")
            {
                _time.AddThemeFontSizeOverride("font_size", FontSize(part));
                PlaceIn(_bar, _time, rect);
            }
        }
    }

    private const float CountMargin = 6;

    private static int FontSize(XElement part) =>
        int.TryParse((string?)part.Element("font")?.Attribute("size"), NumberStyles.None, CultureInfo.InvariantCulture, out int size) ? size : 18;

    private static TextureRect Picture(XElement image, PlayerArt art) => new()
    {
        Texture = art.Slice(image),
        ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
        StretchMode = TextureRect.StretchModeEnum.Scale,
        MouseFilter = Control.MouseFilterEnum.Ignore
    };

    private void AddTab(XElement part, Rect2 rect, int tab)
    {
        // The pressed look covers the blank button; the word is a picture of its own on top.
        _tabs[tab] = StateImage(part, "pressed") is { } pressed ? Picture(pressed, _art) : new TextureRect();
        PlaceIn(_bar, _tabs[tab], rect);
        if (StateImage(part, "text") is { } text) PlaceIn(_bar, Picture(text, _art), rect);
        var area = new Control { MouseFilter = Control.MouseFilterEnum.Stop };
        area.GuiInput += input =>
        {
            if (input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left }) Select(tab);
        };
        PlaceIn(_bar, area, rect);
    }

    private void AddSlot(XElement part, Rect2 rect, int slot)
    {
        _selectedImages[slot] = StateImage(part, "selected") is { } picked ? _art.Slice(picked) : null;
        _disabledImages[slot] = StateImage(part, "disabled") is { } off ? _art.Slice(off) : null;
        // The selected picture is the slot's background in ui_inv_slot.bin: it goes under the item.
        _marks[slot] = new TextureRect
        {
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.Scale,
            MouseFilter = Control.MouseFilterEnum.Ignore,
            Visible = false
        };
        PlaceIn(_bar, _marks[slot], rect);
        _icons[slot] = new ItemPicture(_art)
        {
            StretchMode = TextureRect.StretchModeEnum.Keep,
            MouseFilter = Control.MouseFilterEnum.Pass
        };
        // A left click passes one unit to the open container (ui_container.bin). Ours, not the original's: right click uses the item,
        // and dragging moves the whole stack (ENG-43d).
        _icons[slot].GuiInput += input => SlotInput(false, slot, input);
        _icons[slot].MouseEntered += () => SetHover(slot);
        _icons[slot].MouseExited += () => { if (_hover == slot) SetHover(-1); };
        PlaceIn(_bar, _icons[slot], rect);
        _counts[slot] = new Label { VerticalAlignment = VerticalAlignment.Bottom, MouseFilter = Control.MouseFilterEnum.Ignore };
        _counts[slot].AddThemeFontSizeOverride("font_size", FontSize(part));
        PlaceIn(_bar, _counts[slot], rect.Grow(-CountMargin));
    }

    /// <summary>Raised when the window is closed by its own key; the session restores the mouse and the player.</summary>
    internal event Action? Closed;

    /// <summary>The selected tab, 0 to 4 (the item category).</summary>
    internal int Tab => _tab;

    /// <summary>The item rows of the selected tab, "NAME x3".</summary>
    internal IReadOnlyList<string> Rows { get; private set; } = [];

    /// <summary>Rows of every tab, for checks.</summary>
    internal IEnumerable<string> AllRows => Enumerable.Range(0, TabForms.Length).SelectMany(Describe);

    /// <summary>The money slot text.</summary>
    internal string MoneyText => _money.Text;

    /// <summary>How many slots show an icon.</summary>
    internal int FilledSlots => _icons.Count(icon => icon.Texture != null);

    /// <summary>The count shown in a slot, empty for a single item.</summary>
    internal string SlotText(int slot) => _counts[slot].Text;

    /// <summary>Uses one unit of an item by name and reports whether it was used. Set by the session; null leaves every item unusable.</summary>
    internal Func<string, bool>? UseItem { get; set; }

    /// <summary>Whether an item has a use script the session can run. Set by the session.</summary>
    internal Func<string, bool>? CanUse { get; set; }

    /// <summary>Whether an item can be worn or wielded, and whether it is now. Set by the session (ENG-43c).</summary>
    internal Func<string, bool>? CanEquip { get; set; }

    /// <summary>Whether an item is equipped. Set by the session.</summary>
    internal Func<string, bool>? IsEquipped { get; set; }

    /// <summary>The condition of something the player carries, from 100 to 0.</summary>
    internal Func<string, int>? ConditionOf { get; set; }

    /// <summary>Equips the item, or takes it off when it was equipped, and reports whether anything changed. Set by the session.</summary>
    internal Func<string, bool>? EquipItem { get; set; }

    /// <summary>Leaves the whole stack of the item on the ground and reports whether it did. Set by the session (ENG-43s, provisional).</summary>
    internal Func<string, bool>? DropItem { get; set; }

    /// <summary>The clock text the bag view shows, as the HUD has it. Set by the session.</summary>
    internal Func<string>? TimeText { get; set; }

    /// <summary>The bag view: what key I shows while no container or trade is open (our design, 2026-12-22).</summary>
    internal InventoryBag Bag => _bag;

    /// <summary>Whether the original bar is showing (a container or a trade is open) instead of the bag view.</summary>
    internal bool BarVisible => _bar.Visible;

    /// <summary>The item name shown in a slot, or null when the slot is empty.</summary>
    internal string? SlotItem(int slot) => _slotNames[slot];

    /// <summary>Uses the item of a slot (right click), or equips it when it has no use script (hypothesis, ENG-43c: weapons and
    /// clothes have no <c>OnUse</c>, so the same click is free for them), and redraws the counts. False when the slot is empty or
    /// the item can neither be used nor equipped.</summary>
    internal bool UseSlot(int slot) => _slotNames[slot] is { } name && UseOrEquip(name);

    /// <summary>Uses one unit of the item, or equips it (or takes it off) when it has no use script, and redraws. False when it can
    /// be neither.</summary>
    internal bool UseOrEquip(string name)
    {
        bool done = CanUse?.Invoke(name) != true && CanEquip?.Invoke(name) == true ? EquipItem?.Invoke(name) == true : UseItem?.Invoke(name) == true;
        if (!done) return false;
        Refresh();
        return true;
    }

    /// <summary>What the last drag did: <c>move</c> (reordered in the tab), <c>put</c> (into the container), <c>take</c> (out of it),
    /// <c>drop</c> (an inventory stack let go away from the window: it lies on the ground, ENG-43s, provisional), <c>cancel</c> (nothing
    /// changed) or <c>cancel:outside</c> (let go away from the window and nothing was dropped: a container stack, money or an item the
    /// host refuses). Null before the first drag.</summary>
    internal string? LastDrop { get; private set; }

    /// <summary>Whether a stack is being dragged now.</summary>
    internal bool IsDragging => _press is { Active: true };

    /// <summary>The slot rectangle in the 1920x1080 design space: an inventory slot or a container slot.</summary>
    internal Rect2 SlotRect(bool stock, int slot) => stock ? new Rect2(_stockIcons[slot].Position, _stockIcons[slot].Size)
        : new Rect2(_icons[slot].Position, _icons[slot].Size);

    /// <summary>The state image a slot shows, after the form: <c>selected</c> (pointer over a stack, the target of a drag, or equipped),
    /// <c>disabled</c> (a dragged container stack that would not fit in the inventory) or <c>default</c>.</summary>
    internal string SlotState(int slot)
    {
        if (_press is { Active: true, Refused: true }) return "disabled";
        bool equipped = _slotNames[slot] is { } name && IsEquipped?.Invoke(name) == true;
        bool over = _press is { Active: true } ? slot == _dropSlot : slot == _hover && _slotNames[slot] != null;
        return equipped || over || _full != null && _slotNames[slot] == _full ? "selected" : "default";
    }

    /// <summary>The small line under an open container.</summary>
    internal string Foot => _foot.IsVisibleInTree() ? _foot.Text : "";

    // Shows where an item that did not fit would go: its tab, with the units already there marked.
    private void ShowFull(string name)
    {
        if (_inventory.Catalog.Find(name) is not { } item) return;
        (_full, _fullSeconds) = (item.Name, FullSeconds);
        if (item.Category is >= 0 and < 5 and int tab) Select(tab);
        WriteFoot();
    }

    private void WriteFoot()
    {
        if (_full is { } name && _inventory.Catalog.Find(name) is { } item)
        {
            _foot.Text = $"You cannot carry more: {TitleOf(item)}  ({_inventory.Count(name)} of {item.MaxCount})";
            return;
        }
        string close = Gamepad.IsInUse ? "B" : KeyMap.FirstName(KeyMap.Use) is { Length: > 0 } use ? use : "Esc";
        _foot.Text = $"Close  [{close}]      Take all  [{(Gamepad.IsInUse ? Gamepad.NameOf(KeyMap.Reload) : "Q")}]";
    }

    /// <summary>Takes all that fits. An emptied container closes; otherwise the first item left shows why.</summary>
    internal void TakeAll()
    {
        if (_stock is not { } stock) return;
        _full = null;
        stock.TakeAll();
        Refresh();
        if (stock.Items.Count == 0)
        {
            Close();
            return;
        }
        ShowContainer(stock);
        ShowFull(stock.Items[0].Name);
    }

    /// <summary>Feeds the mouse events of a slot, in the slot's own coordinates (what <c>GuiInput</c> gives): a left click without
    /// movement passes one unit to or from the open container, the same press moved past a threshold drags the whole stack, and the right click uses or equips an inventory item.</summary>
    internal void SlotInput(bool stock, int slot, InputEvent input)
    {
        Vector2 origin = SlotRect(stock, slot).Position;
        switch (input)
        {
            case InputEventMouseButton { ButtonIndex: MouseButton.Right, Pressed: true } when !stock:
                UseSlot(slot);
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true } press:
                _press = new Drag(stock, slot, origin + press.Position);
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.Left } release when _press is { } held:
                _press = null;
                _ghost.Visible = false;
                _dropSlot = -1;
                if (held.Active) Drop(held, origin + release.Position);
                else if (held.Stock) TakeSlot(held.Slot);
                else PutSlot(held.Slot);
                UpdateMarks();
                break;
            case InputEventMouseMotion { } motion when _press is { } moving && motion.ButtonMask.HasFlag(MouseButtonMask.Left):
                Vector2 point = origin + motion.Position;
                if (!moving.Active && point.DistanceTo(moving.Start) > DragThreshold) BeginDrag(moving);
                if (!moving.Active) break;
                _ghost.Position = point - _ghost.Size / 2;
                _dropSlot = SlotAt(point);
                UpdateMarks();
                break;
        }
    }

    private void BeginDrag(Drag drag)
    {
        TextureRect icon = drag.Stock ? _stockIcons[drag.Slot] : _icons[drag.Slot];
        if (icon.Texture == null) return;
        if (drag.Stock && _stock != null && StockStack(drag.Slot) is { } stack && _inventory.Catalog.Find(stack.Name) is { } item)
            drag.Refused = (long)_inventory.Count(item.Name) + stack.Count > item.MaxCount;
        else if (!drag.Stock && _slotNames[drag.Slot] == null) return;
        drag.Active = true;
        _ghost.Texture = icon.Texture;
        _ghost.Size = icon.Size;
        _ghost.Visible = true;
    }

    private ItemAmount? StockStack(int slot) => _stock != null && slot >= 0 && _stockOffset + slot < _stock.Items.Count ? _stock.Items[_stockOffset + slot] : null;

    // The inventory slot under a point of the design space, or -1.
    private int SlotAt(Vector2 point)
    {
        for (int i = 0; i < SlotCount; i++)
            if (SlotRect(false, i).HasPoint(point)) return i;
        return -1;
    }

    // The container area: every slot of its form with a margin. Empty without an open container.
    private Rect2? StockArea()
    {
        if (_stock == null || !_slotsPanel.Visible || _stockIcons.Count == 0) return null;
        Rect2 area = SlotRect(true, 0);
        for (int i = 1; i < _stockIcons.Count; i++) area = area.Merge(SlotRect(true, i));
        return area.Grow(20);
    }

    private void Drop(Drag drag, Vector2 point)
    {
        Rect2? stockArea = StockArea();
        if (drag.Stock)
        {
            if (SlotAt(point) >= 0 || _barArea.HasPoint(point)) LastDrop = TakeStack(drag.Slot) ? "take" : "cancel";
            else LastDrop = _barArea.HasPoint(point) || stockArea?.HasPoint(point) == true ? "cancel" : "cancel:outside";
            return;
        }
        int target = SlotAt(point);
        if (target >= 0)
        {
            // Hypothesis: dropping on a slot takes its place in the tab (the stack that was there shifts); on an empty slot goes last.
            var tab = _inventory.Stacks.Where(stack => _inventory.Catalog.Find(stack.Name)?.Category == _tab).ToList();
            string? before = target < tab.Count ? tab[target].Name : null;
            if (target != drag.Slot && _slotNames[drag.Slot] is { } name && _inventory.Move(name, before))
            {
                Refresh();
                LastDrop = "move";
            }
            else LastDrop = "cancel";
        }
        else if (stockArea?.HasPoint(point) == true && PutStack(drag.Slot)) LastDrop = "put";
        else if (_barArea.HasPoint(point) || stockArea?.HasPoint(point) == true) LastDrop = "cancel";
        // Let go away from the window: the stack stays on the ground (ENG-43s, PROVISIONAL rule; Classic HD data show no drop).
        else if (!IsTrading && _slotNames[drag.Slot] is { } dropped && DropItem?.Invoke(dropped) == true)
        {
            Refresh();
            LastDrop = "drop";
        }
        else LastDrop = "cancel:outside";
    }

    private void SetHover(int slot)
    {
        _hover = slot;
        UpdateMarks();
    }

    // Shows the form's selected or disabled image over each slot after SlotState.
    private void UpdateMarks()
    {
        for (int i = 0; i < SlotCount; i++)
        {
            string state = SlotState(i);
            AtlasTexture? image = state == "selected" ? _selectedImages[i] : state == "disabled" ? _disabledImages[i] : null;
            _marks[i].Texture = image;
            _marks[i].Visible = image != null;
            _marks[i].Modulate = state == "disabled" ? new Color(1, 1, 1, 0.6f) : Colors.White;
        }
    }

    private static XElement? StateImage(XElement? slot, string state) =>
        slot?.Elements("image").FirstOrDefault(image => (string?)image.Attribute("name") == state);

    private sealed class Drag(bool stock, int slot, Vector2 start)
    {
        internal bool Stock { get; } = stock;
        internal int Slot { get; } = slot;
        internal Vector2 Start { get; } = start;
        internal bool Active { get; set; }
        internal bool Refused { get; set; }
    }

    internal void Open()
    {
        Visible = true;
        Refresh();
    }

    internal ItemContainer? Stock => _stock;

    /// <summary>The barter window of a street citizen (ENG-41o), or null.</summary>
    internal QuestTrade? Trade => _trade;

    /// <summary>Whether the barter panel is showing.</summary>
    internal bool IsTrading => _trade != null;

    /// <summary>The barter window of the form <c>trade_1920x1080.xml</c> (ENG-43f).</summary>
    internal TradeWindow Barter => _barter;

    /// <summary>Opens the barter window: the citizen's goods on the left, the player's priced items on the right, an empty offer.</summary>
    internal void ShowTrade(QuestTrade trade)
    {
        _trade = trade;
        _stock = null;
        _slotsPanel.Visible = false;
        _barter.Open(trade);
        Refresh();
    }

    /// <summary>Redraws the barter window after the stock or the inventory changed.</summary>
    internal void RefreshTrade()
    {
        if (_trade is not { IsOpen: true }) return;
        Refresh();
    }

    internal void ShowContainer(ItemContainer stock)
    {
        _stock = stock;
        _trade = null;
        _barter.Close();
        _slotsPanel.Visible = true;
        _stockOffset = Math.Clamp(_stockOffset, 0, Math.Max(0, stock.Items.Count - _stockIcons.Count));
        int hidden = stock.Items.Count - _stockIcons.Count;
        _slider.Visible = hidden > 0;
        if (hidden > 0) _slider.Position = _trackArea.Position + new Vector2((_trackArea.Size.X - _slider.Size.X) * _stockOffset / hidden, 0);
        ShowMode();
        WriteFoot();
        for (int i = 0; i < _stockIcons.Count; i++)
        {
            ItemAmount? stack = _stockOffset + i < stock.Items.Count ? stock.Items[_stockOffset + i] : null;
            ItemDefinition? item = stack == null ? null : _inventory.Catalog.Find(stack.Name);
            _stockIcons[i].Texture = item?.Sprite == null ? null : _art.Texture(item.Sprite);
            _stockIcons[i].Item = item;
            _stockIcons[i].TooltipText = item == null ? "" : Tip(item, false);
            if (item != null && IsMoney(item.Name)) _stockIcons[i].Texture = _art.Texture("ui/ui_money.png");
            _stockCounts[i].Text = item == null ? "" : stack!.Count > 1 ? stack.Count.ToString(CultureInfo.InvariantCulture) : "";
        }
    }

    /// <summary>The stack shown in a container slot, "name:count", or null when the slot is empty.</summary>
    internal string? StockSlot(int slot) => _stock != null && _stockOffset + slot < _stock.Items.Count && slot >= 0
        ? $"{_stock.Items[_stockOffset + slot].Name}:{_stock.Items[_stockOffset + slot].Count}" : null;

    /// <summary>How many slots the container form lays out.</summary>
    internal int StockSlots => _stockIcons.Count;

    private static bool IsMoney(string name) => name.Equals("Money", StringComparison.OrdinalIgnoreCase);

    /// <summary>A left click on a container slot: takes one unit, or all of the money, and shows the tab of the item, as
    /// <c>ui_container.bin</c> does. False when the slot is empty or the unit does not fit.</summary>
    internal bool TakeSlot(int slot) => TakeFrom(slot, index => _stock!.TakeClick(index));

    // A drag takes the whole stack: ours, for long stacks.
    private bool TakeStack(int slot) => TakeFrom(slot, index => _stock!.Take(index));

    private bool TakeFrom(int slot, Func<int, bool> take)
    {
        if (_stock == null || slot < 0 || slot >= _stockIcons.Count || StockStack(slot) is not { } stack) return false;
        _full = null;
        if (!take(_stockOffset + slot))
        {
            ShowFull(stack.Name);
            return false;
        }
        if (!IsMoney(stack.Name) && _inventory.Catalog.Find(stack.Name)?.Category is >= 0 and < 5 and int tab) Select(tab);
        else Refresh();
        // Ours (ENG-168): the original leaves the empty container open.
        if (_stock.Items.Count == 0) Close();
        else ShowContainer(_stock);
        return true;
    }

    /// <summary>A left click on an inventory slot with a container open: one unit goes in. False without a container or an item.</summary>
    internal bool PutSlot(int slot) => PutFrom(slot, name => _stock!.PutClick(name));

    private bool PutStack(int slot) => PutFrom(slot, name => _stock!.Put(name, _inventory.Count(name)));

    private bool PutFrom(int slot, Func<string, bool> put)
    {
        if (_stock == null || _slotNames[slot] is not { } name || !put(name)) return false;
        // The script empties the hands when the weapon put away is the one in use.
        if (_inventory.Catalog.Find(name)?.Category == 0 && _inventory.Count(name) > 0 && IsEquipped?.Invoke(name) == true) EquipItem?.Invoke(name);
        Refresh();
        ShowContainer(_stock);
        return true;
    }

    /// <summary>Scrolls the container row by one stack (the form's scrollbar buttons).</summary>
    internal void ScrollStock(int delta)
    {
        if (_stock == null || _press != null) return;
        _stockOffset += delta;
        ShowContainer(_stock);
    }

    // The scrollbar's track: the slider goes where it is pressed.
    private void ScrollTo(float x)
    {
        if (_stock == null || _stock.Items.Count <= _stockIcons.Count) return;
        int hidden = _stock.Items.Count - _stockIcons.Count;
        ScrollStock(Math.Clamp((int)MathF.Round(x / _trackArea.Size.X * hidden), 0, hidden) - _stockOffset);
    }

    // ui_container.bin scrolls its row with the wheel wherever the pointer is.
    public override void _Input(InputEvent @event)
    {
        if (!Visible || _stock == null) return;
        // Ours (ENG-168). A key held since before the window opened only repeats, so it does not close it.
        bool all = @event is InputEventKey { PhysicalKeycode: Key.Q, Pressed: true, Echo: false } || @event is InputEventAction && KeyMap.IsPressed(@event, KeyMap.Reload);
        if (all || @event is InputEventKey && RoomPlayer.WalkKeys.Append(KeyMap.Use).Any(action => KeyMap.IsPressed(@event, action)))
        {
            GetViewport().SetInputAsHandled();
            if (all) TakeAll();
            else Close();
            return;
        }
        if (@event is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelUp or MouseButton.WheelDown } wheel) return;
        ScrollStock(wheel.ButtonIndex == MouseButton.WheelUp ? -1 : 1);
        GetViewport().SetInputAsHandled();
    }

    public override void _Process(double delta)
    {
        if (!Visible || !_bar.Visible) return;
        _time.Text = TimeText?.Invoke() ?? "";
        if (_full != null && (_fullSeconds -= delta) <= 0)
        {
            _full = null;
            UpdateMarks();
        }
        WriteFoot();
    }

    // Layout of container_1920x1080.xml: the frame, four slots and the scroll arrows, read at run time (ENG-43b).
    private void BuildContainerSlots()
    {
        _canvas.AddChild(_slotsPanel);
        _foot.AddThemeFontSizeOverride("font_size", 18);
        OriginalFont.Shade(_foot);
        PlaceIn(_slotsPanel, _foot, new Rect2(460, 660, 1000, 28));
        XElement form = _art.Form("container_1920x1080.xml");
        foreach (XElement part in form.Descendants("form"))
        {
            string name = (string?)part.Attribute("name") ?? string.Empty;
            var rect = new Rect2(Number(part, "x"), Number(part, "y"), Number(part, "w"), Number(part, "h"));
            if (name.StartsWith("cslot", StringComparison.Ordinal))
            {
                AddStockSlot(part, rect);
                continue;
            }
            if (name == "scrollbar")
            {
                _trackArea = rect;
                if (StateImage(part, "slider") is { } knob) _slider.Texture = _art.Slice(knob);
                var track = new Control { MouseFilter = Control.MouseFilterEnum.Stop };
                track.GuiInput += input =>
                {
                    if (input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } or
                        InputEventMouseMotion { ButtonMask: MouseButtonMask.Left }) ScrollTo(((InputEventMouse)input).Position.X);
                };
                PlaceIn(_slotsPanel, track, _trackArea);
                PlaceIn(_slotsPanel, _slider, new Rect2(_trackArea.Position, new Vector2(_trackArea.Size.Y / 2, _trackArea.Size.Y)));
                continue;
            }
            if (StateImage(part, "default") is not { } image) continue;
            var piece = new TextureRect
            {
                Texture = _art.Slice(image),
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.Scale,
                TextureFilter = CanvasItem.TextureFilterEnum.Nearest,
                MouseFilter = name.StartsWith("scroll_button", StringComparison.Ordinal) ? Control.MouseFilterEnum.Stop : Control.MouseFilterEnum.Ignore
            };
            if (name.StartsWith("scroll_button", StringComparison.Ordinal))
            {
                // Hypothesis: the form's "up" and "down" buttons of the horizontal bar move one stack left and right.
                int step = name == "scroll_button_up" ? -1 : 1;
                piece.GuiInput += input =>
                {
                    if (input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left }) ScrollStock(step);
                };
            }
            PlaceIn(_slotsPanel, piece, rect);
        }
    }

    private void AddStockSlot(XElement part, Rect2 rect)
    {
        if (part.Elements("image").FirstOrDefault(i => (string?)i.Attribute("name") == "default") is { } image)
            PlaceIn(_slotsPanel, new TextureRect
            {
                Texture = _art.Slice(image),
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.Scale,
                MouseFilter = Control.MouseFilterEnum.Ignore
            }, rect);
        int slot = _stockIcons.Count;
        var icon = new ItemPicture(_art)
        {
            StretchMode = TextureRect.StretchModeEnum.Keep,
            MouseFilter = Control.MouseFilterEnum.Stop
        };
        icon.GuiInput += input => SlotInput(true, slot, input);
        PlaceIn(_slotsPanel, icon, rect);
        var count = new Label
        {
            VerticalAlignment = VerticalAlignment.Bottom,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        count.AddThemeFontSizeOverride("font_size", FontSize(part));
        PlaceIn(_slotsPanel, count, rect.Grow(-CountMargin));
        _stockIcons.Add(icon);
        _stockCounts.Add(count);
    }

    private static float Number(XElement form, string name) =>
        float.TryParse((string?)form.Attribute(name), NumberStyles.Float, CultureInfo.InvariantCulture, out float value)
            ? value : throw new OpenPathologic.Formats.MalformedDataException("A UI form lacks its rectangle.");

    private static void PlaceIn(Control parent, Control control, Rect2 rect)
    {
        parent.AddChild(control);
        control.Position = rect.Position;
        control.Size = rect.Size;
    }

    internal void Close()
    {
        if (!Visible) return;
        _press = null;
        _ghost.Visible = false;
        _bag.CancelPress();
        _dropSlot = -1;
        _stock = null;
        QuestTrade? trade = _trade;
        _trade = null;
        _barter.Close();
        _slotsPanel.Visible = false;
        _stockOffset = 0;
        _full = null;
        Visible = false;
        ShowMode();
        // The script loops until its handler 11 of group 0 runs StopTrade: tell it the player left.
        trade?.Close();
        Closed?.Invoke();
    }

    /// <summary>The display name of an item: the text before the first period of its description ("GOLD RING. A beautiful...").</summary>
    internal string TitleOf(ItemDefinition item)
    {
        string text = item.DescriptionId is { } key && _texts.TryGetValue(key, out string? found) ? found : item.Name;
        int end = text.IndexOf('.', StringComparison.Ordinal);
        return end > 0 ? text[..end] : text;
    }

    internal void Select(int tab)
    {
        _tab = Math.Clamp(tab, 0, TabForms.Length - 1);
        for (int i = 0; i < _tabs.Length; i++) _tabs[i].Visible = i == _tab;
        Refresh();
    }

    public override void _Ready()
    {
        Resize();
        GetViewport().SizeChanged += Resize;
    }

    public override void _ExitTree() => GetViewport().SizeChanged -= Resize;

    /// <summary>Redraws the tab, the slots and the money from the inventory.</summary>
    internal void Refresh()
    {
        ShowMode();
        _money.Text = _inventory.State.Money.ToString(CultureInfo.InvariantCulture);
        Rows = Describe(_tab);
        var items = _inventory.Stacks.Where(stack => _inventory.Catalog.Find(stack.Name)?.Category == _tab).ToList();
        for (int i = 0; i < SlotCount; i++)
        {
            ItemAmount? stack = i < items.Count ? items[i] : null;
            ItemDefinition? item = stack == null ? null : _inventory.Catalog.Find(stack.Name);
            _icons[i].Texture = item?.Sprite == null ? null : _art.Texture(item.Sprite);
            _slotNames[i] = item?.Name;
            _icons[i].Item = item;
            _icons[i].TooltipText = item == null ? "" : Tip(item) +
                (CanUse?.Invoke(item.Name) == true ? "\n[Right click: use]" :
                    CanEquip?.Invoke(item.Name) == true ? IsEquipped?.Invoke(item.Name) == true ? "\n[Right click: take off]" : "\n[Right click: equip]" : "");
            _counts[i].Text = stack is { Count: > 1 } ? stack.Count.ToString(CultureInfo.InvariantCulture) : "";
        }
        UpdateMarks();
        if (_barter.Visible) _barter.Refresh();
        if (_bag.Visible) _bag.Refresh();
    }

    // The bag view while only the inventory is open; the original bar under a container. The barter form has both sides' things itself.
    private void ShowMode()
    {
        bool plain = _stock == null && _trade == null;
        _bar.Visible = _stock != null;
        _bag.Visible = plain && Visible;
    }

    private List<string> Describe(int tab) =>
    [
        .. _inventory.Stacks
            .Select(stack => (Stack: stack, Item: _inventory.Catalog.Find(stack.Name)))
            .Where(pair => pair.Item?.Category == tab)
            .Select(pair => string.Create(CultureInfo.InvariantCulture, $"{TitleOf(pair.Item!)} x{pair.Stack.Count}") +
                (IsEquipped?.Invoke(pair.Item!.Name) == true ? " [equipped]" : ""))
    ];

    /// <summary>The item's description without its title.</summary>
    internal string Description(ItemDefinition item)
    {
        string text = item.DescriptionId is { } key && _texts.TryGetValue(key, out string? found) ? found : "";
        int end = text.IndexOf('.', StringComparison.Ordinal);
        return end > 0 ? text[(end + 1)..].Trim() : "";
    }

    // Texts of main.dat that ui_tooltip_cursor.bin writes before the price (R717) and before the condition (R424)
    // and before the uses left (R510), which are 1 when the item does not say.
    private const int PriceText = 5, ConditionText = 7, UsesText = 1006;

    /// <summary>What an item's tooltip says, as <c>ui_tooltip_cursor.bin</c> does: the description, the price when there is one, and
    /// the condition of what wears. What the player does not carry is new (ours: the condition is one for each type).</summary>
    internal string Tip(ItemDefinition item, bool isCarried = true, int? price = null)
    {
        string tip = $"{TitleOf(item)}\n{Description(item)}";
        if (price != null) tip += string.Create(CultureInfo.InvariantCulture, $"\n{_texts.GetValueOrDefault(PriceText, "Price")}: {price}");
        if (item.HasDurability)
            tip += string.Create(CultureInfo.InvariantCulture, $"\n{_texts.GetValueOrDefault(ConditionText, "Condition:")} {(isCarried ? ConditionOf?.Invoke(item.Name) ?? 100 : 100)}%");
        if (item.HasUses) tip += $"\n{_texts.GetValueOrDefault(UsesText, "Uses:")} 1";
        return tip;
    }

    private void Resize()
    {
        Vector2 size = GetViewport().GetVisibleRect().Size;
        if (size.Y > 0) _canvas.Scale = Vector2.One * (size.Y / 1080);
    }
}
