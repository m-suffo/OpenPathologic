using Godot;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Heads;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Formats.Vfs;
using Position = System.Numerics.Vector3;
using UV = System.Numerics.Vector2;

namespace OpenPathologic.Godot;

/// <summary>What an actor's Extras say about its head. ArchivePath is the archive that holds the files.</summary>
internal sealed record HeadFiles(string Head, float EyeHeight, string? Library, string? Clip,
    IReadOnlyDictionary<string, (double Begin, double End)> Expressions, string ArchivePath = "");

/// <summary>The head surfaces of one figure and the face that moves them. It rests, without a cost per frame, until an
/// expression is played or shown.</summary>
internal sealed partial class HeadFace(HeadMesh head, SceneHeadTransform fit) : Node
{
    internal const string NodeName = "Face";

    /// <summary>The expression of a character nobody asked for another one.</summary>
    internal const string Neutral = "Neutral";

    // Hypotheses: the time one expression takes to become another, and how far away a face still moves.
    private const double FadeSeconds = 0.4;
    private const double SpeechFadeSeconds = 0.15;
    private const float MaxDistance = 12;
    // A face takes about a millisecond per frame. Past this distance it moves ten times per second.
    private const float NearDistance = 3;
    private const double FarStep = 0.1;
    // The library turns the eyes at most this far.
    private const float EyeDegrees = 22.5f;
    // Tuned on the intro against its video.
    private const float LidsPerLook = 0.6f;
    // Ours, see EasesTurn: past the first angle, in radians, a head turns only this share.
    private const string HeadJoint = "a_Head_ROT";
    private const float FreeTurn = 0.35f;
    private const float EasedShare = 0.35f;
    // From this mean brightness of its texture, hair is as light as skin (matched by eye).
    private const double LightHair = 0.5;
    private const int MaxSoundSize = 32 * 1024 * 1024;

    // How many times each head triangle is split in four to round the head. Zero shows the original triangles.
    private const int SmoothLevels = 1;

    private readonly HeadSubdivision[] _shapes = [.. head.Parts.Select(part => new HeadSubdivision(part, SmoothLevels))];
    // The file vertices each head surface uses, in the surface's order. The body is surface 0.
    private readonly List<(int Part, ushort[] Vertices, bool IsHair)> _surfaces = [];
    private FaceDeformer[]? _deformers;
    private FaceClip? _clip;
    private FacePose? _pose;
    private (double Begin, double End)? _range;
    private double _time;
    private double _fadeFrom;
    private double _fadeLeft;
    private double _sinceShown;
    private FaceClip? _speech;
    private (string Name, FaceClip Clip)? _borrowed;
    private AudioStreamPlayer? _voice;
    private double _spokenSeconds;
    private double _latency;

    /// <summary>The files of this head, or null for a synthetic one, which never moves.</summary>
    internal HeadFiles? Files { get; set; }

    /// <summary>Whether <see cref="ShowClip"/> softens the widest turns of the head, for a clip that leaves the neck wrung.</summary>
    internal bool EasesTurn { get; set; }

    /// <summary>For the films: moves each point of the hair, in meters on the axes of the figure. Null leaves it as the file has it.</summary>
    internal Func<Vector3, Vector3>? Hair { get; set; }

    /// <summary>For the films: how many times each normal takes the mean of its triangles. More hides the small folds from the light.</summary>
    internal int SoftPasses { get; set; }

    /// <summary>The head of our own that is seen in place of this one and takes its poses, if any.</summary>
    internal OwnFace? Own { get; set; }

    /// <summary>True while an expression plays.</summary>
    internal bool IsPlaying => _range != null;

    internal static HeadFace? Of(Node3D figure) =>
        figure.GetNodeOrNull<HeadFace>(NodeName) ?? figure.GetNodeOrNull<HeadFace>("Model/" + NodeName);

