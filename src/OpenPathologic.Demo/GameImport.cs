using System.Diagnostics;
using System.Text;

namespace OpenPathologic.Demo;

/// <summary>Makes, in the player's own folder, the game the package cannot carry: a copy of the project plus the scripts of the
/// player's copy, written as C# by our importer and compiled with the package's compiler. The mark is written last, so whatever was
/// cut halfway is made again from the start.</summary>
internal sealed class GameImport(string package, string home)
{
    private const string AssemblyName = "OpenPathologic.Imported.dll";

    /// <summary>The Godot project that is played.</summary>
    internal string Game { get; } = Path.Combine(home, "game");

    private string Mark => Path.Combine(Game, "import.txt");

    private string ErrorLog => Path.Combine(home, "import-error.log");

    // Where a Godot project keeps its built assemblies.
    private static string Assemblies(string project) => Path.Combine(project, ".godot", "mono", "temp", "bin", "Debug");

    /// <summary>Whether <paramref name="project"/> has the compiled scripts of the original, without which no world loads.</summary>
    internal static bool HasScripts(string project) => File.Exists(Path.Combine(Assemblies(project), AssemblyName));

    /// <summary>Whether the import of this version of the package and of these scripts is whole. The scripts are looked for too: an
    /// antivirus may take them away after the mark was written.</summary>
    internal bool IsReady(string fingerprint) => HasScripts(Game) && File.Exists(Mark) && File.ReadAllText(Mark) == Expected(fingerprint);

    /// <summary>Imports and compiles. <paramref name="report"/> gets each step as it starts, or its text again as it goes on.</summary>
    internal void Run(string data, string fingerprint, Action<string> report)
    {
        string work = Path.Combine(home, "import");
        foreach (string folder in new[] { Game, work })
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);

        report("1/3 Leyendo los guiones de tu copia del juego");
        string[] lists = [.. File.ReadAllLines(Path.Combine(package, "scripts.txt")).SelectMany(line => line.Split(' ', 2))];
        RunTool("El importador no pudo leer los guiones", [Path.Combine(package, "importer", "OpenPathologic.Cli.dll"), "--cp1251", "script-transpile", data, work,
            "--script", "scene_eva_danko.bin", "--target", "runtime", "--world-start", "world_danko.xml", .. lists], null);

        report("2/3 Preparando la carpeta del juego");
        CopyFolder(Path.Combine(package, "game"), Game);

        const string compiling = "3/3 Compilando los guiones (suele tardar cerca de un minuto)";
        report(compiling);
        Compile(work, seconds => report($"{compiling}: {seconds} s"));

        if (!HasScripts(Game))
            throw new DemoException($"Los guiones se compilaron, pero {AssemblyName} desapareció. Puede haberlo borrado el antivirus: fijate en su historial y probá de nuevo.");

        // They hold the text of the original and are not needed any more.
        Directory.Delete(work, recursive: true);
        File.Delete(ErrorLog);
        File.WriteAllText(Mark, Expected(fingerprint));
    }

    private string Expected(string fingerprint) => $"{File.ReadAllText(Path.Combine(package, "version.txt")).Trim()} {fingerprint}";

    private void Compile(string work, Action<int> tick)
    {
        string friend = Path.Combine(work, "Friend.cs");
        File.WriteAllText(friend, "[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"OpenPathologic.Godot\")]\n");
        string output = Assemblies(Game);
        // The runtime's own assemblies are enough to compile against: the package carries no reference assemblies.
        IEnumerable<string> references = Directory.EnumerateFiles(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "System*.dll")
            .Where(path => !path.Contains(".Native.", StringComparison.Ordinal))
            .Concat([Path.Combine(output, "OpenPathologic.Formats.dll"), Path.Combine(output, "OpenPathologic.Runtime.dll")]);
        string options = Path.Combine(work, "compile.rsp");
        File.WriteAllLines(options,
        [
            "-nologo", "-target:library", "-optimize+", "-nostdlib", "-langversion:latest", $"-out:\"{Path.Combine(output, AssemblyName)}\"",
            .. references.Select(path => $"-r:\"{path}\""), $"\"{friend}\"", $"\"{Path.Combine(work, "ImportedScene.g.cs")}\""
        ]);
        RunTool("El compilador no pudo con los guiones", [Path.Combine(package, "compiler", "csc.dll"), $"@{options}"], tick);
    }

    private void RunTool(string failure, IEnumerable<string> arguments, Action<int>? tick)
    {
        var start = new ProcessStartInfo(Path.Combine(package, "runtime", "dotnet.exe"), arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        UsePackageRuntime(package, start);
        var said = new StringBuilder();
        void Keep(string? line)
        {
            if (line != null) lock (said) said.AppendLine(line);
        }
        var clock = Stopwatch.StartNew();
        using Process tool = Process.Start(start)!;
        tool.OutputDataReceived += (_, line) => Keep(line.Data);
        tool.ErrorDataReceived += (_, line) => Keep(line.Data);
        tool.BeginOutputReadLine();
        tool.BeginErrorReadLine();
        while (!tool.WaitForExit(1000)) tick?.Invoke((int)clock.Elapsed.TotalSeconds);
        tool.WaitForExit();
        if (tool.ExitCode == 0) return;
        File.WriteAllText(ErrorLog, said.ToString());
        string first = said.ToString().Split('\n').Select(line => line.Trim()).FirstOrDefault(line => line.Length > 0) ?? "sin mensaje";
        throw new DemoException($"{failure} (código {tool.ExitCode}): {first}{Environment.NewLine}El detalle completo está en {ErrorLog}");
    }

    /// <summary>Makes a program of the package use the package's .NET, and not one of the PC.</summary>
    internal static void UsePackageRuntime(string package, ProcessStartInfo start)
    {
        string runtime = Path.Combine(package, "runtime");
        start.Environment["DOTNET_ROOT"] = runtime;
        start.Environment["DOTNET_ROOT_X64"] = runtime;
        start.Environment["DOTNET_MULTILEVEL_LOOKUP"] = "0";
    }

    private static void CopyFolder(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (string file in Directory.EnumerateFiles(source)) File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
        foreach (string folder in Directory.EnumerateDirectories(source)) CopyFolder(folder, Path.Combine(destination, Path.GetFileName(folder)));
    }
}
