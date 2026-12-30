using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace OpenPathologic.Demo.Measuring;

/// <summary>A line that the game wrote (<c>NotebookTest</c>). Each kind of line has only some of the values.</summary>
internal sealed record GameLine(string Kind, string? Config = null, string? Place = null, string? Hour = null, int Step = 0, int Frames = 0,
    [property: JsonPropertyName("median_ms")] double Median = 0, [property: JsonPropertyName("p99_ms")] double Percentile99 = 0,
    [property: JsonPropertyName("worst_ms")] double Worst = 0, [property: JsonPropertyName("over_33")] int SlowCount = 0,
    [property: JsonPropertyName("cpu_ms")] double Cpu = 0, [property: JsonPropertyName("gpu_ms")] double Gpu = 0, long Draws = 0,
    [property: JsonPropertyName("card_mb")] long CardMegabytes = 0, [property: JsonPropertyName("process_mb")] long ProcessMegabytes = 0,
    string? Name = null, double Seconds = 0, string? Card = null, string? Driver = null, string? Api = null, int Width = 0, int Height = 0,
    [property: JsonPropertyName("measured_seconds")] double MeasuredSeconds = 0,
    [property: JsonPropertyName("free_mb")] long FreeMegabytes = 0, [property: JsonPropertyName("private_mb")] long PrivateMegabytes = 0, double Pipelines = 0)
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };

    /// <summary>Null when the line was cut halfway.</summary>
    internal static GameLine? Read(string text)
    {
        try { return JsonSerializer.Deserialize<GameLine>(text, Options); }
        catch (JsonException) { return null; }
    }
}

/// <summary>One start of the game and what came out of it.</summary>
internal sealed class RunResult(MeasureRun run, PowerState power)
{
    internal MeasureRun Run { get; } = run;
    internal PowerState Power { get; } = power;
    internal List<(string Text, GameLine Line)> Lines { get; } = [];
    internal List<string> Errors { get; } = [];
    internal string Outcome { get; set; } = "en marcha";

    /// <summary>How and where it broke: the same twice in a row is not tried a third time.</summary>
    internal string Failure => Lines.Count == 0 ? Outcome
        : Lines[^1].Line is var last ? $"{Outcome}|{last.Kind}|{last.Name}|{last.Config}|{last.Place}|{last.Hour}" : Outcome;

    /// <summary>The settings it measured, as <c>place/hour/setting</c>: one is measured when its line is there.</summary>
    internal IEnumerable<string> Measured => Of("measure").Select(line => $"{line.Place}/{line.Hour}/{line.Config}");

    internal IEnumerable<GameLine> Of(string kind) => Lines.Select(each => each.Line).Where(line => line.Kind == kind);
}

/// <summary>All that the log says.</summary>
internal sealed class MeasureReport(string version, DateTime started, Computer computer)
{
    internal string Version { get; } = version;
    internal DateTime Started { get; } = started;
    internal Computer Computer { get; } = computer;
    internal string Status { get; set; } = "en marcha: si esto quedó así, la prueba se cortó de golpe";
    internal double Minutes { get; set; }
    internal List<string> Notes { get; } = [];
    internal List<RunResult> Runs { get; } = [];
}

/// <summary>Writes the log: first what a person wants to know, below every measure as a line of JSON.</summary>
internal static partial class MeasureLog
{
    internal const string DataMark = "=== DATOS (una línea de JSON por medida) ===";

