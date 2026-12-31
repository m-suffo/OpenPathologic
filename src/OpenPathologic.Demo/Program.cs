using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;
using OpenPathologic.Demo;
using OpenPathologic.Demo.Measuring;

[assembly: SupportedOSPlatform("windows")]

// ENG-90. Usage: OpenPathologic [--data <game folder> | --ask] [--import-only]
// A package with its own "data" folder (ENG-96) opens the game at once: it looks for nothing, imports nothing and takes no options.
// "measure" is the test for other computers (ENG-139): the package of tools/package_demo.py --notebook-test starts it.
// --ask forgets the known copy of the game; --import-only stops before opening the game.
Console.OutputEncoding = Encoding.UTF8;
Console.Title = "OpenPathologic";
bool isInteractive = !Console.IsInputRedirected && !Console.IsOutputRedirected;
// The only encoding that reads any letter of a typed folder.
if (isInteractive) Console.InputEncoding = Encoding.Unicode;
try
{
    if (args is ["measure", ..])
    {
        new MeasureTest(AppContext.BaseDirectory, args).Run();
        if (isInteractive) WaitForKey();
    }
    else Start(args);
    return 0;
}
catch (Exception exception) when (exception is DemoException or IOException or UnauthorizedAccessException)
{
    Console.WriteLine();
    Console.WriteLine($"No se pudo seguir. {exception.Message}");
    if (exception is not DemoException) Console.WriteLine("Cerrá el juego si está abierto y probá de nuevo.");
    if (isInteractive) WaitForKey();
    return 1;
}

static void WaitForKey()
{
    // What was pressed before, such as the Esc that stopped the test, does not count.
    while (Console.KeyAvailable) Console.ReadKey(intercept: true);
    Console.WriteLine("Apretá una tecla para cerrar.");
    Console.ReadKey(intercept: true);
}

void Start(string[] options)
{
    string package = AppContext.BaseDirectory;
    string home = Path.Combine(Environment.GetEnvironmentVariable("LOCALAPPDATA") is { Length: > 0 } local
        ? local : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenPathologic");
    Directory.CreateDirectory(home);
    using FileStream turn = TakeTurn(Path.Combine(home, "lock"));

    string carried = Path.Combine(package, "data");
    // Only the package with data has the scripts already made. In any other one, a "data" beside it is the player's own game.
    if (Directory.Exists(carried) && GameImport.HasScripts(Path.Combine(package, "game")))
    {
        IReadOnlyList<string> missing = GameFolder.Missing(carried);
        if (missing.Count > 0) throw new DemoException($"A esta demo le falta {string.Join(", ", missing)}. Descomprimí el zip entero otra vez.");
        Open(package, home, Path.Combine(package, "game"), carried);
        return;
    }

    string choice = Path.Combine(home, "game-folder.txt");
    string? given = Array.IndexOf(options, "--data") is >= 0 and var at && at + 1 < options.Length ? options[at + 1] : null;
    string data = FindGame(given, choice, ask: options.Contains("--ask"));
    var import = new GameImport(package, home);
    string fingerprint = GameFolder.Fingerprint(data);
    if (!import.IsReady(fingerprint))
    {
        Console.WriteLine($"Juego encontrado en {data}");
        if (fingerprint != GameFolder.KnownScripts) AskUnknownVersion();
        Console.WriteLine("Es el primer arranque: hay que preparar los guiones con tu copia. Se hace una sola vez.");
        import.Run(data, fingerprint, Progress);
        Console.WriteLine();
    }
    File.WriteAllText(choice, data);
    if (!options.Contains("--import-only")) Open(package, home, import.Game, data);
}

static FileStream TakeTurn(string path)
{
    try
    {
        return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }
    catch (IOException)
    {
        throw new DemoException("Ya hay otra ventana preparando o abriendo el juego. Esperá a que termine.");
    }
}

string FindGame(string? given, string choice, bool ask)
{
    if (given != null) return GameFolder.DataFolder(given) ?? throw new DemoException(NotThere(given));
    if (!ask)
    {
        string? known = File.Exists(choice) ? GameFolder.DataFolder(File.ReadAllText(choice)) : null;
        if ((known ?? GameFolder.Around(AppContext.BaseDirectory) ?? GameFolder.Installed().FirstOrDefault()) is { } found) return found;
        Console.WriteLine("No encontré Pathologic Classic HD instalado con GOG ni con Steam.");
    }
    while (true)
    {
        Console.WriteLine("Arrastrá acá la carpeta del juego (o escribí su ruta) y apretá Enter. Vacío para salir.");
        string folder = Console.ReadLine() ?? "";
        if (folder.Trim().Length == 0) throw new DemoException("Hace falta una copia instalada de Pathologic Classic HD.");
        if (GameFolder.DataFolder(folder) is { } data) return data;
        Console.WriteLine(NotThere(folder));
    }
}

static string NotThere(string folder)
{
    folder = folder.Trim().Trim('"');
    if (!Directory.Exists(folder)) return $"La carpeta «{folder}» no existe.";
    string data = Path.Combine(folder, "data");
    IReadOnlyList<string> missing = GameFolder.Missing(Directory.Exists(data) ? data : folder);
    return $"En «{folder}» no está Pathologic Classic HD: falta {string.Join(", ", missing)}.";
}

void AskUnknownVersion()
{
    Console.WriteLine("Los guiones de esta copia no son los de la versión que conocemos (GOG 1.0.3). Puede ser otra edición, el Pathologic de 2005 o un mod.");
    Console.WriteLine("Puede fallar al prepararse o durante el juego. ¿Probar igual? (s/N)");
    if (Console.ReadLine()?.Trim().StartsWith("s", StringComparison.OrdinalIgnoreCase) != true)
        throw new DemoException("Esta versión del juego no está probada.");
}

// A step takes one line; the same step with more text rewrites it.
void Progress(string text)
{
    bool goesOn = text.EndsWith(" s", StringComparison.Ordinal);
    if (isInteractive) Console.Write(goesOn ? $"\r{text}" : $"{Environment.NewLine}{text}");
    else if (!goesOn) Console.WriteLine(text);
}

static void Open(string package, string home, string project, string data)
{
    Console.WriteLine("Abriendo el juego…");
    string log = Path.Combine(home, "game.log");
    var start = new ProcessStartInfo(Path.Combine(package, "engine", "Godot.exe"), ["--path", project, "--log-file", log, "--", "play", data])
    {
        WorkingDirectory = home
    };
    GameImport.UsePackageRuntime(package, start);
    // Our test tools are for "play" from the repository, not for who plays the demo.
    start.Environment.Remove("OPENPATHOLOGIC_TOOLS");
    start.Environment.Remove("OPENPATHOLOGIC_RESOURCES");
    using Process game = Process.Start(start)!;
    if (game.WaitForExit(TimeSpan.FromSeconds(15)) && game.ExitCode != 0)
        throw new DemoException($"El juego se cerró solo (código {game.ExitCode}). El registro está en {log}");
}
