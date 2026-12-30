using Godot;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Fonts;
using OpenPathologic.Formats.Vfs;

namespace OpenPathologic.Godot;

/// <summary>The face of every original window, <c>fritz_quadrata_regular_*.ft</c> of <c>Fonts.vfs</c>, as the default font of the game.
/// Each file is one size; the sizes the forms do not have are the nearest file, scaled.</summary>
internal static class OriginalFont
{
    private const int MinSize = 8, MaxSize = 25, LargestScaled = 40, SheetWidth = 1024;
    private static string? _directory;

    /// <summary>The font in use, or null before <see cref="Install"/> and when the data has none.</summary>
    internal static FontFile? Current { get; private set; }

    /// <summary>Makes it the default font. Data without fonts keeps the one of Godot.</summary>
    internal static void Install(string directory)
    {
        if (_directory == directory) return;
        _directory = directory;
        try
        {
            Current = Load(directory);
        }
        catch (Exception error) when (error is IOException or PathologicDataException or KeyNotFoundException)
        {
            GD.PushWarning($"Original font not loaded: {error.Message}");
            return;
        }
        Theme theme = ThemeDB.GetDefaultTheme();
        // Letters the files lack come from the font of Godot.
        if (theme.DefaultFont is { } previous) Current.Fallbacks = [previous];
        theme.DefaultFont = Current;
        // The height of a line is in the files: the captures have no extra space.
        theme.SetConstant("line_spacing", "Label", 0);
    }

    /// <summary>A shadow that keeps a label readable over the game. The letters are pictures, so they have no outline.</summary>
    internal static void Shade(Label label)
    {
        label.AddThemeColorOverride("font_shadow_color", new Color(0, 0, 0, 0.85f));
        label.AddThemeConstantOverride("shadow_offset_x", 2);
        label.AddThemeConstantOverride("shadow_offset_y", 2);
    }

    private static FontFile Load(string directory)
    {
        using var archive = VfsArchive.Open(Path.Combine(directory, "Fonts.vfs"), useCp1251: true);
        var font = new FontFile { Antialiasing = TextServer.FontAntialiasing.Gray, FontName = "Fritz Quadrata", GenerateMipmaps = false };
        int budget = BitmapFont.MaxSize * 4;
        for (int size = MinSize; size <= MaxSize; size++)
        {
            byte[] bytes = RoomBuilder.Read(archive, archive.GetEntry($"fritz_quadrata_regular_{size}.ft"), BitmapFont.MaxSize, ref budget);
            BitmapFont data = BitmapFont.Parse(bytes);
            (Image sheet, Rect2[] places) = Sheet(data);
            Add(font, data, sheet, places, size, 1);
            if (size == MaxSize)
                for (int larger = MaxSize + 1; larger <= LargestScaled; larger++) Add(font, data, sheet, places, larger, (float)larger / MaxSize);
        }
        return font;
    }

    private static void Add(FontFile font, BitmapFont data, Image sheet, Rect2[] places, int size, float scale)
    {
        var key = new Vector2I(size, 0);
        int descent = data.Glyphs.Max(glyph => glyph.Bottom) + 1;
        font.SetCacheAscent(0, size, (data.LineHeight - descent) * scale);
        font.SetCacheDescent(0, size, descent * scale);
        font.SetTextureImage(0, key, 0, sheet);
        for (int i = 0; i < places.Length; i++)
        {
            BitmapGlyph glyph = data.Glyphs[i];
            font.SetGlyphAdvance(0, size, glyph.CodePoint, new Vector2(glyph.Advance * scale, 0));
            font.SetGlyphOffset(0, key, glyph.CodePoint, new Vector2(glyph.Left, glyph.Bottom + 1 - data.CellHeight) * scale);
            font.SetGlyphSize(0, key, glyph.CodePoint, places[i].Size * scale);
            font.SetGlyphUVRect(0, key, glyph.CodePoint, places[i]);
            font.SetGlyphTextureIdx(0, key, glyph.CodePoint, 0);
        }
        foreach (KerningPair pair in data.Kerning) font.SetKerning(0, size, new Vector2I(pair.First, pair.Second), new Vector2(pair.Offset * scale, 0));
    }

    // White letters whose alpha is the stored grey, a pixel apart.
    private static (Image Sheet, Rect2[] Places) Sheet(BitmapFont data)
    {
        var places = new Rect2[data.Glyphs.Count];
        int x = 1, y = 1;
        for (int i = 0; i < places.Length; i++)
        {
            int width = data.Glyphs[i].Width;
            if (x + width + 1 > SheetWidth) (x, y) = (1, y + data.CellHeight + 1);
            places[i] = new Rect2(x, y, width, data.CellHeight);
            x += width + 1;
        }
        int height = y + data.CellHeight + 1;
        var pixels = new byte[SheetWidth * height * 2];
        for (int i = 0; i < pixels.Length; i += 2) pixels[i] = 255;
        for (int i = 0; i < places.Length; i++)
        {
            ReadOnlySpan<byte> coverage = data.Glyphs[i].Coverage.Span;
            int width = data.Glyphs[i].Width, left = (int)places[i].Position.X, top = (int)places[i].Position.Y;
            for (int row = 0; row < data.CellHeight; row++)
                for (int column = 0; column < width; column++)
                    pixels[((top + row) * SheetWidth + left + column) * 2 + 1] = coverage[row * width + column];
        }
        return (Image.CreateFromData(SheetWidth, height, false, Image.Format.La8, pixels), places);
    }
}
