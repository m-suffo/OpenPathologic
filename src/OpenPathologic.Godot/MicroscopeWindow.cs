using Godot;
using OpenPathologic.Formats;
using OpenPathologic.Runtime;
using System.Globalization;
using System.Xml.Linq;

namespace OpenPathologic.Godot;

/// <summary>The microscope window of <c>ShowWindow "microscope.xml"</c> (ENG-43q), laid out from <c>microscope_1920x1080.xml</c>:
/// a black base, the video area at 308,0 (1304×978) with the eyepiece image over it, and below it the samples the player
/// carries (items with the <c>Microscope</c> property, <see cref="Microscope"/>) in the slot frames of <c>inventory_base</c>.
/// Picking a sample shows its video name and sets the <c>microscope_&lt;item&gt;</c> world variable, as <c>ui_microscope.bin</c>
/// does. The videos are WMV and there is no decoder here: the area names the file instead of playing it. The slot positions
/// (the same as the inventory's bar) and the text are mine, not decoded. Not thread-safe.</summary>
internal sealed partial class MicroscopeWindow : CanvasLayer
{
    private const int SlotCount = 12;
    private const float SlotSize = 52;
    private readonly PlayerArt _art;
    private readonly Inventory _inventory;
    private readonly Action<string, object?> _setVariable;
    private readonly Control _canvas = new();
    private readonly Label _video = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        AutowrapMode = TextServer.AutowrapMode.WordSmart,
        MouseFilter = Control.MouseFilterEnum.Ignore
    };
    private readonly TextureRect[] _icons = new TextureRect[SlotCount];
    private readonly Label[] _counts = new Label[SlotCount];
    private readonly TextureRect[] _marks = new TextureRect[SlotCount];
    private readonly AtlasTexture? _selectedImage;
    private IReadOnlyList<MicroscopeSample> _samples = [];

    internal MicroscopeWindow(PlayerArt art, Inventory inventory, Action<string, object?> setVariable)
    {
        _art = art;
        _inventory = inventory;
        _setVariable = setVariable;
        Layer = 20;
        Visible = false;
        AddChild(_canvas);
        XElement form = art.Form("microscope_1920x1080.xml");
        XElement? baseForm = Form(form, "base");
        XElement? videoForm = Form(form, "video");
        if (baseForm == null || videoForm == null) throw new MalformedDataException("The microscope form lacks its base or video area.");
        Place(new ColorRect { Color = Colors.Black, MouseFilter = Control.MouseFilterEnum.Stop }, 0, 0, Number(baseForm, "w"), Number(baseForm, "h") + 102);
        Rect2 area = new(Number(videoForm, "x"), Number(videoForm, "y"), Number(videoForm, "w"), Number(videoForm, "h"));
        Place(_video, area.Position.X, area.Position.Y, area.Size.X, area.Size.Y);
        _video.AddThemeFontSizeOverride("font_size", 28);
        // The eyepiece image covers the video area.
        if (videoForm.Elements("image").FirstOrDefault(image => (string?)image.Attribute("name") == "ocular") is { } ocular)
        {
            HasOcular = true;
            Place(new TextureRect
            {
                Texture = art.Slice(ocular),
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.Scale,
                MouseFilter = Control.MouseFilterEnum.Ignore
            }, area.Position.X, area.Position.Y, area.Size.X, area.Size.Y);
        }
        XElement bar = art.Form("inventory_base_1920x1080.xml");
        XElement? slotForm = bar.Descendants("form").FirstOrDefault(part => (string?)part.Attribute("name") == "slot01");
        XElement? frame = StateImage(slotForm, "default");
        _selectedImage = StateImage(slotForm, "selected") is { } picked ? art.Slice(picked) : null;
        for (int i = 0; i < SlotCount; i++)
        {
            float x = 570 + i * 60, y = 1021;
            if (frame != null)
                Place(new TextureRect
                {
                    Texture = art.Slice(frame),
                    ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                    StretchMode = TextureRect.StretchModeEnum.Scale,
                    MouseFilter = Control.MouseFilterEnum.Ignore
                }, x, y, SlotSize, SlotSize);
            _icons[i] = new TextureRect
            {
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                MouseFilter = Control.MouseFilterEnum.Pass
            };
            int slot = i;
            _icons[i].GuiInput += input =>
            {
                if (input is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true }) Pick(slot);
            };
            Place(_icons[i], x, y, SlotSize, SlotSize);
            _counts[i] = new Label { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, MouseFilter = Control.MouseFilterEnum.Ignore };
            _counts[i].AddThemeFontSizeOverride("font_size", 14);
            Place(_counts[i], x, y, SlotSize - 2, SlotSize - 2);
            _marks[i] = new TextureRect
            {
                Texture = _selectedImage,
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.Scale,
                MouseFilter = Control.MouseFilterEnum.Ignore,
                Visible = false
            };
            Place(_marks[i], x, y, SlotSize, SlotSize);
        }
        ShowVideo(Microscope.EmptyVideo);
    }

    /// <summary>Raised when the window closes (Escape).</summary>
    internal event Action? Closed;

    /// <summary>The samples listed in the slots, in order (at most twelve are shown).</summary>
    internal IReadOnlyList<MicroscopeSample> Samples => _samples;

    /// <summary>The video file of the picked sample, or <see cref="Microscope.EmptyVideo"/> before one is picked; null for a
    /// number outside the table.</summary>
    internal string? VideoName { get; private set; } = Microscope.EmptyVideo;

    /// <summary>The slot picked, or -1.</summary>
    internal int Picked { get; private set; } = -1;

    /// <summary>Whether the eyepiece image was laid over the video area.</summary>
    internal bool HasOcular { get; }

    /// <summary>The text shown in the video area.</summary>
    internal string VideoText => _video.Text;

    private static XElement? Form(XElement root, string name) =>
        root.DescendantsAndSelf("form").FirstOrDefault(part => (string?)part.Attribute("name") == name);

    private static XElement? StateImage(XElement? slot, string state) =>
        slot?.Elements("image").FirstOrDefault(image => (string?)image.Attribute("name") == state);

    private static float Number(XElement form, string name) =>
        float.TryParse((string?)form.Attribute(name), NumberStyles.Float, CultureInfo.InvariantCulture, out float value)
            ? value : throw new MalformedDataException("A UI form lacks its rectangle.");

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
        _canvas.Position = new Vector2((size.X - 1920 * scale) / 2, 0);
    }

    /// <summary>Lists the samples the player carries now, shows the empty view and opens the window.</summary>
    internal void Open()
    {
        Refresh();
        Visible = true;
    }

    /// <summary>Rebuilds the slots from the inventory and clears the pick.</summary>
    internal void Refresh()
    {
        _samples = Microscope.Samples(_inventory);
        Picked = -1;
        for (int i = 0; i < SlotCount; i++)
        {
            MicroscopeSample? sample = i < _samples.Count ? _samples[i] : null;
            _icons[i].Texture = sample?.Sprite == null ? null : _art.Texture(sample.Sprite);
            _counts[i].Text = sample is { Count: > 1 } ? sample.Count.ToString(CultureInfo.InvariantCulture) : "";
            _marks[i].Visible = false;
        }
        ShowVideo(Microscope.EmptyVideo);
    }

    /// <summary>Looks at the sample in a slot: sets its variable and shows its video. False when the slot is empty.</summary>
    internal bool Pick(int slot)
    {
        if (slot < 0 || slot >= _samples.Count || slot >= SlotCount) return false;
        if (Picked >= 0) _marks[Picked].Visible = false;
        Picked = slot;
        _marks[slot].Visible = true;
        ShowVideo(Microscope.Look(_samples[slot], _setVariable));
        return true;
    }

    private void ShowVideo(string? file)
    {
        VideoName = file;
        _video.Text = file == null ? "No video for this sample" : file + "\n(WMV playback is not supported yet)";
    }

    /// <summary>Hides the window. Reports through <see cref="Closed"/>.</summary>
    internal void Close()
    {
        if (!Visible) return;
        Visible = false;
        Closed?.Invoke();
    }

    public override void _Input(InputEvent @event)
    {
        if (!Visible || @event is not InputEventKey { PhysicalKeycode: Key.Escape, Pressed: true, Echo: false }) return;
        Close();
        GetViewport().SetInputAsHandled();
    }
}
