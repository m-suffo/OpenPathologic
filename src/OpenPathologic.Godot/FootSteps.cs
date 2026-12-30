using Godot;
using OpenPathologic.Formats.Motion;

namespace OpenPathologic.Godot;

/// <summary>What is heard and seen of walking: the player's steps by the ground under them (R3221 of <c>player_danko.bin</c>), the sway of
/// the head (<c>player_head.bin</c>, <c>head.mot</c>), and the steps of the people around. Not thread-safe.</summary>
internal sealed partial class FootSteps : Node3D
{
    /// <summary>Tables of Actors.vfs with the player's own sounds and everybody else's steps.</summary>
    internal const string PlayerTable = "player_sounds_man.xml", PeopleTable = "pers_sounds.xml";

    /// <summary>Seconds between the player's steps, and between them when sneaking (timers 10 and 12).</summary>
    internal const double StepSeconds = 0.35, SneakSeconds = 0.6;

    // Timer 11: the last step, after stopping.
    private const double LastStepSeconds = 0.15;
    // Ours: how fast the sway comes and goes (the script lets it settle over a time we have not identified), how far people are heard,
    // and how loud the steps are beside the other sounds.
    private const float SwayPerSecond = 5;
    private const float HearingMeters = 15;
    private const float PlayerDb = -8, PeopleDb = -4;
    internal static readonly StringName Group = nameof(FootSteps);
    private static readonly StringName GroundEnds = "ground_ends", GroundKinds = "ground_kinds";

    private readonly Random _random = new(1);
    private readonly Dictionary<(string Table, string Kind), AudioStream[]> _streams = [];
    private readonly Dictionary<(string Table, string Kind), int> _last = [];
    private readonly AudioStreamPlayer _own = new() { VolumeDb = PlayerDb, MaxPolyphony = 3, Bus = GameSettings.SoundsBus };
    private readonly CameraMotion? _motion;
    private double _timer, _cycle;
    private float _sway;
    private bool _wasWalking, _wasJumping;

    internal FootSteps(string directory)
    {
        AddChild(_own);
        // All at once here: opening the archives at the first step on each ground would stop the picture.
        using (SoundBank bank = SoundBank.Open(directory))
        {
            foreach (string table in new[] { PlayerTable, PeopleTable })
                foreach (string kind in new[] { "wood", "stone", "ground" })
                {
                    var found = new List<AudioStream>();
                    while (bank.Resolve($"step_{kind}{found.Count + 1}", table) != null) found.Add(bank.Load($"step_{kind}{found.Count + 1}", table));
                    _streams[(table, kind)] = [.. found];
                }
        }
        string path = Path.Combine(directory, "Video", "head.mot");
        if (Formats.Vfs.ResourceLog.FileExists(directory, "Video/head.mot") && new FileInfo(path).Length <= CameraMotion.MaxSize) _motion = CameraMotion.Parse(File.ReadAllBytes(path));
    }

    /// <summary>The player's steps by kind of ground, for checks.</summary>
    internal List<string> Heard { get; } = [];

    /// <summary>Steps of other people that were near enough to be heard.</summary>
    internal int PeopleCount { get; private set; }

    /// <summary>One frame of the player's walk. Returns how far the head is off its place, in metres of the camera's own axes.</summary>
    internal Vector3 Tick(double seconds, RoomPlayer player, bool sneak, bool isOutdoors)
    {
        bool walking = player.IsOnFloor() && player.Pace > 0.3f;
        if (walking && !_wasWalking) _timer = sneak ? SneakSeconds : StepSeconds;
        // Sneaking has no last step.
        if (!walking && _wasWalking) _timer = sneak ? 0 : LastStepSeconds;
        if (_timer > 0 && (_timer -= seconds) <= 0)
        {
            Step(player, isOutdoors);
            _timer = !walking ? 0 : sneak ? SneakSeconds : StepSeconds;
        }
        _wasWalking = walking;
        // No step in the air; one as the feet come down (ours: the sound tables have neither a jump nor a landing).
        if (player.IsJumping)
        {
            _timer = 0;
            _wasWalking = false;
        }
        else if (_wasJumping) Step(player, isOutdoors);
        _wasJumping = player.IsJumping;

        _sway = Mathf.MoveToward(_sway, walking && !sneak ? 1 : 0, SwayPerSecond * (float)seconds);
        if (_motion == null || _sway == 0)
        {
            _cycle = 0;
            return Vector3.Zero;
        }
        _cycle = (_cycle + seconds) % _motion.Keys[^1].TimeSeconds;
        int next = 1;
        while (next < _motion.Keys.Count - 1 && _motion.Keys[next].TimeSeconds < _cycle) next++;
        CameraKey a = _motion.Keys[next - 1], b = _motion.Keys[next];
        float part = (float)Math.Clamp((_cycle - a.TimeSeconds) / (b.TimeSeconds - a.TimeSeconds), 0, 1);
        return RoomGeometry.PositionMeters(System.Numerics.Vector3.Lerp(a.Position, b.Position, part)) * _sway;
    }

