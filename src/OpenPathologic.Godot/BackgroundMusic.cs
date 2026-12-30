using Godot;
using OpenPathologic.Formats.Maps;
using OpenPathologic.Formats.Sounds;
using OpenPathologic.Formats.Vfs;
using OpenPathologic.Runtime;

namespace OpenPathologic.Godot;

/// <summary>The music of the game as <c>music.bin</c> plays it: the piece of the district or the room, one for the fights, and what a script
/// asks for. One file sounds at a time, except while two change. The bank is borrowed. It stops with the tree when the game is paused.</summary>
internal sealed partial class BackgroundMusic : Node
{
    // music.bin: SetTimer(0, 15) looks for another piece, SetTimer(1, 10) ends the fight, FadeMusic1(2) after it and FadeMusic1(1) for a script.
    private const double LookSeconds = 15, FightSeconds = 10, FightFadeSeconds = 2, ScriptFadeSeconds = 1;
    // Hypothesis: SwitchMusic1 crosses the two pieces. The script does not say in how long.
    private const double SwitchSeconds = 2;
    private const long MaxFileSize = 8 * 1024 * 1024;

    private enum Kind { Place, Fight, Script }

    private readonly RoomScriptServices _services;
    private readonly SoundBank _bank;
    private readonly string _directory;
    private readonly TownMap _map;
    private readonly IReadOnlyDictionary<int, IReadOnlyDictionary<string, MusicTheme>> _districts;
    private AudioStreamPlayer? _voice;
    private Kind _kind;
    private string? _scene;
    private MusicTheme? _room;
    private Vector3? _townPosition;
    // Until the next look, the end of the fight or the end of a fade.
    private double _look, _fight, _silence;

    internal BackgroundMusic(RoomScriptServices services, SoundBank bank, string directory)
    {
        (_services, _bank, _directory) = (services, bank, directory);
        _map = TownMapView.LoadMap(directory);
        using VfsArchive scenes = OpenScenes();
        _districts = MusicReader.ReadDistricts(scenes);
    }

    /// <summary>The file that plays, or null. A piece that fades out no longer counts.</summary>
    internal string? File { get; private set; }

    /// <summary>The district of <c>regions.xml</c> the player is in, or null indoors.</summary>
    internal int? District { get; private set; }

    /// <summary>The zero-based district under a scene point, or -1.</summary>
    internal int DistrictAt(float x, float z) => _map.DistrictAt(x, z);

    /// <summary>One frame of play. <paramref name="townPosition"/> is the player's place in metres, or null indoors.</summary>
    internal void Tick(double seconds, Vector3? townPosition, bool isQuiet)
    {
        _townPosition = townPosition;
        if (isQuiet)
        {
            Stop(0);
            _kind = Kind.Place;
            return;
        }
        Arrive();
        if (_services.World?.Quests?.Combat.CurrentTarget is { } enemy && enemy.Scene.Equals(_scene, StringComparison.OrdinalIgnoreCase)) Attack();
        if ((_silence -= seconds) > 0) return;
        bool isOver = !IsInstanceValid(_voice) || !_voice!.Playing;
        switch (_kind)
        {
            case Kind.Fight when (_fight -= seconds) <= 0:
                Stop(FightFadeSeconds);
                _kind = Kind.Place;
                break;
            case Kind.Fight when isOver:
                Play(File!, "attack", 0);
                break;
            case Kind.Script when isOver:
                _kind = Kind.Place;
                break;
            case Kind.Place when isOver || (_look -= seconds) <= 0:
                _look = LookSeconds;
                (string category, MusicTheme? theme) = Find();
                // Out of every theme the old piece goes on to its end, as in the original.
                if (theme?.Main is { } file && (isOver || !IsPlaying(file))) Play(file, category, SwitchSeconds);
                break;
        }
    }

    /// <summary>What an actor's <c>PlayGlobalMusic("attack")</c> does: the fight's piece until ten seconds after the last call.</summary>
    internal void Attack()
    {
        Arrive();
        if (_kind == Kind.Script) return;
        if (_kind != Kind.Fight)
        {
            if (Find().Theme?.Attacks is not { Count: > 0 } files) return;
            Play(files[Random.Shared.Next(files.Count)], "attack", SwitchSeconds);
            if (File == null) return;
            _kind = Kind.Fight;
        }
        _fight = FightSeconds;
    }

