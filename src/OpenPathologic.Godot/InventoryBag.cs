using Godot;
using OpenPathologic.Formats;
using OpenPathologic.Runtime;
using System.Globalization;
using System.Xml.Linq;

namespace OpenPathologic.Godot;

/// <summary>The bag view of the inventory window: a black window framed in cracked stone, with the Bachelor's figure and five equipment slots on the
/// left (head, body, hands, weapon, feet) and the original's five category tabs with its twelve slots each on the right, with a drop button, the money
/// and the clock. Our design, 2026-12-22 (mockup v3), NOT the original layout: Classic HD shows the bar of
/// <c>inventory_base_1920x1080.xml</c>, which the window keeps for containers and trade. The background is the largest image of
/// <c>character_1920x1080.xml</c> and the slot frames are those of <c>inventory_base_1920x1080.xml</c>, both read from the local
/// data at run time. Rectangles are 1920×1080 design units, like the window's. Equipped stacks show in their slot and not in the
/// grid. Not thread-safe.</summary>
internal sealed partial class InventoryBag : Control
{
    // Twelve slots per tab, as slot01 to slot12 of the original bar (2026-12-22: no more than the original).
    internal const int Columns = 4;
    internal const int GridRows = 3;
    internal const int PageSize = Columns * GridRows;
    internal const int HeadSlot = 0;
    internal const int BodySlot = 1;
    internal const int HandsSlot = 2;
    internal const int WeaponSlot = 3;
    internal const int FeetSlot = 4;
    private const float Cell = 104;
    private const float Step = 128;
    private const float MoneySize = 78;
    private const float EquipSize = 56;
    private const float DragThreshold = 6;
    private const float BevelWidth = 3;
    private const float BorderWidth = 32;
    private static readonly Rect2 WindowArea = new(360, 140, 1200, 800);
    private static readonly Rect2 LeftPanel = new(400, 196, 360, 700);
    private static readonly Rect2 RightPanel = new(788, 196, 732, 700);
    private static readonly Rect2 HeaderPlate = new(820, 140, 280, 44);
    private static readonly Rect2 FigureArea = new(410, 206, 340, 680);
    private static readonly Vector2 GridOrigin = new(910, 312);
    private static readonly Rect2 DropArea = new(910, 790, 120, 60);
    private static readonly Rect2 MoneyArea = new(1320, 772, MoneySize, MoneySize);
    private static readonly Rect2 HelpArea = new(1474, 850, 30, 30);
    // Item categories 0 to 4 and the tab of each in inventory_base_1920x1080.xml ("medcine" is the data's spelling).
    private static readonly string[] TabForms = ["button_weapon", "button_clothes", "button_medcine", "button_food", "button_other"];
    private static readonly string[] TabNames = ["Weapons", "Clothes", "Medicine", "Food", "Other"];
    private static readonly string[] EquipNames = ["HEAD", "BODY", "HANDS", "WEAPON", "FEET"];
    // Over the figure, as in the mockup: head, chest, beside each hand, the boots.
    private static readonly Vector2[] EquipCentres = [new(580, 292), new(580, 430), new(470, 640), new(690, 640), new(580, 836)];
    // Clothes group of each slot; the weapon slot takes items with a Weapon property. The group names (2 mask, 3 coat, 4 gloves,
    // 1 boots) are a reading of the items of each group (ENG-43c), not data.
    private static readonly int?[] EquipGroups = [2, 3, 4, null, 1];

    private readonly InventoryWindow _owner;
    private readonly PlayerArt _art;
    private readonly Inventory _inventory;
    private readonly ItemPicture[] _icons = new ItemPicture[PageSize];
    private readonly Label[] _counts = new Label[PageSize];
    private readonly TextureRect[] _marks = new TextureRect[PageSize];
    private readonly string?[] _names = new string?[PageSize];
    private readonly ItemPicture[] _equipIcons = new ItemPicture[EquipNames.Length];
    private readonly Label[] _equipCounts = new Label[EquipNames.Length];
    private readonly string?[] _equipped = new string?[EquipNames.Length];
    private readonly Label _time = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Label _page = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Label _money = new() { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom };
    private readonly TextureRect _ghost = new()
    {
        Visible = false,
        MouseFilter = MouseFilterEnum.Ignore,
        Modulate = new Color(1, 1, 1, 0.75f),
        ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
        StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
        Size = new Vector2(Cell, Cell)
    };
    private readonly Texture2D? _stone;
    private readonly AtlasTexture? _border;
    private readonly AtlasTexture? _edge;
    private readonly Texture2D? _slotFrame;
    private readonly Texture2D? _slotSelected;
    private readonly int _figureIndex;
    private readonly Protagonist _hero;
    private Control? _figure;
    private readonly TextureRect[] _pressedTabs = new TextureRect[TabForms.Length];
    private readonly Control[] _tabs = new Control[TabForms.Length];
    private readonly List<CanvasItem> _pager = [];
    private int _category;
    private int _pageIndex;
    private int _hover = -1;
    private string? _selected;
    private Press? _press;

