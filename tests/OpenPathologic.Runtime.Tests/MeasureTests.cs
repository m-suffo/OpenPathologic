using System.Runtime.Versioning;
using OpenPathologic.Demo.Measuring;

// The program that starts the demo and the test is only for Windows.
[assembly: SupportedOSPlatform("windows")]

namespace OpenPathologic.Runtime.Tests;

// The test for other computers (ENG-139), with made-up measures and computers.
internal static class MeasureTests
{
    private static readonly PowerState Plugged = new(true, 80, "Equilibrado", "Mejor rendimiento");
    private static readonly Computer Notebook = new("ACME Libro 5", "Windows 11 Home 24H2, compilación 26100.1", "Procesador de prueba", 10, 4, 14, 16L << 30, 9L << 30,
        [new("Intel(R) UHD Graphics", "31.0.1", "1-2-2025", 0), new("NVIDIA GeForce RTX 3050 Laptop GPU", "32.0.15", "3-4-2025", 4L << 30)],
        [new("Intel(R) UHD Graphics", 1920, 1080, 144, true)], Plugged);

    internal static void Frames()
    {
        FrameStatistics some = FrameStatistics.Of([40, 10, 10, 20, 33.4]);
        Check(some == new FrameStatistics(5, 20, 33.4, 40, 1), "few frames");
        FrameStatistics many = FrameStatistics.Of(Enumerable.Range(1, 200).Select(each => (double)each).Reverse());
        Check(many is { Median: 100, Percentile99: 198, Worst: 200, SlowCount: 167 }, "many frames");
        Check(FrameStatistics.Of([]).FrameCount == 0, "no frames");
        Check(TownPreparationBudget.Milliseconds(1.0 / 144) == 2, "town budget at 144 fps");
        Check(TownPreparationBudget.Milliseconds(1.0 / 60) == 2, "town budget at 60 fps");
        Check(TownPreparationBudget.Milliseconds(1.0 / 50) == 2, "town budget at 50 fps");
        Check(Math.Abs(TownPreparationBudget.Milliseconds(1.0 / 20) - 11) < 0.001, "town budget at 20 fps");
        Check(TownPreparationBudget.Milliseconds(1.0 / 5) == 12, "town budget at 5 fps");
        Check(TownPreparationBudget.Milliseconds(0) == 2, "zero frame length");
        Check(TownPreparationBudget.Milliseconds(double.NaN) == 2, "unknown frame length");
        Check(MeasureLog.Median([4, 1, 3, 2]) == 2.5 && MeasureLog.Median([]) == 0, "median of places");
    }

    internal static void Plan()
    {
        IReadOnlyList<MeasureRun> fast = MeasurePlan.Fit(MeasurePlan.Whole, 20 * 60, 20);
        Check(fast.SequenceEqual(MeasurePlan.Whole), "a fast computer runs all of it");
        for (int load = 10; load < 600; load += 7)
        {
            IReadOnlyList<MeasureRun> slow = MeasurePlan.Fit(MeasurePlan.Whole, 18 * 60, load);
            Check(slow.Sum(run => run.Seconds + load) <= 18 * 60 + 0.01, $"fits with {load} s of loading");
            Check(slow.Count == 0 || slow[0].Part == "High", "the first one stays");
        }
        Check(MeasurePlan.Fit(MeasurePlan.Whole, 18 * 60, 130) is { Count: 5 } cut && cut.Count(run => run.IsOptional) == 1, "one repetition goes first");
        Check(MeasurePlan.Whole.Take(4).Select(run => run.Part).SequenceEqual(["High", "Medium", "Low", MeasureRun.Settings]), "the order");
        // The budget of the test, less the preparation of the scripts.
        Check(MeasurePlan.Fit(MeasurePlan.Whole, 27 * 60 - 100, 60).SequenceEqual(MeasurePlan.Whole), "all of it with a minute of loading for each part");
        Check(MeasurePlan.Fit(MeasurePlan.Whole, 30, 20).Count == 0, "no time");
    }

    internal static void Hang()
    {
        Check(!MeasurePlan.IsHung("loading_begin", 90), "a load of 90 s after a measure");
        Check(!MeasurePlan.IsHung("loading_begin", 299) && MeasurePlan.IsHung("loading_begin", 300), "a load of 300 s");
        Check(!MeasurePlan.IsHung("phase", 90) && !MeasurePlan.IsHung("loading", 90) && MeasurePlan.IsHung("phase", 300), "inside a load");
        Check(MeasurePlan.IsHung("measure", 60) && MeasurePlan.IsHung("begin", 60) && !MeasurePlan.IsHung("measure", 59), "measuring");
    }

