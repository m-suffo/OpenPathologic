using Godot;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Formats.Sounds;
using OpenPathologic.Formats.Vfs;
using OpenPathologic.Runtime;

namespace OpenPathologic.Godot;

// Town owns this node and its players. Stream resources are shared across repeated placements.
internal sealed partial class TownAmbience : Node3D
{
    private sealed class Emitter(Vector3 position, AmbientSound sound, string table)
    {
        internal Vector3 Position { get; } = position;
        internal AmbientSound Sound { get; } = sound;
        internal string Table { get; } = table;
        internal string Key { get; set; } = "";
        internal AudioStreamPlayer3D? Voice { get; set; }
        internal double Delay { get; set; }
    }

    private readonly List<Emitter> _emitters = [];
    private readonly Dictionary<string, AudioStreamOggVorbis> _streams = new(StringComparer.OrdinalIgnoreCase);
    private Node3D _player = null!;
    private GameClock _clock = null!;
    private TownWeather? _weather;
    private double _lastHours;
    private AudioStreamPlayer? _rain;
    private AudioStreamPlayer? _thunder;
    internal bool IsRainPlaying => _rain?.Playing == true;
    internal bool IsThunderPlaying => _thunder?.Playing == true;
    private readonly Dictionary<string, AudioStreamOggVorbis> _sounds = new(StringComparer.Ordinal);

    internal string Period { get; private set; } = "";
    internal int PlacementCount { get; private set; }
    internal int FileCount => _streams.Count;
    internal int StartedCount { get; private set; }

    /// <summary>The longest pause, in seconds, of the sounds in reach.</summary>
    internal double LongestDelay => _emitters.Where(e => e.Voice != null).Select(e => (double)e.Sound.MaxDelay).DefaultIfEmpty().Max();

    internal IEnumerable<string> ActiveKeys => _emitters.Where(e => e.Voice != null)
        .Select(e => $"{e.Table}:{e.Key}={e.Sound.Files[e.Key]}");

    internal sealed class Prepared
    {
        internal required byte[] FireTexture { get; init; }
        internal required SceneTypedActor[] Fires { get; init; }
        internal byte[]? Rain { get; set; }
        internal Dictionary<string, (string Path, byte[] Bytes)> Thunder { get; } = [];
        internal Dictionary<string, byte[]> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
        internal List<(string Table, AmbientSound Sound, SceneTypedActor[] Actors)> Groups { get; } = [];
    }

    internal static Prepared Read(string directory, Protagonist? hero, bool weather)
    {
        using var scenes = VfsArchive.Open(Path.Combine(directory, "Scenes.vfs"), useCp1251: true);
        using var actors = VfsArchive.Open(Path.Combine(directory, "Actors.vfs"), useCp1251: true);
        SceneDeclarations scene = new SceneReader(scenes, actors).Read((hero ?? Protagonist.Bachelor).Town);
        using SoundBank bank = SoundBank.Open(directory);
        var data = new Prepared
        {
            FireTexture = FireParticles.ReadMaterial(directory),
            Fires = [.. scene.TypedActors.Where(a => a.Type == "scripted" && a.Extras is "fire.xml" or "torch.xml")]
        };
        long remainingBytes = 16 << 20;
        if (weather)
        {
            const string rain = "Rain_heavy.ogg";
            if (bank.HasFile(rain)) data.Rain = bank.ReadFile(rain, ref remainingBytes);
            foreach (string key in new[] { "thunder1", "thunder2", "thunder3" })
                if (bank.Resolve(key, "sounds.xml") is { } match)
                    data.Thunder.Add(key, (match.Path, bank.ReadBytes(match.Path)));
        }
        foreach (var group in scene.TypedActors.Where(actor => actor.Type == "sound-fake3d")
            .GroupBy(actor => actor.Extras, StringComparer.OrdinalIgnoreCase))
        {
            AmbientSound sound = AmbientSound.Read(actors, group.Key);
            data.Groups.Add((group.Key, sound, [.. group]));
            foreach (string file in sound.Files.Values)
                if (!data.Files.ContainsKey(file)) data.Files.Add(file, bank.ReadFile(file, ref remainingBytes));
        }
        return data;
    }

