#if IMPORTED_SCENE
using Godot;
using OpenPathologic.Formats;
using System.Globalization;
using System.Xml.Linq;

namespace OpenPathologic.Godot;

/// <summary>The list of saved games: <c>save.xml</c> and <c>load.xml</c> with the rows of <c>ui_save.bin</c> and <c>ui_load.bin</c>.
/// Saving shows an empty place first and leaves the quick save out. Not thread-safe.</summary>
internal sealed partial class SaveWindow : Control
{
    // ui_save.bin: a row is 121 high; the texts start at 129 and the buttons are 67 below its top.
    private const int RowHeight = 121, TextX = 129, ButtonY = 67, CrossX = 248, CrossY = 68, Separator = 105, WheelStep = 40;
    private const string Scrollbar = "scrollbar";
    // ui.txt.
    private const int QuickText = 17, GameTimeText = 18, SaveTimeText = 19, FirstMonth = 20, EmptyText = 32, FirstHeroText = 500;
    private readonly PlayerArt _art;
    private readonly bool _saves;
    private readonly string _folder;
    private readonly UiForm _form;
    private readonly XElement _part;
    private readonly Control _view = new() { ClipContents = true, MouseFilter = MouseFilterEnum.Stop };
    private readonly Control _rows = new() { MouseFilter = MouseFilterEnum.Ignore };
    private List<SaveSlot?> _slots = [];