    internal static void Restart()
    {
        GameLine begin = new("begin", "ssao_off"), loading = new("loading_begin", Name: "first_street");
        RunResult first = Run("opciones", MeasureRun.Settings, Measure("High", "street_1", "day", 20, 25, 18), loading);
        RunResult again = Run("opciones", MeasureRun.Settings, loading);
        RunResult other = Run("opciones", MeasureRun.Settings, Measure("High", "street_1", "day", 20, 25, 18), begin);
        Check(first.Failure == again.Failure, "the same failure twice");
        Check(first.Failure != other.Failure, "another failure");
        Check(first.Measured.SequenceEqual(["street_1/day/High"]) && !again.Measured.Any(), "what is not repeated");
    }

    internal static void FirstStreet()
    {
        var report = new MeasureReport("abc", new DateTime(2026, 1, 2), Notebook) { Status = "completa" };
        report.Runs.Add(Run("calidad Alta", "High",
            new("loading_begin", Name: "first_street", FreeMegabytes: 900, ProcessMegabytes: 1300, PrivateMegabytes: 2000, CardMegabytes: 500),
            new("phase", Name: "files", Seconds: 1.5), new("phase", Name: "first_draw", Seconds: 48),
            new("phase", Name: "steady", Seconds: 2, Worst: 300, Pipelines: 120, FreeMegabytes: 100, CardMegabytes: 1400),
            new("loading", Name: "first_street", Seconds: 57.2)));
        report.Runs.Add(Run("calidad Media", "Medium", new GameLine("loading_begin", Name: "first_street")));
        string text = MeasureLog.Write(report);
        Check(text.Contains("PRIMERA SALIDA A LA CALLE") && text.Contains("* calidad Alta: 57.2 s en total"), "the section");
        Check(text.Contains("esperar archivos 1.5, primer dibujo 48.0, hasta quedar estable 2.0"), "the phases");
        Check(text.Contains("libre 900, juego 1300 (reservado 2000), placa 500") && text.Contains("300 ms, 120 pipelines"), "the memory");
        Check(text.Contains("* calidad Media: no terminó de cargar"), "a load that broke");
    }

    internal static void Log()
    {
        var report = new MeasureReport("abc", new DateTime(2026, 1, 2), Notebook) { Status = "completa" };
        RunResult high = Run("calidad Alta", "High", Measure("High", "street_1", "day", 20, 25, 18), Measure("High", "street_2", "day", 500, 500, 500));
        RunResult low = Run("calidad Baja", "Low", Measure("Low", "street_1", "day", 10, 12.5, 3));
        RunResult last = Run("calidad Alta por última vez", "High", Measure("High", "street_1", "day", 25, 40, 24));
        // High goes from 20 to 24 in the first place while the settings are measured: the reference is 22.
        RunResult settings = Run("opciones", MeasureRun.Settings,
            Measure("High", "street_1", "day", 20, 0, 10, 1), Measure("ssao_off", "street_1", "day", 20, 0, 9, 1), Measure("scale_50", "street_1", "day", 11, 0, 5, 1),
            Measure("High", "street_1", "day", 24, 0, 12, 1), Measure("scale_50", "street_2", "day", 11, 0, 5, 2));
        settings.Lines.Add(("{\"kind\":\"mea", new GameLine("damaged")));
        report.Runs.AddRange([high, low, settings, last]);

        var savings = MeasureLog.Savings(report.Runs);
        Check(savings is [("scale_50", [6, double.NaN, 11, double.NaN]), ("ssao_off", [2, _, 2, _])], "savings, the largest first, only where high was measured");
        string text = MeasureLog.Write(report);
        // The second street is not in the other runs.
        Check(Row(text, "calidad Alta  ").Contains("50 (40)") && Row(text, "calidad Alta  ").EndsWith("la placa de video", StringComparison.Ordinal), "high preset");
        Check(Row(text, "calidad Baja  ").Contains("100 (80)") && Row(text, "calidad Baja  ").EndsWith("el procesador", StringComparison.Ordinal), "low preset");
        Check(text.Contains("más lenta en un 25 %"), "heat");
        string[] data = text[(text.IndexOf(MeasureLog.DataMark, StringComparison.Ordinal) + MeasureLog.DataMark.Length)..].Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Check(data.Length == 4 + 10 && data.Count(line => GameLine.Read(line) is { Kind: "measure", Median: > 0 }) == 9, "a program reads every whole line");
    }