    internal static TownAmbience Attach(Node3D town, string directory, Node3D player, GameClock? clock = null, Protagonist? hero = null, Prepared? prepared = null)
    {
        var weather = town.GetChildren().OfType<TownEnvironment>().SingleOrDefault()?.Weather;
        prepared ??= Read(directory, hero, weather != null);
        var ambience = new TownAmbience { _player = player, _clock = clock ?? GameClock.NewGame() };
        try
        {
            // Campfires and the torches of the altar. Neither script asks for a sound; their lights are scene actors.
            StandardMaterial3D flames = FireParticles.LoadMaterial(prepared.FireTexture);
            foreach (SceneTypedActor actor in prepared.Fires)
                ambience.AddChild(FireParticles.Create(flames, RoomGeometry.PositionMeters(actor.Location.Position),
                    actor.Extras == "torch.xml" ? FirePreset.Torch : FirePreset.Campfire));

            if (weather != null)
            {
                ambience._weather = weather;
                // No "rain" key in the tables. This exact Sounds.vfs entry is a candidate by name.
                const string file = "Rain_heavy.ogg";
                if (prepared.Rain != null)
                {
                    AudioStreamOggVorbis stream = SoundBank.DecodeFile(prepared.Rain);
                    ambience._sounds.Add(file, stream);
                    stream.Loop = true;
                    ambience._rain = new AudioStreamPlayer { Stream = stream, Bus = GameSettings.SoundsBus };
                    ambience.AddChild(ambience._rain);
                }
                foreach (var (key, thunder) in prepared.Thunder)
                    ambience._sounds.Add(key, SoundBank.Decode(thunder.Path, thunder.Bytes));
                ambience._thunder = new AudioStreamPlayer { Bus = GameSettings.SoundsBus };
                ambience.AddChild(ambience._thunder);
            }
            foreach (var (table, sound, group) in prepared.Groups)
            {
                foreach (string file in sound.Files.Values)
                {
                    if (ambience._streams.ContainsKey(file)) continue;
                    AudioStreamOggVorbis stream = SoundBank.DecodeFile(prepared.Files[file]);
                    ambience._streams.Add(file, stream);
                    if (stream.GetLength() <= 0) throw new InvalidDataException("Empty ambient stream.");
                    stream.Loop = false;
                }
                ambience.PlacementCount += group.Length;
                // Ordinary district until infection state is available.
                if (!sound.Flags.Contains("region")) continue;
                foreach (SceneTypedActor actor in group)
                    ambience._emitters.Add(new Emitter(RoomGeometry.PositionMeters(actor.Location.Position), sound, table));
            }
        }
        catch
        {
            ambience.ReleaseStreams();
            ambience.Free();
            throw;
        }
        town.AddChild(ambience);
        ambience.UpdatePlayers(0);
        return ambience;
    }

    public override void _PhysicsProcess(double delta)
    {
        if (!IsInstanceValid(_player) || !_player.IsInsideTree())
        {
            QueueFree();
            return;
        }
        UpdatePlayers(delta);
    }

    public override void _EnterTree() => _lastHours = _weather?.Hours ?? 0;

    public override void _ExitTree()
    {
        _rain?.Stop();
        _thunder?.Stop();
    }

    private void UpdatePlayers(double delta)
    {
        if (_weather != null)
        {
            float level = _weather.Current.RainLevel;
            if (_rain != null && level > 0)
            {
                // Tuned relative to town ambience, no gain curve in the script.
                _rain.VolumeDb = Mathf.LinearToDb(level * 0.55f);
                if (!_rain.Playing) _rain.Play();
            }
            else if (IsRainPlaying) _rain!.Stop();
            if (_weather.ThunderSince(_lastHours) is { } key && _sounds.TryGetValue(key, out AudioStreamOggVorbis? sound))
            {
                _thunder!.Stream = sound;
                _thunder.Play();
            }
            _lastHours = _weather.Hours;
        }
        // Hypothesis: use weather.bin's transition starts, not the ends of its blends.
        Period = _clock.TimeOfDay.Hour switch
        {
            >= 6 and < 10 => "morning",
            >= 10 and < 18 => "day",
            >= 18 and < 20 => "evening",
            _ => "night"
        };
        Vector3 listener = ToLocal(_player.GlobalPosition);
        foreach (Emitter emitter in _emitters)
        {
            AmbientSound sound = emitter.Sound;
            float radius = sound.Distance / RoomGeometry.UnitsPerMeter;
            if (listener.DistanceSquaredTo(emitter.Position) >= radius * radius || !sound.Flags.Contains(Period))
            {
                if (emitter.Voice != null)
                {
                    emitter.Voice.Stop();
                    emitter.Voice.QueueFree();
                    emitter.Voice = null;
                }
                continue;
            }
            if (emitter.Voice == null)
            {
                emitter.Voice = new AudioStreamPlayer3D
                {
                    Position = emitter.Position,
                    UnitSize = sound.ReferenceDistance / RoomGeometry.UnitsPerMeter,
                    MaxDistance = radius,
                    MaxDb = 0,
                    Bus = GameSettings.SoundsBus
                };
                AddChild(emitter.Voice);
                emitter.Key = sound.Files.Keys.ElementAt(Random.Shared.Next(sound.Files.Count));
                // Walking into the reach of several places must not start them all at once: the first wait is part of an interval.
                emitter.Delay = sound.MaxDelay * Random.Shared.NextDouble();
            }
            if (emitter.Voice.Playing || (emitter.Delay -= delta) > 0) continue;

            // Then a random interval after each one-shot.
            emitter.Key = sound.Files.Keys.ElementAt(Random.Shared.Next(sound.Files.Count));
            emitter.Voice.Stream = _streams[sound.Files[emitter.Key]];
            emitter.Voice.Play();
            emitter.Delay = double.Lerp(sound.MinDelay, sound.MaxDelay, Random.Shared.NextDouble());
            StartedCount++;
        }
    }

    // ENG-37 keeps the town while the player is indoors: it leaves the tree and comes back, so release only on deletion.
    public override void _Notification(int what)
    {
        if (what == NotificationPredelete) ReleaseStreams();
    }

    private void ReleaseStreams()
    {
        foreach (AudioStreamOggVorbis stream in _streams.Values) stream.Dispose();
        _streams.Clear();
        foreach (AudioStreamOggVorbis sound in _sounds.Values) sound.Dispose();
        _sounds.Clear();
    }
}