    private static readonly Dictionary<string, string> Names = new()
    {
        ["High"] = "Alta",
        ["Medium"] = "Media",
        ["Low"] = "Baja",
        ["medium_67"] = "Media 67 %, sin MSAA",
        ["medium_67_plain"] = "Media 67 % sin MSAA/DOF/SSAO",
        ["low_85"] = "Baja con escala 85 %",
        ["scale_75"] = "Escala de dibujo 75 %",
        ["scale_50"] = "Escala de dibujo 50 %",
        ["sun_medium"] = "Sombras del sol: Media",
        ["sun_low"] = "Sombras del sol: Baja",
        ["sun_off"] = "Sombras del sol: no",
        ["grass_medium"] = "Pasto: Media",
        ["grass_low"] = "Pasto: Baja",
        ["msaa_off"] = "Sin MSAA",
        ["ssao_off"] = "Sin SSAO",
        ["glow_off"] = "Sin resplandor (glow)",
        ["dof_off"] = "Sin profundidad de campo",
        ["draw_40"] = "Dibujar hasta 40 m (hoy 60)",
        ["draw_50"] = "Dibujar hasta 50 m",
        ["draw_80"] = "Dibujar hasta 80 m",
        ["draw_120"] = "Dibujar hasta 120 m",
        ["draw_200"] = "Dibujar hasta 200 m",
        ["fog_off"] = "Sin niebla (60 m)",
        ["medium_draw_40"] = "Media y hasta 40 m",
        ["low_draw_40"] = "Baja y hasta 40 m",
        ["start"] = "arranque",
        ["house"] = "casa",
        ["first_street"] = "primera salida",
        ["walk"] = "paseo",
        ["day"] = "día",
        ["night"] = "noche"
    };

    /// <summary>The name for a person of something the game measured.</summary>
    internal static string Title(string name) => Names.GetValueOrDefault(name) ?? name.Replace("street_", "calle ", StringComparison.Ordinal);

    internal static string Write(MeasureReport report)
    {
        var text = new StringBuilder();
        void Line(string line = "") => text.Append(line).Append("\r\n");
        void Head(string title)
        {
            Line();
            Line(title);
            Line(new string('-', title.Length));
        }

        List<RunResult> presets = [.. report.Runs.Where(run => run.Run.Part != MeasureRun.Settings && run.Of("measure").Any())];
        string? card = report.Runs.SelectMany(run => run.Of("start")).Select(line => line.Card).FirstOrDefault();
        Line("PRUEBA DE OPENPATHOLOGIC EN ESTA COMPUTADORA");
        Line($"Versión de la prueba: {report.Version}");
        Line($"Fecha: {report.Started:yyyy-MM-dd HH:mm}. Duró {Number(report.Minutes, 1)} minutos.");
        Line($"Estado: {report.Status}");
        foreach (string note in report.Notes) Line($"Nota: {note}");

        Head("RESUMEN: CUADROS POR SEGUNDO (más es mejor; 60 es muy bien, menos de 30 se siente lento)");
        if (presets.Count == 0) Line("No se llegó a medir ninguna calidad.");
        else foreach (string line in Presets(presets)) Line(line);

        List<(string Config, double[] Saved)> all = Savings(report.Runs), savings = [.. all.Where(each => !IsDistance(each.Config))];
        if (savings.Count != 0)
        {
            Head("CUÁNTO AHORRA CADA OPCIÓN CONTRA LA CALIDAD ALTA (milisegundos por cuadro, con la imagen quieta)");
            Line($"{"",-28}{"placa, día",12}{"placa, noche",14}{"cuadro, día",14}{"cuadro, noche",15}");
            foreach ((string config, double[] saved) in savings)
                Line($"{Title(config),-28}{Number(saved[0], 2),12}{Number(saved[1], 2),14}{Number(saved[2], 2),14}{Number(saved[3], 2),15}");
            Line("«Cuadro» es lo que gana el jugador; si gana mucho menos que la placa, el que frena es el procesador.");
        }

        List<(string Config, double[] Saved)> distances = [.. all.Where(each => IsDistance(each.Config))];
        if (distances.Count != 0)
        {
            Head("DISTANCIA Y NIEBLA (contra la calidad Alta de hoy, 60 m con niebla; la niebla se aleja o acerca en la misma proporción)");
            foreach (string line in Distances(report.Runs, distances)) Line(line);
        }

        Head("LA COMPUTADORA");
        foreach (string line in report.Computer.Describe(card)) Line(line);
        if (report.Runs.SelectMany(run => run.Of("start")).FirstOrDefault() is { } start) Line($"El juego dibujó con {start.Driver} {start.Api}");
        if (report.Runs.SelectMany(run => run.Of("screen")).FirstOrDefault() is { } screen) Line($"Tamaño de la imagen: {screen.Width}x{screen.Height}");

        Head("CÓMO SALIÓ CADA PARTE (esperas en segundos)");
        foreach (RunResult run in report.Runs)
        {
            Line($"{run.Run.Title}: {run.Outcome}. {string.Join(", ", run.Of("loading").Select(each => $"{Title(each.Name!)} {Number(each.Seconds, 1)}"))}");
            if (run.Power.IsPluggedIn != report.Computer.Power.IsPluggedIn || run.Power.Mode != report.Computer.Power.Mode) Line($"   Cambió la energía: {run.Power}");
        }

        List<string> ways = [.. report.Runs.SelectMany(FirstStreet)];
        if (ways.Count != 0)
        {
            Head("PRIMERA SALIDA A LA CALLE (segundos de cada paso; memoria en MB, antes y después)");
            foreach (string line in ways) Line(line);
        }

        Head("MENSAJES DE ERROR DEL JUEGO");
        List<string> errors = [.. report.Runs.SelectMany(run => run.Errors.Select(error => $"{run.Run.Title}: {error}"))];
        if (errors.Count == 0) Line("Ninguno.");
        foreach (string error in errors) Line(error);

        Head("CADA LUGAR (milisegundos; «lentos» son los cuadros de más de 33 ms)");
        foreach (RunResult run in report.Runs.Where(run => run.Of("measure").Any()))
        {
            Line($"* {run.Run.Title}");
            Line($"  {"opción",-28}{"lugar",-10}{"hora",-7}{"cuadros",8}{"mediana",9}{"p99",8}{"peor",8}{"lentos",8}{"CPU",7}{"GPU",7}{"dibujos",9}{"MB placa",10}{"MB juego",10}");
            foreach (GameLine each in run.Of("measure"))
                Line($"  {Title(each.Config!),-28}{Title(each.Place!),-10}{Title(each.Hour!),-7}{each.Frames,8}{Number(each.Median, 2),9}{Number(each.Percentile99, 2),8}{Number(each.Worst, 1),8}" +
                    $"{each.SlowCount,8}{Number(each.Cpu, 2),7}{Number(each.Gpu, 2),7}{each.Draws,9}{each.CardMegabytes,10}{each.ProcessMegabytes,10}");
        }

        Line();
        Line(DataMark);
        for (int i = 0; i < report.Runs.Count; i++)
        {
            RunResult run = report.Runs[i];
            Line(JsonSerializer.Serialize(new { kind = "run", run = i + 1, part = run.Run.Part, seconds = Math.Round(run.Run.Seconds), plugged_in = run.Power.IsPluggedIn, battery = run.Power.Battery }));
            foreach ((string line, _) in run.Lines) Line(line);
        }
        return text.ToString();
    }

