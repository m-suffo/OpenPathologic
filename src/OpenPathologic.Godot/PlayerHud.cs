using Godot;
using OpenPathologic.Formats;
using OpenPathologic.Runtime;
using System.Globalization;
using System.Xml.Linq;

namespace OpenPathologic.Godot;

/// <summary>What shows over the game while walking, after <c>ui_playerstat.bin</c> and <c>playerstat_base.xml</c>. Nothing is permanent:
/// a status bar shows at the top right for two seconds after its value changes, and stays while the value is critical; an item received
/// shows at the top left and a new letter or diary entry at the bottom left, four seconds each. Sizes are the art's own at 1920×1080,
/// scaled by height. The plague detector's reticle is the form <c>visir_1920x1080.xml</c>. The seconds a text stays are ours. Not thread-safe.</summary>
internal sealed partial class PlayerHud : CanvasLayer
{
    // ui_playerstat.bin: names, rows, margins and times.
    private const float BarSeconds = 2, IconSeconds = 4;
    private const float Margin = 20, RowStep = 25;
    // The script steps 60 for the archive's 52-pixel slot; the 1920×1080 slot is twice that, so its steps are too (provisional).
    private const float ItemMargin = 40, ItemStep = 120;
    private const float FillStart = 64;
    // The script reads a stat only when a message names it, so a slow drift shows nothing (captures 03 and 23, with the immunity just
    // under its half). Ours: a jump this large in one refresh counts as a message, because our combat sends none, and so does a drift
    // this far from the value last shown.
    private const double Jump = 0.005, Drift = 0.05;
    private static readonly (string Name, string Icon, Func<PlayerState, double> Value, Func<double, bool> IsCritical)[] Stats =
    [
        ("health", "health", state => state.Health, value => value <= 0.33),
        ("hunger", "hunger", state => state.Hunger, value => value >= 0.66),
        ("tiredness", "exhaustion", state => state.Tiredness, value => value >= 0.66),
        ("immunity", "immunity", state => state.Immunity, value => value < 0.5),
        ("infection", "infection", state => state.Disease, value => value >= 0.33),
        ("reputation", "reputation", state => state.Reputation, value => value <= 0.66)
    ];