    internal InventoryBag(InventoryWindow owner, PlayerArt art, Inventory inventory, Protagonist hero)
    {
        _hero = hero;
        _owner = owner;
        _art = art;
        _inventory = inventory;
        MouseFilter = MouseFilterEnum.Ignore;
        _stone = Stone(art);
        _border = SheetPiece(art, "character_top");
        _edge = SheetPiece(art, "character_frame_left");
        XElement? slot = BarForm(art, "slot01");
        _slotFrame = StateImage(slot, "default") is { } frame ? art.Slice(frame) : null;
        _slotSelected = StateImage(slot, "selected") is { } picked ? art.Slice(picked) : null;

        AddStone(WindowArea, 1);
        AddBorder(WindowArea);
        AddStone(LeftPanel, 0.6f);
        AddEdge(LeftPanel);
        AddStone(RightPanel, 0.6f);
        AddEdge(RightPanel);
        AddStone(HeaderPlate, 0.4f);
        AddEdge(HeaderPlate);
        Place(_time, HeaderPlate);
        StyleLabel(_time, 22);
        // The figure goes here, under the equipment slots, once the window first opens (building it reads the archives).
        _figureIndex = GetChildCount();

        for (int kind = 0; kind < EquipNames.Length; kind++)
        {
            Rect2 rect = EquipRect(kind);
            AddFrame(rect);
            int index = kind;
            _equipIcons[kind] = Icon(rect, input => SlotInput(true, index, input));
            _equipCounts[kind] = CountLabel(rect);
            var caption = new Label { Text = EquipNames[kind], HorizontalAlignment = HorizontalAlignment.Center, MouseFilter = MouseFilterEnum.Ignore };
            StyleLabel(caption, 13);
            Place(caption, new Rect2(rect.Position.X - 22, rect.End.Y + 2, rect.Size.X + 44, 18));
        }

        for (int i = 0; i < PageSize; i++)
        {
            Rect2 rect = GridRect(i);
            AddFrame(rect);
            int index = i;
            // Under the icon: the selected frame of the data is opaque.
            _marks[i] = new TextureRect
            {
                Texture = _slotSelected,
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.Scale,
                MouseFilter = MouseFilterEnum.Ignore,
                Visible = false
            };
            Place(_marks[i], rect);
            _icons[i] = Icon(rect, input => SlotInput(false, index, input));
            _icons[i].MouseEntered += () => SetHover(index);
            _icons[i].MouseExited += () => { if (_hover == index) SetHover(-1); };
            _counts[i] = CountLabel(rect);
        }

        AddButton(DropArea, "DROP", () => DropSelected());
        for (int i = 0; i < TabForms.Length; i++) AddTab(i);
        int pager = GetChildCount();
        AddButton(new Rect2(1064, 800, 40, 40), "<", () => TurnPage(-1));
        Place(_page, new Rect2(1104, 800, 100, 40));
        StyleLabel(_page, 20);
        AddButton(new Rect2(1204, 800, 40, 40), ">", () => TurnPage(1));
        _pager.AddRange(GetChildren().Skip(pager).OfType<CanvasItem>());
        AddFrame(MoneyArea);
        Place(new TextureRect
        {
            Texture = art.Texture("ui/ui_money.png"),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            MouseFilter = MouseFilterEnum.Ignore
        }, MoneyArea.Grow(-8));
        Place(_money, MoneyArea.Grow(-5));
        StyleLabel(_money, 15);

        var help = new Label
        {
            Text = "?",
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Stop,
            TooltipText = "Click: select. Right click: use, equip or take off.\nDrag onto the figure to equip, onto DROP or out of the window to leave it on the ground."
        };
        AddStone(HelpArea, 0.45f);
        AddEdge(HelpArea);
        Place(help, HelpArea);
        StyleLabel(help, 18);
        AddChild(_ghost);
    }

