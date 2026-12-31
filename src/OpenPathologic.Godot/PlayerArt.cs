using Godot;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Vfs;
using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace OpenPathologic.Godot;

/// <summary>Textures, UI XML and UI strings for the player's HUD and sleep window (ENG-33 D1-F). Reads the local archives
/// once at construction and keeps no file open. Not thread-safe.</summary>
internal sealed class PlayerArt
{
    private static string? _cursorDirectory;
    private readonly string _directory;
    private readonly Dictionary<string, Texture2D> _textures = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Texture2D> _icons = new(StringComparer.OrdinalIgnoreCase);

    internal PlayerArt(string directory)
    {
        _directory = directory;
        OriginalFont.Install(directory);
        using var strings = VfsArchive.Open(Path.Combine(directory, "Strings.vfs"), useCp1251: true);
        Strings = ParseUiStrings(Entry(strings, "ui.txt", 1024 * 1024));
        InstallCursor();
    }

    /// <summary>Whether the original's cursor is in use.</summary>
    internal static bool HasCursor { get; private set; }

    // Every form of the original asks for these scissors; their point is the top left corner.
    private void InstallCursor()
    {
        if (_cursorDirectory == _directory) return;
        _cursorDirectory = _directory;
        try
        {
            using var image = new Image();
            if (image.LoadTgaFromBuffer(Resource("Textures", "Textures.vfs", "ui/ui_cursor.tga", 64 * 1024)) != Error.Ok)
                throw new UnsupportedFormatException("Could not decode the cursor.");
            Texture2D cursor = ImageTexture.CreateFromImage(image);
            foreach (Input.CursorShape shape in new[] { Input.CursorShape.Arrow, Input.CursorShape.PointingHand }) Input.SetCustomMouseCursor(cursor, shape);
            HasCursor = true;
        }
        catch (Exception error) when (error is IOException or PathologicDataException or KeyNotFoundException)
        {
            GD.PushWarning($"Original cursor not loaded: {error.Message}");
        }
    }

    /// <summary>The game data folder the archives are read from.</summary>
    internal string Directory => _directory;

    /// <summary>The <c>ui.txt</c> table: each <c>@id</c> line (optionally followed by a comment) precedes its text, which runs over
    /// every line up to the next one.</summary>
    internal IReadOnlyDictionary<int, string> Strings { get; }

    private static byte[] Entry(VfsArchive archive, string key, int limit)
    {
        int budget = limit;
        return RoomBuilder.Read(archive, archive.GetEntry(key), limit, ref budget);
    }

    internal static Dictionary<int, string> ParseUiStrings(byte[] bytes)
    {
        string[] lines = Encoding.Unicode.GetString(bytes).TrimStart('\uFEFF').Split('\n');
        var table = new Dictionary<int, string>();
        for (int i = 0; i + 1 < lines.Length; i++)
        {
            string line = lines[i].TrimEnd('\r');
            if (line.Length < 2 || line[0] != '@') continue;
            int end = 1;
            while (end < line.Length && char.IsAsciiDigit(line[end])) end++;
            if (end > 1 && int.TryParse(line.AsSpan(1, end - 1), NumberStyles.None, CultureInfo.InvariantCulture, out int id))
            {
                int last = i + 1;
                while (last + 1 < lines.Length && !lines[last + 1].StartsWith('@')) last++;
                table.TryAdd(id, string.Join('\n', lines[(i + 1)..(last + 1)].Select(text => text.TrimEnd('\r'))).TrimEnd('\n'));
            }
        }
        return table;
    }

    // The UI files beside the archives win over the packed ones. They are the same forms at twice the size: Classic HD captures 03,
    // 18, 21 and 22 (1920×1080) match the loose rectangles pixel by pixel. Only for the UI; other textures keep the archive.
    private byte[] Resource(string folder, string archiveName, string key, int limit)
    {
        string path = Path.GetFullPath(Path.Combine(_directory, folder, key));
        string root = Path.GetFullPath(Path.Combine(_directory, folder)) + Path.DirectorySeparatorChar;
        if (path.StartsWith(root, StringComparison.OrdinalIgnoreCase) && File.Exists(path))
        {
            ResourceLog.FileExists(_directory, $"{folder}/{key}");
            if (new FileInfo(path).Length > limit) throw new UnsupportedFormatException("A loose UI file exceeds the size limit.", key);
            return File.ReadAllBytes(path);
        }
        using var archive = VfsArchive.Open(Path.Combine(_directory, archiveName), useCp1251: true);
        return Entry(archive, key, limit);
    }

