using Godot;
using OpenPathologic.Runtime;
using System.Globalization;
using System.Xml.Linq;

namespace OpenPathologic.Godot;

/// <summary>The barter window, drawn from <c>trade_1920x1080.xml</c> (1920×1080 design units; the frames that run past 1080 are clipped
/// by the screen): the citizen's goods on the left, the player's things on the right, sixteen slots each. As in <c>ui_trade_any.bin</c>,
/// a left click moves one unit into the offer and a right click takes it back, a purchase the balance cannot cover is refused at the
/// click, and so is taking back a sale it needs; things without a price come last and are shown disabled, the right number is the
/// balance (money, or in a swap what the offer is worth beyond its cost: ENG-58) and the left one the net cost,
/// and nothing changes hands until OK. Ours, not the original's: Shift+click or a drag moves the whole stack (ENG-43i). Not
/// thread-safe.</summary>
internal sealed partial class TradeWindow : Control
{
    private readonly PlayerArt _art;
    private readonly Inventory _inventory;
    private readonly Func<ItemDefinition, bool, int?, string> _tip;
    private readonly Action _leave;
    private readonly Action _changed;
    private readonly List<Side> _sides = [new(true), new(false)];
    private readonly Label _leftMoney = new() { MouseFilter = MouseFilterEnum.Ignore };
    private readonly Label _rightMoney = new() { MouseFilter = MouseFilterEnum.Ignore };
    private readonly TextureRect _ghost = new()
    {
        Visible = false,
        MouseFilter = MouseFilterEnum.Ignore,
        Modulate = new Color(1, 1, 1, 0.75f),
        ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
        StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered
    };
    private const float DragThreshold = 6;
    private QuestTrade? _trade;
    private float _panelWidth;
    private Drag? _press;

    internal TradeWindow(PlayerArt art, Inventory inventory, Func<ItemDefinition, bool, int?, string> tip, Action leave, Action changed)
    {
        _changed = changed;
        _art = art;
        _inventory = inventory;
        _tip = tip;
        _leave = leave;
        Visible = false;
        MouseFilter = MouseFilterEnum.Stop;
        Position = Vector2.Zero;
        Size = new Vector2(1920, 1080);
        ClipContents = true;
        Build();
    }

    /// <summary>The slots of one side, in the form's order: 34 in the original's form, 16 in the one of the interface mod at twice the
    /// size (ENG-180).</summary>
    internal int Slots => _sides[0].Icons.Length;

    /// <summary>The slots of a row; the form lays them out two by two.</summary>
    internal const int Columns = 2;

    /// <summary>What the last drag did: <c>stage</c> (whole stack into the offer), <c>unstage</c> (out of it) or <c>cancel</c>. Null
    /// before the first drag.</summary>
    internal string? LastDrop { get; private set; }

    /// <summary>Whether a stack is being dragged now.</summary>
    internal bool IsDragging => _press is { Active: true };

    /// <summary>The stack the first slot of a side shows is the stack this far down the list (a multiple of <see cref="Columns"/>).</summary>
    internal int Offset(bool buy) => SideOf(buy).Offset;

    /// <summary>How many stacks a side lists (not only the ones its slots show).</summary>
    internal int StackCount(bool buy) => Stacks(buy).Count;

    /// <summary>The stack shown in a slot, "name:count", or null when the slot is empty. The buy side is the citizen's goods.</summary>
    internal string? SlotStack(bool buy, int slot) => StackAt(buy, slot) is { } stack ? $"{stack.Name}:{stack.Count}" : null;

    /// <summary>The number written over a slot.</summary>
    internal string CountText(bool buy, int slot) => SideOf(buy).Counts[slot].Text;

    /// <summary>How many units of the stack of a slot are staged in the offer.</summary>
    internal int Staged(bool buy, int slot) => StackAt(buy, slot) is { } stack ? SideOf(buy).Staged.GetValueOrDefault(stack.Name) : 0;

    /// <summary>The player's money as the right panel shows it.</summary>
    internal string MoneyText => _rightMoney.Text;

    /// <summary>The slot rectangle in the 1920x1080 design space.</summary>
    internal Rect2 SlotRect(bool buy, int slot) => new(SideOf(buy).Icons[slot].Position, SideOf(buy).Icons[slot].Size);

    /// <summary>What is left after the staged exchange: the money (nothing in a swap) plus the sales minus the purchases.</summary>
    internal long Balance => (_trade?.Purse ?? 0) + Total(false) - Total(true);

    /// <summary>Whether OK would do anything: something staged and the money would not run short.</summary>
    internal bool CanConfirm => _trade is { IsOpen: true } && (SideOf(true).Staged.Count > 0 || SideOf(false).Staged.Count > 0) && Balance >= 0;