    private static readonly (string Name, string Title)[] Phases =
    [
        ("files", "esperar archivos"), ("meshes", "mallas y texturas a la placa"), ("world", "cielo, luces y lluvia"), ("people", "gente"),
        ("first_draw", "primer dibujo"), ("steady", "hasta quedar estable")
    ];

    // A step that is missing is the one in which the game stopped.
    private static IEnumerable<string> FirstStreet(RunResult run)
    {
        if (run.Of("loading_begin").FirstOrDefault(line => line.Name == "first_street") is not { } before) yield break;
        double? total = run.Of("loading").FirstOrDefault(line => line.Name == "first_street")?.Seconds;
        yield return $"* {run.Run.Title}: {(total is { } seconds ? $"{Number(seconds, 1)} s en total" : "no terminó de cargar")}";
        List<GameLine> phases = [.. run.Of("phase")];
        if (phases.Count != 0)
            yield return "  " + string.Join(", ", Phases.Select(phase => (phase.Title, Line: phases.FirstOrDefault(line => line.Name == phase.Name)))
                .Where(each => each.Line != null).Select(each => $"{each.Title} {Number(each.Line!.Seconds, 1)}"));
        yield return $"  antes:   {Memory(before)}";
        if (phases.FirstOrDefault(line => line.Name == "steady") is { } after)
            yield return $"  después: {Memory(after)}; peor cuadro siguiente {Number(after.Worst, 0)} ms, {Number(after.Pipelines, 0)} pipelines nuevos";

        if (run.Of("uploaded").FirstOrDefault() is { } uploaded) yield return $"  a la placa: {uploaded.Name}";

        static string Memory(GameLine line) =>
            $"libre {line.FreeMegabytes}, juego {line.ProcessMegabytes} (reservado {line.PrivateMegabytes}), placa {line.CardMegabytes}";
    }

