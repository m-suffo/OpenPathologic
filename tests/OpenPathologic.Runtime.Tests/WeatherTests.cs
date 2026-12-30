using System.Numerics;
using OpenPathologic.Formats.Scenes;

namespace OpenPathologic.Runtime.Tests;

internal static class WeatherTests
{
    private static SaveParts Start(Func<ScriptHost, QuestNatives, QuestScript> create, int seed = 0)
    {
        var world = new WorldStart(new WorldDefinition("start.bin", new Dictionary<string, string>()), _ => [], _ => { }, seed);
        var host = new ScriptHost(GameClock.NewGame(), _ => { });
        world.Quests = new QuestWorld(world, host, new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>
        {
            ["weather.bin"] = create
        }, _ => null, () => [], _ => { });
        return new SaveParts(host, null, world, PlayerState.FromExtras("<Extras><Properties><money type=\"int\">100</money></Properties></Extras>"),
            new PlayerGear(30), []);
    }

    private static QuestScript Synthetic(ScriptHost host, QuestNatives services) => new(() =>
    {
        object?[] sky = [.. Enumerable.Range(0, 10).Select(i => $"sky{i}"), false, Vector3.Zero,
            Vector3.One, 10f, 20f, Vector3.One, Vector3.Zero];
        services.Call("ForceWeather", sky);
        services.Call("Sleep", [1f]);
        sky[0] = "later";
        sky[11] = Vector3.One;
        services.Call("ChangeWeather", [.. sky, 9f - host.GetGameTime()]);
    });

    internal static void Schedule()
    {
        SaveParts game = Start(Synthetic);
        TownWeather weather = game.World.Quests!.Weather!;
        Require(weather.Current.Sun == Vector3.Zero && game.WorldHost.GetGameTime() == 6);
        game.WorldHost.Advance(TimeSpan.FromHours(2));
        Require(weather.Current is { StartHours: 7, EndHours: 9, Blend: 0.5f } && weather.Current.Sun == new Vector3(0.5f));
        SaveParts loaded = Start(Synthetic);
        SaveGame.FromJson(SaveGame.Capture(game, null).ToJson()).Restore(loaded);
        TownWeather saved = loaded.World.Quests!.Weather!;

        // A sky preview shows another hour and rain, moves no clock and leaves no trace.
        WeatherSample own = weather.Current;
        double ownHours = weather.Hours;
        weather.Preview = new SkyPreview(23, 1);
        Require(weather.Hours == ownHours && weather.SkyHours == Math.Floor(ownHours / 24) * 24 + 23 && weather.Current.RainLevel == 1);
        weather.Preview = default;
        Require(weather.Current == own && weather.SkyHours == ownHours);
        Require(saved.Current.Blend == weather.Current.Blend && saved.Current.From.Sky[0] == "sky0" && saved.Current.To.Sky[0] == "later");
        loaded.WorldHost.Advance(TimeSpan.FromHours(1));
        Require(saved.Current.Sun == Vector3.One);
    }

    internal static void Sun()
    {
        SunPosition rise = SunPosition.At(6), noon = SunPosition.At(13.5), set = SunPosition.At(21);
        Require(rise.AzimuthDegrees == 90 && set.AzimuthDegrees == -90 && Math.Abs(noon.AzimuthDegrees) < 0.01f);
        Require(Math.Abs(noon.ElevationDegrees - 45) < 0.01f && Math.Abs(rise.ElevationDegrees - 8) < 0.01f &&
            Math.Abs(set.ElevationDegrees - 8) < 0.01f);
        Require(SunPosition.At(10).AzimuthDegrees > SunPosition.At(11).AzimuthDegrees &&
            SunPosition.At(10).ElevationDegrees < SunPosition.At(11).ElevationDegrees);
        // Midnight does not swing the sun back before its light is gone.
        Require(SunPosition.At(23) == set && SunPosition.At(0.5) == set && SunPosition.At(3) == rise);
    }