    /// <summary>Shows the window for a trade, with an empty offer.</summary>
    internal void Open(QuestTrade trade)
    {
        _trade = trade;
        foreach (Side side in _sides)
        {
            side.Staged.Clear();
            side.Offset = 0;
        }
        CancelDrag();
        Visible = true;
        Refresh();
    }

    /// <summary>Hides the window and forgets the trade and the offer.</summary>
    internal void Close()
    {
        _trade = null;
        foreach (Side side in _sides) side.Staged.Clear();
        CancelDrag();
        Visible = false;
    }

    /// <summary>Stages one more unit of the stack of a slot (left click). False when the slot is empty, the stack has no more units,
    /// the item has no price on that side or the balance does not cover it.</summary>
    internal bool Stage(bool buy, int slot)
    {
        if (_trade is not { IsOpen: true } || StackAt(buy, slot) is not { } stack || _trade.PriceOf(stack.Name, buy) is not { } price) return false;
        Dictionary<string, int> staged = SideOf(buy).Staged;
        int now = staged.GetValueOrDefault(stack.Name);
        if (now >= stack.Count || buy && price > Balance) return false;
        staged[stack.Name] = now + 1;
        Refresh();
        return true;
    }

    /// <summary>Stages every remaining unit of the stack of a slot that the money covers (Shift+click or a drag into the offer). False
    /// when nothing more can be staged.</summary>
    internal bool StageAll(bool buy, int slot)
    {
        bool any = false;
        while (Stage(buy, slot)) any = true;
        return any;
    }

    /// <summary>Takes the stack of a slot out of the offer, as much of it as the balance allows. False when none of it leaves.</summary>
    internal bool UnstageAll(bool buy, int slot)
    {
        bool any = false;
        while (Unstage(buy, slot)) any = true;
        return any;
    }

    /// <summary>Scrolls a side by rows (negative is up). False when it was already at that end.</summary>
    internal bool Scroll(bool buy, int rows)
    {
        Side side = SideOf(buy);
        int before = side.Offset;
        side.Offset = Math.Clamp(before + rows * Columns, 0, MaxOffset(buy));
        if (side.Offset == before) return false;
        Refresh();
        return true;
    }

    /// <summary>Takes one unit of the stack of a slot back out of the offer (right click). False when none is staged or the
    /// purchases of the offer need that sale.</summary>
    internal bool Unstage(bool buy, int slot)
    {
        if (StackAt(buy, slot) is not { } stack || !SideOf(buy).Staged.TryGetValue(stack.Name, out int now) ||
            !buy && _trade?.PriceOf(stack.Name, false) > Balance) return false;
        if (now <= 1) SideOf(buy).Staged.Remove(stack.Name);
        else SideOf(buy).Staged[stack.Name] = now - 1;
        Refresh();
        return true;
    }

    /// <summary>Makes the staged exchange (OK): see <see cref="QuestTrade.Exchange"/>. False, with nothing changed,
    /// when nothing is staged, the balance runs short or something does not fit.</summary>
    internal bool Confirm()
    {
        if (!CanConfirm || _trade is not { } trade) return false;
        bool done = trade.Exchange(SideOf(true).Staged, SideOf(false).Staged);
        foreach (Side side in _sides) side.Staged.Clear();
        _changed();
        Refresh();
        return done;
    }

    /// <summary>Leaves the window (Cancel).</summary>
    internal void Cancel() => _leave();

    /// <summary>Redraws both sides, the money and the summary.</summary>
    internal void Refresh()
    {
        foreach (Side side in _sides)
        {
            side.Offset = Math.Clamp(side.Offset, 0, MaxOffset(side.Buy));
            // An item the citizen or the player no longer has cannot stay staged.
            foreach (string name in side.Staged.Keys.ToList())
                if (!Stacks(side.Buy).Any(stack => stack.Name == name)) side.Staged.Remove(name);
            for (int i = 0; i < Slots; i++)
            {
                ItemAmount? stack = StackAt(side.Buy, i);
                ItemDefinition? item = stack == null ? null : _inventory.Catalog.Find(stack.Name);
                int staged = stack == null ? 0 : side.Staged.GetValueOrDefault(stack.Name);
                side.Icons[i].Texture = item?.Sprite == null ? null : _art.Texture(item.Sprite);
                int? price = item == null ? null : _trade?.PriceOf(item.Name, side.Buy);
                side.Icons[i].Item = item;
                side.Icons[i].TooltipText = item == null ? "" : _tip(item, !side.Buy, price);
                // What stays on its side and, our addition, how much of it is offered: "0(-5)".
                int left = (stack?.Count ?? 0) - staged;
                side.Counts[i].Text = staged > 0 ? string.Create(CultureInfo.InvariantCulture, $"{left}(-{staged})") : left > 1 ? left.ToString(CultureInfo.InvariantCulture) : "";
                side.Marks[i].Texture = side.Selected[i];
                side.Marks[i].Visible = staged > 0 && side.Selected[i] != null;
                side.Shades[i].Visible = stack != null && price == null;
            }
        }
        long net = Total(true) - Total(false);
        _rightMoney.Text = Balance.ToString(CultureInfo.InvariantCulture);
        _leftMoney.Text = net.ToString(CultureInfo.InvariantCulture);
        if (_ok != null) _ok.Modulate = CanConfirm ? Colors.White : new Color(1, 1, 1, 0.5f);
    }