    // Only the places that every run reached, or the longest run would be compared by other streets.
    private static IEnumerable<string> Presets(List<RunResult> runs)
    {
        static (string, string) Where(GameLine line) => (line.Place!, line.Hour!);
        IEnumerable<GameLine> Streets(RunResult run) => run.Of("measure").Where(line => line.Place!.StartsWith("street_", StringComparison.Ordinal));
        List<RunResult> walked = [.. runs.Where(run => Streets(run).Any())];
        HashSet<(string, string)> common = walked.Count == 0 ? [] : [.. walked.Select(run => Streets(run).Select(Where)).Aggregate((all, some) => all.Intersect(some))];

        yield return $"{"",-32}{"calle de día",16}{"calle de noche",16}{"paseo de día",16}{"paseo de noche",16}{"en una casa",16}   frena más";
        foreach (RunResult run in runs)
        {
            List<GameLine> streets = [.. Streets(run).Where(line => common.Contains(Where(line)))], lines = [.. run.Of("measure")];
            string row = $"{run.Run.Title,-32}" + Cell(streets.Where(line => line.Hour == "day")) + Cell(streets.Where(line => line.Hour == "night")) +
                Cell(lines.Where(line => line is { Place: "walk", Hour: "day" })) + Cell(lines.Where(line => line is { Place: "walk", Hour: "night" })) + Cell(lines.Where(line => line.Place == "house"));
            if (streets.Count != 0) row += Median(streets.Select(line => line.Gpu)) > 0.8 * Median(streets.Select(line => line.Median)) ? "   la placa de video" : "   el procesador";
            yield return row;
        }
        yield return "Entre paréntesis, los cuadros por segundo en los peores momentos (el 1 % más lento).";

        List<double> high = [.. runs.Where(run => run.Run.Part == "High").Select(run => Streets(run).Where(line => common.Contains(Where(line))).ToList())
            .Where(lines => lines.Count != 0).Select(lines => Median(lines.Select(line => line.Median)))];
        if (high.Count > 1)
            yield return $"Calor: entre la primera y la última vez, la calidad Alta fue {(high[^1] >= high[0] ? "más lenta" : "más rápida")} en un {Number(Math.Abs(high[^1] / high[0] - 1) * 100, 0)} %.";
    }

    private static bool IsDistance(string config) => config == "fog_off" || config.Contains("draw_", StringComparison.Ordinal);

    // In the order the game measured them, under today's picture. The draw calls show whether a longer distance really draws more.
    private static IEnumerable<string> Distances(IEnumerable<RunResult> runs, List<(string Config, double[] Saved)> saved)
    {
        List<GameLine> lines = [.. runs.Where(run => run.Run.Part == MeasureRun.Settings).SelectMany(run => run.Of("measure")).Where(line => line.Place != "house")];
        string Change(double milliseconds) => double.IsNaN(milliseconds) ? "-"
            : $"{(milliseconds < 0 ? "CUESTA" : "ahorra")} {Number(Math.Abs(milliseconds), 2)} ms";

        yield return $"{"",-30}{"hora",-7}{"dibujos",9}{"cuadros/s",11}{"placa",17}{"cuadro",17}{"MB placa",10}{"peor ms",9}";
        foreach (string config in lines.Select(line => line.Config!).Distinct().Where(config => config == "High" || IsDistance(config)))
            foreach ((string hour, int at) in new[] { ("day", 0), ("night", 1) })
            {
                List<GameLine> some = [.. lines.Where(line => line.Config == config && line.Hour == hour)];
                if (some.Count == 0) continue;
                double[]? each = saved.FirstOrDefault(one => one.Config == config).Saved;
                yield return $"{(config == "High" ? "Hoy: 60 m con niebla" : Title(config)),-30}{Title(hour),-7}{Number(Median(some.Select(line => (double)line.Draws)), 0),9}" +
                    $"{Rate(Median(some.Select(line => line.Median))),11}{(each == null ? "-" : Change(each[at])),17}{(each == null ? "-" : Change(each[at + 2])),17}" +
                    $"{some.Max(line => line.CardMegabytes),10}{Number(some.Max(line => line.Worst), 1),9}";
            }
    }