    /// <summary>What the last drag did: <c>equip</c>, <c>takeoff</c>, <c>move</c>, <c>drop</c> or <c>cancel</c>. Null before the first.</summary>
    internal string? LastDrop { get; private set; }

    /// <summary>The figure shown: <c>model:&lt;actor&gt;</c> when the Bachelor's model loaded, <c>drawing</c> otherwise, empty before
    /// the window first opened.</summary>
    internal string FigureKind { get; private set; } = "";

    /// <summary>How many category tabs there are.</summary>
    internal static int CategoryCount => TabForms.Length;

    /// <summary>The item category shown, 0 to 4.</summary>
    internal int Category => _category;

    /// <summary>The page shown, from 0.</summary>
    internal int Page => _pageIndex;

    /// <summary>How many pages the category shown has, at least one. A second page exists only past twelve stacks, so that nothing
    /// carried is out of reach; what the original does there is not decoded (ENG-44).</summary>
    internal int PageCount => Math.Max(1, (GridStacks().Count + PageSize - 1) / PageSize);

    /// <summary>The clock text of the header.</summary>
    internal string TimeText => _time.Text;

    /// <summary>The money text.</summary>
    internal string MoneyText => _money.Text;

    /// <summary>The selected stack, which DROP leaves on the ground, or null.</summary>
    internal string? Selected => _selected;

    /// <summary>The item name in a grid slot of the page shown, or null.</summary>
    internal string? GridItem(int slot) => slot >= 0 && slot < PageSize ? _names[slot] : null;

    /// <summary>The item worn or wielded in an equipment slot (<see cref="HeadSlot"/> to <see cref="FeetSlot"/>), or null.</summary>
    internal string? EquippedIn(int kind) => kind >= 0 && kind < _equipped.Length ? _equipped[kind] : null;

    /// <summary>A grid slot's rectangle in design units.</summary>
    internal static Rect2 GridRect(int slot) =>
        new(GridOrigin + new Vector2(slot % Columns * Step, slot / Columns * Step), new Vector2(Cell, Cell));

    /// <summary>An equipment slot's rectangle in design units.</summary>
    internal static Rect2 EquipRect(int kind) => new(EquipCentres[kind] - new Vector2(EquipSize, EquipSize) / 2, new Vector2(EquipSize, EquipSize));

    /// <summary>Whether an item belongs in an equipment slot: the weapon slot takes weapons, the others the clothes of their group.</summary>
    internal static bool Fits(int kind, ItemDefinition? item) =>
        item != null && PlayerGear.CanEquip(item) && (EquipGroups[kind] is { } group ? item.Weapon == null && item.Group == group : item.Weapon != null);

    /// <summary>Shows another category tab from its first page.</summary>
    internal void ShowCategory(int category)
    {
        _category = Math.Clamp(category, 0, TabForms.Length - 1);
        _pageIndex = 0;
        Refresh();
    }

    /// <summary>Shows another page, clamped to the pages there are.</summary>
    internal void ShowPage(int page)
    {
        _pageIndex = Math.Clamp(page, 0, PageCount - 1);
        Refresh();
    }

    internal void TurnPage(int delta) => ShowPage(_pageIndex + delta);