    private Control? _ok;

    private Side SideOf(bool buy) => buy ? _sides[0] : _sides[1];

    // The stacks a side lists: the ones with a price first, then the ones that cannot be traded. Money is never one of them.
    private List<ItemAmount> Stacks(bool buy)
    {
        if (_trade is not { IsOpen: true } trade) return [];
        IEnumerable<ItemAmount> all = buy ? trade.Goods : _inventory.Stacks;
        return [.. all.Where(stack => !stack.Name.Equals(Inventory.MoneyName, StringComparison.OrdinalIgnoreCase)).OrderBy(stack => trade.PriceOf(stack.Name, buy) == null)];
    }

    private ItemAmount? StackAt(bool buy, int slot)
    {
        List<ItemAmount> stacks = Stacks(buy);
        int index = slot + SideOf(buy).Offset;
        return slot >= 0 && slot < Slots && index < stacks.Count ? stacks[index] : null;
    }

    // The offset past which a side shows no more stacks: whole rows, so the last row may be partly empty.
    private int MaxOffset(bool buy) => Math.Max(0, (Stacks(buy).Count - Slots + Columns - 1) / Columns * Columns);

    private long Total(bool buy) => _trade == null ? 0 : SideOf(buy).Staged.Sum(pair => (long)(_trade.PriceOf(pair.Key, buy) ?? 0) * pair.Value);

    private void Build()
    {
        XElement form = _art.Form("trade_1920x1080.xml");
        List<XElement> parts = [.. form.Descendants("form")];
        foreach (Side side in _sides) side.Resize(parts.Count(part => ((string?)part.Attribute("name"))?.StartsWith(side.Buy ? "l_slot" : "r_slot", StringComparison.Ordinal) == true));
        if (Slots == 0 || _sides[1].Icons.Length != Slots) throw new OpenPathologic.Formats.MalformedDataException("The barter form lacks some of its slots.");
        _panelWidth = Number(parts.FirstOrDefault(part => (string?)part.Attribute("name") == "panel_left")
            ?? throw new OpenPathologic.Formats.MalformedDataException("The barter form lacks its left panel."), "w");
        foreach (XElement part in parts)
        {
            string name = (string?)part.Attribute("name") ?? string.Empty;
            var rect = new Rect2(Number(part, "x"), Number(part, "y"), Number(part, "w"), Number(part, "h"));
            XElement? image = Image(part, "default");
            if (name.StartsWith("l_slot", StringComparison.Ordinal) || name.StartsWith("r_slot", StringComparison.Ordinal))
            {
                AddSlot(_sides[name[0] == 'l' ? 0 : 1], part, rect, image, SlotNumber(name));
                continue;
            }
            if (name.EndsWith("money_slot", StringComparison.Ordinal))
            {
                // The form gives the position and font only; ui_trade_money_slot.bin prints the number at (2, 35) from it.
                Label label = name[0] == 'l' ? _leftMoney : _rightMoney;
                int size = int.TryParse((string?)part.Element("font")?.Attribute("size"), NumberStyles.None, CultureInfo.InvariantCulture, out int font) ? font : 24;
                label.AddThemeFontSizeOverride("font_size", size);
                Place(label, new Rect2(rect.Position + new Vector2(2, 35), new Vector2(name[0] == 'l' ? 200 : 190, 60)));
                continue;
            }
            if (image == null || rect.Size.X <= 0 || rect.Size.Y <= 0) continue;
            var piece = new TextureRect
            {
                Texture = name == "trade_background" ? _art.Texture(image.Value.Trim()) : _art.Slice(image),
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.Scale,
                TextureFilter = CanvasItem.TextureFilterEnum.Nearest,
                MouseFilter = name is "ok_button" or "cancel_button" || name.Contains("scroll_button", StringComparison.Ordinal) ||
                    name.EndsWith("scrollbar", StringComparison.Ordinal) ? MouseFilterEnum.Stop : MouseFilterEnum.Ignore
            };
            Place(piece, name == "trade_background" ? new Rect2(0, 0, 1920, 1080) : rect);
            if (name.Contains("scroll_button", StringComparison.Ordinal))
                WireScrollButton(piece, part, image, name[0] == 'l', name.EndsWith("top", StringComparison.Ordinal) ? -1 : 1);
            else if (name.EndsWith("scrollbar", StringComparison.Ordinal))
                piece.GuiInput += input =>
                {
                    // Hypothesis: a click on the track pages towards the point, as in a window scrollbar.
                    if (input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click)
                        Scroll(name[0] == 'l', click.Position.Y < piece.Size.Y / 2 ? -PageRows : PageRows);
                };
            if (name is "ok_button" or "cancel_button")
            {
                bool ok = name == "ok_button";
                if (ok) _ok = piece;
                XElement? pressed = Image(part, "pressed");
                AtlasTexture normal = _art.Slice(image);
                AtlasTexture? down = pressed == null ? null : _art.Slice(pressed);
                piece.TooltipText = ok ? "Make the exchange" : "Leave";
                piece.GuiInput += input =>
                {
                    if (input is not InputEventMouseButton { ButtonIndex: MouseButton.Left } click) return;
                    piece.Texture = click.Pressed && down != null ? down : normal;
                    if (click.Pressed) return;
                    if (ok) Confirm();
                    else Cancel();
                };
            }
        }
        if (_sides.Any(side => side.Icons.Any(icon => icon == null)))
            throw new OpenPathologic.Formats.MalformedDataException("The barter form lacks some of its slots.");
        _ghost.Size = SlotRect(true, 0).Size;
        AddChild(_ghost);
    }