    internal SaveWindow(PlayerArt art, string folder, bool saves)
    {
        (_art, _folder, _saves) = (art, folder, saves);
        Size = new Vector2(1920, 1080);
        MouseFilter = MouseFilterEnum.Ignore;
        _form = new UiForm(art, saves ? "save_1920x1080.xml" : "load_1920x1080.xml");
        AddChild(_form);
        AddChild(new UiForm(art, "sys_border_1920x1080.xml"));
        string script = saves ? "ui_save.bin" : "ui_load.bin";
        _part = _form.Root.Descendants("form").First(part => (string?)part.Attribute("script") == script);
        Rect2 area = UiForm.RectOf(_part);
        (_view.Position, _view.Size) = (area.Position, area.Size);
        AddChild(_view);
        _view.AddChild(_rows);
        _form.Moved += (_, _) => Place();
        _view.GuiInput += input =>
        {
            if (input is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelUp or MouseButton.WheelDown } wheel) return;
            if (Room > 0) _form.MoveSlider(Scrollbar, _form.SliderPlace(Scrollbar) + (wheel.ButtonIndex == MouseButton.WheelUp ? -WheelStep : WheelStep) / Room);
        };
        Refresh();
    }

    /// <summary>Raised with the chosen game, or null for the empty place.</summary>
    internal event Action<SaveSlot?>? Picked;

    /// <summary>The rows in order; null is the empty place.</summary>
    internal IReadOnlyList<SaveSlot?> Slots => _slots;

    private float Room => Math.Max(0, _slots.Count * RowHeight - _view.Size.Y);

    /// <summary>Presses the button of a row. A game that cannot be read does not load.</summary>
    internal void Pick(int row)
    {
        if (_slots[row] is { Elapsed: null } && !_saves) return;
        Picked?.Invoke(_slots[row]);
    }

    /// <summary>Reads the folder again.</summary>
    internal void Refresh()
    {
        IReadOnlyList<SaveSlot> found = SaveSlots.List(_folder);
        _slots = _saves ? [null, .. found.Where(slot => !slot.IsQuick)] : [.. found];
        foreach (Node old in _rows.GetChildren())
        {
            _rows.RemoveChild(old);
            old.QueueFree();
        }
        for (int row = 0; row < _slots.Count; row++) AddRow(row);
        _form.ShowKnob(Scrollbar, Room > 0);
        _form.SetSlider(Scrollbar, _form.SliderPlace(Scrollbar));
        Place();
    }

    private void Place() => _rows.Position = Vector2.Up * (float)Math.Round(Room * _form.SliderPlace(Scrollbar));

    private AtlasTexture Slice(string name) => _art.Slice(UiForm.ImageOf(_part, name) ?? throw new MalformedDataException("The list of saved games lacks a picture."));

    private string Text(int id) => _art.Strings.GetValueOrDefault(id, "").Trim();

    private void AddRow(int index)
    {
        SaveSlot? slot = _slots[index];
        var row = new Control { Position = Vector2.Down * (index * RowHeight), MouseFilter = MouseFilterEnum.Ignore };
        _rows.AddChild(row);
        const int width = SaveSlots.PictureWidth, height = SaveSlots.PictureHeight;
        var frame = new Rect2(0, 0, width, height);
        // The load form names no "shot_black"; the window's own background shows there.
        if (slot?.Picture is { } picture) row.AddChild(UiForm.Picture(picture, frame));
        else if (UiForm.ImageOf(_part, "shot_black") is { } black) row.AddChild(UiForm.Picture(_art.Slice(black), frame));
        AtlasTexture border = Slice("shot_border");
        foreach (Rect2 side in new Rect2[] { new(0, 0, width, 1), new(0, height - 1, width, 1), new(0, 0, 1, height), new(width - 1, 0, 1, height) })
            row.AddChild(UiForm.Picture(border, side));

        if (slot == null) UiForm.Write(row, Text(EmptyText), new Vector2(TextX, 47), UiForm.Grey);
        else
        {
            UiForm.Write(row, Text(slot.IsQuick ? QuickText : FirstHeroText + slot.Hero.Branch), new Vector2(TextX, 7), UiForm.Grey);
            UiForm.Write(row, slot.Elapsed is { } elapsed ? GameTime(elapsed) : "????", new Vector2(TextX, 26), Colors.White, size: 12);
            UiForm.Write(row, SaveTime(slot.SavedAt), new Vector2(TextX, 47), UiForm.Grey);
            AddButton(row, "button_x", "button_x_pressed", null, new Vector2(CrossX, CrossY), () => Discard(slot));
        }
        string word = _saves ? slot == null ? "button_save" : "button_overwrite" : "button_text";
        AddButton(row, "button", "button_pressed", word, new Vector2(TextX, ButtonY), () => Pick(index));
        AtlasTexture line = Slice("separator");
        row.AddChild(UiForm.Picture(line, new Rect2(0, Separator, _view.Size.X, 1)));
    }

    private void Discard(SaveSlot slot)
    {
        if (SaveSlots.Discard(slot)) Refresh();
    }

    private void AddButton(Control row, string normal, string held, string? word, Vector2 at, Action act)
    {
        AtlasTexture up = Slice(normal), down = Slice(held);
        // The cross is 20×23; the wide button 104×24, like the form's others.
        var place = new Rect2(at, up.GetSize());
        TextureRect button = UiForm.Picture(up, place);
        button.MouseFilter = MouseFilterEnum.Pass;
        if (word != null) button.AddChild(UiForm.Picture(Slice(word), new Rect2(Vector2.Zero, place.Size)));
        button.GuiInput += input =>
        {
            if (input is not InputEventMouseButton { ButtonIndex: MouseButton.Left } click) return;
            button.Texture = click.Pressed ? down : up;
            // Later: the action may take this row away while its input is still being handled.
            if (!click.Pressed && new Rect2(Vector2.Zero, place.Size).HasPoint(click.Position)) Callable.From(act).CallDeferred();
        };
        row.AddChild(button);
    }

    private string GameTime(TimeSpan elapsed) => Fill(Text(GameTimeText), elapsed.Days + 1, elapsed.Hours, elapsed.Minutes);

    private string SaveTime(DateTime at) => Fill(Text(SaveTimeText), at.Day, Text(FirstMonth + at.Month - 1), at.Hour, at.Minute, at.Second);

    // The game's own printf patterns, which only use %d, %02d and %s.
    internal static string Fill(string pattern, params object[] values)
    {
        foreach (object value in values)
        {
            int at = pattern.IndexOf('%');
            if (at < 0) break;
            int end = at + 1;
            while (end < pattern.Length && char.IsAsciiDigit(pattern[end])) end++;
            string text = value is int number ? number.ToString(end > at + 1 ? "00" : "0", CultureInfo.InvariantCulture) : (string)value;
            pattern = pattern[..at] + text + pattern[Math.Min(end + 1, pattern.Length)..];
        }
        return pattern;
    }
}
#endif