    internal static void Distance()
    {
        var report = new MeasureReport("abc", new DateTime(2026, 1, 2), Notebook) { Status = "completa" };
        report.Runs.Add(Run("opciones", MeasureRun.Settings,
            Measure("High", "street_1", "day", 10, 0, 8, 1), Measure("draw_40", "street_1", "day", 8, 0, 7, 1) with { Draws = 900 },
            Measure("draw_200", "street_1", "day", 25, 60, 20, 1) with { Draws = 5000, CardMegabytes = 3000 },
            Measure("High", "street_1", "night", 20, 0, 16, 2), Measure("fog_off", "street_1", "night", 20, 0, 16, 2)));
        string text = MeasureLog.Write(report);
        string table = text[text.IndexOf("DISTANCIA Y NIEBLA", StringComparison.Ordinal)..text.IndexOf("LA COMPUTADORA\r\n-", StringComparison.Ordinal)];
        Check(!text.Contains("CUÁNTO AHORRA"), "distances are not in the table of the settings");
        Check(Row(table, "Dibujar hasta 40 m (hoy 60)").Contains("900") && Row(table, "Dibujar hasta 40 m (hoy 60)").Contains("ahorra 2.00 ms"), "a saving");
        string far = Row(table, "Dibujar hasta 200 m");
        Check(far.Contains("5000") && far.Contains(" 40 ") && far.Contains("CUESTA 12.00 ms") && far.Contains("CUESTA 15.00 ms") && far.Contains("3000") && far.EndsWith("60.0", StringComparison.Ordinal), far);
        Check(Row(table, "Sin niebla").Contains("noche") && Row(table, "Hoy: 60 m con niebla").Contains('-'), "no fog and today");
    }

    internal static void EmptyLog()
    {
        string text = MeasureLog.Write(new MeasureReport("abc", default, Notebook) { Status = "sin datos" });
        Check(text.Contains("sin datos") && text.Contains("ninguna, no llegó a abrirse") && text.Contains("ACME"), "the computer is there without measures");
    }

    internal static void Hardware()
    {
        string text = string.Join('\n', Notebook.Describe("NVIDIA GeForce RTX 3050 Laptop GPU"));
        Check(text.Split('\n').Single(line => line.Contains("LA QUE USÓ")).Contains("4.0 GB, driver 32.0.15"), "the card in use");
        Check(text.Contains("4 rápidos y 6 de bajo consumo") && text.Contains("1920x1080 a 144 Hz, conectada a Intel(R) UHD Graphics"), "cores and screen");
        Check(string.Join('\n', Notebook.Describe("Intel(R) UHD Graphics 620")).Contains("compartida o desconocida, driver 31.0.1 del 1-2-2025  <--"), "the card with other marks");
        Check(new PowerState(false, 41, "x", "y").ToString().Contains("CON BATERÍA") && new PowerState(true, null, "x", "y").ToString().Contains("sin batería"), "power");

        string clean = MeasureLog.Hide(@"open C:\Users\Ana Paz\Prueba\x and D:/juego/data/a.vfs, c:\\users\\ana paz\\y by ANA on pc-7 in Banana; C:/Users/otro/z",
            [(@"D:\juego\data", "<data>"), (@"C:\Users\Ana Paz\Prueba", "<prueba>"), (@"C:\Users\Ana Paz", "<usuario>")], ["Ana", "PC-7"]);
        Check(clean == @"open <prueba>\x and <data>/a.vfs, <usuario>\\y by <nombre> on <nombre> in Banana; C:/Users/<nombre>/z", clean);
    }

    private static RunResult Run(string title, string part, params GameLine[] lines)
    {
        var run = new RunResult(new MeasureRun(title, part, 1), Plugged) { Outcome = "bien" };
        run.Lines.AddRange(lines.Select(line => (System.Text.Json.JsonSerializer.Serialize(line), line)));
        return run;
    }

    private static GameLine Measure(string config, string place, string hour, double median, double p99, double gpu, int step = 0) =>
        new("measure", config, place, hour, step, 100, median, p99, p99, 0, 1, gpu);

    private static string Row(string text, string start) => text.Split("\r\n").First(line => line.StartsWith(start, StringComparison.Ordinal));

    private static void Check(bool condition, string what)
    {
        if (!condition) throw new InvalidOperationException(what);
    }
}