    /// <summary>Adds the resting head to the body's mesh.</summary>
    internal void AddSurfaces(ArrayMesh mesh, Func<string?, StandardMaterial3D> materialFor)
    {
        for (int i = 0; i < _shapes.Length; i++)
        {
            HeadPart part = _shapes[i].Part;
            Position[] positions = Place(part.Positions), normals = Normals(part, positions, 0);

            // Smooth across material boundaries before splitting. Send only referenced vertices to each surface.
            foreach (HeadMaterial range in part.Materials)
            {
                if (range.TriangleCount == 0) continue;
                var remap = new Dictionary<ushort, ushort>();
                var indices = new ushort[range.TriangleCount * 3];
                for (int j = 0; j < indices.Length; j++)
                {
                    ushort source = part.Indices[range.FirstIndex + j];
                    if (!remap.TryGetValue(source, out indices[j])) remap.Add(source, indices[j] = (ushort)remap.Count);
                }
                ushort[] vertices = [.. remap.Keys];
                UV[] uvs = [.. vertices.Select(vertex => part.UVs[vertex])];
                // The one range without a texture lines the mouth, and drawn plain it shines white between the lips. Eva's head and three
                // more have the same 24 triangles inside their skin's range, with the same coordinates. Hypothesis: the others mean that too.
                string? texture = range.TextureName ?? part.Materials[0].TextureName;
                StandardMaterial3D material = materialFor(texture);
                // Hair ends in half transparent strands: the plain test for alpha cuts them into hard strips. The skin keeps the test, so
                // it is drawn first; its alpha only cuts the teeth and the lashes. Every hair texture of the game says so in its name.
                bool isHair = texture?.Contains("hair", StringComparison.OrdinalIgnoreCase) == true;
                if (isHair && material.Transparency == BaseMaterial3D.TransparencyEnum.AlphaScissor)
                {
                    material.Transparency = BaseMaterial3D.TransparencyEnum.AlphaDepthPrePass;
                    material.AlbedoTexture = Dense(material.AlbedoTexture);
                }
                RoomGeometry.AddSurface(mesh, [.. vertices.Select(vertex => positions[vertex])],
                    [.. vertices.Select(vertex => normals[vertex])], uvs, indices, material);
                _surfaces.Add((i, vertices, isHair));
            }
        }
    }

    // Hypothesis: the original mixes the strands with what is behind them in the colors of the screen. We mix linear ones, where light skin
    // wins over dark hair and the thin ends vanish. This alpha gives black hair the look of the other mix, and light hair keeps its own.
    private static Texture2D Dense(Texture2D texture)
    {
        using Image image = texture.GetImage();
        if (image == null || image.IsCompressed() && image.Decompress() != Error.Ok) return texture;
        image.ClearMipmaps();
        image.Convert(Image.Format.Rgba8);
        byte[] data = image.GetData();
        double light = 0, weight = 0;
        for (int i = 0; i < data.Length; i += 4)
        {
            light += (data[i] + data[i + 1] + data[i + 2]) / 765.0 * data[i + 3];
            weight += data[i + 3];
        }
        if (weight == 0) return texture;
        double power = Mathf.Lerp(2.2, 1, Math.Min(light / weight / LightHair, 1));
        for (int i = 3; i < data.Length; i += 4) data[i] = (byte)Math.Round(255 * (1 - Math.Pow(1 - data[i] / 255.0, power)));
        using Image dense = Image.CreateFromData(image.GetWidth(), image.GetHeight(), false, Image.Format.Rgba8, data);
        dense.GenerateMipmaps();
        return ImageTexture.CreateFromImage(dense);
    }

    /// <summary>The time of an expression inside the head's clip, in seconds.</summary>
    internal (double Begin, double End)? RangeOf(string expression) =>
        Files?.Clip != null && Files.Expressions.TryGetValue(expression, out var range) ? range : null;

    /// <summary>Plays a range of the head's clip over and over, or stops with null and keeps the last pose.</summary>
    internal void Play((double Begin, double End)? range)
    {
        if (range == _range) return;
        // Fade from where the last expression was. The first one starts at once.
        if (_range != null) (_fadeFrom, _fadeLeft) = (_time, FadeSeconds);
        _range = range;
        if (range is { } next) _time = next.Begin;
        SetProcess(range != null || _speech != null);
    }

