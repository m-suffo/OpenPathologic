using System.Runtime.Versioning;
using System.Security;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace OpenPathologic.Demo;

/// <summary>Finds the player's copy of Pathologic Classic HD and says whether it is the one we know. Only reads.</summary>
internal static partial class GameFolder
{
    /// <summary>SHA-256 of Scripts.vfs, World.vfs and Scenes.vfs together, the files the import reads: GOG 1.0.3, build 50738800725457118.</summary>
    internal const string KnownScripts = "7CD66D9732C56A2243245FE5B78D8984780AEADAA2C5843CAB8070B7A718B5CA";

    private static readonly string[] Imported = ["Scripts.vfs", "World.vfs", "Scenes.vfs"];
    private static readonly string[] Required =
        [.. Imported, "Actors.vfs", "Fonts.vfs", "Geometries.vfs", "Sounds.vfs", "Strings.vfs", "Textures.vfs", "UI.vfs"];

    private static readonly string[] StoreFolders =
    [
        @"GOG Games", @"Games", @"Program Files (x86)\GOG Galaxy\Games", @"Program Files\GOG Galaxy\Games",
        @"Program Files (x86)\Steam\steamapps\common", @"Steam\steamapps\common", @"SteamLibrary\steamapps\common"
    ];

    /// <summary>The <c>data</c> folders of the copies that GOG and Steam installed.</summary>
    [SupportedOSPlatform("windows")]
    internal static IEnumerable<string> Installed()
    {
        var folders = new List<string?> { Registered(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\GOG.com\Games\1444818876", "path") };
        if (Registered(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath") is { } steam)
            folders.AddRange(SteamLibraries(steam).SelectMany(PathologicFolders));
        return folders.OfType<string>().Select(DataFolder).OfType<string>();
    }

    /// <summary>The <c>data</c> folders where the stores put the game, on any disk, for a copy that Windows does not know.</summary>
    internal static IEnumerable<string> Usual() => DriveInfo.GetDrives().Where(drive => drive is { DriveType: DriveType.Fixed, IsReady: true })
        .SelectMany(drive => StoreFolders.Select(folder => Path.Combine(drive.RootDirectory.FullName, folder)))
        .Where(Directory.Exists).SelectMany(folder => Directory.EnumerateDirectories(folder, "*Pathologic*")).Select(DataFolder).OfType<string>();

    /// <summary>The <c>data</c> folder for what the player gave, which may be the game's folder or <c>data</c> itself. Null when the
    /// game is not there.</summary>
    internal static string? DataFolder(string folder)
    {
        folder = folder.Trim().Trim('"');
        if (folder.Length == 0) return null;
        return new[] { Path.Combine(folder, "data"), folder }.Where(each => Missing(each).Count == 0).Select(Path.GetFullPath).FirstOrDefault();
    }

    /// <summary>The <c>data</c> folder of the game when the demo was put inside it, loose or in a folder of its own. The program itself is
    /// in the <c>files</c> folder of the demo.</summary>
    internal static string? Around(string package)
    {
        string? folder = Path.TrimEndingDirectorySeparator(package);
        for (int level = 0; level < 3 && folder != null; level++, folder = Path.GetDirectoryName(folder))
            if (DataFolder(folder) is { } data) return data;
        return null;
    }

    /// <summary>The files of the game that are not in <paramref name="data"/>.</summary>
    internal static IReadOnlyList<string> Missing(string data) => [.. Required.Where(name => !File.Exists(Path.Combine(data, name)))];

    /// <summary>What <see cref="KnownScripts"/> is for this copy.</summary>
    internal static string Fingerprint(string data)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (string name in Imported) hash.AppendData(File.ReadAllBytes(Path.Combine(data, name)));
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static IEnumerable<string> SteamLibraries(string steam)
    {
        string list = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
        if (!File.Exists(list)) return [steam];
        return LibraryPath().Matches(File.ReadAllText(list)).Select(match => match.Groups[1].Value.Replace(@"\\", @"\", StringComparison.Ordinal));
    }

    // The name of the folder in Steam was not checked on a real copy, so any Pathologic is looked at.
    private static IEnumerable<string> PathologicFolders(string library)
    {
        string games = Path.Combine(library, "steamapps", "common");
        return Directory.Exists(games) ? Directory.EnumerateDirectories(games, "*Pathologic*") : [];
    }

    [SupportedOSPlatform("windows")]
    private static string? Registered(string key, string name)
    {
        try
        {
            return Registry.GetValue(key, name, null) as string;
        }
        catch (Exception exception) when (exception is SecurityException or IOException)
        {
            return null;
        }
    }

    [GeneratedRegex("\"path\"\\s+\"([^\"]+)\"")]
    private static partial Regex LibraryPath();
}