    private static string Cell(IEnumerable<GameLine> some)
    {
        List<GameLine> lines = [.. some];
        return lines.Count == 0 ? $"{"-",16}" : $"{Rate(Median(lines.Select(line => line.Median))) + " (" + Rate(Median(lines.Select(line => line.Percentile99))) + ")",16}";
    }

    private static string Rate(double milliseconds) => milliseconds > 0 ? Number(1000 / milliseconds, 0) : "-";

    /// <summary>What each setting saves against the high quality in the same stopped pictures: the card and the whole frame, by day and by
    /// night. High is measured before and after, so a computer that slows down does not count against the last ones.</summary>
    internal static List<(string Config, double[] Saved)> Savings(IEnumerable<RunResult> runs)
    {
        var saved = new Dictionary<string, List<(bool IsNight, double Gpu, double Frame)>>();
        foreach (var place in runs.Where(run => run.Run.Part == MeasureRun.Settings).SelectMany((run, i) => run.Of("measure").Select(line => (Run: i, Line: line)))
            .Where(each => each.Line.Place != "house").GroupBy(each => (each.Run, each.Line.Step)))
        {
            List<GameLine> lines = [.. place.Select(each => each.Line)], high = [.. lines.Where(line => line.Config == "High")];
            if (high.Count == 0) continue;
            foreach (GameLine line in lines.Where(line => line.Config != "High"))
            {
                if (!saved.TryGetValue(line.Config!, out var all)) saved[line.Config!] = all = [];
                all.Add((line.Hour == "night", high.Average(each => each.Gpu) - line.Gpu, high.Average(each => each.Median) - line.Median));
            }
        }
        double Of(string config, bool isNight, Func<(bool, double Gpu, double Frame), double> value) =>
            saved[config].Where(each => each.IsNight == isNight).Select(value).ToList() is { Count: > 0 } values ? Median(values) : double.NaN;
        return [.. saved.Keys.Select(config => (config, new[] { Of(config, false, each => each.Gpu), Of(config, true, each => each.Gpu), Of(config, false, each => each.Frame), Of(config, true, each => each.Frame) }))
            .OrderByDescending(each => double.IsNaN(each.Item2[0]) ? 0 : each.Item2[0])];
    }

    internal static double Median(IEnumerable<double> values)
    {
        double[] sorted = [.. values.Order()];
        return sorted.Length == 0 ? 0 : (sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) / 2;
    }

    /// <summary>Takes out of a text the folders and the names that would tell whose computer it is.</summary>
    /// <param name="folders">With what is written in their place. The longest first.</param>
    /// <param name="names">Only as whole words.</param>
    internal static string Hide(string text, IEnumerable<(string Folder, string Label)> folders, IEnumerable<string> names)
    {
        foreach ((string folder, string label) in folders.Where(each => each.Folder.Length > 3))
            foreach (string form in new[] { folder.TrimEnd('\\'), folder.TrimEnd('\\').Replace('\\', '/'), folder.TrimEnd('\\').Replace(@"\", @"\\", StringComparison.Ordinal) })
                text = text.Replace(form, label, StringComparison.OrdinalIgnoreCase);
        foreach (string name in names.Where(name => name.Length > 0))
            text = Regex.Replace(text, $@"(?<!\w){Regex.Escape(name)}(?!\w)", "<nombre>", RegexOptions.IgnoreCase);
        return UserFolder().Replace(text, "$1<nombre>");
    }

    // Anybody's folder, whatever the name.
    [GeneratedRegex(@"([\\/]Users[\\/]+)[^\\/""']+", RegexOptions.IgnoreCase)]
    private static partial Regex UserFolder();

    private static string Number(double value, int digits) => double.IsNaN(value) ? "-" : value.ToString($"F{digits}", CultureInfo.InvariantCulture);
}