    /// <summary>What a scene's <c>PlayGlobalMusic</c> does: one file once, or an empty name to end it.</summary>
    internal void PlayScript(string file)
    {
        if (file.Length > 0)
        {
            Arrive();
            Play(file, file, 0);
            _kind = Kind.Script;
        }
        else if (_kind == Kind.Script)
        {
            Stop(ScriptFadeSeconds);
            _kind = Kind.Place;
        }
    }

    // A script's film pauses the tree right after it ends its piece: nothing may be left to finish the fade later.
    public override void _Notification(int what)
    {
        if (what != NotificationPaused) return;
        foreach (AudioStreamPlayer old in GetChildren().OfType<AudioStreamPlayer>().Where(old => old != _voice)) old.QueueFree();
    }

    // In another scene the piece is cut, unless it is the same one. A script's piece goes on.
    private void Arrive()
    {
        string scene = _services.World?.PlayerScene ?? _services.Self;
        if (scene.Equals(_scene, StringComparison.OrdinalIgnoreCase)) return;
        _scene = scene;
        _room = null;
        if (scene != WorldStart.OutdoorScene)
        {
            using VfsArchive scenes = OpenScenes();
            _room = MusicReader.ReadScene(scenes, scene);
        }
        _look = LookSeconds;
        if (_kind == Kind.Script || _kind == Kind.Place && Find().Theme?.Main is { } file && IsPlaying(file)) return;
        Stop(0);
        _kind = Kind.Place;
    }

    private (string Category, MusicTheme? Theme) Find()
    {
        District = null;
        if (_scene != WorldStart.OutdoorScene) return (MusicReader.General, _room);
        // The scene's axes are in centimetres, with Z the other way.
        if (_townPosition is not { } at || _map.DistrictAt(at.X * RoomGeometry.UnitsPerMeter, -at.Z * RoomGeometry.UnitsPerMeter) is var index && index < 0)
            return (MusicReader.General, null);
        District = index + 1;
        // Both an infected and a burnt district have the horror. The day is after 9:00 and up to 19:00.
        bool isSick = _services.World?.Variables.GetValueOrDefault(FormattableString.Invariant($"Region{index}State")) is int state && (state & 3) is 1 or 2;
        double hour = _services.Host.Clock.TimeOfDay.ToTimeSpan().TotalHours;
        string category = isSick ? "horror" : hour is > 9 and <= 19 ? "day" : "night";
        return (category, _districts.GetValueOrDefault(index + 1)?.GetValueOrDefault(category));
    }

    private bool IsPlaying(string file) => file.Equals(File, StringComparison.OrdinalIgnoreCase);

    private void Play(string file, string key, double fadeSeconds)
    {
        bool isAgain = IsPlaying(file) && IsInstanceValid(_voice);
        if (!isAgain)
        {
            Stop(fadeSeconds);
            _silence = 0;
            if (!_bank.HasFile(file)) return;
            long remaining = MaxFileSize;
            _voice = new AudioStreamPlayer { Stream = _bank.LoadFile(file, ref remaining), Bus = GameSettings.MusicBus };
            File = file;
            AddChild(_voice);
        }
        _voice!.Play();
        _services.SoundPlays.Add(new SoundPlay(_scene!, key, _voice.Stream.GetLength(), false, _voice));
        _services.Log($"Music {_scene}:{key} file={file}");
    }

    // The next piece waits for the fade, except when the two change.
    private void Stop(double fadeSeconds)
    {
        AudioStreamPlayer? old = _voice;
        (_voice, File, _silence) = (null, null, fadeSeconds);
        if (!IsInstanceValid(old)) return;
        if (fadeSeconds <= 0 || !old!.Playing)
        {
            old!.QueueFree();
            return;
        }
        Tween fade = old.CreateTween();
        fade.TweenProperty(old, "volume_linear", 0, fadeSeconds);
        fade.TweenCallback(Callable.From(old.QueueFree));
    }

    private VfsArchive OpenScenes() => VfsArchive.Open(Path.Combine(_directory, "Scenes.vfs"), useCp1251: true);
}
