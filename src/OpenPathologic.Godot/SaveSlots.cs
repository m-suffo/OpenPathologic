#if IMPORTED_SCENE
using Godot;
using OpenPathologic.Formats;
using OpenPathologic.Runtime;

namespace OpenPathologic.Godot;

/// <summary>One saved game of the list.</summary>
/// <param name="Elapsed">Its game time, or null when the file cannot be read.</param>
/// <param name="Hero">Whose game it is.</param>
internal sealed record SaveSlot(string Path, bool IsQuick, TimeSpan? Elapsed, Protagonist Hero, DateTime SavedAt, Texture2D? Picture);

/// <summary>The saved games of a folder: one JSON file each, with a small PNG of the view beside it. Not the original's format.</summary>
internal static class SaveSlots
{
    internal const string QuickName = "quicksave.json";
    // ui_save.bin draws the picture at 120×90.
    internal const int PictureWidth = 120, PictureHeight = 90;

    /// <summary>The games of a folder, the newest first.</summary>
    internal static IReadOnlyList<SaveSlot> List(string folder)
    {
        if (!Directory.Exists(folder)) return [];
        return [.. Directory.EnumerateFiles(folder, "*.json").Select(Read).OrderByDescending(slot => slot.SavedAt)];
    }

    internal static bool Any(string folder) => Directory.Exists(folder) && Directory.EnumerateFiles(folder, "*.json").Any();

    /// <summary>A name no saved game has.</summary>
    internal static string NewPath(string folder)
    {
        string stem = System.IO.Path.Combine(folder, "save-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture));
        string path = stem + ".json";
        for (int i = 2; File.Exists(path); i++) path = $"{stem}-{i}.json";
        return path;
    }

    /// <summary>Writes the picture beside a save, or takes an old one away.</summary>
    internal static void WritePicture(string path, Image? view)
    {
        string file = System.IO.Path.ChangeExtension(path, ".png");
        if (view == null)
        {
            File.Delete(file);
            return;
        }
        view.SavePng(file);
    }

    /// <summary>The view in the shape of the list's picture, or null without a screen (headless).</summary>
    internal static Image? Shrink(Image? view)
    {
        if (view == null || view.IsEmpty()) return null;
        int width = Math.Min(view.GetWidth(), view.GetHeight() * PictureWidth / PictureHeight), height = width * PictureHeight / PictureWidth;
        Image part = view.GetRegion(new Rect2I((view.GetWidth() - width) / 2, (view.GetHeight() - height) / 2, width, height));
        part.Resize(PictureWidth * 2, PictureHeight * 2, Image.Interpolation.Lanczos);
        return part;
    }

    /// <summary>Moves a saved game to the system's recycle bin; the original deletes it for good.</summary>
    internal static bool Discard(SaveSlot slot)
    {
        if (OS.MoveToTrash(slot.Path) != Error.Ok) return false;
        string picture = System.IO.Path.ChangeExtension(slot.Path, ".png");
        if (File.Exists(picture)) OS.MoveToTrash(picture);
        return true;
    }

    private static SaveSlot Read(string path)
    {
        TimeSpan? elapsed = null;
        Protagonist hero = Protagonist.Bachelor;
        try
        {
            SaveGame save = SaveGame.ReadFrom(path);
            (elapsed, hero) = (save.Elapsed, save.Hero);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or PathologicDataException)
        {
            GD.PrintErr($"save_unreadable={System.Text.Json.JsonSerializer.Serialize(System.IO.Path.GetFileName(path))}");
        }
        string file = System.IO.Path.ChangeExtension(path, ".png");
        Texture2D? picture = null;
        if (File.Exists(file) && Image.LoadFromFile(file) is { } image && !image.IsEmpty()) picture = ImageTexture.CreateFromImage(image);
        return new SaveSlot(path, System.IO.Path.GetFileName(path) == QuickName, elapsed, hero, File.GetLastWriteTime(path), picture);
    }
}
#endif