    internal static void Rain()
    {
        static QuestScript Wet(ScriptHost host, QuestNatives services) => new(() =>
        {
            object?[] draw = [0f, 2, 20];
            services.Call("rand", draw);
            services.Call("SetTimer", [40, draw[0]]);
            Synthetic(host, services).Entry();
        });
        SaveParts game = Start(Wet);
        TownWeather weather = game.World.Quests!.Weather!;
        Require(weather.Current.RainLevel == 0);
        game.WorldHost.Advance(TimeSpan.FromHours(16)); // seed zero, first rain at 21:04
        WeatherSample wet = weather.Current;
        Require(wet.RainLevel is > 0.45f and < 0.47f && wet.RainSkyBlend == wet.RainLevel);
        Require(Vector3.Distance(wet.Fog, Vector3.One * (1 - wet.RainLevel)) < 0.0001f);
        SaveParts restored = Start(Wet, seed: 7);
        SaveGame.FromJson(SaveGame.Capture(game, null).ToJson()).Restore(restored);
        TownWeather loaded = restored.World.Quests!.Weather!;
        Require(loaded.Current.RainLevel == wet.RainLevel);
        restored.World.Quests.TownShown = true;
        int thunder = 0;
        for (int i = 0; i < 3600 && loaded.Current.RainLevel > 0; i++)
        {
            double previous = loaded.Hours;
            restored.WorldHost.Advance(TimeSpan.FromSeconds(10));
            game.WorldHost.Advance(TimeSpan.FromSeconds(10));
            Require(loaded.Current.RainLevel == weather.Current.RainLevel && weather.ThunderSince(previous) == null);
            if (loaded.ThunderSince(previous) is "thunder1" or "thunder2" or "thunder3") thunder++;
        }
        Require(thunder > 0 && loaded.Current.RainSkyBlend == 0 && loaded.Current.Fog == Vector3.One);
    }

    // Optional local probe. Only the generated factory reads original data.
    internal static int Imported()
    {
#if IMPORTED_SCENE
        var create = Generated.ImportedScene.Quests["weather.bin"];
        SaveParts game = Start(create);
        Check(6, "night", "night", Vector3.Zero, new(70), new(50), new(50));
        game.WorldHost.Advance(TimeSpan.FromHours(1));
        SaveParts loaded = Start(create);
        SaveGame.FromJson(SaveGame.Capture(game, null).ToJson()).Restore(loaded);
        game = loaded;
        Require(game.World.Quests!.Weather!.Current is { StartHours: 6, EndHours: 8, Blend: 0.5f });
        Check(8, "dawn", "dawn", new(130, 70, 46), new(180, 129, 82), new(153, 112, 72), new(124, 87, 54));
        CheckDay(11);
        Check(19, "dawn", "dawn", new(130, 70, 46), new(180, 129, 82), new(153, 112, 72), new(124, 87, 54));
        Check(21, "night", "night", Vector3.Zero, new(70), new(50), new(50));
        CheckDay(35);
        Check(59, "day", "day", new(60, 52, 43), new(150, 140, 100), new(93, 87, 66), new(95, 83, 74));
        CheckDay(275);
        SaveParts forecast = Start(create);
        TownWeather weather = forecast.World.Quests!.Weather!;
        forecast.World.Quests.TownShown = true;
        int sounds = 0;
        float peak = 0;
        bool wet = false;
        for (int i = 0; i < 24 * 360; i++)
        {
            double previous = weather.Hours;
            forecast.WorldHost.Advance(TimeSpan.FromSeconds(10));
            float level = weather.Current.RainLevel;
            if (wet != (level > 0))
            {
                wet = !wet;
                Console.WriteLine($"hours={weather.Hours:F4} rain={wet}");
            }
            peak = Math.Max(peak, level);
            if (weather.ThunderSince(previous) != null) sounds++;
        }
        Console.WriteLine($"peak={peak:F4} thunder={sounds}");
        Require(peak is > 0 and <= 1 && sounds > 0);
        return 0;

        void CheckDay(int hour) => Check(hour, "day_clear", "day", new(100), new(150, 130, 120), new(150, 130, 110), new(95, 83, 74));

        void Check(int hour, string clear, string rain, Vector3 sun, Vector3 ambient, Vector3 fog, Vector3 wet)
        {
            game.WorldHost.Advance(TimeSpan.FromHours(hour) - game.WorldHost.Clock.Elapsed);
            WeatherSample sample = game.World.Quests!.Weather!.Current;
            WeatherPreset preset = sample.Blend == 0 ? sample.From : sample.To;
            Console.WriteLine($"hour={hour} sky={preset.Sky[0]} sun={sample.Sun * 255} fog={sample.Fog * 255}");
            Require(sample.Blend is 0 or 1 && preset is { Flag: false, FogStart: 3000, FogEnd: 5000 });
            Require(Vector3.Distance(sample.Sun * 255, sun) < 0.01f && Vector3.Distance(sample.Ambient * 255, ambient) < 0.01f);
            Require(Vector3.Distance(preset.ClearFog * 255, fog) < 0.01f && Vector3.Distance(preset.RainFog * 255, wet) < 0.01f);
            string[] faces = ["bk", "ft", "lt", "rt", "up"];
            Require(preset.Sky.SequenceEqual(faces.Select(f => $"{clear}_{f}.tex").Concat(faces.Select(f => $"{rain}_rain_{f}.tex"))));
        }
#else
        throw new InvalidOperationException("Import weather.bin first.");
#endif
    }

    private static void Require(bool condition)
    {
        if (!condition) throw new InvalidOperationException("Unexpected weather.");
    }
}
