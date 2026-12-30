using System.Globalization;
using System.Xml.Linq;
using Godot;
using OpenPathologic.Formats.Maps;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Formats.Vfs;
using OpenPathologic.Runtime;

namespace OpenPathologic.Godot;

/// <summary>The map itself, as <c>ui_map.bin</c> draws it: the town with its marks and the player, moved by dragging and brought closer
/// with the wheel. A mark tells its texts under the cursor, and a building its name. Coordinates of the map are pixels of <c>city.tex</c>.</summary>
internal sealed partial class TownMapView : Control
{
    /// <summary>The closest view of the original, two screen units per pixel.</summary>
    internal const float MaxScale = 2;
    internal const float WheelStep = 1.1f, ButtonStep = 1.4f;
    private const float KeySpeed = 500, MarkRadius = 30, DragThreshold = 6;
    private const int TipWidth = 300, TipMargin = 16, MarkSize = 32;

    // Drawn in this order. Kind 2 exists in no form.
    private static readonly (int Kind, string Image)[] MarkImages = [(3, "info_mark"), (0, "quest_mark"), (1, "mainquest_mark")];

    private readonly PlayerArt _art;
    private readonly QuestWorld _quests;
    private readonly Dictionary<int, Texture2D> _markImages = [];
    private readonly Dictionary<int, ImageTexture> _outlines = [];
    private readonly Dictionary<int, string> _names;
    private readonly Texture2D _town;
    private readonly Texture2D? _player;
    private readonly Control _tip = new() { MouseFilter = MouseFilterEnum.Ignore, Visible = false };
    private readonly TextureRect _tipBack = new() { ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Tile, MouseFilter = MouseFilterEnum.Ignore };
    private readonly ReferenceRect _tipBorder = new() { BorderColor = new Color(0.45f, 0.45f, 0.45f), EditorOnly = false, BorderWidth = 1, MouseFilter = MouseFilterEnum.Ignore };
    private readonly Label _tipText = new() { AutowrapMode = TextServer.AutowrapMode.WordSmart, MouseFilter = MouseFilterEnum.Ignore };
    private MapMarkLocation[] _marks = [];
    private Vector2 _center;
    private float _scale;
    private int _place = -1;
    private bool _pressed;
    private float _dragged;

    internal TownMapView(PlayerArt art, QuestWorld quests, XElement form)
    {
        _art = art;
        _quests = quests;
        ClipContents = true;
        MouseFilter = MouseFilterEnum.Stop;
        Map = LoadMap(art.Directory);
        _town = Opaque(art.Texture(Map.Picture));
        _names = Names(art.Directory);
        XElement? Image(string name) => form.Descendants("image").FirstOrDefault(i => (string?)i.Attribute("name") == name);
        foreach ((int kind, string name) in MarkImages)
            if (Image(name) is { } picture) _markImages[kind] = art.Slice(picture);
        _player = Image("player") is { } arrow ? art.Texture(arrow.Value.Trim()) : null;
        _tipBack.Texture = art.Texture("ui/ui_tooltip_bg.png");
        _tipText.AddThemeFontSizeOverride("font_size", 16);
        _tipText.AddThemeColorOverride("font_color", new Color(0.647f, 0.647f, 0.647f));
        foreach (Control part in new Control[] { _tipBack, _tipText, _tipBorder }) _tip.AddChild(part);
        AddChild(_tip);
        MouseExited += () => Point(null);
    }

    /// <summary>Raised with the original scene X and Z of a point clicked without dragging.</summary>
    internal event Action<Vector2>? Picked;

    internal TownMap Map { get; }
    internal int MarkCount => _marks.Count(mark => mark.Position != null && _markImages.ContainsKey(mark.Mark.Kind));
    internal float ViewScale => _scale;
    internal string TipText => _tip.Visible ? _tipText.Text : "";
    internal float MinScale => Size.X / Map.Width;