    private readonly PlayerArt _art;
    private readonly Control _canvas = new() { MouseFilter = Control.MouseFilterEnum.Ignore };
    private readonly Bar[] _bars = new Bar[Stats.Length];
    private readonly List<ItemIcon> _items = [];
    private readonly Queue<string> _notices = [];
    private readonly TextureRect _notice = new() { MouseFilter = Control.MouseFilterEnum.Ignore, Visible = false };
    private double _noticeSeconds;
    private readonly Label _update = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        AutowrapMode = TextServer.AutowrapMode.WordSmart,
        Visible = false
    };
    private readonly Queue<string> _pending = [];
    private double _updateSeconds;
    private readonly Control _finder = new() { MouseFilter = Control.MouseFilterEnum.Ignore, Visible = false };
    private readonly List<TextureRect> _finderLevels = [];
    private readonly Control _finderCharge = new() { ClipContents = true, MouseFilter = Control.MouseFilterEnum.Ignore };
    private float _finderChargeWidth;

    internal PlayerHud(PlayerArt art)
    {
        _art = art;
        Layer = 5;
        AddChild(_canvas);
        BuildFinder();
        Place(_update, 460, 112, 1000, 96);
        _update.AddThemeFontSizeOverride("font_size", 27);
        OriginalFont.Shade(_update);
        _canvas.AddChild(_notice);
        Texture2D back = art.Texture("ui/ui_nerv_b.png"), fill = art.Texture("ui/ui_nerv_1.png");
        for (int i = 0; i < Stats.Length; i++)
        {
            _bars[i] = new Bar(back, fill, art.Texture($"ui/ui_nerv_{Stats[i].Icon}.png"));
            _canvas.AddChild(_bars[i].Root);
        }
    }

    /// <summary>Hides everything while a window with its own readouts covers the screen. The times stop too.</summary>
    internal void Cover(bool covered) => _canvas.Modulate = covered ? Colors.Transparent : Colors.White;

    /// <summary>The lit parts of the detector's scale, or 0 while it is off.</summary>
    internal int FinderLevel => _finder.Visible ? _finderLevels.Count(part => part.Visible) : 0;

    /// <summary>How much of the detector's charge bar is filled, 0 to 1.</summary>
    internal float FinderCharge => _finderCharge.Size.X / _finderChargeWidth;

    /// <summary>Shows the plague detector over the view while it is on, as <c>ui_playerstat.bin</c> does (R577).</summary>
    internal void ShowFinder(Plaguefinder finder)
    {
        _finder.Visible = finder.IsOn;
        for (int i = 0; i < _finderLevels.Count; i++) _finderLevels[i].Visible = i < finder.Level;
        _finderCharge.Size = new Vector2(_finderChargeWidth * finder.Charge / Plaguefinder.MaxCharge, _finderCharge.Size.Y);
    }

    private void BuildFinder()
    {
        _canvas.AddChild(_finder);
        foreach (XElement part in _art.Form("visir_1920x1080.xml").DescendantsAndSelf("form"))
        {
            if (UiForm.ImageOf(part, "default") is not { } image) continue;
            Rect2 rect = UiForm.RectOf(part);
            TextureRect picture = UiForm.Picture(_art.Slice(image), rect);
            _finder.AddChild(picture);
            if (UiForm.NameOf(part).StartsWith("vlevel", StringComparison.Ordinal)) _finderLevels.Add(picture);
            // ui_player_stats_bar.bin cuts r1, r2 or r3 at the value; here the three are the same picture.
            if (UiForm.ImageOf(part, "r1") is not { } full) continue;
            _finder.AddChild(_finderCharge);
            (_finderCharge.Position, _finderCharge.Size, _finderChargeWidth) = (rect.Position, rect.Size, rect.Size.X);
            _finderCharge.AddChild(UiForm.Picture(_art.Slice(full), new Rect2(Vector2.Zero, rect.Size)));
        }
        if (_finderLevels.Count != 4 || _finderChargeWidth <= 0) throw new MalformedDataException("The detector's form lacks its scale or its charge.");
    }

    /// <summary>The names of the status bars that show now, from top to bottom.</summary>
    internal IEnumerable<string> ShownBars => Stats.Where((_, i) => _bars[i].Root.Visible).Select(stat => stat.Name);

    /// <summary>The items on the screen, "+1 SHMOWDER" each, or empty.</summary>
    internal string ItemText => string.Join("   ", _items.Select(item => item.Text));

    /// <summary>The notice that shows: "mail", "diary" or empty.</summary>
    internal string NoticeIcon { get; private set; } = "";

    /// <summary>Shows the bar of one stat for a moment, as the script's window message asks. A value equal to the one last shown
    /// is skipped (ui_playerstat.bin R774): the item scripts announce every stat, also those they do not change.</summary>
    internal void ShowStat(string name, PlayerState state)
    {
        for (int i = 0; i < Stats.Length; i++)
        {
            if (Stats[i].Name != name) continue;
            double value = Math.Clamp(Stats[i].Value(state), 0, 1);
            if (value == _bars[i].Shown) continue;
            _bars[i].Live = value;
            _bars[i].Announce();
        }
        LayBars();
    }

    /// <summary>Shows a received item: its picture in a slot and the amount.</summary>
    internal void ShowItem(string title, Texture2D? sprite, int count)
    {
        var icon = new ItemIcon(string.Create(CultureInfo.InvariantCulture, $"+{count} {title}"), _art.Texture("ui/ui_hud_item_slot.png"), sprite, count);
        _items.Add(icon);
        _canvas.AddChild(icon.Root);
        LayItems();
    }

    /// <summary>Queues the letter ("mail") or diary ("diary") picture. They show one after another.</summary>
    internal void ShowNotice(string name)
    {
        if (NoticeIcon == name || _notices.Contains(name)) return;
        _notices.Enqueue(name);
        if (NoticeIcon.Length == 0) NextNotice();
    }

    internal string UpdateText => _update.Visible ? _update.Text : "";

    /// <summary>Shows a text line for a few seconds, after the ones already waiting.</summary>
    internal void ShowUpdate(string text)
    {
        if (_update.Visible)
        {
            _pending.Enqueue(text);
            return;
        }
        _update.Text = text;
        _update.Visible = true;
        _updateSeconds = 4;
    }

    /// <summary>Advances the times of everything shown, in real seconds.</summary>
    internal void Tick(double realSeconds)
    {
        if (_update.Visible && (_updateSeconds -= realSeconds) <= 0)
        {
            _update.Visible = false;
            if (_pending.TryDequeue(out string? text)) ShowUpdate(text);
        }
        foreach (Bar bar in _bars) bar.Seconds = Math.Max(0, bar.Seconds - realSeconds);
        foreach (ItemIcon item in _items) item.Seconds -= realSeconds;
        if (_items.RemoveAll(item => { if (item.Seconds > 0) return false; item.Root.QueueFree(); return true; }) > 0) LayItems();
        foreach (ItemIcon item in _items) item.Root.Modulate = new Color(1, 1, 1, (float)Math.Sqrt(item.Seconds / IconSeconds));
        if (NoticeIcon.Length == 0) return;
        _noticeSeconds -= realSeconds;
        if (_noticeSeconds <= 0) NextNotice();
        else _notice.Modulate = new Color(1, 1, 1, NoticeAlpha);
    }

    // It fades in and out once: half minus half the cosine of a whole turn.
    private float NoticeAlpha => 0.5f - 0.5f * (float)Math.Cos(Math.Tau * _noticeSeconds / IconSeconds);

    private void NextNotice()
    {
        NoticeIcon = _notices.TryDequeue(out string? name) ? name : "";
        _notice.Visible = NoticeIcon.Length > 0;
        if (!_notice.Visible) return;
        _noticeSeconds = IconSeconds;
        _notice.Texture = _art.Texture($"ui/ui_hud_{NoticeIcon}.png");
        _notice.Position = new Vector2(Margin, 1080 - 130);
        _notice.Modulate = new Color(1, 1, 1, NoticeAlpha);
    }

    private void LayItems()
    {
        for (int i = 0; i < _items.Count; i++) _items[i].Root.Position = new Vector2(ItemMargin + i * ItemStep, ItemMargin);
    }

    internal static string FormatClock(GameClock clock) =>
        string.Create(CultureInfo.InvariantCulture, $"{clock.TimeOfDay.Hour} : {clock.TimeOfDay.Minute:00}, Day {clock.Day}");

    private void Place(Control control, float x, float y, float width, float height)
    {
        _canvas.AddChild(control);
        control.Position = new Vector2(x, y);
        control.Size = new Vector2(width, height);
    }

    public override void _Ready()
    {
        Resize();
        GetViewport().SizeChanged += Resize;
    }

    public override void _ExitTree() => GetViewport().SizeChanged -= Resize;

    private void Resize()
    {
        Vector2 size = GetViewport().GetVisibleRect().Size;
        if (size.Y <= 0) return;
        float scale = size.Y / 1080;
        _canvas.Scale = Vector2.One * scale;
        _finder.Position = new Vector2((size.X / scale - 1920) / 2, 0);
        // The bars hang from the right edge, whatever the shape of the screen.
        foreach (Bar bar in _bars) bar.Root.Position = new Vector2(size.X / scale - Margin - bar.Width, bar.Root.Position.Y);
    }

    internal void Refresh(PlayerState state)
    {
        for (int i = 0; i < Stats.Length; i++)
        {
            Bar bar = _bars[i];
            double value = Math.Clamp(Stats[i].Value(state), 0, 1);
            double last = bar.Live ?? value;
            bar.Live = value;
            bar.Shown ??= value;
            if (Math.Abs(value - last) >= Jump || Math.Abs(value - bar.Shown.Value) >= Drift) bar.Announce();
        }
        LayBars();
    }

    // The bars that show, one under the other: a changed value fades out as a quarter of a sine over its two seconds, then a critical
    // one stays.
    private void LayBars()
    {
        float y = Margin;
        for (int i = 0; i < Stats.Length; i++)
        {
            Bar bar = _bars[i];
            if (bar.Shown is not { } value) continue;
            double alpha = bar.Seconds > 0 ? Math.Sin(bar.Seconds / BarSeconds * Math.PI / 2) : Stats[i].IsCritical(value) ? 1 : 0;
            bar.Root.Visible = alpha > 0;
            if (alpha <= 0) continue;
            bar.Root.Modulate = new Color(1, 1, 1, (float)alpha);
            bar.Root.Position = new Vector2(bar.Root.Position.X, y);
            bar.SetFill((float)(FillStart + (bar.Width - FillStart) * value));
            y += RowStep;
        }
    }

    private static TextureRect Sprite(Texture2D? texture) => new() { Texture = texture, MouseFilter = Control.MouseFilterEnum.Ignore };

    // One bar: the grey nerve, the red one cut at the value and the name, all three pictures of the same size.
    private sealed class Bar
    {
        internal Bar(Texture2D back, Texture2D fill, Texture2D name)
        {
            Width = back.GetWidth();
            Root.AddChild(Sprite(back));
            var clip = new Control { ClipContents = true, Size = back.GetSize(), MouseFilter = Control.MouseFilterEnum.Ignore };
            clip.AddChild(Sprite(fill));
            Root.AddChild(clip);
            SetFill = width => clip.Size = new Vector2(width, clip.Size.Y);
            Root.AddChild(Sprite(name));
        }

        internal Control Root { get; } = new() { MouseFilter = Control.MouseFilterEnum.Ignore, Visible = false };
        internal float Width { get; }
        internal double Seconds { get; set; }
        internal double? Live { get; set; }
        internal double? Shown { get; set; }

        internal void Announce()
        {
            Seconds = BarSeconds;
            Shown = Live;
        }

        /// <summary>Cuts the red nerve at a width.</summary>
        internal Action<float> SetFill { get; }
    }

    private sealed class ItemIcon
    {
        internal ItemIcon(string text, Texture2D slot, Texture2D? sprite, int count)
        {
            Text = text;
            Root.AddChild(Sprite(slot));
            TextureRect item = Sprite(sprite);
            item.Position = Vector2.One;
            Root.AddChild(item);
            if (count <= 1) return;
            var amount = new Label { Text = count.ToString(CultureInfo.InvariantCulture), Position = new Vector2(4, 70), MouseFilter = Control.MouseFilterEnum.Ignore };
            amount.AddThemeFontSizeOverride("font_size", 22);
            Root.AddChild(amount);
        }

        internal Control Root { get; } = new() { MouseFilter = Control.MouseFilterEnum.Ignore };
        internal string Text { get; }
        internal double Seconds { get; set; } = IconSeconds;
    }
}
