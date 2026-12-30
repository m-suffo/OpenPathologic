using Godot;
using OpenPathologic.Runtime;
using System.Globalization;
using System.Xml.Linq;

namespace OpenPathologic.Godot;

/// <summary>The window of <c>repair.xml</c> (ENG-52), after <c>ui_repair.bin</c>: four slots of worn things with the cost of each, a
/// scrollbar that moves them one by one, what the chosen ones cost and the money left. A click chooses and a right click takes back.
/// Drawn from <c>repair_1920x1080.xml</c>. Not thread-safe.</summary>
internal sealed partial class RepairWindow : CanvasLayer
{
    internal const int Slots = 4;
    private readonly PlayerArt _art;
    private readonly Inventory _inventory;
    private readonly Func<ItemDefinition, bool, int?, string> _tip;
    private readonly UiForm _form;
    private readonly TextureRect[] _marks = new TextureRect[Slots];
    private readonly ItemPicture[] _icons = new ItemPicture[Slots];
    private readonly Label[] _costs = new Label[Slots];
    private readonly Label _total, _left;
    private QuestRepair? _repair;
    private int _offset;

    internal RepairWindow(PlayerArt art, Inventory inventory, Func<ItemDefinition, bool, int?, string> tip)
    {
        _art = art;
        _inventory = inventory;
        _tip = tip;
        Layer = 20;
        Visible = false;
        _form = new UiForm(art, "repair_1920x1080.xml") { Theme = ItemPicture.TooltipTheme() };
        AddChild(_form);
        for (int i = 0; i < Slots; i++)
        {
            int slot = i;
            XElement part = Part($"slot0{i + 1}");
            Rect2 rect = UiForm.RectOf(part);
            // The original changes the slot's background, so the mark goes under the icon.
            _marks[i] = UiForm.Picture(art.Slice(UiForm.ImageOf(part, "selected") ??
                throw new OpenPathologic.Formats.MalformedDataException("A repair slot lacks its selected picture.")), rect);
            _form.AddChild(_marks[i]);
            _icons[i] = new ItemPicture(art) { StretchMode = TextureRect.StretchModeEnum.Keep, MouseFilter = Control.MouseFilterEnum.Stop, Position = rect.Position, Size = rect.Size };
            _icons[i].GuiInput += input =>
            {
                if (input is not InputEventMouseButton { Pressed: true } click) return;
                if (click.ButtonIndex == MouseButton.Left) Pick(slot, true);
                else if (click.ButtonIndex == MouseButton.Right) Pick(slot, false);
            };
            _form.AddChild(_icons[i]);
            _costs[i] = Number(part);
        }
        _total = Number(Part("sel_money_slot"));
        _left = Number(Part("money_slot"));
        _form.Moved += (_, place) => Scroll((int)Math.Round(place * Hidden));
        _form.Pressed += name => Close(name == "ok");
    }

    /// <summary>Raised when the window closes.</summary>
    internal event Action? Closed;

    private int Hidden => Math.Max(0, (_repair?.Offers.Count ?? 0) - Slots);

    internal void Open(QuestRepair repair)
    {
        _repair = repair;
        _offset = 0;
        _form.ArrowStep = Hidden > 0 ? 1.0 / Hidden : 0;
        _form.ShowKnob("scrollbar", Hidden > 0);
        _form.SetSlider("scrollbar", 0);
        Visible = true;
        Refresh();
    }

    /// <summary>Closes the window and lets the script go on with the choice, or with nothing.</summary>
    internal void Close(bool accept)
    {
        if (!Visible) return;
        Visible = false;
        _repair?.Close(accept);
        _repair = null;
        Closed?.Invoke();
    }

    /// <summary>The item shown in a slot, or null.</summary>
    internal string? SlotItem(int slot) => _repair != null && _offset + slot < _repair.Offers.Count ? _repair.Offers[_offset + slot].Item : null;

    /// <summary>The middle of a slot on the screen, for the checks.</summary>
    internal Vector2 SlotCenter(int slot) => _icons[slot].GetGlobalTransformWithCanvas() * (_icons[slot].Size / 2);

    /// <summary>A click on a slot: chooses its item or takes it back. False when nothing changed.</summary>
    internal bool Pick(int slot, bool choose)
    {
        if (_repair == null || !(choose ? _repair.Choose(_offset + slot) : _repair.TakeBack(_offset + slot))) return false;
        Refresh();
        return true;
    }

    internal void Scroll(int offset)
    {
        _offset = Math.Clamp(offset, 0, Hidden);
        _form.SetSlider("scrollbar", Hidden > 0 ? (double)_offset / Hidden : 0);
        Refresh();
    }

    public override void _Process(double delta)
    {
        if (!Visible) return;
        // The people who opened it can go away.
        if (_repair is not { IsOpen: true }) Close(false);
        Vector2 size = GetViewport().GetVisibleRect().Size;
        float scale = Math.Min(size.X / 1920, size.Y / 1080);
        _form.Scale = Vector2.One * scale;
        _form.Position = (size - new Vector2(1920, 1080) * scale) / 2;
    }

    public override void _Input(InputEvent @event)
    {
        if (!Visible || @event is not InputEventKey { PhysicalKeycode: Key.Escape, Pressed: true, Echo: false }) return;
        GetViewport().SetInputAsHandled();
        Close(false);
    }

    private void Refresh()
    {
        if (_repair == null) return;
        for (int i = 0; i < Slots; i++)
        {
            int index = _offset + i;
            (string Item, int Cost)? offer = index < _repair.Offers.Count ? _repair.Offers[index] : null;
            ItemDefinition? item = offer == null ? null : _inventory.Catalog.Find(offer.Value.Item);
            _marks[i].Visible = offer != null && _repair.IsChosen(index);
            _icons[i].Texture = item?.Sprite == null ? null : _art.Texture(item.Sprite);
            _icons[i].Item = item;
            _icons[i].TooltipText = item == null ? "" : _tip(item, true, null);
            _costs[i].Text = offer == null ? "" : Text(offer.Value.Cost);
        }
        _total.Text = Text(_repair.Total);
        _left.Text = Text(_repair.MoneyLeft);
    }

    private static string Text(int number) => number.ToString(CultureInfo.InvariantCulture);

    private XElement Part(string name) => _form.Root.Descendants("form").FirstOrDefault(part => UiForm.NameOf(part) == name)
        ?? throw new OpenPathologic.Formats.MalformedDataException("The repair form lacks an expected part.");

    // ui_repair_slot.bin and ui_trade_money_slot.bin print their number at (2, 35).
    private Label Number(XElement slot) => UiForm.Write(_form, "", UiForm.RectOf(slot).Position + new Vector2(2, 35), Colors.White,
        int.TryParse((string?)slot.Element("font")?.Attribute("size"), NumberStyles.None, CultureInfo.InvariantCulture, out int size) ? size : 18);
}
