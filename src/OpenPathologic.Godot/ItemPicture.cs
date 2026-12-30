using Godot;
using OpenPathologic.Runtime;

namespace OpenPathologic.Godot;

/// <summary>The icon of an item in a slot. Its tooltip is the panel of <c>ui_tooltip_cursor.bin</c> (R424): 300 wide, with the item's big
/// picture over the text. Not thread-safe.</summary>
internal sealed partial class ItemPicture : TextureRect
{
    // Design units of the script: the text's width, its margin and the picture's side.
    private const float TextWidth = 268, Edge = 16, PictureSide = 218;
    private static readonly Color Line = new("8a8884");
    private readonly PlayerArt _art;

    internal ItemPicture(PlayerArt art)
    {
        _art = art;
        ExpandMode = ExpandModeEnum.IgnoreSize;
    }

    /// <summary>The item shown, or null for an empty slot, whose tooltip is a plain one.</summary>
    internal ItemDefinition? Item { get; set; }

    /// <summary>The theme of the tooltips: black with a thin grey edge, as the captures' frames.</summary>
    internal static Theme TooltipTheme()
    {
        var theme = new Theme();
        theme.SetStylebox("panel", "TooltipPanel", Frame(new Color(0, 0, 0, 0.9f), 8));
        return theme;
    }

    public override GodotObject _MakeCustomTooltip(string forText)
    {
        if (Item == null) return null!;
        // The tooltip is outside the scaled window, so it takes the window's scale by itself.
        float scale = GetGlobalTransformWithCanvas().Scale.Y;
        var rows = new VBoxContainer();
        rows.AddThemeConstantOverride("separation", (int)(Edge * scale));
        if (Item.LargeSprite is { } large)
        {
            var frame = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ShrinkCenter };
            frame.AddThemeStyleboxOverride("panel", Frame(Colors.Black, 1));
            frame.AddChild(new TextureRect
            {
                Texture = _art.Texture(large),
                ExpandMode = ExpandModeEnum.IgnoreSize,
                CustomMinimumSize = Vector2.One * PictureSide * scale
            });
            rows.AddChild(frame);
        }
        int size = (int)(16 * scale);
        float width = TextWidth * scale;
        var text = new Label { Text = forText, AutowrapMode = TextServer.AutowrapMode.WordSmart };
        text.AddThemeFontSizeOverride("font_size", size);
        text.AddThemeColorOverride("font_color", new Color(0.6471f, 0.6471f, 0.6471f));
        // A wrapped label does not know its height before it is laid out, and the tooltip is sized before that.
        text.CustomMinimumSize = new Vector2(width, GetThemeFont("font", "Label").GetMultilineStringSize(forText, HorizontalAlignment.Left, width, size).Y);
        rows.AddChild(text);
        return rows;
    }

    private static StyleBoxFlat Frame(Color background, float margin)
    {
        var box = new StyleBoxFlat { BgColor = background, BorderColor = Line };
        box.SetBorderWidthAll(1);
        box.SetContentMarginAll(margin);
        return box;
    }
}