    /// <summary>Selects a carried stack shown in the grid (a left click), or clears the selection when it was selected.</summary>
    internal bool Select(string name)
    {
        if (!GridStacks().Any(stack => stack.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) return false;
        _selected = string.Equals(_selected, name, StringComparison.OrdinalIgnoreCase) ? null : name;
        UpdateMarks();
        return true;
    }

    /// <summary>The DROP button: leaves the selected stack on the ground (ENG-43s, provisional). False without a selection or when
    /// the session refuses it.</summary>
    internal bool DropSelected() => _selected is { } name && Drop(name);

    /// <summary>Wears or wields a carried item in an equipment slot. False when it does not belong there or is already equipped.</summary>
    internal bool Equip(string name, int kind)
    {
        if (kind < 0 || kind >= EquipNames.Length || !Fits(kind, _inventory.Catalog.Find(name)) || _owner.IsEquipped?.Invoke(name) == true ||
            _owner.EquipItem?.Invoke(name) != true) return false;
        if (string.Equals(_selected, name, StringComparison.OrdinalIgnoreCase)) _selected = null;
        _owner.Refresh();
        return true;
    }

    /// <summary>Takes off what an equipment slot holds; the stack goes back to the grid. False when the slot is empty.</summary>
    internal bool TakeOff(int kind)
    {
        if (EquippedIn(kind) is not { } name || _owner.EquipItem?.Invoke(name) != true) return false;
        if (_inventory.Catalog.Find(name) is { } item) ShowCategory(item.Category);
        _owner.Refresh();
        return true;
    }

    /// <summary>Redraws the clock, the money, the equipment and the page from the inventory.</summary>
    internal void Refresh()
    {
        if (_figure == null && _owner.Visible) BuildFigure();
        _time.Text = _owner.TimeText?.Invoke() ?? "";
        _money.Text = _inventory.State.Money.ToString(CultureInfo.InvariantCulture);
        for (int kind = 0; kind < EquipNames.Length; kind++)
        {
            ItemAmount? worn = _inventory.Stacks.FirstOrDefault(stack => _owner.IsEquipped?.Invoke(stack.Name) == true &&
                Fits(kind, _inventory.Catalog.Find(stack.Name)));
            ItemDefinition? item = worn == null ? null : _inventory.Catalog.Find(worn.Name);
            _equipped[kind] = item?.Name;
            _equipIcons[kind].Texture = item?.Sprite == null ? null : _art.ItemIcon(item.Sprite);
            _equipIcons[kind].Item = item;
            _equipIcons[kind].TooltipText = item == null ? EquipNames[kind] : _owner.Tip(item) + "\n[Right click: take off]";
            _equipCounts[kind].Text = worn is { Count: > 1 } ? worn.Count.ToString(CultureInfo.InvariantCulture) : "";
        }
        List<ItemAmount> stacks = GridStacks();
        _pageIndex = Math.Clamp(_pageIndex, 0, PageCount - 1);
        if (_selected != null && !stacks.Any(stack => stack.Name.Equals(_selected, StringComparison.OrdinalIgnoreCase))) _selected = null;
        for (int i = 0; i < PageSize; i++)
        {
            int index = _pageIndex * PageSize + i;
            ItemAmount? stack = index < stacks.Count ? stacks[index] : null;
            ItemDefinition? item = stack == null ? null : _inventory.Catalog.Find(stack.Name);
            _names[i] = item?.Name;
            _icons[i].Texture = item?.Sprite == null ? null : _art.ItemIcon(item.Sprite);
            _icons[i].Item = item;
            _icons[i].TooltipText = item == null ? "" : _owner.Tip(item) +
                (_owner.CanUse?.Invoke(item.Name) == true ? "\n[Right click: use]" : _owner.CanEquip?.Invoke(item.Name) == true ? "\n[Right click: equip]" : "");
            _counts[i].Text = stack is { Count: > 1 } ? stack.Count.ToString(CultureInfo.InvariantCulture) : "";
        }
        _page.Text = string.Create(CultureInfo.InvariantCulture, $"{_pageIndex + 1} / {PageCount}");
        foreach (CanvasItem part in _pager) part.Visible = PageCount > 1;
        for (int i = 0; i < _tabs.Length; i++)
        {
            _pressedTabs[i].Visible = i == _category;
            // Ours: the pressed image alone is hard to tell from the others, so those are dimmed.
            _tabs[i].Modulate = i == _category ? Colors.White : new Color(0.45f, 0.45f, 0.45f);
        }
        UpdateMarks();
    }

    public override void _Process(double delta)
    {
        if (!IsVisibleInTree() || _owner.TimeText is not { } time) return;
        string text = time();
        if (_time.Text != text) _time.Text = text;
    }

    /// <summary>Feeds the mouse events of a slot, in the slot's own coordinates (what <c>GuiInput</c> gives): a click selects a
    /// grid stack, a right click uses or equips it (takes it off in an equipment slot), and a press moved past a threshold drags it.</summary>
    internal void SlotInput(bool equip, int index, InputEvent input)
    {
        Vector2 origin = (equip ? EquipRect(index) : GridRect(index)).Position;
        switch (input)
        {
            case InputEventMouseButton { ButtonIndex: MouseButton.Right, Pressed: true }:
                if (equip) TakeOff(index);
                else if (_names[index] is { } name) _owner.UseOrEquip(name);
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true } press:
                _press = new Press(equip, index, origin + press.Position);
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: false } release when _press is { } held:
                CancelPress();
                if (held.Active) Release(held, origin + release.Position);
                else if (!held.Equip && _names[held.Index] is { } picked) Select(picked);
                break;
            case InputEventMouseMotion motion when _press is { } moving && motion.ButtonMask.HasFlag(MouseButtonMask.Left):
                Vector2 point = origin + motion.Position;
                if (!moving.Active && point.DistanceTo(moving.Start) > DragThreshold) Begin(moving);
                if (moving.Active) _ghost.Position = point - _ghost.Size / 2;
                break;
        }
    }

    internal bool IsDragging => _ghost.Visible;

    internal void CancelPress()
    {
        _press = null;
        _ghost.Visible = false;
    }

    private void Begin(Press press)
    {
        TextureRect icon = press.Equip ? _equipIcons[press.Index] : _icons[press.Index];
        if (icon.Texture == null) return;
        press.Active = true;
        _ghost.Texture = icon.Texture;
        _ghost.Visible = true;
    }

    // Where a dragged stack lands: DROP or outside the window leaves it on the ground, an equipment slot equips it, another grid
    // slot takes that slot's place (same item category only, as Inventory.Move allows). A dragged equipped item comes off.
    private void Release(Press held, Vector2 point)
    {
        string? name = held.Equip ? _equipped[held.Index] : _names[held.Index];
        int grid = Enumerable.Range(0, PageSize).FirstOrDefault(i => GridRect(i).HasPoint(point), -1);
        int kind = Enumerable.Range(0, EquipNames.Length).FirstOrDefault(k => EquipRect(k).HasPoint(point), -1);
        if (name == null) LastDrop = "cancel";
        else if (DropArea.HasPoint(point) || !WindowArea.HasPoint(point)) LastDrop = Drop(name) ? "drop" : "cancel";
        else if (held.Equip) LastDrop = kind != held.Index && TakeOff(held.Index) ? "takeoff" : "cancel";
        else if (kind >= 0) LastDrop = Equip(name, kind) ? "equip" : "cancel";
        else if (grid >= 0 && grid != held.Index && _inventory.Move(name, _names[grid]))
        {
            _owner.Refresh();
            LastDrop = "move";
        }
        else LastDrop = "cancel";
    }

    private bool Drop(string name)
    {
        if (_owner.DropItem?.Invoke(name) != true) return false;
        if (string.Equals(_selected, name, StringComparison.OrdinalIgnoreCase)) _selected = null;
        _owner.Refresh();
        return true;
    }

    // Carried stacks of the category shown, in inventory order, without money and without what is equipped (that shows in its slot).
    private List<ItemAmount> GridStacks() =>
    [
        .. _inventory.Stacks.Where(stack => !stack.Name.Equals(Inventory.MoneyName, StringComparison.OrdinalIgnoreCase) &&
            _owner.IsEquipped?.Invoke(stack.Name) != true && _inventory.Catalog.Find(stack.Name)?.Category == _category)
    ];

    private void SetHover(int slot)
    {
        _hover = slot;
        UpdateMarks();
    }

    private void UpdateMarks()
    {
        for (int i = 0; i < PageSize; i++)
            _marks[i].Visible = _slotSelected != null && _names[i] != null &&
                (i == _hover || string.Equals(_names[i], _selected, StringComparison.OrdinalIgnoreCase));
    }

    private void BuildFigure()
    {
        _figure = InventoryFigure.Create(_art.Directory, _hero, out string kind);
        FigureKind = kind;
        GD.Print($"inventory_bag figure={kind}");
        AddChild(_figure);
        MoveChild(_figure, _figureIndex);
        _figure.Position = FigureArea.Position;
        _figure.Size = FigureArea.Size;
    }

    // The sheet's background: the largest image of character_1920x1080.xml. Null without it (then plain grey).
    private static AtlasTexture? Stone(PlayerArt art)
    {
        try
        {
            XElement? image = art.Form("character_1920x1080.xml").DescendantsAndSelf("form")
                .Select(form => (Image: StateImage(form, "default"), Area: Number(form, "w") * Number(form, "h")))
                .Where(pair => pair.Image != null)
                .OrderByDescending(pair => pair.Area)
                .Select(pair => pair.Image)
                .FirstOrDefault();
            if (image == null) return null;
            GD.Print($"inventory_bag stone={System.Text.Json.JsonSerializer.Serialize(image.Value.Trim())}");
            return art.Slice(image);
        }
        catch (Exception error) when (error is PathologicDataException or KeyNotFoundException or IOException)
        {
            GD.PushWarning($"inventory_bag stone missing ({error.GetType().Name}); plain grey is used.");
            return null;
        }
    }

    // A named piece of the character sheet's frame; null when the data lacks it.
    private static AtlasTexture? SheetPiece(PlayerArt art, string name)
    {
        try
        {
            XElement? form = art.Form("character_1920x1080.xml").Descendants("form").FirstOrDefault(part => (string?)part.Attribute("name") == name);
            return StateImage(form, "default") is { } image ? art.Slice(image) : null;
        }
        catch (Exception error) when (error is PathologicDataException or KeyNotFoundException or IOException)
        {
            return null;
        }
    }

    // A named form of the original bar, or null.
    private static XElement? BarForm(PlayerArt art, string name)
    {
        try
        {
            return art.Form("inventory_base_1920x1080.xml").Descendants("form").FirstOrDefault(part => (string?)part.Attribute("name") == name);
        }
        catch (Exception error) when (error is PathologicDataException or KeyNotFoundException or IOException)
        {
            return null;
        }
    }

    private static XElement? StateImage(XElement? form, string state) =>
        form?.Elements("image").FirstOrDefault(image => (string?)image.Attribute("name") == state);

    private static float Number(XElement form, string name) =>
        float.TryParse((string?)form.Attribute(name), NumberStyles.Float, CultureInfo.InvariantCulture, out float value) ? value : 0;

    private void AddStone(Rect2 rect, float shade)
    {
        if (_stone != null)
            Place(new TextureRect
            {
                Texture = _stone,
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.Scale,
                Modulate = new Color(shade, shade, shade),
                MouseFilter = MouseFilterEnum.Ignore
            }, rect);
        else Place(new ColorRect { Color = new Color(0.4f * shade, 0.4f * shade, 0.41f * shade), MouseFilter = MouseFilterEnum.Ignore }, rect);
    }

    // The sheet's band of cracked stone on the four sides. The original only has it above and below; the sides are ours: the same
    // band turned a quarter, cut to the height so the cracks keep their size.
    private void AddBorder(Rect2 rect)
    {
        if (_border == null)
        {
            AddBevel(rect, new Color(0.3f, 0.3f, 0.3f), new Color(0.1f, 0.1f, 0.1f));
            return;
        }
        float inner = rect.Size.Y - 2 * BorderWidth;
        Rect2 region = _border.Region;
        region.Size = new Vector2(region.Size.X * inner / rect.Size.X, region.Size.Y);
        var side = new AtlasTexture { Atlas = _border.Atlas, Region = region };
        Band(_border, rect.Position, rect.Size.X, 0);
        Band(_border, rect.End, rect.Size.X, Mathf.Pi);
        Band(side, new Vector2(rect.Position.X, rect.End.Y - BorderWidth), inner, -Mathf.Pi / 2);
        Band(side, new Vector2(rect.End.X, rect.Position.Y + BorderWidth), inner, Mathf.Pi / 2);

        void Band(AtlasTexture texture, Vector2 corner, float length, float turn)
        {
            TextureRect band = Stretched(texture);
            Place(band, new Rect2(corner, new Vector2(length, BorderWidth)));
            band.Rotation = turn;
        }
    }

    // The sheet's thin frame line around a panel, a plate or a button.
    private void AddEdge(Rect2 rect)
    {
        if (_edge == null)
        {
            AddBevel(rect, new Color(0.3f, 0.3f, 0.3f), new Color(0.1f, 0.1f, 0.1f));
            return;
        }
        Place(Stretched(_edge), new Rect2(rect.Position, new Vector2(rect.Size.X, BevelWidth)));
        Place(Stretched(_edge), new Rect2(rect.Position.X, rect.End.Y - BevelWidth, rect.Size.X, BevelWidth));
        Place(Stretched(_edge), new Rect2(rect.Position, new Vector2(BevelWidth, rect.Size.Y)));
        Place(Stretched(_edge), new Rect2(rect.End.X - BevelWidth, rect.Position.Y, BevelWidth, rect.Size.Y));
    }

    private static TextureRect Stretched(Texture2D? texture) => new()
    {
        Texture = texture,
        ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
        StretchMode = TextureRect.StretchModeEnum.Scale,
        MouseFilter = MouseFilterEnum.Ignore
    };

    // A raised (light top and left) or sunk (dark top and left) edge, three units wide.
    private void AddBevel(Rect2 rect, Color topLeft, Color bottomRight)
    {
        Line(new Rect2(rect.Position, new Vector2(rect.Size.X, BevelWidth)), topLeft);
        Line(new Rect2(rect.Position, new Vector2(BevelWidth, rect.Size.Y)), topLeft);
        Line(new Rect2(rect.Position.X, rect.End.Y - BevelWidth, rect.Size.X, BevelWidth), bottomRight);
        Line(new Rect2(rect.End.X - BevelWidth, rect.Position.Y, BevelWidth, rect.Size.Y), bottomRight);

        void Line(Rect2 part, Color color) => Place(new ColorRect { Color = color, MouseFilter = MouseFilterEnum.Ignore }, part);
    }

    private void AddFrame(Rect2 rect)
    {
        if (_slotFrame != null)
            Place(new TextureRect
            {
                Texture = _slotFrame,
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.Scale,
                MouseFilter = MouseFilterEnum.Ignore
            }, rect);
        else
        {
            Place(new ColorRect { Color = new Color(0.12f, 0.12f, 0.12f), MouseFilter = MouseFilterEnum.Ignore }, rect);
            AddBevel(rect, new Color(0.08f, 0.08f, 0.08f), new Color(0.5f, 0.5f, 0.51f));
        }
    }

    private ItemPicture Icon(Rect2 rect, Action<InputEvent> input)
    {
        var icon = new ItemPicture(_art)
        {
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            MouseFilter = MouseFilterEnum.Stop
        };
        icon.GuiInput += input.Invoke;
        Place(icon, rect.Grow(-4));
        return icon;
    }

    private Label CountLabel(Rect2 rect)
    {
        var count = new Label { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, MouseFilter = MouseFilterEnum.Ignore };
        StyleLabel(count, 14);
        Place(count, rect.Grow(-4));
        return count;
    }

    // A tab of the original bar: its button, the pressed image over it while it is chosen, and its caption, which is an image too.
    private void AddTab(int category)
    {
        const float width = 138, height = 32;
        var rect = new Rect2(RightPanel.Position.X + 13 + category * (width + 4), RightPanel.Position.Y + 24, width, height);
        XElement? form = BarForm(_art, TabForms[category]);
        var area = new Control { MouseFilter = MouseFilterEnum.Stop, TooltipText = TabNames[category] };
        if (StateImage(form, "default") is { } back) Add(back);
        else AddEdge(rect);
        _pressedTabs[category] = Stretched(StateImage(form, "pressed") is { } pressed ? _art.Slice(pressed) : null);
        _pressedTabs[category].Size = rect.Size;
        area.AddChild(_pressedTabs[category]);
        if (StateImage(form, "text") is { } caption) Add(caption);
        area.GuiInput += input =>
        {
            if (input is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true }) ShowCategory(category);
        };
        _tabs[category] = area;
        Place(area, rect);

        void Add(XElement image)
        {
            TextureRect part = Stretched(_art.Slice(image));
            part.Size = rect.Size;
            area.AddChild(part);
        }
    }

    private void AddButton(Rect2 rect, string text, Action pressed)
    {
        AddStone(rect, 0.8f);
        AddEdge(rect);
        var label = new Label
        {
            Text = text,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Stop
        };
        StyleLabel(label, 18);
        label.GuiInput += input =>
        {
            if (input is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true }) pressed();
        };
        Place(label, rect);
    }

    private static void StyleLabel(Label label, int size)
    {
        label.AddThemeFontSizeOverride("font_size", size);
        label.AddThemeColorOverride("font_color", new Color(0.9f, 0.88f, 0.82f));
        label.AddThemeColorOverride("font_shadow_color", new Color(0, 0, 0, 0.8f));
    }

    private void Place(Control control, Rect2 rect)
    {
        AddChild(control);
        control.Position = rect.Position;
        control.Size = rect.Size;
    }

    private sealed class Press(bool equip, int index, Vector2 start)
    {
        internal bool Equip { get; } = equip;
        internal int Index { get; } = index;
        internal Vector2 Start { get; } = start;
        internal bool Active { get; set; }
    }
}
