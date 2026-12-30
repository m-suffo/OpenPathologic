using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace OpenPathologic.Demo.Measuring;

/// <summary>The test for other computers (ENG-139): starts the game once for each part of <see cref="MeasurePlan"/>, closes it if it hangs
/// and keeps the log up to date all the time. It writes nothing out of its own folder and sends nothing anywhere.</summary>
[SupportedOSPlatform("windows")]
internal sealed class MeasureTest
{
    // What closing and starting takes that no loading time counts, and a guess for the first start.
    private const double FirstLoadSeconds = 60;
    // What the whole test may take, without finding the folder of the game. It is closed a little later, at 30 minutes at most.
    private const string Minutes = "27";
    private const int MostRestarts = 2;
    private const string NoTime = "No hubo tiempo para", NoVideo = "NO PUDO EMPEZAR: la placa de video no sirve";
    private readonly string _package, _root, _work, _logPath;
    private readonly bool _isHidden, _isAsking;
    private readonly double _minutes;
    private readonly string? _given;
    private readonly DateTime _started = DateTime.Now;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly MeasureReport _report;
    private string _data = "";

    /// <summary>Options, only for trying the test itself: --data, --minutes, --ask, which looks for no copy of the game, and
    /// --hidden, which keeps the window off the screen.</summary>
    internal MeasureTest(string package, string[] options)
    {
        string? Option(string name) => Array.IndexOf(options, name) is >= 0 and var at && at + 1 < options.Length ? options[at + 1] : null;
        _package = package;
        _root = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(package))!;
        _work = Path.Combine(_root, "temporal");
        _given = Option("--data");
        _minutes = double.Parse(Option("--minutes") ?? Minutes, CultureInfo.InvariantCulture);
        _isHidden = options.Contains("--hidden");
        _isAsking = options.Contains("--ask");
        _logPath = Path.Combine(_root, $"resultado-{_started:yyyy-MM-dd-HHmm}.txt");
        _report = new MeasureReport(File.ReadAllText(Path.Combine(package, "version.txt")).Trim(), _started, Computer.Read());
    }

    internal void Run()
    {
        Directory.CreateDirectory(_work);
        // Godot keeps its settings, saves and shaders where the first two say, and the compiler its drafts in the others: all of it here, and
        // never with those of the game. The programs that this one starts take them.
        foreach (string name in new[] { "APPDATA", "LOCALAPPDATA", "TEMP", "TMP" })
        {
            string own = Path.Combine(_work, "usuario", name.ToLowerInvariant());
            Directory.CreateDirectory(own);
            Environment.SetEnvironmentVariable(name, own);
        }
        // Neither the screen nor the computer goes to sleep, and a program that breaks opens no window that waits for a click.
        _ = SetThreadExecutionState(0x80000003);
        _ = SetErrorMode(3);
        if (_report.Computer.Power.IsPluggedIn == false) Console.WriteLine("ATENCIÓN: la computadora no está enchufada. Enchufala: con batería anda más lento.");
        if (new DriveInfo(_root).DriveType == DriveType.Removable) _report.Notes.Add("La prueba corrió desde un pendrive: las esperas son más largas que desde el disco.");
        Save();
        try
        {
            _data = FindData();
            string game = Prepare();
            RunAll(game);
            _report.Status = _report.Notes.Any(note => note.StartsWith(NoTime, StringComparison.Ordinal)) ? "terminada, sin las partes que no entraron en el tiempo" : "completa";
        }
        catch (StoppedException)
        {
            _report.Status = "parada con Esc; vale lo que se llegó a medir";
        }
        catch (DemoException exception)
        {
            _report.Status = Clean(exception.Message);
            throw;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _report.Status = Clean($"se cortó: {exception.Message}");
            throw;
        }
        finally
        {
            Save();
            Console.WriteLine();
            Console.WriteLine($"Prueba {(_report.Runs.Count == 0 ? "sin medidas" : "terminada")}. Este es el archivo que hay que llevarse:");
            Console.WriteLine($"  {_logPath}");
        }
    }

    // Esc, in any window: the game covers the whole screen, and a hung one would not hear it.
    private static void CheckStop()
    {
        const int escape = 0x1B;
        if (GetAsyncKeyState(escape) != 0) throw new StoppedException();
    }

    private string FindData()
    {
        if (_given != null) return GameFolder.DataFolder(_given) ?? throw new DemoException("En la carpeta de --data no está el juego.");
        IEnumerable<string> beside = Directory.EnumerateDirectories(_root).Prepend(_root);
        if (!_isAsking && beside.Select(GameFolder.DataFolder).OfType<string>().FirstOrDefault() is { } carried) return Found(carried, "la carpeta que está junto a la prueba");
        if (!_isAsking && GameFolder.Installed().Concat(GameFolder.Usual()).FirstOrDefault() is { } installed) return Found(installed, "la copia instalada en la computadora");
        Console.WriteLine("No encontré Pathologic Classic HD: ni una carpeta «data» junto a esta prueba, ni el juego instalado con GOG o Steam.");
        while (true)
        {
            Console.WriteLine("Arrastrá acá la carpeta del juego (o escribí su ruta) y apretá Enter. Vacío para salir.");
            string folder = Console.ReadLine() ?? "";
            if (folder.Trim().Length == 0) throw new DemoException("No se midió nada: hace falta la carpeta «data» de Pathologic Classic HD.");
            if (GameFolder.DataFolder(folder) is { } data) return Found(data, "una carpeta elegida a mano");
            Console.WriteLine("Ahí no está el juego completo.");
        }

        string Found(string data, string where)
        {
            _report.Notes.Add($"Archivos del juego: {where}.");
            Console.WriteLine($"Juego encontrado en {data}");
            return data;
        }
    }

    private string Prepare()
    {
        // What somebody took to find the folder does not count.
        _clock.Restart();
        var import = new GameImport(_package, _work);
        string fingerprint = GameFolder.Fingerprint(_data);
        if (fingerprint != GameFolder.KnownScripts) _report.Notes.Add("Los guiones del juego no son los de la versión conocida (GOG 1.0.3).");
        if (import.IsReady(fingerprint)) return import.Game;
        Console.WriteLine("Preparando los guiones del juego. Se hace una sola vez y tarda entre uno y cinco minutos.");
        import.Run(_data, fingerprint, text =>
        {
            Console.Write(text.EndsWith(" s", StringComparison.Ordinal) && !Console.IsOutputRedirected ? $"\r{text}" : $"{Environment.NewLine}{text}");
            CheckStop();
        });
        Console.WriteLine();
        _report.Notes.Add(string.Create(CultureInfo.InvariantCulture, $"Preparar los guiones tardó {_clock.Elapsed.TotalSeconds:F0} segundos."));
        return import.Game;
    }

    private void RunAll(string game)
    {
        double load = FirstLoadSeconds;
        IReadOnlyList<MeasureRun> pending = MeasurePlan.Whole;
        int failures = 0;
        while (pending.Count > 0)
        {
            double left = _minutes * 60 - _clock.Elapsed.TotalSeconds;
            // Looked at again before each part: the first ones say how long this computer takes to load.
            IReadOnlyList<MeasureRun> fits = MeasurePlan.Fit(pending, left, load);
            int next = fits.Count == 0 ? pending.Count : pending.ToList().FindIndex(run => run.Title == fits[0].Title);
            foreach (MeasureRun lost in pending.Take(next)) _report.Notes.Add($"{NoTime}: {lost.Title}.");
            if (fits.Count == 0) return;
            pending = [.. pending.Skip(next + 1)];
            double expected = Math.Min(left, fits.Sum(run => run.Seconds + load));
            double before = _clock.Elapsed.TotalSeconds;
            RunResult result = fits[0].Part == MeasureRun.Settings ? RunSettings(game, fits[0], expected, load) : Start(game, fits[0], expected, [], []);
            if (result.Of("done").FirstOrDefault() is { } done)
            {
                failures = 0;
                load = _clock.Elapsed.TotalSeconds - before - done.MeasuredSeconds;
            }
            else if (++failures == 3) throw new DemoException("La prueba se cortó: el juego falló tres veces seguidas. El registro dice cómo.");
        }
    }

    // When a setting breaks the game, the rest go on without it, and without repeating what is already measured.
    private RunResult RunSettings(string game, MeasureRun run, double expected, double load)
    {
        var skipped = new List<string>();
        var done = new HashSet<string>();
        string? failure = null;
        for (int i = 0; ; i++)
        {
            RunResult result = Start(game, run, expected, done, skipped);
            if (result.Of("done").Any() || i == MostRestarts || result.Failure == failure || _minutes * 60 - _clock.Elapsed.TotalSeconds < load + 90) return result;
            failure = result.Failure;
            done.UnionWith(result.Measured);
            // Cut in the middle of a setting. Everything is compared with the high quality, so that one is never left out.
            if (result.Lines.Count != 0 && result.Lines[^1].Line is { Kind: "begin", Config: { } config })
            {
                result.Errors.Add($"Se cortó con «{MeasureLog.Title(config)}»; se siguió sin esa opción.");
                if (config != "High") skipped.Add(config);
            }
            else result.Errors.Add("Se cortó; se volvió a probar.");
        }
    }

    private RunResult Start(string game, MeasureRun run, double expected, IEnumerable<string> done, List<string> skipped)
    {
        CheckStop();
        var result = new RunResult(run, Computer.ReadPower());
        _report.Runs.Add(result);
        Save();
        Console.WriteLine($"{Environment.NewLine}Midiendo: {run.Title}. Faltan unos {Math.Ceiling(expected / 60):F0} minutos. No toques nada. Esc para.");
        string lines = Path.Combine(_work, $"parte-{_report.Runs.Count}.jsonl"), log = Path.Combine(_work, $"parte-{_report.Runs.Count}.log");
        File.Delete(lines);
        File.Delete(log);
        string[] window = _isHidden ? ["--position", "12000,12000", "--resolution", "1280x720"] : [];
        var start = new ProcessStartInfo(Path.Combine(_package, "engine", "Godot.exe"),
        [
            // Only the errors are kept: the game says a lot while it runs, and on this console.
            .. window, "--quiet", "--path", game, "--log-file", log, "--", "notebook-test", _data, "--output", lines, "--part", run.Part, "--title", run.Title,
            "--seconds", $"{run.Seconds:F0}", "--left", $"{expected:F0}", "--done", string.Join(',', done), "--skip", string.Join(',', skipped), .. _isHidden ? ["--hidden"] : Array.Empty<string>()
        ])
        { WorkingDirectory = _work };
        GameImport.UsePackageRuntime(_package, start);
        start.Environment.Remove("OPENPATHOLOGIC_TOOLS");
        start.Environment.Remove("OPENPATHOLOGIC_RESOURCES");
        using Process process = Process.Start(start)!;
        try
        {
            result.Outcome = Follow(process, result, lines);
        }
        catch
        {
            result.Outcome = "cortada";
            throw;
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(10_000);
            }
            Collect(result, lines);
            ReadErrors(result, log);
            Save();
        }
        if (result.Outcome == NoVideo || result.Of("unsupported").Any())
            throw new DemoException("Esta computadora no puede correr el juego: la placa de video o su driver no tienen lo que hace falta (Vulkan o Direct3D 12). No hay nada que arreglar en la prueba. El registro igual sirve.");
        return result;
    }

    private string Follow(Process process, RunResult result, string lines)
    {
        var silence = Stopwatch.StartNew();
        while (!process.WaitForExit(200))
        {
            CheckStop();
            if (Collect(result, lines))
            {
                silence.Restart();
                Save();
            }
            // Without a card that serves, Godot opens a window with this title and waits for a click.
            process.Refresh();
            if (result.Lines.Count == 0 && process.MainWindowTitle.StartsWith("Unable to initialize", StringComparison.Ordinal)) return NoVideo;
            string last = result.Lines.Count == 0 ? "" : result.Lines[^1].Line.Kind;
            double most = MeasurePlan.SilenceLimit(last);
            if (MeasurePlan.IsHung(last, silence.Elapsed.TotalSeconds)) return string.Create(CultureInfo.InvariantCulture, $"SE COLGÓ: {most:F0} segundos sin avanzar, se cerró a la fuerza");
            // A little later than the plan: the parts end by themselves.
            if (_clock.Elapsed.TotalMinutes > _minutes + 2.5) return "cortada: se acabó el tiempo";
        }
        Collect(result, lines);
        return process.ExitCode == 0 && result.Of("done").Any() ? "bien" : $"FALLÓ: el juego se cerró solo (código {process.ExitCode})";
    }

    // Whether there is something new. The game may be writing the last line.
    private static bool Collect(RunResult result, string path)
    {
        if (!File.Exists(path)) return false;
        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        string all = reader.ReadToEnd();
        string[] whole = all[..(all.LastIndexOf('\n') + 1)].Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        int known = result.Lines.Count;
        foreach (string line in whole.Skip(known)) result.Lines.Add((line, GameLine.Read(line) ?? new GameLine("damaged")));
        return whole.Length > known;
    }

    private static string ReadLog(string path)
    {
        if (!File.Exists(path)) return "";
        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        return reader.ReadToEnd();
    }

    private void ReadErrors(RunResult result, string log)
    {
        const int most = 12;
        var found = ReadLog(log).Split('\n').Select(line => line.Trim())
            .Where(line => line.Contains("ERROR", StringComparison.Ordinal) || line.StartsWith('"') || line.Contains("Exception", StringComparison.Ordinal) || line.Contains("VkResult", StringComparison.Ordinal))
            .GroupBy(line => line).Select(group => group.Count() > 1 ? $"{group.Key} (x{group.Count()})" : group.Key).ToList();
        result.Errors.AddRange(found.Take(most).Select(Clean));
        if (found.Count > most) result.Errors.Add($"y {found.Count - most} más");
    }

    private string Clean(string text) => MeasureLog.Hide(text,
        [(_data, "<data>"), (_root, "<prueba>"), (Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "<usuario>")], [Environment.UserName, Environment.MachineName]);

    // Whole or not at all: the test may be closed at any moment.
    private void Save()
    {
        _report.Minutes = (DateTime.Now - _started).TotalMinutes;
        string draft = Path.Combine(_work, "resultado.tmp");
        File.WriteAllText(draft, MeasureLog.Write(_report), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        File.Move(draft, _logPath, overwrite: true);
    }

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint state);

    [DllImport("kernel32.dll")]
    private static extern uint SetErrorMode(uint mode);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    private sealed class StoppedException : Exception;
}