    /// <summary>Reads a UI form: the loose file of a mod when it has the parts of the original's, else the one in UI.vfs.</summary>
    internal XElement Form(string name)
    {
        using var archive = VfsArchive.Open(Path.Combine(_directory, "UI.vfs"), useCp1251: true);
        if (!File.Exists(Path.Combine(_directory, "UI", name))) return Parse(Entry(archive, name, 1024 * 1024));
        try
        {
            XElement loose = Parse(Resource("UI", "UI.vfs", name, 1024 * 1024));
            if (!archive.Contains(name)) return loose;
            if (Parts(Parse(Entry(archive, name, 1024 * 1024))).Except(loose.DescendantsAndSelf("form").Select(UiForm.NameOf)).FirstOrDefault() is not { } lost) return loose;
            GD.PushWarning($"The loose form {name} lacks {lost}: the original is used.");
        }
        catch (Exception error) when (error is IOException or PathologicDataException && archive.Contains(name))
        {
            GD.PushWarning($"The loose form {name} was not read ({error.Message}): the original is used.");
        }
        return Parse(Entry(archive, name, 1024 * 1024));
    }

    // The names inside a form. The slots do not count: each version of the barter window has its own number of them.
    private static IEnumerable<string> Parts(XElement form) => form.Descendants("form").Select(UiForm.NameOf)
        .Where(part => !part.Contains("slot", StringComparison.Ordinal));

    private static XElement Parse(byte[] form)
    {
        string xml = Encoding.UTF8.GetString(form).TrimStart('\uFEFF');
        try { return XDocument.Parse(xml).Root ?? throw new MalformedDataException("The UI form has no root."); }
        catch (System.Xml.XmlException)
        {
            throw new MalformedDataException("The UI form is not well-formed XML.");
        }
    }

    /// <summary>A UI texture, loose or from Textures.vfs: a DDS <c>.tex</c> or a PNG, cached by name.</summary>
    internal Texture2D Texture(string key)
    {
        if (_textures.TryGetValue(key, out Texture2D? cached)) return cached;
        byte[] bytes = Resource("Textures", "Textures.vfs", key, RoomBuilder.MaxTextureSize);
        Texture2D texture;
        if (key.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
        {
            using var image = new Image();
            if (image.LoadPngFromBuffer(bytes) != Error.Ok)
                throw new UnsupportedFormatException("Could not decode a UI image.");
            // The transparent texels of the icons are white: filtering would draw a light line along the picture's edge.
            if (image.DetectAlpha() != Image.AlphaMode.None && !image.IsCompressed()) image.FixAlphaEdges();
            texture = ImageTexture.CreateFromImage(image);
        }
        else texture = RoomTexture.Load(bytes).Texture;
        _textures[key] = texture;
        return texture;
    }

    /// <summary>An item's sprite cut to its picture: the picture fills only the top left part of the PNG.</summary>
    internal Texture2D ItemIcon(string key)
    {
        if (_icons.TryGetValue(key, out Texture2D? cached)) return cached;
        Texture2D whole = Texture(key);
        using Image image = whole.GetImage();
        Rect2I used = image.IsCompressed() ? default : image.GetUsedRect();
        Texture2D icon = used.HasArea() ? new AtlasTexture { Atlas = whole, Region = used, FilterClip = true } : whole;
        return _icons[key] = icon;
    }

    /// <summary>The rectangle an <c>image</c> element names, as UV fractions of its texture.</summary>
    internal AtlasTexture Slice(XElement image)
    {
        Texture2D atlas = Texture(image.Value.Trim());
        float F(string name) => float.TryParse((string?)image.Attribute(name), NumberStyles.Float, CultureInfo.InvariantCulture, out float value)
            ? value : throw new MalformedDataException("A UI image lacks its rectangle.");
        float width = atlas.GetWidth(), height = atlas.GetHeight();
        return new AtlasTexture
        {
            Atlas = atlas,
            Region = new Rect2(F("x") * width, F("y") * height, F("w") * width, F("h") * height)
        };
    }
}