    private int PageRows => Slots / Columns;

    private int SlotNumber(string name) =>
        int.TryParse(name.AsSpan(6), NumberStyles.None, CultureInfo.InvariantCulture, out int number) && number >= 1 && number <= Slots ? number - 1
            : throw new OpenPathologic.Formats.MalformedDataException("A barter slot is not numbered within the form's slots.");

    // One arrow of a side's scrollbar: a click scrolls a row, with the form's pressed image while the button is down.
    private void WireScrollButton(TextureRect piece, XElement part, XElement image, bool buy, int rows)
    {
        XElement? pressed = Image(part, "pressed");
        AtlasTexture normal = _art.Slice(image);
        AtlasTexture? down = pressed == null ? null : _art.Slice(pressed);
        piece.GuiInput += input =>
        {
            if (input is not InputEventMouseButton { ButtonIndex: MouseButton.Left } click) return;
            piece.Texture = click.Pressed && down != null ? down : normal;
            if (click.Pressed) Scroll(buy, rows);
        };
    }

    /// <summary>The wheel: scrolls the side whose panel holds the point (design units) by a row per notch. False elsewhere.</summary>
    internal bool Wheel(Vector2 point, bool up)
    {
        bool left = point.X < _panelWidth;
        if (!left && point.X < 1920 - _panelWidth) return false;
        return Scroll(left, up ? -1 : 1);
    }