    /// <summary>True when a spoken line has its face clip and its sound.</summary>
    internal bool HasSpeech(string line)
    {
        if (Files?.Library == null) return false;
        using var clips = VfsArchive.Open(Files.ArchivePath, useCp1251: true);
        using VfsArchive sounds = OpenSounds();
        return Has(clips, line) && Has(sounds, SoundOf(line));

        static bool Has(VfsArchive archive, string file) =>
            archive.Entries.Any(entry => entry.Path.Equals(file, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Says a line: its sound, with the lips on top of the expression.</summary>
    internal void Speak(string line)
    {
        StopSpeech();
        if (!Load()) return;
        try
        {
            using var clips = VfsArchive.Open(Files!.ArchivePath, useCp1251: true);
            using VfsArchive sounds = OpenSounds();
            int budget = FaceClipParser.MaxSize + MaxSoundSize;
            VfsEntry entry = clips.GetEntry(line);
            FaceClip speech = FaceClipParser.Parse(RoomBuilder.Read(clips, entry, FaceClipParser.MaxSize, ref budget), entry.Path, entry.Offset);
            var sound = AudioStreamOggVorbis.LoadFromBuffer(RoomBuilder.Read(sounds, sounds.GetEntry(SoundOf(line)), MaxSoundSize, ref budget));
            if (sound == null) return;
            _speech = speech;
            if (_voice == null)
            {
                AddChild(_voice = new AudioStreamPlayer { Bus = GameSettings.VoiceBus });
                _voice.Finished += StopSpeech;
            }
            _spokenSeconds = 0;
            _latency = AudioServer.GetOutputLatency();
            _voice.Stream = sound;
            _voice.Play();
            SetProcess(true);
        }
        catch (Exception error) when (error is PathologicDataException or KeyNotFoundException)
        {
            GD.PushWarning($"Line not said: {error.Message}");
        }
    }

    /// <summary>Ends the line being said, if any.</summary>
    internal void StopSpeech()
    {
        _speech = null;
        _voice?.Stop();
    }

    private VfsArchive OpenSounds() => VfsArchive.Open(Path.Combine(Path.GetDirectoryName(Files!.ArchivePath)!, "Sounds.vfs"), useCp1251: true);

    private static string SoundOf(string line) => Path.ChangeExtension(line, ".ogg");

    /// <summary>For the films: the resting face with units of the library (a mood such as <c>Fear</c>, or one feature, from -1 to 1), the lids
    /// from wide open at -1 to closed at 1, the mouth from closed at -1 to open at 1, and the eyes turned in degrees, X to the figure's left and Y up.</summary>
    internal void Show(IReadOnlyList<(string Unit, float Strength)> mood, float lids, float lips, Vector2 look)
    {
        if (!Load()) return;
        _pose!.Clear();
        foreach ((string unit, float strength) in mood) _pose.Add(unit, Mathf.Clamp(strength, -1, 1));
        _pose.Add("(base)_Eyes_Left&Right", Mathf.Clamp(-look.X / EyeDegrees, -1, 1));
        _pose.Add("(base)_Eyes_Up&Down", Mathf.Clamp(look.Y / EyeDegrees, -1, 1));
        // The eyes take the lids along, up less than down. The looks of the films were measured with lids that open more the farther the eyes go.
        _pose.Add("(base)_Blink", Mathf.Clamp(LidsPerLook * Mathf.Abs(look.Y) / EyeDegrees - lids, -1, 1));
        _pose.Add("(base)_Mouth_Open", Mathf.Clamp(lips, -1, 1));
        Show(_pose);
    }

    /// <summary>For the cutscenes: the head's own clip at a time, as <c>lshPlayAnimation</c> plays it. The last pose stays after its end.
    /// Returns false when the head has no clip.</summary>
    /// <param name="seconds">The time in the clip.</param>
    /// <param name="line">A spoken line whose lips to show without its sound, or null.</param>
    /// <param name="lineAt">The time in that line, and how far the nearest end of the phrase is.</param>
    internal bool ShowClip(double seconds, string? line = null, (double Seconds, double Edge) lineAt = default)
    {
        if (!Load()) return false;
        _pose!.Clear();
        _pose.Add(_clip!, Math.Clamp(seconds * 1000, 0, _clip!.DurationMs - 1));
        if (EasesTurn) _pose.Ease(HeadJoint, FaceAxis.Yaw, FreeTurn, EasedShare);
        if (line != null && Borrow(line) is { } lips) _pose.Speak(lips, lineAt.Seconds * 1000, (float)Math.Clamp(lineAt.Edge / SpeechFadeSeconds, 0, 1));
        Show(_pose);
        return true;
    }

    // The face of a line, read once. One that cannot be read leaves the mouth at rest.
    private FaceClip? Borrow(string line)
    {
        if (_borrowed?.Name == line) return _borrowed.Value.Clip;
        FaceClip clip;
        try
        {
            using var archive = VfsArchive.Open(Files!.ArchivePath, useCp1251: true);
            int budget = FaceClipParser.MaxSize;
            VfsEntry entry = archive.GetEntry(line);
            clip = FaceClipParser.Parse(RoomBuilder.Read(archive, entry, FaceClipParser.MaxSize, ref budget), entry.Path, entry.Offset);
        }
        catch (Exception error) when (error is PathologicDataException or KeyNotFoundException)
        {
            GD.PushWarning($"Lips at rest: {error.Message}");
            clip = new FaceClip(1, null, []);
        }
        _borrowed = (line, clip);
        return clip;
    }

    public override void _Ready() => SetProcess(_range != null);

    public override void _Process(double delta)
    {
        _time += delta;
        _fadeLeft -= delta;
        _sinceShown += delta;
        if (_range is { } range && _time >= range.End)
        {
            (_fadeFrom, _fadeLeft) = (range.End - 0.001, FadeSeconds);
            _time = range.Begin + (_time - range.End) % (range.End - range.Begin);
        }
        if (GetParent() is not Node3D figure || !figure.IsVisibleInTree() || GetViewport().GetCamera3D() is not { } camera) return;
        float distance = camera.GlobalPosition.DistanceTo(figure.GlobalPosition);
        if (distance > MaxDistance || distance > NearDistance && _sinceShown < FarStep || !Load()) return;
        _sinceShown = 0;
        float faded = _fadeLeft > 0 ? (float)(_fadeLeft / FadeSeconds) : 0;
        _pose!.Clear();
        // Without an expression the lips move on the last one's pose.
        _pose.Add(_clip!, _time * 1000, 1 - faded);
        if (faded > 0) _pose.Add(_clip!, _fadeFrom * 1000, faded);
        if (_speech != null)
        {
            // The mixer advances in steps longer than a frame, and the sound is heard later. The sum can step back a little; the lips do not.
            _spokenSeconds = Math.Max(_spokenSeconds, _voice!.GetPlaybackPosition() + AudioServer.GetTimeSinceLastMix() - _latency);
            AddSpeech(_speech, _spokenSeconds);
        }
        Show(_pose);
    }

    // The mouth goes from the expression to the line and back.
    private void AddSpeech(FaceClip line, double seconds)
    {
        double edge = Math.Min(seconds, line.DurationMs / 1000.0 - seconds);
        _pose!.Speak(line, seconds * 1000, (float)Math.Clamp(edge / SpeechFadeSeconds, 0, 1));
    }

    // Reads the face files on first use. A head without them, or with files we cannot read, stays at rest.
    private bool Load()
    {
        if (_pose != null) return true;
        if (Files is not { Library: { } library, Clip: { } clip } files) return false;
        try
        {
            using var archive = VfsArchive.Open(files.ArchivePath, useCp1251: true);
            int budget = FaceLibraryParser.MaxSize + FaceClipParser.MaxSize;
            VfsEntry entry = archive.GetEntry(clip);
            _clip = FaceClipParser.Parse(RoomBuilder.Read(archive, entry, FaceClipParser.MaxSize, ref budget), entry.Path, entry.Offset);
            entry = archive.GetEntry(library);
            _pose = new FacePose(FaceLibraryParser.Parse(RoomBuilder.Read(archive, entry, FaceLibraryParser.MaxSize, ref budget), entry.Path, entry.Offset));
            return true;
        }
        catch (Exception error) when (error is PathologicDataException or KeyNotFoundException)
        {
            GD.PushWarning($"Face at rest: {error.Message}");
            Files = null;
            return false;
        }
    }

    /// <summary>Moves the head to a pose. The next one replaces it.</summary>
    internal void Show(FacePose pose)
    {
        if (Own != null)
        {
            Own.Show(pose);
            return;
        }
        if (GetParent() is not MeshInstance3D { Mesh: ArrayMesh mesh }) return;
        _deformers ??= [.. head.Parts.Select(part => new FaceDeformer(part, head.Parts[0]))];
        var moved = new (Position[] Positions, Position[] Normals)[head.Parts.Count];
        for (int i = 0; i < moved.Length; i++)
        {
            var read = new Position[head.Parts[i].Positions.Count];
            _deformers[i].Deform(pose, read);
            var positions = new Position[_shapes[i].Part.Positions.Count];
            _shapes[i].Place(read, positions);
            positions = Place(positions);
            moved[i] = (positions, Normals(_shapes[i].Part, positions, SoftPasses));
        }
        for (int i = 0; i < _surfaces.Count; i++)
        {
            (int part, ushort[] vertices, bool isHair) = _surfaces[i];
            int surface = mesh.GetSurfaceCount() - _surfaces.Count + i;
            var data = new byte[vertices.Length * 12];
            var directions = new byte[vertices.Length * 8];
            for (int j = 0; j < vertices.Length; j++)
            {
                Vector3 point = RoomGeometry.PositionMeters(moved[part].Positions[vertices[j]]);
                if (isHair && Hair != null) point = Hair(point);
                BitConverter.TryWriteBytes(data.AsSpan(j * 12), point.X);
                BitConverter.TryWriteBytes(data.AsSpan(j * 12 + 4), point.Y);
                BitConverter.TryWriteBytes(data.AsSpan(j * 12 + 8), point.Z);
                Vector2 packed = RoomGeometry.ConvertVector(moved[part].Normals[vertices[j]]).OctahedronEncode() * ushort.MaxValue;
                BitConverter.TryWriteBytes(directions.AsSpan(j * 8), (ushort)Math.Clamp(packed.X, 0, ushort.MaxValue));
                BitConverter.TryWriteBytes(directions.AsSpan(j * 8 + 2), (ushort)Math.Clamp(packed.Y, 0, ushort.MaxValue));
            }
            // Uncompressed surfaces hold every position, then a packed normal and an unused tangent for each.
            mesh.SurfaceUpdateVertexRegion(surface, 0, data);
            mesh.SurfaceUpdateVertexRegion(surface, data.Length, directions);
        }
    }

    // Actor rows are forward, up, lateral. Swap LSH Y/Z for winding and scale before translation.
    private Position[] Place(IReadOnlyList<Position> positions) => [.. positions.Select(p =>
        Position.Transform(new Position(p.X, p.Z, p.Y) * fit.Scale, fit.Affine))];

    private static Position[] Normals(HeadPart part, Position[] positions, int softPasses)
    {
        var normals = new Position[positions.Length];
        for (int i = 0; i < part.Indices.Count; i += 3)
        {
            int a = part.Indices[i], b = part.Indices[i + 1], c = part.Indices[i + 2];
            Position normal = Position.Cross(positions[b] - positions[a], positions[c] - positions[a]);
            normals[a] += normal;
            normals[b] += normal;
            normals[c] += normal;
        }
        Finish();
        for (int pass = 0; pass < softPasses; pass++)
        {
            Position[] sharp = normals;
            normals = new Position[sharp.Length];
            for (int i = 0; i < part.Indices.Count; i += 3)
            {
                int a = part.Indices[i], b = part.Indices[i + 1], c = part.Indices[i + 2];
                Position sum = sharp[a] + sharp[b] + sharp[c];
                normals[a] += sum;
                normals[b] += sum;
                normals[c] += sum;
            }
            Finish();
        }
        return normals;

        void Finish()
        {
            foreach ((int first, int second) in part.Seams) normals[first] = normals[second] = normals[first] + normals[second];
            for (int i = 0; i < normals.Length; i++)
                normals[i] = normals[i].LengthSquared() > 0 ? Position.Normalize(normals[i]) : Position.UnitY;
        }
    }
}