    /// <summary>A step of somebody else at a place of the scene, if the player is near enough to hear it.</summary>
    internal void StepOf(Vector3 feet, bool isOutdoors)
    {
        if (!IsInsideTree() || GetViewport().GetCamera3D() is not { } ears || ears.GlobalPosition.DistanceTo(feet) > HearingMeters) return;
        if (Pick(PeopleTable, KindUnder(feet, isOutdoors)) is not { } stream) return;
        var voice = new AudioStreamPlayer3D { Stream = stream, Bus = GameSettings.SoundsBus, VolumeDb = PeopleDb, UnitSize = 3, MaxDistance = HearingMeters };
        AddChild(voice);
        voice.GlobalPosition = feet;
        voice.Finished += voice.QueueFree;
        voice.Play();
        PeopleCount++;
    }

    private void Step(RoomPlayer player, bool isOutdoors)
    {
        string kind = KindUnder(player.GlobalPosition, isOutdoors);
        if (Pick(PlayerTable, kind) is not { } stream) return;
        Heard.Add(kind);
        _own.Stream = stream;
        _own.Play();
    }

    // One of step_{kind}1..N, never the same one twice in a row when there are several (R3257).
    private AudioStream? Pick(string table, string kind)
    {
        AudioStream[] streams = _streams[(table, kind)];
        if (streams.Length == 0) return null;
        int index = _random.Next(streams.Length);
        if (streams.Length > 1 && _last.TryGetValue((table, kind), out int last) && index == last) index = (index + 1) % streams.Length;
        _last[(table, kind)] = index;
        return streams[index];
    }

    /// <summary>Notes on a terrain body which ground each run of its triangles is, by the texture of its groups: the numbered ones are
    /// earth and the roads, pavements and kerbs stone. The original keeps a material per surface that we do not read.</summary>
    internal static void MarkGround(Node body, IEnumerable<(string? Texture, int Triangles)> groups)
    {
        var ends = new List<int>();
        var kinds = new List<string>();
        int end = 0;
        foreach ((string? texture, int triangles) in groups)
        {
            ends.Add(end += triangles);
            kinds.Add(texture is { Length: > 1 } && char.IsAsciiDigit(texture[0]) && texture[1] == '_' ? "ground" : "stone");
        }
        body.SetMeta(GroundEnds, ends.ToArray());
        body.SetMeta(GroundKinds, kinds.ToArray());
    }

    // Hypothesis: every floor indoors is wood, and everything outdoors that is not the terrain is stone.
    private string KindUnder(Vector3 feet, bool isOutdoors)
    {
        if (!isOutdoors) return "wood";
        using var ray = PhysicsRayQueryParameters3D.Create(feet + Vector3.Up * 0.3f, feet + Vector3.Down * 0.5f, RoomGeometry.SolidLayers);
        using var hit = GetWorld3D().DirectSpaceState.IntersectRay(ray);
        if (hit.Count == 0 || hit["collider"].AsGodotObject() is not Node body || !body.HasMeta(GroundEnds)) return "stone";
        int[] ends = body.GetMeta(GroundEnds).AsInt32Array();
        int group = Array.FindIndex(ends, end => hit["face_index"].AsInt32() < end);
        return group < 0 ? "stone" : body.GetMeta(GroundKinds).AsStringArray()[group];
    }
}