    public override void _GuiInput(InputEvent @event)
    {
        if (@event is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelUp or MouseButton.WheelDown } wheel)
            Wheel(wheel.Position, wheel.ButtonIndex == MouseButton.WheelUp);
    }

    /// <summary>Feeds the mouse events of a slot, in the slot's own coordinates (what <c>GuiInput</c> gives): a left click without
    /// movement stages a unit (the whole stack with Shift), the same press moved past a threshold drags the stack, the right click
    /// takes a unit back and the wheel scrolls the side.</summary>
    internal void SlotInput(bool buy, int slot, InputEvent input)
    {
        Vector2 origin = SlotRect(buy, slot).Position;
        switch (input)
        {
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelUp or MouseButton.WheelDown } wheel:
                Scroll(buy, wheel.ButtonIndex == MouseButton.WheelUp ? -1 : 1);
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.Right, Pressed: true }:
                Unstage(buy, slot);
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true } press:
                _press = new Drag(buy, slot, origin + press.Position);
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.Left } release when _press is { } held:
                CancelDrag();
                if (held.Active) Drop(held, origin + release.Position);
                else if (release.ShiftPressed) StageAll(held.Buy, held.Slot);
                else Stage(held.Buy, held.Slot);
                break;
            case InputEventMouseMotion motion when _press is { } moving && motion.ButtonMask.HasFlag(MouseButtonMask.Left):
                Vector2 point = origin + motion.Position;
                if (!moving.Active && point.DistanceTo(moving.Start) > DragThreshold) BeginDrag(moving);
                if (moving.Active) _ghost.Position = point - _ghost.Size / 2;
                break;
        }
    }

    private void BeginDrag(Drag drag)
    {
        if (SideOf(drag.Buy).Icons[drag.Slot].Texture is not { } texture || StackAt(drag.Buy, drag.Slot) == null) return;
        drag.Active = true;
        _ghost.Texture = texture;
        _ghost.Visible = true;
    }

    private void CancelDrag()
    {
        _press = null;
        _ghost.Visible = false;
    }

    // Hypothesis: the middle and the other side's panel are the offer (the whole stack goes in); the stack's own panel is where it came from.
    private void Drop(Drag drag, Vector2 point)
    {
        bool onOwn = drag.Buy ? point.X < _panelWidth : point.X >= 1920 - _panelWidth;
        if (!new Rect2(0, 0, 1920, 1080).HasPoint(point)) LastDrop = "cancel";
        else if (onOwn) LastDrop = UnstageAll(drag.Buy, drag.Slot) ? "unstage" : "cancel";
        else LastDrop = StageAll(drag.Buy, drag.Slot) ? "stage" : "cancel";
    }

    private void AddSlot(Side side, XElement part, Rect2 rect, XElement? image, int slot)
    {
        if (image != null)
            Place(new TextureRect
            {
                Texture = _art.Slice(image),
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.Scale,
                MouseFilter = MouseFilterEnum.Ignore
            }, rect);
        var icon = new ItemPicture(_art)
        {
            // The script draws the sprite at its own size from the slot's corner.
            StretchMode = TextureRect.StretchModeEnum.Keep,
            MouseFilter = MouseFilterEnum.Stop
        };
        icon.GuiInput += input => SlotInput(side.Buy, slot, input);
        var mark = new TextureRect
        {
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.Scale,
            MouseFilter = MouseFilterEnum.Ignore,
            Visible = false
        };
        Place(mark, rect);
        Place(icon, rect);
        var shade = new TextureRect
        {
            Texture = Image(part, "disabled") is { } off ? _art.Slice(off) : null,
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.Scale,
            MouseFilter = MouseFilterEnum.Ignore,
            Visible = false
        };
        Place(shade, rect.Grow(-2));
        var count = new Label
        {
            VerticalAlignment = VerticalAlignment.Bottom,
            MouseFilter = MouseFilterEnum.Ignore
        };
        count.AddThemeFontSizeOverride("font_size", int.TryParse((string?)part.Element("font")?.Attribute("size"), NumberStyles.None,
            CultureInfo.InvariantCulture, out int size) ? size : 18);
        Place(count, rect.Grow(-6));
        side.Icons[slot] = icon;
        side.Marks[slot] = mark;
        side.Shades[slot] = shade;
        side.Counts[slot] = count;
        side.Selected[slot] = Image(part, "selected") is { } picked ? _art.Slice(picked) : null;
    }

    private static XElement? Image(XElement part, string state) =>
        part.Elements("image").FirstOrDefault(image => (string?)image.Attribute("name") == state);

    private static float Number(XElement form, string name) =>
        float.TryParse((string?)form.Attribute(name), NumberStyles.Float, CultureInfo.InvariantCulture, out float value)
            ? value : throw new OpenPathologic.Formats.MalformedDataException("A UI form lacks its rectangle.");

    private void Place(Control control, Rect2 rect)
    {
        if (control.GetParent() == null) AddChild(control);
        control.Position = rect.Position;
        control.Size = rect.Size;
    }

    private sealed class Side(bool buy)
    {
        internal bool Buy { get; } = buy;
        internal Dictionary<string, int> Staged { get; } = [];
        internal int Offset { get; set; }
        internal ItemPicture[] Icons { get; private set; } = [];
        internal TextureRect[] Marks { get; private set; } = [];
        internal TextureRect[] Shades { get; private set; } = [];
        internal Label[] Counts { get; private set; } = [];
        internal AtlasTexture?[] Selected { get; private set; } = [];

        internal void Resize(int slots) => (Icons, Marks, Shades, Counts, Selected) =
            (new ItemPicture[slots], new TextureRect[slots], new TextureRect[slots], new Label[slots], new AtlasTexture?[slots]);
    }

    private sealed class Drag(bool buy, int slot, Vector2 start)
    {
        internal bool Buy { get; } = buy;
        internal int Slot { get; } = slot;
        internal Vector2 Start { get; } = start;
        internal bool Active { get; set; }
    }
}