    /// <summary>The map as the state of the world leaves it: an unset view shows the whole width around the player.</summary>
    internal void Open()
    {
        _marks = [.. _quests.LocateMarks()];
        MapFocus focus = _quests.MapView ?? new MapFocus(0, 0, 0);
        _scale = Math.Clamp(focus.Scale, MinScale, MaxScale);
        _center = _quests.MapView == null && PlayerSpot is { } spot ? spot : ToMap(focus.X, focus.Z);
        Settle();
        Point(null);
    }

    /// <summary>Remembers the view for the next time.</summary>
    internal void Keep()
    {
        var at = Map.ToScene(new System.Numerics.Vector2(_center.X, _center.Y));
        _quests.MapView = new MapFocus(at.X, at.Y, _scale);
    }

    internal Vector2 ToMap(float x, float z)
    {
        var pixel = Map.ToPicture(x, z);
        return new Vector2(pixel.X, pixel.Y);
    }

    /// <summary>Where a pixel of the map falls in this control.</summary>
    internal Vector2 ToView(Vector2 pixel) => (pixel - _center) * _scale + Size / 2;

    private Vector2 ToPixel(Vector2 view) => (view - Size / 2) / _scale + _center;

    /// <summary>The player's place: where they stand in the town, or the <c>pt_gmap_</c> locator of the building they are in.</summary>
    internal Vector2? PlayerSpot
    {
        get
        {
            if (InTown) return _quests.PlayerPosition is { } feet ? ToMap(feet.X, feet.Z) : null;
            // The town names the house; the file adds whose campaign it is.
            string scene = Path.GetFileNameWithoutExtension(_quests.World.PlayerScene ?? "").Replace(_quests.World.Hero.SceneSuffix, "", StringComparison.OrdinalIgnoreCase);
            return WorldStart.FindLocator(_quests.OutdoorPoints, "pt_gmap_" + scene) is { } point ? ToMap(point.Position.X, point.Position.Z) : null;
        }
    }

    private bool InTown => _quests.TownShown ?? _quests.World.PlayerScene == WorldStart.OutdoorScene;

    /// <summary>Changes the scale keeping the point under <paramref name="anchor"/> (the middle by default) where it is.</summary>
    internal void ZoomBy(float factor, Vector2? anchor = null)
    {
        Vector2 at = anchor ?? Size / 2, pixel = ToPixel(at);
        _scale = Math.Clamp(_scale * factor, MinScale, MaxScale);
        _center = pixel - (at - Size / 2) / _scale;
        Settle();
    }

    internal void Pan(Vector2 view)
    {
        _center -= view / _scale;
        Settle();
    }

    // The picture always covers the window.
    private void Settle()
    {
        Vector2 half = Size / 2 / _scale;
        var whole = new Vector2(Map.Width, Map.Height);
        _center = new Vector2(half.X * 2 >= whole.X ? whole.X / 2 : Math.Clamp(_center.X, half.X, whole.X - half.X),
            half.Y * 2 >= whole.Y ? whole.Y / 2 : Math.Clamp(_center.Y, half.Y, whole.Y - half.Y));
        QueueRedraw();
    }

    public override void _Process(double delta)
    {
        if (!IsVisibleInTree()) return;
        Vector2 way = Vector2.Zero;
        if (Input.IsPhysicalKeyPressed(Key.Left) || KeyMap.IsHeld(KeyMap.Left)) way.X++;
        if (Input.IsPhysicalKeyPressed(Key.Right) || KeyMap.IsHeld(KeyMap.Right)) way.X--;
        if (Input.IsPhysicalKeyPressed(Key.Up) || KeyMap.IsHeld(KeyMap.Forward)) way.Y++;
        if (Input.IsPhysicalKeyPressed(Key.Down) || KeyMap.IsHeld(KeyMap.Back)) way.Y--;
        if (way != Vector2.Zero) Pan(way * KeySpeed * (float)delta);
        QueueRedraw();
    }

    public override void _GuiInput(InputEvent @event)
    {
        switch (@event)
        {
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelUp or MouseButton.WheelDown } wheel:
                ZoomBy(wheel.ButtonIndex == MouseButton.WheelUp ? WheelStep : 1 / WheelStep, wheel.Position);
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.Left } button:
                if (button.Pressed) (_pressed, _dragged) = (true, 0);
                else if (_pressed)
                {
                    _pressed = false;
                    if (_dragged < DragThreshold) Pick(button.Position);
                }
                break;
            case InputEventMouseMotion motion:
                if (_pressed && motion.ButtonMask.HasFlag(MouseButtonMask.Left))
                {
                    _dragged += motion.Relative.Length();
                    if (_dragged >= DragThreshold) Pan(motion.Relative);
                }
                Point(motion.Position);
                break;
        }
    }

    internal void Pick(Vector2 view)
    {
        Vector2 pixel = ToPixel(view);
        var scene = Map.ToScene(new System.Numerics.Vector2(pixel.X, pixel.Y));
        Picked?.Invoke(new Vector2(scene.X, scene.Y));
    }

    /// <summary>Shows what is under the cursor: the texts of the marks around it, the newest first, or the name of the building.</summary>
    internal void Point(Vector2? cursor)
    {
        _place = -1;
        string text = "";
        if (cursor is { } at)
        {
            MapMarkLocation[] near = [.. _marks.Where(mark => mark.Position is { } point && _markImages.ContainsKey(mark.Mark.Kind) &&
                ToView(ToMap(point.X, point.Z)).DistanceTo(at) < MarkRadius).OrderByDescending(mark => mark.Mark.Hours)];
            if (near.Length > 0) text = string.Join('\n', near.Select(mark => $"{Hour(mark.Mark.Hours)} {mark.Text ?? mark.Mark.Locator}"));
            else
            {
                Vector2 pixel = ToPixel(at);
                int place = Map.PlaceAt((int)MathF.Floor(pixel.X), (int)MathF.Floor(pixel.Y));
                if (_names.TryGetValue(place, out string? name)) (text, _place) = (name.Trim(), place);
            }
            if (text.Length > 0) PlaceTip(text, at);
        }
        _tip.Visible = text.Length > 0;
    }

    private static string Hour(float hours)
    {
        int minutes = (int)(hours * 60);
        return string.Create(CultureInfo.InvariantCulture, $"{minutes / 60 % 24}:{minutes % 60:00}");
    }

    private void PlaceTip(string text, Vector2 cursor)
    {
        float width = TipWidth - 2 * TipMargin;
        _tipText.Text = text;
        _tipText.Position = Vector2.One * TipMargin;
        float height = _tipText.GetThemeFont("font").GetMultilineStringSize(text, HorizontalAlignment.Left, width, 16).Y;
        _tipText.Size = new Vector2(width, height);
        var size = new Vector2(TipWidth, height + 2 * TipMargin);
        _tipBack.Size = _tipBorder.Size = _tip.Size = size;
        // On the other side of the cursor when it does not fit.
        _tip.Position = new Vector2(cursor.X + size.X > Size.X ? cursor.X - size.X : cursor.X,
            cursor.Y + size.Y <= Size.Y ? cursor.Y : Math.Max(0, cursor.Y - size.Y));
    }

    public override void _Draw()
    {
        DrawTextureRect(_town, new Rect2(ToView(Vector2.Zero), new Vector2(Map.Width, Map.Height) * _scale), false);
        if (ShowsDisease)
            for (int i = 0; i < Map.Districts.Count; i++)
            {
                if (DistrictColor(i) is not { } color) continue;
                foreach (var polygon in Map.Districts[i])
                {
                    // Convex, but some are thinner than Godot's own triangulation accepts.
                    Vector2[] points = [.. polygon.Select(point => ToView(ToMap(point.X, point.Y)))];
                    int[] fan = [.. Enumerable.Range(1, Math.Max(0, points.Length - 2)).SelectMany(k => new[] { 0, k, k + 1 })];
                    if (fan.Length > 0) RenderingServer.CanvasItemAddTriangleArray(GetCanvasItem(), fan, points, [color]);
                }
            }
        if (_place >= 0 && Map.Places.FirstOrDefault(place => place.Id == _place) is { } lit)
            DrawTextureRect(Outline(lit), new Rect2(ToView(new Vector2(lit.Left, lit.Top)), new Vector2(lit.Right - lit.Left + 1, lit.Bottom - lit.Top + 1) * _scale), false,
                new Color(1, 1, 1, 0.25f));
        foreach ((int kind, _) in MarkImages)
            foreach (MapMarkLocation mark in _marks)
                if (mark.Mark.Kind == kind && mark.Position is { } point && _markImages.TryGetValue(kind, out Texture2D? picture))
                    DrawTextureRect(picture, new Rect2(ToView(ToMap(point.X, point.Z)) - Vector2.One * MarkSize / 2, Vector2.One * MarkSize), false);
        if (_player == null || PlayerSpot is not { } spot) return;
        // The arrow points up. Outside it turns with the player: forward is (-sin yaw, -cos yaw) in X/Z, the same way on the map.
        float turn = InTown && GetViewport().GetCamera3D()?.GetParent() is Node3D body ? -body.GlobalRotation.Y : 0;
        DrawSetTransform(ToView(spot), turn);
        DrawTexture(_player, -_player.GetSize() / 2);
        DrawSetTransform(Vector2.Zero);
    }

    /// <summary>The districts take the colour of the disease only on the days whose map the player bought (<c>RMap</c> and the day).</summary>
    internal bool ShowsDisease => _quests.World.Variables.GetValueOrDefault(FormattableString.Invariant($"RMap{_quests.Host.Clock.Day}")) is not (null or 0 or 0f or false);

    // ui_map.bin: red for the infected ones and black for the burnt ones, both half transparent.
    internal Color? DistrictColor(int district) =>
        (_quests.World.Variables.GetValueOrDefault(FormattableString.Invariant($"Region{district}State")) is int state ? state % 3 : 0) switch
        {
            1 => new Color(0.5f, 0, 0, 0.5f),
            2 => new Color(0, 0, 0, 0.5f),
            _ => null
        };

    private ImageTexture Outline(MapPlace place)
    {
        if (_outlines.TryGetValue(place.Id, out ImageTexture? cached)) return cached;
        int width = place.Right - place.Left + 1, height = place.Bottom - place.Top + 1;
        var pixels = new byte[width * height * 2];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int at = (y * width + x) * 2;
                pixels[at] = 255;
                pixels[at + 1] = (byte)(Map.PlaceAt(place.Left + x, place.Top + y) == place.Id ? 255 : 0);
            }
        using Image image = Image.CreateFromData(width, height, false, Image.Format.La8, pixels);
        return _outlines[place.Id] = ImageTexture.CreateFromImage(image);
    }

    // The alpha of city.tex draws the borders of the districts; the paper itself is opaque.
    private static ImageTexture Opaque(Texture2D texture)
    {
        using Image image = texture.GetImage();
        if (image.IsCompressed() && image.Decompress() != Error.Ok) throw new Formats.UnsupportedFormatException("Could not decompress the town map.");
        image.ClearMipmaps();
        image.Convert(Image.Format.Rgb8);
        return ImageTexture.CreateFromImage(image);
    }

    internal static TownMap LoadMap(string directory)
    {
        using var archive = VfsArchive.Open(Path.Combine(directory, "Scenes.vfs"), useCp1251: true);
        int budget = TownMap.MaxSize;
        return TownMap.Parse(RoomBuilder.Read(archive, archive.GetEntry("city.map"), TownMap.MaxSize, ref budget));
    }

    private static Dictionary<int, string> Names(string directory)
    {
        using var archive = VfsArchive.Open(Path.Combine(directory, "Strings.vfs"), useCp1251: true);
        int budget = 1024 * 1024;
        return PlayerArt.ParseUiStrings(RoomBuilder.Read(archive, archive.GetEntry("map.txt"), budget, ref budget));
    }
}
